using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.ArchiveFolders.Archives;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.IO;

namespace Jellyfin.Plugin.ArchiveFolders.Features;

/// <summary>
/// A full refresh started from the dashboard or the API re-reads a real file (media info, tags,
/// streams), but the server probes non-file items only when <see cref="MetadataRefreshOptions.EnableRemoteContentProbe"/>
/// is set, which those refreshes never set. For archive items such a refresh is followed by the
/// same refresh with probing on, queued through the public provider manager, so the result
/// equals a real file's. The options object is never changed: the server shares it between
/// items refreshed in parallel, some of which may be genuinely remote.
/// </summary>
public sealed class ArchiveProbeRefresh : ICustomMetadataProvider<Movie>, ICustomMetadataProvider<Episode>, ICustomMetadataProvider<MusicVideo>, ICustomMetadataProvider<Video>, ICustomMetadataProvider<Audio>, ICustomMetadataProvider<AudioBook>, IHasOrder
{
    private readonly ArchiveService _archives;
    private readonly IFileSystem _fileSystem;
    private readonly IProviderManager _providerManager;

    /// <summary>Initializes a new instance of the <see cref="ArchiveProbeRefresh"/> class.</summary>
    /// <param name="archives">Archive service.</param>
    /// <param name="fileSystem">File system.</param>
    /// <param name="providerManager">Provider manager.</param>
    public ArchiveProbeRefresh(ArchiveService archives, IFileSystem fileSystem, IProviderManager providerManager)
    {
        _archives = archives;
        _fileSystem = fileSystem;
        _providerManager = providerManager;
    }

    /// <inheritdoc />
    public string Name => "Archive Folders: probe after a full refresh";

    /// <inheritdoc />
    public int Order => int.MaxValue;

    /// <inheritdoc />
    public Task<ItemUpdateType> FetchAsync(Movie item, MetadataRefreshOptions options, CancellationToken cancellationToken) => Fetch(item, options);

    /// <inheritdoc />
    public Task<ItemUpdateType> FetchAsync(Episode item, MetadataRefreshOptions options, CancellationToken cancellationToken) => Fetch(item, options);

    /// <inheritdoc />
    public Task<ItemUpdateType> FetchAsync(MusicVideo item, MetadataRefreshOptions options, CancellationToken cancellationToken) => Fetch(item, options);

    /// <inheritdoc />
    public Task<ItemUpdateType> FetchAsync(Video item, MetadataRefreshOptions options, CancellationToken cancellationToken) => Fetch(item, options);

    /// <inheritdoc />
    public Task<ItemUpdateType> FetchAsync(Audio item, MetadataRefreshOptions options, CancellationToken cancellationToken) => Fetch(item, options);

    /// <inheritdoc />
    public Task<ItemUpdateType> FetchAsync(AudioBook item, MetadataRefreshOptions options, CancellationToken cancellationToken) => Fetch(item, options);

    private Task<ItemUpdateType> Fetch(BaseItem item, MetadataRefreshOptions options)
    {
        if (options is { EnableRemoteContentProbe: false, MetadataRefreshMode: MetadataRefreshMode.FullRefresh }
            && _archives.Paths.IsVirtual(item.Path))
        {
            _providerManager.QueueRefresh(
                item.Id,
                new MetadataRefreshOptions(new ArchiveDirectoryService(_archives, _fileSystem))
                {
                    EnableRemoteContentProbe = true,
                    MetadataRefreshMode = MetadataRefreshMode.FullRefresh,
                    ImageRefreshMode = options.ImageRefreshMode,
                    ReplaceAllMetadata = options.ReplaceAllMetadata,
                    ReplaceAllImages = options.ReplaceAllImages,
                    RemoveOldMetadata = options.RemoveOldMetadata,
                    RegenerateTrickplay = options.RegenerateTrickplay,
                },
                RefreshPriority.High);
        }

        return Task.FromResult(ItemUpdateType.None);
    }
}
