using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Jellyfin.Plugin.ArchiveFolders.Configuration;

/// <summary>
/// What a setting may be. Checked on the server before settings are saved, whether they come from
/// the settings page or the configuration API, and again when settings are used, because the
/// settings file can also be edited by hand.
/// </summary>
public static class SettingsRules
{
    /// <summary>Why a folder cannot hold the Full mode views, or null.</summary>
    /// <param name="folder">The folder; empty for the default.</param>
    /// <param name="libraryFolders">The real folders of all libraries.</param>
    /// <returns>The problem in plain words, or null.</returns>
    public static string? ViewsFolderProblem(string? folder, IEnumerable<string> libraryFolders)
    {
        ArgumentNullException.ThrowIfNull(libraryFolders);
        if (string.IsNullOrWhiteSpace(folder))
        {
            return null;
        }

        if (!Path.IsPathFullyQualified(folder))
        {
            return $"The folder for Full mode views must be a full path (it starts with '/'); '{folder}' is not.";
        }

        var root = Canonical(folder);
        if (Path.GetPathRoot(root) == root)
        {
            return "The folder for Full mode views cannot be the root of the file system.";
        }

        foreach (var library in libraryFolders.Where(Path.IsPathFullyQualified))
        {
            var other = Canonical(library);
            var relation = root == other ? "is"
                : other.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal) ? "contains"
                : root.StartsWith(Path.TrimEndingDirectorySeparator(other) + Path.DirectorySeparatorChar, StringComparison.Ordinal) ? "lies inside"
                : null;
            if (relation is not null)
            {
                return $"The folder for Full mode views, '{folder}', {relation} the library folder '{library}'. Views must be kept apart from the libraries: choose a folder that no library uses, contains or lies in.";
            }
        }

        return null;
    }

    /// <summary>Why the server cannot create views in a folder, or null. Leaves nothing behind.</summary>
    /// <param name="folder">A full path.</param>
    /// <returns>The problem in plain words, or null.</returns>
    public static string? WriteProblem(string folder)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        try
        {
            // The folder itself, or the nearest one that exists, where the rest would be created.
            var existing = Path.GetFullPath(folder);
            while (!Directory.Exists(existing))
            {
                if (File.Exists(existing))
                {
                    return $"The folder for Full mode views, '{folder}', cannot be used: '{existing}' is a file.";
                }

                existing = Path.GetDirectoryName(existing) ?? throw new DirectoryNotFoundException(folder);
            }

            var probe = Path.Combine(existing, ".archive-folders-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(probe);
            Directory.Delete(probe);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"The server's user cannot create folders for Full mode views in '{folder}': {ex.Message}";
        }
    }

    /// <summary>Why a port cannot be the loopback port, or null (0: chosen when the listener first starts).</summary>
    /// <param name="port">The port.</param>
    /// <returns>The problem in plain words, or null.</returns>
    public static string? PortProblem(int port)
        => port is >= 0 and <= 65535 ? null : $"The loopback port must be between 1 and 65535; {port} is not.";

    /// <summary>The problems with the plain values of the settings: port, limits, and names of formats and features.</summary>
    /// <param name="settings">The settings.</param>
    /// <param name="formats">The ids of all formats.</param>
    /// <param name="features">The names of all features.</param>
    /// <returns>One sentence per problem; empty when all is well.</returns>
    public static IEnumerable<string> ValueProblems(PluginConfiguration settings, IEnumerable<string> formats, IEnumerable<string> features)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (PortProblem(settings.LoopbackPort) is { } port)
        {
            yield return port;
        }

        if (settings.MaxDepth is < PluginConfiguration.MinDepth or > PluginConfiguration.MaxDepthLimit)
        {
            yield return $"The nesting depth limit must be between {PluginConfiguration.MinDepth} and {PluginConfiguration.MaxDepthLimit}; {settings.MaxDepth} is not.";
        }

        if (settings.MemoryCapMb is < PluginConfiguration.MinMemoryMb or > PluginConfiguration.MaxMemoryMb)
        {
            yield return $"The memory for reading archives must be between {PluginConfiguration.MinMemoryMb} and {PluginConfiguration.MaxMemoryMb} MB; {settings.MemoryCapMb} is not.";
        }

        foreach (var unknown in (settings.DisabledFormats ?? []).Except(formats, StringComparer.OrdinalIgnoreCase))
        {
            yield return $"There is no archive format '{unknown}'; known are: {string.Join(", ", formats)}.";
        }

        foreach (var unknown in (settings.DisabledFeatures ?? []).Except(features, StringComparer.OrdinalIgnoreCase))
        {
            yield return $"There is no feature '{unknown}'; known are: {string.Join(", ", features)}.";
        }
    }

    /// <summary>The path without '..', a trailing separator, or links in the parts that exist.</summary>
    private static string Canonical(string path)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var root = Path.GetPathRoot(full)!;
        var result = root;
        foreach (var part in full[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            result = Path.Combine(result, part);
            try
            {
                result = new DirectoryInfo(result).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? result;
            }
            catch (IOException)
            {
                // Not there (yet), or a loop of links: compared by its name.
            }
        }

        return Path.TrimEndingDirectorySeparator(result);
    }
}
