using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using ArchiveFolders.Core.IO;

namespace ArchiveFolders.Core.Formats;

/// <summary>Reads the block list of a single-stream xz file from its index (no decoding).</summary>
internal static class XzIndex
{
    private const int HeaderSize = 12;
    private const int FooterSize = 12;

    /// <summary>Reads the blocks and the check type, or null if the file is not one plain xz stream
    /// (stream padding, concatenated streams, or a damaged index): the caller then decodes from the start.</summary>
    /// <param name="source">The xz file.</param>
    /// <returns>The blocks in order and the check id, or null.</returns>
    public static (IReadOnlyList<Block> Blocks, byte CheckId)? Read(IByteSource source)
    {
        if (source.Length < HeaderSize + FooterSize + 8)
        {
            return null;
        }

        Span<byte> header = stackalloc byte[HeaderSize];
        source.ReadExactlyAt(0, header);
        Span<byte> footer = stackalloc byte[FooterSize];
        source.ReadExactlyAt(source.Length - FooterSize, footer);
        if (header[0] != 0xFD || header[1] != (byte)'7' || header[6] != 0 || footer[10] != (byte)'Y' || footer[11] != (byte)'Z'
            || footer[8] != header[6] || footer[9] != header[7])
        {
            return null;
        }

        var backward = ((long)BinaryPrimitives.ReadUInt32LittleEndian(footer[4..]) + 1) * 4;
        var indexStart = source.Length - FooterSize - backward;
        if (backward > 16 * 1024 * 1024 || indexStart < HeaderSize)
        {
            return null;
        }

        var index = new byte[backward];
        source.ReadExactlyAt(indexStart, index);
        if (index[0] != 0)
        {
            return null;
        }

        var p = 1;
        var records = ReadVarInt(index, ref p);
        if (records <= 0 || records > backward)
        {
            return null;
        }

        var blocks = new List<Block>((int)records);
        long compressed = HeaderSize;
        long uncompressed = 0;
        for (long r = 0; r < records; r++)
        {
            var unpadded = ReadVarInt(index, ref p);
            var size = ReadVarInt(index, ref p);
            if (unpadded <= 0 || size < 0)
            {
                return null;
            }

            blocks.Add(new Block(compressed, uncompressed, size));
            compressed += (unpadded + 3) & ~3L;
            uncompressed += size;
        }

        // The blocks must end exactly where the index starts, or this is not a plain single stream.
        return compressed == indexStart ? (blocks, header[7]) : null;
    }

    private static long ReadVarInt(byte[] data, ref int p)
    {
        long value = 0;
        for (var shift = 0; shift < 63; shift += 7)
        {
            if (p >= data.Length)
            {
                return -1;
            }

            var b = data[p++];
            value |= (long)(b & 0x7F) << shift;
            if ((b & 0x80) == 0)
            {
                return value;
            }
        }

        return -1;
    }

    /// <summary>One xz block.</summary>
    /// <param name="CompressedOffset">Offset of the block header in the file.</param>
    /// <param name="UncompressedOffset">Offset of the block's first byte in the uncompressed data.</param>
    /// <param name="UncompressedSize">Bytes the block decodes to.</param>
    internal sealed record Block(long CompressedOffset, long UncompressedOffset, long UncompressedSize);
}
