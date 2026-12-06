using System;
using System.IO;

namespace ArchiveFolders.Core.IO;

/// <summary>Read-only seekable stream view of an <see cref="IByteSource"/>.</summary>
internal sealed class ByteSourceStream : Stream
{
    private readonly IByteSource _source;
    private readonly bool _ownsSource;
    private long _position;

    public ByteSourceStream(IByteSource source, bool ownsSource)
    {
        _source = source;
        _ownsSource = ownsSource;
    }

    public override bool CanRead => true;

    public override bool CanSeek => true;

    public override bool CanWrite => false;

    public override long Length => _source.Length;

    public override long Position
    {
        get => _position;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _position = value;
        }
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        var read = _source.ReadAt(_position, buffer);
        if (read > 0)
        {
            _position += read;
        }

        return Math.Max(read, 0);
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        Position = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => _position + offset,
            SeekOrigin.End => _source.Length + offset,
            _ => throw new ArgumentOutOfRangeException(nameof(origin)),
        };
        return _position;
    }

    public override void Flush()
    {
    }

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing && _ownsSource)
        {
            _source.Dispose();
        }

        base.Dispose(disposing);
    }
}
