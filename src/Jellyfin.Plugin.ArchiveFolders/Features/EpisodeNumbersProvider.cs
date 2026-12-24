// Parts of this file are adapted from Jellyfin 12.4, copyright Jellyfin Contributors (see NOTICE):
// Emby.Server.Implementations/Library/LibraryManager.cs (FillMissingEpisodeNumbersFromPath).
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Emby.Naming.Common;
using Emby.Naming.TV;
using Jellyfin.Plugin.ArchiveFolders.Archives;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Plugin.ArchiveFolders.Features;

/// <summary>
/// Episode and season numbers from names, for episodes inside archives (B6). Mirrors
/// <c>LibraryManager.FillMissingEpisodeNumbersFromPath</c> (12.4, LibraryManager.cs:3305), which
/// the server runs only for file-protocol items, with the same naming rules (Emby.Naming).
/// </summary>
public sealed class EpisodeNumbersProvider : ICustomMetadataProvider<Episode>, IHasOrder
{
    private readonly ArchiveService _archives;
    private readonly FeatureGuard _guard;
    private readonly NamingOptions _namingOptions;

    /// <summary>Initializes a new instance of the <see cref="EpisodeNumbersProvider"/> class.</summary>
    /// <param name="archives">Archive service.</param>
    /// <param name="guard">Feature guard.</param>
    /// <param name="namingOptions">The server's naming options.</param>
    public EpisodeNumbersProvider(ArchiveService archives, FeatureGuard guard, NamingOptions namingOptions)
    {
        _archives = archives;
        _guard = guard;
        _namingOptions = namingOptions;
    }

    /// <inheritdoc />
    public string Name => "Archive Folders: episode numbers";

    /// <inheritdoc />
    public int Order => 0;

    /// <inheritdoc />
    public Task<ItemUpdateType> FetchAsync(Episode item, MetadataRefreshOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(options);
        if (!_archives.Paths.IsVirtual(item.Path))
        {
            return Task.FromResult(ItemUpdateType.None);
        }

        var changed = _guard.Run(FeatureGuard.EpisodeNumbers, () => Fill(item, options.ReplaceAllMetadata), false);
        return Task.FromResult(changed ? ItemUpdateType.MetadataImport : ItemUpdateType.None);
    }

    private bool Fill(Episode episode, bool forceRefresh)
    {
        var series = episode.Series;
        bool? isAbsoluteNaming = series is not null && string.Equals(series.DisplayOrder, "absolute", StringComparison.OrdinalIgnoreCase);
        if (!isAbsoluteNaming.Value)
        {
            isAbsoluteNaming = null;
        }

        var resolver = new EpisodeResolver(_namingOptions);
        var isFolder = episode.VideoType == VideoType.BluRay || episode.VideoType == VideoType.Dvd;
        var episodeInfo = resolver.Resolve(NamingPath(episode.Path), isFolder, null, null, isAbsoluteNaming);
        var parent = episode.GetParent();
        if (episodeInfo is null && parent is not null && parent.GetType() == typeof(Folder))
        {
            episodeInfo = resolver.Resolve(NamingPath(parent.Path), true, null, null, isAbsoluteNaming);
        }

        var changed = false;
        if (episodeInfo is not null)
        {
            if (episodeInfo.IsByDate)
            {
                if (episode.IndexNumber.HasValue)
                {
                    episode.IndexNumber = null;
                    changed = true;
                }

                if (episode.IndexNumberEnd.HasValue)
                {
                    episode.IndexNumberEnd = null;
                    changed = true;
                }

                if (!episode.PremiereDate.HasValue && episodeInfo.Year.HasValue && episodeInfo.Month.HasValue && episodeInfo.Day.HasValue)
                {
                    episode.PremiereDate = new DateTime(episodeInfo.Year.Value, episodeInfo.Month.Value, episodeInfo.Day.Value, 0, 0, 0, DateTimeKind.Local).ToUniversalTime();
                    changed = true;
                }

                if (episode.ProductionYear is null && episodeInfo.Year is not null)
                {
                    episode.ProductionYear = episodeInfo.Year;
                    changed = true;
                }
            }
            else
            {
                if (!episode.IndexNumber.HasValue || forceRefresh)
                {
                    changed |= episode.IndexNumber != episodeInfo.EpisodeNumber;
                    episode.IndexNumber = episodeInfo.EpisodeNumber;
                }

                if (!episode.IndexNumberEnd.HasValue || forceRefresh)
                {
                    changed |= episode.IndexNumberEnd != episodeInfo.EndingEpisodeNumber;
                    episode.IndexNumberEnd = episodeInfo.EndingEpisodeNumber;
                }

                if (!episode.ParentIndexNumber.HasValue || forceRefresh)
                {
                    changed |= episode.ParentIndexNumber != episodeInfo.SeasonNumber;
                    episode.ParentIndexNumber = episodeInfo.SeasonNumber;
                }
            }
        }

        if (!episode.ParentIndexNumber.HasValue && episode.Season?.IndexNumber is { } seasonNumber)
        {
            episode.ParentIndexNumber = seasonNumber;
            changed = true;
        }

        return changed;
    }

    /// <summary>The naming rules look at the last path segments; give them the real names, not URL escapes.</summary>
    private static string NamingPath(string path) => VirtualPaths.UnescapeSegment(path).Replace('/', Path.DirectorySeparatorChar);
}
