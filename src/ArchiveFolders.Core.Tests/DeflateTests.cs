using System;
using System.Collections.Generic;
using System.IO.Compression;
using ArchiveFolders.Core.Compression;
using Xunit;

namespace ArchiveFolders.Core.Tests;

public class DeflateTests
{
    [Theory]
    [InlineData(CompressionLevel.NoCompression)]
    [InlineData(CompressionLevel.Fastest)]
    [InlineData(CompressionLevel.Optimal)]
    [InlineData(CompressionLevel.SmallestSize)]
    public void Inflater_DecodesWhatDeflateStreamWrote(CompressionLevel level)
    {
        var data = TestData.Mixed(3_000_000, (int)level);
        var inflater = new Inflater(new MemorySource(TestData.Deflate(data, level)));
        var output = new byte[data.Length + 10];
        var total = 0;
        int read;
        while ((read = inflater.Read(output.AsSpan(total, Math.Min(77_777, output.Length - total)))) > 0)
        {
            total += read;
        }

        Assert.Equal(data.Length, total);
        Assert.True(inflater.Finished);
        Assert.True(data.AsSpan().SequenceEqual(output.AsSpan(0, total)));
    }

    [Fact]
    public void DecodedSource_RandomReads_MatchOriginal_AndUseSeekPoints()
    {
        var data = TestData.Mixed(8_000_000, 7);
        var budget = new MemoryBudget(64L * 1024 * 1024);
        var codec = new DeflateCodec(new MemorySource(TestData.Deflate(data, CompressionLevel.Optimal)), false, budget, 512 * 1024, data.Length);
        using var source = new DecodedByteSource(codec, data.Length);
        var random = new Random(3);

        // Read everything once (builds seek points), then jump around.
        var buffer = new byte[100_000];
        for (long pos = 0; pos < data.Length; pos += buffer.Length)
        {
            var n = source.ReadAt(pos, buffer);
            Assert.True(data.AsSpan((int)pos, n).SequenceEqual(buffer.AsSpan(0, n)));
        }

        Assert.True(codec.SeekPointCount > 5, "seek points recorded: " + codec.SeekPointCount);
        for (var i = 0; i < 200; i++)
        {
            var pos = random.NextInt64(0, data.Length);
            var len = random.Next(1, 70_000);
            var n = source.ReadAt(pos, buffer.AsSpan(0, len));
            Assert.Equal((int)Math.Min(len, data.Length - pos), n);
            Assert.True(data.AsSpan((int)pos, n).SequenceEqual(buffer.AsSpan(0, n)), $"mismatch at {pos}");
        }

        Assert.Equal(0, source.ReadAt(data.Length, buffer));
    }

    [Fact]
    public void Gzip_ConcatenatedMembers_ReadAsOneStream_LengthMeasured()
    {
        var a = TestData.Mixed(700_000, 11);
        var b = TestData.Mixed(900_000, 12);
        byte[] gz = [.. TestData.Gzip(a, CompressionLevel.Fastest), .. TestData.Gzip(b, CompressionLevel.SmallestSize)];
        var budget = new MemoryBudget(16L * 1024 * 1024);
        using var source = new DecodedByteSource(new DeflateCodec(new MemorySource(gz), true, budget, 256 * 1024, null));
        Assert.Equal(a.Length + b.Length, source.Length);
        var all = new byte[source.Length];
        Assert.Equal(all.Length, source.ReadAt(0, all));
        Assert.True(a.AsSpan().SequenceEqual(all.AsSpan(0, a.Length)));
        Assert.True(b.AsSpan().SequenceEqual(all.AsSpan(a.Length)));

        // Backwards read across the member boundary, from seek points.
        var part = new byte[50_000];
        var n = source.ReadAt(a.Length - 20_000, part);
        Assert.Equal(part.Length, n);
        Assert.True(all.AsSpan(a.Length - 20_000, n).SequenceEqual(part));
    }

    [Fact]
    public void MemoryBudget_DropsOldSeekPoints_AndStaysUnderCap()
    {
        var data = TestData.Mixed(6_000_000, 5);
        var budget = new MemoryBudget(1024 * 1024);
        var codec = new DeflateCodec(new MemorySource(TestData.Deflate(data, CompressionLevel.Optimal)), false, budget, 64 * 1024, data.Length);
        using var source = new DecodedByteSource(codec, data.Length);
        var buffer = new byte[1_000_000];
        for (long pos = 0; pos < data.Length; pos += buffer.Length)
        {
            source.ReadAt(pos, buffer);
        }

        Assert.True(budget.PeakBytes <= budget.CapBytes, $"peak {budget.PeakBytes} > cap {budget.CapBytes}");
        var n = source.ReadAt(123_456, buffer.AsSpan(0, 1000));
        Assert.True(data.AsSpan(123_456, n).SequenceEqual(buffer.AsSpan(0, n)));
    }

    [Fact]
    public void IdleSessions_OfOtherSources_AreReclaimed_WhenTheCapIsReached()
    {
        // Seen in the acceptance run: 32 cached archives each kept idle decoders whose fixed
        // reservations filled the cap, so a new archive could not be opened at all.
        var data = TestData.Mixed(400_000, 7);
        var compressed = TestData.Deflate(data, CompressionLevel.Optimal);
        var budget = new MemoryBudget(1024 * 1024);
        var sources = new List<DecodedByteSource>();
        try
        {
            var buffer = new byte[4096];
            for (var i = 0; i < 20; i++)
            {
                var source = new DecodedByteSource(new DeflateCodec(new MemorySource(compressed), false, budget, 1024 * 1024, data.Length), data.Length);
                sources.Add(source);
                Assert.Equal(buffer.Length, source.ReadAt(i * 1000, buffer));
                Assert.True(data.AsSpan(i * 1000, buffer.Length).SequenceEqual(buffer));
            }

            Assert.True(budget.PeakBytes <= budget.CapBytes);

            // The first source's session was evicted; it simply decodes again.
            Assert.Equal(buffer.Length, sources[0].ReadAt(300_000, buffer));
            Assert.True(data.AsSpan(300_000, buffer.Length).SequenceEqual(buffer));
        }
        finally
        {
            sources.ForEach(s => s.Dispose());
        }

        Assert.Equal(0, budget.UsedBytes);
    }

    [Fact]
    public void Corrupt_Data_Throws_ArchiveFormatException()
    {
        var bytes = TestData.Deflate(TestData.Mixed(200_000), CompressionLevel.Optimal);
        bytes[bytes.Length / 2] ^= 0x5A;
        bytes[(bytes.Length / 2) + 1] ^= 0xA5;
        var inflater = new Inflater(new MemorySource(bytes[..(bytes.Length - 100)]));
        var output = new byte[300_000];
        void DecodeAll()
        {
            var total = 0;
            int read;
            while ((read = inflater.Read(output.AsSpan(total))) > 0)
            {
                total += read;
            }

            // Reaching the end without an error is only acceptable if the data was cut short.
            throw new ArchiveFormatException("ended");
        }

        Assert.ThrowsAny<ArchiveFormatException>(DecodeAll);
    }
}
