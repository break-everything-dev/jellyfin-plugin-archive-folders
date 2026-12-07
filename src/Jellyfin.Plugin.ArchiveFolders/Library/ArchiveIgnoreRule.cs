using System;
using System.IO;
using System.Linq;
using Emby.Naming.Common;
using Jellyfin.Plugin.ArchiveFolders.Archives;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Resolvers;
using MediaBrowser.Model.IO;

namespace Jellyfin.Plugin.ArchiveFolders.Library;

/// <summary>Hides the second and later pieces of split sets and recovery files (R3.7): the set appears once.</summary>
public sealed class ArchiveIgnoreRule : IResolverIgnoreRule
{
    private readonly ArchiveService _archives;
    private readonly ModeService _mode;
    private readonly ArchiveSync _sync;
    private readonly NamingOptions _namingOptions;

    /// <summary>Initializes a new instance of the <see cref="ArchiveIgnoreRule"/> class.</summary>
    /// <param name="archives">Archive service.</param>
    /// <param name="mode">Mode service.</param>
    /// <param name="sync">Synchroniser (for the enabled state).</param>
    /// <param name="namingOptions">The server's naming options.</param>
    public ArchiveIgnoreRule(ArchiveService archives, ModeService mode, ArchiveSync sync, NamingOptions namingOptions)
    {
        _namingOptions = namingOptions;
        _archives = archives;
        _mode = mode;
        _sync = sync;
    }

    private static bool IsFolderOf(Folder folder, string dir)
        => string.Equals(folder.Path, dir, StringComparison.Ordinal)
            || (folder is CollectionFolder collection && collection.PhysicalLocations.Contains(dir, StringComparer.Ordinal));

    /// <inheritdoc />
    public bool ShouldIgnore(FileSystemMetadata fileInfo, BaseItem? parent)
    {
        ArgumentNullException.ThrowIfNull(fileInfo);
        if (fileInfo.IsDirectory || !_mode.IsBasic || !_sync.Enabled || _archives.Paths.IsVirtual(fileInfo.FullName))
        {
            return false;
        }

        try
        {
            if (!_archives.MightBeArchive(fileInfo.Name))
            {
                return false;
            }

            if (_archives.IsIgnoredPiece(fileInfo.FullName))
            {
                return true;
            }

            // The server counts ".001" as a video extension, so its multi-file resolvers would take
            // the first piece of a numbered set as a video before any plugin resolver sees it. Such a
            // set is hidden here and its item is created by the synchroniser under the same parent.
            var ext = Path.GetExtension(fileInfo.Name);
            if ((_namingOptions.VideoFileExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase) || _namingOptions.AudioFileExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase))
                && _archives.SetFor(fileInfo.FullName) is not null)
            {
                var dir = Path.GetDirectoryName(fileInfo.FullName)!;
                _archives.MarkHiddenSet(dir);
                if (parent is Folder folder && IsFolderOf(folder, dir))
                {
                    _sync.AddOwnRoot(fileInfo.FullName, folder);
                }

                return true;
            }

            return false;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return false;
        }
    }
}
