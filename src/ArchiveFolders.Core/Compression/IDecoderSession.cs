using System;

namespace ArchiveFolders.Core.Compression;

/// <summary>A forward-only decoder positioned somewhere in the uncompressed data.</summary>
internal interface IDecoderSession : IDisposable
{
    /// <summary>Gets the uncompressed offset of the next byte <see cref="Read"/> returns.</summary>
    long Position { get; }

    /// <summary>Gets the memory reserved for this session's decoder state.</summary>
    MemoryBudget.Reservation Reservation { get; }

    /// <summary>Decodes the next bytes.</summary>
    /// <param name="destination">Destination.</param>
    /// <returns>Bytes produced; 0 at end of data.</returns>
    int Read(Span<byte> destination);
}

/// <summary>
/// Creates decoder sessions for one compressed stream, starting from the best known point at or
/// before a target offset (a seek point held in memory, a format block boundary, or the start).
/// </summary>
internal interface ISeekableCodec : IDisposable
{
    /// <summary>Gets the uncompressed length if known without decoding everything.</summary>
    long? KnownLength { get; }

    /// <summary>Opens a session at or before <paramref name="target"/>.</summary>
    /// <param name="target">Desired uncompressed offset.</param>
    /// <returns>A session whose <see cref="IDecoderSession.Position"/> is ≤ target.</returns>
    IDecoderSession Open(long target);
}
