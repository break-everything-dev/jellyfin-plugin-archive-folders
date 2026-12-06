using System;
using ArchiveFolders.Core.IO;

namespace ArchiveFolders.Core.Compression;

/// <summary>
/// LSB-first bit reader over a byte source (deflate bit order), with an exact bit position
/// so that a decoder can be stopped and resumed at any block boundary.
/// </summary>
internal sealed class BitReader
{
    private const int BufferSize = 64 * 1024;
    private readonly IByteSource _source;
    private readonly byte[] _buffer = new byte[BufferSize];
    private long _bufferStart;
    private int _bufferLength;
    private int _bufferPos;
    private ulong _bits;
    private int _count;

    public BitReader(IByteSource source, long bitPosition)
    {
        _source = source;
        SeekBits(bitPosition);
    }

    /// <summary>Gets the bit position of the next unread bit.</summary>
    public long BitPosition => ((_bufferStart + _bufferPos) * 8) - _count;

    /// <summary>Gets the byte position of the next unread whole byte (after <see cref="AlignToByte"/>).</summary>
    public long BytePosition => _bufferStart + _bufferPos - (_count / 8);

    public void SeekBits(long bitPosition)
    {
        _bufferStart = bitPosition / 8;
        _bufferLength = 0;
        _bufferPos = 0;
        _bits = 0;
        _count = 0;
        var skip = (int)(bitPosition % 8);
        if (skip > 0)
        {
            Need(skip);
            Drop(skip);
        }
    }

    /// <summary>Ensures at least <paramref name="n"/> (≤ 56) bits are buffered.</summary>
    /// <param name="n">The n.</param>
    public void Need(int n)
    {
        while (_count < n)
        {
            if (_bufferPos >= _bufferLength && !Fill())
            {
                throw new ArchiveFormatException("Compressed data ended unexpectedly.");
            }

            _bits |= (ulong)_buffer[_bufferPos++] << _count;
            _count += 8;
        }
    }

    /// <summary>Tries to buffer up to <paramref name="n"/> bits; returns how many are available.</summary>
    /// <param name="n">The n.</param>
    /// <returns>The result.</returns>
    public int TryNeed(int n)
    {
        while (_count < n)
        {
            if (_bufferPos >= _bufferLength && !Fill())
            {
                return _count;
            }

            _bits |= (ulong)_buffer[_bufferPos++] << _count;
            _count += 8;
        }

        return _count;
    }

    public uint Peek(int n) => (uint)(_bits & ((1UL << n) - 1));

    public void Drop(int n)
    {
        _bits >>= n;
        _count -= n;
    }

    public uint Bits(int n)
    {
        if (n == 0)
        {
            return 0;
        }

        Need(n);
        var value = Peek(n);
        Drop(n);
        return value;
    }

    public void AlignToByte() => Drop(_count % 8);

    /// <summary>Copies whole bytes (must be byte aligned).</summary>
    /// <param name="destination">The destination.</param>
    /// <returns>The result.</returns>
    public int ReadBytes(Span<byte> destination)
    {
        var done = 0;
        while (_count >= 8 && done < destination.Length)
        {
            destination[done++] = (byte)_bits;
            Drop(8);
        }

        while (done < destination.Length)
        {
            if (_bufferPos >= _bufferLength && !Fill())
            {
                break;
            }

            var n = Math.Min(_bufferLength - _bufferPos, destination.Length - done);
            _buffer.AsSpan(_bufferPos, n).CopyTo(destination[done..]);
            _bufferPos += n;
            done += n;
        }

        return done;
    }

    private bool Fill()
    {
        _bufferStart += _bufferLength;
        _bufferPos = 0;
        _bufferLength = _source.ReadAt(_bufferStart, _buffer);
        if (_bufferLength < 0)
        {
            _bufferLength = 0;
        }

        return _bufferLength > 0;
    }
}
