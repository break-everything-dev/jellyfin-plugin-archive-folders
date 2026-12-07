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
    private readonly List<Slot> _sessions = [];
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

            var slot = Acquire(position);
            var session = slot.Session!;
            var ok = false;
            try
            {
                var done = 0;
                if (SkipTo(session, position))
                {
                    while (done < buffer.Length)
                    {
                        var read = session.Read(buffer[done..]);
                        if (read <= 0)
                        {
                            break;
                        }

                        done += read;
                    }
                }

                ok = true;
                return done;
            }
            finally
            {
                Park(slot, ok);
            }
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
            foreach (var slot in _sessions)
            {
                DisposeIdle(slot);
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

    /// <summary>
    /// Disposes an idle (parked) session unless the memory budget evicted it already, in which
    /// case the evictor disposed it.
    /// </summary>
    private static void DisposeIdle(Slot slot)
    {
        if (slot.Session is { } session && session.Reservation.Owner.Unpark(session.Reservation))
        {
            slot.Session = null;
            session.Dispose();
        }
    }

    /// <summary>
    /// Returns a session to the idle list after a read. Idle sessions are evictable, so the
    /// decoders of archives nobody is reading never block the memory cap for others; the evictor
    /// clears the slot so the decoder's buffers are freed at once.
    /// </summary>
    private void Park(Slot slot, bool healthy)
    {
        var session = slot.Session!;
        if (!healthy || _disposed)
        {
            _sessions.Remove(slot);
            slot.Session = null;
            session.Dispose();
            return;
        }

        session.Reservation.Owner.Park(session.Reservation, () =>
        {
            slot.Session = null;
            session.Dispose();
        });
    }

    /// <summary>Takes an idle session for use; false if the budget evicted it.</summary>
    private static bool Pin(Slot slot)
        => slot.Session is { } session && session.Reservation.Owner.Unpark(session.Reservation) && slot.Session is not null;

    /// <summary>Gets a session for reading at <paramref name="position"/>; it is pinned until parked.</summary>
    private Slot Acquire(long position)
    {
        while (true)
        {
            // Sessions evicted by the memory budget while idle are gone.
            _sessions.RemoveAll(s => s.Session is null);
            Slot? best = null;
            foreach (var slot in _sessions)
            {
                if (slot.Session is { } session && session.Position <= position && position - session.Position <= MaxForwardSkip
                    && (best?.Session is null || session.Position > best.Session.Position))
                {
                    best = slot;
                }
            }

            if (best is null)
            {
                break;
            }

            _sessions.Remove(best);
            if (Pin(best))
            {
                // Most recently used goes last.
                _sessions.Add(best);
                return best;
            }
        }

        // Make room first: an idle session is cheaper to drop than to exceed the memory cap.
        if (_sessions.Count >= MaxSessions)
        {
            DisposeIdle(_sessions[0]);
            _sessions.RemoveAt(0);
        }

        // Idle sessions (here and in other archives) are evictable, so the budget reclaims them itself.
        var fresh = _codec.Open(position);

        // A fresh session from a seek point may still be behind an existing one that is closer.
        foreach (var slot in _sessions.ToArray())
        {
            if (slot.Session is { } session && session.Position <= position && session.Position > fresh.Position && Pin(slot))
            {
                fresh.Dispose();
                _sessions.Remove(slot);
                _sessions.Add(slot);
                return slot;
            }
        }

        var created = new Slot { Session = fresh };
        _sessions.Add(created);
        return created;
    }

    private long MeasureLength()
    {
        // Continue the furthest session to the end; it records seek points on the way.
        var slot = Acquire(long.MaxValue / 2);
        var session = slot.Session!;
        var scratch = ArrayPool<byte>.Shared.Rent(256 * 1024);
        var ok = false;
        try
        {
            while (session.Read(scratch) > 0)
            {
            }

            ok = true;
            return session.Position;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(scratch);
            Park(slot, ok);
        }
    }

    /// <summary>Holds a session; the memory budget clears it when it evicts the idle session.</summary>
    private sealed class Slot
    {
        public IDecoderSession? Session { get; set; }
    }
}
