using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;
using ArchiveFolders.Core.IO;

namespace ArchiveFolders.Core.Formats.Rar;

/// <summary>
/// Reads RAR 4.x and RAR 5.0 block headers (from the published technical notes; no unRAR code).
/// Produces, per file, the list of data pieces across volumes and whether it is stored.
/// </summary>
internal static class RarHeaderReader
{
    private static readonly byte[] Rar4Signature = [0x52, 0x61, 0x72, 0x21, 0x1A, 0x07, 0x00];
    private static readonly byte[] Rar5Signature = [0x52, 0x61, 0x72, 0x21, 0x1A, 0x07, 0x01, 0x00];

    /// <summary>Gets the RAR version (4 or 5) of the data, or 0 if it is not RAR.</summary>
    /// <param name="header">Leading bytes.</param>
    /// <returns>4, 5 or 0.</returns>
    public static int Version(ReadOnlySpan<byte> header)
        => header.StartsWith(Rar5Signature) ? 5 : header.StartsWith(Rar4Signature) ? 4 : 0;

    /// <summary>Lists one RAR archive split over <paramref name="volumes"/>.</summary>
    /// <param name="volumes">The volumes in order.</param>
    /// <param name="context">Limits.</param>
    /// <returns>Files with their data pieces, and archive flags.</returns>
    public static RarListing Read(IReadOnlyList<IByteSource> volumes, ArchiveContext context)
    {
        var files = new List<RarFile>();
        var byName = new Dictionary<string, RarFile>(StringComparer.Ordinal);
        var listing = new RarListing(files);
        Span<byte> head = stackalloc byte[8];
        for (var v = 0; v < volumes.Count; v++)
        {
            var volume = volumes[v];
            var version = Version(head[..volume.ReadAtLeastAt(0, head)]);
            if (version == 0)
            {
                throw new ArchiveFormatException($"RAR volume {v + 1} has no RAR signature.");
            }

            var more = version == 5 ? ReadRar5(volume, v, files, byName, listing, context) : ReadRar4(volume, v, files, byName, listing, context);
            if (v == volumes.Count - 1 && more)
            {
                throw new ArchiveFormatException($"RAR set is incomplete: the volume after piece {v + 1} is missing.");
            }
        }

        foreach (var file in files)
        {
            if (file.ExpectsMore)
            {
                throw new ArchiveFormatException($"RAR entry '{file.Name}' continues in a missing volume.");
            }
        }

        return listing;
    }

    private static bool ReadRar4(IByteSource volume, int index, List<RarFile> files, Dictionary<string, RarFile> byName, RarListing listing, ArchiveContext context)
    {
        long pos = 7;
        var more = false;
        var sawEnd = false;
        var isVolume = false;
        Span<byte> fixedHeader = stackalloc byte[7];
        while (pos + 7 <= volume.Length)
        {
            volume.ReadExactlyAt(pos, fixedHeader);
            var type = fixedHeader[2];
            var flags = BinaryPrimitives.ReadUInt16LittleEndian(fixedHeader[3..]);
            int headSize = BinaryPrimitives.ReadUInt16LittleEndian(fixedHeader[5..]);
            if (headSize < 7)
            {
                throw new ArchiveFormatException("Corrupt RAR header.");
            }

            var header = new byte[headSize];
            volume.ReadExactlyAt(pos, header);
            if ((ushort)Crc32.Compute(header.AsSpan(2)) != BinaryPrimitives.ReadUInt16LittleEndian(header) && type != 0x73)
            {
                throw new ArchiveFormatException("RAR header CRC mismatch (corrupt archive).");
            }

            long addSize = (flags & 0x8000) != 0 && headSize >= 11 ? BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(7)) : 0;
            switch (type)
            {
                case 0x73:
                    isVolume = (flags & 0x0001) != 0;
                    if ((flags & 0x0080) != 0)
                    {
                        throw new ArchiveFormatException("RAR archive is password protected (encrypted headers).");
                    }

                    listing.Solid |= (flags & 0x0008) != 0;
                    break;
                case 0x74:
                    var h = header.AsSpan(7);
                    long packSize = BinaryPrimitives.ReadUInt32LittleEndian(h);
                    long unpSize = BinaryPrimitives.ReadUInt32LittleEndian(h[4..]);
                    var ftime = BinaryPrimitives.ReadUInt32LittleEndian(h[13..]);
                    var method = h[18];
                    int nameSize = BinaryPrimitives.ReadUInt16LittleEndian(h[19..]);
                    var attr = BinaryPrimitives.ReadUInt32LittleEndian(h[21..]);
                    var hostOs = h[8];
                    var p = 25;
                    if ((flags & 0x100) != 0)
                    {
                        packSize |= (long)BinaryPrimitives.ReadUInt32LittleEndian(h[p..]) << 32;
                        unpSize |= (long)BinaryPrimitives.ReadUInt32LittleEndian(h[(p + 4)..]) << 32;
                        p += 8;
                    }

                    if (p + nameSize > h.Length || nameSize > context.MaxNameLength)
                    {
                        throw new ArchiveFormatException("Corrupt RAR file header.");
                    }

                    var name = DecodeRar4Name(h.Slice(p, nameSize), (flags & 0x200) != 0).Replace('\\', '/');
                    var isDir = (flags & 0xE0) == 0xE0;
                    var unixMode = hostOs == 3 ? attr : 0;
                    var isLink = (unixMode & 0xF000) == 0xA000;
                    var file = Continue(files, byName, name, (flags & 0x01) != 0, () => new RarFile(name)
                    {
                        Kind = isDir ? EntryKind.Directory : isLink ? EntryKind.Link : EntryKind.File,
                        Size = isDir ? 0 : unpSize,
                        Modified = DosTime(ftime),
                        Stored = method == 0x30,
                        Encrypted = (flags & 0x04) != 0,
                        Solid = (flags & 0x10) != 0,
                        Version = 4,
                        DictionarySize = (64L * 1024) << ((flags >> 5) & 7),
                    });
                    if (pos + headSize + packSize > volume.Length)
                    {
                        throw new ArchiveFormatException($"RAR entry '{name}' extends beyond the end of volume {index + 1} (truncated or damaged).");
                    }

                    file.Pieces.Add(new RarPiece(index, pos + headSize, packSize));
                    file.ExpectsMore = (flags & 0x02) != 0;
                    pos += headSize + packSize;
                    if (files.Count > context.MaxEntries)
                    {
                        throw new ArchiveFormatException("RAR has too many entries.");
                    }

                    continue;
                case 0x7B:
                    more = (flags & 0x0001) != 0;
                    sawEnd = true;
                    break;
            }

            if (sawEnd)
            {
                break;
            }

            pos += headSize + addSize;
        }

        // Old RAR versions omit the end block; a volume flag then means "maybe more", decided by naming.
        return sawEnd ? more : isVolume && files.Count > 0 && files[^1].ExpectsMore;
    }

    private static bool ReadRar5(IByteSource volume, int index, List<RarFile> files, Dictionary<string, RarFile> byName, RarListing listing, ArchiveContext context)
    {
        long pos = 8;
        Span<byte> peek = stackalloc byte[16];
        while (pos < volume.Length)
        {
            var got = volume.ReadAtLeastAt(pos, peek);
            if (got < 7)
            {
                throw new ArchiveFormatException("RAR5 header truncated.");
            }

            var crc = BinaryPrimitives.ReadUInt32LittleEndian(peek);
            var q = 4;
            var headerSize = VInt(peek, ref q);
            if (headerSize is <= 0 or > 2 * 1024 * 1024)
            {
                throw new ArchiveFormatException("Corrupt RAR5 header size.");
            }

            var start = pos + q;
            var header = new byte[headerSize];
            volume.ReadExactlyAt(start, header);
            var sizeBytes = new byte[q - 4];
            volume.ReadExactlyAt(pos + 4, sizeBytes);
            if (Crc32.Compute(header, Crc32.Compute(sizeBytes)) != crc)
            {
                throw new ArchiveFormatException("RAR5 header CRC mismatch (corrupt archive).");
            }

            var p = 0;
            var type = VInt(header, ref p);
            var flags = VInt(header, ref p);
            var extraSize = (flags & 1) != 0 ? VInt(header, ref p) : 0;
            var dataSize = (flags & 2) != 0 ? VInt(header, ref p) : 0;
            var dataStart = start + headerSize;
            switch (type)
            {
                case 1:
                    var archiveFlags = VInt(header, ref p);
                    listing.Solid |= (archiveFlags & 4) != 0;
                    break;
                case 4:
                    throw new ArchiveFormatException("RAR archive is password protected (encrypted headers).");
                case 2:
                    var fileFlags = VInt(header, ref p);
                    var unpacked = VInt(header, ref p);
                    var attributes = VInt(header, ref p);
                    DateTime? mtime = null;
                    if ((fileFlags & 2) != 0)
                    {
                        mtime = DateTimeOffset.FromUnixTimeSeconds(BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(p))).UtcDateTime;
                        p += 4;
                    }

                    if ((fileFlags & 4) != 0)
                    {
                        p += 4;
                    }

                    var compression = VInt(header, ref p);
                    var hostOs = VInt(header, ref p);
                    var nameLength = (int)VInt(header, ref p);
                    if (nameLength > context.MaxNameLength || p + nameLength > header.Length)
                    {
                        throw new ArchiveFormatException("Corrupt RAR5 file header.");
                    }

                    var name = Encoding.UTF8.GetString(header, p, nameLength);
                    p += nameLength;
                    var (encrypted, link) = Rar5Extras(header.AsSpan((int)(headerSize - extraSize)));
                    var isDir = (fileFlags & 1) != 0;
                    var unixMode = hostOs == 1 ? attributes : 0;
                    link |= (unixMode & 0xF000) == 0xA000;
                    var file = Continue(files, byName, name, (flags & 8) != 0, () => new RarFile(name)
                    {
                        Kind = isDir ? EntryKind.Directory : link ? EntryKind.Link : EntryKind.File,
                        Size = isDir || (fileFlags & 8) != 0 ? 0 : unpacked,
                        Modified = mtime,
                        Stored = ((compression >> 7) & 7) == 0,
                        Encrypted = encrypted,
                        Solid = (compression & 0x40) != 0,
                        Version = 5,
                        DictionarySize = (128L * 1024) << (int)((compression >> 10) & 0x1F),
                        SizeUnknown = (fileFlags & 8) != 0,
                    });
                    if (dataStart + dataSize > volume.Length)
                    {
                        throw new ArchiveFormatException($"RAR entry '{name}' extends beyond the end of volume {index + 1} (truncated or damaged).");
                    }

                    file.Pieces.Add(new RarPiece(index, dataStart, dataSize));
                    file.ExpectsMore = (flags & 0x10) != 0;
                    if (files.Count > context.MaxEntries)
                    {
                        throw new ArchiveFormatException("RAR has too many entries.");
                    }

                    break;
                case 5:
                    var endFlags = VInt(header, ref p);
                    return (endFlags & 1) != 0;
            }

            pos = dataStart + dataSize;
        }

        return false;
    }

    private static RarFile Continue(List<RarFile> files, Dictionary<string, RarFile> byName, string name, bool continued, Func<RarFile> create)
    {
        if (continued)
        {
            if (byName.TryGetValue(name, out var previous) && previous.ExpectsMore)
            {
                return previous;
            }

            throw new ArchiveFormatException($"RAR entry '{name}' continues from a missing volume.");
        }

        var file = create();
        files.Add(file);
        byName[name] = file;
        return file;
    }

    private static (bool Encrypted, bool Link) Rar5Extras(ReadOnlySpan<byte> extra)
    {
        bool encrypted = false, link = false;
        var p = 0;
        while (p < extra.Length)
        {
            var size = VInt(extra, ref p);
            var next = p + (int)size;
            if (size <= 0 || next > extra.Length)
            {
                break;
            }

            var type = VInt(extra, ref p);
            encrypted |= type == 1;
            link |= type == 5;
            p = next;
        }

        return (encrypted, link);
    }

    private static long VInt(ReadOnlySpan<byte> data, ref int p)
    {
        long value = 0;
        for (var shift = 0; shift < 64 && p < data.Length; shift += 7)
        {
            var b = data[p++];
            value |= (long)(b & 0x7F) << shift;
            if ((b & 0x80) == 0)
            {
                return value;
            }
        }

        throw new ArchiveFormatException("Corrupt RAR5 variable-length number.");
    }

    private static string DecodeRar4Name(ReadOnlySpan<byte> field, bool unicode)
    {
        var zero = field.IndexOf((byte)0);
        if (!unicode || zero < 0)
        {
            var bytes = zero < 0 ? field : field[..zero];
            try
            {
                return new UTF8Encoding(false, true).GetString(bytes);
            }
            catch (DecoderFallbackException)
            {
                return Encoding.Latin1.GetString(bytes);
            }
        }

        // RAR 2.9+ compact Unicode encoding following the ASCII name.
        var ascii = field[..zero];
        var enc = field[(zero + 1)..];
        var output = new StringBuilder();
        if (enc.Length == 0)
        {
            return Encoding.Latin1.GetString(ascii);
        }

        var high = enc[0];
        var pos = 1;
        int flags = 0, flagBits = 0;
        while (pos < enc.Length)
        {
            if (flagBits == 0)
            {
                flags = enc[pos++];
                flagBits = 8;
            }

            switch (flags >> 6)
            {
                case 0:
                    if (pos >= enc.Length)
                    {
                        break;
                    }

                    output.Append((char)enc[pos++]);
                    break;
                case 1:
                    if (pos >= enc.Length)
                    {
                        break;
                    }

                    output.Append((char)(enc[pos++] + (high << 8)));
                    break;
                case 2:
                    if (pos + 1 >= enc.Length)
                    {
                        pos = enc.Length;
                        break;
                    }

                    output.Append((char)(enc[pos] + (enc[pos + 1] << 8)));
                    pos += 2;
                    break;
                default:
                    if (pos >= enc.Length)
                    {
                        break;
                    }

                    int length = enc[pos++];
                    if ((length & 0x80) != 0)
                    {
                        if (pos >= enc.Length)
                        {
                            break;
                        }

                        var correction = enc[pos++];
                        for (length = (length & 0x7F) + 2; length > 0 && output.Length < ascii.Length; length--)
                        {
                            output.Append((char)(((ascii[output.Length] + correction) & 0xFF) + (high << 8)));
                        }
                    }
                    else
                    {
                        for (length += 2; length > 0 && output.Length < ascii.Length; length--)
                        {
                            output.Append((char)ascii[output.Length]);
                        }
                    }

                    break;
            }

            flags = (flags << 2) & 0xFF;
            flagBits -= 2;
        }

        return output.ToString();
    }

    private static DateTime? DosTime(uint value)
    {
        int date = (int)(value >> 16), time = (int)(value & 0xFFFF);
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
}
