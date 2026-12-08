using System.Diagnostics.CodeAnalysis;

namespace Jellyfin.Plugin.ArchiveFolders.Api;

/// <summary>A request to turn Full mode on or off.</summary>
[SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "Deserialised from JSON.")]
public class FullModeRequest
{
    /// <summary>Gets or sets the library names; empty means every library.</summary>
    public string[] Libraries { get; set; } = [];

    /// <summary>Gets or sets a value indicating whether Full mode is turned on (true) or off (false).</summary>
    public bool Full { get; set; }

    /// <summary>Gets or sets a value indicating whether the views go on the real folders themselves (advanced; locks them for other programs while the server runs).</summary>
    public bool InPlace { get; set; }
}
