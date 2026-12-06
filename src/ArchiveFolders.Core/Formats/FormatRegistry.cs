using System;
using System.Collections.Generic;
using System.Linq;
using ArchiveFolders.Core.Formats.Tar;
using ArchiveFolders.Core.Formats.Zip;
using ArchiveFolders.Core.IO;

namespace ArchiveFolders.Core.Formats;

/// <summary>
/// All known formats, with their availability on this host checked once (R3.4).
/// A format that is unavailable is never used: its archives are left untouched.
/// </summary>
public sealed class FormatRegistry
{
    private readonly List<IArchiveFormat> _formats;
    private readonly Dictionary<string, string?> _availability;

    /// <summary>Initializes a new instance of the <see cref="FormatRegistry"/> class with the built-in formats.</summary>
    /// <param name="disabled">Format ids switched off by configuration.</param>
    public FormatRegistry(IEnumerable<string>? disabled = null)
        : this(BuiltIn(), disabled)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="FormatRegistry"/> class.</summary>
    /// <param name="formats">The formats.</param>
    /// <param name="disabled">Format ids switched off by configuration.</param>
    public FormatRegistry(IEnumerable<IArchiveFormat> formats, IEnumerable<string>? disabled = null)
    {
        _formats = [.. formats];
        var off = new HashSet<string>(disabled ?? [], StringComparer.OrdinalIgnoreCase);
        _availability = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var format in _formats)
        {
            string? reason;
            try
            {
                reason = off.Contains(format.Id) ? "disabled in the plugin settings" : format.CheckAvailability();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                reason = ex.Message;
            }

            _availability[format.Id] = reason;
        }
    }

    /// <summary>Gets every format, available or not.</summary>
    public IReadOnlyList<IArchiveFormat> All => _formats;

    /// <summary>Gets why a format is unavailable, or null if it is available.</summary>
    /// <param name="format">The format.</param>
    /// <returns>The reason or null.</returns>
    public string? UnavailableReason(IArchiveFormat format)
    {
        ArgumentNullException.ThrowIfNull(format);
        return _availability.TryGetValue(format.Id, out var reason) ? reason : "unknown format";
    }

    /// <summary>
    /// Finds the format claiming a file name (longest suffix wins), whether available or not.
    /// </summary>
    /// <param name="fileName">A file name (no directory).</param>
    /// <returns>The format and the name with the suffix removed, or null.</returns>
    public (IArchiveFormat Format, string BaseName)? MatchName(string fileName)
    {
        ArgumentNullException.ThrowIfNull(fileName);
        IArchiveFormat? best = null;
        var bestLength = 0;
        foreach (var format in _formats)
        {
            foreach (var suffix in format.Suffixes)
            {
                if (suffix.Length > bestLength && fileName.Length > suffix.Length && fileName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                {
                    best = format;
                    bestLength = suffix.Length;
                }
            }
        }

        if (best is null)
        {
            return null;
        }

        var baseName = fileName[..^bestLength];

        // ".tgz" style suffixes stand for ".tar.gz"; the folder name is still the base name.
        return (best, baseName);
    }

    /// <summary>Identifies a format from content, used to confirm a name match or to detect a mislabelled file.</summary>
    /// <param name="source">The data.</param>
    /// <returns>The first available format whose magic matches, or null.</returns>
    public IArchiveFormat? MatchContent(IByteSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var header = new byte[512];
        var n = source.ReadAtLeastAt(0, header);
        return _formats.FirstOrDefault(f => f.MatchesContent(header.AsSpan(0, n)));
    }

    private static IEnumerable<IArchiveFormat> BuiltIn()
    {
        ICompression[] compressions = [new GzipCompression(), new Bzip2Compression(), new XzCompression(), new ZstdCompression()];
        yield return new ZipFormat();
        yield return new TarFormat();
        yield return new SevenZip.SevenZipFormat();
        yield return new Rar.RarFormat();
        foreach (var compression in compressions)
        {
            yield return new CompressedTarFormat(compression);
            yield return new SingleFileFormat(compression);
        }
    }
}
