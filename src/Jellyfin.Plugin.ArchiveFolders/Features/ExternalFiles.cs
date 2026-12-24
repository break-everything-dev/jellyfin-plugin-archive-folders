// Parts of this file are adapted from Jellyfin 12.4, copyright Jellyfin Contributors (see NOTICE):
// MediaBrowser.Providers/MediaInfo/MediaInfoResolver.cs.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Emby.Naming.Common;
using Emby.Naming.ExternalFiles;
using Jellyfin.Plugin.ArchiveFolders.Archives;
using MediaBrowser.Model.Dlna;
using MediaBrowser.Model.Globalization;

namespace Jellyfin.Plugin.ArchiveFolders.Features;

/// <summary>
/// The external subtitle and audio files of a video, found the way the server's MediaInfoResolver
/// finds them next to a real file (12.4): same folder, the video's name as prefix followed by a
/// media-flag delimiter, recognised by the server's own <see cref="ExternalPathParser"/>.
/// </summary>
internal static class ExternalFiles
{
    /// <summary>Gets the candidate files of one type, before probing.</summary>
    /// <param name="videoPath">Plugin path of the video.</param>
    /// <param name="siblings">Plugin paths of the files in the video's folder.</param>
    /// <param name="naming">Naming options.</param>
    /// <param name="localization">Localization manager.</param>
    /// <param name="type">Subtitle or audio.</param>
    /// <returns>The candidates with their parsed details.</returns>
    public static IEnumerable<(string Path, ExternalPathParserResult Info)> Candidates(string videoPath, IEnumerable<string> siblings, NamingOptions naming, ILocalizationManager localization, DlnaProfileType type)
    {
        var parser = new ExternalPathParser(naming, localization, type);
        var prefix = Path.GetFileNameWithoutExtension(videoPath);
        foreach (var file in siblings.Where(f => !string.Equals(f, videoPath, StringComparison.Ordinal)))
        {
            var name = Path.GetFileNameWithoutExtension(file);
            if (name.Length < prefix.Length
                || !name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                || (name.Length != prefix.Length && !naming.MediaFlagDelimiters.Contains(name[prefix.Length])))
            {
                continue;
            }

            var info = parser.ParseFile(file, VirtualPaths.UnescapeSegment(name[prefix.Length..]));
            if (info is null || file.EndsWith(".strm", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            yield return (file, info);
        }
    }
}
