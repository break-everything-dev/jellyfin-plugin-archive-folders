// Parts of this file are adapted from Jellyfin 12.4, copyright Jellyfin Contributors (see NOTICE):
// MediaBrowser.LocalMetadata/Images/LocalImageProvider.cs and EpisodeLocalImageProvider.cs.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using ArchiveFolders.Core.IO;
using ArchiveFolders.Core.Mapping;
using Jellyfin.Plugin.ArchiveFolders.Archives;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;

namespace Jellyfin.Plugin.ArchiveFolders.Features;

/// <summary>
/// Artwork files inside archives (poster.jpg, fanart.jpg, folder.jpg, "name-thumb.jpg"...). Mirrors
/// LocalImageProvider and EpisodeLocalImageProvider (12.4), which only look at items whose path is a
/// local file. Each image is copied to a fixed name in the item's metadata folder (see Localise).
/// </summary>
public sealed class ArchiveLocalImages : ILocalImageProvider, IHasOrder
{
    /// <summary>The largest artwork file that is copied (decision, 2026-12-07).</summary>
    public const long MaxImageBytes = 10L * 1024 * 1024;

    /// <summary>Name of the folder, inside an item's metadata folder, holding copied artwork.</summary>
    public const string ArtworkFolder = "archive-artwork";

    private static readonly string[] _commonNames = ["poster", "folder", "cover", "default"];
    private static readonly string[] _musicNames = ["folder", "poster", "cover", "jacket", "default", "albumart"];
    private static readonly string[] _seriesNames = ["poster", "folder", "cover", "default", "show"];
    private static readonly string[] _videoNames = ["poster", "folder", "cover", "default", "movie"];

    private readonly ArchiveService _archives;
    private readonly FeatureGuard _guard;
    private readonly IFileSystem _fileSystem;
    private readonly PluginContext _plugin;
    private readonly Notices _notices;
    private readonly HashSet<string> _warnedTooBig = new(StringComparer.Ordinal);
    private readonly object[] _copyLocks = Enumerable.Range(0, 64).Select(_ => new object()).ToArray();

    /// <summary>Initializes a new instance of the <see cref="ArchiveLocalImages"/> class.</summary>
    /// <param name="archives">Archive service.</param>
    /// <param name="guard">Feature guard.</param>
    /// <param name="fileSystem">File system.</param>
    /// <param name="plugin">Plugin access.</param>
    /// <param name="notices">Warnings.</param>
    public ArchiveLocalImages(ArchiveService archives, FeatureGuard guard, IFileSystem fileSystem, PluginContext plugin, Notices notices)
    {
        _archives = archives;
        _guard = guard;
        _fileSystem = fileSystem;
        _plugin = plugin;
        _notices = notices;
    }

    /// <inheritdoc />
    public string Name => "Archive Folders: local images";

    /// <inheritdoc />
    public int Order => 0;

    /// <inheritdoc />
    public bool Supports(BaseItem item)
        => item is not null && _archives.Paths.IsVirtual(item.Path) && _guard.IsOn(FeatureGuard.LocalArtwork) && _plugin.Configuration.UseArchiveArtwork
            && item is not Photo && !(item is Audio && item is not AudioBook);

    /// <inheritdoc />
    public IEnumerable<LocalImageInfo> GetImages(BaseItem item, IDirectoryService directoryService)
    {
        ArgumentNullException.ThrowIfNull(item);
        return _guard.Run<IEnumerable<LocalImageInfo>>(FeatureGuard.LocalArtwork, () => Find(item).Select(i => Localise(item, i)).OfType<LocalImageInfo>().ToList(), []);
    }

    /// <summary>
    /// The server turns any image that is not a local file into a copy in the item's metadata folder
    /// when it saves the item (LibraryManager.UpdateImagesAsync, 12.4), so a loopback address would
    /// be replaced and then offered again on every refresh. The artwork is therefore copied once to a
    /// fixed name in the same metadata folder (where the server's own copy would go, and which is
    /// removed with the item), and refreshed only when the archive entry changes. Only image files
    /// up to <see cref="MaxImageBytes"/> are copied (larger ones are skipped with a warning), and only
    /// while "Use artwork found inside archives" is on; media never is (R5.4).
    /// </summary>
    private LocalImageInfo? Localise(BaseItem item, LocalImageInfo image)
    {
        var entry = image.FileInfo;
        if (entry.Length <= 0)
        {
            return null;
        }

        if (entry.Length > MaxImageBytes)
        {
            bool first;
            lock (_warnedTooBig)
            {
                first = _warnedTooBig.Add(entry.FullName);
            }

            if (first)
            {
                var where = _archives.Paths.Parse(entry.FullName) is { } p ? $"'{string.Join('/', p.Names)}' in '{p.ArchivePath}'" : entry.Name;
                _notices.Warn($"Skipping artwork {where}: {entry.Length / (1024.0 * 1024):0.0} MB is over the {MaxImageBytes / (1024 * 1024)} MB limit for artwork copied from archives.");
            }

            return null;
        }

        var dir = Path.Combine(item.GetInternalMetadataPath(), ArtworkFolder);
        // A short, stable name per entry: a file name may not exceed 255 bytes, an entry path can.
        // Keyed by archive and entry names, not the loopback address, so a port move changes nothing.
        var parsed = _archives.Paths.Parse(entry.FullName);
        if (parsed is null)
        {
            return null;
        }

        var key = parsed.Value.ArchivePath + "\0" + string.Join('\0', parsed.Value.Names);
        var name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..32].ToLowerInvariant() + entry.Extension;
        var dest = Path.Combine(dir, name);
        // The server can refresh one item on two threads at once (a library scan and an image
        // refresh); one writer per copy, and the second finds the copy already done.
        lock (_copyLocks[(int)((uint)StringComparer.Ordinal.GetHashCode(dest) % (uint)_copyLocks.Length)])
        {
            if (!Copy(entry, dir, dest))
            {
                return null;
            }
        }

        return new LocalImageInfo { FileInfo = _fileSystem.GetFileInfo(dest), Type = image.Type };
    }

    /// <summary>Makes sure the copy at <paramref name="dest"/> is current; false if the entry is gone.</summary>
    private bool Copy(FileSystemMetadata entry, string dir, string dest)
    {
        var current = new FileInfo(dest);
        if (!current.Exists || current.Length != entry.Length || current.LastWriteTimeUtc != entry.LastWriteTimeUtc)
        {
            Directory.CreateDirectory(dir);
            using (var lease = _archives.Find(entry.FullName))
            {
                if (lease?.Node is not VirtualFile file)
                {
                    return false;
                }

                var temp = dest + ".partial";
                using (var source = new ByteSourceStream(file.OpenRead(), ownsSource: true))
                using (var target = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    source.CopyTo(target);
                }

                File.Move(temp, dest, true);
                File.SetLastWriteTimeUtc(dest, entry.LastWriteTimeUtc);
            }
        }

        return true;
    }

    private static string NameWithoutExtension(BaseItem item)
    {
        var name = VirtualPaths.UnescapeSegment(item.Path![(item.Path!.LastIndexOf('/') + 1)..]);
        return item.IsFolder ? name : Path.GetFileNameWithoutExtension(name);
    }

    private static List<FileSystemMetadata> Images(IEnumerable<FileSystemMetadata> entries, bool includeDirectories)
        => entries
            .Where(i => (includeDirectories && i.IsDirectory) || BaseItem.SupportedImageExtensions.Contains(i.Extension, StringComparer.OrdinalIgnoreCase))
            .OrderBy(i => Array.IndexOf(BaseItem.SupportedImageExtensions, i.Extension ?? string.Empty))
            .ToList();

    private static FileSystemMetadata? GetImage(IReadOnlyList<FileSystemMetadata> files, string name, string? prefix = null)
    {
        var length = name.Length + (prefix?.Length ?? 0);
        foreach (var file in files)
        {
            if (file.IsDirectory || file.Length <= 0)
            {
                continue;
            }

            var fileName = Path.GetFileNameWithoutExtension(file.Name);
            if (fileName.Length == length
                && fileName.StartsWith(prefix ?? string.Empty, StringComparison.OrdinalIgnoreCase)
                && fileName.EndsWith(name, StringComparison.OrdinalIgnoreCase))
            {
                return file;
            }
        }

        return null;
    }

    private static bool Add(IReadOnlyList<FileSystemMetadata> files, List<LocalImageInfo> images, string name, ImageType type, string? prefix = null)
    {
        var image = GetImage(files, name, prefix);
        if (image is null)
        {
            return false;
        }

        images.Add(new LocalImageInfo { FileInfo = image, Type = type });
        return true;
    }

    private static bool Add(IReadOnlyList<FileSystemMetadata> files, List<LocalImageInfo> images, string name, string prefix, bool mixed, ImageType type)
    {
        var added = Add(files, images, name, type, prefix);
        if (!mixed && Add(files, images, name, type))
        {
            added = true;
        }

        return added;
    }

    private static void AddBackdrops(IReadOnlyList<FileSystemMetadata> files, List<LocalImageInfo> images, string prefix, string first, string subsequent, bool mixed)
    {
        if (!string.IsNullOrEmpty(prefix))
        {
            Add(files, images, prefix + first, ImageType.Backdrop);
            AddNumbered(files, images, prefix + subsequent);
        }

        if (!mixed)
        {
            Add(files, images, first, ImageType.Backdrop);
            AddNumbered(files, images, subsequent);
        }
    }

    private static void AddNumbered(IReadOnlyList<FileSystemMetadata> files, List<LocalImageInfo> images, string subsequent)
    {
        var unfound = 0;
        for (var i = 1; i <= 20; i++)
        {
            if (!Add(files, images, subsequent + i.ToString(CultureInfo.InvariantCulture), ImageType.Backdrop))
            {
                unfound++;
                if (unfound >= 3)
                {
                    break;
                }
            }
        }
    }

    private IEnumerable<LocalImageInfo> Find(BaseItem item)
    {
        var ds = new ArchiveDirectoryService(_archives, _fileSystem);
        var containing = item.IsFolder ? item.Path! : MediaInfoProvider.ParentOf(item.Path!);
        var name = NameWithoutExtension(item);

        if (item is Episode)
        {
            return EpisodeImages(ds, containing, name);
        }

        var files = Images(ds.GetFileSystemEntries(containing), true);
        var images = new List<LocalImageInfo>();
        if (item is Season season)
        {
            SeasonImagesFromSeries(season, images, ds);
        }

        var prefix = name + "-";
        var mixed = item.IsInMixedFolder;
        Primary(item, images, files, name, prefix, mixed);

        var isSong = item.GetType() == typeof(Audio);
        if (!isSong && item is not Person)
        {
            if (!Add(files, images, "logo", prefix, mixed, ImageType.Logo))
            {
                Add(files, images, "clearlogo", prefix, mixed, ImageType.Logo);
            }

            Add(files, images, "clearart", prefix, mixed, ImageType.Art);
        }

        if (item is MusicAlbum)
        {
            if (!Add(files, images, "cdart", prefix, mixed, ImageType.Disc))
            {
                Add(files, images, "disc", prefix, mixed, ImageType.Disc);
            }
        }
        else if (item is Video or BoxSet)
        {
            if (!Add(files, images, "disc", prefix, mixed, ImageType.Disc) && !Add(files, images, "cdart", prefix, mixed, ImageType.Disc))
            {
                Add(files, images, "discart", prefix, mixed, ImageType.Disc);
            }
        }

        if (!isSong && item is not Person)
        {
            Add(files, images, "banner", prefix, mixed, ImageType.Banner);
            if (!Add(files, images, "landscape", prefix, mixed, ImageType.Thumb))
            {
                Add(files, images, "thumb", prefix, mixed, ImageType.Thumb);
            }

            Backdrops(images, files, name, prefix, mixed, ds);
        }

        return images;
    }

    private static void Primary(BaseItem item, List<LocalImageInfo> images, List<FileSystemMetadata> files, string name, string prefix, bool mixed)
    {
        var names = item switch
        {
            MusicAlbum or MusicArtist or PhotoAlbum => _musicNames,
            Person => ["folder", "poster"],
            Series => _seriesNames,
            Video and not Episode => _videoNames,
            _ => _commonNames,
        };

        if (!string.IsNullOrEmpty(name) && Add(files, images, name, ImageType.Primary))
        {
            return;
        }

        if (names.Any(n => Add(files, images, n, ImageType.Primary, prefix)))
        {
            return;
        }

        if (!mixed)
        {
            _ = names.Any(n => Add(files, images, n, ImageType.Primary));
        }
    }

    private static void Backdrops(List<LocalImageInfo> images, List<FileSystemMetadata> files, string name, string prefix, bool mixed, ArchiveDirectoryService ds)
    {
        if (!string.IsNullOrEmpty(name))
        {
            Add(files, images, name + "-fanart", ImageType.Backdrop, prefix);
            if (!mixed)
            {
                Add(files, images, name + "-fanart", ImageType.Backdrop);
            }
        }

        AddBackdrops(files, images, prefix, "fanart", "fanart-", mixed);
        AddBackdrops(files, images, prefix, "background", "background-", mixed);
        AddBackdrops(files, images, prefix, "art", "art-", mixed);

        var extraFanart = files.FirstOrDefault(i => string.Equals(i.Name, "extrafanart", StringComparison.OrdinalIgnoreCase));
        if (extraFanart is not null)
        {
            images.AddRange(Images(ds.GetFileSystemEntries(extraFanart.FullName), false)
                .Where(i => i.Length > 0)
                .Select(i => new LocalImageInfo { FileInfo = i, Type = ImageType.Backdrop }));
        }

        AddBackdrops(files, images, prefix, "backdrop", "backdrop", mixed);
    }

    private static void SeasonImagesFromSeries(Season season, List<LocalImageInfo> images, ArchiveDirectoryService ds)
    {
        var series = season.Series;
        if (!season.IndexNumber.HasValue || series?.Path is null)
        {
            return;
        }

        var seriesFiles = series.IsFileProtocol
            ? []
            : Images(ds.GetFileSystemEntries(series.Path), false);
        var prefix = season.Name.Replace(" ", string.Empty, StringComparison.Ordinal).ToLowerInvariant();
        var marker = season.IndexNumber.Value == 0 ? "-specials" : season.IndexNumber.Value.ToString("00", CultureInfo.InvariantCulture);
        var prefixes = new List<string> { prefix };
        if (!string.Equals(prefix, marker, StringComparison.OrdinalIgnoreCase))
        {
            prefixes.Add("season" + marker);
        }

        foreach (var p in prefixes)
        {
            Add(seriesFiles, images, p + "-poster", ImageType.Primary);
            Add(seriesFiles, images, p + "-fanart", ImageType.Backdrop);
            Add(seriesFiles, images, p + "-banner", ImageType.Banner);
            Add(seriesFiles, images, p + "-landscape", ImageType.Thumb);
        }
    }

    private static List<LocalImageInfo> EpisodeImages(ArchiveDirectoryService ds, string parent, string name)
    {
        var list = EpisodeImagesIn(ds.GetFiles(parent), name);
        var metadata = ds.GetDirectories(parent).FirstOrDefault(d => d.Name.Equals("metadata", StringComparison.Ordinal));
        if (metadata is not null)
        {
            list.AddRange(EpisodeImagesIn(ds.GetFiles(metadata.FullName), name));
        }

        return list;
    }

    private static List<LocalImageInfo> EpisodeImagesIn(List<FileSystemMetadata> files, string name)
    {
        var list = new List<LocalImageInfo>(1);
        var thumb = name + "-thumb";
        foreach (var file in files.Where(f => BaseItem.SupportedImageExtensions.Contains(f.Extension, StringComparer.OrdinalIgnoreCase)))
        {
            var current = Path.GetFileNameWithoutExtension(file.Name);
            if (name.Equals(current, StringComparison.OrdinalIgnoreCase) || current.Equals(thumb, StringComparison.OrdinalIgnoreCase))
            {
                list.Add(new LocalImageInfo { FileInfo = file, Type = ImageType.Primary });
            }
        }

        return list;
    }
}
