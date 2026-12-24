// Parts of this file are adapted from Jellyfin 12.4, copyright Jellyfin Contributors (see NOTICE):
// MediaBrowser.Providers/Trickplay/TrickplayProvider.cs.
using System;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Configuration;

namespace Jellyfin.Plugin.ArchiveFolders.Features;

/// <summary>
/// Trickplay during a library scan for videos inside archives (mirrors TrickplayProvider, 12.4).
/// Runs after the probe and the plugin's media-info provider, which set the streams it needs.
/// </summary>
public sealed class ArchiveTrickplayProvider : ICustomMetadataProvider<Movie>, ICustomMetadataProvider<Episode>, ICustomMetadataProvider<MusicVideo>, ICustomMetadataProvider<Video>, IHasOrder
{
    private readonly ArchiveTrickplay _trickplay;
    private readonly ILibraryManager _libraryManager;
    private readonly IServerConfigurationManager _config;

    /// <summary>Initializes a new instance of the <see cref="ArchiveTrickplayProvider"/> class.</summary>
    /// <param name="trickplay">Archive trickplay.</param>
    /// <param name="libraryManager">Library manager.</param>
    /// <param name="config">Server configuration.</param>
    public ArchiveTrickplayProvider(ArchiveTrickplay trickplay, ILibraryManager libraryManager, IServerConfigurationManager config)
    {
        _trickplay = trickplay;
        _libraryManager = libraryManager;
        _config = config;
    }

    /// <inheritdoc />
    public string Name => "Archive Folders: trickplay";

    /// <inheritdoc />
    public int Order => 102;

    /// <inheritdoc />
    public Task<ItemUpdateType> FetchAsync(Movie item, MetadataRefreshOptions options, CancellationToken cancellationToken) => Fetch(item, options, cancellationToken);

    /// <inheritdoc />
    public Task<ItemUpdateType> FetchAsync(Episode item, MetadataRefreshOptions options, CancellationToken cancellationToken) => Fetch(item, options, cancellationToken);

    /// <inheritdoc />
    public Task<ItemUpdateType> FetchAsync(MusicVideo item, MetadataRefreshOptions options, CancellationToken cancellationToken) => Fetch(item, options, cancellationToken);

    /// <inheritdoc />
    public Task<ItemUpdateType> FetchAsync(Video item, MetadataRefreshOptions options, CancellationToken cancellationToken) => Fetch(item, options, cancellationToken);

    private async Task<ItemUpdateType> Fetch(Video video, MetadataRefreshOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        var libraryOptions = _libraryManager.GetLibraryOptions(video);
        if (libraryOptions is null || !libraryOptions.ExtractTrickplayImagesDuringLibraryScan)
        {
            return ItemUpdateType.None;
        }

        var replace = options.RegenerateTrickplay && options.MetadataRefreshMode > MetadataRefreshMode.Default;
        var work = _trickplay.Refresh(video, replace, cancellationToken);
        if (_config.Configuration.TrickplayOptions.ScanBehavior == TrickplayScanBehavior.Blocking)
        {
            await work.ConfigureAwait(false);
        }

        return ItemUpdateType.None;
    }
}
