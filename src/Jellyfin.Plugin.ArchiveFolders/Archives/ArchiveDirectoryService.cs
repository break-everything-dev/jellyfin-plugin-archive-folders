// Parts of this file are adapted from Jellyfin 12.4, copyright Jellyfin Contributors (see NOTICE):
// MediaBrowser.Controller/Providers/DirectoryService.cs.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ArchiveFolders.Core.Mapping;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.IO;

namespace Jellyfin.Plugin.ArchiveFolders.Archives;

/// <summary>
/// A directory service in which archive sets are the folders (or files) they stand for (R4.1).
/// Plugin paths are answered from the archives; real paths from the server's own
/// <see cref="DirectoryService"/>, with archive sets in real directories presented as their
/// folders. Read-only: nothing can be moved or written.
/// </summary>
public sealed class ArchiveDirectoryService : IDirectoryService
{
    private readonly ArchiveService _archives;
    private readonly DirectoryService _real;
    private readonly Dictionary<string, FileSystemMetadata[]> _cache = new(StringComparer.Ordinal);

    /// <summary>Initializes a new instance of the <see cref="ArchiveDirectoryService"/> class.</summary>
    /// <param name="archives">The archive service.</param>
    /// <param name="fileSystem">The server's file system.</param>
    public ArchiveDirectoryService(ArchiveService archives, IFileSystem fileSystem)
    {
        _archives = archives;
        _real = new DirectoryService(fileSystem);
    }

    /// <summary>Builds the metadata of a node at a plugin path.</summary>
    /// <param name="path">Its path.</param>
    /// <param name="node">The node.</param>
    /// <returns>The metadata.</returns>
    public static FileSystemMetadata Meta(string path, VirtualNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        var file = node as VirtualFile;
        return new FileSystemMetadata
        {
            FullName = path,
            Name = node.Name,
            IsDirectory = file is null,
            Exists = true,
            Length = file?.Length ?? 0,
            Extension = file is null ? string.Empty : Path.GetExtension(node.Name),
            CreationTimeUtc = node.Modified,
            LastWriteTimeUtc = node.Modified,
        };
    }

    /// <inheritdoc />
    public FileSystemMetadata[] GetFileSystemEntries(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        lock (_cache)
        {
            if (_cache.TryGetValue(path, out var hit))
            {
                return hit;
            }
        }

        var entries = _archives.Paths.IsVirtual(path) ? VirtualEntries(path) : RealEntries(path);
        lock (_cache)
        {
            _cache[path] = entries;
        }

        return entries;
    }

    /// <inheritdoc />
    public List<FileSystemMetadata> GetDirectories(string path) => GetFileSystemEntries(path).Where(e => e.IsDirectory).ToList();

    /// <inheritdoc />
    public List<FileSystemMetadata> GetFiles(string path) => GetFileSystemEntries(path).Where(e => !e.IsDirectory).ToList();

    /// <inheritdoc />
    public FileSystemMetadata? GetFile(string path)
    {
        var entry = GetFileSystemEntry(path);
        return entry is { IsDirectory: false } ? entry : null;
    }

    /// <inheritdoc />
    public FileSystemMetadata? GetDirectory(string path)
    {
        var entry = GetFileSystemEntry(path);
        return entry is { IsDirectory: true } ? entry : null;
    }

    /// <inheritdoc />
    public FileSystemMetadata? GetFileSystemEntry(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (!_archives.Paths.IsVirtual(path))
        {
            return _real.GetFileSystemEntry(path);
        }

        using var lease = _archives.Find(path);
        return lease is null ? null : Meta(path, lease.Node);
    }

    /// <inheritdoc />
    public IReadOnlyList<string> GetFilePaths(string path) => GetFilePaths(path, false);

    /// <inheritdoc />
    public IReadOnlyList<string> GetFilePaths(string path, bool clearCache)
    {
        if (clearCache)
        {
            Invalidate(path);
        }

        return GetFiles(path).Select(f => f.FullName).ToList();
    }

    /// <inheritdoc />
    public void Invalidate(string path)
    {
        lock (_cache)
        {
            _cache.Remove(path);
        }

        _real.Invalidate(path);
    }

    /// <inheritdoc />
    public void Move(string source, string destination) => throw new NotSupportedException("Archives are read-only.");

    /// <inheritdoc />
    public bool IsAccessible(string path) => _archives.Paths.IsVirtual(path) || _real.IsAccessible(path);

    private FileSystemMetadata[] VirtualEntries(string path)
    {
        using var lease = _archives.Find(path);
        if (lease?.Node is not VirtualDirectory dir)
        {
            return [];
        }

        return dir.Children.Select(c => Meta(VirtualPaths.Child(path, c.Name), c)).ToArray();
    }

    private FileSystemMetadata[] RealEntries(string path)
    {
        var real = _real.GetFileSystemEntries(path);
        var layout = _archives.Layout(path);
        if (layout is null || (layout.Archives.Count == 0 && layout.Ignored.Count == 0))
        {
            return real;
        }

        var hide = new HashSet<string>(layout.Ignored.Select(i => i.Name), StringComparer.Ordinal);
        foreach (var set in layout.Archives)
        {
            hide.UnionWith(set.Pieces);
        }

        var result = real.Where(e => e.IsDirectory || !hide.Contains(e.Name)).ToList();
        foreach (var set in layout.Archives)
        {
            var first = Path.Combine(path, set.Pieces[0]);
            using var lease = _archives.OpenRoot(first);
            if (lease is not null)
            {
                result.Add(Meta(_archives.Paths.Root(first, set.DisplayName), lease.Node));
            }
        }

        return result.ToArray();
    }
}
