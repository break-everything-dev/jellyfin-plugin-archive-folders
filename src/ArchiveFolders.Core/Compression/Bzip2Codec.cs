using System;
using ArchiveFolders.Core.IO;

namespace ArchiveFolders.Core.Compression;

/// <summary>
/// bzip2 decoder. Every block is independent, so each block start found while decoding is
/// kept as a seek point (a few bytes each: bit offset, output offset). Concatenated streams
/// (pbzip2, lbzip2) are supported. Block CRCs are verified.
/// </summary>
internal sealed class Bzip2Codec : ISeekableCodec
{
    /// <summary>Upper bound of decoder memory: the 900 kB block as 4-byte permutation entries (tt),
    /// the output buffer (twice the block size) and tables.</summary>
    public const long SessionBytes = (900_000 * 6) + (256 * 1024);

    private readonly IByteSource _compressed;
    private readonly MemoryBudget _budget;
    private readonly SeekPointIndex<BlockPoint> _index;

    public Bzip2Codec(IByteSource compressed, MemoryBudget budget, long spacing)
    {
        _compressed = compressed;
        _budget = budget;
        _index = new SeekPointIndex<BlockPoint>(budget, spacing);
    }

    public long? KnownLength => null;

    public int SeekPointCount => _index.Count;

    public static bool Matches(ReadOnlySpan<byte> header)
        => header.Length >= 10 && header[0] == 'B' && header[1] == 'Z' && header[2] == 'h' && header[3] is >= (byte)'1' and <= (byte)'9'
           && header[4] == 0x31 && header[5] == 0x41 && header[6] == 0x59 && header[7] == 0x26 && header[8] == 0x53 && header[9] == 0x59;

    public IDecoderSession Open(long target)
    {
        var reservation = _budget.ReserveFixed(SessionBytes);
        try
        {
            var point = _index.Floor(target);
            return point is null ? new Session(this, reservation, 0, null) : new Session(this, reservation, point.OutputPosition, point);
        }
        catch
        {
            reservation.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        _index.Dispose();
        _compressed.Dispose();
    }

    private sealed record BlockPoint(long BitPosition, long OutputPosition, int BlockSize);

    private sealed class Session : IDecoderSession
    {
        private static readonly uint[] CrcTable = BuildCrcTable();
        private readonly Bzip2Codec _owner;
        private readonly MemoryBudget.Reservation _reservation;
        private readonly MsbBitReader _bits;
        private int _blockSize;
        private byte[] _block = [];
        private int[] _tt = [];
        private int _blockLength;
        private int _blockPos;
        private bool _end;

        public Session(Bzip2Codec owner, MemoryBudget.Reservation reservation, long position, BlockPoint? point)
        {
            _owner = owner;
            _reservation = reservation;
            Position = position;
            if (point is null)
            {
                _bits = new MsbBitReader(owner._compressed, 0);
                ReadStreamHeader();
            }
            else
            {
                _bits = new MsbBitReader(owner._compressed, point.BitPosition);
                _blockSize = point.BlockSize;
            }
        }

        public MemoryBudget.Reservation Reservation => _reservation;

        public long Position { get; private set; }

        public int Read(Span<byte> destination)
        {
            while (_blockPos >= _blockLength)
            {
                if (_end || !NextBlock())
                {
                    _end = true;
                    return 0;
                }
            }

            var n = Math.Min(destination.Length, _blockLength - _blockPos);
            _block.AsSpan(_blockPos, n).CopyTo(destination);
            _blockPos += n;
            Position += n;
            return n;
        }

        public void Dispose() => _reservation.Dispose();

        private static uint[] BuildCrcTable()
        {
            var table = new uint[256];
            for (uint i = 0; i < 256; i++)
            {
                var c = i << 24;
                for (var k = 0; k < 8; k++)
                {
                    c = (c & 0x80000000) != 0 ? (c << 1) ^ 0x04C11DB7 : c << 1;
                }

                table[i] = c;
            }

            return table;
        }

        private void ReadStreamHeader()
        {
            if (_bits.Bits(8) != 'B' || _bits.Bits(8) != 'Z' || _bits.Bits(8) != 'h')
            {
                throw new ArchiveFormatException("Not a bzip2 stream.");
            }

            var level = (int)_bits.Bits(8) - '0';
            if (level is < 1 or > 9)
            {
                throw new ArchiveFormatException("Invalid bzip2 block size.");
            }

            _blockSize = level * 100_000;
        }

        private bool NextBlock()
        {
            while (true)
            {
                var start = _bits.BitPosition;
                if (_bits.Available(48) < 48)
                {
                    return false;
                }

                var magic = ((ulong)_bits.Bits(24) << 24) | _bits.Bits(24);
                if (magic == 0x314159265359)
                {
                    if (Position > 0 && _owner._index.Wants(Position))
                    {
                        _owner._index.Add(Position, new BlockPoint(start, Position, _blockSize), 64);
                    }

                    DecodeBlock();
                    return true;
                }

                if (magic != 0x177245385090)
                {
                    throw new ArchiveFormatException("Corrupt bzip2 data (bad block signature).");
                }

                // End of stream: combined CRC, pad to a byte, maybe another stream follows.
                _bits.Bits(32);
                _bits.AlignToByte();
                if (_bits.Available(32) < 32 || _bits.PeekBits(24) != 0x425A68)
                {
                    return false;
                }

                ReadStreamHeader();
            }
        }

        private void DecodeBlock()
        {
            var expectedCrc = _bits.Bits(32);
            if (_bits.Bits(1) != 0)
            {
                throw new ArchiveFormatException("Randomised bzip2 blocks (bzip2 0.9.0) are not supported.");
            }

            var origPtr = (int)_bits.Bits(24);

            // Symbol map.
            var used = _bits.Bits(16);
            Span<byte> seqToUnseq = stackalloc byte[256];
            var inUse = 0;
            for (var i = 0; i < 16; i++)
            {
                if ((used & (0x8000u >> i)) == 0)
                {
                    continue;
                }

                var bits = _bits.Bits(16);
                for (var j = 0; j < 16; j++)
                {
                    if ((bits & (0x8000u >> j)) != 0)
                    {
                        seqToUnseq[inUse++] = (byte)((i * 16) + j);
                    }
                }
            }

            if (inUse == 0)
            {
                throw new ArchiveFormatException("Corrupt bzip2 block (no symbols).");
            }

            var alphaSize = inUse + 2;
            var groups = (int)_bits.Bits(3);
            var selectorCount = (int)_bits.Bits(15);
            if (groups is < 2 or > 6 || selectorCount < 1)
            {
                throw new ArchiveFormatException("Corrupt bzip2 block header.");
            }

            // Selectors, MTF coded.
            var selectors = new byte[selectorCount];
            Span<byte> groupMtf = stackalloc byte[6];
            for (var i = 0; i < groups; i++)
            {
                groupMtf[i] = (byte)i;
            }

            for (var i = 0; i < selectorCount; i++)
            {
                var j = 0;
                while (_bits.Bits(1) == 1)
                {
                    if (++j >= groups)
                    {
                        throw new ArchiveFormatException("Corrupt bzip2 selector.");
                    }
                }

                var value = groupMtf[j];
                for (; j > 0; j--)
                {
                    groupMtf[j] = groupMtf[j - 1];
                }

                groupMtf[0] = value;
                selectors[i] = value;
            }

            // Code lengths and decoding tables per group.
            var tables = new HuffmanMsb[groups];
            Span<byte> lengths = stackalloc byte[258];
            for (var g = 0; g < groups; g++)
            {
                var length = (int)_bits.Bits(5);
                for (var s = 0; s < alphaSize; s++)
                {
                    while (true)
                    {
                        if (length is < 1 or > 20)
                        {
                            throw new ArchiveFormatException("Corrupt bzip2 code length.");
                        }

                        if (_bits.Bits(1) == 0)
                        {
                            break;
                        }

                        length += _bits.Bits(1) == 0 ? 1 : -1;
                    }

                    lengths[s] = (byte)length;
                }

                tables[g] = new HuffmanMsb(lengths[..alphaSize]);
            }

            // Huffman + RLE2 + MTF decode into tt.
            // Kept for the session: a new 3.6 MB array per block was garbage the size of the block.
            if (_tt.Length < _blockSize)
            {
                _tt = new int[_blockSize];
            }

            var tt = _tt;
            Span<int> counts = stackalloc int[256];
            Span<byte> mtf = stackalloc byte[256];
            for (var i = 0; i < 256; i++)
            {
                mtf[i] = (byte)i;
            }

            var count = 0;
            var eob = inUse + 1;
            var groupIndex = 0;
            var groupLeft = 0;
            HuffmanMsb? table = null;
            var runLength = 0;
            var runWeight = 1;
            while (true)
            {
                if (groupLeft == 0)
                {
                    if (groupIndex >= selectorCount)
                    {
                        throw new ArchiveFormatException("Corrupt bzip2 block (selectors exhausted).");
                    }

                    table = tables[selectors[groupIndex++]];
                    groupLeft = 50;
                }

                groupLeft--;
                var symbol = table!.Decode(_bits);
                if (symbol <= 1)
                {
                    // RUNA / RUNB: bijective base-2 run of the front MTF symbol.
                    runLength += (symbol + 1) * runWeight;
                    runWeight <<= 1;
                    if (runLength > _blockSize)
                    {
                        throw new ArchiveFormatException("Corrupt bzip2 run.");
                    }

                    continue;
                }

                if (runLength > 0)
                {
                    if (count + runLength > _blockSize)
                    {
                        throw new ArchiveFormatException("bzip2 block overflow.");
                    }

                    var b = seqToUnseq[mtf[0]];
                    counts[b] += runLength;
                    tt.AsSpan(count, runLength).Fill(b);
                    count += runLength;
                    runLength = 0;
                    runWeight = 1;
                }

                if (symbol == eob)
                {
                    break;
                }

                var index = symbol - 1;
                var front = mtf[index];
                mtf[..index].CopyTo(mtf[1..]);
                mtf[0] = front;
                if (count >= _blockSize)
                {
                    throw new ArchiveFormatException("bzip2 block overflow.");
                }

                var value = seqToUnseq[front];
                counts[value]++;
                tt[count++] = value;
            }

            if (origPtr >= count)
            {
                throw new ArchiveFormatException("Corrupt bzip2 origin pointer.");
            }

            // Inverse BWT.
            Span<int> starts = stackalloc int[256];
            var sum = 0;
            for (var i = 0; i < 256; i++)
            {
                starts[i] = sum;
                sum += counts[i];
            }

            for (var i = 0; i < count; i++)
            {
                var b = tt[i] & 0xFF;
                tt[starts[b]++] |= i << 8;
            }

            // Walk the permutation and undo the initial RLE (4 equal bytes + count).
            if (_block.Length < _blockSize * 2)
            {
                _block = new byte[(_blockSize * 2) + 512];
            }

            var output = 0;
            var pos = tt[origPtr] >> 8;
            var last = -1;
            var same = 0;
            for (var i = 0; i < count; i++)
            {
                var entry = tt[pos];
                var b = entry & 0xFF;
                pos = entry >> 8;
                if (same == 4)
                {
                    EnsureBlock(output + b);
                    _block.AsSpan(output, b).Fill((byte)last);
                    output += b;
                    same = 0;
                    last = -1;
                    continue;
                }

                same = b == last ? same + 1 : 1;
                last = b;
                if (output >= _block.Length)
                {
                    EnsureBlock(output + 1);
                }

                _block[output++] = (byte)b;
            }

            var crc = 0xFFFFFFFFu;
            for (var i = 0; i < output; i++)
            {
                crc = (crc << 8) ^ CrcTable[(crc >> 24) ^ _block[i]];
            }

            if (~crc != expectedCrc)
            {
                throw new ArchiveFormatException("bzip2 block CRC mismatch (corrupt data).");
            }

            _blockLength = output;
            _blockPos = 0;
        }

        private void EnsureBlock(int size)
        {
            if (size > _block.Length)
            {
                if (size > 64 * 1024 * 1024)
                {
                    throw new ArchiveFormatException("bzip2 block expands beyond any valid size.");
                }

                Array.Resize(ref _block, Math.Max(size, _block.Length * 2));
            }
        }
    }
}
