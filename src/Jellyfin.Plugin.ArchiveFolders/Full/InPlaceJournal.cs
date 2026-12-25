using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Jellyfin.Plugin.ArchiveFolders.Full;

/// <summary>
/// The user data of a library folder while its mode is switched in place, on the disk: the old items
/// are gone before the new ones exist, so in between nothing else holds it. One small file per
/// folder, there only during the switch; one that is found at start-up belongs to a switch that was
/// cut off.
/// </summary>
/// <param name="folder">The plugin's folder in the server's data folder.</param>
internal sealed class InPlaceJournal(string folder)
{
    private const string Prefix = "switch-";

    /// <summary>Gets the user data kept for a real folder, or null if no switch in place of it was cut off.</summary>
    /// <param name="realFolder">The real folder.</param>
    /// <returns>The data.</returns>
    public IReadOnlyList<IdentityCarry.Saved>? Find(string realFolder)
    {
        var file = FileOf(realFolder);
        if (!File.Exists(file))
        {
            return null;
        }

        try
        {
            using var stream = File.OpenRead(file);
            return JsonSerializer.Deserialize<List<IdentityCarry.Saved>>(stream);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Written in one step, so it is never half a file; unreadable otherwise: the switch is
            // still finished, without the data.
            return [];
        }
    }

    /// <summary>Keeps the user data of a real folder until the switch is done.</summary>
    /// <param name="realFolder">The real folder.</param>
    /// <param name="saved">The data.</param>
    public void Keep(string realFolder, IReadOnlyList<IdentityCarry.Saved> saved)
        => Durable.Replace(FileOf(realFolder), stream => JsonSerializer.Serialize(stream, saved));

    /// <summary>Forgets the user data of a real folder.</summary>
    /// <param name="realFolder">The real folder.</param>
    public void Forget(string realFolder) => Durable.Delete(FileOf(realFolder));

    /// <summary>Forgets everything (uninstall).</summary>
    public void Clear()
    {
        foreach (var file in Directory.Exists(folder) ? Directory.GetFiles(folder, Prefix + "*") : [])
        {
            Durable.Delete(file);
        }
    }

    private string FileOf(string realFolder) => Path.Combine(folder, Prefix + ModeService.ViewName(realFolder).Split('/')[0] + ".json");
}
