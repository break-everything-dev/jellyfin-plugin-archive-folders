namespace Jellyfin.Plugin.ArchiveFolders.Api;

/// <summary>A format's state.</summary>
public class FormatStatus
{
    /// <summary>Gets or sets the id.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Gets or sets the display name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets why it is unavailable, or null.</summary>
    public string? Unavailable { get; set; }
}
