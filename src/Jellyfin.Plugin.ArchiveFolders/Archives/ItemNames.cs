using System;
using System.IO;
using System.Linq;
using MediaBrowser.Controller.Entities;

namespace Jellyfin.Plugin.ArchiveFolders.Archives;

/// <summary>
/// The server names many items after their path, and in Basic mode that path carries a few
/// characters escaped (<see cref="VirtualPaths.EscapeSegment"/>): "100% Real" would be shown as
/// "100%25 Real". Items get the real name when they are added, before their first metadata refresh, so
/// searches with online providers use it too.
/// </summary>
internal static class ItemNames
{
    /// <summary>Gives an item the name its path stands for, if the server took the name from the path.</summary>
    /// <param name="item">An item from an archive.</param>
    /// <returns>True if a name changed.</returns>
    public static bool Restore(BaseItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var changed = false;
        if (Real(item.Path, item.Name) is { } name)
        {
            item.Name = name;
            changed = true;
        }

        if (item is Book book && Real(item.Path, book.SeriesName) is { } series)
        {
            book.SeriesName = series;
            changed = true;
        }

        return changed;
    }

    /// <summary>The real name behind a name taken from a path, or null if it needs no change.</summary>
    /// <param name="path">The item's plugin path.</param>
    /// <param name="name">The name the server gave.</param>
    /// <returns>The name, or null.</returns>
    internal static string? Real(string? path, string? name)
    {
        if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(name) || !name.Contains('%', StringComparison.Ordinal))
        {
            return null;
        }

        // The server takes names from the item's own path segment or its folder's.
        var segments = path.Split('/').TakeLast(2).ToArray();
        if (!segments.Any(s => s.Contains(name, StringComparison.Ordinal)))
        {
            return null;
        }

        // Folders are named after the entry itself, not after the path: those names are real already.
        foreach (var entry in segments.Select(VirtualPaths.UnescapeSegment))
        {
            if (string.Equals(name, entry, StringComparison.Ordinal) || string.Equals(name, Path.GetFileNameWithoutExtension(entry), StringComparison.Ordinal))
            {
                return null;
            }
        }

        var real = VirtualPaths.UnescapeSegment(name);
        return string.Equals(real, name, StringComparison.Ordinal) ? null : real;
    }
}
