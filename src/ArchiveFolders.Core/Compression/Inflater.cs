using System;
using ArchiveFolders.Core.IO;

namespace ArchiveFolders.Core.Compression;

/// <summary>
/// Raw deflate (RFC 1951) decoder that can be paused at block boundaries and resumed later
/// from a <see cref="DeflateCheckpoint"/> (bit position + the last 32 KiB of output).
/// This is what makes seeking inside compressed entries possible without a disk cache.
/// </summary>
internal sealed class Inflater
{
    public const int WindowSize = 32 * 1024;
    private const int WindowMask = WindowSize - 1;

    private static readonly ushort[] LengthBase = [3, 4, 5, 6, 7, 8, 9, 10, 11, 13, 15, 17, 19, 23, 27, 31, 35, 43, 51, 59, 67, 83, 99, 115, 131, 163, 195, 227, 258];
    private static readonly byte[] LengthExtra = [0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3, 4, 4, 4, 4, 5, 5, 5, 5, 0];
    private static readonly ushort[] DistBase = [1, 2, 3, 4, 5, 7, 9, 13, 17, 25, 33, 49, 65, 97, 129, 193, 257, 385, 513, 769, 1025, 1537, 2049, 3073, 4097, 6145, 8193, 12289, 16385, 24577];
    private static readonly byte[] DistExtra = [0, 0, 0, 0, 1, 1, 2, 2, 3, 3, 4, 4, 5, 5, 6, 6, 7, 7, 8, 8, 9, 9, 10, 10, 11, 11, 12, 12, 13, 13];
    private static readonly byte[] CodeLengthOrder = [16, 17, 18, 0, 8, 7, 9, 6, 10, 5, 11, 4, 12, 3, 13, 2, 14, 1, 15];
    private static readonly Huffman FixedLiteral = BuildFixedLiteral();
    private static readonly Huffman FixedDistance = BuildFixedDistance();

    private readonly BitReader _reader;
    private readonly byte[] _window = new byte[WindowSize];
    private long _windowFill;
    private State _state = State.Header;
    private bool _lastBlock;
    private int _storedLeft;
    private Huffman? _literal;
    private Huffman? _distance;
    private int _copyLeft;
    private int _copyDistance;

    /// <summary>Initializes a new instance of the <see cref="Inflater"/> class at the start of a deflate stream.</summary>
    /// <param name="compressed">Compressed data.</param>
    /// <param name="startBit">Bit offset of the first block header.</param>
    /// <param name="outputOffset">Uncompressed offset this stream starts at (for concatenated members).</param>
    public Inflater(IByteSource compressed, long startBit = 0, long outputOffset = 0)
    {
        _reader = new BitReader(compressed, startBit);
        OutputPosition = outputOffset;
    }

    /// <summary>Initializes a new instance of the <see cref="Inflater"/> class resuming from a checkpoint.</summary>
    /// <param name="compressed">The compressed.</param>
    /// <param name="checkpoint">The checkpoint.</param>
    public Inflater(IByteSource compressed, DeflateCheckpoint checkpoint)
    {
        _reader = new BitReader(compressed, checkpoint.BitPosition);
        checkpoint.Window.CopyTo(_window, 0);
        _windowFill = checkpoint.Window.Length;
        OutputPosition = checkpoint.OutputPosition;
    }

    private enum State
    {
        Header,
        Stored,
        Huffman,
        Done,
    }

    /// <summary>Gets the number of bytes produced so far (including any checkpoint offset).</summary>
    public long OutputPosition { get; private set; }

    /// <summary>Gets a value indicating whether the final block has been fully decoded.</summary>
    public bool Finished => _state == State.Done;

    /// <summary>Gets a value indicating whether the decoder sits exactly on a block boundary.</summary>
    public bool AtBlockBoundary => _state == State.Header && _copyLeft == 0 && !_lastBlock;

    /// <summary>Gets the reader, so a container format can read its trailer after the final block.</summary>
    public BitReader Reader => _reader;

    /// <summary>Captures a checkpoint. Only valid when <see cref="AtBlockBoundary"/> is true.</summary>
    /// <returns>The result.</returns>
    public DeflateCheckpoint Capture()
    {
        if (!AtBlockBoundary)
        {
            throw new InvalidOperationException("Checkpoints can only be taken at block boundaries.");
        }

        var size = (int)Math.Min(WindowSize, _windowFill);
        var window = new byte[size];
        var start = _windowFill - size;
        for (var i = 0; i < size; i++)
        {
            window[i] = _window[(int)((start + i) & WindowMask)];
        }

        return new DeflateCheckpoint(_reader.BitPosition, OutputPosition, window);
    }

    /// <summary>
    /// Decodes into <paramref name="destination"/>. Stops early at block boundaries when
    /// <paramref name="stopAtBlock"/> is true so the caller can take a checkpoint.
    /// </summary>
    /// <returns>Bytes produced; 0 at end of stream.</returns>
    /// <param name="destination">The destination.</param>
    /// <param name="stopAtBlock">The stop at block.</param>
    public int Read(Span<byte> destination, bool stopAtBlock = false)
    {
        var produced = 0;
        while (produced < destination.Length)
        {
            if (_copyLeft > 0)
            {
                var copied = CopyMatch(destination[produced..]);
                OutputPosition += copied;
                produced += copied;
                continue;
            }

            switch (_state)
            {
                case State.Done:
                    return produced;
                case State.Header:
                    if (_lastBlock)
                    {
                        _state = State.Done;
                        return produced;
                    }

                    if (stopAtBlock && produced > 0)
                    {
                        return produced;
                    }

                    ReadBlockHeader();
                    break;
                case State.Stored:
                    produced += ReadStored(destination[produced..]);
                    break;
                case State.Huffman:
                    produced += ReadHuffman(destination[produced..]);
                    break;
            }
        }

        return produced;
    }

    private static Huffman BuildFixedLiteral()
    {
        var lengths = new byte[288];
        lengths.AsSpan(0, 144).Fill(8);
        lengths.AsSpan(144, 112).Fill(9);
        lengths.AsSpan(256, 24).Fill(7);
        lengths.AsSpan(280, 8).Fill(8);
        return new Huffman(lengths);
    }

    private static Huffman BuildFixedDistance()
    {
        var lengths = new byte[30];
        lengths.AsSpan().Fill(5);
        return new Huffman(lengths);
    }

    private void ReadBlockHeader()
    {
        _lastBlock = _reader.Bits(1) == 1;
        var type = _reader.Bits(2);
        switch (type)
        {
            case 0:
                _reader.AlignToByte();
                var len = (int)_reader.Bits(16);
                var nlen = (int)_reader.Bits(16);
                if ((len ^ 0xFFFF) != nlen)
                {
                    throw new ArchiveFormatException("Corrupt stored block length.");
                }

                _storedLeft = len;
                _state = State.Stored;
                break;
            case 1:
                _literal = FixedLiteral;
                _distance = FixedDistance;
                _state = State.Huffman;
                break;
            case 2:
                ReadDynamicTables();
                _state = State.Huffman;
                break;
            default:
                throw new ArchiveFormatException("Invalid deflate block type.");
        }
    }

    private void ReadDynamicTables()
    {
        var hlit = (int)_reader.Bits(5) + 257;
        var hdist = (int)_reader.Bits(5) + 1;
        var hclen = (int)_reader.Bits(4) + 4;
        if (hlit > 286 || hdist > 30)
        {
            throw new ArchiveFormatException("Invalid dynamic Huffman header.");
        }

        Span<byte> codeLengths = stackalloc byte[19];
        for (var i = 0; i < hclen; i++)
        {
            codeLengths[CodeLengthOrder[i]] = (byte)_reader.Bits(3);
        }

        var codeLengthCode = new Huffman(codeLengths);
        var lengths = new byte[hlit + hdist];
        var n = 0;
        while (n < lengths.Length)
        {
            var symbol = codeLengthCode.Decode(_reader);
            if (symbol < 16)
            {
                lengths[n++] = (byte)symbol;
                continue;
            }

            int repeat;
            byte value = 0;
            if (symbol == 16)
            {
                if (n == 0)
                {
                    throw new ArchiveFormatException("Repeat with no previous length.");
                }

                value = lengths[n - 1];
                repeat = 3 + (int)_reader.Bits(2);
            }
            else if (symbol == 17)
            {
                repeat = 3 + (int)_reader.Bits(3);
            }
            else
            {
                repeat = 11 + (int)_reader.Bits(7);
            }

            if (n + repeat > lengths.Length)
            {
                throw new ArchiveFormatException("Code lengths overflow.");
            }

            lengths.AsSpan(n, repeat).Fill(value);
            n += repeat;
        }

        if (lengths[256] == 0)
        {
            throw new ArchiveFormatException("Missing end-of-block code.");
        }

        _literal = new Huffman(lengths.AsSpan(0, hlit));
        _distance = new Huffman(lengths.AsSpan(hlit, hdist));
    }

    private int ReadStored(Span<byte> destination)
    {
        if (_storedLeft == 0)
        {
            _state = State.Header;
            return 0;
        }

        var want = Math.Min(_storedLeft, destination.Length);
        var got = _reader.ReadBytes(destination[..want]);
        if (got == 0)
        {
            throw new ArchiveFormatException("Compressed data ended inside a stored block.");
        }

        for (var i = 0; i < got; i++)
        {
            _window[(int)(_windowFill++ & WindowMask)] = destination[i];
        }

        _storedLeft -= got;
        OutputPosition += got;
        if (_storedLeft == 0)
        {
            _state = State.Header;
        }

        return got;
    }

    private int ReadHuffman(Span<byte> destination)
    {
        var literal = _literal!;
        var distance = _distance!;
        var produced = 0;
        while (produced < destination.Length)
        {
            var symbol = literal.Decode(_reader);
            if (symbol < 256)
            {
                destination[produced++] = (byte)symbol;
                _window[(int)(_windowFill++ & WindowMask)] = (byte)symbol;
                continue;
            }

            if (symbol == 256)
            {
                _state = State.Header;
                break;
            }

            symbol -= 257;
            if (symbol >= 29)
            {
                throw new ArchiveFormatException("Invalid length symbol.");
            }

            var length = LengthBase[symbol] + (int)_reader.Bits(LengthExtra[symbol]);
            var distSymbol = distance.Decode(_reader);
            if (distSymbol >= 30)
            {
                throw new ArchiveFormatException("Invalid distance symbol.");
            }

            var dist = DistBase[distSymbol] + (int)_reader.Bits(DistExtra[distSymbol]);
            if (dist > _windowFill)
            {
                throw new ArchiveFormatException("Distance reaches before the start of the data.");
            }

            _copyLeft = length;
            _copyDistance = dist;
            produced += CopyMatch(destination[produced..]);
            if (_copyLeft > 0)
            {
                break;
            }
        }

        OutputPosition += produced;
        return produced;
    }

    private int CopyMatch(Span<byte> destination)
    {
        var n = Math.Min(_copyLeft, destination.Length);
        for (var i = 0; i < n; i++)
        {
            var b = _window[(int)((_windowFill - _copyDistance) & WindowMask)];
            _window[(int)(_windowFill++ & WindowMask)] = b;
            destination[i] = b;
        }

        _copyLeft -= n;
        return n;
    }
}
