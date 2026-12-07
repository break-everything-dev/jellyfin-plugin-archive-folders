using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ArchiveFolders.Core.View;
using Jellyfin.Plugin.ArchiveFolders.Archives;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.ArchiveFolders.Full;

/// <summary>
/// Full mode (R7.3, ADR 0003): one read-only FUSE view over each library folder, mounted when the
/// plugin starts (before the server's start-up scan) and removed on shutdown and uninstall. Does
/// nothing in Basic mode. A mount that fails is reported as an error; the mode never changes by itself.
/// </summary>
public sealed class FullModeService : IHostedService, IDisposable
{
    private readonly ModeService _mode;
    private readonly ArchiveService _archives;
    private readonly Notices _notices;
    private readonly PluginContext _plugin;
    private readonly ILibraryManager _libraryManager;
    private readonly ILogger<FullModeService> _logger;
    private readonly List<FuseMount> _mounts = [];
    private readonly Lock _lock = new();

    /// <summary>Initializes a new instance of the <see cref="FullModeService"/> class.</summary>
    /// <param name="mode">Mode service.</param>
    /// <param name="archives">Archive service.</param>
    /// <param name="notices">Warnings shown on the settings page.</param>
    /// <param name="plugin">Plugin context.</param>
    /// <param name="libraryManager">Library manager.</param>
    /// <param name="logger">Logger.</param>
    public FullModeService(ModeService mode, ArchiveService archives, Notices notices, PluginContext plugin, ILibraryManager libraryManager, ILogger<FullModeService> logger)
    {
        _mode = mode;
        _archives = archives;
        _notices = notices;
        _plugin = plugin;
        _libraryManager = libraryManager;
        _logger = logger;
    }

    /// <summary>Gets the library folders that have a view now.</summary>
    public IReadOnlyList<string> Mounted
    {
        get
        {
            lock (_lock)
            {
                return [.. _mounts.Select(m => m.Folder)];
            }
        }
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (_mode.Mode != ModeService.Full || !OperatingSystem.IsLinux())
        {
            return Task.CompletedTask;
        }

        _plugin.Plugin.Uninstalling += (_, _) => UnmountAll();
        var folders = _libraryManager.GetVirtualFolders().SelectMany(f => f.Locations).Distinct(StringComparer.Ordinal).Where(Directory.Exists);
        foreach (var folder in folders)
        {
            var mount = new FuseMount(folder, root => new ArchiveView(root, _archives.NewFileSystem, _notices.Warn), _logger);
            if (mount.TryMount(out var error))
            {
                lock (_lock)
                {
                    _mounts.Add(mount);
                }

                _logger.LogInformation("Archive Folders: Full mode view mounted over {Folder}", folder);
            }
            else
            {
                mount.Dispose();
                _logger.LogError("Archive Folders: Full mode view over {Folder} could not be mounted: {Error}", folder, error);
                _notices.Warn($"Full mode: {folder} has no archive view: {error}");
            }
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken)
    {
        UnmountAll();
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public void Dispose() => UnmountAll();

    private void UnmountAll()
    {
        List<FuseMount> mounts;
        lock (_lock)
        {
            mounts = [.. _mounts];
            _mounts.Clear();
        }

        foreach (var mount in mounts)
        {
            mount.Dispose();
            _logger.LogInformation("Archive Folders: Full mode view over {Folder} removed", mount.Folder);
        }
    }
}
