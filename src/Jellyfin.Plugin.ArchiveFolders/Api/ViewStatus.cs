namespace Jellyfin.Plugin.ArchiveFolders.Api;

/// <summary>One Full mode view, as shown on the settings page.</summary>
public class ViewStatus
{
    /// <summary>Gets or sets the real folder.</summary>
    public string Source { get; set; } = string.Empty;

    /// <summary>Gets or sets where the view is mounted (the folder itself when in place).</summary>
    public string MountPoint { get; set; } = string.Empty;

    /// <summary>Gets or sets the state: up, down or error.</summary>
    public string State { get; set; } = string.Empty;

    /// <summary>Gets or sets what the administrator has to do, if anything.</summary>
    public string Step { get; set; } = string.Empty;
}
