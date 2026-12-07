using System;
using System.Collections.Generic;
using System.Threading;

namespace ArchiveFolders.Core.Compression;

/// <summary>
/// One shared cap on working memory for decompression (decoder state and seek points)
/// across all open streams (R5.4). When a reservation does not fit, the least recently
/// used seek points are dropped; decoding then restarts from an earlier point.
/// Released memory still occupies the process until the garbage collector reclaims it, and
/// decoder buffers are large objects, which it reclaims only in a full collection. Released
/// bytes therefore count against the cap until the next full collection; when they would push
/// a reservation over the cap, one full collection is requested first.
/// </summary>
public sealed class MemoryBudget
{
    private readonly Lock _lock = new();
    private readonly LinkedList<Reservation> _evictable = new();
    private long _used;
    private long _peak;
    private long _garbage;
    private int _fullCollections = GC.CollectionCount(2);
    private int _forced;

    /// <summary>Initializes a new instance of the <see cref="MemoryBudget"/> class.</summary>
    /// <param name="capBytes">The cap in bytes.</param>
    public MemoryBudget(long capBytes)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capBytes, 1024 * 1024);
        CapBytes = capBytes;
    }

    /// <summary>Gets the cap in bytes.</summary>
    public long CapBytes { get; }

    /// <summary>Gets the bytes currently reserved.</summary>
    public long UsedBytes
    {
        get
        {
            lock (_lock)
            {
                return _used;
            }
        }
    }

    /// <summary>Gets the highest number of bytes ever reserved at once.</summary>
    public long PeakBytes
    {
        get
        {
            lock (_lock)
            {
                return _peak;
            }
        }
    }

    /// <summary>Gets the number of full collections this budget requested to stay within the cap.</summary>
    public int ForcedCollections
    {
        get
        {
            lock (_lock)
            {
                return _forced;
            }
        }
    }

    /// <summary>Gets the bytes released since the last full collection (still in the process).</summary>
    public long UncollectedBytes
    {
        get
        {
            lock (_lock)
            {
                NoteCollections();
                return _garbage;
            }
        }
    }

    /// <summary>
    /// Reserves memory for decoder state that cannot be dropped while in use.
    /// Evicts seek points if needed.
    /// </summary>
    /// <param name="bytes">Bytes to reserve.</param>
    /// <returns>A handle that releases the memory when disposed.</returns>
    /// <exception cref="InsufficientMemoryException">The cap cannot accommodate the request.</exception>
    internal Reservation ReserveFixed(long bytes)
    {
        lock (_lock)
        {
            MakeRoom(bytes);
            if (_used + bytes > CapBytes)
            {
                throw new InsufficientMemoryException($"Decompression memory cap of {CapBytes / (1024 * 1024)} MiB reached.");
            }

            return Add(bytes, null);
        }
    }

    /// <summary>Reserves memory for a droppable seek point; returns null if it does not fit even after eviction.</summary>
    /// <param name="bytes">Bytes to reserve.</param>
    /// <param name="onEvict">Called (outside the budget lock is not guaranteed) when the point is dropped.</param>
    /// <returns>The reservation, or null.</returns>
    internal Reservation? TryReserveEvictable(long bytes, Action onEvict)
    {
        lock (_lock)
        {
            MakeRoom(bytes);
            if (_used + bytes > CapBytes)
            {
                return null;
            }

            var reservation = Add(bytes, onEvict);
            reservation.Node = _evictable.AddLast(reservation);
            return reservation;
        }
    }

    /// <summary>
    /// Makes the fixed reservation of an idle decoder evictable: if memory is needed elsewhere,
    /// <paramref name="onEvict"/> is called (under the budget lock; it must not take other locks)
    /// and the reservation is released.
    /// </summary>
    /// <param name="reservation">The reservation of an idle session.</param>
    /// <param name="onEvict">Frees the session.</param>
    internal void Park(Reservation reservation, Action onEvict)
    {
        lock (_lock)
        {
            if (reservation.Released || reservation.Node is not null)
            {
                return;
            }

            reservation.OnEvict = onEvict;
            reservation.Node = _evictable.AddLast(reservation);
        }
    }

    /// <summary>Takes a parked reservation back for use.</summary>
    /// <param name="reservation">The reservation.</param>
    /// <returns>False if it was evicted meanwhile (its session is gone).</returns>
    internal bool Unpark(Reservation reservation)
    {
        lock (_lock)
        {
            if (reservation.Released)
            {
                return false;
            }

            if (reservation.Node is not null)
            {
                _evictable.Remove(reservation.Node);
                reservation.Node = null;
            }

            return true;
        }
    }

    internal void Touch(Reservation reservation)
    {
        lock (_lock)
        {
            if (reservation.Node is not null)
            {
                _evictable.Remove(reservation.Node);
                _evictable.AddLast(reservation.Node);
            }
        }
    }

    internal void Release(Reservation reservation)
    {
        lock (_lock)
        {
            if (reservation.Released)
            {
                return;
            }

            reservation.Released = true;
            _used -= reservation.Bytes;
            _garbage += reservation.Bytes;
            if (reservation.Node is not null)
            {
                _evictable.Remove(reservation.Node);
                reservation.Node = null;
            }
        }
    }

    private Reservation Add(long bytes, Action? onEvict)
    {
        _used += bytes;
        _peak = Math.Max(_peak, _used);
        return new Reservation(this, bytes, onEvict);
    }

    private void MakeRoom(long bytes)
    {
        while (_used + bytes > CapBytes && _evictable.First is { } oldest)
        {
            var victim = oldest.Value;
            _evictable.RemoveFirst();
            victim.Node = null;
            victim.Released = true;
            _used -= victim.Bytes;
            _garbage += victim.Bytes;
            victim.OnEvict?.Invoke();
        }

        NoteCollections();
        if (_garbage > 0 && _used + _garbage + bytes > CapBytes)
        {
            // Blocking, so the memory is reusable before the new decoder allocates; not compacting.
            // (Aggressive, decommitting collections were measured: no lower peak, longer pauses.)
            GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: false);
            _forced++;
            _garbage = 0;
            _fullCollections = GC.CollectionCount(2);
        }
    }

    private void NoteCollections()
    {
        var count = GC.CollectionCount(2);
        if (count != _fullCollections)
        {
            _fullCollections = count;
            _garbage = 0;
        }
    }

    /// <summary>A block of reserved memory.</summary>
    internal sealed class Reservation : IDisposable
    {
        private readonly MemoryBudget _owner;

        public Reservation(MemoryBudget owner, long bytes, Action? onEvict)
        {
            _owner = owner;
            Bytes = bytes;
            OnEvict = onEvict;
        }

        public long Bytes { get; }

        public MemoryBudget Owner => _owner;

        public Action? OnEvict { get; set; }

        public LinkedListNode<Reservation>? Node { get; set; }

        public bool Released { get; set; }

        public void Dispose() => _owner.Release(this);
    }
}
