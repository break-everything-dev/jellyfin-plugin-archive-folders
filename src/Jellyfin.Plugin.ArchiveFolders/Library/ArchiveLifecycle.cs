using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.ArchiveFolders.Archives;
using MediaBrowser.Controller.Library;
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
    private readonly ModeService _mode;
    private readonly ArchiveService _archives;
    private readonly ArchiveSync _sync;
    private readonly ILibraryManager _libraryManager;
    private readonly ILogger<ArchiveLifecycle> _logger;
    private readonly List<FileSystemWatcher> _watchers = [];

    /// <summary>Initializes a new instance of the <see cref="ArchiveLifecycle"/> class.</summary>
    /// <param name="plugin">Plugin access.</param>
    /// <param name="mode">Mode service.</param>
    /// <param name="archives">Archive service.</param>
    /// <param name="sync">Synchroniser.</param>
    /// <param name="libraryManager">Library manager.</param>
    /// <param name="logger">Logger.</param>
    public ArchiveLifecycle(PluginContext plugin, ModeService mode, ArchiveService archives, ArchiveSync sync, ILibraryManager libraryManager, ILogger<ArchiveLifecycle> logger)
    {
        _plugin = plugin;
        _mode = mode;
        _archives = archives;
        _sync = sync;
        _libraryManager = libraryManager;
        _logger = logger;
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _plugin.Plugin.Uninstalling += OnUninstalling;
        if (!_mode.IsBasic)
        {
            return Task.CompletedTask;
        }

        _libraryManager.ItemAdded += OnItemAdded;
        try
        {
            Watch();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or PlatformNotSupportedException)
        {
            _logger.LogWarning(ex, "Archive Folders: cannot watch library folders; archive changes are picked up at the next scan");
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _libraryManager.ItemAdded -= OnItemAdded;
        StopWatching();

        // Disabled or marked for deletion from the Dashboard: the plugin will not load after this
        // restart, so its items must go now (R5.2; the server never removes them itself, B3).
        var status = _plugin.Status;
        if (_mode.IsBasic && status is "Disabled" or "Deleted" or "NotSupported" or "Malfunctioned" or "Missing")
        {
            _logger.LogInformation("Archive Folders: plugin status is {Status}; removing archive items before shutdown", status);
            await _sync.RemoveAll(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        StopWatching();
    }

    private void OnUninstalling(object? sender, EventArgs e)
    {
        try
        {
            _sync.RemoveAll(CancellationToken.None).GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogError(ex, "Archive Folders: removing archive items during uninstall failed");
        }
    }

    private void OnItemAdded(object? sender, ItemChangeEventArgs e)
    {
        var path = e.Item?.Path;
        if (!_archives.Paths.IsVirtual(path) || _archives.Paths.IsVirtual(e.Item!.GetParent()?.Path))
        {
            return;
        }

        if (_archives.Paths.Parse(path!) is { } parsed)
        {
            _sync.Notice(parsed.ArchivePath);
        }
    }

    private void Watch()
    {
        foreach (var folder in _libraryManager.GetVirtualFolders())
        {
            if (folder.LibraryOptions?.EnableRealtimeMonitor == false)
            {
                continue;
            }

            foreach (var location in folder.Locations ?? [])
            {
                if (!Directory.Exists(location))
                {
                    continue;
                }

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
                _watchers.Add(watcher);
            }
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
        foreach (var watcher in _watchers)
        {
            watcher.EnableRaisingEvents = false;
            watcher.Dispose();
        }

        _watchers.Clear();
    }
}
