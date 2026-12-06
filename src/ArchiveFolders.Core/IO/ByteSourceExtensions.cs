using System;

namespace ArchiveFolders.Core.IO;

/// <summary>Helpers for <see cref="IByteSource"/>.</summary>
public static class ByteSourceExtensions
{
    /// <summary>Reads exactly <c>buffer.Length</c> bytes or throws.</summary>
    /// <param name="source">The source.</param>
    /// <param name="position">Start offset.</param>
    /// <param name="buffer">Destination.</param>
    /// <exception cref="ArchiveFormatException">The source ended early (truncated data).</exception>
    public static void ReadExactlyAt(this IByteSource source, long position, Span<byte> buffer)
    {
        ArgumentNullException.ThrowIfNull(source);
        while (!buffer.IsEmpty)
        {
            var read = source.ReadAt(position, buffer);
            if (read <= 0)
            {
                throw new ArchiveFormatException("Unexpected end of data (truncated archive).");
            }

            position += read;
            buffer = buffer[read..];
        }
    }

    /// <summary>Reads as many bytes as available up to <c>buffer.Length</c>.</summary>
    /// <param name="source">The source.</param>
    /// <param name="position">Start offset.</param>
    /// <param name="buffer">Destination.</param>
    /// <returns>Bytes read.</returns>
    public static int ReadAtLeastAt(this IByteSource source, long position, Span<byte> buffer)
    {
        ArgumentNullException.ThrowIfNull(source);
        var done = 0;
        while (done < buffer.Length)
        {
            var read = source.ReadAt(position + done, buffer[done..]);
            if (read <= 0)
            {
                break;
            }

            done += read;
        }

        return done;
    }

    /// <summary>Wraps the source in a read-only seekable <see cref="System.IO.Stream"/>.</summary>
    /// <param name="source">The source.</param>
    /// <param name="ownsSource">Whether disposing the stream disposes the source.</param>
    /// <returns>The stream.</returns>
    public static System.IO.Stream AsStream(this IByteSource source, bool ownsSource = false)
        => new ByteSourceStream(source, ownsSource);
}
