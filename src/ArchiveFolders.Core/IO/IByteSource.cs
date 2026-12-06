using System;

namespace ArchiveFolders.Core.IO;

/// <summary>
/// A read-only sequence of bytes that supports positional reads.
/// Implementations are safe to read from several threads at once.
/// </summary>
public interface IByteSource : IDisposable
{
    /// <summary>Gets the total number of bytes.</summary>
    long Length { get; }

    /// <summary>
    /// Reads bytes starting at <paramref name="position"/>.
    /// </summary>
    /// <param name="position">Offset of the first byte to read.</param>
    /// <param name="buffer">Destination buffer.</param>
    /// <returns>Number of bytes read; 0 only at or beyond the end.</returns>
    int ReadAt(long position, Span<byte> buffer);
}
