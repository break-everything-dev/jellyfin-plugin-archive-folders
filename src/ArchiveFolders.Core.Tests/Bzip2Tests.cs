using System;
using System.Diagnostics;
using System.IO;
using ArchiveFolders.Core.Compression;
using ArchiveFolders.Core.IO;
using Xunit;

namespace ArchiveFolders.Core.Tests;

/// <summary>The bzip2 decoder against what the bzip2 tool wrote (several blocks, random reads).</summary>
public sealed class Bzip2Tests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("bzip2-").FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    [Theory]
    [InlineData(1)]
    [InlineData(9)]
    public void Bzip2_DecodesWhatBzip2Wrote_AcrossBlocks(int level)
    {
        var data = TestData.Mixed(4_000_000, 11 + level);
        File.WriteAllBytes(Path.Combine(_dir, "data"), data);
        using (var process = Process.Start(new ProcessStartInfo("/bin/sh", ["-c", $"bzip2 -{level} -c data > data.bz2"]) { WorkingDirectory = _dir })!)
        {
            process.WaitForExit();
            Assert.True(process.ExitCode == 0, "the test needs the bzip2 tool");
        }

        var codec = new Bzip2Codec(new MemorySource(File.ReadAllBytes(Path.Combine(_dir, "data.bz2"))), new MemoryBudget(64L * 1024 * 1024), 256 * 1024);
        using var source = new DecodedByteSource(codec, data.Length);
        var buffer = new byte[100_000];
        for (long pos = 0; pos < data.Length; pos += buffer.Length)
        {
            var n = source.ReadAt(pos, buffer);
            Assert.True(data.AsSpan((int)pos, n).SequenceEqual(buffer.AsSpan(0, n)), $"sequential mismatch at {pos}");
        }

        Assert.True(codec.SeekPointCount >= 3, "block seek points: " + codec.SeekPointCount);
        var random = new Random(level);
        for (var i = 0; i < 60; i++)
        {
            var pos = random.NextInt64(0, data.Length);
            var len = random.Next(1, 70_000);
            var n = source.ReadAt(pos, buffer.AsSpan(0, len));
            Assert.Equal((int)Math.Min(len, data.Length - pos), n);
            Assert.True(data.AsSpan((int)pos, n).SequenceEqual(buffer.AsSpan(0, n)), $"mismatch at {pos}");
        }
    }
}
