namespace Jellyfin.Plugin.ArchiveFolders.Api;

/// <summary>A mirrored feature's state.</summary>
public class FeatureStatus
{
    /// <summary>Gets or sets the name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets what the feature does and what is missing without it.</summary>
    public string Description { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether the administrator switched it off.</summary>
    public bool Disabled { get; set; }

    /// <summary>Gets or sets the state.</summary>
    public string State { get; set; } = string.Empty;
}
