using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.ArchiveFolders.Archives;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.ArchiveFolders.Full;

/// <summary>
/// Carries what users care about from the items of one library folder to the items the server
/// makes for the same content at another path (ADR 0004 §2): every user's played state, play
/// count, position, favourite, rating, last played date and chosen streams, and playlist and
/// collection entries. Items are matched by type and path relative to the folder; a Basic mode
/// archive item matches by the archive's folder, the set's name and the names inside it, which is
/// exactly where a view shows it. Only public server APIs are used.
/// </summary>
internal sealed class IdentityCarry
{
    private readonly ILibraryManager _libraryManager;
    private readonly IUserManager _userManager;
    private readonly IUserDataManager _userData;
    private readonly ArchiveService _archives;
    private readonly ILogger _logger;

    /// <summary>Initializes a new instance of the <see cref="IdentityCarry"/> class.</summary>
    /// <param name="libraryManager">Library manager.</param>
    /// <param name="userManager">User manager.</param>
    /// <param name="userData">User data manager.</param>
    /// <param name="archives">Archive service (Basic mode item paths).</param>
    /// <param name="logger">Logger.</param>
    public IdentityCarry(ILibraryManager libraryManager, IUserManager userManager, IUserDataManager userData, ArchiveService archives, ILogger logger)
    {
        _libraryManager = libraryManager;
        _userManager = userManager;
        _userData = userData;
        _archives = archives;
        _logger = logger;
    }

    /// <summary>Carries user data and playlist entries from the items under one root to those under another (both exist now).</summary>
    /// <param name="realFolder">The real folder X both roots show.</param>
    /// <param name="fromRoot">The root the items come from (X or V).</param>
    /// <param name="toRoot">The root of the new items.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task.</returns>
    public async Task Carry(string realFolder, string fromRoot, string toRoot, CancellationToken cancellationToken)
    {
        var all = _libraryManager.GetItemList(new InternalItemsQuery { Recursive = true });
        var from = Keyed(all, realFolder, fromRoot);
        var to = Index(Keyed(all, realFolder, toRoot));
        var users = _userManager.GetUsers().ToList();
        int matched = 0, data = 0;
        foreach (var (key, item) in from)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var target = Match(to, key, item);
            if (target is null || target.Id == item.Id)
            {
                continue;
            }

            matched++;
            data += await CarryItem(users, item, target, cancellationToken).ConfigureAwait(false);
        }

        _logger.LogInformation("Archive Folders: carried identity of {Matched} of {Count} items from {From} to {To} ({Data} user data records)", matched, from.Count, fromRoot, toRoot, data);
    }

    /// <summary>Carries user data and playlist entries between items the caller has paired (the same archive entry at an old and a new address).</summary>
    /// <param name="pairs">Old and new item.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task.</returns>
    public async Task Carry(IEnumerable<(BaseItem From, BaseItem To)> pairs, CancellationToken cancellationToken)
    {
        var users = _userManager.GetUsers().ToList();
        foreach (var (from, to) in pairs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await CarryItem(users, from, to, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Takes every user's data of the items under a root (for a switch in place, where old and new items never exist together).</summary>
    /// <param name="realFolder">The real folder.</param>
    /// <param name="root">The root.</param>
    /// <returns>The saved data.</returns>
    public IReadOnlyList<Saved> Save(string realFolder, string root)
    {
        var users = _userManager.GetUsers().ToList();
        var result = new List<Saved>();
        foreach (var (key, item) in Keyed(_libraryManager.GetItemList(new InternalItemsQuery { Recursive = true }), realFolder, root))
        {
            var perUser = new Dictionary<Guid, Values>();
            foreach (var user in users)
            {
                var data = _userData.GetUserData(user, item);
                if (data is not null && !IsEmpty(Values.Of(data)))
                {
                    perUser[user.Id] = Values.Of(data);
                }
            }

            if (perUser.Count > 0)
            {
                result.Add(new Saved(key, item.GetType().FullName!, item is Video, item.Id, perUser));
            }
        }

        return result;
    }

    /// <summary>Gives saved user data to the items now under the root that stand for the same content.</summary>
    /// <param name="saved">What <see cref="Save"/> returned.</param>
    /// <param name="realFolder">The real folder.</param>
    /// <param name="root">The root.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    public void Restore(IReadOnlyList<Saved> saved, string realFolder, string root, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(saved);
        var to = Index(Keyed(_libraryManager.GetItemList(new InternalItemsQuery { Recursive = true }), realFolder, root));
        var restored = 0;
        foreach (var entry in saved)
        {
            var target = Match(to, entry.Key, entry.Type, entry.IsVideo);
            if (target is null || target.Id == entry.ItemId)
            {
                continue;
            }

            foreach (var (userId, values) in entry.Data)
            {
                var user = _userManager.GetUserById(userId);
                if (user is not null)
                {
                    Apply(user, target, values, cancellationToken);
                    restored++;
                }
            }
        }

        _logger.LogInformation("Archive Folders: restored {Count} user data records under {Root}", restored, root);
    }

    private static bool IsEmpty(Values v)
        => !v.Played && v.PlayCount == 0 && !v.IsFavorite && v.PlaybackPositionTicks == 0 && v.Rating is null && v.Likes is null
            && v.LastPlayedDate is null && v.AudioStreamIndex is null && v.SubtitleStreamIndex is null;

    private static Dictionary<string, List<BaseItem>> Index(List<(string Key, BaseItem Item)> items)
        => items.GroupBy(i => i.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Select(i => i.Item).ToList(), StringComparer.Ordinal);

    private static BaseItem? Match(Dictionary<string, List<BaseItem>> to, string key, BaseItem item)
        => Match(to, key, item.GetType().FullName!, item is Video);

    private static BaseItem? Match(Dictionary<string, List<BaseItem>> to, string key, string type, bool isVideo)
    {
        if (!to.TryGetValue(key, out var candidates))
        {
            return null;
        }

        // Same type first; otherwise a single item of the same kind (a Basic archive item and
        // the view's item may be typed differently by the server).
        return candidates.FirstOrDefault(c => c.GetType().FullName == type)
            ?? (candidates.Count == 1 && (candidates[0] is Video) == isVideo ? candidates[0] : null);
    }

    /// <summary>Carries one item's user data and list entries; returns how many users had data.</summary>
    private async Task<int> CarryItem(IReadOnlyList<Jellyfin.Database.Implementations.Entities.User> users, BaseItem item, BaseItem target, CancellationToken cancellationToken)
    {
        var data = 0;
        foreach (var user in users)
        {
            var old = _userData.GetUserData(user, item);
            if (old is not null && !IsEmpty(Values.Of(old)))
            {
                Apply(user, target, Values.Of(old), cancellationToken);
                data++;
            }
        }

        await _libraryManager.RerouteLinkedChildReferencesAsync(item.Id, target.Id).ConfigureAwait(false);
        return data;
    }

    private void Apply(Jellyfin.Database.Implementations.Entities.User user, BaseItem target, Values v, CancellationToken cancellationToken)
    {
        var data = _userData.GetUserData(user, target);
        if (data is null)
        {
            return;
        }

        data.Played = v.Played;
        data.PlayCount = v.PlayCount;
        data.IsFavorite = v.IsFavorite;
        data.PlaybackPositionTicks = v.PlaybackPositionTicks;
        // Likes is derived from Rating (setting it rewrites Rating to 1 or 10): carry Rating only.
        data.Rating = v.Rating;
        data.LastPlayedDate = v.LastPlayedDate;
        data.AudioStreamIndex = v.AudioStreamIndex;
        data.SubtitleStreamIndex = v.SubtitleStreamIndex;
        _userData.SaveUserData(user, target, data, UserDataSaveReason.Import, cancellationToken);
    }

    /// <summary>Items under a root with their keys: the path relative to the root, or for a Basic archive item the path the view shows it at.</summary>
    private List<(string Key, BaseItem Item)> Keyed(IReadOnlyList<BaseItem> items, string realFolder, string root)
    {
        root = Path.TrimEndingDirectorySeparator(root);
        realFolder = Path.TrimEndingDirectorySeparator(realFolder);
        var result = new List<(string, BaseItem)>();
        foreach (var item in items)
        {
            var path = item.Path;
            if (string.IsNullOrEmpty(path) || item is CollectionFolder or AggregateFolder or UserRootFolder)
            {
                continue;
            }

            if (_archives.Paths.IsVirtual(path))
            {
                // Basic items exist only under the real folder.
                if (root != realFolder || _archives.Paths.Parse(path) is not { } parsed || !parsed.ArchivePath.StartsWith(realFolder + "/", StringComparison.Ordinal))
                {
                    continue;
                }

                var folder = Path.GetDirectoryName(parsed.ArchivePath)!;
                var relative = folder.Length > realFolder.Length ? folder[(realFolder.Length + 1)..] + "/" : string.Empty;
                result.Add((relative + string.Join('/', parsed.Names), item));
            }
            else if (path.StartsWith(root + "/", StringComparison.Ordinal))
            {
                result.Add((path[(root.Length + 1)..], item));
            }
            else if (path == root)
            {
                result.Add((string.Empty, item));
            }
        }

        return result;
    }

    /// <summary>One user's data of one item, as values.</summary>
    /// <param name="Played">Played.</param>
    /// <param name="PlayCount">Play count.</param>
    /// <param name="IsFavorite">Favourite.</param>
    /// <param name="PlaybackPositionTicks">Resume position.</param>
    /// <param name="Rating">Rating.</param>
    /// <param name="Likes">Likes.</param>
    /// <param name="LastPlayedDate">Last played.</param>
    /// <param name="AudioStreamIndex">Chosen audio stream.</param>
    /// <param name="SubtitleStreamIndex">Chosen subtitle stream.</param>
    internal readonly record struct Values(bool Played, int PlayCount, bool IsFavorite, long PlaybackPositionTicks, double? Rating, bool? Likes, DateTime? LastPlayedDate, int? AudioStreamIndex, int? SubtitleStreamIndex)
    {
        /// <summary>Copies the values of a user data record.</summary>
        /// <param name="d">The record.</param>
        /// <returns>The values.</returns>
        public static Values Of(UserItemData d)
            => new(d.Played, d.PlayCount, d.IsFavorite, d.PlaybackPositionTicks, d.Rating, d.Likes, d.LastPlayedDate, d.AudioStreamIndex, d.SubtitleStreamIndex);
    }

    /// <summary>User data of one item taken before a switch in place.</summary>
    /// <param name="Key">The item's key.</param>
    /// <param name="Type">The item's type.</param>
    /// <param name="IsVideo">Whether it is a video.</param>
    /// <param name="ItemId">The item's id.</param>
    /// <param name="Data">Values per user id.</param>
    internal sealed record Saved(string Key, string Type, bool IsVideo, Guid ItemId, Dictionary<Guid, Values> Data);
}
