using System.Diagnostics.CodeAnalysis;

namespace Jellyfin.Plugin.ArchiveFolders.Api;

/// <summary>One library and its mode, as shown on the settings page.</summary>
[SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "Serialised to JSON.")]
public class LibraryModeStatus
{
    /// <summary>Gets or sets the library name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether the library is in Full mode.</summary>
    public bool Full { get; set; }

    /// <summary>Gets or sets a value indicating whether its views are on the real folders (in place).</summary>
    public bool InPlace { get; set; }

    /// <summary>Gets or sets the library's folders as the server stores them (views in Full mode).</summary>
    public string[] Locations { get; set; } = [];
}
