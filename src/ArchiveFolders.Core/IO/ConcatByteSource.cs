using System;
using System.Collections.Generic;

namespace ArchiveFolders.Core.IO;

/// <summary>
/// Several pieces read as one sequence (split sets, R3.7). Pieces are read in place; nothing is joined on disk.
/// </summary>
internal sealed class ConcatByteSource : IByteSource
{
    private readonly IByteSource[] _pieces;
    private readonly long[] _starts;

    public ConcatByteSource(IReadOnlyList<IByteSource> pieces)
    {
        _pieces = [.. pieces];
        _starts = new long[_pieces.Length];
        long total = 0;
        for (var i = 0; i < _pieces.Length; i++)
        {
            _starts[i] = total;
            total += _pieces[i].Length;
        }

        Length = total;
    }

    public long Length { get; }

    /// <summary>Gets the offset at which each piece starts (used by split ZIP disk numbers).</summary>
    public System.Collections.Generic.IReadOnlyList<long> PieceStarts => _starts;

    /// <summary>Gets the pieces (RAR volumes are parsed one by one).</summary>
    public System.Collections.Generic.IReadOnlyList<IByteSource> Pieces => _pieces;

    public int ReadAt(long position, Span<byte> buffer)
    {
        var done = 0;
        while (!buffer.IsEmpty && position < Length)
        {
            var index = Array.BinarySearch(_starts, position);
            if (index < 0)
            {
                index = ~index - 1;
            }

            // Skip empty pieces that share a start offset.
            while (index < _pieces.Length - 1 && _starts[index + 1] <= position)
            {
                index++;
            }

            var read = _pieces[index].ReadAt(position - _starts[index], buffer);
            if (read <= 0)
            {
                break;
            }

            done += read;
            position += read;
            buffer = buffer[read..];
        }

        return done;
    }

    public void Dispose()
    {
        foreach (var piece in _pieces)
        {
            piece.Dispose();
        }
    }
}
