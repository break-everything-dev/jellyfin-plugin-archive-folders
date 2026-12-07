using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using ArchiveFolders.Core.Compression;
using ArchiveFolders.Core.Formats;
using ArchiveFolders.Core.Formats.SevenZip;
using ArchiveFolders.Core.IO;
using Xunit;

namespace ArchiveFolders.Core.Tests;

/// <summary>Stage 4: xz block and LZMA2 chunk seek points, against data the standard tools wrote.</summary>
public sealed class SeekPointTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("seekpoints-").FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public void Xz_WithSeveralBlocks_StartsAtTheBlockThatHoldsTheTarget()
    {
        var data = TestData.Mixed(6_000_000, 5);
        var packed = Tool(data, "data.xz", "xz -T2 --block-size=1MiB -c data > data.xz");
        var codec = HostDecoders.Xz(new MemorySource(packed), new ArchiveContext(new MemoryBudget(256L * 1024 * 1024)));

        Assert.IsType<XzBlockCodec>(codec);
        Assert.Equal(data.Length, codec.KnownLength);
        using (var late = codec.Open(5_500_000))
        {
            Assert.Equal(5L * 1024 * 1024, late.Position);
        }

        using var source = new DecodedByteSource(codec, data.Length);
        AssertRandomReadsEqual(data, source, 17);
    }

    [Fact]
    public void Xz_WithOneBlock_DecodesFromTheStartAndKnowsItsLength()
    {
        var data = TestData.Mixed(2_000_000, 6);
        var packed = Tool(data, "data.xz", "xz -c data > data.xz");
        var codec = HostDecoders.Xz(new MemorySource(packed), new ArchiveContext(new MemoryBudget(256L * 1024 * 1024)));

        Assert.IsType<StreamCodec>(codec);
        Assert.Equal(data.Length, codec.KnownLength);
        using var source = new DecodedByteSource(codec, data.Length);
        AssertRandomReadsEqual(data, source, 19);
    }

    [Fact]
    public void SevenZipLzma2_WithDictionaryResets_StartsAtTheLastResetBeforeTheTarget()
    {
        var data = TestData.Mixed(6_000_000, 8);
        var archive = Tool(data, "data.7z", "7z a -bso0 -bsp0 -m0=lzma2:c=1m -mmt=2 data.7z data >/dev/null");
        var context = new ArchiveContext(new MemoryBudget(256L * 1024 * 1024));
        var file = new MemorySource(archive);
        var entry = SevenZipHeaderReader.Read(file, context).Entries.Single(e => e.Kind == EntryKind.File);
        var folder = ((SevenZipFileLocation)entry.Handle!).Folder;
        var codec = SevenZipDecoders.Create(folder, new SliceByteSource(file, folder.PackOffset, folder.PackSize), context);

        var chunks = Assert.IsType<Lzma2ChunkCodec>(codec);
        using (var late = codec.Open(5_500_000))
        {
            Assert.Equal(5L * 1024 * 1024, late.Position);
        }

        Assert.True(chunks.ResetCount >= 6, "dictionary resets found: " + chunks.ResetCount);
        using var source = new DecodedByteSource(codec, data.Length);
        AssertRandomReadsEqual(data, source, 23);
    }

    [Fact]
    public void SevenZipLzma2_WithoutResets_StillDecodesFromTheStart()
    {
        var data = TestData.Mixed(2_000_000, 9);
        var archive = Tool(data, "data.7z", "7z a -bso0 -bsp0 -m0=lzma2 -mmt=1 data.7z data >/dev/null");
        var context = new ArchiveContext(new MemoryBudget(256L * 1024 * 1024));
        var file = new MemorySource(archive);
        var entry = SevenZipHeaderReader.Read(file, context).Entries.Single(e => e.Kind == EntryKind.File);
        var folder = ((SevenZipFileLocation)entry.Handle!).Folder;
        var codec = SevenZipDecoders.Create(folder, new SliceByteSource(file, folder.PackOffset, folder.PackSize), context);

        using (var late = codec.Open(1_500_000))
        {
            Assert.Equal(0, late.Position);
        }

        using var source = new DecodedByteSource(codec, data.Length);
        AssertRandomReadsEqual(data, source, 29);
    }

    private static void AssertRandomReadsEqual(byte[] data, IByteSource source, int seed)
    {
        var buffer = new byte[100_000];
        for (long pos = 0; pos < data.Length; pos += buffer.Length)
        {
            var n = source.ReadAt(pos, buffer);
            Assert.True(data.AsSpan((int)pos, n).SequenceEqual(buffer.AsSpan(0, n)), $"sequential mismatch at {pos}");
        }

        var random = new Random(seed);
        for (var i = 0; i < 60; i++)
        {
            var pos = random.NextInt64(0, data.Length);
            var len = random.Next(1, 70_000);
            var n = source.ReadAt(pos, buffer.AsSpan(0, len));
            Assert.Equal((int)Math.Min(len, data.Length - pos), n);
            Assert.True(data.AsSpan((int)pos, n).SequenceEqual(buffer.AsSpan(0, n)), $"mismatch at {pos}");
        }
    }

    private byte[] Tool(byte[] data, string output, string command)
    {
        File.WriteAllBytes(Path.Combine(_dir, "data"), data);
        using var process = Process.Start(new ProcessStartInfo("/bin/sh", ["-c", command]) { WorkingDirectory = _dir })!;
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, $"'{command}' failed (exit {process.ExitCode}); the test needs xz and 7z");
        return File.ReadAllBytes(Path.Combine(_dir, output));
    }
}
