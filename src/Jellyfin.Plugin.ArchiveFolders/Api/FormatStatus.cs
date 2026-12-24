using System.Diagnostics.CodeAnalysis;

namespace Jellyfin.Plugin.ArchiveFolders.Api;

/// <summary>A format's state.</summary>
[SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "Serialised to JSON.")]
public class FormatStatus
{
    /// <summary>Gets or sets the id.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Gets or sets the display name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets the file name endings.</summary>
    public string[] Suffixes { get; set; } = [];

    /// <summary>Gets or sets a value indicating whether the administrator switched it off.</summary>
    public bool Disabled { get; set; }

    /// <summary>Gets or sets why it is unavailable, or null.</summary>
    public string? Unavailable { get; set; }
}
