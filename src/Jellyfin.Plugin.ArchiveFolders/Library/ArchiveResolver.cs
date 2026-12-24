// Parts of this file are adapted from Jellyfin 12.4, copyright Jellyfin Contributors (see NOTICE):
// Emby.Server.Implementations/Library/Resolvers/Audio/MusicAlbumResolver.cs and MusicArtistResolver.cs.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Emby.Naming.Audio;
using Emby.Naming.Common;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.ArchiveFolders.Archives;
using Jellyfin.Plugin.ArchiveFolders.Features;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Resolvers;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.ArchiveFolders.Library;

/// <summary>
/// Claims archive sets in real directories and resolves each one, through the server's own
/// resolvers, as the folder or file it stands for (R4.1). Also re-resolves real folders that hold
/// archives, so type detection that looks one level down (artist, series) sees them as folders.
/// </summary>
public sealed class ArchiveResolver : IItemResolver
{
    [ThreadStatic]
    private static HashSet<string>? _resolving;

    private readonly ArchiveService _archives;
    private readonly ILibraryManager _libraryManager;
    private readonly IFileSystem _fileSystem;
    private readonly ArchiveSync _sync;
    private readonly FeatureGuard _guard;
    private readonly NamingOptions _namingOptions;
    private readonly ILogger<ArchiveResolver> _logger;

    /// <summary>Initializes a new instance of the <see cref="ArchiveResolver"/> class.</summary>
    /// <param name="archives">Archive service.</param>
    /// <param name="libraryManager">Library manager.</param>
    /// <param name="fileSystem">File system.</param>
    /// <param name="sync">Archive item synchroniser.</param>
    /// <param name="guard">Feature guard.</param>
    /// <param name="namingOptions">The server's naming options.</param>
    /// <param name="logger">Logger.</param>
    public ArchiveResolver(ArchiveService archives, ILibraryManager libraryManager, IFileSystem fileSystem, ArchiveSync sync, FeatureGuard guard, NamingOptions namingOptions, ILogger<ArchiveResolver> logger)
    {
        _guard = guard;
        _namingOptions = namingOptions;
        _archives = archives;
        _libraryManager = libraryManager;
        _fileSystem = fileSystem;
        _sync = sync;
        _logger = logger;
    }

    /// <inheritdoc />
    public ResolverPriority Priority => ResolverPriority.Plugin;

    /// <inheritdoc />
    public BaseItem? ResolvePath(ItemResolveArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);
        try
        {
            if (args.Parent is null || args.Parent is AggregateFolder || args.Parent is UserRootFolder || !_sync.Enabled)
            {
                return null;
            }

            if (_archives.Paths.IsVirtual(args.Path))
            {
                return args.IsDirectory ? MusicFolder(args, new ArchiveDirectoryService(_archives, _fileSystem)) : null;
            }

            _resolving ??= new HashSet<string>(StringComparer.Ordinal);
            if (_resolving.Contains(args.Path))
            {
                return null;
            }

            return args.IsDirectory ? ResolveDirectory(args) : ResolveArchive(args);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException)
        {
            // Never fail a scan (R5.5): the server then treats the path as it would without the plugin.
            _logger.LogWarning("Archive Folders: could not resolve {Path}; leaving it to the server ({Error})", LogSafety.Redact(args.Path), LogSafety.Redact(ex));
            return null;
        }
    }

    private BaseItem? ResolveArchive(ItemResolveArgs args)
    {
        var name = Path.GetFileName(args.Path);
        if (!_archives.MightBeArchive(name))
        {
            return null;
        }

        var set = _archives.SetFor(args.Path);
        if (set is null || !_archives.IsUnderLibrary(args.Path))
        {
            return null;
        }

        var ds = new ArchiveDirectoryService(_archives, _fileSystem);
        var rootPath = _archives.Paths.Root(args.Path, set.DisplayName);
        var meta = ds.GetFileSystemEntry(rootPath);
        if (meta is null)
        {
            return null;
        }

        var item = Inner(args.Path, () => _libraryManager.ResolvePath(meta, args.Parent, ds, args.CollectionType));
        if (item is not null)
        {
            _sync.Notice(args.Path);
        }

        return item;
    }

    private BaseItem? ResolveDirectory(ItemResolveArgs args)
    {
        if (!args.FileSystemChildren.Any(c => !c.IsDirectory && _archives.MightBeArchive(c.Name)) && !_archives.HasHiddenSet(args.Path))
        {
            return null;
        }

        var layout = _archives.Layout(args.Path);
        if (layout is null || layout.Archives.Count == 0)
        {
            return null;
        }

        var ds = new ArchiveDirectoryService(_archives, _fileSystem);
        return MusicFolder(args, ds) ?? Inner(args.Path, () => _libraryManager.ResolvePath(args.FileInfo, args.Parent, ds, args.CollectionType));
    }

    /// <summary>
    /// Mirrors MusicAlbumResolver/MusicArtistResolver (12.4), which look into sub-folders with the
    /// server's own directory service and so cannot see into archives (B6).
    /// </summary>
    private BaseItem? MusicFolder(ItemResolveArgs args, ArchiveDirectoryService ds)
    {
        if (args.GetCollectionType() != CollectionType.music)
        {
            return null;
        }

        return _guard.Run<BaseItem?>(
            FeatureGuard.MusicFolders,
            () =>
            {
                var children = ds.GetFileSystemEntries(args.Path);
                if (children.Any(c => !c.IsDirectory && AudioFileParser.IsAudioFile(c.FullName, _namingOptions)))
                {
                    // Audio directly inside: the built-in album resolver sees this correctly.
                    return null;
                }

                if (!args.HasParent<MusicArtist>() && !args.HasParent<MusicAlbum>() && !IsArtistSubfolder(args.Path) && ContainsMusic(children, true, ds))
                {
                    return new MusicAlbum();
                }

                if (args.HasParent<MusicArtist>() || args.HasParent<MusicAlbum>() || args.Parent.IsRoot || children.Any(c => string.Equals(c.Name, "artist.nfo", StringComparison.OrdinalIgnoreCase)))
                {
                    return null;
                }

                var parser = new AlbumParser(_namingOptions);
                foreach (var dir in children.Where(c => c.IsDirectory))
                {
                    if (_namingOptions.ArtistSubfolders.Any(s => dir.Name.Equals(s, StringComparison.OrdinalIgnoreCase)))
                    {
                        return new MusicArtist();
                    }

                    if (!parser.IsMultiPart(dir.FullName) && ContainsMusic(ds.GetFileSystemEntries(dir.FullName), true, ds))
                    {
                        return new MusicArtist();
                    }
                }

                return null;
            },
            null);
    }

    private bool IsArtistSubfolder(string path)
    {
        var parent = Path.GetFileName(Path.GetDirectoryName(path) ?? string.Empty);
        return _namingOptions.ArtistSubfolders.Any(s => parent.Equals(s, StringComparison.OrdinalIgnoreCase));
    }

    private bool ContainsMusic(IReadOnlyCollection<FileSystemMetadata> list, bool allowSubfolders, ArchiveDirectoryService ds)
    {
        if (list.Any(f => !f.IsDirectory && AudioFileParser.IsAudioFile(f.FullName, _namingOptions)))
        {
            return true;
        }

        if (!allowSubfolders)
        {
            return false;
        }

        var parser = new AlbumParser(_namingOptions);
        var discs = 0;
        foreach (var dir in list.Where(f => f.IsDirectory))
        {
            if (ContainsMusic(ds.GetFileSystemEntries(dir.FullName), false, ds))
            {
                if (!parser.IsMultiPart(dir.FullName))
                {
                    return false;
                }

                discs++;
            }
        }

        return discs > 0;
    }

    private static BaseItem? Inner(string path, Func<BaseItem?> resolve)
    {
        _resolving ??= new HashSet<string>(StringComparer.Ordinal);
        _resolving.Add(path);
        try
        {
            return resolve();
        }
        finally
        {
            _resolving.Remove(path);
        }
    }
}
