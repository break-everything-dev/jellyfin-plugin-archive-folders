using System;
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

    /// <summary>Initializes a new instance of the <see cref="ArchiveIgnoreRule"/> class.</summary>
    /// <param name="archives">Archive service.</param>
    /// <param name="mode">Mode service.</param>
    /// <param name="sync">Synchroniser (for the enabled state).</param>
    public ArchiveIgnoreRule(ArchiveService archives, ModeService mode, ArchiveSync sync)
    {
        _archives = archives;
        _mode = mode;
        _sync = sync;
    }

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
            return _archives.MightBeArchive(fileInfo.Name) && _archives.IsIgnoredPiece(fileInfo.FullName);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return false;
        }
    }
}
