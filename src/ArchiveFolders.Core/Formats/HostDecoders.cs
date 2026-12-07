using System;
using System.Buffers.Binary;
using System.Linq;
using System.Runtime.CompilerServices;
using ArchiveFolders.Core.Compression;
using ArchiveFolders.Core.IO;

namespace ArchiveFolders.Core.Formats;

/// <summary>
/// Decoders taken from SharpCompress. The plugin does not bundle SharpCompress (its RAR code
/// carries the unRAR licence, see docs/DEPENDENCIES.md); it uses the copy the host server already
/// loads. Every call site is isolated in a non-inlined method so a missing assembly is detected
/// by <see cref="Check"/> instead of failing the caller (R3.4).
/// </summary>
internal static class HostDecoders
{
    // The LZMA range decoder pulls its input one byte at a time: without a buffer every byte is a
    // separate read of the archive file (measured: about 1 MB/s on compressible data).
    private const int InputBuffer = 64 * 1024;

    /// <summary>Checks that a SharpCompress type can be loaded.</summary>
    /// <param name="typeName">Full type name.</param>
    /// <returns>Null if available, otherwise the reason.</returns>
    public static string? Check(string typeName)
    {
        try
        {
            // Test hook for the missing-dependency acceptance test (T8): the listed host types are
            // treated as absent, so the real check path and message are exercised.
            var hidden = Environment.GetEnvironmentVariable("ARCHIVEFOLDERS_TEST_MISSING_TYPES") ?? string.Empty;
            var isHidden = hidden.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Contains(typeName, StringComparer.Ordinal);
            return isHidden || Type.GetType(typeName + ", SharpCompress", throwOnError: false) is null
                ? $"its decoder {typeName} (SharpCompress, normally shipped with the server) is not available"
                : null;
        }
        catch (Exception ex) when (ex is System.IO.FileLoadException or System.IO.FileNotFoundException or BadImageFormatException)
        {
            return "SharpCompress could not be loaded: " + ex.Message;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static ISeekableCodec Xz(IByteSource compressed, ArchiveContext context)
    {
        var dictionary = XzDictionarySize(compressed);
        var index = XzIndex.Read(compressed);
        if (index is { Blocks.Count: > 1 } blocks)
        {
            return new XzBlockCodec(compressed, context.Budget, dictionary + (4L * 1024 * 1024) + InputBuffer, blocks.Blocks, blocks.CheckId);
        }

        return new StreamCodec(
            () => new SharpCompress.Compressors.Xz.XZStream(new System.IO.BufferedStream(compressed.AsStream(), InputBuffer)),
            context.Budget,
            dictionary + (4L * 1024 * 1024) + InputBuffer,
            index is { } single ? single.Blocks[0].UncompressedSize : null,
            compressed);
    }

    /// <summary>Starts an LZMA2 decoder at a chunk that resets the dictionary (see <see cref="SevenZip.Lzma2ChunkCodec"/>).</summary>
    /// <param name="packed">The packed stream.</param>
    /// <param name="props">The LZMA2 properties byte (dictionary size).</param>
    /// <param name="packedOffset">Offset of the chunk in the packed stream.</param>
    /// <param name="packedLeft">Packed bytes from there to the end.</param>
    /// <param name="unpackedLeft">Unpacked bytes from there to the end.</param>
    /// <returns>The decoded data from the chunk on.</returns>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static System.IO.Stream Lzma2From(IByteSource packed, byte props, long packedOffset, long packedLeft, long unpackedLeft)
    {
        var input = packed.AsStream();
        input.Position = packedOffset;
        return SharpCompress.Compressors.LZMA.LzmaStream.Create([props], new System.IO.BufferedStream(input, InputBuffer), packedLeft, unpackedLeft, false);
    }

    /// <summary>Opens one block of an xz file for decoding (see <see cref="XzBlockCodec"/>).</summary>
    /// <param name="compressed">The xz file.</param>
    /// <param name="offset">Offset of the block header.</param>
    /// <param name="checkId">The stream's check type (stream header).</param>
    /// <returns>The block's uncompressed data.</returns>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static System.IO.Stream XzBlock(IByteSource compressed, long offset, byte checkId)
    {
        var input = compressed.AsStream();
        input.Position = offset;
        var checkSize = checkId == 0 ? 0 : 4 << ((checkId - 1) / 3);
        return new SharpCompress.Compressors.Xz.XZBlock(new System.IO.BufferedStream(input, InputBuffer), (SharpCompress.Compressors.Xz.CheckType)checkId, checkSize);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static ISeekableCodec Zstd(IByteSource compressed, ArchiveContext context)
    {
        var (window, size) = ZstdFrameInfo(compressed);
        return new StreamCodec(
            () => new SharpCompress.Compressors.ZStandard.DecompressionStream(new System.IO.BufferedStream(compressed.AsStream(), InputBuffer)),
            context.Budget,
            window + (2L * 1024 * 1024) + InputBuffer,
            size,
            compressed);
    }

    private static long XzDictionarySize(IByteSource source)
    {
        // Stream header (12 bytes), then the first block header: size byte, flags, optional sizes, filters.
        Span<byte> header = stackalloc byte[64];
        var n = source.ReadAtLeastAt(12, header);
        if (n < 8 || header[0] == 0)
        {
            return 8L * 1024 * 1024;
        }

        var flags = header[1];
        var p = 2;
        if ((flags & 0x40) != 0)
        {
            p += VarIntLength(header[p..]);
        }

        if ((flags & 0x80) != 0)
        {
            p += VarIntLength(header[p..]);
        }

        // Filter flags: id (varint), props size (varint), props. LZMA2 is 0x21 with one props byte.
        var filters = (flags & 3) + 1;
        for (var f = 0; f < filters && p + 3 <= n; f++)
        {
            var id = header[p];
            var propsSize = header[p + 1];
            if (id == 0x21 && propsSize == 1)
            {
                var bits = header[p + 2] & 0x3F;
                return bits > 40 ? 64L * 1024 * 1024 * 64 : (2L | (bits & 1)) << ((bits / 2) + 11);
            }

            p += 2 + propsSize;
        }

        return 64L * 1024 * 1024;
    }

    private static (long Window, long? Size) ZstdFrameInfo(IByteSource source)
    {
        Span<byte> h = stackalloc byte[18];
        if (source.ReadAtLeastAt(0, h) < 6)
        {
            return (8L * 1024 * 1024, null);
        }

        var descriptor = h[4];
        var singleSegment = (descriptor & 0x20) != 0;
        var dictIdFlag = descriptor & 3;
        var fcsFlag = descriptor >> 6;
        var p = 5;
        long window = 8L * 1024 * 1024;
        if (!singleSegment)
        {
            var wd = h[p++];
            var exponent = wd >> 3;
            var windowBase = 1L << (10 + exponent);
            window = windowBase + ((windowBase / 8) * (wd & 7));
        }

        p += dictIdFlag switch { 0 => 0, 1 => 1, 2 => 2, _ => 4 };
        long? size = null;
        var fcsBytes = fcsFlag switch { 0 => singleSegment ? 1 : 0, 1 => 2, 2 => 4, _ => 8 };
        if (fcsBytes > 0 && p + fcsBytes <= h.Length)
        {
            var span = h.Slice(p, fcsBytes);
            size = fcsBytes switch
            {
                1 => span[0],
                2 => BinaryPrimitives.ReadUInt16LittleEndian(span) + 256,
                4 => BinaryPrimitives.ReadUInt32LittleEndian(span),
                _ => (long)BinaryPrimitives.ReadUInt64LittleEndian(span),
            };
        }

        if (singleSegment && size is { } s)
        {
            window = s;
        }

        // Only a single frame's size is the stream's size; a second frame makes it unknown.
        var checksum = (descriptor & 4) != 0;
        return (Math.Min(window, 2L * 1024 * 1024 * 1024), size is not null && FrameEnd(source, p + fcsBytes, checksum) == source.Length ? size : null);
    }

    private static long FrameEnd(IByteSource source, long position, bool checksum)
    {
        // Walk the block headers (3 bytes each) without decoding anything.
        Span<byte> header = stackalloc byte[3];
        while (true)
        {
            if (source.ReadAtLeastAt(position, header) < 3)
            {
                return -1;
            }

            var value = header[0] | (header[1] << 8) | (header[2] << 16);
            var last = (value & 1) != 0;
            var type = (value >> 1) & 3;
            var blockSize = value >> 3;
            position += 3 + (type == 1 ? 1 : blockSize);
            if (type == 3)
            {
                return -1;
            }

            if (last)
            {
                return position + (checksum ? 4 : 0);
            }
        }
    }

    private static int VarIntLength(ReadOnlySpan<byte> data)
    {
        var i = 0;
        while (i < data.Length && i < 9 && (data[i] & 0x80) != 0)
        {
            i++;
        }

        return i + 1;
    }
}
