using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;
using ArchiveFolders.Core.Compression;
using ArchiveFolders.Core.IO;

namespace ArchiveFolders.Core.Formats.Zip;

/// <summary>
/// ZIP: stored and deflate entries, ZIP64, data descriptors, UTF-8 and CP437 names, split sets
/// (.z01... .zip). Read from the central directory; stored entries are read straight by offset.
/// </summary>
internal sealed class ZipFormat : IArchiveFormat
{
    private const uint LocalSignature = 0x04034b50;
    private const uint CentralSignature = 0x02014b50;
    private const uint EndSignature = 0x06054b50;
    private const uint Zip64EndSignature = 0x06064b50;
    private const uint Zip64LocatorSignature = 0x07064b50;
    private const uint SplitSignature = 0x08074b50;

    private static readonly Encoding Cp437 = CreateCp437();

    public string Id => "zip";

    public string DisplayName => "ZIP";

    public IReadOnlyList<string> Suffixes { get; } = [".zip"];

    public bool IsSingleFile => false;

    public string? CheckAvailability() => null;

    public bool MatchesContent(ReadOnlySpan<byte> header)
    {
        if (header.Length < 4)
        {
            return false;
        }

        var sig = BinaryPrimitives.ReadUInt32LittleEndian(header);
        return sig == LocalSignature || sig == SplitSignature || sig == EndSignature || sig == 0x30304b50;
    }

    public IArchiveReader Open(IByteSource source, ArchiveContext context)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(context);
        try
        {
            return new Reader(source, context, ReadDirectory(source, context));
        }
        catch
        {
            source.Dispose();
            throw;
        }
    }

    private static Encoding CreateCp437()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(437);
    }

    private static List<ArchiveEntry> ReadDirectory(IByteSource source, ArchiveContext context)
    {
        var diskStarts = source is ConcatByteSource concat ? concat.PieceStarts : [0L];
        var tailLength = (int)Math.Min(source.Length, 65_535 + 22);
        var tail = new byte[tailLength];
        source.ReadExactlyAt(source.Length - tailLength, tail);
        var eocd = -1;
        for (var i = tailLength - 22; i >= 0; i--)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(i)) == EndSignature)
            {
                eocd = i;
                break;
            }
        }

        if (eocd < 0)
        {
            throw new ArchiveFormatException("ZIP end of central directory not found (truncated or not a ZIP).");
        }

        var eocdPos = source.Length - tailLength + eocd;
        long cdDisk = BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(eocd + 6));
        long count = BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(eocd + 10));
        long cdSize = BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(eocd + 12));
        long cdOffset = BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(eocd + 16));

        if (count == 0xFFFF || cdSize == 0xFFFFFFFF || cdOffset == 0xFFFFFFFF || cdDisk == 0xFFFF)
        {
            (cdDisk, count, cdSize, cdOffset) = ReadZip64End(source, eocdPos, diskStarts);
        }

        if (count > context.MaxEntries)
        {
            throw new ArchiveFormatException($"ZIP lists {count} entries, more than the limit of {context.MaxEntries}.");
        }

        var cdStart = DiskOffset(diskStarts, cdDisk, cdOffset);
        if (cdStart < 0 || cdSize < 0 || cdStart + cdSize > source.Length || cdSize > 512L * 1024 * 1024)
        {
            throw new ArchiveFormatException("ZIP central directory is out of range (truncated archive or missing piece).");
        }

        var directory = new byte[cdSize];
        source.ReadExactlyAt(cdStart, directory);
        var entries = new List<ArchiveEntry>((int)count);
        var p = 0;
        for (long n = 0; n < count; n++)
        {
            if (p + 46 > directory.Length || BinaryPrimitives.ReadUInt32LittleEndian(directory.AsSpan(p)) != CentralSignature)
            {
                throw new ArchiveFormatException("Corrupt ZIP central directory.");
            }

            var d = directory.AsSpan(p);
            var madeBy = BinaryPrimitives.ReadUInt16LittleEndian(d[4..]);
            var flags = BinaryPrimitives.ReadUInt16LittleEndian(d[8..]);
            var method = BinaryPrimitives.ReadUInt16LittleEndian(d[10..]);
            var dosTime = BinaryPrimitives.ReadUInt16LittleEndian(d[12..]);
            var dosDate = BinaryPrimitives.ReadUInt16LittleEndian(d[14..]);
            long compressed = BinaryPrimitives.ReadUInt32LittleEndian(d[20..]);
            long size = BinaryPrimitives.ReadUInt32LittleEndian(d[24..]);
            int nameLength = BinaryPrimitives.ReadUInt16LittleEndian(d[28..]);
            int extraLength = BinaryPrimitives.ReadUInt16LittleEndian(d[30..]);
            int commentLength = BinaryPrimitives.ReadUInt16LittleEndian(d[32..]);
            long disk = BinaryPrimitives.ReadUInt16LittleEndian(d[34..]);
            var external = BinaryPrimitives.ReadUInt32LittleEndian(d[38..]);
            long localOffset = BinaryPrimitives.ReadUInt32LittleEndian(d[42..]);
            if (p + 46 + nameLength + extraLength + commentLength > directory.Length || nameLength > context.MaxNameLength)
            {
                throw new ArchiveFormatException("Corrupt ZIP central directory entry.");
            }

            var nameBytes = d.Slice(46, nameLength);
            var extra = d.Slice(46 + nameLength, extraLength);
            var name = (flags & 0x800) != 0 ? Encoding.UTF8.GetString(nameBytes) : DecodeLegacyName(nameBytes);
            name = UnicodePathExtra(extra, nameBytes) ?? name;
            ApplyZip64Extra(extra, ref size, ref compressed, ref localOffset, ref disk);

            var unixMode = (madeBy >> 8) == 3 ? external >> 16 : 0;
            var kind = name.EndsWith('/') || (external & 0x10) != 0 ? EntryKind.Directory
                : (unixMode & 0xF000) == 0xA000 ? EntryKind.Link
                : (unixMode & 0xF000) is 0 or 0x8000 ? EntryKind.File
                : EntryKind.Other;
            var entry = new ArchiveEntry(name, kind, kind == EntryKind.File ? size : 0, DosTime(dosDate, dosTime))
            {
                IsEncrypted = (flags & 1) != 0,
                IsStored = method == 0,
                Unsupported = method is 0 or 8 ? null : $"compression method {method} is not supported",
                Handle = new Location(DiskOffset(diskStarts, disk, localOffset), compressed, method),
            };
            entries.Add(entry);
            p += 46 + nameLength + extraLength + commentLength;
        }

        if (diskStarts.Count > 1)
        {
            CheckSplitLayout(source, diskStarts, entries, cdStart);
        }

        return entries;
    }

    /// <summary>
    /// Finds a truncated piece of a split set from the offsets: pieces may legitimately end early
    /// (Info-ZIP does not cut a record across volumes), so their sizes prove nothing. Offsets are
    /// counted per piece, so a piece that lost bytes at its end makes the entry that runs out of it
    /// overlap whatever starts next. Data descriptors are not counted, which can only miss a
    /// truncation of a few bytes, never refuse a good set.
    /// </summary>
    private static void CheckSplitLayout(IByteSource source, IReadOnlyList<long> diskStarts, List<ArchiveEntry> entries, long cdStart)
    {
        var spans = new List<(long Start, long End)>(entries.Count + 1);
        Span<byte> header = stackalloc byte[30];
        foreach (var entry in entries)
        {
            var location = (Location)entry.Handle!;
            source.ReadExactlyAt(location.LocalHeader, header);
            if (BinaryPrimitives.ReadUInt32LittleEndian(header) != LocalSignature)
            {
                throw new ArchiveFormatException($"ZIP local header of '{entry.RawName}' not found.") { PieceIndex = PieceOf(diskStarts, location.LocalHeader) };
            }

            var dataStart = location.LocalHeader + 30 + BinaryPrimitives.ReadUInt16LittleEndian(header[26..]) + BinaryPrimitives.ReadUInt16LittleEndian(header[28..]);
            spans.Add((location.LocalHeader, dataStart + location.CompressedSize));
        }

        spans.Add((cdStart, cdStart));
        spans.Sort((a, b) => a.Start.CompareTo(b.Start));
        for (var i = 0; i + 1 < spans.Count; i++)
        {
            if (spans[i].End > spans[i + 1].Start)
            {
                var first = PieceOf(diskStarts, spans[i].Start);
                var next = PieceOf(diskStarts, spans[i + 1].Start);
                throw new ArchiveFormatException("ZIP entries overlap: a piece of the split set is shorter than its offsets say.") { PieceIndex = next > first ? next - 1 : first };
            }
        }
    }

    private static int PieceOf(IReadOnlyList<long> diskStarts, long position)
    {
        var index = 0;
        while (index + 1 < diskStarts.Count && diskStarts[index + 1] <= position)
        {
            index++;
        }

        return index;
    }

    private static (long Disk, long Count, long Size, long Offset) ReadZip64End(IByteSource source, long eocdPos, IReadOnlyList<long> diskStarts)
    {
        Span<byte> locator = stackalloc byte[20];
        if (eocdPos < 20)
        {
            throw new ArchiveFormatException("ZIP64 locator missing.");
        }

        source.ReadExactlyAt(eocdPos - 20, locator);
        if (BinaryPrimitives.ReadUInt32LittleEndian(locator) != Zip64LocatorSignature)
        {
            throw new ArchiveFormatException("ZIP64 locator missing.");
        }

        var recordDisk = BinaryPrimitives.ReadUInt32LittleEndian(locator[4..]);
        var recordOffset = DiskOffset(diskStarts, recordDisk, (long)BinaryPrimitives.ReadUInt64LittleEndian(locator[8..]));
        Span<byte> record = stackalloc byte[56];
        source.ReadExactlyAt(recordOffset, record);
        if (BinaryPrimitives.ReadUInt32LittleEndian(record) != Zip64EndSignature)
        {
            throw new ArchiveFormatException("ZIP64 end record missing.");
        }

        return (
            BinaryPrimitives.ReadUInt32LittleEndian(record[20..]),
            (long)BinaryPrimitives.ReadUInt64LittleEndian(record[32..]),
            (long)BinaryPrimitives.ReadUInt64LittleEndian(record[40..]),
            (long)BinaryPrimitives.ReadUInt64LittleEndian(record[48..]));
    }

    private static long DiskOffset(IReadOnlyList<long> diskStarts, long disk, long offset)
    {
        if (diskStarts.Count == 1)
        {
            // Single file: some tools record a non-zero disk; offsets are absolute.
            return offset;
        }

        if (disk < 0 || disk >= diskStarts.Count)
        {
            throw new ArchiveFormatException($"ZIP refers to piece {disk + 1}, which is missing.");
        }

        return diskStarts[(int)disk] + offset;
    }

    private static void ApplyZip64Extra(ReadOnlySpan<byte> extra, ref long size, ref long compressed, ref long offset, ref long disk)
    {
        while (extra.Length >= 4)
        {
            var id = BinaryPrimitives.ReadUInt16LittleEndian(extra);
            var length = BinaryPrimitives.ReadUInt16LittleEndian(extra[2..]);
            if (length + 4 > extra.Length)
            {
                return;
            }

            if (id == 1)
            {
                var data = extra.Slice(4, length);
                if (size == 0xFFFFFFFF && data.Length >= 8)
                {
                    size = (long)BinaryPrimitives.ReadUInt64LittleEndian(data);
                    data = data[8..];
                }

                if (compressed == 0xFFFFFFFF && data.Length >= 8)
                {
                    compressed = (long)BinaryPrimitives.ReadUInt64LittleEndian(data);
                    data = data[8..];
                }

                if (offset == 0xFFFFFFFF && data.Length >= 8)
                {
                    offset = (long)BinaryPrimitives.ReadUInt64LittleEndian(data);
                    data = data[8..];
                }

                if (disk == 0xFFFF && data.Length >= 4)
                {
                    disk = BinaryPrimitives.ReadUInt32LittleEndian(data);
                }

                if (size < 0 || compressed < 0 || offset < 0)
                {
                    throw new ArchiveFormatException("ZIP64 sizes out of range.");
                }

                return;
            }

            extra = extra[(4 + length)..];
        }
    }

    private static string? UnicodePathExtra(ReadOnlySpan<byte> extra, ReadOnlySpan<byte> nameBytes)
    {
        while (extra.Length >= 4)
        {
            var id = BinaryPrimitives.ReadUInt16LittleEndian(extra);
            var length = BinaryPrimitives.ReadUInt16LittleEndian(extra[2..]);
            if (length + 4 > extra.Length)
            {
                return null;
            }

            if (id == 0x7075 && length > 5 && extra[4] == 1)
            {
                // Only trust it if the CRC of the header name matches (APPNOTE 4.6.9).
                var crc = BinaryPrimitives.ReadUInt32LittleEndian(extra[5..]);
                if (crc == Crc32.Compute(nameBytes))
                {
                    return Encoding.UTF8.GetString(extra.Slice(9, length - 5));
                }
            }

            extra = extra[(4 + length)..];
        }

        return null;
    }

    private static string DecodeLegacyName(ReadOnlySpan<byte> bytes)
    {
        // Many modern tools write UTF-8 without setting the flag; prefer it when the bytes are valid UTF-8.
        try
        {
            return new UTF8Encoding(false, true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return Cp437.GetString(bytes);
        }
    }

    private static DateTime? DosTime(int date, int time)
    {
        if (date == 0)
        {
            return null;
        }

        try
        {
            return new DateTime(1980 + (date >> 9), Math.Max(1, (date >> 5) & 15), Math.Max(1, date & 31), (time >> 11) & 31, (time >> 5) & 63, (time & 31) * 2, DateTimeKind.Utc);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    private sealed record Location(long LocalHeader, long CompressedSize, int Method);

    private sealed class Reader : IArchiveReader
    {
        private readonly IByteSource _source;
        private readonly ArchiveContext _context;

        public Reader(IByteSource source, ArchiveContext context, List<ArchiveEntry> entries)
        {
            _source = source;
            _context = context;
            Entries = entries;
        }

        public IReadOnlyList<ArchiveEntry> Entries { get; }

        public IByteSource OpenEntry(ArchiveEntry entry)
        {
            ArgumentNullException.ThrowIfNull(entry);
            if (entry.Handle is not Location location || entry.Kind != EntryKind.File)
            {
                throw new ArgumentException("Not a file entry of this archive.", nameof(entry));
            }

            if (entry.IsEncrypted)
            {
                throw new ArchiveFormatException("Entry is encrypted.");
            }

            if (entry.Unsupported is not null)
            {
                throw new ArchiveFormatException(entry.Unsupported);
            }

            Span<byte> header = stackalloc byte[30];
            _source.ReadExactlyAt(location.LocalHeader, header);
            if (BinaryPrimitives.ReadUInt32LittleEndian(header) != LocalSignature)
            {
                throw new ArchiveFormatException("ZIP local header not found where the directory says.");
            }

            var dataStart = location.LocalHeader + 30 + BinaryPrimitives.ReadUInt16LittleEndian(header[26..]) + BinaryPrimitives.ReadUInt16LittleEndian(header[28..]);
            var data = new SliceByteSource(_source, dataStart, location.CompressedSize);
            if (location.Method == 0)
            {
                if (location.CompressedSize != entry.Size)
                {
                    throw new ArchiveFormatException("Stored entry sizes disagree.");
                }

                return data;
            }

            return new DecodedByteSource(new DeflateCodec(data, false, _context.Budget, _context.SeekPointSpacing, entry.Size), entry.Size);
        }

        public void Dispose() => _source.Dispose();
    }
}
