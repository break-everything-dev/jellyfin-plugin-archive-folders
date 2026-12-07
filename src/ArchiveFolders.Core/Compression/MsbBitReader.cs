using System;
using ArchiveFolders.Core.IO;

namespace ArchiveFolders.Core.Compression;

/// <summary>MSB-first bit reader (bzip2 bit order) with an exact bit position.</summary>
internal sealed class MsbBitReader
{
    private const int BufferSize = 64 * 1024;
    private readonly IByteSource _source;
    private readonly byte[] _buffer = new byte[BufferSize];
    private long _bufferStart;
    private int _bufferLength;
    private int _bufferPos;
    private ulong _bits;
    private int _count;

    public MsbBitReader(IByteSource source, long bitPosition)
    {
        _source = source;
        _bufferStart = bitPosition / 8;
        var skip = (int)(bitPosition % 8);
        if (skip > 0)
        {
            Bits(skip);
        }
    }

    public long BitPosition => ((_bufferStart + _bufferPos) * 8) - _count;

    /// <summary>Buffers at least <paramref name="n"/> bits (n ≤ 48) unless the data ends, and returns how many are available.</summary>
    /// <param name="n">Bits wanted.</param>
    /// <returns>Bits available.</returns>
    public int Available(int n)
    {
        if (_count >= n)
        {
            return _count;
        }

        // Refill to more than 48 bits at once, so most calls return at the check above.
        while (_count <= 48)
        {
            if (_bufferPos >= _bufferLength && !Fill())
            {
                return _count;
            }

            _bits = (_bits << 8) | _buffer[_bufferPos++];
            _count += 8;
        }

        return _count;
    }

    public uint PeekBits(int n)
    {
        if (Available(n) < n)
        {
            throw new ArchiveFormatException("bzip2 data ended unexpectedly.");
        }

        return (uint)((_bits >> (_count - n)) & ((1UL << n) - 1));
    }

    public uint Bits(int n)
    {
        var value = PeekBits(n);
        _count -= n;
        return value;
    }

    /// <summary>The next <paramref name="n"/> bits; the caller made sure they are available.</summary>
    /// <param name="n">Bits (at most 32).</param>
    /// <returns>The bits.</returns>
    public uint PeekAvailable(int n) => (uint)((_bits >> (_count - n)) & ((1UL << n) - 1));

    /// <summary>Drops bits that were peeked and are available.</summary>
    /// <param name="n">Bits.</param>
    public void Skip(int n) => _count -= n;

    public void AlignToByte() => _count -= _count % 8;

    private bool Fill()
    {
        _bufferStart += _bufferLength;
        _bufferPos = 0;
        _bufferLength = Math.Max(0, _source.ReadAt(_bufferStart, _buffer));
        return _bufferLength > 0;
    }
}
