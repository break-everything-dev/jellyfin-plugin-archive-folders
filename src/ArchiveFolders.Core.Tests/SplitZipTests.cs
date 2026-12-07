using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ArchiveFolders.Core.Compression;
using ArchiveFolders.Core.Formats;
using ArchiveFolders.Core.Mapping;
using Xunit;

namespace ArchiveFolders.Core.Tests;

/// <summary>
/// Split ZIP sets whose volumes end early (R3.7). Info-ZIP closes a volume before its size limit
/// rather than cut a record across volumes; seen in the regenerated zip-split fixture on 2026-12-07,
/// where "Sintel Test (2010).z10" is 43 bytes short of the others and 7z tests the set as good.
/// </summary>
public sealed class SplitZipTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("af-splitzip-").FullName;

    /// <inheritdoc />
    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public void VolumeThatEndsEarly_IsReadAcrossPieces()
    {
        var a = TestData.Mixed(1000, 1);
        var b = TestData.Mixed(1000, 2);
        WriteSet(a, b, truncateSecond: 0);
        var warnings = new List<string>();
        using var fs = new ArchiveFileSystem(new FormatRegistry(), new ArchiveContext(new MemoryBudget(64L << 20)), new ArchiveOptions(), warnings.Add);
        var tree = VirtualTree.Snapshot(_dir, fs);
        Assert.Empty(warnings);
        Assert.Equal(["Set/", "Set/a.bin", "Set/b.bin"], tree.Keys);
        Assert.Equal(VirtualTree.Hash(a), tree["Set/a.bin"]);
        Assert.Equal(VirtualTree.Hash(b), tree["Set/b.bin"]);
    }

    [Fact]
    public void TruncatedShortVolume_IsSkippedWithTheNameOfThePiece()
    {
        WriteSet(TestData.Mixed(1000, 1), TestData.Mixed(1000, 2), truncateSecond: 10);
        var warnings = new List<string>();
        using var fs = new ArchiveFileSystem(new FormatRegistry(), new ArchiveContext(new MemoryBudget(64L << 20)), new ArchiveOptions(), warnings.Add);
        var tree = VirtualTree.Snapshot(_dir, fs);
        Assert.Empty(tree);
        Assert.Contains(warnings, w => w.Contains("Set.z02", StringComparison.Ordinal) && w.Contains("truncated", StringComparison.Ordinal));
    }

    /// <summary>
    /// Writes Set.z01, Set.z02, Set.z03, Set.zip: stored entries a.bin and b.bin, volume limit 700
    /// bytes. a.bin runs from .z01 into .z02, and .z02 ends right after it (339 bytes, the split signature counted), the way
    /// Info-ZIP ends a volume early; b.bin starts .z03 and runs into .zip, which holds the directory.
    /// </summary>
    private void WriteSet(byte[] a, byte[] b, int truncateSecond)
    {
        var stream = new List<byte>();
        var volumes = new List<byte[]>();
        void Cut()
        {
            volumes.Add([.. stream]);
            stream.Clear();
        }

        void Put(ReadOnlySpan<byte> bytes, int limit)
        {
            foreach (var x in bytes)
            {
                if (stream.Count == limit)
                {
                    Cut();
                }

                stream.Add(x);
            }
        }

        var central = new List<byte>();
        var files = new[] { ("a.bin", a), ("b.bin", b) };
        stream.AddRange(BitConverter.GetBytes(0x08074b50u));
        for (var i = 0; i < files.Length; i++)
        {
            var (name, data) = files[i];
            if (i == 1)
            {
                Cut();
            }

            var disk = volumes.Count;
            var offset = stream.Count;
            var crc = ArchiveFolders.Core.IO.Crc32.Compute(data);
            Put(LocalHeader(name, data.Length, crc), 700);
            Put(data, 700);
            central.AddRange(CentralHeader(name, data.Length, crc, disk, offset));
        }

        var cdDisk = volumes.Count;
        var cdOffset = stream.Count;
        stream.AddRange(central);
        var end = new byte[22];
        BinaryPrimitives.WriteUInt32LittleEndian(end, 0x06054b50);
        BinaryPrimitives.WriteUInt16LittleEndian(end.AsSpan(4), (ushort)cdDisk);
        BinaryPrimitives.WriteUInt16LittleEndian(end.AsSpan(6), (ushort)cdDisk);
        BinaryPrimitives.WriteUInt16LittleEndian(end.AsSpan(8), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(end.AsSpan(10), 2);
        BinaryPrimitives.WriteUInt32LittleEndian(end.AsSpan(12), (uint)central.Count);
        BinaryPrimitives.WriteUInt32LittleEndian(end.AsSpan(16), (uint)cdOffset);
        stream.AddRange(end);
        Cut();

        Assert.Equal(4, volumes.Count);
        Assert.Equal(339, volumes[1].Length);
        for (var i = 0; i < volumes.Count; i++)
        {
            var bytes = volumes[i];
            if (i == 1 && truncateSecond > 0)
            {
                bytes = bytes[..^truncateSecond];
            }

            File.WriteAllBytes(Path.Combine(_dir, i == volumes.Count - 1 ? "Set.zip" : $"Set.z{i + 1:D2}"), bytes);
        }
    }

    private static byte[] LocalHeader(string name, int size, uint crc)
    {
        var h = new byte[30 + name.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(h, 0x04034b50);
        BinaryPrimitives.WriteUInt16LittleEndian(h.AsSpan(4), 10);
        BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(14), crc);
        BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(18), (uint)size);
        BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(22), (uint)size);
        BinaryPrimitives.WriteUInt16LittleEndian(h.AsSpan(26), (ushort)name.Length);
        name.Select(c => (byte)c).ToArray().CopyTo(h, 30);
        return h;
    }

    private static byte[] CentralHeader(string name, int size, uint crc, int disk, int offset)
    {
        var h = new byte[46 + name.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(h, 0x02014b50);
        BinaryPrimitives.WriteUInt16LittleEndian(h.AsSpan(4), 0x031E);
        BinaryPrimitives.WriteUInt16LittleEndian(h.AsSpan(6), 10);
        BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(16), crc);
        BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(20), (uint)size);
        BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(24), (uint)size);
        BinaryPrimitives.WriteUInt16LittleEndian(h.AsSpan(28), (ushort)name.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(h.AsSpan(34), (ushort)disk);
        BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(38), 0x81A40000u);
        BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(42), (uint)offset);
        name.Select(c => (byte)c).ToArray().CopyTo(h, 46);
        return h;
    }
}
