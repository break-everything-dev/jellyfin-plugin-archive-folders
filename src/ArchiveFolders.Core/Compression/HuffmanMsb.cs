using System;

namespace ArchiveFolders.Core.Compression;

/// <summary>Canonical Huffman decoder for MSB-first codes up to 20 bits (bzip2).</summary>
internal sealed class HuffmanMsb
{
    private const int MaxBits = 20;

    // Codes up to this length are decoded with one table lookup on the next bits.
    private const int LookupBits = 10;
    private readonly int[] _lookup = new int[1 << LookupBits];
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

        // Lookup entries: symbol << 5 | length, or -1 where the code is longer than LookupBits.
        Array.Fill(_lookup, -1);
        for (var len = _minLength; len <= Math.Min(_maxLength, LookupBits); len++)
        {
            var next = (_limit[len] - count[len] + 1) << (LookupBits - len);
            for (var s = 0; s < lengths.Length; s++)
            {
                if (lengths[s] != len)
                {
                    continue;
                }

                var span = 1 << (LookupBits - len);
                if (next < 0 || next + span > _lookup.Length)
                {
                    throw new ArchiveFormatException("Invalid bzip2 Huffman code lengths.");
                }

                _lookup.AsSpan(next, span).Fill((s << 5) | len);
                next += span;
            }
        }
    }

    public int Decode(MsbBitReader reader)
    {
        if (reader.Available(LookupBits) >= LookupBits)
        {
            var entry = _lookup[reader.PeekAvailable(LookupBits)];
            if (entry >= 0)
            {
                reader.Skip(entry & 31);
                return entry >> 5;
            }
        }

        return DecodeSlow(reader);
    }

    private int DecodeSlow(MsbBitReader reader)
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
