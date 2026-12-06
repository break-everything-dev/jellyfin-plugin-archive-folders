using System;
using ArchiveFolders.Core.Compression;

namespace ArchiveFolders.Core.Formats;

/// <summary>Shared resources and limits used when opening archives.</summary>
public sealed class ArchiveContext
{
    /// <summary>Initializes a new instance of the <see cref="ArchiveContext"/> class.</summary>
    /// <param name="budget">The shared decompression memory budget.</param>
    public ArchiveContext(MemoryBudget budget)
    {
        Budget = budget ?? throw new ArgumentNullException(nameof(budget));
    }

    /// <summary>Gets the shared decompression memory budget.</summary>
    public MemoryBudget Budget { get; }

    /// <summary>Gets or sets the uncompressed distance between seek points in compressed streams.</summary>
    public long SeekPointSpacing { get; set; } = 2L * 1024 * 1024;

    /// <summary>Gets or sets the most entries an archive may list before it is rejected as hostile.</summary>
    public int MaxEntries { get; set; } = 100_000;

    /// <summary>Gets or sets the longest entry name accepted.</summary>
    public int MaxNameLength { get; set; } = 4096;
}
