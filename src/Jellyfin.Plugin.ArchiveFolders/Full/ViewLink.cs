using System;
using System.IO;

namespace Jellyfin.Plugin.ArchiveFolders.Full;

/// <summary>
/// What stands at a separate view's path V (ADR 0004 §5): an empty folder while the view is
/// mounted on it, and a symbolic link to the real folder X whenever it is not, so the server keeps
/// reaching ordinary content at the same paths before the plugin starts, after a crash, on disable
/// and with the plugin deleted by hand. Never recursive: nothing here walks into a folder.
/// </summary>
internal static class ViewLink
{
    /// <summary>Turns V into an empty folder to mount on (replacing the link).</summary>
    /// <param name="mountPoint">V.</param>
    /// <returns>Null when ready, otherwise why not.</returns>
    public static string? PrepareMountPoint(string mountPoint)
    {
        var info = new DirectoryInfo(mountPoint);
        if (info.LinkTarget is not null)
        {
            File.Delete(mountPoint);
        }
        else if (info.Exists)
        {
            using var entries = Directory.EnumerateFileSystemEntries(mountPoint).GetEnumerator();
            if (entries.MoveNext())
            {
                return $"'{mountPoint}' is not empty; the view is not mounted over content";
            }

            return null;
        }
        else if (File.Exists(mountPoint))
        {
            return $"'{mountPoint}' is a file";
        }

        Directory.CreateDirectory(mountPoint);
        return null;
    }

    /// <summary>Puts the link to X at V (after the view is unmounted). An empty folder there is replaced; anything else is left alone.</summary>
    /// <param name="mountPoint">V.</param>
    /// <param name="realFolder">X.</param>
    public static void Restore(string mountPoint, string realFolder)
    {
        var info = new DirectoryInfo(mountPoint);
        if (info.LinkTarget is not null)
        {
            if (string.Equals(info.LinkTarget, realFolder, StringComparison.Ordinal))
            {
                return;
            }

            File.Delete(mountPoint);
        }
        else if (info.Exists)
        {
            Directory.Delete(mountPoint);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(mountPoint)!);
        File.CreateSymbolicLink(mountPoint, realFolder);
    }

    /// <summary>Removes V (link or empty folder) and its now empty parent folder, once no library uses it.</summary>
    /// <param name="mountPoint">V.</param>
    public static void Remove(string mountPoint)
    {
        var info = new DirectoryInfo(mountPoint);
        if (info.LinkTarget is not null)
        {
            File.Delete(mountPoint);
        }
        else if (info.Exists)
        {
            Directory.Delete(mountPoint);
        }

        var parent = Path.GetDirectoryName(mountPoint);
        if (parent is not null && Directory.Exists(parent) && !Directory.EnumerateFileSystemEntries(parent).GetEnumerator().MoveNext())
        {
            Directory.Delete(parent);
        }
    }
}
