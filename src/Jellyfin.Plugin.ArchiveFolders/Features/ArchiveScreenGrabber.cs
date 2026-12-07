using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.ArchiveFolders.Archives;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Drawing;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;
using MediaBrowser.Model.Net;

namespace Jellyfin.Plugin.ArchiveFolders.Features;

/// <summary>Screen grabs for videos inside archives (mirrors the built-in "Screen Grabber").</summary>
public sealed class ArchiveScreenGrabber : IDynamicImageProvider, IHasOrder
{
    private readonly ArchiveImages _images;

    /// <summary>Initializes a new instance of the <see cref="ArchiveScreenGrabber"/> class.</summary>
    /// <param name="images">Shared image work.</param>
    public ArchiveScreenGrabber(ArchiveImages images) => _images = images;

    /// <inheritdoc />
    public string Name => "Screen Grabber";

    /// <inheritdoc />
    public int Order => 100;

    /// <inheritdoc />
    public bool Supports(BaseItem item) => _images.IsArchiveItem(item) && item is Video video && !video.IsPlaceHolder && video.IsCompleteMedia;

    /// <inheritdoc />
    public IEnumerable<ImageType> GetSupportedImages(BaseItem item) => [ImageType.Primary];

    /// <inheritdoc />
    public Task<DynamicImageResponse> GetImage(BaseItem item, ImageType type, CancellationToken cancellationToken) => _images.ScreenGrab((Video)item, cancellationToken);
}
