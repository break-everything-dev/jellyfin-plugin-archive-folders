using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using ArchiveFolders.Core.IO;
using ArchiveFolders.Core.Mapping;
using Microsoft.Win32.SafeHandles;

namespace ArchiveFolders.Core.View;

/// <summary>
/// The view of one real directory tree in which every usable archive set is the folder (or file)
/// it contains: the filesystem operations behind Full mode (spec R7.3), with no mount. Ordinary
/// files and folders pass through for reading and, through <see cref="ForWrite"/>, for changes;
/// archives, their pieces and everything inside them are read-only (ADR 0004 §3).
/// A thin, platform-specific layer maps them onto FUSE. Paths are '/'-separated and relative to the
/// view's root ("/" is the root). Real files pass through unchanged; the pieces of an archive set are
/// replaced by one entry with the set's display name. Archives are opened only when something inside
/// them is listed or read, and at most <see cref="MaxOpenArchives"/> stay open.
/// Symbolic links are shown as links (ADR 0005). Once <see cref="MapLinks"/> has told the view
/// where it is mounted, <see cref="ReadLink"/> gives targets that resolve back into the view:
/// targets inside the real folder are mapped to the same place in the view, targets outside it to
/// the unlisted <see cref="LinkNamespace"/>, where the same archive rules apply. A link whose name
/// makes it a piece of an archive set is read as that piece.
/// </summary>
public sealed class ArchiveView : IDisposable
{
    /// <summary>
    /// The name, at the view's root, under which link targets outside the real folder are reached
    /// (<c>/.archivefolders-links/abs/path</c>). It is never listed, and only paths at or below a
    /// target that <see cref="ReadLink"/> has given out resolve there.
    /// </summary>
    public const string LinkNamespace = ".archivefolders-links";

    private readonly string _root;
    private readonly Func<Action<string>, ArchiveFileSystem> _newFileSystem;
    private readonly Action<string> _warn;
    private readonly Lock _lock = new();
    private readonly LinkedList<OpenArchive> _open = new();
    private readonly Dictionary<string, (DateTime Stamp, DirectoryLayout Layout)> _layouts = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _linkTargets = new(StringComparer.Ordinal);
    private string? _source;
    private string? _viewPath;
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

    /// <summary>
    /// Gets the real root as a path that names the folder itself: the root may be a link to it
    /// (<c>/proc/self/fd/N</c> below a view in place), which calls that do not follow links
    /// (lstat, lchown) would otherwise act on.
    /// </summary>
    private string RootSelf => Path.TrimEndingDirectorySeparator(_root) + "/.";

    /// <summary>Tells the view where it is shown, so links can be mapped back into it (<see cref="ReadLink"/>).</summary>
    /// <param name="source">The real folder as users and link targets name it.</param>
    /// <param name="viewPath">Where the view is mounted.</param>
    public void MapLinks(string source, string viewPath)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(viewPath);
        _source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
        _viewPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(viewPath));
    }

    /// <summary>
    /// Gets the target to report for a link shown at a view path. Without <see cref="MapLinks"/> it is
    /// the link's own target. With it: a relative target that stays inside the real folder is
    /// returned unchanged; any other target inside the real folder becomes the same place in the
    /// view; a target outside it becomes its path under <see cref="LinkNamespace"/>, which is then
    /// reachable. So the kernel always resolves a link back into the view, never around it.
    /// </summary>
    /// <param name="path">View path of a link.</param>
    /// <returns>The target, or null if the path is not a link.</returns>
    public string? ReadLink(string path)
    {
        var parts = Split(path);
        if (parts.Count == 0)
        {
            return null;
        }

        var target = Resolve(parts);
        if (target?.RealPath is null || target.Node is not null)
        {
            return null;
        }

        var raw = new FileInfo(target.RealPath).LinkTarget;
        if (raw is null || _source is null || _viewPath is null)
        {
            return raw;
        }

        var linked = IsLinked(parts);
        var linkDirectory = linked
            ? "/" + string.Join('/', parts.Skip(1).Take(parts.Count - 2))
            : _source + (parts.Count > 1 ? "/" + string.Join('/', parts.Take(parts.Count - 1)) : string.Empty);
        var absolute = Path.TrimEndingDirectorySeparator(Path.GetFullPath(raw, linkDirectory));
        if (Within(absolute, _source))
        {
            if (!linked && !Path.IsPathRooted(raw) && StaysInside(parts.Count - 1, raw))
            {
                return raw;
            }

            var relative = Path.GetRelativePath(_source, absolute);
            return relative == "." ? _viewPath : _viewPath + "/" + relative;
        }

        _linkTargets.TryAdd(absolute, 0);
        return _viewPath + "/" + LinkNamespace + (absolute == "/" ? string.Empty : absolute);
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

        if (target.IsSynthetic)
        {
            // A folder on the way to a link target: passable, but nothing in it is shown.
            return [];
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

    /// <summary>Gets the real path of an ordinary file or folder shown at a view path.</summary>
    /// <param name="path">View path.</param>
    /// <returns>The real path, or null if the path is archive-owned or does not exist.</returns>
    public string? RealPathOf(string path)
    {
        var parts = Split(path);
        if (parts.Count == 0)
        {
            return RootSelf;
        }

        var target = Resolve(parts);
        return target?.Node is null ? target?.RealPath : null;
    }

    /// <summary>
    /// Classifies a view path for a change (create, write, delete, rename, attributes): ordinary
    /// paths map to the same place in the real folder; archives, the pieces of split sets, the entry
    /// shown for a set and everything inside it are refused (ADR 0004 §3).
    /// </summary>
    /// <param name="path">View path.</param>
    /// <returns>Where the change lands, or why it is refused.</returns>
    public WriteTarget ForWrite(string path)
    {
        var parts = Split(path);
        if (parts.Count == 0)
        {
            return new WriteTarget(RootSelf, Directory.Exists(_root), true, WriteRefusal.None);
        }

        Target? parent;
        string name;
        if (IsLinked(parts))
        {
            // Below the link namespace only a link target itself, or what lies inside it, changes.
            var absolute = LinkedPath(parts);
            var top = LinkTargetOf(absolute);
            if (top is null)
            {
                return new WriteTarget(null, Stat(path) is not null, false, WriteRefusal.NotShown);
            }

            if (string.Equals(absolute, top, StringComparison.Ordinal))
            {
                var directory = Path.GetDirectoryName(top);
                if (directory is null)
                {
                    return new WriteTarget(null, true, true, WriteRefusal.NotShown);
                }

                parent = Target.Real(directory, true);
                name = Path.GetFileName(top);
            }
            else
            {
                parent = Resolve(parts.GetRange(0, parts.Count - 1));
                name = parts[^1];
            }
        }
        else if (parts.Count == 1 && _source is not null && string.Equals(parts[0], LinkNamespace, StringComparison.Ordinal))
        {
            return new WriteTarget(null, true, true, WriteRefusal.NotShown);
        }
        else
        {
            parent = parts.Count == 1 ? Target.Real(_root, true) : Resolve(parts.GetRange(0, parts.Count - 1));
            name = parts[^1];
        }

        if (parent is null)
        {
            return new WriteTarget(null, false, false, WriteRefusal.NoParent);
        }

        if (parent.IsSynthetic)
        {
            return new WriteTarget(null, Stat(path) is not null, false, WriteRefusal.NotShown);
        }

        if (parent.Node is not null)
        {
            return new WriteTarget(null, true, false, WriteRefusal.ArchiveOwned);
        }

        if (!parent.IsDirectory || parent.RealPath is null)
        {
            return new WriteTarget(null, false, false, WriteRefusal.ParentNotDirectory);
        }

        var layout = Layout(parent.RealPath);
        if (layout is not null && IsArchiveOwned(layout, name))
        {
            return new WriteTarget(null, true, false, WriteRefusal.ArchiveOwned);
        }

        var real = Path.Combine(parent.RealPath, name);
        var info = new FileInfo(real);
        if (info.LinkTarget is not null)
        {
            // The link itself (deleted, renamed or re-owned as in the real folder). Writes to what it
            // points at arrive at the target's own path in the view and are classified there.
            return new WriteTarget(real, true, false, WriteRefusal.None);
        }

        if (info.Exists)
        {
            return new WriteTarget(real, true, false, WriteRefusal.None);
        }

        return Directory.Exists(real)
            ? new WriteTarget(real, true, true, WriteRefusal.None)
            : new WriteTarget(real, false, false, WriteRefusal.None);
    }

    /// <summary>
    /// Gets whether a real folder holds an archive-owned file at any depth: renaming or deleting it
    /// would move or delete the archive with it, which the view refuses (R2.1).
    /// </summary>
    /// <param name="realDirectory">A real folder below the view's root.</param>
    /// <returns>True if an archive set lies somewhere below it.</returns>
    public bool HoldsArchives(string realDirectory)
    {
        var pending = new Stack<string>();
        pending.Push(realDirectory);
        while (pending.Count > 0)
        {
            var directory = pending.Pop();
            var layout = Layout(directory);
            if (layout is null)
            {
                // Unreadable: assume the worst, so nothing that might hold an archive moves.
                return true;
            }

            if (HoldsAnArchive(layout))
            {
                return true;
            }

            foreach (var sub in new DirectoryInfo(directory).EnumerateDirectories().Where(d => d.LinkTarget is null))
            {
                pending.Push(sub.FullName);
            }
        }

        return false;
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

    /// <summary>
    /// Whether a name in a real folder is archive-owned: a piece of any recognised set (usable,
    /// broken, or ignored because a real folder has its name), the entry shown for a usable set,
    /// or a recovery/checksum file in a folder that holds an archive (R3.7, R7.3). Without an
    /// archive beside it a recovery file is an ordinary file.
    /// </summary>
    private static bool IsArchiveOwned(DirectoryLayout layout, string name)
        => layout.Archives.Any(s => s.Pieces.Contains(name, StringComparer.Ordinal) || (s.Problem is null && string.Equals(s.DisplayName, name, StringComparison.Ordinal)))
            || layout.Ignored.Any(i => string.Equals(i.Name, name, StringComparison.Ordinal)
                && (i.Reason != SplitSetDetector.RecoveryReason || HoldsAnArchive(layout)));

    /// <summary>Whether a folder itself holds an archive: a recognised set, or one ignored for a name collision.</summary>
    private static bool HoldsAnArchive(DirectoryLayout layout)
        => layout.Archives.Count > 0 || layout.Ignored.Any(i => i.Reason != SplitSetDetector.RecoveryReason);

    private List<ViewEntry> ListReal(string directory)
    {
        var layout = Layout(directory);
        var hidden = new HashSet<string>(layout?.Archives.SelectMany(s => s.Pieces) ?? [], StringComparer.Ordinal);
        var list = new List<ViewEntry>();
        var atRoot = _source is not null && string.Equals(Path.TrimEndingDirectorySeparator(directory), Path.TrimEndingDirectorySeparator(_root), StringComparison.Ordinal);
        foreach (var entry in new DirectoryInfo(directory).EnumerateFileSystemInfos())
        {
            if (hidden.Contains(entry.Name) || (atRoot && entry.Name == LinkNamespace))
            {
                continue;
            }

            if (entry.LinkTarget is not null)
            {
                list.Add(new ViewEntry(entry.Name, false, 0, entry.LastWriteTimeUtc));
            }
            else if (entry is DirectoryInfo)
            {
                list.Add(new ViewEntry(entry.Name, true, 0, entry.LastWriteTimeUtc));
            }
            else if (entry is FileInfo file)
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

    private static bool Within(string path, string folder)
        => string.Equals(path, folder, StringComparison.Ordinal) || path.StartsWith(folder == "/" ? "/" : folder + "/", StringComparison.Ordinal);

    /// <summary>Whether a relative link target, followed from a folder this deep below the root, never leaves the root.</summary>
    private static bool StaysInside(int depth, string relative)
    {
        foreach (var segment in relative.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment == "..")
            {
                if (--depth < 0)
                {
                    return false;
                }
            }
            else if (segment != ".")
            {
                depth++;
            }
        }

        return true;
    }

    private static string LinkedPath(List<string> parts) => "/" + string.Join('/', parts.Skip(1));

    private bool IsLinked(List<string> parts)
        => _source is not null && parts.Count > 0 && string.Equals(parts[0], LinkNamespace, StringComparison.Ordinal);

    /// <summary>The longest link target given out that holds an absolute path, if any.</summary>
    private string? LinkTargetOf(string absolute)
    {
        string? best = null;
        foreach (var target in _linkTargets.Keys)
        {
            if (Within(absolute, target) && (best is null || target.Length > best.Length))
            {
                best = target;
            }
        }

        return best;
    }

    private Target? ResolveLinked(List<string> parts)
    {
        var absolute = LinkedPath(parts);
        var top = LinkTargetOf(absolute);
        if (top is null)
        {
            // Only the folders on the way to a target exist here, and they show nothing.
            return _linkTargets.Keys.Any(t => Within(t, absolute)) ? Target.Synthetic() : null;
        }

        var directory = Path.GetDirectoryName(top);
        var start = directory is null
            ? Target.Real("/", true)
            : ResolveReal(directory, Path.GetFileName(top)) ?? (File.Exists(top) ? Target.Real(top, false) : null);
        if (start is null)
        {
            return null;
        }

        var below = absolute.Length == top.Length ? [] : absolute[(top == "/" ? 1 : top.Length + 1)..].Split('/');
        return Walk(start, below);
    }

    private Target? Resolve(List<string> parts)
    {
        if (IsLinked(parts))
        {
            return ResolveLinked(parts);
        }

        return Walk(Target.Real(_root, true), parts);
    }

    private Target? Walk(Target start, IEnumerable<string> parts)
    {
        var current = start;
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
        if (info.LinkTarget is not null)
        {
            // A link is shown as a link (never entered here): the kernel asks ReadLink where it goes.
            return Target.Real(path, false);
        }

        if (info.Exists)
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
        var files = new List<DirectoryFile>();
        foreach (var file in info.EnumerateFiles())
        {
            if (file.LinkTarget is null)
            {
                files.Add(new DirectoryFile(file.Name, file.Length));
            }
            else if (LinkedFileLength(file) is { } length)
            {
                // A link to a file takes part in archive sets by its own name (read through the link).
                files.Add(new DirectoryFile(file.Name, length));
            }
        }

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

    private static long? LinkedFileLength(FileInfo link)
    {
        try
        {
            return link.ResolveLinkTarget(returnFinalTarget: true) is FileInfo { Exists: true } target ? target.Length : null;
        }
        catch (IOException)
        {
            // A loop or an unreadable link: not a file.
            return null;
        }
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
        private Target(string? realPath, VirtualNode? node, bool isDirectory, OpenArchive? lease, bool isSynthetic = false)
        {
            RealPath = realPath;
            Node = node;
            IsDirectory = isDirectory;
            Lease = lease;
            IsSynthetic = isSynthetic;
        }

        /// <summary>Gets a value indicating whether this is a folder on the way to a link target (no real path).</summary>
        public bool IsSynthetic { get; }

        public string? RealPath { get; }

        public VirtualNode? Node { get; }

        public bool IsDirectory { get; }

        public OpenArchive? Lease { get; }

        public static Target Real(string path, bool isDirectory) => new(path, null, isDirectory, null);

        public static Target FromNode(VirtualNode node, OpenArchive? lease) => new(null, node, node is VirtualDirectory, lease);

        public static Target Synthetic() => new(null, null, true, null, isSynthetic: true);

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

            if (IsSynthetic)
            {
                return new ViewEntry(name, true, 0, DateTime.UnixEpoch);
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
