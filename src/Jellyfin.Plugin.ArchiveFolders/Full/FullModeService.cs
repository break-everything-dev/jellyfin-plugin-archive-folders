using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ArchiveFolders.Core.View;
using Jellyfin.Plugin.ArchiveFolders.Archives;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.ArchiveFolders.Full;

/// <summary>
/// Full mode (R7.3, ADR 0003): one read-only FUSE view per library folder, in place where the
/// server's user may mount, otherwise at a separate folder with the one-time step shown to the
/// administrator. Views come up when the plugin starts (before the server's start-up scan), are checked
/// again before every library scan, when libraries change and every 30 seconds, and are removed on
/// shutdown, disable and uninstall. A view that fails is an error to report; the mode never
/// changes by itself (R7.2). Changes to the real folders are reported to the server's library
/// monitor, since nothing under a FUSE view raises file system events.
/// </summary>
public sealed class FullModeService : IHostedService, IDisposable
{
    private const string LibraryScanTask = "RefreshLibrary";

    private readonly Lock _reconcileLock = new();
    private readonly ModeService _mode;
    private readonly ArchiveService _archives;
    private readonly Notices _notices;
    private readonly PluginContext _plugin;
    private readonly ILibraryManager _libraryManager;
    private readonly ILibraryMonitor _libraryMonitor;
    private readonly ITaskManager _taskManager;
    private readonly IServerApplicationPaths _paths;
    private readonly ILogger<FullModeService> _logger;
    private readonly Library.ArchiveSync _sync;
    private readonly Dictionary<string, View> _views = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _problems = new(StringComparer.Ordinal);
    private readonly Lock _lock = new();
    private volatile bool _libraryViewDown;
    private Timer? _timer;
    private string _readingKey = string.Empty;
    private bool _active;
    private bool _stopped;

    /// <summary>Initializes a new instance of the <see cref="FullModeService"/> class.</summary>
    /// <param name="mode">Mode service.</param>
    /// <param name="archives">Archive service.</param>
    /// <param name="notices">Warnings shown on the settings page.</param>
    /// <param name="plugin">Plugin context.</param>
    /// <param name="libraryManager">Library manager.</param>
    /// <param name="libraryMonitor">The server's library monitor.</param>
    /// <param name="taskManager">Task manager.</param>
    /// <param name="paths">Server paths.</param>
    /// <param name="sync">Item removal shared with Basic mode (used on uninstall).</param>
    /// <param name="logger">Logger.</param>
    public FullModeService(ModeService mode, ArchiveService archives, Notices notices, PluginContext plugin, ILibraryManager libraryManager, ILibraryMonitor libraryMonitor, ITaskManager taskManager, IServerApplicationPaths paths, Library.ArchiveSync sync, ILogger<FullModeService> logger)
    {
        _sync = sync;
        _mode = mode;
        _archives = archives;
        _notices = notices;
        _plugin = plugin;
        _libraryManager = libraryManager;
        _libraryMonitor = libraryMonitor;
        _taskManager = taskManager;
        _paths = paths;
        _logger = logger;
    }

    /// <summary>Gets the folder under which separate views are mounted.</summary>
    public string ViewsRoot => Path.Combine(_paths.DataPath, "archive-folders", "views");

    /// <summary>Gets the state of every view, for the settings page.</summary>
    /// <returns>One line per library folder.</returns>
    public IReadOnlyList<Api.ViewStatus> States()
    {
        lock (_lock)
        {
            var states = _views.Values.Select(v => new Api.ViewStatus { Source = v.Mount.Source, MountPoint = v.Mount.MountPoint, State = v.Mount.IsMounted ? "up" : "down", Step = v.Step }).ToList();
            states.AddRange(_problems.Select(p => new Api.ViewStatus { Source = p.Key, State = "error", Step = p.Value }));
            return states;
        }
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (_mode.Mode != ModeService.Full || !OperatingSystem.IsLinux())
        {
            return Task.CompletedTask;
        }

        _active = true;
        _plugin.Plugin.Uninstalling += OnUninstalling;
        _readingKey = _plugin.Configuration.ReadingKey();
        Reconcile();
        _taskManager.TaskExecuting += OnTaskExecuting;
        _libraryManager.ItemAdded += OnLibraryChanged;
        _libraryManager.ItemUpdated += OnLibraryChanged;
        _timer = new Timer(_ => Tick(), null, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30));
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken)
    {
        Stop();
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public void Dispose() => Stop();

    /// <summary>Brings the views in line with the libraries: mounts what is missing, removes what is no longer a library folder.</summary>
    public void Reconcile()
    {
        if (!_active)
        {
            return;
        }

        try
        {
            // One check at a time: library events, the scan task and the timer can all fire
            // together, and two overlapping checks would mount the same folder twice.
            lock (_reconcileLock)
            {
                ReconcileCore();
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogError("Archive Folders: checking the Full mode views failed ({Error})", LogSafety.Redact(ex));
        }
    }

    /// <summary>
    /// Where the separate view of a real folder goes, relative to <see cref="ViewsRoot"/>:
    /// <c>&lt;hash&gt;/&lt;folder name&gt;</c>. The view keeps the real folder's own name, because the
    /// server shows a library location under that name; the hash keeps folders apart.
    /// </summary>
    /// <param name="source">The real folder.</param>
    /// <returns>A relative path of two segments.</returns>
    internal static string ViewName(string source)
    {
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(source));
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(source)))[..12];
        return hash + "/" + (name.Length == 0 || name is "." or ".." ? "library" : name);
    }

    private static bool IsUnder(string path, string folder)
        => path.StartsWith(Path.TrimEndingDirectorySeparator(folder) + "/", StringComparison.Ordinal);

    private void ReconcileCore()
    {
        // Full mode was chosen at first start, but FUSE is not usable now: the mode stays (R7.2),
        // the settings page says why, and nothing is mounted until it is fixed.
        var fuse = ModeService.DescribeFuse(out var usable);
        if (!usable)
        {
            lock (_lock)
            {
                _problems.Clear();
                _problems["FUSE"] = "no views: " + fuse;
            }

            _libraryViewDown = _libraryManager.GetVirtualFolders().Any(l => (l.Locations ?? []).Length > 0);
            return;
        }

        var config = _plugin.Configuration;
        var separate = (config.FullModeViews ?? []).Select(l => l.Split('\t')).Where(p => p.Length == 2).ToDictionary(p => p[0], p => p[1], StringComparer.Ordinal);
        var libraries = _libraryManager.GetVirtualFolders();
        var monitored = new HashSet<string>(libraries.Where(l => l.LibraryOptions?.EnableRealtimeMonitor ?? true).SelectMany(l => l.Locations ?? []), StringComparer.Ordinal);
        var folders = libraries.SelectMany(l => l.Locations ?? []).Select(Path.TrimEndingDirectorySeparator).Distinct(StringComparer.Ordinal).OrderBy(f => f.Length).ToList();
        var wanted = new Dictionary<string, (string Source, string Step)>(StringComparer.Ordinal);
        var problems = new Dictionary<string, string>(StringComparer.Ordinal);
        var configChanged = false;

        foreach (var folder in folders)
        {
            if (IsUnder(folder, ViewsRoot) || folder == ViewsRoot)
            {
                // The administrator pointed a library at a separate view: mount the real folder there.
                if (separate.TryGetValue(Path.GetRelativePath(ViewsRoot, folder), out var real) && Directory.Exists(real))
                {
                    wanted[folder] = (real, string.Empty);
                }
                else
                {
                    problems[folder] = "this folder is an Archive Folders view, but the plugin does not know its real folder any more; point the library back at the real folder";
                }

                continue;
            }

            // A folder inside another library folder is already shown by that folder's view.
            if (folders.Any(f => f != folder && IsUnder(folder, f) && wanted.TryGetValue(f, out var outer) && outer.Source == f))
            {
                continue;
            }

            if (!Directory.Exists(folder) && !MountTable.IsArchiveView(folder))
            {
                continue;
            }

            bool isUp;
            lock (_lock)
            {
                isUp = _views.TryGetValue(folder, out var current) && current.Mount.IsMounted;
            }

            if (!isUp)
            {
                FuseMount.RemoveStale(folder, _logger);
            }

            var refusal = isUp ? null : FuseMount.MountRefusal(folder);
            if (refusal is null)
            {
                wanted[folder] = (folder, string.Empty);
                continue;
            }

            // In place is impossible: mount at a separate folder and tell the administrator the one step.
            var name = ViewName(folder);
            if (!separate.ContainsKey(name))
            {
                separate[name] = folder;
                configChanged = true;
            }

            var mountPoint = Path.Combine(ViewsRoot, name);
            if (!folders.Contains(mountPoint, StringComparer.Ordinal))
            {
                var step = $"Archive Folders cannot show archives in '{folder}' in place: {refusal}. One-time step: in Dashboard > Libraries, change this folder of the library to '{mountPoint}' (the same content, with archives as folders), or make '{folder}' writable for the user '{Environment.UserName}' and restart Jellyfin. Until then archives in this folder are not shown.";
                wanted[mountPoint] = (folder, step);
            }
        }

        if (configChanged)
        {
            config.FullModeViews = [.. separate.Select(p => p.Key + "\t" + p.Value)];
            _plugin.Save();
        }

        var key = config.ReadingKey();
        var settingsChanged = key != _readingKey;
        _readingKey = key;

        List<View> remove;
        lock (_lock)
        {
            remove = _views.Where(v => !wanted.TryGetValue(v.Key, out var w) || w.Source != v.Value.Mount.Source).Select(v => v.Value).ToList();
            foreach (var view in remove)
            {
                _views.Remove(view.Mount.MountPoint);
            }
        }

        foreach (var view in remove)
        {
            view.Dispose();
            _logger.LogInformation("Archive Folders: Full mode view on {Folder} removed (no longer a library folder)", view.Mount.MountPoint);
        }

        foreach (var (mountPoint, (source, step)) in wanted)
        {
            View? existing;
            lock (_lock)
            {
                _views.TryGetValue(mountPoint, out existing);
            }

            if (existing is not null)
            {
                existing.Step = step;
                if (settingsChanged)
                {
                    existing.Mount.Invalidate();
                }

                if (existing.Mount.IsMounted)
                {
                    continue;
                }

                lock (_lock)
                {
                    _views.Remove(mountPoint);
                }

                existing.Dispose();
                _logger.LogError("Archive Folders: the Full mode view on {Folder} was down; mounting it again", mountPoint);
            }

            if (mountPoint != source)
            {
                Directory.CreateDirectory(mountPoint);
            }

            var mount = new FuseMount(source, mountPoint, root => new ArchiveView(root, _archives.NewFileSystem, m => _notices.Warn(m.Replace(root, source, StringComparison.Ordinal))), _logger);
            if (!mount.TryMount(out var error))
            {
                mount.Dispose();
                problems[mountPoint] = error;
                _logger.LogError("Archive Folders: the Full mode view of {Folder} could not be mounted: {Error}. Archives in it are not shown; the plugin stays in Full mode.", source, error);
                continue;
            }

            var view = new View(mount, step, monitored.Contains(mountPoint) ? StartWatching(mount) : null);
            lock (_lock)
            {
                _views[mountPoint] = view;
            }

            if (step.Length > 0)
            {
                _logger.LogWarning("Archive Folders: {Step}", step);
                _notices.Warn(step);
            }

            _logger.LogInformation("Archive Folders: Full mode view of {Source} mounted on {Folder}", source, mountPoint);
        }

        _libraryViewDown = problems.Keys.Any(k => folders.Contains(k, StringComparer.Ordinal));
        lock (_lock)
        {
            _problems.Clear();
            foreach (var (folder, problem) in problems)
            {
                _problems[folder] = problem;
            }
        }

        foreach (var problem in problems.Values)
        {
            _notices.Warn("Full mode: " + problem);
        }
    }

    private FileSystemWatcher? StartWatching(FuseMount mount)
    {
        // The real folder is reached below the view through /proc/self/fd; inotify watches it there.
        var real = mount.RealRoot;
        if (real is null)
        {
            return null;
        }

        try
        {
            var watcher = new FileSystemWatcher(real)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
                InternalBufferSize = 65536,
            };
            void Report(string path)
            {
                var relative = Path.GetRelativePath(real, path);
                if (relative.StartsWith("..", StringComparison.Ordinal))
                {
                    return;
                }

                try
                {
                    _libraryMonitor.ReportFileSystemChanged(relative == "." ? mount.MountPoint : Path.Combine(mount.MountPoint, relative));
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    _logger.LogWarning("Archive Folders: reporting a change under {Folder} failed ({Error})", mount.MountPoint, LogSafety.Redact(ex));
                }
            }

            watcher.Created += (_, e) => Report(e.FullPath);
            watcher.Changed += (_, e) => Report(e.FullPath);
            watcher.Deleted += (_, e) => Report(e.FullPath);
            watcher.Renamed += (_, e) =>
            {
                Report(e.OldFullPath);
                Report(e.FullPath);
            };
            watcher.EnableRaisingEvents = true;
            return watcher;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            _logger.LogWarning("Archive Folders: changes in {Folder} are not watched ({Error}); scheduled scans still find them", mount.Source, ex.Message);
            return null;
        }
    }

    private void OnTaskExecuting(object? sender, Jellyfin.Data.Events.GenericEventArgs<IScheduledTaskWorker> e)
    {
        // Runs on the task's own thread before the scan starts: a library added since the last
        // check gets its view before the server lists the folder.
        if (e.Argument?.ScheduledTask?.Key == LibraryScanTask)
        {
            Reconcile();
            if (_active && _libraryViewDown)
            {
                // A scan now would see raw archives where the view should be, remove the archive
                // items, and lose their playlist entries (measured; user data itself comes back).
                // The scan is cancelled through the public task API until the views are up.
                _logger.LogError("Archive Folders: library scan cancelled: a Full mode view of a library folder is down (see the plugin's settings page). Scans run again once it is up; to scan anyway, fix FUSE or force Basic mode.");
                _taskManager.Cancel(e.Argument);
            }
        }
    }

    private void OnLibraryChanged(object? sender, ItemChangeEventArgs e)
    {
        if (e.Item is CollectionFolder or AggregateFolder)
        {
            Reconcile();
        }
    }

    /// <summary>
    /// The library items that come from inside archives: below a mounted view, with no real file
    /// or folder at the same place in the real folder (read through the view's O_PATH handle).
    /// </summary>
    private List<BaseItem> ItemsInViews()
    {
        List<(string MountPoint, string RealRoot)> views;
        lock (_lock)
        {
            views = _views.Values.Where(v => v.Mount.IsMounted && v.Mount.RealRoot is not null).Select(v => (v.Mount.MountPoint, v.Mount.RealRoot!)).ToList();
        }

        var result = new List<BaseItem>();
        if (views.Count == 0)
        {
            return result;
        }

        foreach (var item in _libraryManager.GetItemList(new InternalItemsQuery { Recursive = true }))
        {
            if (string.IsNullOrEmpty(item.Path))
            {
                continue;
            }

            foreach (var (mountPoint, realRoot) in views)
            {
                if (IsUnder(item.Path, mountPoint))
                {
                    var real = realRoot + item.Path[mountPoint.Length..];
                    if (!File.Exists(real) && !Directory.Exists(real))
                    {
                        result.Add(item);
                    }

                    break;
                }
            }
        }

        return result.OrderBy(i => i.Path!.Length).ToList();
    }

    private void Tick()
    {
        if (_plugin.Status is "Disabled" or "Deleted")
        {
            _logger.LogInformation("Archive Folders: plugin is {Status}; removing the Full mode views", _plugin.Status);
            Stop();
            return;
        }

        Reconcile();
    }

    private void OnUninstalling(object? sender, EventArgs e)
    {
        // Remove the archive items now, while the views can still tell them apart from real
        // files: after uninstall the server would remove them at its next scan anyway, but it
        // leaves the two-letter folders above their metadata and trickplay behind (T6).
        try
        {
            var items = ItemsInViews();
            _sync.RemoveItems(items, _plugin.Configuration.FirstStartedUtc, CancellationToken.None).GetAwaiter().GetResult();
            _logger.LogInformation("Archive Folders: removed {Count} archive items before removing the Full mode views", items.Count);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogError("Archive Folders: removing archive items during uninstall failed; the next scan removes them ({Error})", LogSafety.Redact(ex));
        }

        Stop();
        try
        {
            if (Directory.Exists(ViewsRoot))
            {
                // Never recursive: a view that is still up must not be walked into.
                foreach (var hashDir in Directory.EnumerateDirectories(ViewsRoot))
                {
                    foreach (var dir in Directory.EnumerateDirectories(hashDir))
                    {
                        Directory.Delete(dir);
                    }

                    Directory.Delete(hashDir);
                }

                Directory.Delete(ViewsRoot);
                Directory.Delete(Path.GetDirectoryName(ViewsRoot)!);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("Archive Folders: could not remove the views folder ({Error})", ex.Message);
        }
    }

    private void Stop()
    {
        List<View> views;
        lock (_lock)
        {
            if (_stopped)
            {
                return;
            }

            _stopped = true;
            _active = false;
            views = [.. _views.Values];
            _views.Clear();
        }

        _taskManager.TaskExecuting -= OnTaskExecuting;
        _libraryManager.ItemAdded -= OnLibraryChanged;
        _libraryManager.ItemUpdated -= OnLibraryChanged;
        _timer?.Dispose();
        _timer = null;
        foreach (var view in views)
        {
            view.Dispose();
            _logger.LogInformation("Archive Folders: Full mode view on {Folder} removed", view.Mount.MountPoint);
        }
    }

    private sealed class View : IDisposable
    {
        private readonly FileSystemWatcher? _watcher;

        public View(FuseMount mount, string step, FileSystemWatcher? watcher)
        {
            Mount = mount;
            Step = step;
            _watcher = watcher;
        }

        public FuseMount Mount { get; }

        public string Step { get; set; }

        public void Dispose()
        {
            _watcher?.Dispose();
            Mount.Dispose();
        }
    }
}
