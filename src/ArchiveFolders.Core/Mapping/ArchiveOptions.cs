namespace ArchiveFolders.Core.Mapping;

/// <summary>User-facing options for mapping archives to folders.</summary>
public sealed class ArchiveOptions
{
    /// <summary>Gets or sets a value indicating whether archives inside archives are opened as folders (R3.6).</summary>
    public bool NestedArchives { get; set; } = true;

    /// <summary>Gets or sets how many archive levels are opened; deeper levels are ignored with a warning.</summary>
    public int MaxDepth { get; set; } = 8;

    /// <summary>Gets or sets the most nodes one archive tree may produce before it is rejected as hostile.</summary>
    public int MaxNodes { get; set; } = 200_000;
}
