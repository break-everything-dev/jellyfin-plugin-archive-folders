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

/// <summary>Embedded images of videos inside archives (mirrors the built-in "Embedded Image Extractor").</summary>
public sealed class ArchiveEmbeddedImages : IDynamicImageProvider, IHasOrder
{
    private readonly ArchiveImages _images;

    /// <summary>Initializes a new instance of the <see cref="ArchiveEmbeddedImages"/> class.</summary>
    /// <param name="images">Shared image work.</param>
    public ArchiveEmbeddedImages(ArchiveImages images) => _images = images;

    /// <inheritdoc />
    public string Name => "Embedded Image Extractor";

    /// <inheritdoc />
    public int Order => 99;

    /// <inheritdoc />
    public bool Supports(BaseItem item) => _images.IsArchiveItem(item) && item is Video video && !video.IsPlaceHolder && video.IsCompleteMedia;

    /// <inheritdoc />
    public IEnumerable<ImageType> GetSupportedImages(BaseItem item)
        => item is Episode ? [ImageType.Primary] : item is Video ? [ImageType.Primary, ImageType.Backdrop, ImageType.Logo] : [];

    /// <inheritdoc />
    public Task<DynamicImageResponse> GetImage(BaseItem item, ImageType type, CancellationToken cancellationToken) => _images.Embedded((Video)item, type, cancellationToken);
}
