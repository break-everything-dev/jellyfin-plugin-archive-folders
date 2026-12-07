using System;
using ArchiveFolders.Core.Compression;
using Xunit;

namespace ArchiveFolders.Core.Tests;

/// <summary>The cap counts memory that was released but not yet reclaimed by the garbage collector.</summary>
public class MemoryBudgetTests
{
    private const long MiB = 1024 * 1024;

    [Fact]
    public void ReleasedBytes_CountUntilAFullCollection()
    {
        var budget = new MemoryBudget(64 * MiB);
        budget.ReserveFixed(10 * MiB).Dispose();
        var collections = GC.CollectionCount(2);
        var uncollected = budget.UncollectedBytes;
        Assert.True(uncollected == 10 * MiB || GC.CollectionCount(2) != collections, $"uncollected {uncollected}");

        GC.Collect(2, GCCollectionMode.Forced, blocking: true);
        Assert.Equal(0, budget.UncollectedBytes);
    }

    [Fact]
    public void Reservation_ThatWouldExceedTheCapWithUncollectedBytes_RequestsOneFullCollection()
    {
        var budget = new MemoryBudget(64 * MiB);
        GC.Collect(2, GCCollectionMode.Forced, blocking: true);
        budget.ReserveFixed(40 * MiB).Dispose();
        var before = GC.CollectionCount(2);
        using var second = budget.ReserveFixed(40 * MiB);

        // Either the budget collected, or something else ran a full collection in between.
        Assert.True(GC.CollectionCount(2) > before);
        Assert.Equal(40 * MiB, budget.UsedBytes);
        Assert.Equal(0, budget.UncollectedBytes);
    }

    [Fact]
    public void Reservations_WithinTheCap_DoNotCollect()
    {
        var budget = new MemoryBudget(64 * MiB);
        GC.Collect(2, GCCollectionMode.Forced, blocking: true);
        budget.ReserveFixed(10 * MiB).Dispose();
        using var second = budget.ReserveFixed(10 * MiB);
        Assert.Equal(0, budget.ForcedCollections);
    }
}
