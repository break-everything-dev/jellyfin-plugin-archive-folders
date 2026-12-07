using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Emby.Naming.Common;
using Emby.Naming.ExternalFiles;
using Jellyfin.Plugin.ArchiveFolders.Archives;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Dlna;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Globalization;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.MediaInfo;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.ArchiveFolders.Features;

/// <summary>
/// Completes the server's probe of videos inside archives (runs right after it):
/// external subtitle and audio files next to the video (B5, mirrors MediaInfoResolver and
/// FFProbeVideoInfo.Fetch, which skip non-file items), and the first-frame details the server
/// asks ffprobe for only for local files (MediaEncoder.GetMediaInfoInternal: -show_frames).
/// </summary>
public sealed class MediaInfoProvider : ICustomMetadataProvider<Movie>, ICustomMetadataProvider<Episode>, ICustomMetadataProvider<MusicVideo>, ICustomMetadataProvider<Video>, IHasOrder
{
    private readonly ArchiveService _archives;
    private readonly FeatureGuard _guard;
    private readonly NamingOptions _namingOptions;
    private readonly ILocalizationManager _localization;
    private readonly IMediaEncoder _mediaEncoder;
    private readonly IMediaSourceManager _mediaSourceManager;
    private readonly IMediaStreamRepository _streams;
    private readonly IFileSystem _fileSystem;
    private readonly ILogger<MediaInfoProvider> _logger;

    /// <summary>Initializes a new instance of the <see cref="MediaInfoProvider"/> class.</summary>
    /// <param name="archives">Archive service.</param>
    /// <param name="guard">Feature guard.</param>
    /// <param name="namingOptions">Naming options.</param>
    /// <param name="localization">Localization manager.</param>
    /// <param name="mediaEncoder">Media encoder.</param>
    /// <param name="mediaSourceManager">Media source manager.</param>
    /// <param name="streams">Media stream repository.</param>
    /// <param name="fileSystem">File system.</param>
    /// <param name="logger">Logger.</param>
    public MediaInfoProvider(
        ArchiveService archives,
        FeatureGuard guard,
        NamingOptions namingOptions,
        ILocalizationManager localization,
        IMediaEncoder mediaEncoder,
        IMediaSourceManager mediaSourceManager,
        IMediaStreamRepository streams,
        IFileSystem fileSystem,
        ILogger<MediaInfoProvider> logger)
    {
        _archives = archives;
        _guard = guard;
        _namingOptions = namingOptions;
        _localization = localization;
        _mediaEncoder = mediaEncoder;
        _mediaSourceManager = mediaSourceManager;
        _streams = streams;
        _fileSystem = fileSystem;
        _logger = logger;
    }

    /// <inheritdoc />
    public string Name => "Archive Folders: media info";

    /// <inheritdoc />
    public int Order => 101;

    /// <inheritdoc />
    public Task<ItemUpdateType> FetchAsync(Movie item, MetadataRefreshOptions options, CancellationToken cancellationToken) => Fetch(item, options, cancellationToken);

    /// <inheritdoc />
    public Task<ItemUpdateType> FetchAsync(Episode item, MetadataRefreshOptions options, CancellationToken cancellationToken) => Fetch(item, options, cancellationToken);

    /// <inheritdoc />
    public Task<ItemUpdateType> FetchAsync(MusicVideo item, MetadataRefreshOptions options, CancellationToken cancellationToken) => Fetch(item, options, cancellationToken);

    /// <inheritdoc />
    public Task<ItemUpdateType> FetchAsync(Video item, MetadataRefreshOptions options, CancellationToken cancellationToken) => Fetch(item, options, cancellationToken);

    /// <summary>Gets the parent path of a plugin path.</summary>
    /// <param name="path">A plugin path.</param>
    /// <returns>The parent.</returns>
    internal static string ParentOf(string path) => path[..path.LastIndexOf('/')];

    private async Task<ItemUpdateType> Fetch(Video video, MetadataRefreshOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(video);
        if (!_archives.Paths.IsVirtual(video.Path) || !options.EnableRemoteContentProbe)
        {
            return ItemUpdateType.None;
        }

        var current = _mediaSourceManager.GetMediaStreams(video.Id).Where(s => !s.IsExternal).OrderBy(s => s.Index).ToList();
        if (current.Count == 0)
        {
            return ItemUpdateType.None;
        }

        // Internal streams keep their order; the server numbers them after the external ones.
        var internalStreams = current.Select(Clone).ToList();
        await _guard.RunAsync(FeatureGuard.ExternalStreams, () => FirstFrameDetails(video, internalStreams, cancellationToken), false).ConfigureAwait(false);

        var ds = new ArchiveDirectoryService(_archives, _fileSystem);
        var subtitles = await _guard.RunAsync(FeatureGuard.ExternalStreams, () => External(video, ds, DlnaProfileType.Subtitle, cancellationToken), (IReadOnlyList<MediaStream>)[]).ConfigureAwait(false);
        var audio = await _guard.RunAsync(FeatureGuard.ExternalStreams, () => External(video, ds, DlnaProfileType.Audio, cancellationToken), (IReadOnlyList<MediaStream>)[]).ConfigureAwait(false);

        // Same order as FFProbeVideoInfo.Fetch: external subtitles, external audio, then the file's own.
        var all = new List<MediaStream>(subtitles.Count + audio.Count + internalStreams.Count);
        all.AddRange(subtitles);
        all.AddRange(audio);
        all.AddRange(internalStreams);
        for (var i = 0; i < all.Count; i++)
        {
            all[i].Index = i;
        }

        video.SubtitleFiles = subtitles.Select(s => s.Path).Distinct().ToArray();
        video.AudioFiles = audio.Select(s => s.Path).Distinct().ToArray();
        video.DefaultVideoStreamIndex = all.FirstOrDefault(s => s.Type == MediaStreamType.Video)?.Index;
        video.HasSubtitles = all.Any(s => s.Type == MediaStreamType.Subtitle);
        _streams.SaveMediaStreams(video.Id, all, cancellationToken);
        return ItemUpdateType.MetadataImport;
    }

    private async Task<IReadOnlyList<MediaStream>> External(Video video, ArchiveDirectoryService ds, DlnaProfileType type, CancellationToken cancellationToken)
    {
        var parser = new ExternalPathParser(_namingOptions, _localization, type);
        var folder = ParentOf(video.Path);
        var prefix = Path.GetFileNameWithoutExtension(video.Path);
        var result = new List<MediaStream>();
        foreach (var file in ds.GetFilePaths(folder).Where(f => !string.Equals(f, video.Path, StringComparison.Ordinal)))
        {
            var name = Path.GetFileNameWithoutExtension(file);
            if (name.Length < prefix.Length
                || !name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                || (name.Length != prefix.Length && !_namingOptions.MediaFlagDelimiters.Contains(name[prefix.Length])))
            {
                continue;
            }

            var info = parser.ParseFile(file, name[prefix.Length..]);
            if (info is null || file.EndsWith(".strm", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            MediaBrowser.Model.MediaInfo.MediaInfo mediaInfo;
            try
            {
                mediaInfo = await _mediaEncoder.GetMediaInfo(
                    new MediaInfoRequest
                    {
                        MediaType = type,
                        MediaSource = new MediaSourceInfo { Path = file, Protocol = MediaProtocol.Http },
                    },
                    cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
            {
                // The server logs and skips a file it cannot probe; so do we.
                _logger.LogError(ex, "Error getting external streams from {Path}", file);
                continue;
            }

            var wanted = type == DlnaProfileType.Audio ? MediaStreamType.Audio : MediaStreamType.Subtitle;
            var matching = mediaInfo.MediaStreams.Where(s => s.Type == wanted).ToList();
            foreach (var stream in matching)
            {
                if (mediaInfo.MediaStreams.Count == 1)
                {
                    stream.IsDefault = info.IsDefault;
                    stream.IsForced = info.IsForced || stream.IsForced;
                    stream.IsHearingImpaired = info.IsHearingImpaired || stream.IsHearingImpaired;
                }

                stream.Path = file;
                stream.IsExternal = true;
                stream.Title = string.IsNullOrEmpty(stream.Title) ? (string.IsNullOrEmpty(info.Title) ? null : info.Title) : stream.Title;
                stream.Language = string.IsNullOrEmpty(stream.Language) ? (string.IsNullOrEmpty(info.Language) ? null : info.Language) : stream.Language;
                result.Add(stream);
            }
        }

        return result;
    }

    private async Task<bool> FirstFrameDetails(Video video, List<MediaStream> streams, CancellationToken cancellationToken)
    {
        if (streams.All(s => s.Type != MediaStreamType.Video))
        {
            return false;
        }

        var start = new ProcessStartInfo
        {
            FileName = _mediaEncoder.ProbePath,
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var arg in new[] { "-v", "warning", "-print_format", "json", "-show_streams", "-show_frames", "-only_first_vframe", "-i", video.Path })
        {
            start.ArgumentList.Add(arg);
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException("ffprobe did not start");
        var stderr = process.StandardError.ReadToEndAsync(cancellationToken);
        var json = await process.StandardOutput.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        await stderr.ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);
        var refs = new Dictionary<int, int>();
        if (doc.RootElement.TryGetProperty("streams", out var list))
        {
            foreach (var s in list.EnumerateArray())
            {
                if (s.TryGetProperty("index", out var index) && s.TryGetProperty("refs", out var r) && r.GetInt32() > 0)
                {
                    refs[index.GetInt32()] = r.GetInt32();
                }
            }
        }

        var hdr10Plus = new HashSet<int>();
        if (doc.RootElement.TryGetProperty("frames", out var frames))
        {
            foreach (var f in frames.EnumerateArray())
            {
                if (f.TryGetProperty("stream_index", out var si) && f.TryGetProperty("side_data_list", out var sd)
                    && sd.EnumerateArray().Any(d => d.TryGetProperty("side_data_type", out var t) && string.Equals(t.GetString(), "HDR Dynamic Metadata SMPTE2094-40 (HDR10+)", StringComparison.OrdinalIgnoreCase)))
                {
                    hdr10Plus.Add(si.GetInt32());
                }
            }
        }

        // Internal streams are numbered as in the file (the probe's own order) before re-indexing.
        for (var i = 0; i < streams.Count; i++)
        {
            var stream = streams[i];
            if (stream.Type != MediaStreamType.Video)
            {
                continue;
            }

            if (refs.TryGetValue(i, out var count))
            {
                stream.RefFrames = count;
            }

            if (hdr10Plus.Contains(i))
            {
                stream.Hdr10PlusPresentFlag = true;
            }
        }

        _logger.LogDebug("Archive Folders: first-frame details for {Name}: refs {Refs}", video.Name, string.Join(',', refs.Select(r => r.Key.ToString(CultureInfo.InvariantCulture) + "=" + r.Value.ToString(CultureInfo.InvariantCulture))));
        return true;
    }

    private static MediaStream Clone(MediaStream s)
    {
        var json = JsonSerializer.Serialize(s);
        return JsonSerializer.Deserialize<MediaStream>(json)!;
    }
}
