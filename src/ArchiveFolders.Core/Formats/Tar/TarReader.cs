using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using ArchiveFolders.Core.IO;

namespace ArchiveFolders.Core.Formats.Tar;

/// <summary>
/// Reads a tar stream (v7, ustar, GNU long names, pax path/size) from any byte source,
/// including one that is decompressed on the fly. Entry data are slices of that source.
/// </summary>
internal sealed class TarReader : IArchiveReader
{
    private const int Block = 512;
    private readonly IByteSource _source;

    public TarReader(IByteSource source, ArchiveContext context, bool compressed = false)
    {
        _source = source;
        Entries = List(source, context);
        if (compressed)
        {
            // Stored inside the tar, but the tar itself is compressed: reads decode (R3.2 labels).
            foreach (var entry in Entries)
            {
                entry.IsStored = false;
            }
        }
    }

    public IReadOnlyList<ArchiveEntry> Entries { get; }

    public static bool LooksLikeTar(ReadOnlySpan<byte> header)
    {
        if (header.Length < Block)
        {
            return false;
        }

        if (header.Slice(257, 5).SequenceEqual("ustar"u8))
        {
            return true;
        }

        // v7 tar: verify the header checksum.
        var stored = ParseOctal(header.Slice(148, 8));
        return stored > 0 && stored == Checksum(header[..Block]) && header[0] != 0;
    }

    public IByteSource OpenEntry(ArchiveEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.Handle is not long offset || entry.Kind != EntryKind.File)
        {
            throw new ArgumentException("Not a file entry of this archive.", nameof(entry));
        }

        return new SliceByteSource(_source, offset, entry.Size);
    }

    public void Dispose() => _source.Dispose();

    private static List<ArchiveEntry> List(IByteSource source, ArchiveContext context)
    {
        var entries = new List<ArchiveEntry>();
        var header = new byte[Block];
        long pos = 0;
        string? longName = null;
        string? longLink = null;
        var filesByName = new Dictionary<string, ArchiveEntry>(StringComparer.Ordinal);
        string? paxPath = null;
        long? paxSize = null;
        var zeroBlocks = 0;
        while (true)
        {
            var read = source.ReadAtLeastAt(pos, header);
            if (read == 0)
            {
                break;
            }

            if (read < Block)
            {
                throw new ArchiveFormatException("Tar header truncated.");
            }

            if (header.AsSpan().IndexOfAnyExcept((byte)0) < 0)
            {
                if (++zeroBlocks == 2)
                {
                    break;
                }

                pos += Block;
                continue;
            }

            zeroBlocks = 0;
            var stored = ParseOctal(header.AsSpan(148, 8));
            if (stored != Checksum(header))
            {
                throw new ArchiveFormatException($"Tar header checksum mismatch at offset {pos} (corrupt archive).");
            }

            var type = (char)header[156];
            var size = ParseNumber(header.AsSpan(124, 12));
            if (size < 0)
            {
                throw new ArchiveFormatException("Negative tar entry size.");
            }

            var dataStart = pos + Block;
            var next = dataStart + ((size + Block - 1) / Block * Block);
            switch (type)
            {
                case 'L':
                    longName = ReadString(source, dataStart, size, context);
                    pos = next;
                    continue;
                case 'x':
                    (paxPath, paxSize) = ReadPax(source, dataStart, size, context);
                    pos = next;
                    continue;
                case 'K':
                    longLink = ReadString(source, dataStart, size, context);
                    pos = next;
                    continue;
                case 'g':
                    pos = next;
                    continue;
            }

            if (paxSize is { } overridden)
            {
                size = overridden;
                next = dataStart + ((size + Block - 1) / Block * Block);
            }

            var name = paxPath ?? longName ?? HeaderName(header);
            var linkName = longLink ?? CString(header.AsSpan(157, 100));
            longName = null;
            longLink = null;
            paxPath = null;
            paxSize = null;
            var kind = type switch
            {
                '0' or '\0' or '7' => EntryKind.File,
                '5' => EntryKind.Directory,
                '1' or '2' => EntryKind.Link,
                _ => EntryKind.Other,
            };

            if (kind == EntryKind.File && name.EndsWith('/'))
            {
                kind = EntryKind.Directory;
            }

            var mtime = ParseNumber(header.AsSpan(136, 12));
            var entry = new ArchiveEntry(name, kind, kind == EntryKind.File ? size : 0, mtime > 0 && mtime < 253402300799 ? DateTimeOffset.FromUnixTimeSeconds(mtime).UtcDateTime : null)
            {
                IsStored = true,
                Handle = dataStart,
                Unsupported = type == 'S' ? "GNU sparse files are not supported" : null,
            };
            // A hard link to an earlier file of the same archive is that file's bytes under another
            // name, exactly what it becomes when extracted to a folder. Only entries already in this
            // archive are considered; nothing outside the archive is ever looked at.
            if (type == '1' && filesByName.TryGetValue(LinkKey(linkName), out var target))
            {
                entry = new ArchiveEntry(name, EntryKind.File, target.Size, entry.Modified ?? target.Modified)
                {
                    IsStored = true,
                    Handle = target.Handle,
                    Unsupported = target.Unsupported,
                };
            }

            if (entry.Kind == EntryKind.File)
            {
                filesByName[LinkKey(name)] = entry;
            }

            entries.Add(entry);
            if (entries.Count > context.MaxEntries)
            {
                throw new ArchiveFormatException($"Tar has more than {context.MaxEntries} entries.");
            }

            // Hard links and symlinks carry no data (POSIX: their size field is not a data length).
            pos = type is '1' or '2' ? dataStart : next;
        }

        return entries;
    }

    private static string LinkKey(string name)
    {
        var key = name.Replace('\\', '/');
        while (key.StartsWith("./", StringComparison.Ordinal))
        {
            key = key[2..];
        }

        return key.TrimStart('/');
    }

    private static string HeaderName(ReadOnlySpan<byte> header)
    {
        var name = CString(header[..100]);
        if (header.Slice(257, 5).SequenceEqual("ustar"u8))
        {
            var prefix = CString(header.Slice(345, 155));
            if (prefix.Length > 0)
            {
                name = prefix + "/" + name;
            }
        }

        return name;
    }

    private static string CString(ReadOnlySpan<byte> field)
    {
        var end = field.IndexOf((byte)0);
        var bytes = end < 0 ? field : field[..end];
        try
        {
            return new UTF8Encoding(false, true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.Latin1.GetString(bytes);
        }
    }

    private static string ReadString(IByteSource source, long offset, long size, ArchiveContext context)
    {
        if (size > context.MaxNameLength * 4)
        {
            throw new ArchiveFormatException("Tar long name is too long.");
        }

        var bytes = new byte[size];
        source.ReadExactlyAt(offset, bytes);
        return CString(bytes);
    }

    private static (string? Path, long? Size) ReadPax(IByteSource source, long offset, long size, ArchiveContext context)
    {
        if (size > 1024 * 1024)
        {
            throw new ArchiveFormatException("Tar pax header is too large.");
        }

        var bytes = new byte[size];
        source.ReadExactlyAt(offset, bytes);
        string? path = null;
        long? length = null;
        var p = 0;
        while (p < bytes.Length)
        {
            var space = Array.IndexOf(bytes, (byte)' ', p);
            if (space < 0 || !int.TryParse(Encoding.ASCII.GetString(bytes, p, space - p), NumberStyles.None, CultureInfo.InvariantCulture, out var recordLength) || recordLength <= 0 || p + recordLength > bytes.Length)
            {
                break;
            }

            var record = Encoding.UTF8.GetString(bytes, space + 1, p + recordLength - space - 2);
            var eq = record.IndexOf('=', StringComparison.Ordinal);
            if (eq > 0)
            {
                var key = record[..eq];
                var value = record[(eq + 1)..];
                if (key == "path" && value.Length <= context.MaxNameLength)
                {
                    path = value;
                }
                else if (key == "size" && long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed))
                {
                    length = parsed;
                }
            }

            p += recordLength;
        }

        return (path, length);
    }

    private static long ParseNumber(ReadOnlySpan<byte> field)
    {
        if ((field[0] & 0x80) != 0)
        {
            // GNU base-256 encoding for large values.
            long value = field[0] & 0x7F;
            for (var i = 1; i < field.Length; i++)
            {
                if (value > (long.MaxValue >> 8))
                {
                    throw new ArchiveFormatException("Tar number out of range.");
                }

                value = (value << 8) | field[i];
            }

            return value;
        }

        return ParseOctal(field);
    }

    private static long ParseOctal(ReadOnlySpan<byte> field)
    {
        long value = 0;
        var started = false;
        foreach (var c in field)
        {
            if (c is (byte)' ' or 0)
            {
                if (started)
                {
                    break;
                }

                continue;
            }

            if (c < (byte)'0' || c > (byte)'7')
            {
                return -1;
            }

            started = true;
            value = (value * 8) + (c - '0');
        }

        return value;
    }

    private static long Checksum(ReadOnlySpan<byte> header)
    {
        long sum = 0;
        for (var i = 0; i < Block; i++)
        {
            sum += i is >= 148 and < 156 ? ' ' : header[i];
        }

        return sum;
    }
}
