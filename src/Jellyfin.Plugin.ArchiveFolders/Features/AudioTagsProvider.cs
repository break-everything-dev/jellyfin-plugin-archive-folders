// Parts of this file are adapted from Jellyfin 12.4, copyright Jellyfin Contributors (see NOTICE):
// MediaBrowser.Providers/MediaInfo/AudioFileProber.cs (FetchDataFromTags).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ArchiveFolders.Core.IO;
using ArchiveFolders.Core.Mapping;
using ATL;
using Jellyfin.Data.Enums;
using Jellyfin.Extensions;
using Jellyfin.Plugin.ArchiveFolders.Archives;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Extensions;
using MediaBrowser.Model.Net;

namespace Jellyfin.Plugin.ArchiveFolders.Features;

/// <summary>
/// Audio tags for audio inside archives (B6). The server reads tags with ATL from the file path
/// only (AudioFileProber.FetchDataFromTags, 12.4); this reads the same tags from the entry's
/// stream and applies them with the same rules. Embedded lyrics are not saved (they would be
/// written next to the media, which is inside an archive).
/// </summary>
public sealed class AudioTagsProvider : ICustomMetadataProvider<Audio>, ICustomMetadataProvider<AudioBook>, IHasOrder
{
    private const char Separator = '\u001F';

    private readonly ArchiveService _archives;
    private readonly FeatureGuard _guard;
    private readonly ILibraryManager _libraryManager;

    /// <summary>Initializes a new instance of the <see cref="AudioTagsProvider"/> class.</summary>
    /// <param name="archives">Archive service.</param>
    /// <param name="guard">Feature guard.</param>
    /// <param name="libraryManager">Library manager.</param>
    public AudioTagsProvider(ArchiveService archives, FeatureGuard guard, ILibraryManager libraryManager)
    {
        _archives = archives;
        _guard = guard;
        _libraryManager = libraryManager;
    }

    /// <inheritdoc />
    public string Name => "Archive Folders: audio tags";

    /// <inheritdoc />
    public int Order => 101;

    /// <inheritdoc />
    public Task<ItemUpdateType> FetchAsync(Audio item, MetadataRefreshOptions options, CancellationToken cancellationToken) => Fetch(item, options);

    /// <inheritdoc />
    public Task<ItemUpdateType> FetchAsync(AudioBook item, MetadataRefreshOptions options, CancellationToken cancellationToken) => Fetch(item, options);

    private static string? Clean(string? tag) => string.IsNullOrEmpty(tag) ? null : tag.TruncateAtNull();

    private static bool TryField(Track track, string key, out string? value)
    {
        if (track.AdditionalFields.TryGetValue(key, out value) || track.AdditionalFields.TryGetValue("track." + key.Trim().Replace(' ', '_').ToLowerInvariant(), out value))
        {
            value = Clean(value);
            return true;
        }

        value = null;
        return false;
    }

    private static string[] Split(string? value, LibraryOptions libraryOptions)
    {
        var parts = string.IsNullOrEmpty(value) ? [] : value.Split(Separator);
        return libraryOptions.UseCustomTagDelimiters
            ? parts.SelectMany(p => SplitCustom(p, libraryOptions.GetCustomTagDelimiters(), libraryOptions.DelimiterWhitelist)).ToArray()
            : parts;
    }

    private static List<string> SplitCustom(string value, char[] delimiters, string[] whitelist)
    {
        var items = new List<string>();
        var temp = value;
        foreach (var keep in whitelist)
        {
            if (string.IsNullOrWhiteSpace(keep))
            {
                continue;
            }

            var before = temp;
            temp = temp.Replace(keep, string.Empty, StringComparison.OrdinalIgnoreCase);
            if (!string.Equals(temp, before, StringComparison.OrdinalIgnoreCase))
            {
                items.Add(keep);
            }
        }

        items.AddRange(temp.Split(delimiters, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).DistinctNames());
        return items;
    }

    private static string? FirstId(string tag, LibraryOptions libraryOptions)
    {
        var value = tag.Split(Separator).FirstOrDefault();
        return value is not null && libraryOptions.UseCustomTagDelimiters
            ? SplitCustom(value, libraryOptions.GetCustomTagDelimiters(), libraryOptions.DelimiterWhitelist).FirstOrDefault()
            : value;
    }

    private Task<ItemUpdateType> Fetch(Audio audio, MetadataRefreshOptions options)
    {
        ArgumentNullException.ThrowIfNull(audio);
        ArgumentNullException.ThrowIfNull(options);
        if (!_archives.Paths.IsVirtual(audio.Path) || !options.EnableRemoteContentProbe || audio.IsLocked)
        {
            return Task.FromResult(ItemUpdateType.None);
        }

        var changed = _guard.Run(FeatureGuard.AudioTags, () => Apply(audio, options), false);
        return Task.FromResult(changed ? ItemUpdateType.MetadataImport : ItemUpdateType.None);
    }

    private bool Apply(Audio audio, MetadataRefreshOptions options)
    {
        using var lease = _archives.Find(audio.Path);
        if (lease?.Node is not VirtualFile file)
        {
            return false;
        }

        Track track;
        using (var stream = new ByteSourceStream(file.OpenRead(), ownsSource: true))
        {
            track = new Track(stream, MimeTypes.GetMimeType(file.Name) ?? "application/octet-stream");
        }

        var libraryOptions = _libraryManager.GetLibraryOptions(audio);
        var title = Clean(track.Title)?.Trim();
        var album = Clean(track.Album)?.Trim();
        var albumArtistTag = Clean(track.AlbumArtist);
        var artistTag = Clean(track.Artist);
        var composer = Clean(track.Composer);
        var genre = Clean(track.Genre);

        if (audio.SupportsPeople && !audio.LockedFields.Contains(MetadataField.Cast))
        {
            var people = new List<PersonInfo>();
            string[]? albumArtists = null;
            if (libraryOptions.PreferNonstandardArtistsTag && TryField(track, "ALBUMARTISTS", out var aa) && aa is not null)
            {
                albumArtists = aa.Split(Separator);
            }

            if (albumArtists is null || albumArtists.Length == 0)
            {
                albumArtists = string.IsNullOrEmpty(albumArtistTag) ? [] : albumArtistTag.Split(Separator);
            }

            if (libraryOptions.UseCustomTagDelimiters)
            {
                albumArtists = albumArtists.SelectMany(a => SplitCustom(a, libraryOptions.GetCustomTagDelimiters(), libraryOptions.DelimiterWhitelist)).ToArray();
            }

            string[]? performers = null;
            if (libraryOptions.PreferNonstandardArtistsTag && TryField(track, "ARTISTS", out var ar) && ar is not null)
            {
                performers = ar.Split(Separator);
            }

            if (performers is null || performers.Length == 0)
            {
                performers = string.IsNullOrEmpty(artistTag) ? [] : artistTag.Split(Separator);
            }

            if (libraryOptions.UseCustomTagDelimiters)
            {
                performers = performers.SelectMany(p => SplitCustom(p, libraryOptions.GetCustomTagDelimiters(), libraryOptions.DelimiterWhitelist)).ToArray();
            }

            if (audio is AudioBook)
            {
                var authors = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var author in (albumArtists.Length > 0 ? albumArtists : performers).Where(a => !string.IsNullOrWhiteSpace(a)))
                {
                    authors.Add(author.Trim());
                    PeopleHelper.AddPerson(people, new PersonInfo { Name = author.Trim(), Type = PersonKind.Author });
                }

                foreach (var narrator in (composer ?? string.Empty).Split(Separator).Where(c => !string.IsNullOrWhiteSpace(c)))
                {
                    PeopleHelper.AddPerson(people, new PersonInfo { Name = narrator.Trim(), Type = PersonKind.Narrator });
                }

                foreach (var performer in performers.Where(p => !string.IsNullOrWhiteSpace(p) && !authors.Contains(p.Trim())))
                {
                    PeopleHelper.AddPerson(people, new PersonInfo { Name = performer.Trim(), Type = PersonKind.Actor });
                }
            }
            else
            {
                foreach (var albumArtist in albumArtists.Where(a => !string.IsNullOrWhiteSpace(a)))
                {
                    PeopleHelper.AddPerson(people, new PersonInfo { Name = albumArtist, Type = PersonKind.AlbumArtist });
                }

                foreach (var performer in performers.Where(p => !string.IsNullOrWhiteSpace(p)))
                {
                    PeopleHelper.AddPerson(people, new PersonInfo { Name = performer, Type = PersonKind.Artist });
                }

                foreach (var c in (composer ?? string.Empty).Split(Separator).Where(c => !string.IsNullOrWhiteSpace(c)))
                {
                    PeopleHelper.AddPerson(people, new PersonInfo { Name = c, Type = PersonKind.Composer });
                }
            }

            _libraryManager.UpdatePeople(audio, people);

            if ((options.ReplaceAllMetadata && performers.Length != 0) || (!options.ReplaceAllMetadata && (audio.Artists is null || audio.Artists.Count == 0)))
            {
                audio.Artists = performers;
            }

            if (albumArtists.Length == 0)
            {
                albumArtists = performers;
            }

            if ((options.ReplaceAllMetadata && albumArtists.Length != 0) || (!options.ReplaceAllMetadata && (audio.AlbumArtists is null || audio.AlbumArtists.Count == 0)))
            {
                audio.AlbumArtists = albumArtists;
            }
        }

        if (!audio.LockedFields.Contains(MetadataField.Name) && !string.IsNullOrEmpty(title))
        {
            audio.Name = title;
        }

        var trackNumber = track.TrackNumber is null or 0 ? null : track.TrackNumber;
        var discNumber = track.DiscNumber is null or 0 ? null : track.DiscNumber;
        if (options.ReplaceAllMetadata)
        {
            audio.Album = album ?? audio.Album;
            audio.IndexNumber = trackNumber ?? audio.IndexNumber;
            audio.ParentIndexNumber = discNumber ?? audio.ParentIndexNumber;
        }
        else
        {
            audio.Album ??= album;
            audio.IndexNumber ??= trackNumber;
            audio.ParentIndexNumber ??= discNumber;
        }

        if (track.Date.HasValue)
        {
            audio.PremiereDate = track.Date;
        }

        var year = track.Year is null or 0 ? audio.ProductionYear : track.Year;
        if (year.HasValue)
        {
            audio.ProductionYear = year;
            if (!audio.PremiereDate.HasValue || audio.PremiereDate == default(DateTime))
            {
                try
                {
                    audio.PremiereDate = new DateTime(year.Value, 1, 1, 0, 0, 0, DateTimeKind.Unspecified);
                }
                catch (ArgumentOutOfRangeException)
                {
                    // Invalid year tag: the server logs and keeps no date.
                }
            }
        }

        if (!audio.LockedFields.Contains(MetadataField.Genres))
        {
            var genres = Split(genre, libraryOptions).Trimmed().Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (options.ReplaceAllMetadata || audio.Genres is null || audio.Genres.Length == 0 || audio.Genres.All(string.IsNullOrWhiteSpace))
            {
                audio.Genres = genres;
            }
        }

        if (audio is AudioBook && !audio.LockedFields.Contains(MetadataField.Overview))
        {
            var description = Clean(track.Description);
            var overview = !string.IsNullOrWhiteSpace(description) ? description : Clean(track.Comment);
            if (!string.IsNullOrWhiteSpace(overview) && (options.ReplaceAllMetadata || string.IsNullOrEmpty(audio.Overview)))
            {
                audio.Overview = overview;
            }

            var publisher = Clean(track.Publisher);
            if (!string.IsNullOrWhiteSpace(publisher) && (options.ReplaceAllMetadata || audio.Studios is null || audio.Studios.Length == 0))
            {
                audio.SetStudios([publisher]);
            }
        }

        if (TryField(track, "REPLAYGAIN_TRACK_GAIN", out var gain) && gain is not null)
        {
            gain = gain.EndsWith("db", StringComparison.OrdinalIgnoreCase) ? gain[..^2].Trim() : gain;
            if (float.TryParse(gain, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && float.IsFinite(value))
            {
                audio.NormalizationGain = value;
            }
        }

        if (audio.AlbumEntity is { NormalizationGain: null } albumEntity && TryField(track, "REPLAYGAIN_ALBUM_GAIN", out var albumGain) && albumGain is not null)
        {
            albumGain = albumGain.EndsWith("db", StringComparison.OrdinalIgnoreCase) ? albumGain[..^2].Trim() : albumGain;
            if (float.TryParse(albumGain, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && float.IsFinite(value))
            {
                albumEntity.NormalizationGain = value;
            }
        }

        SetId(audio, track, MetadataProvider.MusicBrainzArtist, options, libraryOptions, "MUSICBRAINZ_ARTISTID", "MusicBrainz Artist Id");
        SetId(audio, track, MetadataProvider.MusicBrainzAlbumArtist, options, libraryOptions, "MUSICBRAINZ_ALBUMARTISTID", "MusicBrainz Album Artist Id");
        SetId(audio, track, MetadataProvider.MusicBrainzAlbum, options, libraryOptions, "MUSICBRAINZ_ALBUMID", "MusicBrainz Album Id");
        SetId(audio, track, MetadataProvider.MusicBrainzReleaseGroup, options, libraryOptions, "MUSICBRAINZ_RELEASEGROUPID", "MusicBrainz Release Group Id");
        SetId(audio, track, MetadataProvider.MusicBrainzTrack, options, libraryOptions, "MUSICBRAINZ_RELEASETRACKID", "MusicBrainz Release Track Id");
        if (options.ReplaceAllMetadata || !audio.TryGetProviderId(MetadataProvider.MusicBrainzRecording, out _))
        {
            if ((TryField(track, "MUSICBRAINZ_TRACKID", out var recording) || TryField(track, "MusicBrainz Track Id", out recording)) && !string.IsNullOrEmpty(recording))
            {
                audio.TrySetProviderId(MetadataProvider.MusicBrainzRecording, recording);
            }
            else if (TryField(track, "UFID", out var ufid) && ufid?.Split('\0') is [var owner, var identifier]
                && owner.Contains("musicbrainz.org", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(identifier))
            {
                audio.TrySetProviderId(MetadataProvider.MusicBrainzRecording, identifier);
            }
        }

        return true;
    }

    private static void SetId(Audio audio, Track track, MetadataProvider provider, MetadataRefreshOptions options, LibraryOptions libraryOptions, string key, string altKey)
    {
        if (!options.ReplaceAllMetadata && audio.TryGetProviderId(provider, out _))
        {
            return;
        }

        if ((TryField(track, key, out var value) || TryField(track, altKey, out value)) && !string.IsNullOrEmpty(value))
        {
            audio.TrySetProviderId(provider, FirstId(value, libraryOptions));
        }
    }
}
