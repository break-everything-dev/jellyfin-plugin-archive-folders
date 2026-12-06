using System;
using System.Collections.Generic;
using System.Threading;

namespace ArchiveFolders.Core.Compression;

/// <summary>
/// Sorted, memory-budgeted set of seek points for one compressed stream.
/// Points are dropped (least recently used first, across all streams) when the budget is full.
/// </summary>
/// <typeparam name="T">Seek point payload.</typeparam>
internal sealed class SeekPointIndex<T> : IDisposable
    where T : class
{
    private readonly MemoryBudget _budget;
    private readonly Lock _lock = new();
    private readonly SortedList<long, Entry> _points = [];

    public SeekPointIndex(MemoryBudget budget, long spacing)
    {
        _budget = budget;
        Spacing = spacing;
    }

    /// <summary>Gets the minimum distance (uncompressed bytes) between two seek points.</summary>
    public long Spacing { get; }

    public int Count
    {
        get
        {
            lock (_lock)
            {
                return _points.Count;
            }
        }
    }

    /// <summary>Returns true if a new point at <paramref name="position"/> would be useful.</summary>
    /// <param name="position">The position.</param>
    /// <returns>The result.</returns>
    public bool Wants(long position)
    {
        lock (_lock)
        {
            var (before, after) = Neighbours(position);
            return (before < 0 || position - before >= Spacing) && (after < 0 || after - position >= Spacing);
        }
    }

    public void Add(long position, T point, long bytes)
    {
        lock (_lock)
        {
            if (_points.ContainsKey(position))
            {
                return;
            }
        }

        var reservation = _budget.TryReserveEvictable(bytes, () => Remove(position));
        if (reservation is null)
        {
            return;
        }

        lock (_lock)
        {
            if (!_points.TryAdd(position, new Entry(point, reservation)))
            {
                reservation.Dispose();
            }
        }
    }

    /// <summary>Finds the closest point at or before <paramref name="position"/>.</summary>
    /// <param name="position">The position.</param>
    /// <returns>The result.</returns>
    public T? Floor(long position)
    {
        Entry? hit = null;
        lock (_lock)
        {
            var keys = _points.Keys;
            int lo = 0, hi = keys.Count - 1, found = -1;
            while (lo <= hi)
            {
                var mid = (lo + hi) >>> 1;
                if (keys[mid] <= position)
                {
                    found = mid;
                    lo = mid + 1;
                }
                else
                {
                    hi = mid - 1;
                }
            }

            if (found >= 0)
            {
                hit = _points.Values[found];
            }
        }

        // Never call into the budget while holding our lock: the budget calls back into Remove.
        if (hit is null)
        {
            return null;
        }

        _budget.Touch(hit.Reservation);
        return hit.Point;
    }

    public void Dispose()
    {
        Entry[] entries;
        lock (_lock)
        {
            entries = [.. _points.Values];
            _points.Clear();
        }

        foreach (var entry in entries)
        {
            entry.Reservation.Dispose();
        }
    }

    private void Remove(long position)
    {
        lock (_lock)
        {
            _points.Remove(position);
        }
    }

    private (long Before, long After) Neighbours(long position)
    {
        long before = -1, after = -1;
        foreach (var key in _points.Keys)
        {
            if (key <= position)
            {
                before = key;
            }
            else
            {
                after = key;
                break;
            }
        }

        return (before, after);
    }

    private sealed record Entry(T Point, MemoryBudget.Reservation Reservation);
}
