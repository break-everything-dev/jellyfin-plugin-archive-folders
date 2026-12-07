namespace Jellyfin.Plugin.ArchiveFolders.Api;

/// <summary>A mirrored feature's state.</summary>
public class FeatureStatus
{
    /// <summary>Gets or sets the name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets the state.</summary>
    public string State { get; set; } = string.Empty;
}
