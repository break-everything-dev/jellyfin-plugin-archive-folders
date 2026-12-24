using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Jellyfin.Plugin.ArchiveFolders.Archives;

/// <summary>
/// Item paths of archive-backed items in Basic mode:
/// <c>http://127.0.0.1:{port}/{token}/{archive key}/{display name}/{entry path}</c>.
/// The server's own port and base URL never appear in them (R7.6).
/// </summary>
public sealed class VirtualPaths
{
    private readonly string[] _markers;

    /// <summary>Initializes a new instance of the <see cref="VirtualPaths"/> class.</summary>
    /// <param name="port">Loopback port.</param>
    /// <param name="token">Secret path segment.</param>
    /// <param name="retiredTokens">Secrets used before: paths with one are still the plugin's, but not current.</param>
    public VirtualPaths(int port, string token, IEnumerable<string>? retiredTokens = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(token);
        Port = port;
        Token = token;
        Prefix = $"http://127.0.0.1:{port}/{token}/";
        Marker = $"/{token}/";
        _markers = [Marker, .. (retiredTokens ?? []).Where(t => !string.IsNullOrEmpty(t)).Select(t => $"/{t}/")];
    }

    /// <summary>Gets the loopback port.</summary>
    public int Port { get; }

    /// <summary>Gets the token.</summary>
    public string Token { get; }

    /// <summary>Gets the prefix of every current path.</summary>
    public string Prefix { get; }

    /// <summary>Gets the token segment, which identifies plugin paths whatever their port.</summary>
    public string Marker { get; }

    /// <summary>Encodes a real path as one URL segment.</summary>
    /// <param name="realPath">Path of the archive's first piece.</param>
    /// <returns>Base64url text.</returns>
    public static string Key(string realPath)
        => Convert.ToBase64String(Encoding.UTF8.GetBytes(realPath)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>Decodes <see cref="Key"/>.</summary>
    /// <param name="key">The key.</param>
    /// <returns>The real path, or null if the key is malformed.</returns>
    public static string? Unkey(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        var s = key.Replace('-', '+').Replace('_', '/');
        s += new string('=', (4 - (s.Length % 4)) % 4);
        try
        {
            return Encoding.UTF8.GetString(Convert.FromBase64String(s));
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>
    /// Escapes the characters that would break a URL or a command line. The server puts item paths
    /// between double quotes in the command lines of ffmpeg and ffprobe without escaping them (it
    /// does that only for file paths), so a quote, a backslash or a control character in a name must
    /// never be in the path as it is. Spaces and the rest stay, so name parsers see real names.
    /// </summary>
    /// <param name="name">A file or folder name.</param>
    /// <returns>The segment.</returns>
    public static string EscapeSegment(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (!name.Any(MustEscape))
        {
            return name;
        }

        var result = new StringBuilder(name.Length + 8);
        foreach (var c in name)
        {
            if (MustEscape(c))
            {
                result.Append('%').Append(((int)c).ToString("X2", CultureInfo.InvariantCulture));
            }
            else
            {
                result.Append(c);
            }
        }

        return result.ToString();
    }

    /// <summary>Undoes <see cref="EscapeSegment"/>, for one segment or a whole path.</summary>
    /// <param name="segment">The segment.</param>
    /// <returns>The name.</returns>
    public static string UnescapeSegment(string segment)
    {
        ArgumentNullException.ThrowIfNull(segment);
        if (!segment.Contains('%', StringComparison.Ordinal))
        {
            return segment;
        }

        var result = new StringBuilder(segment.Length);
        for (var i = 0; i < segment.Length; i++)
        {
            if (segment[i] == '%' && i + 2 < segment.Length
                && int.TryParse(segment.AsSpan(i + 1, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var code)
                && MustEscape((char)code))
            {
                result.Append((char)code);
                i += 2;
            }
            else
            {
                result.Append(segment[i]);
            }
        }

        return result.ToString();
    }

    /// <summary>
    /// Gets whether a plugin path is written the way <see cref="EscapeSegment"/> writes it. Versions
    /// before 0.1.2 left quotes, backslashes and control characters in names as they were.
    /// </summary>
    /// <param name="path">A plugin path.</param>
    /// <returns>False for a path that must be made again.</returns>
    public static bool IsWellFormed(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return !path.Any(c => c is '"' or '\\' or '#' or '?' || c < ' ' || c == '\x7F');
    }

    private static bool MustEscape(char c) => c is '%' or '#' or '?' or '"' or '\\' || c < ' ' || c == '\x7F';

    /// <summary>Gets whether a path belongs to this plugin (any port).</summary>
    /// <param name="path">An item path.</param>
    /// <returns>True for plugin paths.</returns>
    public bool IsVirtual(string? path)
        => path is not null
            && path.StartsWith("http://127.0.0.1:", StringComparison.Ordinal)
            && AfterToken(path) >= 0;

    /// <summary>Gets whether a plugin path uses the current port and token.</summary>
    /// <param name="path">An item path.</param>
    /// <returns>True if current.</returns>
    public bool IsCurrent(string? path) => path is not null && path.StartsWith(Prefix, StringComparison.Ordinal);

    /// <summary>Rewrites a plugin path from an older port or token to the current ones.</summary>
    /// <param name="path">A plugin path.</param>
    /// <returns>The current path.</returns>
    public string ToCurrent(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var i = AfterToken(path);
        return i < 0 ? path : Prefix + path[i..];
    }

    /// <summary>Gets the path of an archive set's root.</summary>
    /// <param name="firstPiece">Real path of the first piece.</param>
    /// <param name="displayName">The folder or file name the set stands for.</param>
    /// <returns>The item path.</returns>
    public string Root(string firstPiece, string displayName) => Prefix + Key(firstPiece) + "/" + EscapeSegment(displayName);

    /// <summary>Gets the path of a child.</summary>
    /// <param name="parent">Parent path.</param>
    /// <param name="name">Child name.</param>
    /// <returns>The child's path.</returns>
    public static string Child(string parent, string name)
    {
        ArgumentNullException.ThrowIfNull(parent);
        return parent.TrimEnd('/') + "/" + EscapeSegment(name);
    }

    /// <summary>Splits a plugin path (or the URL path a request carries) into the archive's real path and the names below it.</summary>
    /// <param name="path">A plugin path, or the part after the token.</param>
    /// <param name="fromRequest">True for a raw HTTP request target: clients may percent-encode any character.</param>
    /// <returns>The archive path and segments (display name first), or null if malformed.</returns>
    public (string ArchivePath, IReadOnlyList<string> Names)? Parse(string path, bool fromRequest = false)
    {
        ArgumentNullException.ThrowIfNull(path);
        var i = AfterToken(path);
        var rest = i >= 0 ? path[i..] : path.TrimStart('/');
        var segments = rest.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length < 2)
        {
            return null;
        }

        var archive = Unkey(segments[0]);
        if (archive is null)
        {
            return null;
        }

        var names = new List<string>(segments.Length - 1);
        for (var k = 1; k < segments.Length; k++)
        {
            names.Add(fromRequest ? Uri.UnescapeDataString(segments[k]) : UnescapeSegment(segments[k]));
        }

        return (archive, names);
    }

    /// <summary>Where the part after the token starts, or -1 if the path has none of the plugin's tokens.</summary>
    private int AfterToken(string path)
    {
        foreach (var marker in _markers)
        {
            var i = path.IndexOf(marker, StringComparison.Ordinal);
            if (i >= 0)
            {
                return i + marker.Length;
            }
        }

        return -1;
    }
}
