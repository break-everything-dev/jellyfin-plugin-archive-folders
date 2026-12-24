using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Mime;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.ArchiveFolders.Archives;
using Jellyfin.Plugin.ArchiveFolders.Configuration;
using Jellyfin.Plugin.ArchiveFolders.Features;
using MediaBrowser.Common.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.ArchiveFolders.Api;

/// <summary>State for the settings page: mode and reason, formats, features, recent warnings.</summary>
[ApiController]
[Authorize(Policy = Policies.RequiresElevation)]
[Route("ArchiveFolders")]
[Produces(MediaTypeNames.Application.Json)]
public class StatusController : ControllerBase
{
    private readonly PluginContext _plugin;
    private readonly ModeService _mode;
    private readonly Full.FullModeService _full;
    private readonly ArchiveService _archives;
    private readonly FeatureGuard _features;
    private readonly Notices _notices;
    private readonly Serving.LoopbackServer _listener;
    private readonly MediaBrowser.Controller.IServerApplicationPaths _paths;
    private readonly ImageWorkGate _images;
    private readonly RefreshActivity _refreshes;
    private readonly MediaBrowser.Controller.Library.ILibraryManager _libraryManager;

    /// <summary>Initializes a new instance of the <see cref="StatusController"/> class.</summary>
    /// <param name="plugin">Plugin access.</param>
    /// <param name="mode">Mode service.</param>
    /// <param name="archives">Archive service.</param>
    /// <param name="features">Feature guard.</param>
    /// <param name="notices">Warnings.</param>
    /// <param name="listener">Loopback listener.</param>
    /// <param name="paths">Server paths.</param>
    /// <param name="full">Full mode views.</param>
    /// <param name="images">Image work for archive items.</param>
    /// <param name="refreshes">The server's item refreshes.</param>
    /// <param name="libraryManager">Library manager.</param>
    public StatusController(PluginContext plugin, ModeService mode, ArchiveService archives, FeatureGuard features, Notices notices, Serving.LoopbackServer listener, MediaBrowser.Controller.IServerApplicationPaths paths, Full.FullModeService full, ImageWorkGate images, RefreshActivity refreshes, MediaBrowser.Controller.Library.ILibraryManager libraryManager)
    {
        _plugin = plugin;
        _libraryManager = libraryManager;
        _refreshes = refreshes;
        _images = images;
        _full = full;
        _listener = listener;
        _paths = paths;
        _mode = mode;
        _archives = archives;
        _features = features;
        _notices = notices;
    }

    /// <summary>Gets the plugin's state.</summary>
    /// <returns>The state.</returns>
    [HttpGet("Status")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<PluginStatus> GetStatus()
    {
        var registry = _archives.Registry;
        var disabledFormats = new HashSet<string>(_plugin.Configuration.DisabledFormats ?? [], StringComparer.OrdinalIgnoreCase);
        return new PluginStatus
        {
            Mode = _mode.Mode,
            Reason = _mode.Reason,
            Pending = _mode.Pending,
            Fuse = _mode.FuseState,
            Formats = registry.All.Select(f => new FormatStatus
            {
                Id = f.Id,
                Name = f.DisplayName,
                Suffixes = [.. f.Suffixes],
                Disabled = disabledFormats.Contains(f.Id),
                Unavailable = registry.UnavailableReason(f),
            }).ToArray(),
            Features = [.. _features.States()],
            Warnings = _notices.Recent().ToArray(),
            MemoryCapBytes = _archives.Budget.CapBytes,
            MemoryUsedBytes = _archives.Budget.UsedBytes,
            MemoryPeakBytes = _archives.Budget.PeakBytes,
            OpenArchives = _archives.OpenCount,
            ListenerError = _listener.Error,
            ListenerPort = _listener.Port,
            ArtworkBytes = PluginDisk.ArtworkBytes(_paths.InternalMetadataPath),
            ImageWorkPending = _images.Pending,
            ServerRefreshes = _refreshes.Queued + _refreshes.Running,
            Views = [.. _full.States()],
            Libraries = [.. _libraryManager.GetVirtualFolders().Select(l => new LibraryModeStatus
            {
                Name = l.Name,
                Full = (l.Locations ?? []).Length > 0 && (l.Locations ?? []).All(_mode.IsFullLocation),
                Locations = l.Locations ?? [],
                InPlace = (l.Locations ?? []).Any(x => _mode.IsFullLocation(x) && !_mode.IsView(x)),
            })],
            FullAvailable = _mode.FullAvailable,
            FullProblem = _mode.FullProblem,
            ViewsRoot = _mode.ViewsRoot,
            Switching = _full.Switching,
            LastSwitch = _full.LastSwitch,
            CrashGuard = _full.GuardAlive,
        };
    }

    /// <summary>
    /// Turns Full mode on or off for libraries (R7.1, R7.2): the items of those libraries are
    /// re-created once; watch state, favourites, positions, playlists and collections are carried.
    /// Runs in the background; the status shows progress and the outcome.
    /// </summary>
    /// <param name="request">Which libraries, and how.</param>
    /// <returns>Accepted, or why not.</returns>
    [HttpPost("FullMode")]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public ActionResult SetFullMode([FromBody] FullModeRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Full && _mode.FullProblem is { } problem)
        {
            return BadRequest("Full mode cannot be turned on: " + problem);
        }

        if (_full.Switching.Length > 0)
        {
            return Conflict("A switch is running: " + _full.Switching);
        }

        var names = request.Libraries.Length > 0 ? request.Libraries : [.. _libraryManager.GetVirtualFolders().Select(l => l.Name)];
        _ = Task.Run(() => _full.SetFullMode(names, request.Full, request.InPlace, CancellationToken.None));
        return Accepted();
    }

    /// <summary>
    /// Checks settings without saving them. Saving (the server's own plugin configuration endpoint)
    /// refuses settings with a problem, but answers without the reason; this gives the reasons.
    /// </summary>
    /// <param name="settings">The settings to check.</param>
    /// <returns>One sentence per problem; empty when they can be saved.</returns>
    [HttpPost("CheckSettings")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<IReadOnlyList<string>> CheckSettings([FromBody] PluginConfiguration settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return Ok(_mode.SettingsProblems(settings));
    }

    /// <summary>
    /// Replaces the secret token of the loopback listener (Basic mode). The old one stops working at
    /// once, also for what is playing; a library scan, started here, makes the archive items again at
    /// the new address, with their watch state, favourites, positions and playlist entries.
    /// </summary>
    /// <returns>No content.</returns>
    [HttpPost("Token")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult> ReplaceToken()
    {
        if (_full.Switching.Length > 0)
        {
            return Conflict("A switch is running: " + _full.Switching);
        }

        await _listener.ReplaceToken().ConfigureAwait(false);
        return NoContent();
    }
}
