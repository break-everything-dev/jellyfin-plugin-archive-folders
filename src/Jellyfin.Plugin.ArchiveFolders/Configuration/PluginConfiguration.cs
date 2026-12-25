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
    /// <summary>How item paths are written now (see <see cref="PathFormat"/>).</summary>
    internal const int CurrentPathFormat = 1;

    /// <summary>Lowest nesting depth limit.</summary>
    internal const int MinDepth = 1;

    /// <summary>Highest nesting depth limit.</summary>
    internal const int MaxDepthLimit = 64;

    /// <summary>Lowest memory cap in MB.</summary>
    internal const int MinMemoryMb = 16;

    /// <summary>Highest memory cap in MB.</summary>
    internal const int MaxMemoryMb = 16384;

    /// <summary>
    /// Gets or sets a value indicating whether Basic mode is forced: Full mode is not offered, and
    /// libraries in Full mode are switched back at the next start (R7.1).
    /// </summary>
    public bool ForceBasicMode { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether every library is kept in Full mode, libraries and
    /// library folders added later included: the plugin switches any that are not, within a minute
    /// (R7.1 "for all libraries"). Ignored while <see cref="ForceBasicMode"/> is on or FUSE is not usable.
    /// </summary>
    public bool FullModeForAll { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the download tweak is on (Basic mode, off by default):
    /// the plugin answers the server's Download endpoint for items inside archives, which the server
    /// cannot send itself. The web client's photo viewer and its book, PDF and comic readers load
    /// items through that endpoint. See the README, section "Tweaks".
    /// </summary>
    public bool DownloadTweak { get; set; }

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

    /// <summary>Gets or sets the secret that guards the loopback endpoint (chosen once, replaced from the settings page).</summary>
    public string Token { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets secrets replaced earlier, kept only until no stored item uses one any more: they
    /// tell the plugin which items are its own. The listener accepts none of them.
    /// </summary>
    public string[] RetiredTokens { get; set; } = [];

    /// <summary>
    /// Gets or sets a value indicating whether artwork image files inside archives (poster.jpg...) are used.
    /// They are copied into the item's metadata folder (disk use, reported on the settings page).
    /// </summary>
    public bool UseArchiveArtwork { get; set; } = true;

    /// <summary>Gets or sets the mirrored features the administrator switched off.</summary>
    public string[] DisabledFeatures { get; set; } = [];

    /// <summary>
    /// Gets or sets when the plugin first started on this server (UTC). Library images the server
    /// generated after this, while archive items existed, are removed with those items.
    /// </summary>
    public DateTime FirstStartedUtc { get; set; }

    /// <summary>
    /// Gets or sets how the paths of the stored archive items are written: 0 up to version 0.1.1,
    /// 1 since names are escaped in full. Items of an older format are made again once after the update.
    /// </summary>
    public int PathFormat { get; set; }

    /// <summary>
    /// Gets or sets the Full mode view names (one "name, tab, real folder" per line, ADR 0004): the
    /// view of a real folder is mounted at <c>name</c> under the view root. A name is assigned once,
    /// when Full mode is first turned on for the folder, and never changes.
    /// </summary>
    public string[] FullModeViews { get; set; } = [];

    /// <summary>Gets or sets the real library folders whose view sits on the folder itself (in place, advanced opt-in, R7.3).</summary>
    public string[] InPlaceFolders { get; set; } = [];

    /// <summary>
    /// Gets or sets where views are mounted (advanced). Empty means the default,
    /// <c>archive-folders/views</c> under the server's data folder. Changing it moves every view,
    /// so the items of libraries in Full mode are re-created once.
    /// </summary>
    public string ViewsRoot { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the folders the plugin created to hold the views (not the views themselves).
    /// Uninstalling removes these, and no other folder, once they are empty.
    /// </summary>
    public string[] CreatedFolders { get; set; } = [];

    /// <summary>
    /// Gets or sets the real folders of libraries that were switched back to Basic mode because the
    /// plugin was disabled; they are switched to Full mode again when the plugin next starts enabled.
    /// </summary>
    public string[] SuspendedFolders { get; set; } = [];

    /// <summary>
    /// Gets or sets the libraries whose mode is being switched ("full", "inplace" or "basic", tab,
    /// library name). Written before a switch begins and removed when it is done: what stands here at
    /// start-up was cut off, and is finished then.
    /// </summary>
    public string[] UnfinishedSwitches { get; set; } = [];

    /// <summary>
    /// Gets or sets a value indicating whether archive items wait for a library scan to make them
    /// again (the port, the token or the form of their paths changed). Set with the change and
    /// cleared by the scan, so a scan that was cut off is started again.
    /// </summary>
    public bool ScanNeeded { get; set; }

    /// <summary>
    /// Takes the plugin's own records from the settings in use. A settings page opened before a
    /// library changed mode would otherwise save an old record over the current one, and the plugin
    /// would no longer know which folder a view stands for.
    /// </summary>
    /// <param name="current">The settings in use.</param>
    internal void KeepRecords(PluginConfiguration current)
    {
        Token = current.Token;
        RetiredTokens = current.RetiredTokens;
        FirstStartedUtc = current.FirstStartedUtc;
        PathFormat = current.PathFormat;
        FullModeViews = current.FullModeViews;
        InPlaceFolders = current.InPlaceFolders;
        SuspendedFolders = current.SuspendedFolders;
        CreatedFolders = current.CreatedFolders;
        UnfinishedSwitches = current.UnfinishedSwitches;
        ScanNeeded = current.ScanNeeded;
    }

    /// <summary>Gets the copy of the settings that matter to archive reading, for change detection.</summary>
    /// <returns>A comparable key.</returns>
    public string ReadingKey() => string.Join(
        '|',
        NestedArchives,
        MaxDepth,
        MemoryCapMb,
        string.Join(",", DisabledFormats ?? Array.Empty<string>()));
}
