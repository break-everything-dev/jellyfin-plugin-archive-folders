using System.Linq;
using System.Net.Mime;
using Jellyfin.Plugin.ArchiveFolders.Archives;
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
    private readonly ModeService _mode;
    private readonly Full.FullModeService _full;
    private readonly ArchiveService _archives;
    private readonly FeatureGuard _features;
    private readonly Notices _notices;
    private readonly Serving.LoopbackServer _listener;
    private readonly MediaBrowser.Controller.IServerApplicationPaths _paths;
    private readonly ImageWorkGate _images;
    private readonly RefreshActivity _refreshes;

    /// <summary>Initializes a new instance of the <see cref="StatusController"/> class.</summary>
    /// <param name="mode">Mode service.</param>
    /// <param name="archives">Archive service.</param>
    /// <param name="features">Feature guard.</param>
    /// <param name="notices">Warnings.</param>
    /// <param name="listener">Loopback listener.</param>
    /// <param name="paths">Server paths.</param>
    /// <param name="full">Full mode views.</param>
    /// <param name="images">Image work for archive items.</param>
    /// <param name="refreshes">The server's item refreshes.</param>
    public StatusController(ModeService mode, ArchiveService archives, FeatureGuard features, Notices notices, Serving.LoopbackServer listener, MediaBrowser.Controller.IServerApplicationPaths paths, Full.FullModeService full, ImageWorkGate images, RefreshActivity refreshes)
    {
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
        return new PluginStatus
        {
            Mode = _mode.Mode,
            Reason = _mode.Reason,
            Pending = _mode.Pending,
            Fuse = _mode.FuseState,
            Formats = registry.All.Select(f => new FormatStatus { Id = f.Id, Name = f.DisplayName, Unavailable = registry.UnavailableReason(f) }).ToArray(),
            Features = _features.States().Select(f => new FeatureStatus { Name = f.Name, State = f.State }).ToArray(),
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
        };
    }
}
