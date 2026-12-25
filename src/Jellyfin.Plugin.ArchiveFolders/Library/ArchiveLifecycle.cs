using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.ArchiveFolders.Archives;
using Jellyfin.Plugin.ArchiveFolders.Configuration;
using Jellyfin.Plugin.ArchiveFolders.Features;
using Jellyfin.Plugin.ArchiveFolders.Serving;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.ArchiveFolders.Library;

/// <summary>
/// Start-up, live changes and removal: watches library folders for archives that are removed,
/// renamed or replaced while the server runs (R4.5, R7.6), synchronises archives the server adds,
/// and removes every archive item when the plugin is disabled or uninstalled (R5.2).
/// </summary>
public sealed class ArchiveLifecycle : IHostedService, IDisposable
{
    private readonly PluginContext _plugin;
    private readonly ArchiveService _archives;
    private readonly ArchiveSync _sync;
    private readonly ILibraryManager _libraryManager;
    private readonly LoopbackServer _listener;
    private readonly ModeService _mode;
    private readonly IServerApplicationPaths _paths;
    private readonly ITaskManager _tasks;
    private readonly ILogger<ArchiveLifecycle> _logger;
    private readonly Dictionary<string, FileSystemWatcher> _watchers = new(StringComparer.Ordinal);
    private Timer? _rewatch;
    private volatile bool _uninstalled;
    private DateTime _scanAskedUtc;
    private int _renewing;

    /// <summary>Initializes a new instance of the <see cref="ArchiveLifecycle"/> class.</summary>
    /// <param name="plugin">Plugin access.</param>
    /// <param name="archives">Archive service.</param>
    /// <param name="sync">Synchroniser.</param>
    /// <param name="libraryManager">Library manager.</param>
    /// <param name="listener">Loopback listener.</param>
    /// <param name="paths">Server paths.</param>
    /// <param name="mode">Mode service (checks settings before they are saved).</param>
    /// <param name="tasks">Task manager.</param>
    /// <param name="logger">Logger.</param>
    public ArchiveLifecycle(PluginContext plugin, ArchiveService archives, ArchiveSync sync, ILibraryManager libraryManager, LoopbackServer listener, IServerApplicationPaths paths, ModeService mode, ITaskManager tasks, ILogger<ArchiveLifecycle> logger)
    {
        _tasks = tasks;
        _mode = mode;
        _listener = listener;
        _paths = paths;
        _plugin = plugin;
        _archives = archives;
        _sync = sync;
        _libraryManager = libraryManager;
        _logger = logger;
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _plugin.Plugin.Uninstalling += OnUninstalling;
        _plugin.Plugin.SettingsCheck = _mode.SettingsProblems;
        if (_plugin.Configuration.FirstStartedUtc == default)
        {
            _plugin.Configuration.FirstStartedUtc = DateTime.UtcNow;
            _plugin.Configuration.PathFormat = PluginConfiguration.CurrentPathFormat;
            _plugin.Save();
        }

        CleanUpDisk();
        _libraryManager.ItemAdded += OnItemAdded;
        Watch();

        // Libraries added or changed while the server runs get watchers too.
        // Also notices a disable from the Dashboard, which the server reports through no hook.
        _rewatch = new Timer(_ => Tick(), null, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30));
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _libraryManager.ItemAdded -= OnItemAdded;
        if (_rewatch is not null)
        {
            await _rewatch.DisposeAsync().ConfigureAwait(false);
            _rewatch = null;
        }

        StopWatching();

        // Disabled or marked for deletion from the Dashboard: the plugin will not load after this
        // restart, so its items must go now (R5.2; the server never removes them itself, B3).
        var status = _plugin.Status;
        if (_uninstalled)
        {
            // Everything went at the uninstall request; the plugin instance is gone by now.
            return;
        }

        if (status is "Disabled" or "Deleted" or "NotSupported" or "Malfunctioned" or "Missing")
        {
            _logger.LogInformation("Archive Folders: plugin status is {Status}; removing archive items before shutdown", status);
            await _sync.RemoveAll(_plugin.Configuration.FirstStartedUtc, cancellationToken).ConfigureAwait(false);
            _plugin.Flush();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _rewatch?.Dispose();
        StopWatching();
    }

    private void OnUninstalling(object? sender, EventArgs e)
    {
        _uninstalled = true;
        try
        {
            _sync.RemoveAll(_plugin.Configuration.FirstStartedUtc, CancellationToken.None).GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogError("Archive Folders: removing archive items during uninstall failed ({Error})", LogSafety.Redact(ex));
        }

        try
        {
            _listener.StopAsync(CancellationToken.None).GetAwaiter().GetResult();
            PluginDisk.DeleteNfoTemp(_paths.TempDirectory);
            PluginDisk.DeleteArtwork(_paths.InternalMetadataPath);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogError("Archive Folders: cleaning up during uninstall failed ({Error})", LogSafety.Redact(ex));
        }
    }

    /// <summary>
    /// Removes what an earlier run may have left: NFO temp folders (a crash between copy and
    /// delete) and, when "Use artwork found inside archives" is off, the copied artwork.
    /// </summary>
    private void CleanUpDisk()
    {
        try
        {
            var removed = PluginDisk.DeleteNfoTemp(_paths.TempDirectory);
            if (removed > 0)
            {
                _logger.LogInformation("Archive Folders: removed {Count} leftover NFO temp folders", removed);
            }

            if (!_plugin.Configuration.UseArchiveArtwork)
            {
                var freed = PluginDisk.DeleteArtwork(_paths.InternalMetadataPath);
                if (freed > 0)
                {
                    _logger.LogInformation("Archive Folders: artwork from archives is off; removed {Bytes} bytes of copied artwork (items drop it at their next refresh)", freed);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("Archive Folders: start-up clean-up failed ({Error})", LogSafety.Redact(ex));
        }
    }

    /// <summary>Once after an update from a version that wrote item paths another way: makes those items again.</summary>
    private void RenewOldItems()
    {
        if (_plugin.Configuration.PathFormat >= PluginConfiguration.CurrentPathFormat || Interlocked.Exchange(ref _renewing, 1) == 1)
        {
            return;
        }

        try
        {
            _plugin.Configuration.ScanNeeded |= _sync.RenewOldItems(CancellationToken.None).GetAwaiter().GetResult();
            _plugin.Configuration.PathFormat = PluginConfiguration.CurrentPathFormat;
            _plugin.SaveDone();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogWarning("Archive Folders: checking items of an older version failed; tried again shortly ({Error})", LogSafety.Redact(ex));
        }
        finally
        {
            Interlocked.Exchange(ref _renewing, 0);
        }
    }

    /// <summary>
    /// Archive items wait for a scan to make them again: asks for one, and again after ten minutes,
    /// since a scan can be cut off by a crash or cancelled while a drive is away.
    /// </summary>
    private void ScanIfNeeded()
    {
        if (_plugin.Configuration.ScanNeeded && DateTime.UtcNow - _scanAskedUtc > TimeSpan.FromMinutes(10)
            && _tasks.ScheduledTasks.All(t => t.ScheduledTask.Key != "RefreshLibrary" || t.State == TaskState.Idle))
        {
            _scanAskedUtc = DateTime.UtcNow;
            _logger.LogInformation("Archive Folders: a library scan was started; archive items are waiting for it");
            _libraryManager.QueueLibraryScan();
        }
    }

    private void Tick()
    {
        Watch();
        if (_plugin.Status is "Active")
        {
            RenewOldItems();
            ScanIfNeeded();
        }

        if (_plugin.Status is "Disabled" or "Deleted" && _listener.IsRunning)
        {
            _logger.LogInformation("Archive Folders: plugin is {Status}; stopping the loopback listener", _plugin.Status);
            _ = _listener.StopAsync(CancellationToken.None);
        }
    }

    private void OnItemAdded(object? sender, ItemChangeEventArgs e)
    {
        if (e.Item is CollectionFolder)
        {
            Watch();
            return;
        }

        var path = e.Item?.Path;
        if (!_archives.Paths.IsVirtual(path))
        {
            return;
        }

        if (ItemNames.Restore(e.Item!))
        {
            e.Item!.UpdateToRepositoryAsync(ItemUpdateType.MetadataImport, CancellationToken.None).GetAwaiter().GetResult();
        }

        if (_archives.Paths.IsVirtual(e.Item!.GetParent()?.Path))
        {
            return;
        }

        if (_archives.Paths.Parse(path!) is { } parsed)
        {
            _sync.Notice(parsed.ArchivePath);
        }
    }

    /// <summary>
    /// Keeps one watcher per monitored library location, adding watchers for libraries created
    /// while the server runs and dropping those of removed libraries.
    /// </summary>
    private void Watch()
    {
        try
        {
            var wanted = _libraryManager.GetVirtualFolders()
                .Where(f => f.LibraryOptions?.EnableRealtimeMonitor != false)
                .SelectMany(f => f.Locations ?? [])
                .Where(Directory.Exists)
                .ToHashSet(StringComparer.Ordinal);
            lock (_watchers)
            {
                foreach (var gone in _watchers.Keys.Where(k => !wanted.Contains(k)).ToList())
                {
                    _watchers[gone].Dispose();
                    _watchers.Remove(gone);
                }

                foreach (var location in wanted.Where(l => !_watchers.ContainsKey(l)))
                {
                    var watcher = new FileSystemWatcher(location)
                    {
                        IncludeSubdirectories = true,
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
                    };
                    watcher.Deleted += OnChanged;
                    watcher.Renamed += OnRenamed;
                    watcher.Changed += OnChanged;
                    watcher.Created += OnChanged;
                    watcher.EnableRaisingEvents = true;
                    _watchers[location] = watcher;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or PlatformNotSupportedException or InvalidOperationException)
        {
            _logger.LogWarning("Archive Folders: cannot watch library folders; archive changes are picked up at the next scan ({Error})", LogSafety.Redact(ex));
        }
    }

    private void OnChanged(object sender, FileSystemEventArgs e)
    {
        if (_archives.MightBeArchive(Path.GetFileName(e.FullPath)) || e.ChangeType == WatcherChangeTypes.Deleted)
        {
            var dir = Path.GetDirectoryName(e.FullPath);
            if (dir is not null)
            {
                _sync.NoticeDirectory(dir);
            }
        }
    }

    private void OnRenamed(object sender, RenamedEventArgs e)
    {
        foreach (var path in new[] { e.OldFullPath, e.FullPath })
        {
            var dir = Path.GetDirectoryName(path);
            if (dir is not null)
            {
                _sync.NoticeDirectory(dir);
            }
        }
    }

    private void StopWatching()
    {
        lock (_watchers)
        {
            foreach (var watcher in _watchers.Values)
            {
                watcher.EnableRaisingEvents = false;
                watcher.Dispose();
            }

            _watchers.Clear();
        }
    }
}
