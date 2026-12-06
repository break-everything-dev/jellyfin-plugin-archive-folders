using System;

namespace ArchiveFolders.Core.Compression;

/// <summary>
/// Canonical Huffman decoding table for LSB-first bit streams (deflate).
/// Entry = (symbol &lt;&lt; 4) | codeLength; 0 means invalid code.
/// </summary>
internal sealed class Huffman
{
    private readonly int[] _table;

    public Huffman(ReadOnlySpan<byte> lengths)
    {
        var maxLength = 0;
        Span<int> count = stackalloc int[16];
        foreach (var length in lengths)
        {
            if (length > 15)
            {
                throw new ArchiveFormatException("Invalid Huffman code length.");
            }

            count[length]++;
            maxLength = Math.Max(maxLength, length);
        }

        count[0] = 0;
        MaxLength = Math.Max(maxLength, 1);
        _table = new int[1 << MaxLength];

        // Check for an over-subscribed code (incomplete codes are allowed by deflate).
        var left = 1;
        for (var len = 1; len <= 15; len++)
        {
            left = (left << 1) - count[len];
            if (left < 0)
            {
                throw new ArchiveFormatException("Over-subscribed Huffman code.");
            }
        }

        Span<int> next = stackalloc int[16];
        var code = 0;
        for (var len = 1; len <= 15; len++)
        {
            code = (code + count[len - 1]) << 1;
            next[len] = code;
        }

        for (var symbol = 0; symbol < lengths.Length; symbol++)
        {
            int len = lengths[symbol];
            if (len == 0)
            {
                continue;
            }

            var reversed = Reverse(next[len]++, len);
            var entry = (symbol << 4) | len;
            for (var fill = reversed; fill < _table.Length; fill += 1 << len)
            {
                _table[fill] = entry;
            }
        }
    }

    public int MaxLength { get; }

    public int Decode(BitReader reader)
    {
        var available = reader.TryNeed(MaxLength);
        var entry = _table[reader.Peek(Math.Min(available, MaxLength))];
        var len = entry & 15;
        if (len == 0 || len > available)
        {
            throw new ArchiveFormatException("Invalid Huffman code in compressed data.");
        }

        reader.Drop(len);
        return entry >> 4;
    }

    private static int Reverse(int code, int length)
    {
        var result = 0;
        for (var i = 0; i < length; i++)
        {
            result = (result << 1) | (code & 1);
            code >>= 1;
        }

        return result;
    }
}
