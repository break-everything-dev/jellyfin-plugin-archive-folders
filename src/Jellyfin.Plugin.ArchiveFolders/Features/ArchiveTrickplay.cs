// Parts of this file are adapted from Jellyfin 12.4, copyright Jellyfin Contributors (see NOTICE):
// Jellyfin.Server.Implementations/Trickplay/TrickplayManager.cs.
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.ArchiveFolders.Archives;
using MediaBrowser.Common;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Trickplay;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.ArchiveFolders.Features;

/// <summary>
/// Trickplay for videos inside archives. Mirrors TrickplayManager.RefreshTrickplayDataAsync (12.4),
/// which stops at <c>File.Exists(mediaSource.Path)</c> for anything that is not a local file, using
/// only the public encoder and trickplay-manager calls. Tiles always go to the server's metadata
/// folder: nothing is ever written into an archive (R2.1), so "save trickplay with media" cannot apply.
/// </summary>
public sealed class ArchiveTrickplay
{
    private readonly ArchiveService _archives;
    private readonly FeatureGuard _guard;
    private readonly ITrickplayManager _trickplay;
    private readonly IMediaEncoder _encoder;
    private readonly EncodingHelper _encodingHelper;
    private readonly IServerConfigurationManager _config;
    private readonly ILibraryManager _libraryManager;
    private readonly IFileSystem _fileSystem;
    private readonly ILogger<ArchiveTrickplay> _logger;
    private readonly ImageWorkGate _gate;

    /// <summary>Initializes a new instance of the <see cref="ArchiveTrickplay"/> class.</summary>
    /// <param name="archives">Archive service.</param>
    /// <param name="guard">Feature guard.</param>
    /// <param name="trickplay">The server's trickplay manager.</param>
    /// <param name="encoder">Media encoder.</param>
    /// <param name="encodingHelper">Encoding helper.</param>
    /// <param name="config">Server configuration.</param>
    /// <param name="libraryManager">Library manager.</param>
    /// <param name="fileSystem">File system.</param>
    /// <param name="gate">One item's image work at a time.</param>
    /// <param name="logger">Logger.</param>
    public ArchiveTrickplay(
        ArchiveService archives,
        FeatureGuard guard,
        ITrickplayManager trickplay,
        IMediaEncoder encoder,
        EncodingHelper encodingHelper,
        IServerConfigurationManager config,
        ILibraryManager libraryManager,
        IFileSystem fileSystem,
        ImageWorkGate gate,
        ILogger<ArchiveTrickplay> logger)
    {
        _gate = gate;
        _archives = archives;
        _guard = guard;
        _trickplay = trickplay;
        _encoder = encoder;
        _encodingHelper = encodingHelper;
        _config = config;
        _libraryManager = libraryManager;
        _fileSystem = fileSystem;
        _logger = logger;
    }

    /// <summary>Refreshes trickplay for a video inside an archive, as the server does for a file.</summary>
    /// <param name="video">The video.</param>
    /// <param name="replace">Whether to regenerate existing tiles.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task.</returns>
    public Task Refresh(Video video, bool replace, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(video);
        if (!_archives.Paths.IsVirtual(video.Path))
        {
            return Task.CompletedTask;
        }

        return _guard.RunAsync(
            FeatureGuard.Trickplay,
            () => _gate.RunAsync(
                async () =>
                {
                    await RefreshInternal(video, replace, cancellationToken).ConfigureAwait(false);
                    return true;
                },
                cancellationToken),
            false);
    }

    private static bool CanGenerate(Video video, int interval)
        => video.VideoType is not (VideoType.Iso or VideoType.Dvd or VideoType.BluRay)
            && !video.IsPlaceHolder
            && !video.IsShortcut
            && video.IsCompleteMedia
            && video.RunTimeTicks.HasValue
            && video.RunTimeTicks.Value >= TimeSpan.FromMilliseconds(interval).Ticks
            && video.GetMediaStreams().Count > 0;

    private async Task RefreshInternal(Video video, bool replace, CancellationToken cancellationToken)
    {
        // Work waits its turn; an item removed meanwhile (a library switched to Full mode, an
        // archive deleted) gets none.
        if (_libraryManager.GetItemById(video.Id) is null)
        {
            return;
        }

        var options = _config.Configuration.TrickplayOptions;
        var libraryOptions = _libraryManager.GetLibraryOptions(video);
        if (libraryOptions is null || !CanGenerate(video, options.Interval))
        {
            return;
        }

        if (!libraryOptions.EnableTrickplayImageExtraction || replace)
        {
            var dir = _trickplay.GetTrickplayDirectory(video, options.TileWidth, options.TileHeight, 0, false);
            var root = Path.GetDirectoryName(dir);
            if (root is not null && Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }

            await _trickplay.DeleteTrickplayDataAsync(video.Id, cancellationToken).ConfigureAwait(false);
            if (!replace)
            {
                return;
            }
        }

        var interval = Math.Max(1000, options.Interval);
        var existing = await _trickplay.GetTrickplayResolutions(video.Id).ConfigureAwait(false);
        foreach (var width in options.WidthResolutions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Generate(video, width, interval, existing.Keys.ToHashSet(), replace, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Runs the encoder. ffmpeg failing on one file (damaged, unreadable) is about that file, not
    /// about the feature: the item gets no trickplay and a warning, as with the server's own
    /// trickplay task, and the feature stays on for every other item.
    /// </summary>
    private async Task<string?> ExtractOrNull(Video video, Func<Task<string>> extract)
    {
        try
        {
            return await extract().ConfigureAwait(false);
        }
        catch (FfmpegException ex)
        {
            _logger.LogWarning("Archive Folders: no trickplay for {Name}: {Error}", video.Name, LogSafety.Redact(ex.Message));
            return null;
        }
    }

    private async Task Generate(Video video, int width, int interval, System.Collections.Generic.HashSet<int> existing, bool replace, CancellationToken cancellationToken)
    {
        var options = _config.Configuration.TrickplayOptions;
        var source = video.GetMediaSources(false).FirstOrDefault(s => Guid.Parse(s.Id).Equals(video.Id));
        if (source?.VideoStream is null)
        {
            return;
        }

        var actualWidth = 2 * (width / 2);
        if (source.VideoStream.Width is int w && w < width)
        {
            actualWidth = 2 * (w / 2);
        }

        if (!replace && existing.Contains(actualWidth))
        {
            return;
        }

        var outputDir = _trickplay.GetTrickplayDirectory(video, options.TileWidth, options.TileHeight, actualWidth, false);
        string? temp = null;
        try
        {
            _logger.LogInformation("Archive Folders: creating trickplay files at {Width} width for {Name}", actualWidth, video.Name);
            temp = await ExtractOrNull(video, () => _encoder.ExtractVideoImagesOnIntervalAccelerated(
                source.Path,
                source.Container,
                source,
                source.VideoStream,
                actualWidth,
                TimeSpan.FromMilliseconds(interval),
                options.EnableHwAcceleration,
                options.EnableHwEncoding,
                options.ProcessThreads,
                options.Qscale,
                options.ProcessPriority,
                options.EnableKeyFrameOnlyExtraction,
                _encodingHelper,
                cancellationToken)).ConfigureAwait(false);
            if (temp is null)
            {
                return;
            }

            if (string.IsNullOrEmpty(temp) || !Directory.Exists(temp))
            {
                throw new InvalidOperationException("The media encoder returned no image directory.");
            }

            var images = _fileSystem.GetFiles(temp, [".jpg"], false, false).Select(i => i.FullName).Order(StringComparer.Ordinal).ToList();
            var info = _trickplay.CreateTiles(images, actualWidth, options, outputDir);
            info.ItemId = video.Id;
            await _trickplay.SaveTrickplayInfo(info).ConfigureAwait(false);
        }
        catch (Exception) when (Directory.Exists(outputDir) && DeleteQuietly(outputDir))
        {
            throw;
        }
        finally
        {
            if (temp is not null && Directory.Exists(temp))
            {
                Directory.Delete(temp, true);
            }
        }
    }

    private static bool DeleteQuietly(string dir)
    {
        try
        {
            Directory.Delete(dir, true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        return false;
    }
}
