// Parts of this file are adapted from Jellyfin 12.4, copyright Jellyfin Contributors (see NOTICE):
// MediaBrowser.Providers/MediaInfo/EmbeddedImageProvider.cs, VideoImageProvider.cs and AudioImageProvider.cs.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.ArchiveFolders.Archives;
using MediaBrowser.Common;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Drawing;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;
using MediaBrowser.Model.Net;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.ArchiveFolders.Features;

/// <summary>
/// Shared work of the image providers for items inside archives (B5). Each provider carries the
/// name of the built-in provider it mirrors, so the library's image fetcher settings switch it on
/// and off exactly as they do the built-in one. Extracted images are handed to the server as a
/// stream; the server stores them like any fetched image (nothing is written by the plugin).
/// </summary>
public sealed class ArchiveImages
{
    private static readonly string[] PrimaryNames = ["poster", "folder", "cover", "default"];
    private static readonly string[] BackdropNames = ["backdrop", "fanart", "background", "art"];
    private static readonly string[] LogoNames = ["logo"];

    private readonly ArchiveService _archives;
    private readonly FeatureGuard _guard;
    private readonly IMediaEncoder _mediaEncoder;
    private readonly IMediaSourceManager _mediaSourceManager;
    private readonly ImageWorkGate _gate;
    private readonly ILogger<ArchiveImages> _logger;

    /// <summary>Initializes a new instance of the <see cref="ArchiveImages"/> class.</summary>
    /// <param name="archives">Archive service.</param>
    /// <param name="guard">Feature guard.</param>
    /// <param name="mediaEncoder">Media encoder.</param>
    /// <param name="mediaSourceManager">Media source manager.</param>
    /// <param name="gate">One item's image work at a time.</param>
    /// <param name="logger">Logger.</param>
    public ArchiveImages(ArchiveService archives, FeatureGuard guard, IMediaEncoder mediaEncoder, IMediaSourceManager mediaSourceManager, ImageWorkGate gate, ILogger<ArchiveImages> logger)
    {
        _logger = logger;
        _gate = gate;
        _archives = archives;
        _guard = guard;
        _mediaEncoder = mediaEncoder;
        _mediaSourceManager = mediaSourceManager;
    }

    /// <summary>Gets whether an item comes from an archive.</summary>
    /// <param name="item">The item.</param>
    /// <returns>True for archive items.</returns>
    public bool IsArchiveItem(BaseItem item) => item is not null && _archives.Paths.IsVirtual(item.Path);

    /// <summary>Screen grab at 10% of the runtime (mirrors VideoImageProvider).</summary>
    /// <param name="video">The video.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The image.</returns>
    public async Task<DynamicImageResponse> ScreenGrab(Video video, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(video);
        if (!_guard.IsOn(FeatureGuard.Images))
        {
            _logger.LogInformation("Archive Folders: no screen grab for {Name}: the feature {Feature} is off", video.Name, FeatureGuard.Images);
            return NoImage();
        }

        try
        {
            return await _guard.RunAsync(FeatureGuard.Images, () => _gate.RunAsync(() => ScreenGrabCore(video, cancellationToken), cancellationToken), NoImage()).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("Archive Folders: screen grab for {Name} cancelled by the server", video.Name);
            throw;
        }
    }

    /// <summary>Embedded image or attachment (mirrors EmbeddedImageProvider).</summary>
    /// <param name="video">The video.</param>
    /// <param name="type">Image type.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The image.</returns>
    public Task<DynamicImageResponse> Embedded(Video video, ImageType type, CancellationToken cancellationToken)
        => _guard.RunAsync(FeatureGuard.Images, () => _gate.RunAsync(() => EmbeddedCore(video, type, cancellationToken), cancellationToken), NoImage());

    /// <summary>Cover art of an audio file (mirrors AudioImageProvider).</summary>
    /// <param name="audio">The audio item.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The image.</returns>
    public Task<DynamicImageResponse> AudioCover(Audio audio, CancellationToken cancellationToken)
        => _guard.RunAsync(FeatureGuard.Images, () => _gate.RunAsync(() => AudioCoverCore(audio, cancellationToken), cancellationToken), NoImage());

    private static DynamicImageResponse NoImage() => new() { HasImage = false };

    private static MediaStream? FirstOrNull(IReadOnlyList<MediaStream> list) => list.Count > 0 ? list[0] : null;

    private static MediaSourceInfo Source(Video video) => new()
    {
        VideoType = video.VideoType,
        IsoType = video.IsoType,
        Protocol = MediaProtocol.Http,
    };

    /// <summary>
    /// Runs one ffmpeg extraction. ffmpeg failing on a file (not a video, damaged, no frame at the
    /// offset) is about that file, not about the feature: the item gets no image and a warning, as
    /// the server's own image providers do, and the feature stays on for every other item.
    /// </summary>
    private async Task<DynamicImageResponse> Extract(BaseItem item, Func<Task<string>> extract, ImageFormat format)
    {
        string path;
        try
        {
            path = await extract().ConfigureAwait(false);
        }
        catch (FfmpegException ex)
        {
            _logger.LogWarning("Archive Folders: no image for {Name}: {Error}", item.Name, LogSafety.Redact(ex.Message));
            return NoImage();
        }

        return await FromTempFile(path, format).ConfigureAwait(false);
    }

    private static async Task<DynamicImageResponse> FromTempFile(string path, ImageFormat format)
    {
        // The encoder writes into the server's own temp folder; take the bytes and remove it.
        var bytes = await File.ReadAllBytesAsync(path).ConfigureAwait(false);
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // The server's temp cleanup removes it later.
        }

        return new DynamicImageResponse { HasImage = true, Format = format, Stream = new MemoryStream(bytes), Protocol = MediaProtocol.File };
    }

    private async Task<DynamicImageResponse> ScreenGrabCore(Video video, CancellationToken cancellationToken)
    {
        if (video.IsPlaceHolder || video.VideoType == VideoType.Dvd || !video.DefaultVideoStreamIndex.HasValue)
        {
            _logger.LogInformation("Archive Folders: no screen grab for {Name}: no default video stream known yet", video.Name);
            return NoImage();
        }

        var offset = video.RunTimeTicks > 0 ? TimeSpan.FromTicks(video.RunTimeTicks.Value / 10) : TimeSpan.FromSeconds(10);
        var query = new MediaStreamQuery { ItemId = video.Id, Index = video.DefaultVideoStreamIndex };
        var stream = FirstOrNull(_mediaSourceManager.GetMediaStreams(query));
        if (stream is null)
        {
            query.Type = MediaStreamType.Video;
            query.Index = null;
            stream = FirstOrNull(_mediaSourceManager.GetMediaStreams(query));
        }

        if (stream is null)
        {
            _logger.LogInformation("Archive Folders: no screen grab for {Name}: no video stream in the server's media info", video.Name);
            return NoImage();
        }

        return await Extract(video, () => _mediaEncoder.ExtractVideoImage(video.Path, video.Container, Source(video), stream, video.Video3DFormat, offset, cancellationToken), ImageFormat.Jpg).ConfigureAwait(false);
    }

    private async Task<DynamicImageResponse> EmbeddedCore(Video video, ImageType type, CancellationToken cancellationToken)
    {
        if (video.IsPlaceHolder || video.VideoType == VideoType.Dvd)
        {
            return NoImage();
        }

        var names = type switch
        {
            ImageType.Primary => PrimaryNames,
            ImageType.Backdrop => BackdropNames,
            ImageType.Logo => LogoNames,
            _ => [],
        };
        if (names.Length == 0)
        {
            return NoImage();
        }

        var attachment = _mediaSourceManager.GetMediaAttachments(video.Id)
            .FirstOrDefault(a => !string.IsNullOrEmpty(a.FileName) && names.Any(n => a.FileName.Contains(n, StringComparison.OrdinalIgnoreCase)));
        if (attachment is not null)
        {
            var extension = string.IsNullOrEmpty(attachment.MimeType) ? Path.GetExtension(attachment.FileName) : MimeTypes.ToExtension(attachment.MimeType);
            var attachmentFormat = extension switch
            {
                ".bmp" => ImageFormat.Bmp,
                ".gif" => ImageFormat.Gif,
                ".png" => ImageFormat.Png,
                ".webp" => ImageFormat.Webp,
                _ => ImageFormat.Jpg,
            };
            return await Extract(video, () => _mediaEncoder.ExtractVideoImage(video.Path, video.Container, Source(video), null, attachment.Index, attachmentFormat, cancellationToken), attachmentFormat).ConfigureAwait(false);
        }

        var imageStreams = _mediaSourceManager.GetMediaStreams(new MediaStreamQuery { ItemId = video.Id, Type = MediaStreamType.EmbeddedImage });
        if (imageStreams.Count == 0)
        {
            return NoImage();
        }

        var imageStream = imageStreams.FirstOrDefault(s => !string.IsNullOrEmpty(s.Comment) && names.Any(n => s.Comment.Contains(n, StringComparison.OrdinalIgnoreCase)));
        if (imageStream is null)
        {
            if (type != ImageType.Primary)
            {
                return NoImage();
            }

            imageStream = imageStreams[0];
        }

        var format = imageStream.Codec switch
        {
            "bmp" => ImageFormat.Bmp,
            "gif" => ImageFormat.Gif,
            "mjpeg" => ImageFormat.Jpg,
            "png" => ImageFormat.Png,
            "webp" => ImageFormat.Webp,
            _ => ImageFormat.Jpg,
        };
        return await Extract(video, () => _mediaEncoder.ExtractVideoImage(video.Path, video.Container, Source(video), imageStream, imageStream.Index, format, cancellationToken), format).ConfigureAwait(false);
    }

    private async Task<DynamicImageResponse> AudioCoverCore(Audio audio, CancellationToken cancellationToken)
    {
        var imageStreams = _mediaSourceManager.GetMediaStreams(new MediaStreamQuery { ItemId = audio.Id, Type = MediaStreamType.EmbeddedImage });
        if (imageStreams.Count == 0)
        {
            return NoImage();
        }

        var imageStream = imageStreams.FirstOrDefault(i => (i.Comment ?? string.Empty).Contains("front", StringComparison.OrdinalIgnoreCase))
            ?? imageStreams.FirstOrDefault(i => (i.Comment ?? string.Empty).Contains("cover", StringComparison.OrdinalIgnoreCase))
            ?? imageStreams[0];
        return await Extract(audio, () => _mediaEncoder.ExtractAudioImage(audio.Path, imageStream.Index, cancellationToken), ImageFormat.Jpg).ConfigureAwait(false);
    }
}
