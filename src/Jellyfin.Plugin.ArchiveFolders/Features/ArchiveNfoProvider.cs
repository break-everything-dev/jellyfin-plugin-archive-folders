using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;

namespace Jellyfin.Plugin.ArchiveFolders.Features;

/// <summary>
/// NFO metadata inside archives, applied again after online metadata is merged, so values the NFO
/// sets win over online ones exactly as a local NFO does (MetadataService, 12.4).
/// </summary>
public sealed class ArchiveNfoProvider : ICustomMetadataProvider<Movie>, ICustomMetadataProvider<Series>, ICustomMetadataProvider<Season>, ICustomMetadataProvider<Episode>, ICustomMetadataProvider<MusicAlbum>, ICustomMetadataProvider<MusicArtist>, ICustomMetadataProvider<MusicVideo>, ICustomMetadataProvider<Video>, IHasOrder
{
    private readonly ArchiveNfo _nfo;

    /// <summary>Initializes a new instance of the <see cref="ArchiveNfoProvider"/> class.</summary>
    /// <param name="nfo">Archive NFO reader.</param>
    public ArchiveNfoProvider(ArchiveNfo nfo) => _nfo = nfo;

    /// <inheritdoc />
    public string Name => "Archive Folders: NFO";

    /// <inheritdoc />
    public int Order => 1;

    /// <inheritdoc />
    public Task<ItemUpdateType> FetchAsync(Movie item, MetadataRefreshOptions options, CancellationToken cancellationToken) => _nfo.Apply(item, options, cancellationToken);

    /// <inheritdoc />
    public Task<ItemUpdateType> FetchAsync(Series item, MetadataRefreshOptions options, CancellationToken cancellationToken) => _nfo.Apply(item, options, cancellationToken);

    /// <inheritdoc />
    public Task<ItemUpdateType> FetchAsync(Season item, MetadataRefreshOptions options, CancellationToken cancellationToken) => _nfo.Apply(item, options, cancellationToken);

    /// <inheritdoc />
    public Task<ItemUpdateType> FetchAsync(Episode item, MetadataRefreshOptions options, CancellationToken cancellationToken) => _nfo.Apply(item, options, cancellationToken);

    /// <inheritdoc />
    public Task<ItemUpdateType> FetchAsync(MusicAlbum item, MetadataRefreshOptions options, CancellationToken cancellationToken) => _nfo.Apply(item, options, cancellationToken);

    /// <inheritdoc />
    public Task<ItemUpdateType> FetchAsync(MusicArtist item, MetadataRefreshOptions options, CancellationToken cancellationToken) => _nfo.Apply(item, options, cancellationToken);

    /// <inheritdoc />
    public Task<ItemUpdateType> FetchAsync(MusicVideo item, MetadataRefreshOptions options, CancellationToken cancellationToken) => _nfo.Apply(item, options, cancellationToken);

    /// <inheritdoc />
    public Task<ItemUpdateType> FetchAsync(Video item, MetadataRefreshOptions options, CancellationToken cancellationToken) => _nfo.Apply(item, options, cancellationToken);
}
