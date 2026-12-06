using System;
using System.Buffers;
using System.Collections.Generic;
using System.Threading;
using ArchiveFolders.Core.IO;

namespace ArchiveFolders.Core.Compression;

/// <summary>
/// Random access over compressed data, decoded on the fly in memory (R3.2): a read at an
/// arbitrary offset continues an open decoder if one is close behind, otherwise opens a new one
/// at the nearest seek point and decodes forward. Nothing is written to disk.
/// </summary>
internal sealed class DecodedByteSource : IByteSource
{
    private const int MaxSessions = 3;
    private const long MaxForwardSkip = 8L * 1024 * 1024;
    private readonly ISeekableCodec _codec;
    private readonly Lock _lock = new();
    private readonly List<IDecoderSession> _sessions = [];
    private long? _length;
    private bool _disposed;

    public DecodedByteSource(ISeekableCodec codec, long? length = null)
    {
        _codec = codec;
        _length = length ?? codec.KnownLength;
    }

    /// <summary>Gets the uncompressed length; decodes to the end once if the format does not record it.</summary>
    public long Length
    {
        get
        {
            lock (_lock)
            {
                _length ??= MeasureLength();
                return _length.Value;
            }
        }
    }

    public int ReadAt(long position, Span<byte> buffer)
    {
        if (position < 0 || buffer.IsEmpty)
        {
            return 0;
        }

        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_length is { } len)
            {
                if (position >= len)
                {
                    return 0;
                }

                if (buffer.Length > len - position)
                {
                    buffer = buffer[..(int)(len - position)];
                }
            }

            var session = Acquire(position);
            if (!SkipTo(session, position))
            {
                return 0;
            }

            var done = 0;
            while (done < buffer.Length)
            {
                var read = session.Read(buffer[done..]);
                if (read <= 0)
                {
                    break;
                }

                done += read;
            }

            return done;
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            foreach (var session in _sessions)
            {
                session.Dispose();
            }

            _sessions.Clear();
            _codec.Dispose();
        }
    }

    private static bool SkipTo(IDecoderSession session, long position)
    {
        if (session.Position >= position)
        {
            return session.Position == position;
        }

        var scratch = ArrayPool<byte>.Shared.Rent(256 * 1024);
        try
        {
            while (session.Position < position)
            {
                var want = (int)Math.Min(scratch.Length, position - session.Position);
                if (session.Read(scratch.AsSpan(0, want)) <= 0)
                {
                    return false;
                }
            }

            return true;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(scratch);
        }
    }

    private IDecoderSession Acquire(long position)
    {
        IDecoderSession? best = null;
        foreach (var session in _sessions)
        {
            if (session.Position <= position && position - session.Position <= MaxForwardSkip
                && (best is null || session.Position > best.Position))
            {
                best = session;
            }
        }

        if (best is not null)
        {
            // Most recently used goes last.
            _sessions.Remove(best);
            _sessions.Add(best);
            return best;
        }

        // Make room first: an idle session is cheaper to drop than to exceed the memory cap.
        if (_sessions.Count >= MaxSessions)
        {
            _sessions[0].Dispose();
            _sessions.RemoveAt(0);
        }

        IDecoderSession fresh;
        while (true)
        {
            try
            {
                fresh = _codec.Open(position);
                break;
            }
            catch (InsufficientMemoryException) when (_sessions.Count > 0)
            {
                // At the cap: give back the least recently used session and try again.
                _sessions[0].Dispose();
                _sessions.RemoveAt(0);
            }
        }

        // A fresh session from a seek point may still be behind an existing one that is closer.
        foreach (var session in _sessions)
        {
            if (session.Position <= position && session.Position > fresh.Position)
            {
                fresh.Dispose();
                _sessions.Remove(session);
                _sessions.Add(session);
                return session;
            }
        }

        _sessions.Add(fresh);
        return fresh;
    }

    private long MeasureLength()
    {
        // Continue the furthest session to the end; it records seek points on the way.
        var session = Acquire(long.MaxValue / 2);
        var scratch = ArrayPool<byte>.Shared.Rent(256 * 1024);
        try
        {
            while (session.Read(scratch) > 0)
            {
            }

            return session.Position;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(scratch);
        }
    }
}
