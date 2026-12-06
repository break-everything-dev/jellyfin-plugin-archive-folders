using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;
using ArchiveFolders.Core.Compression;
using ArchiveFolders.Core.IO;

namespace ArchiveFolders.Core.Formats.SevenZip;

/// <summary>Parses the 7z header database (7zFormat.txt), including LZMA-encoded headers.</summary>
internal sealed class SevenZipHeaderReader
{
    private const int MaxHeaderSize = 64 * 1024 * 1024;
    private readonly byte[] _data;
    private readonly ArchiveContext _context;
    private int _pos;

    private SevenZipHeaderReader(byte[] data, ArchiveContext context)
    {
        _data = data;
        _context = context;
    }

    private enum Id
    {
        End = 0x00,
        Header = 0x01,
        ArchiveProperties = 0x02,
        AdditionalStreamsInfo = 0x03,
        MainStreamsInfo = 0x04,
        FilesInfo = 0x05,
        PackInfo = 0x06,
        UnpackInfo = 0x07,
        SubStreamsInfo = 0x08,
        Size = 0x09,
        Crc = 0x0A,
        Folder = 0x0B,
        CodersUnpackSize = 0x0C,
        NumUnpackStream = 0x0D,
        EmptyStream = 0x0E,
        EmptyFile = 0x0F,
        Name = 0x11,
        MTime = 0x14,
        WinAttributes = 0x15,
        EncodedHeader = 0x17,
        Dummy = 0x19,
    }

    /// <summary>Reads the database of a 7z archive.</summary>
    /// <param name="source">Archive bytes.</param>
    /// <param name="context">Limits.</param>
    /// <returns>The listing.</returns>
    public static SevenZipDatabase Read(IByteSource source, ArchiveContext context)
    {
        Span<byte> signature = stackalloc byte[32];
        source.ReadExactlyAt(0, signature);
        if (!signature[..6].SequenceEqual(new byte[] { (byte)'7', (byte)'z', 0xBC, 0xAF, 0x27, 0x1C }))
        {
            throw new ArchiveFormatException("Not a 7z archive.");
        }

        if (Crc32.Compute(signature[12..32]) != BinaryPrimitives.ReadUInt32LittleEndian(signature[8..]))
        {
            throw new ArchiveFormatException("7z start header is corrupt.");
        }

        var nextOffset = (long)BinaryPrimitives.ReadUInt64LittleEndian(signature[12..]);
        var nextSize = (long)BinaryPrimitives.ReadUInt64LittleEndian(signature[20..]);
        var nextCrc = BinaryPrimitives.ReadUInt32LittleEndian(signature[28..]);
        if (nextSize == 0)
        {
            return new SevenZipDatabase([]);
        }

        if (nextOffset < 0 || nextSize < 0 || nextSize > MaxHeaderSize || 32 + nextOffset + nextSize > source.Length)
        {
            throw new ArchiveFormatException("7z header is out of range (truncated archive or missing volume).");
        }

        var header = new byte[nextSize];
        source.ReadExactlyAt(32 + nextOffset, header);
        if (Crc32.Compute(header) != nextCrc)
        {
            throw new ArchiveFormatException("7z header CRC mismatch (corrupt archive).");
        }

        for (var round = 0; round < 4; round++)
        {
            var reader = new SevenZipHeaderReader(header, context);
            var id = (Id)reader.ReadByte();
            if (id == Id.Header)
            {
                return reader.ReadHeader(source);
            }

            if (id != Id.EncodedHeader)
            {
                throw new ArchiveFormatException("Unknown 7z header type.");
            }

            header = reader.DecodeEncodedHeader(source);
        }

        throw new ArchiveFormatException("7z header nesting too deep.");
    }

    private byte[] DecodeEncodedHeader(IByteSource source)
    {
        var (folders, _) = ReadStreamsInfo();
        if (folders.Count == 0)
        {
            throw new ArchiveFormatException("Empty 7z encoded header.");
        }

        var folder = folders[0];
        if (folder.Method == SevenZipMethod.Encrypted)
        {
            throw new ArchiveFormatException("7z archive has encrypted headers (password protected).");
        }

        if (folder.UnpackSize > MaxHeaderSize)
        {
            throw new ArchiveFormatException("7z header too large.");
        }

        using var decoded = new DecodedByteSource(SevenZipDecoders.Create(folder, new SliceByteSource(source, folder.PackOffset, folder.PackSize), _context), folder.UnpackSize);
        var bytes = new byte[folder.UnpackSize];
        decoded.ReadExactlyAt(0, bytes);
        return bytes;
    }

    private SevenZipDatabase ReadHeader(IByteSource source)
    {
        var folders = new List<SevenZipFolder>();
        var subSizes = new List<List<long>>();
        var id = (Id)ReadByte();
        if (id == Id.ArchiveProperties)
        {
            SkipPropertyList();
            id = (Id)ReadByte();
        }

        if (id == Id.AdditionalStreamsInfo)
        {
            ReadStreamsInfo();
            id = (Id)ReadByte();
        }

        if (id == Id.MainStreamsInfo)
        {
            (folders, subSizes) = ReadStreamsInfo();
            id = (Id)ReadByte();
        }

        var entries = new List<ArchiveEntry>();
        if (id == Id.FilesInfo)
        {
            entries = ReadFiles(folders, subSizes);
            id = (Id)ReadByte();
        }

        if (id != Id.End)
        {
            throw new ArchiveFormatException("Corrupt 7z header.");
        }

        foreach (var folder in folders)
        {
            if (folder.PackOffset + folder.PackSize > source.Length)
            {
                throw new ArchiveFormatException("7z packed data extends beyond the archive (truncated or missing volume).");
            }
        }

        return new SevenZipDatabase(entries);
    }

    private (List<SevenZipFolder> Folders, List<List<long>> SubSizes) ReadStreamsInfo()
    {
        long packPos = 0;
        var packSizes = new List<long>();
        var folderDefs = new List<FolderDef>();
        List<List<long>>? subSizes = null;
        while (true)
        {
            var id = (Id)ReadByte();
            switch (id)
            {
                case Id.End:
                    var folders = BuildFolders(folderDefs, packPos, packSizes);
                    if (subSizes is null)
                    {
                        subSizes = [];
                        foreach (var f in folders)
                        {
                            subSizes.Add([f.UnpackSize]);
                        }
                    }

                    return (folders, subSizes);
                case Id.PackInfo:
                    packPos = ReadNumber();
                    var count = CheckedCount(ReadNumber());
                    while (true)
                    {
                        var sub = (Id)ReadByte();
                        if (sub == Id.End)
                        {
                            break;
                        }

                        if (sub == Id.Size)
                        {
                            for (var i = 0; i < count; i++)
                            {
                                packSizes.Add(ReadNumber());
                            }
                        }
                        else
                        {
                            SkipCrcOrProperty(sub, count);
                        }
                    }

                    break;
                case Id.UnpackInfo:
                    folderDefs = ReadUnpackInfo();
                    break;
                case Id.SubStreamsInfo:
                    subSizes = ReadSubStreams(folderDefs);
                    break;
                default:
                    throw new ArchiveFormatException("Corrupt 7z streams info.");
            }
        }
    }

    private List<FolderDef> ReadUnpackInfo()
    {
        if ((Id)ReadByte() != Id.Folder)
        {
            throw new ArchiveFormatException("Corrupt 7z unpack info.");
        }

        var count = CheckedCount(ReadNumber());
        if (ReadByte() != 0)
        {
            throw new ArchiveFormatException("External 7z folders are not supported.");
        }

        var defs = new List<FolderDef>(count);
        for (var f = 0; f < count; f++)
        {
            defs.Add(ReadFolder());
        }

        if ((Id)ReadByte() != Id.CodersUnpackSize)
        {
            throw new ArchiveFormatException("Corrupt 7z unpack sizes.");
        }

        foreach (var def in defs)
        {
            for (var i = 0; i < def.OutStreams; i++)
            {
                def.UnpackSizes.Add(ReadNumber());
            }
        }

        while (true)
        {
            var id = (Id)ReadByte();
            if (id == Id.End)
            {
                return defs;
            }

            SkipCrcOrProperty(id, defs.Count);
        }
    }

    private FolderDef ReadFolder()
    {
        var def = new FolderDef();
        var coders = CheckedCount(ReadNumber());
        if (coders is 0 or > 64)
        {
            throw new ArchiveFormatException("Invalid 7z coder count.");
        }

        for (var c = 0; c < coders; c++)
        {
            var flags = ReadByte();
            var idSize = flags & 0x0F;
            var methodId = Bytes(idSize);
            long inStreams = 1, outStreams = 1;
            if ((flags & 0x10) != 0)
            {
                inStreams = ReadNumber();
                outStreams = ReadNumber();
            }

            var props = (flags & 0x20) != 0 ? Bytes(CheckedCount(ReadNumber())) : [];
            def.Coders.Add((Convert.ToHexString(methodId), props));
            def.InStreams += (int)inStreams;
            def.OutStreams += (int)outStreams;
        }

        var bindPairs = def.OutStreams - 1;
        for (var i = 0; i < bindPairs; i++)
        {
            ReadNumber();
            ReadNumber();
        }

        var packed = def.InStreams - bindPairs;
        if (packed > 1)
        {
            for (var i = 0; i < packed; i++)
            {
                ReadNumber();
            }
        }

        def.PackedStreams = packed;
        return def;
    }

    private List<List<long>> ReadSubStreams(List<FolderDef> defs)
    {
        var counts = new int[defs.Count];
        Array.Fill(counts, 1);
        var id = (Id)ReadByte();
        if (id == Id.NumUnpackStream)
        {
            for (var i = 0; i < counts.Length; i++)
            {
                counts[i] = CheckedCount(ReadNumber());
            }

            id = (Id)ReadByte();
        }

        var result = new List<List<long>>();
        for (var f = 0; f < defs.Count; f++)
        {
            var sizes = new List<long>();
            var total = defs[f].FinalUnpackSize;
            if (counts[f] == 0)
            {
                result.Add(sizes);
                continue;
            }

            long sum = 0;
            if (id == Id.Size)
            {
                for (var i = 0; i < counts[f] - 1; i++)
                {
                    var size = ReadNumber();
                    sizes.Add(size);
                    sum += size;
                }
            }

            if (sum > total)
            {
                throw new ArchiveFormatException("7z sub-stream sizes exceed the folder size.");
            }

            sizes.Add(total - sum);
            result.Add(sizes);
        }

        if (id == Id.Size)
        {
            id = (Id)ReadByte();
        }

        while (id != Id.End)
        {
            var streams = 0;
            for (var f = 0; f < defs.Count; f++)
            {
                streams += counts[f];
            }

            SkipCrcOrProperty(id, streams);
            id = (Id)ReadByte();
        }

        return result;
    }

    private List<ArchiveEntry> ReadFiles(List<SevenZipFolder> folders, List<List<long>> subSizes)
    {
        var count = CheckedCount(ReadNumber());
        bool[]? emptyStream = null;
        bool[]? emptyFile = null;
        var names = new string[count];
        var times = new DateTime?[count];
        var attributes = new uint?[count];
        while (true)
        {
            var type = ReadByte();
            if (type == 0)
            {
                break;
            }

            var size = ReadNumber();
            var end = checked(_pos + (int)size);
            if (end > _data.Length || size < 0)
            {
                throw new ArchiveFormatException("Corrupt 7z file property.");
            }

            switch ((Id)type)
            {
                case Id.EmptyStream:
                    emptyStream = ReadBits(count);
                    break;
                case Id.EmptyFile:
                    emptyFile = ReadBits(emptyStream is null ? 0 : Count(emptyStream));
                    break;
                case Id.Name:
                    if (ReadByte() != 0)
                    {
                        throw new ArchiveFormatException("External 7z names are not supported.");
                    }

                    var text = Encoding.Unicode.GetString(_data, _pos, end - _pos);
                    var parts = text.Split('\0');
                    for (var i = 0; i < count && i < parts.Length; i++)
                    {
                        names[i] = parts[i];
                    }

                    break;
                case Id.MTime:
                    var defined = ReadAllOrBits(count);
                    if (ReadByte() != 0)
                    {
                        break;
                    }

                    for (var i = 0; i < count; i++)
                    {
                        if (defined[i])
                        {
                            var ft = BinaryPrimitives.ReadInt64LittleEndian(Bytes(8));
                            times[i] = ft > 0 && ft < DateTime.MaxValue.ToFileTimeUtc() ? DateTime.FromFileTimeUtc(ft) : null;
                        }
                    }

                    break;
                case Id.WinAttributes:
                    var hasAttr = ReadAllOrBits(count);
                    if (ReadByte() != 0)
                    {
                        break;
                    }

                    for (var i = 0; i < count; i++)
                    {
                        if (hasAttr[i])
                        {
                            attributes[i] = BinaryPrimitives.ReadUInt32LittleEndian(Bytes(4));
                        }
                    }

                    break;
            }

            _pos = end;
        }

        var entries = new List<ArchiveEntry>(count);
        int folderIndex = 0, subIndex = 0;
        long offsetInFolder = 0;
        var emptyIndex = 0;
        for (var i = 0; i < count; i++)
        {
            var name = names[i] ?? string.Empty;
            if (name.Length > _context.MaxNameLength)
            {
                throw new ArchiveFormatException("7z entry name too long.");
            }

            var attr = attributes[i] ?? 0;
            var unixMode = (attr & 0x8000) != 0 ? attr >> 16 : 0;
            var isLink = (unixMode & 0xF000) == 0xA000 || (attr & 0x400) != 0;
            if (emptyStream is not null && emptyStream[i])
            {
                var isFile = emptyFile is not null && emptyIndex < emptyFile.Length && emptyFile[emptyIndex];
                emptyIndex++;
                var kind = isFile ? (isLink ? EntryKind.Link : EntryKind.File) : ((attr & 0x10) != 0 || !isFile ? EntryKind.Directory : EntryKind.File);
                entries.Add(new ArchiveEntry(name, kind, 0, times[i]) { IsStored = true, Handle = null });
                continue;
            }

            while (folderIndex < subSizes.Count && subIndex >= subSizes[folderIndex].Count)
            {
                folderIndex++;
                subIndex = 0;
                offsetInFolder = 0;
            }

            if (folderIndex >= folders.Count)
            {
                throw new ArchiveFormatException("7z lists more files than streams.");
            }

            var folder = folders[folderIndex];
            var size = subSizes[folderIndex][subIndex];
            var entry = new ArchiveEntry(name, isLink ? EntryKind.Link : EntryKind.File, size, times[i])
            {
                IsStored = folder.Method == SevenZipMethod.Copy,
                IsEncrypted = folder.Method == SevenZipMethod.Encrypted,
                Unsupported = folder.Method == SevenZipMethod.Unsupported ? $"7z method {folder.MethodName} is not supported"
                    : folder.Method is not SevenZipMethod.Copy and not SevenZipMethod.Encrypted and not SevenZipMethod.Deflate and not SevenZipMethod.Bzip2
                        ? HostDecoders.Check("SharpCompress.Compressors.LZMA.LzmaStream") : null,
                Handle = new SevenZipFileLocation(folder, offsetInFolder),
            };
            entries.Add(entry);
            offsetInFolder += size;
            subIndex++;
        }

        return entries;
    }

    private static List<SevenZipFolder> BuildFolders(List<FolderDef> defs, long packPos, List<long> packSizes)
    {
        var folders = new List<SevenZipFolder>(defs.Count);
        var packIndex = 0;
        var offset = 32 + packPos;
        foreach (var def in defs)
        {
            long packSize = 0;
            for (var i = 0; i < def.PackedStreams; i++)
            {
                if (packIndex >= packSizes.Count)
                {
                    throw new ArchiveFormatException("7z pack sizes missing.");
                }

                packSize += packSizes[packIndex++];
            }

            var (method, props, name) = Classify(def);
            folders.Add(new SevenZipFolder(method, props, offset, packSize, def.FinalUnpackSize, name));
            offset += packSize;
        }

        return folders;
    }

    private static (SevenZipMethod Method, byte[] Props, string Name) Classify(FolderDef def)
    {
        var names = string.Join("+", def.Coders.ConvertAll(c => c.Id));
        if (def.Coders.Exists(c => c.Id == "06F10701"))
        {
            return (SevenZipMethod.Encrypted, [], names);
        }

        if (def.Coders.Count != 1 || def.PackedStreams != 1)
        {
            return (SevenZipMethod.Unsupported, [], names);
        }

        var (id, props) = def.Coders[0];
        return id switch
        {
            "00" => (SevenZipMethod.Copy, props, "Copy"),
            "030101" => (SevenZipMethod.Lzma, props, "LZMA"),
            "21" => (SevenZipMethod.Lzma2, props, "LZMA2"),
            "040108" => (SevenZipMethod.Deflate, props, "Deflate"),
            "040202" => (SevenZipMethod.Bzip2, props, "BZip2"),
            _ => (SevenZipMethod.Unsupported, props, id),
        };
    }

    private static int Count(bool[] bits)
    {
        var n = 0;
        foreach (var b in bits)
        {
            n += b ? 1 : 0;
        }

        return n;
    }

    private void SkipCrcOrProperty(Id id, int count)
    {
        if (id == Id.Crc)
        {
            var defined = ReadAllOrBits(count);
            foreach (var d in defined)
            {
                if (d)
                {
                    _pos += 4;
                }
            }

            return;
        }

        var size = ReadNumber();
        _pos = checked(_pos + (int)size);
    }

    private void SkipPropertyList()
    {
        while (ReadByte() != 0)
        {
            _pos = checked(_pos + (int)ReadNumber());
        }
    }

    private bool[] ReadAllOrBits(int count) => ReadByte() != 0 ? Filled(count) : ReadBits(count);

    private static bool[] Filled(int count)
    {
        var bits = new bool[count];
        Array.Fill(bits, true);
        return bits;
    }

    private bool[] ReadBits(int count)
    {
        var bits = new bool[count];
        byte current = 0;
        for (var i = 0; i < count; i++)
        {
            if (i % 8 == 0)
            {
                current = ReadByte();
            }

            bits[i] = (current & (0x80 >> (i % 8))) != 0;
        }

        return bits;
    }

    private int CheckedCount(long value)
    {
        if (value < 0 || value > _context.MaxEntries * 4L)
        {
            throw new ArchiveFormatException("7z count out of range (hostile or corrupt archive).");
        }

        return (int)value;
    }

    private byte ReadByte()
    {
        if (_pos >= _data.Length)
        {
            throw new ArchiveFormatException("7z header truncated.");
        }

        return _data[_pos++];
    }

    private byte[] Bytes(int n)
    {
        if (n < 0 || _pos + n > _data.Length)
        {
            throw new ArchiveFormatException("7z header truncated.");
        }

        var result = _data.AsSpan(_pos, n).ToArray();
        _pos += n;
        return result;
    }

    private long ReadNumber()
    {
        var first = ReadByte();
        var mask = 0x80;
        long value = 0;
        for (var i = 0; i < 8; i++)
        {
            if ((first & mask) == 0)
            {
                var high = first & (mask - 1);
                value |= (long)high << (8 * i);
                return value;
            }

            value |= (long)ReadByte() << (8 * i);
            mask >>= 1;
        }

        return value;
    }

    private sealed class FolderDef
    {
        public List<(string Id, byte[] Props)> Coders { get; } = [];

        public List<long> UnpackSizes { get; } = [];

        public int InStreams { get; set; }

        public int OutStreams { get; set; }

        public int PackedStreams { get; set; }

        // With a single coder chain the final output is the last unbound out stream; for one coder, the only one.
        public long FinalUnpackSize => UnpackSizes.Count == 0 ? 0 : UnpackSizes[^1];
    }
}
