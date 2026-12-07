using System;
using ArchiveFolders.Core.IO;

namespace ArchiveFolders.Core.View;

/// <summary>An open file of an <see cref="ArchiveView"/>; reads at any offset, from any thread.</summary>
public sealed class ViewHandle : IDisposable
{
    private readonly IByteSource _source;
    private readonly ArchiveView.OpenArchive? _archive;
    private int _disposed;

    internal ViewHandle(IByteSource source, ArchiveView.OpenArchive? archive)
    {
        _source = source;
        _archive = archive;
        _archive?.AddReference();
    }

    /// <summary>Gets the file length.</summary>
    public long Length => _source.Length;

    /// <summary>Reads bytes at an offset.</summary>
    /// <param name="offset">Offset in the file.</param>
    /// <param name="buffer">Destination.</param>
    /// <returns>Bytes read (0 at or past the end).</returns>
    public int Read(long offset, Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        if (offset >= _source.Length || buffer.IsEmpty)
        {
            return 0;
        }

        var total = 0;
        while (total < buffer.Length && offset + total < _source.Length)
        {
            var read = _source.ReadAt(offset + total, buffer[total..]);
            if (read <= 0)
            {
                break;
            }

            total += read;
        }

        return total;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (System.Threading.Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        _source.Dispose();
        _archive?.Release();
    }
}
