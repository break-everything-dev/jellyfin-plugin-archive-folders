using System;

namespace ArchiveFolders.Core.Compression;

/// <summary>Canonical Huffman decoder for MSB-first codes up to 20 bits (bzip2).</summary>
internal sealed class HuffmanMsb
{
    private const int MaxBits = 20;
    private readonly int[] _limit = new int[MaxBits + 2];
    private readonly int[] _base = new int[MaxBits + 2];
    private readonly int[] _perm;
    private readonly int _minLength;
    private readonly int _maxLength;

    public HuffmanMsb(ReadOnlySpan<byte> lengths)
    {
        _perm = new int[lengths.Length];
        _minLength = MaxBits;
        _maxLength = 0;
        foreach (var length in lengths)
        {
            _minLength = Math.Min(_minLength, length);
            _maxLength = Math.Max(_maxLength, length);
        }

        var p = 0;
        for (var len = _minLength; len <= _maxLength; len++)
        {
            for (var s = 0; s < lengths.Length; s++)
            {
                if (lengths[s] == len)
                {
                    _perm[p++] = s;
                }
            }
        }

        Span<int> count = stackalloc int[MaxBits + 2];
        foreach (var length in lengths)
        {
            count[length]++;
        }

        var code = 0;
        var index = 0;
        for (var len = _minLength; len <= _maxLength; len++)
        {
            _base[len] = index - code;
            code += count[len];
            index += count[len];
            _limit[len] = code - 1;
            code <<= 1;
        }
    }

    public int Decode(MsbBitReader reader)
    {
        var code = (int)reader.Bits(_minLength);
        var len = _minLength;
        while (code > _limit[len])
        {
            if (++len > _maxLength)
            {
                throw new ArchiveFormatException("Invalid bzip2 Huffman code.");
            }

            code = (code << 1) | (int)reader.Bits(1);
        }

        var index = _base[len] + code;
        if (index < 0 || index >= _perm.Length)
        {
            throw new ArchiveFormatException("Invalid bzip2 Huffman code.");
        }

        return _perm[index];
    }
}
