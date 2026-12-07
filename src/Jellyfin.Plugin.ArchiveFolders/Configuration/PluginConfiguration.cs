using System;
using System.Diagnostics.CodeAnalysis;
using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.ArchiveFolders.Configuration;

/// <summary>
/// Settings of the plugin. Both modes share them (R7.7).
/// </summary>
[SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "Plugin configuration is XML-serialised; arrays are the convention.")]
public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>Gets or sets the mode chosen at first start: empty (not chosen yet), "Basic" or "Full" (R7.2).</summary>
    public string Mode { get; set; } = string.Empty;

    /// <summary>Gets or sets why the stored mode was chosen.</summary>
    public string ModeReason { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether Basic mode is forced even when FUSE is present (R7.1).</summary>
    public bool ForceBasicMode { get; set; }

    /// <summary>Gets or sets a value indicating whether archives inside archives are shown as folders (R3.6).</summary>
    public bool NestedArchives { get; set; } = true;

    /// <summary>Gets or sets the nesting depth limit (R3.6, A5).</summary>
    public int MaxDepth { get; set; } = 8;

    /// <summary>Gets or sets the decompression memory cap in MB across all streams (R5.4).</summary>
    public int MemoryCapMb { get; set; } = 256;

    /// <summary>Gets or sets the format ids switched off by the administrator.</summary>
    public string[] DisabledFormats { get; set; } = [];

    /// <summary>Gets or sets the loopback port archive items are served on (Basic mode, chosen once, R7.6).</summary>
    public int LoopbackPort { get; set; }

    /// <summary>Gets or sets the secret that guards the loopback endpoint (chosen once).</summary>
    public string Token { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets a value indicating whether artwork image files inside archives (poster.jpg...) are used.
    /// They are copied into the item's metadata folder (disk use, reported on the settings page).
    /// </summary>
    public bool UseArchiveArtwork { get; set; } = true;

    /// <summary>Gets or sets the mirrored features the administrator switched off.</summary>
    public string[] DisabledFeatures { get; set; } = [];

    /// <summary>Gets or sets features made to fail on purpose. For the fails-alone acceptance test (T17) only.</summary>
    public string[] TestFailFeatures { get; set; } = [];

    /// <summary>
    /// Gets or sets when the plugin first started on this server (UTC). Library images the server
    /// generated after this, while archive items existed, are removed with those items.
    /// </summary>
    public DateTime FirstStartedUtc { get; set; }

    /// <summary>
    /// Gets or sets the separate Full mode views (one "name, tab, real folder" per line): for library
    /// folders where the server's user may not mount in place, the view of the folder is mounted at
    /// views/name under the server's data folder, and the administrator points the library there.
    /// </summary>
    public string[] FullModeViews { get; set; } = [];

    /// <summary>Gets the copy of the settings that matter to archive reading, for change detection.</summary>
    /// <returns>A comparable key.</returns>
    public string ReadingKey() => string.Join(
        '|',
        NestedArchives,
        MaxDepth,
        MemoryCapMb,
        string.Join(",", DisabledFormats ?? Array.Empty<string>()));
}
