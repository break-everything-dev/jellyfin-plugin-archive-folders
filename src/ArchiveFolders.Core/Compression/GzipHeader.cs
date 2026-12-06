using System;
using ArchiveFolders.Core.IO;

namespace ArchiveFolders.Core.Compression;

/// <summary>Parses a gzip member header (RFC 1952).</summary>
internal static class GzipHeader
{
    /// <summary>Parses the header at <paramref name="offset"/> and returns the offset of the deflate data.</summary>
    /// <param name="source">The source.</param>
    /// <param name="offset">The offset.</param>
    /// <returns>The result.</returns>
    public static long Parse(IByteSource source, long offset)
    {
        Span<byte> header = stackalloc byte[10];
        source.ReadExactlyAt(offset, header);
        if (header[0] != 0x1F || header[1] != 0x8B || header[2] != 8)
        {
            throw new ArchiveFormatException("Not a gzip stream.");
        }

        var flags = header[3];
        var pos = offset + 10;
        Span<byte> two = stackalloc byte[2];
        if ((flags & 4) != 0)
        {
            source.ReadExactlyAt(pos, two);
            pos += 2 + (two[0] | (two[1] << 8));
        }

        if ((flags & 8) != 0)
        {
            pos = SkipZeroTerminated(source, pos);
        }

        if ((flags & 16) != 0)
        {
            pos = SkipZeroTerminated(source, pos);
        }

        if ((flags & 2) != 0)
        {
            pos += 2;
        }

        return pos;
    }

    /// <summary>Reads the original file name (FNAME) if present.</summary>
    /// <param name="source">The source.</param>
    /// <returns>The result.</returns>
    public static string? ReadName(IByteSource source)
    {
        Span<byte> header = stackalloc byte[10];
        if (source.ReadAtLeastAt(0, header) < 10 || header[0] != 0x1F || header[1] != 0x8B || (header[3] & 8) == 0)
        {
            return null;
        }

        long pos = 10;
        Span<byte> two = stackalloc byte[2];
        if ((header[3] & 4) != 0)
        {
            source.ReadExactlyAt(pos, two);
            pos += 2 + (two[0] | (two[1] << 8));
        }

        var bytes = new byte[1024];
        var n = source.ReadAtLeastAt(pos, bytes);
        var end = Array.IndexOf(bytes, (byte)0, 0, n);
        return end <= 0 ? null : System.Text.Encoding.Latin1.GetString(bytes, 0, end);
    }

    private static long SkipZeroTerminated(IByteSource source, long pos)
    {
        Span<byte> one = stackalloc byte[1];
        for (var i = 0; i < 65536; i++)
        {
            source.ReadExactlyAt(pos++, one);
            if (one[0] == 0)
            {
                return pos;
            }
        }

        throw new ArchiveFormatException("Unterminated gzip header field.");
    }
}
