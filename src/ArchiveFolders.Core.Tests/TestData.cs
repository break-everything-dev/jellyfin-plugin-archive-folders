using System;
using System.IO;
using System.IO.Compression;
using ArchiveFolders.Core.IO;

namespace ArchiveFolders.Core.Tests;

/// <summary>Shared helpers: deterministic test data and in-memory sources.</summary>
internal static class TestData
{
    /// <summary>Gets the fixtures root (scripts/make-fixtures.sh output).</summary>
    public static string FixturesRoot => Environment.GetEnvironmentVariable("JF_FIXTURES") ?? "/tmp/jf-fixtures";

    /// <summary>
    /// Gets a value indicating whether the fixtures were made without RARLAB's rar on purpose
    /// (AF_NO_RAR=1, as in the project's CI): the RAR cases built on them are left out then, and
    /// RarCollectionTests covers reading RAR. Without that setting a missing RAR fixture fails the run.
    /// </summary>
    public static bool WithoutRar => Environment.GetEnvironmentVariable("AF_NO_RAR") == "1";

    public static byte[] Mixed(int length, int seed = 1)
    {
        // Half compressible text-like data, half random, so both stored and Huffman blocks appear.
        var random = new Random(seed);
        var data = new byte[length];
        var i = 0;
        while (i < length)
        {
            var run = Math.Min(length - i, random.Next(1, 5000));
            if (random.Next(2) == 0)
            {
                random.NextBytes(data.AsSpan(i, run));
            }
            else
            {
                for (var k = 0; k < run; k++)
                {
                    data[i + k] = (byte)"the quick brown fox jumps over the lazy dog "[(i + k) % 44];
                }
            }

            i += run;
        }

        return data;
    }

    public static byte[] Deflate(byte[] data, CompressionLevel level)
    {
        using var output = new MemoryStream();
        using (var deflate = new DeflateStream(output, level, leaveOpen: true))
        {
            deflate.Write(data);
        }

        return output.ToArray();
    }

    public static byte[] Gzip(byte[] data, CompressionLevel level)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, level, leaveOpen: true))
        {
            gzip.Write(data);
        }

        return output.ToArray();
    }
}

/// <summary>An in-memory byte source.</summary>
internal sealed class MemorySource : IByteSource
{
    private readonly byte[] _data;

    public MemorySource(byte[] data) => _data = data;

    public long Length => _data.Length;

    public int ReadAt(long position, Span<byte> buffer)
    {
        if (position >= _data.Length)
        {
            return 0;
        }

        var n = (int)Math.Min(buffer.Length, _data.Length - position);
        _data.AsSpan((int)position, n).CopyTo(buffer);
        return n;
    }

    public void Dispose()
    {
    }
}
