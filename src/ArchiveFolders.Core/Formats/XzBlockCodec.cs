using System;
using System.Collections.Generic;
using System.IO;
using ArchiveFolders.Core.Compression;
using ArchiveFolders.Core.IO;

namespace ArchiveFolders.Core.Formats;

/// <summary>
/// xz with several blocks (made by <c>xz -T</c>, pixz, pxz and others): every block decodes on its
/// own, and the index at the end of the file gives each block's place in both the compressed and
/// the uncompressed data. A session starts at the block that holds the target instead of at the
/// start of the file. The blocks are decoded by the server's SharpCompress (<c>XZBlock</c>).
/// </summary>
internal sealed class XzBlockCodec : ISeekableCodec
{
    private readonly IByteSource _compressed;
    private readonly MemoryBudget _budget;
    private readonly long _sessionBytes;
    private readonly IReadOnlyList<XzIndex.Block> _blocks;
    private readonly byte _checkId;

    public XzBlockCodec(IByteSource compressed, MemoryBudget budget, long sessionBytes, IReadOnlyList<XzIndex.Block> blocks, byte checkId)
    {
        _compressed = compressed;
        _budget = budget;
        _sessionBytes = sessionBytes;
        _blocks = blocks;
        _checkId = checkId;
        var last = blocks[^1];
        KnownLength = last.UncompressedOffset + last.UncompressedSize;
    }

    public long? KnownLength { get; }

    public IDecoderSession Open(long target)
    {
        var reservation = _budget.ReserveFixed(_sessionBytes);
        try
        {
            return new Session(this, BlockAt(target), reservation);
        }
        catch
        {
            reservation.Dispose();
            throw;
        }
    }

    public void Dispose() => _compressed.Dispose();

    private int BlockAt(long target)
    {
        int lo = 0, hi = _blocks.Count - 1;
        while (lo < hi)
        {
            var mid = (lo + hi + 1) / 2;
            if (_blocks[mid].UncompressedOffset <= target)
            {
                lo = mid;
            }
            else
            {
                hi = mid - 1;
            }
        }

        return lo;
    }

    private sealed class Session : IDecoderSession
    {
        private readonly XzBlockCodec _owner;
        private int _block;
        private Stream? _stream;

        public Session(XzBlockCodec owner, int block, MemoryBudget.Reservation reservation)
        {
            _owner = owner;
            _block = block;
            Reservation = reservation;
            Position = owner._blocks[block].UncompressedOffset;
        }

        public MemoryBudget.Reservation Reservation { get; }

        public long Position { get; private set; }

        public int Read(Span<byte> destination)
        {
            while (true)
            {
                if (_stream is null)
                {
                    if (_block >= _owner._blocks.Count)
                    {
                        return 0;
                    }

                    _stream = HostDecoders.XzBlock(_owner._compressed, _owner._blocks[_block].CompressedOffset, _owner._checkId);
                }

                int read;
                try
                {
                    read = _stream.Read(destination);
                }
                catch (Exception ex) when (ex is not ArchiveFormatException and not OutOfMemoryException)
                {
                    throw new ArchiveFormatException("Decoding failed: " + ex.Message, ex);
                }

                if (read > 0)
                {
                    Position += read;
                    return read;
                }

                var expectedEnd = _owner._blocks[_block].UncompressedOffset + _owner._blocks[_block].UncompressedSize;
                if (Position != expectedEnd)
                {
                    throw new ArchiveFormatException("Corrupt xz data (a block is shorter than the index says).");
                }

                _stream.Dispose();
                _stream = null;
                _block++;
            }
        }

        public void Dispose()
        {
            _stream?.Dispose();
            Reservation.Dispose();
        }
    }
}
