using System.Diagnostics.CodeAnalysis;

namespace Jellyfin.Plugin.ArchiveFolders.Api;

/// <summary>The plugin's state, as shown on the settings page.</summary>
[SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "Serialised DTO.")]
public class PluginStatus
{
    /// <summary>Gets or sets the mode.</summary>
    public string Mode { get; set; } = string.Empty;

    /// <summary>Gets or sets why the mode is what it is.</summary>
    public string Reason { get; set; } = string.Empty;

    /// <summary>Gets or sets a pending mode change, if any.</summary>
    public string? Pending { get; set; }

    /// <summary>Gets or sets what FUSE looks like on this host.</summary>
    public string Fuse { get; set; } = string.Empty;

    /// <summary>Gets or sets the formats.</summary>
    public FormatStatus[] Formats { get; set; } = [];

    /// <summary>Gets or sets the features.</summary>
    public FeatureStatus[] Features { get; set; } = [];

    /// <summary>Gets or sets recent warnings.</summary>
    public string[] Warnings { get; set; } = [];

    /// <summary>Gets or sets the memory cap.</summary>
    public long MemoryCapBytes { get; set; }

    /// <summary>Gets or sets the memory in use.</summary>
    public long MemoryUsedBytes { get; set; }

    /// <summary>Gets or sets the peak memory in use.</summary>
    public long MemoryPeakBytes { get; set; }

    /// <summary>Gets or sets the number of open archives.</summary>
    public int OpenArchives { get; set; }

    /// <summary>Gets or sets why the loopback listener is not running (Basic mode), empty if it runs.</summary>
    public string ListenerError { get; set; } = string.Empty;

    /// <summary>Gets or sets the loopback port archive items use (Basic mode).</summary>
    public int ListenerPort { get; set; }

    /// <summary>Gets or sets the bytes of artwork copied from archives into metadata folders.</summary>
    public long ArtworkBytes { get; set; }

    /// <summary>Gets or sets the number of image jobs for archive items running or waiting (Basic mode).</summary>
    public int ImageWorkPending { get; set; }

    /// <summary>Gets or sets the number of the server's item refreshes waiting or running (all items, not only archive items).</summary>
    public int ServerRefreshes { get; set; }

    /// <summary>Gets or sets the Full mode views: real folder, mount point, state and the administrator's step, if any.</summary>
    public ViewStatus[] Views { get; set; } = [];

    /// <summary>Gets or sets every library with its mode and folders.</summary>
    public LibraryModeStatus[] Libraries { get; set; } = [];

    /// <summary>Gets or sets a value indicating whether Full mode can be turned on now.</summary>
    public bool FullAvailable { get; set; }

    /// <summary>Gets or sets why Full mode cannot be turned on now, or null.</summary>
    public string? FullProblem { get; set; }

    /// <summary>Gets or sets the folder views are mounted under.</summary>
    public string ViewsRoot { get; set; } = string.Empty;

    /// <summary>Gets or sets the library being switched now (empty when idle).</summary>
    public string Switching { get; set; } = string.Empty;

    /// <summary>Gets or sets the outcome of the last switch.</summary>
    public string LastSwitch { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether the Full mode crash guard runs.</summary>
    public bool CrashGuard { get; set; }
}
