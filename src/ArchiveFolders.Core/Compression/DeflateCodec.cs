using System;
using ArchiveFolders.Core.IO;

namespace ArchiveFolders.Core.Compression;

/// <summary>
/// Seekable raw deflate (zip method 8) and gzip (RFC 1952, including concatenated members).
/// Seek points are taken at deflate block boundaries while decoding and kept in memory.
/// </summary>
internal sealed class DeflateCodec : ISeekableCodec
{
    /// <summary>Approximate memory per decoder session (window, bit buffer, tables).</summary>
    public const long SessionBytes = 160 * 1024;

    private readonly IByteSource _compressed;
    private readonly bool _gzip;
    private readonly MemoryBudget _budget;
    private readonly SeekPointIndex<DeflateCheckpoint> _index;
    private readonly long _firstBlockBit;

    public DeflateCodec(IByteSource compressed, bool gzip, MemoryBudget budget, long seekPointSpacing, long? knownLength)
    {
        _compressed = compressed;
        _gzip = gzip;
        _budget = budget;
        KnownLength = knownLength;
        _index = new SeekPointIndex<DeflateCheckpoint>(budget, seekPointSpacing);
        _firstBlockBit = gzip ? GzipHeader.Parse(compressed, 0) * 8 : 0;
    }

    public long? KnownLength { get; }

    /// <summary>Gets the number of seek points currently held.</summary>
    public int SeekPointCount => _index.Count;

    public IDecoderSession Open(long target)
    {
        var reservation = _budget.ReserveFixed(SessionBytes);
        try
        {
            var point = _index.Floor(target);
            var inflater = point is null ? new Inflater(_compressed, _firstBlockBit) : new Inflater(_compressed, point);
            return new Session(this, inflater, reservation);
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

    private sealed class Session : IDecoderSession
    {
        private readonly DeflateCodec _owner;
        private readonly MemoryBudget.Reservation _reservation;
        private Inflater _inflater;
        private bool _end;

        public Session(DeflateCodec owner, Inflater inflater, MemoryBudget.Reservation reservation)
        {
            _owner = owner;
            _inflater = inflater;
            _reservation = reservation;
        }

        public MemoryBudget.Reservation Reservation => _reservation;

        public long Position => _inflater.OutputPosition;

        public int Read(Span<byte> destination)
        {
            while (!_end)
            {
                if (_inflater.AtBlockBoundary && _inflater.OutputPosition > 0 && _owner._index.Wants(_inflater.OutputPosition))
                {
                    var checkpoint = _inflater.Capture();
                    _owner._index.Add(checkpoint.OutputPosition, checkpoint, checkpoint.Window.Length + 96);
                }

                var read = _inflater.Read(destination, stopAtBlock: true);
                if (read > 0)
                {
                    return read;
                }

                if (_inflater.Finished)
                {
                    NextMember();
                }
            }

            return 0;
        }

        public void Dispose() => _reservation.Dispose();

        private void NextMember()
        {
            if (!_owner._gzip)
            {
                _end = true;
                return;
            }

            // Skip the CRC32 + ISIZE trailer; another gzip member may follow (pigz, concatenated files).
            var reader = _inflater.Reader;
            reader.AlignToByte();
            var next = reader.BytePosition + 8;
            if (next >= _owner._compressed.Length)
            {
                _end = true;
                return;
            }

            Span<byte> magic = stackalloc byte[2];
            if (_owner._compressed.ReadAtLeastAt(next, magic) < 2 || magic[0] != 0x1F || magic[1] != 0x8B)
            {
                // Trailing garbage or padding after the last member is ignored, as gzip does.
                _end = true;
                return;
            }

            var dataStart = GzipHeader.Parse(_owner._compressed, next);
            _inflater = new Inflater(_owner._compressed, dataStart * 8, _inflater.OutputPosition);
        }
    }
}
