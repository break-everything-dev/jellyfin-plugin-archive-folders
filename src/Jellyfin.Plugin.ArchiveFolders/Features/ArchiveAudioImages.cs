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

/// <summary>Cover art of audio inside archives (mirrors the built-in "Image Extractor").</summary>
public sealed class ArchiveAudioImages : IDynamicImageProvider
{
    private readonly ArchiveImages _images;

    /// <summary>Initializes a new instance of the <see cref="ArchiveAudioImages"/> class.</summary>
    /// <param name="images">Shared image work.</param>
    public ArchiveAudioImages(ArchiveImages images) => _images = images;

    /// <inheritdoc />
    public string Name => "Image Extractor";

    /// <inheritdoc />
    public bool Supports(BaseItem item) => _images.IsArchiveItem(item) && item is Audio;

    /// <inheritdoc />
    public IEnumerable<ImageType> GetSupportedImages(BaseItem item) => [ImageType.Primary];

    /// <inheritdoc />
    public Task<DynamicImageResponse> GetImage(BaseItem item, ImageType type, CancellationToken cancellationToken) => _images.AudioCover((Audio)item, cancellationToken);
}
