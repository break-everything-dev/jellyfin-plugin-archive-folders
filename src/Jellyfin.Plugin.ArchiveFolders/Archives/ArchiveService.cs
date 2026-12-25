using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using ArchiveFolders.Core.Compression;
using ArchiveFolders.Core.Formats;
using ArchiveFolders.Core.Mapping;
using Jellyfin.Plugin.ArchiveFolders.Configuration;
using MediaBrowser.Controller.Library;

namespace Jellyfin.Plugin.ArchiveFolders.Archives;

/// <summary>
/// The plugin's single view of archives: lays out real directories, opens archive sets read-only
/// on demand, keeps a bounded number open (R7.3, R5.5) and maps item paths to archive nodes.
/// Nothing is ever written (R2, R5.4).
/// </summary>
public sealed class ArchiveService : IDisposable
{
    /// <summary>Most archive sets kept open at once. Sets that are being read are never closed.</summary>
    public const int MaxOpenArchives = 32;

    private readonly PluginContext _plugin;
    private readonly Notices _notices;
    private readonly ILibraryManager _libraryManager;
    private readonly object _lock = new();
    private readonly Dictionary<string, OpenArchive> _open = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (DateTime Stamp, DirectoryLayout Layout)> _layouts = new(StringComparer.Ordinal);
    private readonly HashSet<string> _hiddenSetDirs = new(StringComparer.Ordinal);
    private Settings? _settings;
    private string[] _libraryRoots = [];
    private DateTime _rootsChecked;

    /// <summary>Initializes a new instance of the <see cref="ArchiveService"/> class.</summary>
    /// <param name="plugin">Plugin access.</param>
    /// <param name="notices">Warning sink.</param>
    /// <param name="libraryManager">Library manager, for the library folders.</param>
    public ArchiveService(PluginContext plugin, Notices notices, ILibraryManager libraryManager)
    {
        _plugin = plugin;
        _notices = notices;
        _libraryManager = libraryManager;
    }

    /// <summary>Gets the format registry for the current settings.</summary>
    public FormatRegistry Registry => Current.Registry;

    /// <summary>Gets the shared memory budget.</summary>
    public MemoryBudget Budget => Current.Context.Budget;

    /// <summary>Gets the path scheme for archive items.</summary>
    public VirtualPaths Paths => Current.Paths;

    /// <summary>Gets a value indicating whether some stored item may still use a token replaced earlier.</summary>
    public bool HasRetiredTokens => (_plugin.Configuration.RetiredTokens ?? []).Length > 0;

    /// <summary>Gets the number of archive sets currently open.</summary>
    public int OpenCount
    {
        get
        {
            lock (_lock)
            {
                return _open.Count;
            }
        }
    }

    private Settings Current
    {
        get
        {
            var config = _plugin.Configuration;
            lock (_lock)
            {
                var key = config.ReadingKey() + "|" + config.LoopbackPort + "|" + config.Token + "|" + string.Join(',', config.RetiredTokens ?? []);
                if (_settings is null || _settings.Key != key)
                {
                    CloseAll();
                    _layouts.Clear();
                    _settings = new Settings(key, config);
                }

                return _settings;
            }
        }
    }

    /// <summary>Gets whether a file name could belong to an archive set (cheap name test, no I/O).</summary>
    /// <param name="fileName">A file name.</param>
    /// <returns>True if it might.</returns>
    public bool MightBeArchive(string fileName)
    {
        ArgumentNullException.ThrowIfNull(fileName);
        if (Registry.MatchName(fileName) is not null)
        {
            return true;
        }

        // Numbered pieces (.001, .r00, .z01, .partN.rar is covered above).
        var ext = Path.GetExtension(fileName);
        return ext.Length == 4 && char.IsDigit(ext[2]) && char.IsDigit(ext[3]) && (char.IsDigit(ext[1]) || ext[1] is 'r' or 'R' or 'z' or 'Z' or 's' or 'S' or 't' or 'T' or 'u' or 'U' or 'v' or 'V' or 'w' or 'W' or 'x' or 'X' or 'y' or 'Y');
    }

    /// <summary>Notes that the scan the items were waiting for is done.</summary>
    public void ScanDone()
    {
        if (_plugin.Configuration.ScanNeeded)
        {
            _plugin.Configuration.ScanNeeded = false;
            _plugin.SaveDone();
        }
    }

    /// <summary>Forgets the tokens replaced earlier (no stored item uses one any more).</summary>
    public void ForgetRetiredTokens()
    {
        _plugin.Configuration.RetiredTokens = [];
        _plugin.SaveDone();
    }

    /// <summary>Records that a directory holds a set whose pieces the server is told to ignore.</summary>
    /// <param name="directory">Real directory.</param>
    public void MarkHiddenSet(string directory)
    {
        lock (_lock)
        {
            _hiddenSetDirs.Add(directory);
        }
    }

    /// <summary>Gets whether a directory holds a set whose pieces the server is told to ignore.</summary>
    /// <param name="directory">Real directory.</param>
    /// <returns>True if so.</returns>
    public bool HasHiddenSet(string directory)
    {
        lock (_lock)
        {
            return _hiddenSetDirs.Contains(directory);
        }
    }

    /// <summary>Creates an archive file system with the current settings (formats, limits, memory cap).</summary>
    /// <param name="warn">Receives warnings.</param>
    /// <returns>The file system.</returns>
    public ArchiveFileSystem NewFileSystem(Action<string> warn) => Current.NewFileSystem(warn);

    /// <summary>Lays out a real directory (cached until the directory changes).</summary>
    /// <param name="directory">The real directory.</param>
    /// <returns>The layout, or null if the directory cannot be read.</returns>
    public DirectoryLayout? Layout(string directory)
    {
        ArgumentNullException.ThrowIfNull(directory);
        DateTime stamp;
        try
        {
            stamp = Directory.GetLastWriteTimeUtc(directory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        var settings = Current;
        lock (_lock)
        {
            if (_layouts.TryGetValue(directory, out var hit) && hit.Stamp == stamp)
            {
                return hit.Layout;
            }
        }

        DirectoryLayout layout;
        try
        {
            var info = new DirectoryInfo(directory);
            var files = new List<DirectoryFile>();
            var dirs = new List<string>();
            foreach (var entry in info.EnumerateFileSystemInfos())
            {
                if (entry is FileInfo file)
                {
                    files.Add(new DirectoryFile(file.Name, file.Length));
                }
                else
                {
                    dirs.Add(entry.Name);
                }
            }

            using var fs = settings.NewFileSystem(_notices.Warn);
            layout = fs.Layout(files, dirs, directory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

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

    /// <summary>Finds the archive set whose first piece is the given file.</summary>
    /// <param name="firstPiece">Real path of a file.</param>
    /// <returns>The set, or null if the file is not the first piece of a usable set.</returns>
    public ArchiveSet? SetFor(string firstPiece)
    {
        ArgumentNullException.ThrowIfNull(firstPiece);
        var dir = Path.GetDirectoryName(firstPiece);
        if (dir is null)
        {
            return null;
        }

        var name = Path.GetFileName(firstPiece);
        return Layout(dir)?.Archives.FirstOrDefault(s => s.Pieces.Count > 0 && string.Equals(s.Pieces[0], name, StringComparison.Ordinal));
    }

    /// <summary>Gets whether a real file is a piece of an archive set other than its first piece, or a recovery file.</summary>
    /// <param name="path">Real file path.</param>
    /// <returns>True if the server should ignore it.</returns>
    public bool IsIgnoredPiece(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var dir = Path.GetDirectoryName(path);
        if (dir is null)
        {
            return false;
        }

        var name = Path.GetFileName(path);
        var layout = Layout(dir);
        if (layout is null)
        {
            return false;
        }

        return layout.Archives.Any(s => s.Pieces.Skip(1).Contains(name, StringComparer.Ordinal))
            || layout.Ignored.Any(i => string.Equals(i.Name, name, StringComparison.Ordinal) && !i.Reason.Contains("already exists", StringComparison.Ordinal));
    }

    /// <summary>Opens (or reuses) the root node of an archive set and holds it open until the lease is disposed.</summary>
    /// <param name="firstPiece">Real path of the first piece.</param>
    /// <returns>A lease on the root, or null if the set is skipped (a warning was logged).</returns>
    public ArchiveLease? OpenRoot(string firstPiece)
    {
        ArgumentNullException.ThrowIfNull(firstPiece);
        if (!IsUnderLibrary(firstPiece))
        {
            return null;
        }

        var set = SetFor(firstPiece);
        if (set is null)
        {
            return null;
        }

        var dir = Path.GetDirectoryName(firstPiece)!;
        var stamp = Stamp(dir, set);
        if (stamp is null)
        {
            return null;
        }

        var settings = Current;
        OpenArchive? open;
        lock (_lock)
        {
            if (_open.TryGetValue(firstPiece, out open) && open.Stamp != stamp)
            {
                if (open.Leases == 0)
                {
                    open.Dispose();
                }
                else
                {
                    open.Stale = true;
                }

                _open.Remove(firstPiece);
                open = null;
            }

            if (open is not null)
            {
                open.Leases++;
                open.LastUsed = DateTime.UtcNow;
                return new ArchiveLease(this, open, open.Root);
            }
        }

        var fs = settings.NewFileSystem(_notices.Warn);
        VirtualNode? root;
        try
        {
            root = fs.Open(dir, set);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException)
        {
            _notices.Warn($"Skipping '{firstPiece}': {ex.Message}");
            root = null;
        }

        if (root is null)
        {
            fs.Dispose();
            return null;
        }

        lock (_lock)
        {
            if (_open.TryGetValue(firstPiece, out var raced) && raced.Stamp == stamp)
            {
                fs.Dispose();
                raced.Leases++;
                return new ArchiveLease(this, raced, raced.Root);
            }

            open = new OpenArchive(firstPiece, stamp, fs, root) { Leases = 1, LastUsed = DateTime.UtcNow };
            _open[firstPiece] = open;
            Trim();
            return new ArchiveLease(this, open, root);
        }
    }

    /// <summary>Finds the node an item path points at and holds its archive open until the lease is disposed.</summary>
    /// <param name="path">A plugin path (or the request path after the token).</param>
    /// <param name="fromRequest">True for a raw HTTP request target.</param>
    /// <returns>A lease on the node, or null if it does not exist (any more).</returns>
    public ArchiveLease? Find(string path, bool fromRequest = false)
    {
        var parsed = Paths.Parse(path, fromRequest);
        if (parsed is null)
        {
            return null;
        }

        var (archive, names) = parsed.Value;
        var lease = OpenRoot(archive);
        if (lease is null)
        {
            return null;
        }

        if (!string.Equals(lease.Node.Name, names[0], StringComparison.Ordinal))
        {
            lease.Dispose();
            return null;
        }

        var node = lease.Node;
        for (var i = 1; i < names.Count; i++)
        {
            node = (node as VirtualDirectory)?.Child(names[i]);
            if (node is null)
            {
                lease.Dispose();
                return null;
            }
        }

        return lease.WithNode(node);
    }

    /// <summary>Gets the real paths of the pieces of the set an item path belongs to.</summary>
    /// <param name="path">A plugin path.</param>
    /// <returns>Real piece paths, or empty if the set no longer exists.</returns>
    public IReadOnlyList<string> PiecesOf(string path)
    {
        var parsed = Paths.Parse(path);
        if (parsed is null)
        {
            return [];
        }

        var set = SetFor(parsed.Value.ArchivePath);
        var dir = Path.GetDirectoryName(parsed.Value.ArchivePath);
        return set is null || dir is null ? [] : set.Pieces.Select(p => Path.Combine(dir, p)).ToList();
    }

    /// <summary>Gets whether a real path lies inside one of the server's library folders.</summary>
    /// <param name="path">A real path.</param>
    /// <returns>True if inside a library.</returns>
    public bool IsUnderLibrary(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var full = Path.GetFullPath(path);
        lock (_lock)
        {
            var age = DateTime.UtcNow - _rootsChecked;
            if (age > TimeSpan.FromSeconds(10))
            {
                LoadRoots();
            }
            else if (!_libraryRoots.Any(r => full.StartsWith(r, StringComparison.Ordinal)))
            {
                // A library added a moment ago (its first scan starts right away) must not be missed.
                // Only resolver calls and token-bearing listener requests get here, so this stays rare.
                LoadRoots();
            }

            return _libraryRoots.Any(r => full.StartsWith(r, StringComparison.Ordinal));
        }
    }

    private void LoadRoots()
    {
        _libraryRoots = _libraryManager.GetVirtualFolders()
            .SelectMany(f => f.Locations ?? [])
            .Select(l => Path.TrimEndingDirectorySeparator(Path.GetFullPath(l)) + Path.DirectorySeparatorChar)
            .ToArray();
        _rootsChecked = DateTime.UtcNow;
    }

    /// <summary>Forgets cached directory layouts and closes idle archives (after a scan or a settings change).</summary>
    public void Invalidate()
    {
        lock (_lock)
        {
            _layouts.Clear();
            _rootsChecked = DateTime.MinValue;
            foreach (var key in _open.Where(o => o.Value.Leases == 0).Select(o => o.Key).ToList())
            {
                _open[key].Dispose();
                _open.Remove(key);
            }
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_lock)
        {
            CloseAll();
        }
    }

    internal void Release(OpenArchive open)
    {
        lock (_lock)
        {
            open.Leases--;
            open.LastUsed = DateTime.UtcNow;
            if (open.Leases == 0 && (open.Stale || !_open.ContainsKey(open.FirstPiece) || !ReferenceEquals(_open[open.FirstPiece], open)))
            {
                open.Dispose();
            }
            else
            {
                Trim();
            }
        }
    }

    private static string? Stamp(string dir, ArchiveSet set)
    {
        try
        {
            return string.Join(
                ';',
                set.Pieces.Select(p =>
                {
                    var info = new FileInfo(Path.Combine(dir, p));
                    return info.Length + "@" + info.LastWriteTimeUtc.Ticks;
                }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private void Trim()
    {
        while (_open.Count > MaxOpenArchives)
        {
            var idle = _open.Values.Where(o => o.Leases == 0).OrderBy(o => o.LastUsed).FirstOrDefault();
            if (idle is null)
            {
                return;
            }

            _open.Remove(idle.FirstPiece);
            idle.Dispose();
        }
    }

    private void CloseAll()
    {
        foreach (var open in _open.Values)
        {
            if (open.Leases == 0)
            {
                open.Dispose();
            }
            else
            {
                open.Stale = true;
            }
        }

        _open.Clear();
    }

    private sealed class Settings
    {
        private readonly ArchiveOptions _options;

        public Settings(string key, PluginConfiguration config)
        {
            Key = key;
            Registry = new FormatRegistry(config.DisabledFormats ?? []);
            Context = new ArchiveContext(new MemoryBudget(Math.Max(16, config.MemoryCapMb) * 1024L * 1024L));
            _options = new ArchiveOptions { NestedArchives = config.NestedArchives, MaxDepth = Math.Clamp(config.MaxDepth, 1, 64) };
            Paths = new VirtualPaths(config.LoopbackPort, string.IsNullOrEmpty(config.Token) ? "pending" : config.Token, config.RetiredTokens);
            LogSafety.SetTokens([config.Token, .. config.RetiredTokens ?? []]);
        }

        public string Key { get; }

        public FormatRegistry Registry { get; }

        public ArchiveContext Context { get; }

        public VirtualPaths Paths { get; }

        public ArchiveFileSystem NewFileSystem(Action<string> warn) => new(Registry, Context, _options, warn);
    }
}
