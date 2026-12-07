using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using ArchiveFolders.Core.IO;
using ArchiveFolders.Core.Mapping;
using Microsoft.Win32.SafeHandles;

namespace ArchiveFolders.Core.View;

/// <summary>
/// The read-only view of one real directory tree in which every usable archive set is the folder
/// (or file) it contains: the filesystem operations behind Full mode (spec R7.3), with no mount.
/// A thin, platform-specific layer maps them onto FUSE. Paths are '/'-separated and relative to the
/// view's root ("/" is the root). Real files pass through unchanged; the pieces of an archive set are
/// replaced by one entry with the set's display name. Archives are opened only when something inside
/// them is listed or read, and at most <see cref="MaxOpenArchives"/> stay open.
/// </summary>
public sealed class ArchiveView : IDisposable
{
    private readonly string _root;
    private readonly Func<Action<string>, ArchiveFileSystem> _newFileSystem;
    private readonly Action<string> _warn;
    private readonly Lock _lock = new();
    private readonly LinkedList<OpenArchive> _open = new();
    private readonly Dictionary<string, (DateTime Stamp, DirectoryLayout Layout)> _layouts = new(StringComparer.Ordinal);
    private bool _disposed;

    /// <summary>Initializes a new instance of the <see cref="ArchiveView"/> class.</summary>
    /// <param name="root">The real directory the view shows.</param>
    /// <param name="newFileSystem">Creates an archive file system with the current settings.</param>
    /// <param name="warn">Receives warnings (skipped archives and the like).</param>
    /// <param name="maxOpenArchives">How many archive sets may stay open at once.</param>
    public ArchiveView(string root, Func<Action<string>, ArchiveFileSystem> newFileSystem, Action<string>? warn = null, int maxOpenArchives = 32)
    {
        ArgumentNullException.ThrowIfNull(root);
        _root = Path.GetFullPath(root);
        _newFileSystem = newFileSystem ?? throw new ArgumentNullException(nameof(newFileSystem));
        _warn = warn ?? (_ => { });
        MaxOpenArchives = Math.Max(1, maxOpenArchives);
    }

    /// <summary>Gets the most archive sets kept open at once.</summary>
    public int MaxOpenArchives { get; }

    /// <summary>Gets the number of archive sets open now.</summary>
    public int OpenArchives
    {
        get
        {
            lock (_lock)
            {
                return _open.Count;
            }
        }
    }

    /// <summary>Gets an entry's attributes.</summary>
    /// <param name="path">View path.</param>
    /// <returns>The entry, or null if there is none.</returns>
    public ViewEntry? Stat(string path)
    {
        var parts = Split(path);
        if (parts.Count == 0)
        {
            return Directory.Exists(_root) ? new ViewEntry(string.Empty, true, 0, Directory.GetLastWriteTimeUtc(_root)) : null;
        }

        var target = Resolve(parts);
        return target?.Entry(parts[^1]);
    }

    /// <summary>Lists a directory.</summary>
    /// <param name="path">View path of a directory.</param>
    /// <returns>Its entries, or null if it is not a directory.</returns>
    public IReadOnlyList<ViewEntry>? List(string path)
    {
        var parts = Split(path);
        var target = parts.Count == 0 ? Target.Real(_root, true) : Resolve(parts);
        if (target is null)
        {
            return null;
        }

        if (target.Node is VirtualDirectory dir)
        {
            return dir.Children.Select(c => Target.FromNode(c, target.Lease).Entry(c.Name)).ToList();
        }

        if (target.RealPath is null || !target.IsDirectory)
        {
            return null;
        }

        return ListReal(target.RealPath);
    }

    /// <summary>Opens a file for reading.</summary>
    /// <param name="path">View path of a file.</param>
    /// <returns>A handle, or null if there is no such file.</returns>
    public ViewHandle? Open(string path)
    {
        var parts = Split(path);
        if (parts.Count == 0)
        {
            return null;
        }

        var target = Resolve(parts);
        if (target is null || target.IsDirectory)
        {
            return null;
        }

        if (target.Node is VirtualFile file)
        {
            return new ViewHandle(file.OpenRead(), target.Lease);
        }

        var handle = File.OpenHandle(target.RealPath!, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return new ViewHandle(new RealFileSource(handle), null);
    }

    /// <summary>
    /// Forgets every cached directory layout and closes archives nobody reads, so changed settings
    /// (nested archives, disabled formats, limits) apply to what is listed next. Open files keep
    /// reading what they opened.
    /// </summary>
    public void Invalidate()
    {
        lock (_lock)
        {
            _layouts.Clear();
            foreach (var archive in _open)
            {
                archive.Release();
            }

            _open.Clear();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            foreach (var archive in _open)
            {
                archive.Release();
            }

            _open.Clear();
        }
    }

    private static List<string> Split(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (parts.Any(p => p is "." or ".."))
        {
            throw new ArgumentException("Path segments '.' and '..' are not allowed.", nameof(path));
        }

        return parts;
    }

    private List<ViewEntry> ListReal(string directory)
    {
        var layout = Layout(directory);
        var hidden = new HashSet<string>(layout?.Archives.SelectMany(s => s.Pieces) ?? [], StringComparer.Ordinal);
        var list = new List<ViewEntry>();
        foreach (var entry in new DirectoryInfo(directory).EnumerateFileSystemInfos())
        {
            if (entry is DirectoryInfo)
            {
                list.Add(new ViewEntry(entry.Name, true, 0, entry.LastWriteTimeUtc));
            }
            else if (!hidden.Contains(entry.Name) && entry is FileInfo { LinkTarget: null } file)
            {
                list.Add(new ViewEntry(file.Name, false, file.Length, file.LastWriteTimeUtc));
            }
        }

        foreach (var set in layout?.Archives ?? [])
        {
            if (set.Problem is not null)
            {
                // Skipped whole (R3.2): its pieces stay hidden, so nothing half-readable is shown.
                _warn($"Skipping split set '{set.DisplayName}' in '{directory}': {set.Problem}.");
                continue;
            }

            if (set.IsFile)
            {
                // A single-file set (name.mkv.gz, name.mkv.001...) needs opening for its length.
                var target = OpenSet(directory, set);
                if (target is not null)
                {
                    list.Add(target.Entry(set.DisplayName));
                }
            }
            else
            {
                list.Add(new ViewEntry(set.DisplayName, true, 0, set.Pieces.Max(p => File.GetLastWriteTimeUtc(Path.Combine(directory, p)))));
            }
        }

        return [.. list.OrderBy(e => e.Name, StringComparer.Ordinal)];
    }

    private Target? Resolve(List<string> parts)
    {
        var current = Target.Real(_root, true);
        foreach (var part in parts)
        {
            if (current.Node is VirtualDirectory dir)
            {
                var child = dir.Child(part);
                if (child is null)
                {
                    return null;
                }

                current = Target.FromNode(child, current.Lease);
                continue;
            }

            if (current.RealPath is null || !current.IsDirectory)
            {
                return null;
            }

            var next = ResolveReal(current.RealPath, part);
            if (next is null)
            {
                return null;
            }

            current = next;
        }

        return current;
    }

    private Target? ResolveReal(string directory, string name)
    {
        var layout = Layout(directory);
        var set = layout?.Archives.FirstOrDefault(s => string.Equals(s.DisplayName, name, StringComparison.Ordinal));
        if (set is not null)
        {
            return OpenSet(directory, set);
        }

        if (layout is not null && layout.Archives.Any(s => s.Pieces.Contains(name, StringComparer.Ordinal)))
        {
            return null;
        }

        var path = Path.Combine(directory, name);
        var info = new FileInfo(path);
        if (info.Exists && info.LinkTarget is null)
        {
            return Target.Real(path, false);
        }

        return Directory.Exists(path) ? Target.Real(path, true) : null;
    }

    private DirectoryLayout? Layout(string directory)
    {
        DateTime stamp;
        try
        {
            stamp = Directory.GetLastWriteTimeUtc(directory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        lock (_lock)
        {
            if (_layouts.TryGetValue(directory, out var hit) && hit.Stamp == stamp)
            {
                return hit.Layout;
            }
        }

        var info = new DirectoryInfo(directory);
        var files = info.EnumerateFiles().Where(f => f.LinkTarget is null).Select(f => new DirectoryFile(f.Name, f.Length)).ToList();
        var dirs = info.EnumerateDirectories().Select(d => d.Name).ToList();
        using var fs = _newFileSystem(_warn);
        var layout = fs.Layout(files, dirs, directory);
        lock (_lock)
        {
            if (_layouts.Count > 4096)
            {
                _layouts.Clear();
            }

            _layouts[directory] = (stamp, layout);
        }

        return layout;
    }

    private Target? OpenSet(string directory, ArchiveSet set)
    {
        var key = Path.Combine(directory, set.Pieces[0]);
        var stamp = string.Join('|', set.Pieces.Select(p =>
        {
            var info = new FileInfo(Path.Combine(directory, p));
            return info.Exists ? $"{info.Length}:{info.LastWriteTimeUtc.Ticks}" : "missing";
        }));

        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            for (var node = _open.First; node is not null; node = node.Next)
            {
                if (node.Value.Key == key)
                {
                    if (node.Value.Stamp == stamp)
                    {
                        _open.Remove(node);
                        _open.AddFirst(node);
                        return Target.FromNode(node.Value.Root, node.Value);
                    }

                    _open.Remove(node);
                    node.Value.Release();
                    break;
                }
            }
        }

        var fs = _newFileSystem(_warn);
        VirtualNode? root;
        try
        {
            root = fs.Open(directory, set);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _warn($"Skipping '{key}': {ex.Message}");
            root = null;
        }

        if (root is null)
        {
            fs.Dispose();
            return null;
        }

        var archive = new OpenArchive(key, stamp, fs, root);
        lock (_lock)
        {
            _open.AddFirst(archive);
            while (_open.Count > MaxOpenArchives)
            {
                var last = _open.Last!.Value;
                _open.RemoveLast();
                last.Release();
            }
        }

        return Target.FromNode(root, archive);
    }

    /// <summary>One open archive set; closed when evicted and no handle reads from it any more.</summary>
    internal sealed class OpenArchive
    {
        private readonly ArchiveFileSystem _fileSystem;
        private int _references = 1;

        public OpenArchive(string key, string stamp, ArchiveFileSystem fileSystem, VirtualNode root)
        {
            Key = key;
            Stamp = stamp;
            _fileSystem = fileSystem;
            Root = root;
        }

        public string Key { get; }

        public string Stamp { get; }

        public VirtualNode Root { get; }

        public void AddReference() => Interlocked.Increment(ref _references);

        public void Release()
        {
            if (Interlocked.Decrement(ref _references) == 0)
            {
                _fileSystem.Dispose();
            }
        }
    }

    private sealed class Target
    {
        private Target(string? realPath, VirtualNode? node, bool isDirectory, OpenArchive? lease)
        {
            RealPath = realPath;
            Node = node;
            IsDirectory = isDirectory;
            Lease = lease;
        }

        public string? RealPath { get; }

        public VirtualNode? Node { get; }

        public bool IsDirectory { get; }

        public OpenArchive? Lease { get; }

        public static Target Real(string path, bool isDirectory) => new(path, null, isDirectory, null);

        public static Target FromNode(VirtualNode node, OpenArchive? lease) => new(null, node, node is VirtualDirectory, lease);

        public ViewEntry Entry(string name)
        {
            if (Node is VirtualFile file)
            {
                return new ViewEntry(name, false, file.Length, file.Modified);
            }

            if (Node is not null)
            {
                return new ViewEntry(name, true, 0, Node.Modified);
            }

            return IsDirectory
                ? new ViewEntry(name, true, 0, Directory.GetLastWriteTimeUtc(RealPath!))
                : new ViewEntry(name, false, new FileInfo(RealPath!).Length, File.GetLastWriteTimeUtc(RealPath!));
        }
    }

    private sealed class RealFileSource : IByteSource
    {
        private readonly SafeFileHandle _handle;

        public RealFileSource(SafeFileHandle handle)
        {
            _handle = handle;
            Length = RandomAccess.GetLength(handle);
        }

        public long Length { get; }

        public int ReadAt(long position, Span<byte> buffer) => RandomAccess.Read(_handle, buffer, position);

        public void Dispose() => _handle.Dispose();
    }
}
