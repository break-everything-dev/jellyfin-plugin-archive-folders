// Parts of this file are adapted from Jellyfin 12.4, copyright Jellyfin Contributors (see NOTICE):
// MediaBrowser.Controller/Entities/Folder.cs (RefreshChildMetadata) and MediaBrowser.Providers/MediaInfo/ProbeProvider.cs (HasChanged).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Emby.Naming.Common;
using Jellyfin.Plugin.ArchiveFolders.Archives;
using Jellyfin.Plugin.ArchiveFolders.Features;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.IO;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Dlna;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Globalization;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.ArchiveFolders.Library;

/// <summary>
/// Keeps the items that stand for archive contents in step with the archives (Basic mode):
/// creates the children of archive folders (the server never lists non-file folders), probes new
/// and changed entries, removes items whose archive or entry is gone, and removes everything on
/// disable and uninstall (ADR 0002 §2, §4).
/// </summary>
public sealed class ArchiveSync : IDisposable
{
    private readonly ArchiveService _archives;
    private readonly ILibraryManager _libraryManager;
    private readonly IProviderManager _providerManager;
    private readonly IFileSystem _fileSystem;
    private readonly FeatureGuard _guard;
    private readonly IPathManager _pathManager;
    private readonly NamingOptions _namingOptions;
    private readonly ILocalizationManager _localization;
    private readonly Full.IdentityCarry _carry;
    private readonly ILogger<ArchiveSync> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly HashSet<string> _pending = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Guid> _ownRoots = new(StringComparer.Ordinal);
    private Timer? _debounce;
    private int _disabled;

    /// <summary>Initializes a new instance of the <see cref="ArchiveSync"/> class.</summary>
    /// <param name="archives">Archive service.</param>
    /// <param name="libraryManager">Library manager.</param>
    /// <param name="providerManager">Provider manager.</param>
    /// <param name="fileSystem">File system.</param>
    /// <param name="guard">Feature guard.</param>
    /// <param name="pathManager">Server path manager.</param>
    /// <param name="namingOptions">Naming options.</param>
    /// <param name="localization">Localization manager.</param>
    /// <param name="userManager">User manager.</param>
    /// <param name="userDataManager">User data manager.</param>
    /// <param name="logger">Logger.</param>
    public ArchiveSync(ArchiveService archives, ILibraryManager libraryManager, IProviderManager providerManager, IFileSystem fileSystem, FeatureGuard guard, IPathManager pathManager, NamingOptions namingOptions, ILocalizationManager localization, IUserManager userManager, IUserDataManager userDataManager, ILogger<ArchiveSync> logger)
    {
        _carry = new Full.IdentityCarry(libraryManager, userManager, userDataManager, archives, logger);
        _archives = archives;
        _guard = guard;
        _pathManager = pathManager;
        _namingOptions = namingOptions;
        _localization = localization;
        _libraryManager = libraryManager;
        _providerManager = providerManager;
        _fileSystem = fileSystem;
        _logger = logger;
    }

    /// <summary>Gets a value indicating whether archive items are being maintained (false once the plugin is being removed).</summary>
    public bool Enabled => Volatile.Read(ref _disabled) == 0;

    /// <summary>Records that the server (re)resolved an archive outside a full scan, so its contents are synchronised soon.</summary>
    /// <param name="archivePath">Real path of the archive's first piece.</param>
    public void Notice(string archivePath)
    {
        lock (_pending)
        {
            _pending.Add(archivePath);
            _debounce ??= new Timer(_ => _ = FlushPending(), null, Timeout.Infinite, Timeout.Infinite);
            _debounce.Change(TimeSpan.FromSeconds(5), Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>Records an archive set whose first piece the server would misread as a video, so its item is created here.</summary>
    /// <param name="firstPiece">Real path of the first piece.</param>
    /// <param name="parent">The real folder it lives in.</param>
    public void AddOwnRoot(string firstPiece, Folder parent)
    {
        ArgumentNullException.ThrowIfNull(parent);
        lock (_ownRoots)
        {
            _ownRoots[firstPiece] = parent.Id;
        }

        Notice(firstPiece);
    }

    /// <summary>Records that something changed on disk in a directory (an archive was removed, renamed or replaced).</summary>
    /// <param name="directory">Real directory.</param>
    public void NoticeDirectory(string directory) => Notice(Path.Combine(directory, "\0dir"));

    /// <summary>Gets every item that stands for archive contents.</summary>
    /// <returns>The items, parents before children.</returns>
    public IReadOnlyList<BaseItem> ArchiveItems()
        => _libraryManager.GetItemList(new InternalItemsQuery { Recursive = true })
            .Where(i => _archives.Paths.IsVirtual(i.Path))
            .OrderBy(i => i.Path!.Length)
            .ToList();

    /// <summary>Synchronises every archive item (after a library scan).</summary>
    /// <param name="progress">Progress.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task.</returns>
    public async Task SyncAll(IProgress<double>? progress, CancellationToken cancellationToken)
    {
        if (!Enabled)
        {
            return;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _archives.Invalidate();
            CreateOwnRoots(cancellationToken);
            var items = ArchiveItems();

            // Items at an older address last: what they stand for exists at the current one by then.
            var roots = items.Where(i => !_archives.Paths.IsVirtual(i.GetParent()?.Path)).OrderBy(i => _archives.Paths.IsCurrent(i.Path) ? 0 : 1).ToList();
            var done = 0;
            foreach (var root in roots)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await SyncRoot(root, cancellationToken).ConfigureAwait(false);
                progress?.Report(100.0 * ++done / Math.Max(1, roots.Count));
            }

            if (_archives.HasRetiredTokens && ArchiveItems().All(i => i.Path!.Contains(_archives.Paths.Marker, StringComparison.Ordinal)))
            {
                _archives.ForgetRetiredTokens();
            }

            _archives.ScanDone();
            _logger.LogInformation("Archive Folders: synchronised {Count} archives", roots.Count);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Removes every archive item (disable, uninstall). The archives themselves are never touched.</summary>
    /// <param name="pluginSinceUtc">When the plugin first started on this server.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task.</returns>
    public async Task RemoveAll(DateTime pluginSinceUtc, CancellationToken cancellationToken)
    {
        Interlocked.Exchange(ref _disabled, 1);
        await RemoveItems(ArchiveItems(), pluginSinceUtc, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Removes the given archive items from the library (Full mode uninstall passes the items inside
    /// its views), with the folders the server leaves above them. Never touches any file but the
    /// server's own metadata.
    /// </summary>
    /// <param name="items">The items, all of them from archives.</param>
    /// <param name="pluginSinceUtc">When the plugin first started on this server.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task.</returns>
    public async Task RemoveItems(IReadOnlyList<BaseItem> items, DateTime pluginSinceUtc, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(items);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var ids = items.Select(i => i.Id).ToHashSet();
            var roots = items.Where(i => i.ParentId == Guid.Empty || !ids.Contains(i.ParentId)).ToList();

            // The server deletes an item's metadata and trickplay folders (…/ab/<id>) with the item
            // but leaves the two-letter folder above; those that only held archive items go too.
            var prefixes = items.OfType<Video>()
                .Select(v => Path.GetDirectoryName(_pathManager.GetTrickplayDirectory(v)))
                .Concat(items.Select(i => Path.GetDirectoryName(i.GetInternalMetadataPath())))
                .OfType<string>()
                .ToHashSet(StringComparer.Ordinal);

            // The libraries that lose items here, while the items can still say where they are.
            var libraries = roots.SelectMany(_libraryManager.GetCollectionFolders).Select(f => f.Id).ToHashSet();
            foreach (var root in roots)
            {
                Delete(root);
            }

            foreach (var prefix in prefixes)
            {
                PluginDisk.DeleteIfEmpty(prefix);
            }

            if (items.Count > 0 && pluginSinceUtc != default)
            {
                RemoveGeneratedLibraryImages(libraries, pluginSinceUtc);
            }

            // Real folders that were typed through archive contents (artist, series...) go back to
            // what the server makes of them without the plugin at the next scan.
            _logger.LogInformation("Archive Folders: removed {Count} archive items", items.Count);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Once after an update from 0.1.1 or older, which left quotes, backslashes and control characters
    /// in item paths: such items are removed and a library scan makes them again with a safe path;
    /// videos with such a subtitle or audio file are refreshed; and items that show an escaped name
    /// get the real one.
    /// </summary>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Whether a library scan is needed to make items again.</returns>
    public async Task<bool> RenewOldItems(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        int removed = 0, refreshed = 0, renamed = 0;
        try
        {
            // Parents come first: removing one takes its children along.
            foreach (var item in ArchiveItems())
            {
                if (_libraryManager.GetItemById(item.Id) is null)
                {
                    continue;
                }

                if (!VirtualPaths.IsWellFormed(item.Path!))
                {
                    Delete(item);
                    removed++;
                    continue;
                }

                if (ItemNames.Restore(item))
                {
                    await item.UpdateToRepositoryAsync(ItemUpdateType.MetadataImport, cancellationToken).ConfigureAwait(false);
                    renamed++;
                }

                if (item is Video video && video.SubtitleFiles.Concat(video.AudioFiles).Any(p => _archives.Paths.IsVirtual(p) && !VirtualPaths.IsWellFormed(p)))
                {
                    await item.RefreshMetadata(Options(false, false), cancellationToken).ConfigureAwait(false);
                    refreshed++;
                }
            }
        }
        finally
        {
            _gate.Release();
        }

        if (removed + refreshed + renamed > 0)
        {
            _logger.LogInformation("Archive Folders: items of an older version checked: {Removed} are made again by a library scan, {Refreshed} refreshed, {Renamed} given their real name", removed, refreshed, renamed);
        }

        return removed > 0;
    }

    /// <summary>
    /// Does something that makes the server remove archive items, while no synchronisation runs: one
    /// that is refreshing an item at that moment would write to an item that is gone, which the
    /// server's database refuses with errors in the log.
    /// </summary>
    /// <param name="action">What to do. It must not synchronise or remove items through this class.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task.</returns>
    public async Task WhileIdle(Func<Task> action, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(action);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await action().ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Re-enables synchronisation (the plugin was re-enabled while running).</summary>
    public void Enable() => Interlocked.Exchange(ref _disabled, 0);

    private async Task FlushPending()
    {
        List<string> work;
        lock (_pending)
        {
            work = _pending.ToList();
            _pending.Clear();
        }

        if (!Enabled || work.Count == 0)
        {
            return;
        }

        try
        {
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                _archives.Invalidate();
                CreateOwnRoots(CancellationToken.None);
                var dirs = work.Select(Path.GetDirectoryName).Where(d => d is not null).ToHashSet(StringComparer.Ordinal);
                var roots = ArchiveItems()
                    .Where(i => !_archives.Paths.IsVirtual(i.GetParent()?.Path))
                    .Where(i => _archives.Paths.Parse(i.Path!) is { } p && dirs.Any(d => p.ArchivePath.StartsWith(d + Path.DirectorySeparatorChar, StringComparison.Ordinal)))
                    .ToList();
                foreach (var root in roots)
                {
                    await SyncRoot(root, CancellationToken.None).ConfigureAwait(false);
                }
            }
            finally
            {
                _gate.Release();
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogWarning("Archive Folders: background synchronisation failed; the next scan retries ({Error})", LogSafety.Redact(ex));
        }
    }

    private void CreateOwnRoots(CancellationToken cancellationToken)
    {
        List<KeyValuePair<string, Guid>> work;
        lock (_ownRoots)
        {
            work = _ownRoots.ToList();
        }

        var ds = new ArchiveDirectoryService(_archives, _fileSystem);
        foreach (var (firstPiece, parentId) in work)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_libraryManager.GetItemById(parentId) is not Folder parent)
            {
                continue;
            }

            var set = _archives.SetFor(firstPiece);
            if (set is null)
            {
                lock (_ownRoots)
                {
                    _ownRoots.Remove(firstPiece);
                }

                continue;
            }

            var meta = ds.GetFileSystemEntry(_archives.Paths.Root(firstPiece, set.DisplayName));
            if (meta is null)
            {
                continue;
            }

            var item = _libraryManager.ResolvePath(meta, parent, ds, _libraryManager.GetContentType(parent));
            if (item is null || _libraryManager.GetItemById(item.Id) is not null)
            {
                continue;
            }

            item.SetParent(parent);
            _libraryManager.CreateItems([item], parent, cancellationToken);
        }
    }

    private async Task SyncRoot(BaseItem root, CancellationToken cancellationToken)
    {
        var parsed = _archives.Paths.Parse(root.Path!);
        var parent = root.GetParent();
        if (parsed is null || parent is null || !VirtualPaths.IsWellFormed(root.Path!))
        {
            Delete(root);
            return;
        }

        // A drive or share that is not mounted: the server keeps the items of a library folder that
        // is missing or empty, and so do we.
        if (!File.Exists(parsed.Value.ArchivePath) && LibraryFolderIsAway(root))
        {
            return;
        }

        // The archive was removed, renamed or replaced by something else: remove its items,
        // exactly as the server removes a folder that is gone.
        var set = File.Exists(parsed.Value.ArchivePath) ? _archives.SetFor(parsed.Value.ArchivePath) : null;
        var expected = set is null ? null : _archives.Paths.Root(parsed.Value.ArchivePath, set.DisplayName);
        if (expected is not null && !_archives.Paths.IsCurrent(root.Path) && RootMatches(_archives.Paths.ToCurrent(root.Path!), expected))
        {
            await MoveToCurrentAddress(root, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (expected is null || !RootMatches(root.Path!, expected))
        {
            _logger.LogInformation("Archive Folders: {Path} is gone; removing its items", parsed.Value.ArchivePath);
            Delete(root);
            return;
        }

        var ds = new ArchiveDirectoryService(_archives, _fileSystem);
        var meta = ds.GetFileSystemEntry(root.Path!);
        if (meta is null)
        {
            Delete(root);
            return;
        }

        // The archive now resolves to another item (e.g. a Folder became a Movie after the nested
        // setting changed): the server never removes non-file items, so the old one goes here, as a
        // folder whose type changed is replaced on disk. Only once its replacement exists.
        if (parent is Folder parentFolder
            && _libraryManager.ResolvePath(meta, parentFolder, ds, _libraryManager.GetContentType(parentFolder)) is { } now
            && now.Id != root.Id
            && _libraryManager.GetItemById(now.Id) is not null)
        {
            _logger.LogInformation("Archive Folders: {Path} is now a {Type}; removing the old {OldType}", parsed.Value.ArchivePath, now.GetType().Name, root.GetType().Name);
            Delete(root);
            return;
        }

        // Structure first, then metadata, in the server's own order (Folder.ValidateChildren:
        // children are created, then refreshed parent before children, containers bottom-up).
        var dirty = new Dictionary<Guid, bool>();
        MarkIfStale(root, meta, ds, dirty);
        if (root is Folder folder)
        {
            SyncFolder(folder, ds, dirty, cancellationToken);
        }

        await Refresh(root, dirty, cancellationToken).ConfigureAwait(false);

        // A new season takes its year and premiere date from its episodes, which only link to it
        // once they are refreshed; the server's scan sees them linked already.
        foreach (var season in Descendants(root).OfType<Season>().Where(s => dirty.ContainsKey(s.Id)))
        {
            await season.RefreshMetadata(Options(false, false), cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The loopback port or token changed: the scan made this archive's items again at the current
    /// address. They get the old items' user data and list entries, then the old items go. Without
    /// its successor (a scan has not come by yet) an old item stays.
    /// </summary>
    private async Task MoveToCurrentAddress(BaseItem root, CancellationToken cancellationToken)
    {
        BaseItem? Successor(BaseItem item) => _libraryManager.GetItemById(_libraryManager.GetNewItemId(_archives.Paths.ToCurrent(item.Path!), item.GetType()));
        if (Successor(root) is null)
        {
            return;
        }

        await _carry.Carry(
            Descendants(root)
                .Where(i => _archives.Paths.IsVirtual(i.Path))
                .Select(i => (From: i, To: Successor(i)))
                .Where(p => p.To is not null)
                .Select(p => (p.From, p.To!)),
            cancellationToken).ConfigureAwait(false);
        Delete(root);
    }

    /// <summary>Whether the library folder an item is in is missing or empty, as when its drive is not mounted (Folder.IsLibraryFolderAccessible, 12.4).</summary>
    private static bool LibraryFolderIsAway(BaseItem item)
    {
        var folder = item.GetTopParent()?.Path;
        try
        {
            return folder is not null && Path.IsPathFullyQualified(folder) && (!Directory.Exists(folder) || !Directory.EnumerateFileSystemEntries(folder).Any());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    private static IEnumerable<BaseItem> Descendants(BaseItem item)
        => item is Folder folder ? new[] { item }.Concat((folder.Children ?? []).SelectMany(Descendants)) : [item];

    private static bool RootMatches(string path, string expectedRoot)
        => string.Equals(path, expectedRoot, StringComparison.Ordinal) || path.StartsWith(expectedRoot + "/", StringComparison.Ordinal);

    /// <summary>Marks an item for refresh when it is new, its entry changed or it was never probed. The value says whether to replace metadata.</summary>
    private void MarkIfStale(BaseItem item, FileSystemMetadata meta, ArchiveDirectoryService ds, Dictionary<Guid, bool> dirty)
    {
        var changed = item.DateModified != meta.LastWriteTimeUtc;
        if (changed)
        {
            item.DateModified = meta.LastWriteTimeUtc;
            item.Size = meta.Length;
            dirty[item.Id] = true;
        }
        else if (item.DateLastRefreshed == default || (item is Video or Audio && (item.RunTimeTicks is null or 0)) || SidecarsChanged(item, ds))
        {
            dirty.TryAdd(item.Id, false);
        }
    }

    /// <summary>
    /// ProbeProvider.HasChanged (12.4) refreshes a real video when its external subtitle or audio
    /// files differ from the ones it recorded; the same check over the archive listing. (The server
    /// asks SupportsLocalMetadata, which is false for every non-file item; for a real file it means
    /// "not a channel item".)
    /// </summary>
    private bool SidecarsChanged(BaseItem item, ArchiveDirectoryService ds)
    {
        if (item is not Video video || video.SourceType == SourceType.Channel || video.IsPlaceHolder || !_guard.IsOn(FeatureGuard.ExternalStreams) || video.Path is null)
        {
            return false;
        }

        var siblings = ds.GetFilePaths(MediaInfoProvider.ParentOf(video.Path));
        bool Differs(DlnaProfileType type, string[] recorded)
            => !ExternalFiles.Candidates(video.Path, siblings, _namingOptions, _localization, type).Select(c => c.Path).ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(recorded);
        return Differs(DlnaProfileType.Subtitle, video.SubtitleFiles) || Differs(DlnaProfileType.Audio, video.AudioFiles);
    }

    private void SyncFolder(Folder folder, ArchiveDirectoryService ds, Dictionary<Guid, bool> dirty, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var libraryOptions = _libraryManager.GetLibraryOptions(folder);
        var collectionType = _libraryManager.GetContentType(folder);
        var entries = ds.GetFileSystemEntries(folder.Path);
        var resolved = _libraryManager.ResolvePaths(entries, ds, folder, libraryOptions, collectionType).ToList();
        var existing = folder.Children.ToList();
        var resolvedIds = resolved.Select(r => r.Id).ToHashSet();
        var changed = false;

        foreach (var gone in existing.Where(e => !resolvedIds.Contains(e.Id) && _archives.Paths.IsVirtual(e.Path)))
        {
            Delete(gone);
            changed = true;
        }

        var existingIds = existing.Select(e => e.Id).ToHashSet();
        var created = resolved.Where(r => !existingIds.Contains(r.Id)).ToList();
        foreach (var item in created)
        {
            item.SetParent(folder);
            dirty.TryAdd(item.Id, false);
        }

        if (created.Count > 0)
        {
            _libraryManager.CreateItems(created, folder, cancellationToken);
            changed = true;
        }

        if (changed)
        {
            dirty.TryAdd(folder.Id, false);
        }

        folder.Children = null;
        var byPath = entries.ToDictionary(e => e.FullName, StringComparer.Ordinal);
        foreach (var item in resolved)
        {
            var actual = _libraryManager.GetItemById(item.Id) ?? item;
            var meta = actual.Path is not null && byPath.TryGetValue(actual.Path, out var m) ? m : ds.GetFileSystemEntry(actual.Path!);
            if (meta is not null)
            {
                MarkIfStale(actual, meta, ds, dirty);
            }

            if (actual is Folder sub)
            {
                SyncFolder(sub, ds, dirty, cancellationToken);
            }
        }
    }

    private static bool AnyDirty(BaseItem item, Dictionary<Guid, bool> dirty)
        => dirty.ContainsKey(item.Id) || (item is Folder folder && folder.Children.Any(c => AnyDirty(c, dirty)));

    /// <summary>Mirrors Folder.RefreshChildMetadata (12.4) for the archive's items.</summary>
    private async Task Refresh(BaseItem item, Dictionary<Guid, bool> dirty, CancellationToken cancellationToken)
    {
        if (!AnyDirty(item, dirty) || _libraryManager.GetItemById(item.Id) is null)
        {
            return;
        }

        try
        {
            if (item is IMetadataContainer container)
            {
                var replace = dirty.Any(d => d.Value);
                await container.RefreshAllMetadata(Options(replace, item.DateLastRefreshed == default), new Progress<double>(), cancellationToken).ConfigureAwait(false);
                return;
            }

            if (dirty.TryGetValue(item.Id, out var replaceItem))
            {
                await item.RefreshMetadata(Options(replaceItem, item.DateLastRefreshed == default), cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            _logger.LogWarning("Archive Folders: refreshing {Name} failed ({Error})", item.Name, LogSafety.Redact(ex));
        }

        if (item is Folder folder)
        {
            folder.Children = null;
            foreach (var child in (folder.Children ?? []).ToList())
            {
                await Refresh(child, dirty, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Refresh options as the server's scan would use them (Folder.ValidateChildren, 12.4): a new
    /// item gets the scan's default refresh, in which local metadata (NFO) replaces values. A changed
    /// entry is refreshed in full with replacement, because the server notices a changed file only
    /// through its local timestamp (ProbeProvider.HasChanged), which archive items do not have.
    /// Items that were never probed are refreshed in full without replacing anything.
    /// </summary>
    private MetadataRefreshOptions Options(bool replace, bool isNew) => new(new ArchiveDirectoryService(_archives, _fileSystem))
    {
        EnableRemoteContentProbe = true,
        MetadataRefreshMode = isNew && !replace ? MetadataRefreshMode.Default : MetadataRefreshMode.FullRefresh,
        ImageRefreshMode = isNew && !replace ? MetadataRefreshMode.Default : MetadataRefreshMode.FullRefresh,
        ReplaceAllMetadata = replace,
        ReplaceAllImages = replace,
    };

    /// <inheritdoc />
    public void Dispose()
    {
        _debounce?.Dispose();
        _gate.Dispose();
    }

    /// <summary>
    /// The server draws a cover for a library (and for the library roots) from its children's
    /// images once it has any, and keeps it. One drawn while the plugin was installed may show
    /// archive items, or exist only because of them, so it goes with them; the server draws a new
    /// one from what remains at the next scan. Only covers the server drew itself, and only for
    /// libraries that held archive items (and the roots, which show all libraries): the server keeps
    /// an image a person uploads in the library's own folder (ImageSaver, 12.4), where nothing is
    /// touched, and a file here that is not a drawn cover stays too.
    /// </summary>
    private void RemoveGeneratedLibraryImages(HashSet<Guid> libraries, DateTime pluginSinceUtc)
    {
        var userRoot = _libraryManager.GetUserRootFolder();
        var folders = new List<BaseItem> { _libraryManager.RootFolder, userRoot };
        folders.AddRange(userRoot.Children.OfType<CollectionFolder>().Where(f => libraries.Contains(f.Id)));
        foreach (var folder in folders)
        {
            var image = folder.GetImageInfo(ImageType.Primary, 0);
            var own = folder.GetInternalMetadataPath() + Path.DirectorySeparatorChar;
            if (image is null || !image.IsLocalFile || !image.Path.StartsWith(own, StringComparison.Ordinal)
                || !File.Exists(image.Path) || File.GetLastWriteTimeUtc(image.Path) < pluginSinceUtc || !PluginDisk.IsDrawnCover(image.Path))
            {
                continue;
            }

            try
            {
                File.Delete(image.Path);
                folder.RemoveImage(image);
                folder.UpdateToRepositoryAsync(ItemUpdateType.ImageUpdate, CancellationToken.None).GetAwaiter().GetResult();
                if (PluginDisk.DeleteIfEmpty(Path.GetDirectoryName(image.Path)))
                {
                    PluginDisk.DeleteIfEmpty(Path.GetDirectoryName(Path.GetDirectoryName(image.Path)));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning("Archive Folders: could not remove the generated image of {Name} ({Error})", folder.Name, LogSafety.Redact(ex));
            }
        }
    }

    private void Delete(BaseItem item)
    {
        try
        {
            var parent = item.GetParent();
            var options = new DeleteOptions { DeleteFileLocation = false, DeleteFromExternalProvider = false };
            if (parent is not null)
            {
                _libraryManager.DeleteItem(item, options, parent, notifyParentItem: true);
            }
            else
            {
                _libraryManager.DeleteItem(item, options, notifyParentItem: false);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogWarning("Archive Folders: could not remove item {Name} ({Error})", item.Name, LogSafety.Redact(ex));
        }
    }
}
