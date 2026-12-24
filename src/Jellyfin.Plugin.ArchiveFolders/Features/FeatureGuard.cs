using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Plugin.ArchiveFolders.Archives;
using MediaBrowser.Controller;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.ArchiveFolders.Features;

/// <summary>
/// Isolates every feature Basic mode re-implements (R7.5): a feature that throws, or whose server
/// interface is missing, switches itself off with one warning, and nothing else is affected.
/// Playback and scanning never run through a guard.
/// </summary>
public sealed class FeatureGuard
{
    /// <summary>Episode, season and track numbers from entry names.</summary>
    public const string EpisodeNumbers = "Episode numbers";

    /// <summary>Music artist and multi-disc album folders made of archives.</summary>
    public const string MusicFolders = "Music artist and album folders";

    /// <summary>Audio tags (artist, album artist, album, track...).</summary>
    public const string AudioTags = "Audio tags";

    /// <summary>External subtitles and audio files next to a video.</summary>
    public const string ExternalStreams = "External subtitles and audio";

    /// <summary>Embedded images and screen grabs.</summary>
    public const string Images = "Embedded images and screen grabs";

    /// <summary>Local artwork files (folder.jpg, poster.jpg...).</summary>
    public const string LocalArtwork = "Local artwork";

    /// <summary>NFO files.</summary>
    public const string Nfo = "NFO metadata";

    /// <summary>Trickplay (seek-bar thumbnails).</summary>
    public const string Trickplay = "Trickplay";

    /// <summary>Handing memory back to the system after bursts of work (glibc malloc_trim).</summary>
    public const string MemoryReturn = "Memory return after bursts";

    /// <summary>Gets all feature names.</summary>
    public static readonly IReadOnlyList<string> All = [MusicFolders, EpisodeNumbers, AudioTags, ExternalStreams, Images, LocalArtwork, Nfo, Trickplay, MemoryReturn];

    private static readonly Dictionary<string, string> Descriptions = new(StringComparer.Ordinal)
    {
        [MusicFolders] = "Recognises artist and album folders made of archives. Off: they show as plain folders.",
        [EpisodeNumbers] = "Reads season and episode numbers from the names inside archives. Off: those episodes have no numbers.",
        [AudioTags] = "Reads artist, album, title and other tags of songs inside archives. Off: those songs show their file names.",
        [ExternalStreams] = "Offers subtitle and audio files that lie next to a video inside an archive. Off: only what is in the video itself.",
        [Images] = "Uses covers embedded in media files and takes screen grabs of videos inside archives. Off: those items have no picture of their own.",
        [LocalArtwork] = "Uses poster.jpg, folder.jpg and similar files inside archives. Off: those files are ignored.",
        [Nfo] = "Reads NFO files inside archives. Off: those files are ignored.",
        [Trickplay] = "Makes the small preview pictures on the seek bar for videos inside archives, in libraries where Jellyfin's trickplay option is on. Off: no previews for them.",
        [MemoryReturn] = "After a burst of work, such as a scan, gives memory that is no longer needed back to the system (both modes, Linux). Off: Jellyfin keeps hold of it; nothing else changes.",
    };

    private readonly PluginContext _plugin;
    private readonly IServerApplicationHost _host;
    private readonly ILogger<FeatureGuard> _logger;
    private readonly ConcurrentDictionary<string, string> _failed = new(StringComparer.Ordinal);

    /// <summary>Initializes a new instance of the <see cref="FeatureGuard"/> class.</summary>
    /// <param name="plugin">Plugin access.</param>
    /// <param name="host">Server host, for its version in warnings.</param>
    /// <param name="logger">Logger.</param>
    public FeatureGuard(PluginContext plugin, IServerApplicationHost host, ILogger<FeatureGuard> logger)
    {
        _plugin = plugin;
        _host = host;
        _logger = logger;
    }

    /// <summary>Gets whether a feature may run.</summary>
    /// <param name="feature">Feature name.</param>
    /// <returns>True if on.</returns>
    public bool IsOn(string feature)
        => !_failed.ContainsKey(feature) && !(_plugin.Configuration.DisabledFeatures ?? []).Contains(feature, StringComparer.OrdinalIgnoreCase);

    /// <summary>Gets the state of every feature for the settings page.</summary>
    /// <returns>One entry per feature.</returns>
    public IReadOnlyList<Api.FeatureStatus> States()
        => All.Select(f =>
        {
            var disabled = (_plugin.Configuration.DisabledFeatures ?? []).Contains(f, StringComparer.OrdinalIgnoreCase);
            return new Api.FeatureStatus
            {
                Name = f,
                Description = Descriptions[f],
                Disabled = disabled,
                State = _failed.TryGetValue(f, out var why) ? "off - " + why : disabled ? "switched off in the settings" : "on",
            };
        }).ToList();

    /// <summary>Runs a feature; on any failure the feature switches off and the fallback is returned.</summary>
    /// <typeparam name="T">Result type.</typeparam>
    /// <param name="feature">Feature name.</param>
    /// <param name="work">The work.</param>
    /// <param name="fallback">Result when the feature is off or fails.</param>
    /// <returns>The result.</returns>
    public async Task<T> RunAsync<T>(string feature, Func<Task<T>> work, T fallback)
    {
        ArgumentNullException.ThrowIfNull(work);
        if (!IsOn(feature))
        {
            return fallback;
        }

        try
        {
            return await work().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Fail(feature, ex);
            return fallback;
        }
    }

    /// <summary>Runs a synchronous feature; on any failure the feature switches off and the fallback is returned.</summary>
    /// <typeparam name="T">Result type.</typeparam>
    /// <param name="feature">Feature name.</param>
    /// <param name="work">The work.</param>
    /// <param name="fallback">Result when the feature is off or fails.</param>
    /// <returns>The result.</returns>
    public T Run<T>(string feature, Func<T> work, T fallback)
    {
        ArgumentNullException.ThrowIfNull(work);
        if (!IsOn(feature))
        {
            return fallback;
        }

        try
        {
            return work();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Fail(feature, ex);
            return fallback;
        }
    }

    /// <summary>Checks at start-up that the server members a feature relies on exist; switches it off if not.</summary>
    /// <param name="feature">Feature name.</param>
    /// <param name="check">Returns null if all is present, else what is missing.</param>
    public void CheckInterface(string feature, Func<string?> check)
    {
        ArgumentNullException.ThrowIfNull(check);
        string? missing;
        try
        {
            missing = check();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            missing = ex.Message;
        }

        if (missing is not null)
        {
            Fail(feature, new MissingMemberException(missing));
        }
    }

    private void Fail(string feature, Exception ex)
    {
        var why = $"failed and is off; it needs updating for Jellyfin {_host.ApplicationVersionString}: {ex.GetType().Name}: {LogSafety.Redact(ex.Message)}";
        if (_failed.TryAdd(feature, why))
        {
            _logger.LogWarning("Archive Folders: {Feature} {Why} ({Error})", feature, why, LogSafety.Redact(ex));
        }
    }
}
