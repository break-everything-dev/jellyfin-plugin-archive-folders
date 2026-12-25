using System;
using System.IO;
using System.Linq;
using System.Text;

namespace Jellyfin.Plugin.ArchiveFolders.Full;

/// <summary>Reads the mount table of the server's process (<c>/proc/self/mountinfo</c>). Linux only.</summary>
internal static class MountTable
{
    /// <summary>Checks whether a folder is the mount point of a view of this plugin (alive or stale).</summary>
    /// <param name="folder">The folder.</param>
    /// <returns>True if it is.</returns>
    public static bool IsArchiveView(string folder) => ConnectionOf(folder) is not null;

    /// <summary>Gets the number of the FUSE connection behind a view (the name of its folder in fusectl).</summary>
    /// <param name="folder">The mount point.</param>
    /// <returns>The number, or null if no view of this plugin is mounted there.</returns>
    public static string? ConnectionOf(string folder)
    {
        var target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        string[] lines;
        try
        {
            lines = File.ReadAllLines("/proc/self/mountinfo");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        string? connection = null;
        foreach (var line in lines)
        {
            // id parent major:minor root mountpoint options [optional...] - fstype source superoptions
            var fields = line.Split(' ');
            var dash = Array.IndexOf(fields, "-");
            if (fields.Length < 5 || dash < 0 || dash + 1 >= fields.Length)
            {
                continue;
            }

            if (fields[dash + 1] == FuseMount.FsType && string.Equals(Unescape(fields[4]), target, StringComparison.Ordinal))
            {
                // The number is the minor part of the device; the last one listed is on top.
                connection = fields[2][(fields[2].IndexOf(':', StringComparison.Ordinal) + 1)..];
            }
        }

        return connection;
    }

    /// <summary>Decodes the octal escapes (\040 for a space...) the kernel uses in mountinfo.</summary>
    /// <param name="field">The field.</param>
    /// <returns>The path.</returns>
    internal static string Unescape(string field)
    {
        if (!field.Contains('\\', StringComparison.Ordinal))
        {
            return field;
        }

        var bytes = new System.Collections.Generic.List<byte>(field.Length);
        for (var i = 0; i < field.Length; i++)
        {
            if (field[i] == '\\' && i + 3 < field.Length && field.Skip(i + 1).Take(3).All(c => c is >= '0' and <= '7'))
            {
                bytes.Add(Convert.ToByte(field.Substring(i + 1, 3), 8));
                i += 3;
            }
            else
            {
                bytes.AddRange(Encoding.UTF8.GetBytes(field[i].ToString()));
            }
        }

        return Encoding.UTF8.GetString(bytes.ToArray());
    }
}
