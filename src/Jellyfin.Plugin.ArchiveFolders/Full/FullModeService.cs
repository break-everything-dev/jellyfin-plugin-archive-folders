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
    private readonly ModeService _mode;
    private readonly ArchiveService _archives;
    private readonly Notices _notices;
    private readonly PluginContext _plugin;
    private readonly ILibraryManager _libraryManager;
    private readonly ILibraryMonitor _libraryMonitor;
    private readonly ITaskManager _taskManager;
    private readonly IFileSystem _fileSystem;
    private readonly Library.ArchiveSync _sync;
    private readonly Serving.LoopbackServer _listener;
    private readonly IdentityCarry _carry;
    private readonly ILogger<FullModeService> _logger;
    private readonly CrashGuard _guard;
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
    private int _ticking;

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
    /// <param name="logger">Logger.</param>
    public FullModeService(ModeService mode, ArchiveService archives, Notices notices, PluginContext plugin, ILibraryManager libraryManager, ILibraryMonitor libraryMonitor, ITaskManager taskManager, IFileSystem fileSystem, Library.ArchiveSync sync, Serving.LoopbackServer listener, IUserManager userManager, IUserDataManager userDataManager, ILogger<FullModeService> logger)
    {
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
        _readingKey = _plugin.Configuration.ReadingKey();
        Reconcile();
        _mode.Announce();
        _taskManager.TaskExecuting += OnTaskExecuting;
        _libraryManager.ItemAdded += OnLibraryChanged;
        _libraryManager.ItemUpdated += OnLibraryChanged;
        _timer = new Timer(_ => Tick(), null, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30));

        var config = _plugin.Configuration;
        if ((config.SuspendedFolders ?? []).Length > 0 && !config.ForceBasicMode)
        {
            // Disabled earlier with libraries in Full mode, enabled again by the administrator: those
            // libraries go back to their views (ADR 0004 §2), once the start-up scan is over.
            _ = Task.Run(ResumeSuspended, CancellationToken.None);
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
        Stop();
        _switchGate.Dispose();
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
        if (full && !_mode.FullAvailable)
        {
            return "Full mode is not available: " + _mode.Reason;
        }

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
                results.Add(name + ": " + await SwitchLibrary(library.Name, full, inPlace, cancellationToken).ConfigureAwait(false));
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.LogError(ex, "Archive Folders: switching library {Library} failed", name);
                results.Add($"{name}: failed ({ex.Message})");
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

    /// <summary>
    /// The view name of a real folder: <c>&lt;12 hex of SHA-256 of X&gt;/&lt;last segment of X&gt;</c>.
    /// The last segment keeps the name the server shows for the library location; the hash keeps
    /// folders apart. Assigned once and stored (ADR 0004 §1).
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

    private Dictionary<string, string> ViewNames()
        => (_plugin.Configuration.FullModeViews ?? [])
            .Select(l => l.Split('\t'))
            .Where(p => p.Length == 2)
            .GroupBy(p => p[0], StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First()[1], StringComparer.Ordinal);

    /// <summary>
    /// The real folder a view path stands for: from the plugin's record or, if that was lost, from
    /// the link that stands at the path while the view is not mounted. Null if neither knows.
    /// </summary>
    private string? RealFolderOf(string viewPath)
    {
        viewPath = Path.TrimEndingDirectorySeparator(viewPath);
        if (ViewNames().TryGetValue(Path.GetRelativePath(_mode.ViewsRoot, viewPath), out var real))
        {
            return real;
        }

        return new DirectoryInfo(viewPath).LinkTarget is { } target && Path.IsPathRooted(target) ? Path.TrimEndingDirectorySeparator(target) : null;
    }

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
        var names = ViewNames();
        var existing = names.FirstOrDefault(p => string.Equals(p.Value, realFolder, StringComparison.Ordinal)).Key;
        if (existing is null)
        {
            existing = ViewName(realFolder);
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
        foreach (var location in locations)
        {
            if (_mode.IsView(location))
            {
                var real = RealFolderOf(location);
                if (real is null)
                {
                    problems[location] = "this library folder is an Archive Folders view, but the plugin has no record of its real folder; point the library back at the real folder in Dashboard > Libraries";
                }
                else
                {
                    wanted[location] = real;
                }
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

                if (existing.Mount.IsMounted)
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

                Unmount(existing, keepLink: true);
                _logger.LogError("Archive Folders: the Full mode view on {Folder} was down; mounting it again", mountPoint);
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
        foreach (var name in ViewNames().Keys)
        {
            var mountPoint = Path.Combine(_mode.ViewsRoot, name);
            if (!wanted.ContainsKey(mountPoint) && (Directory.Exists(mountPoint) || new FileInfo(mountPoint).LinkTarget is not null) && !MountTable.IsArchiveView(mountPoint))
            {
                TryRemoveViewPath(mountPoint);
            }
        }

        _libraryViewDown = problems.Keys.Any(k => locations.Contains(k, StringComparer.Ordinal));
        lock (_lock)
        {
            _problems.Clear();
            foreach (var (folder, problem) in problems)
            {
                _problems[folder] = problem;
            }

            _guard.Update([.. _views.Values.Select(v => (v.Mount.MountPoint, v.Mount.MountPoint == v.Mount.Source ? string.Empty : v.Mount.Source))]);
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

            var locations = (_libraryManager.GetVirtualFolders().First(l => l.Name == library).Locations ?? []).Select(Path.TrimEndingDirectorySeparator).ToList();
            var done = 0;
            var failed = new List<string>();
            foreach (var location in locations)
            {
                string? error;
                if (full && !_mode.IsFullLocation(location))
                {
                    error = inPlace
                        ? await TurnOnInPlace(library, location, cancellationToken).ConfigureAwait(false)
                        : await TurnOnSeparate(library, location, cancellationToken).ConfigureAwait(false);
                }
                else if (!full && _mode.IsView(location))
                {
                    error = await TurnOffSeparate(library, location, cancellationToken).ConfigureAwait(false);
                }
                else if (!full && _mode.IsFullLocation(location))
                {
                    error = await TurnOffInPlace(library, location, cancellationToken).ConfigureAwait(false);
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
            _libraryManager.RemoveMediaPath(library, realFolder);
        }
        finally
        {
            lock (_lock)
            {
                _pending.Remove(viewPath);
            }
        }

        await ValidateLibrary(library, cancellationToken).ConfigureAwait(false);
        await RemoveBasicLeftovers(realFolder, cancellationToken).ConfigureAwait(false);
        Reconcile();
        return null;
    }

    private async Task<string?> TurnOffSeparate(string library, string viewPath, CancellationToken cancellationToken)
    {
        // The library only ever loses the view after it has the real folder.
        var realFolder = RealFolderOf(viewPath);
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
        _libraryManager.RemoveMediaPath(library, viewPath);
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
        }
    }

    private async Task<string?> TurnOnInPlace(string library, string realFolder, CancellationToken cancellationToken)
    {
        // The items keep their paths (and ids) except those from archives: their user data is
        // taken before, and given to the new items after. Playlist entries of archive items cannot
        // be carried here (both items must exist at once), which the settings page says.
        var saved = _carry.Save(realFolder, realFolder);
        SetInPlace(realFolder, true);
        Reconcile();
        if (!IsUp(realFolder))
        {
            var error = Problem(realFolder) ?? "the view did not come up";
            SetInPlace(realFolder, false);
            Reconcile();
            return error;
        }

        await ValidateLibrary(library, cancellationToken).ConfigureAwait(false);
        await RemoveBasicLeftovers(realFolder, cancellationToken).ConfigureAwait(false);
        _carry.Restore(saved, realFolder, realFolder, cancellationToken);
        return null;
    }

    private async Task<string?> TurnOffInPlace(string library, string realFolder, CancellationToken cancellationToken)
    {
        if (CannotLeave(realFolder, realFolder) is { } why)
        {
            return why;
        }

        var saved = _carry.Save(realFolder, realFolder);
        SetInPlace(realFolder, false);
        Reconcile();
        await ValidateLibrary(library, cancellationToken).ConfigureAwait(false);
        if (_sync.Enabled)
        {
            await _sync.SyncAll(null, cancellationToken).ConfigureAwait(false);
        }

        _carry.Restore(saved, realFolder, realFolder, cancellationToken);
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
            .Select(location => _mode.IsView(location) ? "view\t" + RealFolderOf(location) : "inplace\t" + location)];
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
                    RealFolderOf(view) ?? "an unknown folder",
                    RealFolderOf(view) ?? "the real folder",
                    view);
            }
        }
    }

    private async Task ResumeSuspended()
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
            var suspended = (config.SuspendedFolders ?? []).Select(s => s.Split('\t')).Where(p => p.Length == 2).ToList();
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

            config.SuspendedFolders = [];
            _plugin.Save();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogError("Archive Folders: switching libraries back to Full mode failed ({Error}); turn Full mode on again on the settings page", LogSafety.Redact(ex));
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
            foreach (var name in ViewNames().Keys)
            {
                var mountPoint = Path.Combine(root, name);
                if (!MountTable.IsArchiveView(mountPoint) && !_libraryManager.GetVirtualFolders().Any(l => (l.Locations ?? []).Contains(mountPoint, StringComparer.Ordinal)))
                {
                    ViewLink.Remove(mountPoint);
                }
            }

            // Never recursive: only empty folders go.
            if (Directory.Exists(root) && !Directory.EnumerateFileSystemEntries(root).Any())
            {
                Directory.Delete(root);
                var parent = Path.GetDirectoryName(root)!;
                if (Directory.Exists(parent) && !Directory.EnumerateFileSystemEntries(parent).Any())
                {
                    Directory.Delete(parent);
                }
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
            Unmount(view, keepLink: true);
        }

        _guard.Dispose();
    }

    private sealed class View : IDisposable
    {
        private FileSystemWatcher? _watcher;

        public View(FuseMount mount, FileSystemWatcher? watcher)
        {
            Mount = mount;
            _watcher = watcher;
        }

        public FuseMount Mount { get; }

        /// <summary>Gets a value indicating whether changes in the real folder are reported.</summary>
        public bool Watching => _watcher is not null;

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
