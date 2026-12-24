// Parts of this file are adapted from Jellyfin 12.4, copyright Jellyfin Contributors (see NOTICE):
// MediaBrowser.Providers/Manager/MetadataService.cs (MergeBaseItemData).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ArchiveFolders.Core.IO;
using ArchiveFolders.Core.Mapping;
using Jellyfin.Plugin.ArchiveFolders.Archives;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.ArchiveFolders.Features;

/// <summary>
/// NFO files inside archives. The server's own NFO readers do the parsing: they are taken from the
/// provider manager (public API) and pointed at a private temporary folder holding copies of the
/// few-kilobyte .nfo files next to the item, which is deleted right after. No media is ever copied.
/// The values are then applied the way MetadataService merges local metadata (12.4): fields the NFO
/// sets replace the item's on a normal refresh and only fill gaps otherwise; locked fields stay.
/// </summary>
public sealed class ArchiveNfo
{
    private const long MaxNfoBytes = 1024 * 1024;

    private readonly ArchiveService _archives;
    private readonly FeatureGuard _guard;
    private readonly IProviderManager _providers;
    private readonly ILibraryManager _libraryManager;
    private readonly IApplicationPaths _paths;
    private readonly IFileSystem _fileSystem;
    private readonly ILogger<ArchiveNfo> _logger;

    /// <summary>Initializes a new instance of the <see cref="ArchiveNfo"/> class.</summary>
    /// <param name="archives">Archive service.</param>
    /// <param name="guard">Feature guard.</param>
    /// <param name="providers">Provider manager.</param>
    /// <param name="libraryManager">Library manager.</param>
    /// <param name="paths">Application paths.</param>
    /// <param name="fileSystem">File system.</param>
    /// <param name="logger">Logger.</param>
    public ArchiveNfo(ArchiveService archives, FeatureGuard guard, IProviderManager providers, ILibraryManager libraryManager, IApplicationPaths paths, IFileSystem fileSystem, ILogger<ArchiveNfo> logger)
    {
        _archives = archives;
        _guard = guard;
        _providers = providers;
        _libraryManager = libraryManager;
        _paths = paths;
        _fileSystem = fileSystem;
        _logger = logger;
    }

    /// <summary>Reads the NFO metadata of an item inside an archive and applies it to the item.</summary>
    /// <typeparam name="T">Item type.</typeparam>
    /// <param name="item">The item.</param>
    /// <param name="options">Refresh options.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>What changed.</returns>
    public Task<ItemUpdateType> Apply<T>(T item, MetadataRefreshOptions options, CancellationToken cancellationToken)
        where T : BaseItem, new()
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(options);
        if (!_archives.Paths.IsVirtual(item.Path) || item.IsLocked || options.SearchResult is not null)
        {
            return Task.FromResult(ItemUpdateType.None);
        }

        return _guard.RunAsync(FeatureGuard.Nfo, () => ApplyInternal(item, options, cancellationToken), ItemUpdateType.None);
    }

    private static bool Replaces(MetadataRefreshOptions options)
        => (options.MetadataRefreshMode > MetadataRefreshMode.ValidationOnly && options.ReplaceAllMetadata)
            || (options.MetadataRefreshMode == MetadataRefreshMode.Default && !options.ReplaceAllMetadata);

    private async Task<ItemUpdateType> ApplyInternal<T>(T item, MetadataRefreshOptions options, CancellationToken cancellationToken)
        where T : BaseItem, new()
    {
        var libraryOptions = _libraryManager.GetLibraryOptions(item);
        var ds = new ArchiveDirectoryService(_archives, _fileSystem);
        var containing = item.IsFolder ? item.Path! : MediaInfoProvider.ParentOf(item.Path!);
        var nfos = ds.GetFiles(containing).Where(f => string.Equals(f.Extension, ".nfo", StringComparison.OrdinalIgnoreCase)).ToList();
        if (item is Season && !nfos.Any(f => f.Name.Equals("tvshow.nfo", StringComparison.OrdinalIgnoreCase)))
        {
            // SeriesNfoSeasonProvider falls back to the series folder, which it finds by local path only.
            var series = ds.GetFiles(MediaInfoProvider.ParentOf(containing)).FirstOrDefault(f => f.Name.Equals("tvshow.nfo", StringComparison.OrdinalIgnoreCase));
            if (series is not null)
            {
                nfos.Add(series);
            }
        }

        if (nfos.Count == 0)
        {
            // A real video file always gets an update from its probe on such a refresh, so the server
            // merges (and, with RemoveOldMetadata, clears) even without local metadata. Folders and
            // audio without an NFO are left as the server leaves them.
            if (options.RemoveOldMetadata && item is Video)
            {
                var cleared = ClearOldMetadata(item);
                if (!item.LockedFields.Contains(MetadataField.Cast))
                {
                    await _libraryManager.UpdatePeopleAsync(item, [], cancellationToken).ConfigureAwait(false);
                }

                return cleared ? ItemUpdateType.MetadataImport : ItemUpdateType.None;
            }

            return ItemUpdateType.None;
        }

        var temp = Path.Combine(_paths.TempDirectory, PluginDisk.NfoTempPrefix + Guid.NewGuid().ToString("N"));
        var folder = Path.Combine(temp, Sanitize(VirtualPaths.UnescapeSegment(containing[(containing.LastIndexOf('/') + 1)..])));
        Directory.CreateDirectory(folder);
        try
        {
            foreach (var nfo in nfos)
            {
                await CopyEntry(nfo.FullName, Path.Combine(folder, Sanitize(nfo.Name)), cancellationToken).ConfigureAwait(false);
            }

            var localPath = item.IsFolder ? folder : Path.Combine(folder, Sanitize(VirtualPaths.UnescapeSegment(item.Path![(item.Path!.LastIndexOf('/') + 1)..])));
            var proxy = new T { Path = localPath };
            var info = new ItemInfo(item) { Path = localPath, ContainingFolderPath = folder };
            var disabled = libraryOptions?.DisabledLocalMetadataReaders ?? [];
            var readers = _providers.GetMetadataProviders<T>(proxy, libraryOptions ?? new MediaBrowser.Model.Configuration.LibraryOptions())
                .OfType<ILocalMetadataProvider<T>>()
                .Where(p => !disabled.Contains(p.Name, StringComparer.OrdinalIgnoreCase));
            foreach (var reader in readers)
            {
                var result = await reader.GetMetadata(info, new DirectoryService(_fileSystem), cancellationToken).ConfigureAwait(false);
                if (result.HasMetadata)
                {
                    var cleared = options.RemoveOldMetadata && ClearOldMetadata(item);
                    var changed = Merge(result, item, Replaces(options)) || cleared;
                    if (!item.LockedFields.Contains(MetadataField.Cast) && (result.People is { Count: > 0 } || options.RemoveOldMetadata))
                    {
                        await _libraryManager.UpdatePeopleAsync(item, result.People ?? [], cancellationToken).ConfigureAwait(false);
                    }

                    return changed ? ItemUpdateType.MetadataImport : ItemUpdateType.None;
                }
            }

            return ItemUpdateType.None;
        }
        finally
        {
            try
            {
                Directory.Delete(temp, true);
            }
            catch (IOException ex)
            {
                _logger.LogWarning("Archive Folders: could not delete {Path} ({Error})", temp, LogSafety.Redact(ex));
            }
        }
    }

    private static string Sanitize(string name) => string.Concat(name.Select(c => c is '/' or '\0' ? '_' : c));

    private async Task CopyEntry(string virtualPath, string destination, CancellationToken cancellationToken)
    {
        using var lease = _archives.Find(virtualPath);
        if (lease?.Node is not VirtualFile file)
        {
            throw new FileNotFoundException("Archive entry not found.", virtualPath);
        }

        // NFO files are text; anything this large is not one, and is not copied.
        if (file.Length > MaxNfoBytes)
        {
            throw new InvalidDataException("NFO file too large: " + virtualPath);
        }

        var source = new ByteSourceStream(file.OpenRead(), ownsSource: true);
        await using (source.ConfigureAwait(false))
        {
            var target = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous);
            await using (target.ConfigureAwait(false))
            {
                await source.CopyToAsync(target, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Mirrors MetadataService.MergeBaseItemData for the fields an NFO can set.</summary>
    /// <summary>
    /// "Replace all metadata" sets RemoveOldMetadata: the server then does not carry existing values
    /// into the merge, so every field MergeBaseItemData assigns ends up as the local metadata has it,
    /// empty included (12.4, MetadataService.RefreshWithProviders and MergeBaseItemData). The name is
    /// kept when the NFO has none, as there; runtime of media is the probe's.
    /// </summary>
    private static bool ClearOldMetadata(BaseItem target)
    {
        var locked = target.LockedFields;
        var before = Snapshot(target);
        target.OriginalTitle = null;
        target.HomePageUrl = null;
        target.OriginalLanguage = null;
        target.CommunityRating = null;
        target.EndDate = null;
        target.IndexNumber = target is Audio ? target.IndexNumber : null;
        target.CustomRating = null;
        target.Tagline = null;
        target.PremiereDate = null;
        target.ProductionYear = null;
        if (!locked.Contains(MetadataField.Genres))
        {
            target.Genres = [];
        }

        if (!locked.Contains(MetadataField.OfficialRating))
        {
            target.OfficialRating = null;
        }

        if (!locked.Contains(MetadataField.Overview))
        {
            target.Overview = null;
        }

        if (!locked.Contains(MetadataField.Runtime) && target is not Audio && target is not Video)
        {
            target.RunTimeTicks = null;
        }

        if (!locked.Contains(MetadataField.Studios))
        {
            target.Studios = [];
        }

        if (!locked.Contains(MetadataField.Tags))
        {
            target.Tags = [];
        }

        if (!locked.Contains(MetadataField.ProductionLocations))
        {
            target.ProductionLocations = [];
        }

        return !string.Equals(before, Snapshot(target), StringComparison.Ordinal);
    }

    private static bool Merge<T>(MetadataResult<T> result, T target, bool replace)
        where T : BaseItem
    {
        var source = result.Item;
        var locked = target.LockedFields;
        var before = Snapshot(target);

        if (!locked.Contains(MetadataField.Name) && (replace || string.IsNullOrEmpty(target.Name)) && !string.IsNullOrWhiteSpace(source.Name))
        {
            target.Name = source.Name;
        }

        target.OriginalTitle = Pick(replace, target.OriginalTitle, source.OriginalTitle);
        target.HomePageUrl = Pick(replace, target.HomePageUrl, source.HomePageUrl);
        target.OriginalLanguage = Pick(replace, target.OriginalLanguage, source.OriginalLanguage);
        target.CommunityRating = Pick(replace, target.CommunityRating, source.CommunityRating);
        target.CriticRating = Pick(replace, target.CriticRating, source.CriticRating);
        target.EndDate = Pick(replace, target.EndDate, source.EndDate);
        target.IndexNumber = Pick(replace, target.IndexNumber, source.IndexNumber);
        target.ParentIndexNumber = Pick(replace, target.ParentIndexNumber, source.ParentIndexNumber);
        target.CustomRating = Pick(replace, target.CustomRating, source.CustomRating);
        target.Tagline = Pick(replace, target.Tagline, source.Tagline);
        target.PremiereDate = Pick(replace, target.PremiereDate, source.PremiereDate);
        target.ProductionYear = Pick(replace, target.ProductionYear, source.ProductionYear);
        if (!locked.Contains(MetadataField.OfficialRating))
        {
            target.OfficialRating = Pick(replace, target.OfficialRating, source.OfficialRating);
        }

        if (!locked.Contains(MetadataField.Overview))
        {
            target.Overview = Pick(replace, target.Overview, source.Overview);
        }

        if (!locked.Contains(MetadataField.Genres))
        {
            target.Genres = PickList(replace, target.Genres, source.Genres, false);
        }

        if (!locked.Contains(MetadataField.Studios))
        {
            target.Studios = PickList(replace, target.Studios, source.Studios, true);
        }

        if (!locked.Contains(MetadataField.Tags))
        {
            target.Tags = PickList(replace, target.Tags, source.Tags, true);
        }

        if (!locked.Contains(MetadataField.ProductionLocations))
        {
            target.ProductionLocations = PickList(replace, target.ProductionLocations, source.ProductionLocations, true);
        }

        if (!locked.Contains(MetadataField.Runtime) && target is not Audio && target is not Video && (replace || !target.RunTimeTicks.HasValue) && source.RunTimeTicks.HasValue)
        {
            target.RunTimeTicks = source.RunTimeTicks;
        }

        foreach (var (key, value) in source.ProviderIds)
        {
            if (replace || !target.ProviderIds.ContainsKey(key))
            {
                target.ProviderIds[key] = value;
            }
        }

        if (!string.IsNullOrEmpty(source.ForcedSortName) && (replace || string.IsNullOrEmpty(target.ForcedSortName)))
        {
            target.ForcedSortName = source.ForcedSortName;
        }

        if (source.RemoteTrailers.Count > 0 && (replace || target.RemoteTrailers.Count == 0))
        {
            target.RemoteTrailers = source.RemoteTrailers;
        }

        target.IsLocked = target.IsLocked || source.IsLocked;
        target.LockedFields = target.LockedFields.Concat(source.LockedFields).Distinct().ToArray();
        target.PreferredMetadataCountryCode = Pick(replace, target.PreferredMetadataCountryCode, source.PreferredMetadataCountryCode);
        target.PreferredMetadataLanguage = Pick(replace, target.PreferredMetadataLanguage, source.PreferredMetadataLanguage);

        MergeTypeSpecific(source, target, replace);
        return !string.Equals(before, Snapshot(target), StringComparison.Ordinal);
    }

    private static void MergeTypeSpecific(BaseItem source, BaseItem target, bool replace)
    {
        if (source is IHasAlbumArtist sa && target is IHasAlbumArtist ta && sa.AlbumArtists.Count > 0 && (replace || ta.AlbumArtists.Count == 0))
        {
            ta.AlbumArtists = sa.AlbumArtists;
        }

        if (source is IHasArtist sr && target is IHasArtist tr && sr.Artists.Count > 0 && (replace || tr.Artists.Count == 0))
        {
            tr.Artists = sr.Artists;
        }

        if (source is Series ss && target is Series ts)
        {
            ts.Status = Pick(replace, ts.Status, ss.Status);
            ts.AirTime = Pick(replace, ts.AirTime, ss.AirTime);
            if (ss.AirDays is { Length: > 0 } && (replace || ts.AirDays is not { Length: > 0 }))
            {
                ts.AirDays = ss.AirDays;
            }

            ts.DisplayOrder = Pick(replace, ts.DisplayOrder, ss.DisplayOrder);
        }

        if (source is Episode se && target is Episode te)
        {
            te.AirsAfterSeasonNumber = Pick(replace, te.AirsAfterSeasonNumber, se.AirsAfterSeasonNumber);
            te.AirsBeforeEpisodeNumber = Pick(replace, te.AirsBeforeEpisodeNumber, se.AirsBeforeEpisodeNumber);
            te.AirsBeforeSeasonNumber = Pick(replace, te.AirsBeforeSeasonNumber, se.AirsBeforeSeasonNumber);
            te.IndexNumberEnd = Pick(replace, te.IndexNumberEnd, se.IndexNumberEnd);
        }
    }

    private static string? Pick(bool replace, string? current, string? incoming)
        => !string.IsNullOrEmpty(incoming) && (replace || string.IsNullOrEmpty(current)) ? incoming : current;

    private static TValue? Pick<TValue>(bool replace, TValue? current, TValue? incoming)
        where TValue : struct
        => incoming.HasValue && (replace || !current.HasValue) ? incoming : current;

    private static string[] PickList(bool replace, string[] current, string[] incoming, bool union)
    {
        if (incoming.Length == 0)
        {
            return current;
        }

        if (replace || current.Length == 0)
        {
            return incoming;
        }

        return union ? current.Concat(incoming).Distinct(StringComparer.OrdinalIgnoreCase).ToArray() : current;
    }

    private static string Snapshot(BaseItem item)
        => string.Join(
            '\u001f',
            item.Name,
            item.OriginalTitle,
            item.Overview,
            item.Tagline,
            item.OfficialRating,
            item.CustomRating,
            item.CommunityRating,
            item.CriticRating,
            item.PremiereDate,
            item.EndDate,
            item.ProductionYear,
            item.IndexNumber,
            item.ParentIndexNumber,
            item.ForcedSortName,
            item.IsLocked,
            string.Join(',', item.Genres),
            string.Join(',', item.Studios),
            string.Join(',', item.Tags),
            string.Join(',', item.ProductionLocations),
            string.Join(',', item.ProviderIds.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + "=" + p.Value)),
            string.Join(',', item.LockedFields));
}
