using System.IO.Compression;
using System.Text;

namespace ArchiveSpike;

/// <summary>A readable, seekable byte range provider.</summary>
public interface IByteSource
{
    long Length { get; }

    Stream OpenRead();
}

public sealed class FileSource(string path) : IByteSource
{
    public long Length => new FileInfo(path).Length;

    public Stream OpenRead() => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.RandomAccess);
}

public sealed class SliceSource(IByteSource parent, long offset, long length) : IByteSource
{
    public long Length => length;

    public Stream OpenRead() => new SubStream(parent.OpenRead(), offset, length);
}

/// <summary>Deflate entry: seekable by re-decoding from the start (spike only, no seek points).</summary>
public sealed class DeflateSource(IByteSource compressed, long length) : IByteSource
{
    public long Length => length;

    public Stream OpenRead() => new RedecodeStream(() => new DeflateStream(compressed.OpenRead(), CompressionMode.Decompress), length);
}

public sealed record ZipEntry(string Name, int Method, long CompressedSize, long Size, long LocalHeaderOffset);

public static class MiniZip
{
    public static List<ZipEntry> List(IByteSource source)
    {
        using var s = source.OpenRead();
        var len = s.Length;
        var tail = (int)Math.Min(len, 65536 + 22);
        var buf = new byte[tail];
        s.Seek(len - tail, SeekOrigin.Begin);
        s.ReadExactly(buf);
        int eocd = -1;
        for (int i = tail - 22; i >= 0; i--)
        {
            if (BitConverter.ToUInt32(buf, i) == 0x06054b50) { eocd = i; break; }
        }

        if (eocd < 0) throw new InvalidDataException("no EOCD");
        int count = BitConverter.ToUInt16(buf, eocd + 10);
        long cdSize = BitConverter.ToUInt32(buf, eocd + 12);
        long cdOffset = BitConverter.ToUInt32(buf, eocd + 16);
        var cd = new byte[cdSize];
        s.Seek(cdOffset, SeekOrigin.Begin);
        s.ReadExactly(cd);
        var list = new List<ZipEntry>();
        int p = 0;
        for (int n = 0; n < count; n++)
        {
            if (BitConverter.ToUInt32(cd, p) != 0x02014b50) throw new InvalidDataException("bad CD");
            int method = BitConverter.ToUInt16(cd, p + 10);
            long csize = BitConverter.ToUInt32(cd, p + 20);
            long size = BitConverter.ToUInt32(cd, p + 24);
            int nlen = BitConverter.ToUInt16(cd, p + 28);
            int xlen = BitConverter.ToUInt16(cd, p + 30);
            int clen = BitConverter.ToUInt16(cd, p + 32);
            long lho = BitConverter.ToUInt32(cd, p + 42);
            var name = Encoding.UTF8.GetString(cd, p + 46, nlen);
            list.Add(new ZipEntry(name, method, csize, size, lho));
            p += 46 + nlen + xlen + clen;
        }

        return list;
    }

    public static IByteSource Open(IByteSource zip, ZipEntry e)
    {
        using var s = zip.OpenRead();
        var h = new byte[30];
        s.Seek(e.LocalHeaderOffset, SeekOrigin.Begin);
        s.ReadExactly(h);
        long data = e.LocalHeaderOffset + 30 + BitConverter.ToUInt16(h, 26) + BitConverter.ToUInt16(h, 28);
        var slice = new SliceSource(zip, data, e.CompressedSize);
        return e.Method switch
        {
            0 => slice,
            8 => new DeflateSource(slice, e.Size),
            _ => throw new NotSupportedException("method " + e.Method)
        };
    }
}

public sealed class SubStream : Stream
{
    private readonly Stream _inner;
    private readonly long _offset;
    private readonly long _length;
    private long _pos;

    public SubStream(Stream inner, long offset, long length)
    {
        _inner = inner; _offset = offset; _length = length;
    }

    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => _length;
    public override long Position { get => _pos; set => _pos = value; }

    public override int Read(byte[] buffer, int offset, int count)
    {
        if (_pos >= _length) return 0;
        count = (int)Math.Min(count, _length - _pos);
        _inner.Seek(_offset + _pos, SeekOrigin.Begin);
        int r = _inner.Read(buffer, offset, count);
        _pos += r;
        return r;
    }

    public override long Seek(long offset, SeekOrigin origin) => _pos = origin switch
    {
        SeekOrigin.Begin => offset,
        SeekOrigin.Current => _pos + offset,
        _ => _length + offset
    };

    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    protected override void Dispose(bool disposing) { if (disposing) _inner.Dispose(); base.Dispose(disposing); }
}

/// <summary>Seekable view of a forward-only decoder: backwards seeks restart decoding from 0.</summary>
public sealed class RedecodeStream(Func<Stream> factory, long length) : Stream
{
    private Stream? _dec;
    private long _decPos;
    private long _pos;
    private readonly byte[] _skip = new byte[81920];

    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => length;
    public override long Position { get => _pos; set => _pos = value; }

    public override int Read(byte[] buffer, int offset, int count)
    {
        if (_pos >= length) return 0;
        if (_dec is null || _decPos > _pos) { _dec?.Dispose(); _dec = factory(); _decPos = 0; }
        while (_decPos < _pos)
        {
            int n = _dec.Read(_skip, 0, (int)Math.Min(_skip.Length, _pos - _decPos));
            if (n == 0) return 0;
            _decPos += n;
        }

        int r = _dec.Read(buffer, offset, (int)Math.Min(count, length - _pos));
        _pos += r; _decPos += r;
        return r;
    }

    public override long Seek(long offset, SeekOrigin origin) => _pos = origin switch
    {
        SeekOrigin.Begin => offset,
        SeekOrigin.Current => _pos + offset,
        _ => length + offset
    };

    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    protected override void Dispose(bool disposing) { if (disposing) _dec?.Dispose(); base.Dispose(disposing); }
}
