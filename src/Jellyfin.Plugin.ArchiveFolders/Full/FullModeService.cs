using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ArchiveFolders.Core.View;
using Jellyfin.Plugin.ArchiveFolders.Archives;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.ArchiveFolders.Full;

/// <summary>
/// Full mode (R7.3, ADR 0004). For each library folder X of a library in Full mode, a FUSE view of
/// X is mounted at its own path V under the view root, and the library points at V; the administrator turns
/// this on and off per library, and the plugin switches libraries back on disable and uninstall.
/// Whenever a view is not mounted, a link to X stands at V. In place (the view on X itself) is an
/// advanced opt-in. Views come up when the plugin starts (before the server's start-up scan), are
/// checked again before every library scan, when libraries change and every 30 seconds, and are
/// removed on shutdown, disable and uninstall. A view that fails is an error to report; a library
/// never changes mode by itself (R7.2). Changes to the real folders are reported to the server's
/// library monitor, since nothing under a FUSE view raises file system events.
/// </summary>
public sealed class FullModeService : IHostedService, IDisposable
{
    private const string LibraryScanTask = "RefreshLibrary";

    private readonly Lock _reconcileLock = new();
    private readonly SemaphoreSlim _switchGate = new(1, 1);
    private readonly CancellationTokenSource _stopping = new();
    private readonly ModeService _mode;
    private readonly ArchiveService _archives;
    private readonly Notices _notices;
    private readonly PluginContext _plugin;
    private readonly ILibraryManager _libraryManager;
    private readonly ILibraryMonitor _libraryMonitor;
    private readonly ITaskManager _taskManager;
    private readonly IHostApplicationLifetime _lifetime;
    private readonly IFileSystem _fileSystem;
    private readonly Library.ArchiveSync _sync;
    private readonly Serving.LoopbackServer _listener;
    private readonly IdentityCarry _carry;
    private readonly ILogger<FullModeService> _logger;
    private readonly CrashGuard _guard;
    private readonly InPlaceJournal _journal;
    private readonly Dictionary<string, View> _views = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _problems = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _pending = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTime> _retryAfter = new(StringComparer.Ordinal);
    private readonly Lock _lock = new();
    private volatile bool _libraryViewDown;
    private volatile string _switching = string.Empty;
    private volatile string _lastSwitch = string.Empty;
    private Timer? _timer;
    private string _readingKey = string.Empty;
    private bool _active;
    private bool _stopped;
    private bool _disposed;
    private int _ticking;
    private int _checkingSources;

    /// <summary>Initializes a new instance of the <see cref="FullModeService"/> class.</summary>
    /// <param name="mode">Mode service.</param>
    /// <param name="archives">Archive service.</param>
    /// <param name="notices">Warnings shown on the settings page.</param>
    /// <param name="plugin">Plugin context.</param>
    /// <param name="libraryManager">Library manager.</param>
    /// <param name="libraryMonitor">The server's library monitor.</param>
    /// <param name="taskManager">Task manager.</param>
    /// <param name="fileSystem">The server's file system access.</param>
    /// <param name="sync">Basic mode items (created when a library switches back).</param>
    /// <param name="listener">The Basic mode listener (needed exactly while some library is in Basic mode).</param>
    /// <param name="userManager">User manager.</param>
    /// <param name="userDataManager">User data manager.</param>
    /// <param name="lifetime">Tells when the server begins to shut down.</param>
    /// <param name="logger">Logger.</param>
    public FullModeService(ModeService mode, ArchiveService archives, Notices notices, PluginContext plugin, ILibraryManager libraryManager, ILibraryMonitor libraryMonitor, ITaskManager taskManager, IFileSystem fileSystem, Library.ArchiveSync sync, Serving.LoopbackServer listener, IUserManager userManager, IUserDataManager userDataManager, IHostApplicationLifetime lifetime, ILogger<FullModeService> logger)
    {
        _lifetime = lifetime;
        _mode = mode;
        _archives = archives;
        _notices = notices;
        _plugin = plugin;
        _libraryManager = libraryManager;
        _libraryMonitor = libraryMonitor;
        _taskManager = taskManager;
        _fileSystem = fileSystem;
        _sync = sync;
        _listener = listener;
        _logger = logger;
        _carry = new IdentityCarry(libraryManager, userManager, userDataManager, archives, logger);
        _guard = new CrashGuard(logger);
        _journal = new InPlaceJournal(Path.GetDirectoryName(mode.DefaultViewsRoot)!);
    }

    /// <summary>Gets what the plugin is switching now (empty when idle).</summary>
    public string Switching => _switching;

    /// <summary>Gets the outcome of the last switch, for the settings page.</summary>
    public string LastSwitch => _lastSwitch;

    /// <summary>Gets a value indicating whether the crash guard runs (for the settings page and tests).</summary>
    public bool GuardAlive => _guard.IsAlive;

    /// <summary>Gets the state of every view, for the settings page.</summary>
    /// <returns>One line per library folder in Full mode.</returns>
    public IReadOnlyList<Api.ViewStatus> States()
    {
        lock (_lock)
        {
            var states = _views.Values.Select(v => new Api.ViewStatus { Source = v.Mount.Source, MountPoint = v.Mount.MountPoint, State = v.Mount.IsMounted ? "up" : "down", Step = string.Empty }).ToList();
            states.AddRange(_problems.Select(p => new Api.ViewStatus { Source = p.Key, State = "error", Step = p.Value }));
            return states;
        }
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsLinux())
        {
            _mode.Announce();
            return Task.CompletedTask;
        }

        _active = true;
        _plugin.Plugin.LeavingFullMode += OnUninstalling;

        // First thing in a shutdown, before the server waits for its clients: a server that takes too
        // long is killed by systemd or Docker together with the crash guard, and must not be reading
        // through a view then (see CrashGuard).
        _ = _lifetime.ApplicationStopping.Register(Stop);
        _readingKey = _plugin.Configuration.ReadingKey();
        Reconcile();
        _mode.Announce();
        _taskManager.TaskExecuting += OnTaskExecuting;
        _libraryManager.ItemAdded += OnLibraryChanged;
        _libraryManager.ItemUpdated += OnLibraryChanged;
        _timer = new Timer(_ => Tick(), null, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30));

        var config = _plugin.Configuration;
        if ((config.UnfinishedSwitches ?? []).Length > 0 || ((config.SuspendedFolders ?? []).Length > 0 && !config.ForceBasicMode))
        {
            _ = Task.Run(Resume, CancellationToken.None);
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken)
    {
        Stop();
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Stop();
        _switchGate.Dispose();
        _stopping.Dispose();
    }

    /// <summary>
    /// Turns Full mode on or off for the given libraries (the administrator's action, after the R7.2
    /// warning on the settings page). Each library is switched in two phases so that watch state,
    /// favourites, positions, playlists and collections are carried (ADR 0004 §2).
    /// </summary>
    /// <param name="libraries">Library names.</param>
    /// <param name="full">True to turn Full mode on, false for Basic mode.</param>
    /// <param name="inPlace">With <paramref name="full"/>: put the views on the real folders themselves (advanced).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A plain summary of what happened.</returns>
    public async Task<string> SetFullMode(IReadOnlyCollection<string> libraries, bool full, bool inPlace, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(libraries);
        if (full && _mode.FullProblem is { } problem)
        {
            return "Full mode cannot be turned on: " + problem;
        }

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _stopping.Token);
        var results = new List<string>();
        foreach (var name in libraries)
        {
            var library = _libraryManager.GetVirtualFolders().FirstOrDefault(l => string.Equals(l.Name, name, StringComparison.Ordinal));
            if (library is null)
            {
                results.Add($"{name}: no such library");
                continue;
            }

            try
            {
                results.Add(name + ": " + await SwitchLibrary(library.Name, full, inPlace, stop.Token).ConfigureAwait(false));
            }
            catch (Exception ex) when (_stopping.IsCancellationRequested && ex is not OutOfMemoryException)
            {
                _logger.LogWarning("Archive Folders: the shutdown cut off switching library {Library}; the next start finishes it", name);
                results.Add($"{name}: cut off by the shutdown; the next start finishes it");
                break;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.LogError(ex, "Archive Folders: switching library {Library} failed", name);
                results.Add($"{name}: failed ({ex.Message})");

                // Told to the administrator, who decides: not tried again at the next start.
                NoteSwitch(name, null);
                Reconcile();
            }
        }

        var summary = DateTime.UtcNow.ToString("u", System.Globalization.CultureInfo.InvariantCulture) + ": " + string.Join("; ", results);
        _lastSwitch = summary;
        return summary;
    }

    /// <summary>Brings the views in line with the libraries: mounts what is missing, removes what is no longer wanted.</summary>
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

    /// <summary>Whether a library folder has the form of a view's path but is not one the plugin knows.</summary>
    private bool IsLostView(string location)
    {
        var parts = location.StartsWith(_mode.ViewsRoot + "/", StringComparison.Ordinal) ? location[(_mode.ViewsRoot.Length + 1)..].Split('/') : [];
        return parts.Length == 2 && parts[0].Length == 12 && parts[0].All(char.IsAsciiHexDigitLower) && !_mode.IsView(location);
    }

    private static bool IsEmpty(string folder)
    {
        try
        {
            return Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool IsUnder(string path, string folder)
        => path.StartsWith(Path.TrimEndingDirectorySeparator(folder) + "/", StringComparison.Ordinal);

    /// <summary>
    /// Why a library folder cannot leave Full mode now, or null. Its items can only be moved to the
    /// real folder while that folder can be read: a drive or network share that is not mounted looks
    /// like a missing or an empty folder, and switching then would drop the folder's items with
    /// their watch state, or the folder itself.
    /// </summary>
    /// <param name="realFolder">The real folder.</param>
    /// <param name="root">The library location (the view, or the real folder in place).</param>
    private string? CannotLeave(string? realFolder, string root)
    {
        const string Kept = "the library keeps it as it is, with its items and their watch state";
        if (realFolder is null)
        {
            return $"the plugin has no record of the real folder behind '{root}'; {Kept}. Add the real folder to the library in Dashboard > Libraries, scan, then remove '{root}' there";
        }

        try
        {
            if (Directory.Exists(realFolder))
            {
                if (Directory.EnumerateFileSystemEntries(realFolder).Any())
                {
                    return null;
                }

                var items = _libraryManager.GetItemList(new InternalItemsQuery { Recursive = true }).Count(i => i.Path is not null && IsUnder(i.Path, root));
                return items == 0
                    ? null
                    : $"the real folder '{realFolder}' is empty, but the library has {items} items from it (is its drive or network share mounted?); {Kept}. Switch again once the folder has its files; if it is really empty, remove '{root}' from the library in Dashboard > Libraries";
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"the real folder '{realFolder}' cannot be read ({ex.Message}); {Kept}. Switch again once it can be read";
        }

        return $"the real folder '{realFolder}' cannot be reached (is its drive or network share mounted?); {Kept}. Switch again once it is back";
    }

    /// <summary>V for X: the stored name, or a new one assigned and stored now.</summary>
    private string ViewPathFor(string realFolder)
    {
        var names = _mode.ViewNames();
        var existing = names.FirstOrDefault(p => string.Equals(p.Value, realFolder, StringComparison.Ordinal)).Key;
        if (existing is null)
        {
            existing = ModeService.ViewName(realFolder);
            var config = _plugin.Configuration;
            config.FullModeViews = [.. config.FullModeViews ?? [], existing + "\t" + realFolder];
            _plugin.Save();
        }

        return Path.Combine(_mode.ViewsRoot, existing);
    }

    private void ReconcileCore()
    {
        var config = _plugin.Configuration;
        var inPlace = new HashSet<string>(config.InPlaceFolders ?? [], StringComparer.Ordinal);
        var libraries = _libraryManager.GetVirtualFolders();
        var monitored = new HashSet<string>(libraries.Where(l => l.LibraryOptions?.EnableRealtimeMonitor ?? true).SelectMany(l => l.Locations ?? []).Select(Path.TrimEndingDirectorySeparator), StringComparer.Ordinal);
        var locations = libraries.SelectMany(l => l.Locations ?? []).Select(Path.TrimEndingDirectorySeparator).Distinct(StringComparer.Ordinal).ToList();

        // Mount point -> real folder; equal for a view in place.
        var wanted = new Dictionary<string, string>(StringComparer.Ordinal);
        var problems = new Dictionary<string, string>(StringComparer.Ordinal);
        var waiting = new HashSet<string>(StringComparer.Ordinal);
        foreach (var location in locations)
        {
            if (_mode.RealFolderOf(location) is { } real)
            {
                wanted[location] = real;
            }
            else if (inPlace.Contains(location))
            {
                wanted[location] = location;
            }
        }

        lock (_lock)
        {
            foreach (var (mountPoint, real) in _pending)
            {
                wanted[mountPoint] = real;

                // Not in the library yet: watched as the real folder is, so the library follows
                // changes made in X from the moment it points at the view.
                if (monitored.Contains(real))
                {
                    monitored.Add(mountPoint);
                }
            }
        }

        var fuse = ModeService.DescribeFuse(out var usable);
        var key = config.ReadingKey();
        var settingsChanged = key != _readingKey;
        _readingKey = key;

        List<View> remove;
        lock (_lock)
        {
            remove = _views.Where(v => !usable || !wanted.TryGetValue(v.Key, out var real) || real != v.Value.Mount.Source).Select(v => v.Value).ToList();
            foreach (var view in remove)
            {
                _views.Remove(view.Mount.MountPoint);
            }
        }

        foreach (var view in remove)
        {
            Unmount(view, keepLink: locations.Contains(view.Mount.MountPoint, StringComparer.Ordinal));
        }

        foreach (var (mountPoint, source) in wanted)
        {
            if (!usable)
            {
                // Full mode is on for this library, but FUSE is not usable now: the library stays
                // in Full mode (R7.2), the settings page says why, and the link keeps ordinary
                // content available at the same paths.
                problems[mountPoint] = "not mounted: " + fuse;
                if (mountPoint != source)
                {
                    TryRestoreLink(mountPoint, source);
                }

                continue;
            }

            View? existing;
            lock (_lock)
            {
                _views.TryGetValue(mountPoint, out existing);
            }

            if (existing is not null)
            {
                if (settingsChanged)
                {
                    existing.Mount.Invalidate();
                }

                if (existing.Replaced)
                {
                    _logger.LogInformation("Archive Folders: another drive or folder is at {Source} now; showing that one", source);
                }
                else if (existing.Mount.IsMounted)
                {
                    var watch = monitored.Contains(mountPoint);
                    if (watch != existing.Watching)
                    {
                        existing.Watch(watch ? StartWatching(existing.Mount) : null);
                    }

                    continue;
                }

                lock (_lock)
                {
                    _views.Remove(mountPoint);
                }

                if (existing.Replaced)
                {
                    // An empty folder stands there for a moment, not the link: the server leaves a
                    // library folder that is empty alone, and would miss the archives behind a link.
                    existing.Dispose();
                }
                else
                {
                    Unmount(existing, keepLink: true);
                    _logger.LogError("Archive Folders: the Full mode view on {Folder} was down; mounting it again", mountPoint);
                }
            }

            if (mountPoint == source && IsEmpty(source))
            {
                // In place: a drive mounted here later would cover the view. Nothing is lost while
                // the folder is empty, so library scans go on.
                waiting.Add(mountPoint);
                problems[mountPoint] = $"the folder '{source}' is empty (is its drive or network share mounted?); the view comes up within a minute of its files being there";
                continue;
            }

            var error = Mount(mountPoint, source, monitored.Contains(mountPoint));
            if (error is not null)
            {
                problems[mountPoint] = error;
                _logger.LogError("Archive Folders: the Full mode view of {Folder} could not be mounted: {Error}. Archives in it are not shown; the library stays in Full mode.", source, error);
            }
        }

        // Views no library uses any more (Full mode turned off, library removed): only the
        // stored name stays, so that turning Full mode on again gives the same path.
        foreach (var name in _mode.ViewNames().Keys)
        {
            var mountPoint = Path.Combine(_mode.ViewsRoot, name);
            if (!wanted.ContainsKey(mountPoint) && (Directory.Exists(mountPoint) || new FileInfo(mountPoint).LinkTarget is not null) && !MountTable.IsArchiveView(mountPoint))
            {
                TryRemoveViewPath(mountPoint);
            }
        }

        _libraryViewDown = problems.Keys.Any(k => locations.Contains(k, StringComparer.Ordinal) && !waiting.Contains(k));

        // A path only this plugin makes, but neither its record nor a link says what it stood for.
        // The library keeps it (an ordinary folder to the server); the administrator is told.
        foreach (var location in locations.Where(IsLostView))
        {
            problems[location] = "this library folder was a view of Archive Folders, but the plugin no longer knows its real folder. Add the real folder to the library in Dashboard > Libraries, scan, then remove this path there";
        }

        lock (_lock)
        {
            _problems.Clear();
            foreach (var (folder, problem) in problems)
            {
                _problems[folder] = problem;
            }

            _guard.Update([.. _views.Values.Select(v => (v.Connection, v.Mount.MountPoint, v.Mount.MountPoint == v.Mount.Source ? string.Empty : v.Mount.Source))]);
        }

        foreach (var problem in problems.Values)
        {
            _notices.Warn("Full mode: " + problem);
        }
    }

    /// <summary>Mounts the view of a real folder; null when it is up, otherwise why not.</summary>
    private string? Mount(string mountPoint, string source, bool watch)
    {
        if (!Directory.Exists(source))
        {
            return $"the real folder '{source}' does not exist";
        }

        FuseMount.RemoveStale(mountPoint, _logger);
        var separate = mountPoint != source;
        if (separate)
        {
            CreateViewsFolder();
            Directory.CreateDirectory(Path.GetDirectoryName(mountPoint)!);
            var refusal = ViewLink.PrepareMountPoint(mountPoint);
            if (refusal is not null)
            {
                return refusal;
            }
        }
        else
        {
            var refusal = FuseMount.MountRefusal(source);
            if (refusal is not null)
            {
                return "the view cannot be put on the real folder (in place): " + refusal + ". Turn the in-place setting off for this library to use a separate view";
            }
        }

        var mount = new FuseMount(source, mountPoint, root => new ArchiveView(root, _archives.NewFileSystem, m => _notices.Warn(m.Replace(root, source, StringComparison.Ordinal))), _logger);
        if (!mount.TryMount(out var error))
        {
            mount.Dispose();
            if (separate)
            {
                TryRestoreLink(mountPoint, source);
            }

            return error;
        }

        var view = new View(mount, watch ? StartWatching(mount) : null);
        lock (_lock)
        {
            _views[mountPoint] = view;
        }

        _logger.LogInformation("Archive Folders: Full mode view of {Source} mounted on {Folder}", source, mountPoint);
        return null;
    }

    /// <summary>Creates the folder that holds the views, noting every folder that was not there before.</summary>
    private void CreateViewsFolder()
    {
        var created = new List<string>();
        for (var folder = _mode.ViewsRoot; folder is not null && !Directory.Exists(folder); folder = Path.GetDirectoryName(folder))
        {
            created.Add(folder);
        }

        if (created.Count == 0)
        {
            return;
        }

        var config = _plugin.Configuration;
        config.CreatedFolders = [.. (config.CreatedFolders ?? []).Union(created, StringComparer.Ordinal)];
        _plugin.Save();
        Directory.CreateDirectory(_mode.ViewsRoot);
    }

    /// <summary>Removes the folders the plugin created for the views: only those, only when empty, the innermost first.</summary>
    private void RemoveViewsFolders()
    {
        // Versions before 0.1.2 kept no record; the default folder and the one above it are always the plugin's.
        var own = new[] { _mode.DefaultViewsRoot, Path.GetDirectoryName(_mode.DefaultViewsRoot)! };
        foreach (var folder in own.Union(_plugin.Configuration.CreatedFolders ?? [], StringComparer.Ordinal).OrderByDescending(f => f.Length))
        {
            if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
            {
                Directory.Delete(folder);
            }
        }
    }

    /// <summary>Unmounts a view; at a separate path, the link to X goes back (or the path goes, when no library uses it).</summary>
    private void Unmount(View view, bool keepLink)
    {
        view.Dispose();
        var mountPoint = view.Mount.MountPoint;
        if (mountPoint != view.Mount.Source)
        {
            if (keepLink)
            {
                TryRestoreLink(mountPoint, view.Mount.Source);
            }
            else
            {
                TryRemoveViewPath(mountPoint);
            }
        }

        _logger.LogInformation("Archive Folders: Full mode view on {Folder} removed", mountPoint);
    }

    private void TryRestoreLink(string mountPoint, string realFolder)
    {
        try
        {
            if (!MountTable.IsArchiveView(mountPoint))
            {
                ViewLink.Restore(mountPoint, realFolder);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError("Archive Folders: could not put the link to {Real} at {View} ({Error}); content of that library is not reachable until the view is up", realFolder, mountPoint, ex.Message);
        }
    }

    private void TryRemoveViewPath(string mountPoint)
    {
        try
        {
            ViewLink.Remove(mountPoint);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("Archive Folders: could not remove the unused view path {View} ({Error})", mountPoint, ex.Message);
        }
    }

    private async Task<string> SwitchLibrary(string library, bool full, bool inPlace, CancellationToken cancellationToken)
    {
        await _switchGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _switching = library;
            if (!full)
            {
                // Basic items made by the switch are read through the listener.
                await _listener.Refresh(needed: true).ConfigureAwait(false);
            }

            // On the disk before anything changes: a switch cut off by a crash, a power cut or a
            // shutdown is finished at the next start (Resume).
            var cutOff = NoteSwitch(library, !full ? "basic" : inPlace ? "inplace" : "full");
            var locations = (_libraryManager.GetVirtualFolders().First(l => l.Name == library).Locations ?? []).Select(Path.TrimEndingDirectorySeparator).ToList();
            var done = 0;
            var failed = new List<string>();
            foreach (var location in locations)
            {
                string? error;
                if (_journal.Find(location) is { } saved)
                {
                    // In place, and cut off: the folder may count as switched already.
                    error = full
                        ? await TurnOnInPlace(library, location, saved, cancellationToken).ConfigureAwait(false)
                        : await TurnOffInPlace(library, location, saved, cancellationToken).ConfigureAwait(false);
                }
                else if (full && !_mode.IsFullLocation(location))
                {
                    error = inPlace
                        ? await TurnOnInPlace(library, location, null, cancellationToken).ConfigureAwait(false)
                        : await TurnOnSeparate(library, location, cancellationToken).ConfigureAwait(false);
                }
                else if (!full && _mode.IsView(location))
                {
                    error = await TurnOffSeparate(library, location, cancellationToken).ConfigureAwait(false);
                }
                else if (!full && _mode.IsFullLocation(location))
                {
                    error = await TurnOffInPlace(library, location, null, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    continue;
                }

                if (error is not null)
                {
                    // The library's other folders still switch; each location stands on its own.
                    _logger.LogError("Archive Folders: {Folder} of library {Library} was not switched: {Error}", location, library, error);
                    failed.Add($"'{location}' not switched: {error}");
                    continue;
                }

                done++;
            }

            if (cutOff)
            {
                await FinishLibrary(library, full, cancellationToken).ConfigureAwait(false);
            }

            NoteSwitch(library, null);
            await _listener.Refresh().ConfigureAwait(false);
            if (done > 0)
            {
                failed.Insert(0, $"{done} folder(s) switched to {(full ? "Full" : "Basic")} mode");
            }

            return failed.Count > 0 ? string.Join("; ", failed) : full ? "already in Full mode" : "already in Basic mode";
        }
        finally
        {
            _switching = string.Empty;
            _switchGate.Release();
        }
    }

    /// <summary>
    /// Notes on the disk that a library is being switched, or that this is over: then everything the
    /// switch did goes to the disk before the note does.
    /// </summary>
    /// <param name="library">The library.</param>
    /// <param name="to">What it is being switched to, or null when that is over.</param>
    /// <returns>Whether an earlier switch of this library was still noted.</returns>
    private bool NoteSwitch(string library, string? to)
    {
        var config = _plugin.Configuration;
        var notes = config.UnfinishedSwitches ?? [];
        var others = notes.Where(n => !n.EndsWith("\t" + library, StringComparison.Ordinal)).ToArray();
        if (to is null)
        {
            if (others.Length < notes.Length)
            {
                config.UnfinishedSwitches = others;
                _plugin.SaveDone();
            }

            return false;
        }

        config.UnfinishedSwitches = [.. others, to + "\t" + library];
        _plugin.Save();
        return others.Length < notes.Length;
    }

    /// <summary>What a switch does last, for one that was cut off after its last folder had moved.</summary>
    private async Task FinishLibrary(string library, bool full, CancellationToken cancellationToken)
    {
        await ValidateLibrary(library, cancellationToken).ConfigureAwait(false);
        if (!full)
        {
            if (_sync.Enabled)
            {
                await _sync.SyncAll(null, cancellationToken).ConfigureAwait(false);
            }

            return;
        }

        foreach (var view in (_libraryManager.GetVirtualFolders().First(l => l.Name == library).Locations ?? []).Where(_mode.IsView))
        {
            await RemoveBasicLeftovers(_mode.RealFolderOf(view)!, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<string?> TurnOnSeparate(string library, string realFolder, CancellationToken cancellationToken)
    {
        var viewPath = ViewPathFor(realFolder);
        lock (_lock)
        {
            _pending[viewPath] = realFolder;
        }

        try
        {
            Reconcile();
            if (!IsUp(viewPath))
            {
                return Problem(viewPath) ?? "the view did not come up";
            }

            _logger.LogInformation("Archive Folders: switching {Folder} of library {Library} to its view {View}", realFolder, library, viewPath);
            AddLocation(library, viewPath);
            await ValidateLibrary(library, cancellationToken).ConfigureAwait(false);
            await _carry.Carry(realFolder, realFolder, viewPath, cancellationToken).ConfigureAwait(false);
            async Task LeaveRealFolder()
            {
                RemoveLocation(library, realFolder, cancellationToken);
                await ValidateLibrary(library, cancellationToken).ConfigureAwait(false);
            }

            await _sync.WhileIdle(LeaveRealFolder, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            lock (_lock)
            {
                _pending.Remove(viewPath);
            }
        }

        await RemoveBasicLeftovers(realFolder, cancellationToken).ConfigureAwait(false);
        Reconcile();
        return null;
    }

    private async Task<string?> TurnOffSeparate(string library, string viewPath, CancellationToken cancellationToken)
    {
        // The library only ever loses the view after it has the real folder.
        var realFolder = _mode.RealFolderOf(viewPath);
        if (CannotLeave(realFolder, viewPath) is { } why)
        {
            return why;
        }

        _logger.LogInformation("Archive Folders: switching {View} of library {Library} back to {Folder}", viewPath, library, realFolder);
        AddLocation(library, realFolder!);
        await ValidateLibrary(library, cancellationToken).ConfigureAwait(false);
        if (_sync.Enabled)
        {
            await _sync.SyncAll(null, cancellationToken).ConfigureAwait(false);
        }

        await _carry.Carry(realFolder!, viewPath, realFolder!, cancellationToken).ConfigureAwait(false);
        RemoveLocation(library, viewPath, cancellationToken);
        await ValidateLibrary(library, cancellationToken).ConfigureAwait(false);
        Reconcile();
        return null;
    }

    /// <summary>Adds a folder to a library, unless an earlier switch that did not finish already did.</summary>
    private void AddLocation(string library, string folder)
    {
        var locations = _libraryManager.GetVirtualFolders().First(l => l.Name == library).Locations ?? [];
        if (!locations.Select(Path.TrimEndingDirectorySeparator).Contains(folder, StringComparer.Ordinal))
        {
            _libraryManager.AddMediaPath(library, new MediaPathInfo(folder));

            // The server rewrites the library's settings file in place; not long like that.
            _plugin.Flush();
        }
    }

    /// <summary>Removes a folder from a library once everything that replaces it is on the disk.</summary>
    private void RemoveLocation(string library, string folder, CancellationToken cancellationToken)
    {
        _plugin.Flush();
        cancellationToken.ThrowIfCancellationRequested();
        _libraryManager.RemoveMediaPath(library, folder);
        _plugin.Flush();
    }

    private async Task<string?> TurnOnInPlace(string library, string realFolder, IReadOnlyList<IdentityCarry.Saved>? saved, CancellationToken cancellationToken)
    {
        // The items keep their paths (and ids) except those from archives: their user data is
        // taken before, and given to the new items after. Playlist entries of archive items cannot
        // be carried here (both items must exist at once), which the settings page says. A switch
        // that was cut off kept what it had taken.
        if (saved is null)
        {
            saved = _carry.Save(realFolder, realFolder);
            _journal.Keep(realFolder, saved);
        }

        SetInPlace(realFolder, true);
        Reconcile();
        if (!IsUp(realFolder))
        {
            var error = Problem(realFolder) ?? "the view did not come up";
            SetInPlace(realFolder, false);
            Reconcile();
            _journal.Forget(realFolder);
            return error;
        }

        await ValidateLibrary(library, cancellationToken).ConfigureAwait(false);
        await RemoveBasicLeftovers(realFolder, cancellationToken).ConfigureAwait(false);
        _carry.Restore(saved, realFolder, realFolder, cancellationToken);
        _plugin.Flush();
        _journal.Forget(realFolder);
        return null;
    }

    private async Task<string?> TurnOffInPlace(string library, string realFolder, IReadOnlyList<IdentityCarry.Saved>? saved, CancellationToken cancellationToken)
    {
        if (CannotLeave(realFolder, realFolder) is { } why)
        {
            return why;
        }

        if (saved is null)
        {
            saved = _carry.Save(realFolder, realFolder);
            _journal.Keep(realFolder, saved);
        }

        SetInPlace(realFolder, false);
        Reconcile();
        await ValidateLibrary(library, cancellationToken).ConfigureAwait(false);
        if (_sync.Enabled)
        {
            await _sync.SyncAll(null, cancellationToken).ConfigureAwait(false);
        }

        _carry.Restore(saved, realFolder, realFolder, cancellationToken);
        _plugin.Flush();
        _journal.Forget(realFolder);
        return null;
    }

    private void SetInPlace(string realFolder, bool on)
    {
        var config = _plugin.Configuration;
        var set = new List<string>(config.InPlaceFolders ?? []);
        set.Remove(realFolder);
        if (on)
        {
            set.Add(realFolder);
        }

        config.InPlaceFolders = [.. set];
        _plugin.Save();
    }

    /// <summary>Basic mode items of archives under X that outlived X's removal from the library.</summary>
    private async Task RemoveBasicLeftovers(string realFolder, CancellationToken cancellationToken)
    {
        var leftovers = _sync.ArchiveItems()
            .Where(i => _archives.Paths.Parse(i.Path!) is { } parsed && IsUnder(parsed.ArchivePath, realFolder))
            .ToList();
        if (leftovers.Count > 0)
        {
            await _sync.RemoveItems(leftovers, default, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Validates one library, the way the Dashboard does after a library folder change.</summary>
    private async Task ValidateLibrary(string library, CancellationToken cancellationToken)
    {
        await _libraryManager.ValidateTopLibraryFolders(cancellationToken, true).ConfigureAwait(false);
        _libraryManager.ClearIgnoreRuleCache();
        var folder = _libraryManager.GetUserRootFolder().Children.OfType<CollectionFolder>().FirstOrDefault(f => string.Equals(f.Name, library, StringComparison.Ordinal));
        if (folder is null)
        {
            _logger.LogWarning("Archive Folders: library {Library} not found after the folder change; the next library scan completes it", library);
            return;
        }

        // The library's items live under its physical folders (one per location), which the
        // collection folder only lists; each is validated as the Dashboard does after a change.
        foreach (var physical in folder.GetPhysicalFolders())
        {
            await physical.RefreshMetadata(cancellationToken).ConfigureAwait(false);
            await physical.ValidateChildren(new Progress<double>(), new MediaBrowser.Controller.Providers.MetadataRefreshOptions(new MediaBrowser.Controller.Providers.DirectoryService(_fileSystem)), true, false, cancellationToken).ConfigureAwait(false);
        }
    }

    private bool IsUp(string mountPoint)
    {
        lock (_lock)
        {
            return _views.TryGetValue(mountPoint, out var view) && view.Mount.IsMounted;
        }
    }

    private string? Problem(string mountPoint)
    {
        lock (_lock)
        {
            return _problems.TryGetValue(mountPoint, out var problem) ? problem : null;
        }
    }

    private FileSystemWatcher? StartWatching(FuseMount mount)
    {
        // The real folder: X itself for a separate view; below a view in place it is reached
        // through /proc/self/fd, and inotify watches it there.
        var real = mount.MountPoint == mount.Source ? mount.RealRoot : mount.Source;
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
        // Runs on the task's own thread before the scan starts.
        if (e.Argument?.ScheduledTask?.Key != LibraryScanTask)
        {
            return;
        }

        Reconcile();
        if (_active && _libraryViewDown)
        {
            // A scan now would see raw archives where the view should be and remove the archive
            // items, losing their playlist entries (measured; user data itself comes back). The
            // scan is cancelled through the public task API until the views are up.
            _logger.LogError("Archive Folders: library scan cancelled: a Full mode view of a library folder is down (see the plugin's settings page). Scans run again once it is up. If its real folder is on a drive or network share that is not mounted, mount it.");
            _taskManager.Cancel(e.Argument);
        }
        else if (_active && _switching.Length > 0)
        {
            _logger.LogWarning("Archive Folders: library scan cancelled while library {Library} switches mode; the switch scans that library itself", _switching);
            _taskManager.Cancel(e.Argument);
        }
    }

    private void OnLibraryChanged(object? sender, ItemChangeEventArgs e)
    {
        if (e.Item is CollectionFolder or AggregateFolder)
        {
            Reconcile();

            // A library added while every other one is in Full mode starts in Basic mode: its
            // archive items are read through the listener from the first scan on. A switch
            // settles the listener itself when it ends.
            if (_switching.Length == 0)
            {
                _ = _listener.Refresh();
            }
        }
    }

    private void Tick()
    {
        if (Interlocked.Exchange(ref _ticking, 1) == 1)
        {
            return;
        }

        try
        {
            var status = _plugin.Status;
            if (status is "Disabled" or "Deleted")
            {
                // Disabled from the Dashboard (no hook): libraries go back to their real folders
                // while plugin code still runs, and come back to their views when it is enabled.
                Suspend(status);
                Stop();
                return;
            }

            var config = _plugin.Configuration;
            if (config.ForceBasicMode)
            {
                // Every library with any folder in Full mode, partly switched ones included. One
                // whose real folder cannot be reached is tried again after ten minutes.
                List<string> Full() => _libraryManager.GetVirtualFolders().Where(l => (l.Locations ?? []).Any(_mode.IsFullLocation)).Select(l => l.Name).ToList();
                var full = Full().Where(MayTry).ToList();
                if (full.Count > 0)
                {
                    _logger.LogWarning("Archive Folders: Basic mode is forced in the settings; switching the libraries in Full mode back");
                    _ = SetFullMode(full, false, false, CancellationToken.None).GetAwaiter().GetResult();
                    TryLater(full, Full());
                }
            }
            else if (config.FullModeForAll)
            {
                KeepAllInFullMode();
            }

            Reconcile();
            _ = Task.Run(CheckSources);
            _ = _listener.Refresh();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogError("Archive Folders: the Full mode check failed ({Error})", LogSafety.Redact(ex));
        }
        finally
        {
            Interlocked.Exchange(ref _ticking, 0);
        }
    }

    /// <summary>
    /// A view shows the folder it opened when it came up. After a power cut the server is often up
    /// before the drive or the network share is, and opens the empty mount point; the share can also
    /// go and come back. When another folder stands at the path in two checks in a row, the view is
    /// made again on that one. On a thread of its own: a share that does not answer holds up nothing else.
    /// </summary>
    private void CheckSources()
    {
        if (Interlocked.Exchange(ref _checkingSources, 1) == 1)
        {
            return;
        }

        try
        {
            List<View> views;
            lock (_lock)
            {
                views = [.. _views.Values.Where(v => v.Mount.MountPoint != v.Mount.Source)];
            }

            // Every view looks, not only up to the first that has to be made again.
            var replaced = false;
            foreach (var view in views)
            {
                replaced |= view.LookAtSource();
            }

            if (replaced)
            {
                Reconcile();
            }
        }
        finally
        {
            Interlocked.Exchange(ref _checkingSources, 0);
        }
    }

    /// <summary>
    /// Full mode for all libraries (R7.1): any library with a folder in Basic mode (a library added
    /// later, a folder added to a library later) is switched, once the library scan is idle. A
    /// library that cannot be switched is tried again after ten minutes, not on every tick.
    /// </summary>
    private void KeepAllInFullMode()
    {
        if (!_mode.FullAvailable || _taskManager.ScheduledTasks.Any(t => t.ScheduledTask.Key == LibraryScanTask && t.State != TaskState.Idle))
        {
            return;
        }

        var basic = _libraryManager.GetVirtualFolders()
            .Where(l => (l.Locations ?? []).Any(x => !_mode.IsFullLocation(x)))
            .Select(l => l.Name)
            .Where(MayTry)
            .ToList();
        if (basic.Count == 0)
        {
            return;
        }

        _logger.LogInformation("Archive Folders: Full mode is set for all libraries; switching {Libraries}", string.Join(", ", basic));
        _ = SetFullMode(basic, true, false, CancellationToken.None).GetAwaiter().GetResult();
        TryLater(basic, [.. _libraryManager.GetVirtualFolders().Where(l => (l.Locations ?? []).Any(x => !_mode.IsFullLocation(x))).Select(l => l.Name)]);
    }

    private bool MayTry(string library) => !_retryAfter.TryGetValue(library, out var at) || at <= DateTime.UtcNow;

    /// <summary>Notes which of the libraries just switched did not switch (completely): the periodic check leaves them alone for ten minutes.</summary>
    private void TryLater(List<string> switched, List<string> still)
    {
        foreach (var name in switched)
        {
            if (still.Contains(name, StringComparer.Ordinal))
            {
                _retryAfter[name] = DateTime.UtcNow.AddMinutes(10);
            }
            else
            {
                _retryAfter.Remove(name);
            }
        }
    }

    private void Suspend(string status)
    {
        var libraries = _libraryManager.GetVirtualFolders()
            .Where(l => (l.Locations ?? []).Any(_mode.IsFullLocation))
            .ToList();
        if (libraries.Count == 0)
        {
            return;
        }

        _logger.LogInformation("Archive Folders: plugin is {Status}; switching {Count} libraries in Full mode back to their real folders", status, libraries.Count);
        var config = _plugin.Configuration;
        config.SuspendedFolders = [.. libraries.SelectMany(l => l.Locations ?? []).Select(Path.TrimEndingDirectorySeparator).Where(_mode.IsFullLocation)
            .Select(location => _mode.IsView(location) ? "view\t" + _mode.RealFolderOf(location) : "inplace\t" + location)];
        _plugin.Save();
        _ = SetFullMode([.. libraries.Select(l => l.Name)], false, false, CancellationToken.None).GetAwaiter().GetResult();
        WarnKeptViews();
    }

    /// <summary>
    /// Libraries whose real folder could not be reached keep the view's path. While the plugin is off
    /// a link stands there, so the folder's ordinary files are back as soon as the real folder is.
    /// </summary>
    private void WarnKeptViews()
    {
        foreach (var library in _libraryManager.GetVirtualFolders())
        {
            foreach (var view in (library.Locations ?? []).Where(_mode.IsView))
            {
                _logger.LogWarning(
                    "Archive Folders: library {Library} still uses {View}, a link to {Folder}, because that folder could not be reached. Its ordinary files are shown again once the folder is back; to finish, add {Folder} to the library in Dashboard > Libraries, scan, and remove {View} there",
                    library.Name,
                    view,
                    _mode.RealFolderOf(view) ?? "an unknown folder",
                    _mode.RealFolderOf(view) ?? "the real folder",
                    view);
            }
        }
    }

    /// <summary>
    /// After the start: finishes switches that a crash, a power cut or a shutdown cut off, and puts
    /// libraries that were switched back because the plugin was disabled in Full mode again (ADR 0004 §2).
    /// </summary>
    private async Task Resume()
    {
        // Wait until the server's start-up scan is over: switching validates the library itself.
        for (var i = 0; i < 120 && _taskManager.ScheduledTasks.Any(t => t.ScheduledTask.Key == LibraryScanTask && t.State != TaskState.Idle); i++)
        {
            await Task.Delay(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }

        if (!_active)
        {
            return;
        }

        try
        {
            var config = _plugin.Configuration;
            var suspended = (config.ForceBasicMode ? [] : config.SuspendedFolders ?? []).Select(s => s.Split('\t')).Where(p => p.Length == 2).ToList();
            await FinishSwitches(suspended.Count > 0).ConfigureAwait(false);

            foreach (var library in _libraryManager.GetVirtualFolders())
            {
                var locations = (library.Locations ?? []).Select(Path.TrimEndingDirectorySeparator).ToList();
                var match = suspended.Where(p => locations.Contains(p[1], StringComparer.Ordinal)).ToList();
                if (match.Count > 0)
                {
                    _logger.LogInformation("Archive Folders: enabled again; switching library {Library} back to Full mode", library.Name);
                    await SetFullMode([library.Name], true, match.All(p => p[0] == "inplace"), CancellationToken.None).ConfigureAwait(false);
                }
            }

            if (suspended.Count > 0)
            {
                config.SuspendedFolders = [];
                _plugin.SaveDone();
            }
        }
        catch (OperationCanceledException) when (_stopping.IsCancellationRequested)
        {
            // Shutting down; the next start goes on.
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogError("Archive Folders: finishing what was cut off, or switching libraries back to Full mode, failed ({Error}); turn Full mode on again on the settings page", LogSafety.Redact(ex));
        }
    }

    /// <summary>
    /// Finishes the switches noted as begun. After a power cut a drive can come up later than the
    /// server; until it is there the switch stays noted and is tried again.
    /// </summary>
    /// <param name="wasDisabled">Whether the plugin was being disabled: those libraries go back to Full mode instead.</param>
    private async Task FinishSwitches(bool wasDisabled)
    {
        for (var round = 0; _active; round++)
        {
            var notes = _plugin.Configuration.UnfinishedSwitches ?? [];
            if (notes.Length == 0)
            {
                return;
            }

            if (round > 0)
            {
                await Task.Delay(TimeSpan.FromMinutes(Math.Min(round, 10)), _stopping.Token).ConfigureAwait(false);
            }

            foreach (var note in notes.Intersect(_plugin.Configuration.UnfinishedSwitches ?? [], StringComparer.Ordinal))
            {
                var (to, library) = note.Split('\t', 2) is [var mode, var name] ? (mode, name) : (string.Empty, note);
                var locations = _libraryManager.GetVirtualFolders().FirstOrDefault(l => l.Name == library)?.Locations;
                if (locations is null || to.Length == 0 || (to == "basic" && wasDisabled))
                {
                    NoteSwitch(library, null);
                    continue;
                }

                // Without FUSE, a library that is half way to Full mode goes back to Basic mode: both
                // its folders would show the ordinary files.
                var full = to != "basic" && (_mode.FullProblem is null || locations.All(_mode.IsFullLocation));
                _logger.LogWarning("Archive Folders: switching library {Library} was cut off; finishing it in {Mode} mode", library, full ? "Full" : "Basic");
                _lastSwitch = await SetFullMode([library], full, to == "inplace", CancellationToken.None).ConfigureAwait(false);
                if (_active && _libraryManager.GetVirtualFolders().FirstOrDefault(l => l.Name == library)?.Locations is { } now
                    && now.Any(l => _mode.IsFullLocation(l) != full || _journal.Find(Path.TrimEndingDirectorySeparator(l)) is not null))
                {
                    NoteSwitch(library, to);
                }
            }
        }
    }

    private void OnUninstalling(object? sender, EventArgs e)
    {
        // Libraries go back to their real folders while the views can still be read; the archive
        // items in the views go with the views, through the server's own deletion.
        try
        {
            var full = _mode.LibraryModes().Where(l => l.Full).Select(l => l.Name).ToList();
            var partial = _libraryManager.GetVirtualFolders().Where(l => (l.Locations ?? []).Any(_mode.IsFullLocation)).Select(l => l.Name);
            var libraries = full.Union(partial, StringComparer.Ordinal).ToList();
            if (libraries.Count > 0)
            {
                _logger.LogInformation("Archive Folders: uninstalling; switching {Count} libraries back to their real folders", libraries.Count);
                _ = SetFullMode(libraries, false, false, CancellationToken.None).GetAwaiter().GetResult();
                WarnKeptViews();
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogError("Archive Folders: switching libraries back during uninstall failed ({Error}); point them back at their real folders in Dashboard > Libraries", LogSafety.Redact(ex));
        }

        Stop();
        var root = _mode.ViewsRoot;
        try
        {
            foreach (var name in _mode.ViewNames().Keys)
            {
                var mountPoint = Path.Combine(root, name);
                if (!MountTable.IsArchiveView(mountPoint) && !_libraryManager.GetVirtualFolders().Any(l => (l.Locations ?? []).Contains(mountPoint, StringComparer.Ordinal)))
                {
                    ViewLink.Remove(mountPoint);
                }
            }

            _journal.Clear();
            RemoveViewsFolders();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("Archive Folders: could not remove the views folder ({Error})", ex.Message);
        }
    }

    private void Stop()
    {
        // A switch and a library scan read the views: they end first, at the point they have reached.
        // Without its view a folder would look as if its archives were gone. The next start finishes
        // the switch.
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        _stopping.Cancel();
        EndScan(deadline);
        var switchEnded = _switchGate.Wait(TimeSpan.FromSeconds(Math.Max(0, (deadline - DateTime.UtcNow).TotalSeconds)));
        try
        {
            StopViews();
        }
        finally
        {
            if (switchEnded)
            {
                _switchGate.Release();
            }
        }
    }

    private void EndScan(DateTime deadline)
    {
        bool anyView;
        lock (_lock)
        {
            anyView = _views.Count > 0;
        }

        var scan = _taskManager.ScheduledTasks.FirstOrDefault(t => t.ScheduledTask.Key == LibraryScanTask);
        if (!anyView || scan is null || scan.State == TaskState.Idle)
        {
            return;
        }

        try
        {
            _taskManager.Cancel(scan);
        }
        catch (InvalidOperationException)
        {
            // It ended by itself.
        }

        while (scan.State != TaskState.Idle && DateTime.UtcNow < deadline)
        {
            Thread.Sleep(50);
        }
    }

    private void StopViews()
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
            Unmount(view, keepLink: true);
        }

        _guard.Dispose();
    }

    private sealed class View : IDisposable
    {
        private FileSystemWatcher? _watcher;
        private (ulong Device, ulong Inode)? _other;

        public View(FuseMount mount, FileSystemWatcher? watcher)
        {
            Mount = mount;
            _watcher = watcher;
            Connection = MountTable.ConnectionOf(mount.MountPoint) ?? "0";
        }

        /// <summary>Gets the number of the view's FUSE connection.</summary>
        public string Connection { get; }

        public FuseMount Mount { get; }

        /// <summary>Gets a value indicating whether changes in the real folder are reported.</summary>
        public bool Watching => _watcher is not null;

        /// <summary>Gets a value indicating whether another folder stands at the source's path now, so the view has to be made again.</summary>
        public bool Replaced { get; private set; }

        /// <summary>Looks at the source's path; the answer counts once it is the same twice in a row.</summary>
        /// <returns>Whether the view has to be made again.</returns>
        public bool LookAtSource()
        {
            var other = Mount.OtherSource();
            Replaced = other is not null && other == _other;
            _other = other;
            return Replaced;
        }

        /// <summary>Replaces the watcher of the real folder (null: none).</summary>
        public void Watch(FileSystemWatcher? watcher)
        {
            _watcher?.Dispose();
            _watcher = watcher;
        }

        public void Dispose()
        {
            _watcher?.Dispose();
            Mount.Dispose();
        }
    }
}
