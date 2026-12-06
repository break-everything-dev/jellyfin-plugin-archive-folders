using System;

namespace ArchiveFolders.Core.IO;

/// <summary>A window onto part of another source (a stored entry, for example).</summary>
internal sealed class SliceByteSource : IByteSource
{
    private readonly IByteSource _inner;
    private readonly long _offset;
    private readonly bool _ownsInner;

    public SliceByteSource(IByteSource inner, long offset, long length, bool ownsInner = false)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        if (offset + length > inner.Length)
        {
            throw new ArchiveFormatException("Entry extends beyond the end of its container.");
        }

        _inner = inner;
        _offset = offset;
        Length = length;
        _ownsInner = ownsInner;
    }

    public long Length { get; }

    public int ReadAt(long position, Span<byte> buffer)
    {
        if (position < 0 || position >= Length || buffer.IsEmpty)
        {
            return 0;
        }

        if (buffer.Length > Length - position)
        {
            buffer = buffer[..(int)(Length - position)];
        }

        return _inner.ReadAt(_offset + position, buffer);
    }

    public void Dispose()
    {
        if (_ownsInner)
        {
            _inner.Dispose();
        }
    }
}
