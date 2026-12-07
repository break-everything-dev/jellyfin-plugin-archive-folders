using System;
using System.Collections.Generic;
using System.Threading;

namespace ArchiveFolders.Core.Compression;

/// <summary>
/// One shared cap on working memory for decompression (decoder state and seek points)
/// across all open streams (R5.4). When a reservation does not fit, the least recently
/// used seek points are dropped; decoding then restarts from an earlier point.
/// </summary>
public sealed class MemoryBudget
{
    private readonly Lock _lock = new();
    private readonly LinkedList<Reservation> _evictable = new();
    private long _used;
    private long _peak;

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
            victim.OnEvict?.Invoke();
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
