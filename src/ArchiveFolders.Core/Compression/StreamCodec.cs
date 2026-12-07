using System;
using System.IO;

namespace ArchiveFolders.Core.Compression;

/// <summary>
/// Codec for decoders that can only start at the beginning of the data (xz single block, zstd
/// single frame, LZMA in 7z, compressed RAR). Seeking backwards re-decodes from the start;
/// this is the measured price of not using a disk cache (A9).
/// </summary>
internal sealed class StreamCodec : ISeekableCodec
{
    private readonly Func<Stream> _open;
    private readonly MemoryBudget _budget;
    private readonly long _sessionBytes;
    private readonly IDisposable? _owned;

    public StreamCodec(Func<Stream> open, MemoryBudget budget, long sessionBytes, long? knownLength, IDisposable? owned = null)
    {
        _open = open;
        _budget = budget;
        _sessionBytes = sessionBytes;
        KnownLength = knownLength;
        _owned = owned;
    }

    public long? KnownLength { get; }

    public IDecoderSession Open(long target)
    {
        var reservation = _budget.ReserveFixed(_sessionBytes);
        try
        {
            return new Session(_open(), reservation);
        }
        catch
        {
            reservation.Dispose();
            throw;
        }
    }

    public void Dispose() => _owned?.Dispose();

    /// <summary>A session over a decoder stream that starts at a known uncompressed offset.</summary>
    internal sealed class Session : IDecoderSession
    {
        private readonly Stream _stream;
        private readonly MemoryBudget.Reservation _reservation;

        public Session(Stream stream, MemoryBudget.Reservation reservation, long position = 0)
        {
            _stream = stream;
            _reservation = reservation;
            Position = position;
        }

        public MemoryBudget.Reservation Reservation => _reservation;

        public long Position { get; private set; }

        public int Read(Span<byte> destination)
        {
            int read;
            try
            {
                read = _stream.Read(destination);
            }
            catch (Exception ex) when (ex is not ArchiveFormatException and not OutOfMemoryException)
            {
                throw new ArchiveFormatException("Decoding failed: " + ex.Message, ex);
            }

            Position += read;
            return read;
        }

        public void Dispose()
        {
            _stream.Dispose();
            _reservation.Dispose();
        }
    }
}
