using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using ArchiveFolders.Core.Formats;

namespace ArchiveFolders.Core.Mapping;

/// <summary>
/// Groups the files of one directory into archives and split sets (R3.7). Every common naming:
/// name.part1.rar..., name.rar + name.r00..., name.z01... + name.zip, name.7z.001..., and any
/// file cut into name.ext.001, .002... Recovery and checksum files are ignored.
/// </summary>
public static partial class SplitSetDetector
{
    /// <summary>The reason given for recovery and checksum files in <see cref="DirectoryLayout.Ignored"/>.</summary>
    public const string RecoveryReason = "recovery/checksum file";

    private static readonly string[] RecoverySuffixes = [".par2", ".rev", ".sfv"];

    /// <summary>Lays out one directory.</summary>
    /// <param name="files">The files in the directory.</param>
    /// <param name="registry">Known formats.</param>
    /// <returns>The layout.</returns>
    public static DirectoryLayout Layout(IReadOnlyCollection<DirectoryFile> files, FormatRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(registry);
        var layout = new DirectoryLayout();
        // Names that differ only in case are different files (R7.3): exact names are the keys.
        // Pieces of one set may still differ in case from each other (FindPiece).
        var byName = files.ToDictionary(f => f.Name, StringComparer.Ordinal);
        var claimed = new HashSet<string>(StringComparer.Ordinal);

        foreach (var file in files)
        {
            if (RecoverySuffixes.Any(s => file.Name.EndsWith(s, StringComparison.OrdinalIgnoreCase)))
            {
                layout.Ignored.Add((file.Name, RecoveryReason));
                claimed.Add(file.Name);
            }
        }

        DetectPartRar(files, byName, claimed, layout, registry);
        DetectOldRar(files, byName, claimed, layout, registry);
        DetectSplitZip(files, byName, claimed, layout, registry);
        DetectNumbered(files, byName, claimed, layout, registry);

        foreach (var file in files.OrderBy(f => f.Name, StringComparer.Ordinal))
        {
            if (claimed.Contains(file.Name))
            {
                continue;
            }

            var match = registry.MatchName(file.Name);
            if (match is null)
            {
                layout.PlainFiles.Add(file.Name);
            }
            else
            {
                layout.Archives.Add(new ArchiveSet(match.Value.BaseName, match.Value.Format, [file.Name]));
            }
        }

        return layout;
    }

    private static void DetectPartRar(IReadOnlyCollection<DirectoryFile> files, Dictionary<string, DirectoryFile> byName, HashSet<string> claimed, DirectoryLayout layout, FormatRegistry registry)
    {
        var groups = files.Select(f => (File: f, Match: PartRar().Match(f.Name)))
            .Where(x => x.Match.Success && !claimed.Contains(x.File.Name))
            .GroupBy(x => (x.Match.Groups["base"].Value, x.Match.Groups["n"].Value.Length));
        foreach (var group in groups)
        {
            var first = group.First();
            var baseName = first.Match.Groups["base"].Value;
            var width = first.Match.Groups["n"].Value.Length;
            var numbers = PieceNumbers(group.Select(x => (int.Parse(x.Match.Groups["n"].Value, CultureInfo.InvariantCulture), x.File.Name)));
            var pieces = new List<string>();
            string? problem = null;
            var max = numbers.Keys.Max();
            for (var n = 1; n <= max; n++)
            {
                if (numbers.TryGetValue(n, out var name))
                {
                    pieces.Add(name);
                }
                else
                {
                    problem ??= $"piece '{baseName}.part{n.ToString("D" + width, CultureInfo.InvariantCulture)}.rar' is missing";
                }
            }

            Add(layout, claimed, numbers.Values, new ArchiveSet(baseName, Format(registry, "rar"), pieces) { Problem = problem ?? Truncated(pieces, byName) });
        }
    }

    private static void DetectOldRar(IReadOnlyCollection<DirectoryFile> files, Dictionary<string, DirectoryFile> byName, HashSet<string> claimed, DirectoryLayout layout, FormatRegistry registry)
    {
        var volumes = files.Select(f => (File: f, Match: OldRarVolume().Match(f.Name)))
            .Where(x => x.Match.Success && !claimed.Contains(x.File.Name))
            .GroupBy(x => x.Match.Groups["base"].Value);
        foreach (var group in volumes)
        {
            var baseName = group.First().Match.Groups["base"].Value;
            if (FindPiece(byName, baseName + ".rar") is null && !group.Any(x => char.ToLowerInvariant(x.Match.Groups["l"].Value[0]) == 'r'))
            {
                continue;
            }

            var numbers = PieceNumbers(group.Select(x => (OldRarIndex(x.Match.Groups["l"].Value[0], x.Match.Groups["n"].Value), x.File.Name)));
            var head = baseName + ".rar";
            var pieces = new List<string>();
            string? problem = null;
            var headFile = FindPiece(byName, head);
            if (headFile is not null && !claimed.Contains(headFile.Name))
            {
                pieces.Add(headFile.Name);
            }
            else
            {
                problem = $"piece '{head}' is missing";
            }

            for (var n = 0; n <= numbers.Keys.Max(); n++)
            {
                if (numbers.TryGetValue(n, out var name))
                {
                    pieces.Add(name);
                }
                else
                {
                    problem ??= $"piece '{baseName}.{OldRarSuffix(n)}' is missing";
                }
            }

            var members = numbers.Values.Append(headFile?.Name ?? string.Empty).Where(n => n.Length > 0);
            Add(layout, claimed, members, new ArchiveSet(baseName, Format(registry, "rar"), pieces) { Problem = problem ?? Truncated(pieces, byName) });
        }
    }

    private static void DetectSplitZip(IReadOnlyCollection<DirectoryFile> files, Dictionary<string, DirectoryFile> byName, HashSet<string> claimed, DirectoryLayout layout, FormatRegistry registry)
    {
        var groups = files.Select(f => (File: f, Match: SplitZip().Match(f.Name)))
            .Where(x => x.Match.Success && !claimed.Contains(x.File.Name))
            .GroupBy(x => x.Match.Groups["base"].Value);
        foreach (var group in groups)
        {
            var baseName = group.First().Match.Groups["base"].Value;
            var numbers = PieceNumbers(group.Select(x => (int.Parse(x.Match.Groups["n"].Value, CultureInfo.InvariantCulture), x.File.Name)));
            var pieces = new List<string>();
            string? problem = null;
            for (var n = 1; n <= numbers.Keys.Max(); n++)
            {
                if (numbers.TryGetValue(n, out var name))
                {
                    pieces.Add(name);
                }
                else
                {
                    problem ??= $"piece '{baseName}.z{n:D2}' is missing";
                }
            }

            var tail = baseName + ".zip";
            var tailFile = FindPiece(byName, tail);
            if (tailFile is null)
            {
                problem ??= $"piece '{tail}' is missing";
            }
            else
            {
                pieces.Add(tailFile.Name);
            }

            var members = numbers.Values.Append(tailFile?.Name ?? string.Empty).Where(n => n.Length > 0);
            Add(layout, claimed, members, new ArchiveSet(baseName, Format(registry, "zip"), pieces) { Problem = problem ?? Truncated(pieces, byName, shorterAllowed: true) });
        }
    }

    private static void DetectNumbered(IReadOnlyCollection<DirectoryFile> files, Dictionary<string, DirectoryFile> byName, HashSet<string> claimed, DirectoryLayout layout, FormatRegistry registry)
    {
        var groups = files.Select(f => (File: f, Match: Numbered().Match(f.Name)))
            .Where(x => x.Match.Success && !claimed.Contains(x.File.Name))
            .GroupBy(x => (x.Match.Groups["base"].Value, x.Match.Groups["n"].Value.Length));
        foreach (var group in groups)
        {
            var joinedName = group.First().Match.Groups["base"].Value;
            var width = group.First().Match.Groups["n"].Value.Length;
            var numbers = PieceNumbers(group.Select(x => (int.Parse(x.Match.Groups["n"].Value, CultureInfo.InvariantCulture), x.File.Name)));
            if (!numbers.ContainsKey(1) && !numbers.ContainsKey(0) && numbers.Count == 1)
            {
                // A lone "name.007" is not a split set: leave it alone.
                continue;
            }

            var start = numbers.ContainsKey(0) ? 0 : 1;
            var pieces = new List<string>();
            string? problem = null;
            for (var n = start; n <= numbers.Keys.Max(); n++)
            {
                if (numbers.TryGetValue(n, out var name))
                {
                    pieces.Add(name);
                }
                else
                {
                    problem ??= $"piece '{joinedName}.{n.ToString("D" + width, CultureInfo.InvariantCulture)}' is missing";
                }
            }

            var match = registry.MatchName(joinedName);
            var set = match is null
                ? new ArchiveSet(joinedName, null, pieces)
                : new ArchiveSet(match.Value.BaseName, match.Value.Format, pieces);
            set.Problem = problem ?? Truncated(pieces, byName);
            Add(layout, claimed, numbers.Values, set);
        }
    }

    /// <summary>
    /// For a numbered split set whose joined name has no archive suffix ("name.split.001"...), decides by
    /// content whether the joined bytes are an archive (R3.7). Returns the set re-labelled as that archive
    /// (folder named after the joined file without its last extension), or the set unchanged.
    /// </summary>
    /// <param name="set">A set from <see cref="Layout"/>.</param>
    /// <param name="header">The first bytes of the first piece.</param>
    /// <param name="registry">Known formats.</param>
    /// <returns>The identified set.</returns>
    public static ArchiveSet IdentifyByContent(ArchiveSet set, ReadOnlySpan<byte> header, FormatRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(set);
        ArgumentNullException.ThrowIfNull(registry);
        if (set.Format is not null || set.Pieces.Count < 2)
        {
            return set;
        }

        foreach (var format in registry.All)
        {
            if (!format.IsSingleFile && format.MatchesContent(header))
            {
                var dot = set.DisplayName.LastIndexOf('.');
                var name = dot > 0 ? set.DisplayName[..dot] : set.DisplayName;
                return new ArchiveSet(name, format, set.Pieces) { Problem = set.Problem };
            }
        }

        return set;
    }

    /// <summary>
    /// Numbers the pieces of one set. Two names with the same number (they can differ only in the
    /// case of the extension) keep the first in ordinal order; the other is left as an ordinary file.
    /// </summary>
    private static Dictionary<int, string> PieceNumbers(IEnumerable<(int Number, string Name)> pieces)
        => pieces.GroupBy(p => p.Number).ToDictionary(g => g.Key, g => g.Select(p => p.Name).Order(StringComparer.Ordinal).First());

    /// <summary>
    /// Finds a piece named by a pattern: the exact name if it exists, otherwise a name that differs
    /// only in case (the first in ordinal order), as tools on case-insensitive systems write them.
    /// </summary>
    private static DirectoryFile? FindPiece(Dictionary<string, DirectoryFile> byName, string name)
        => byName.TryGetValue(name, out var exact)
            ? exact
            : byName.Keys.Where(k => string.Equals(k, name, StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal).Select(k => byName[k]).FirstOrDefault();

    private static string? Truncated(List<string> pieces, Dictionary<string, DirectoryFile> byName, bool shorterAllowed = false)
    {
        // Every piece but the last must be as long as the first one. Split ZIP (.z01... .zip) is
        // the exception: Info-ZIP ends a volume early rather than cut a record across volumes, and
        // its offsets are per piece, so the ZIP reader finds truncation from the offsets instead
        // (ZipFormat: entries that overlap). Pieces longer than the first are still refused.
        if (pieces.Count < 2)
        {
            return null;
        }

        var expected = byName[pieces[0]].Length;
        for (var i = 1; i < pieces.Count - 1; i++)
        {
            var length = byName[pieces[i]].Length;
            if (shorterAllowed ? length > expected || length == 0 : length != expected)
            {
                return $"piece '{pieces[i]}' is truncated or damaged ({byName[pieces[i]].Length} bytes, expected {expected})";
            }
        }

        return byName[pieces[^1]].Length > expected && !pieces[^1].EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
            ? $"piece '{pieces[^1]}' is longer than the others"
            : null;
    }

    private static void Add(DirectoryLayout layout, HashSet<string> claimed, IEnumerable<string> members, ArchiveSet set)
    {
        foreach (var member in members)
        {
            claimed.Add(member);
            if (set.Pieces.Count == 0 || !string.Equals(member, set.Pieces[0], StringComparison.OrdinalIgnoreCase))
            {
                layout.Ignored.Add((member, "piece of " + set.DisplayName));
            }
        }

        layout.Archives.Add(set);
    }

    private static IArchiveFormat? Format(FormatRegistry registry, string id) => registry.All.FirstOrDefault(f => f.Id == id);

    private static int OldRarIndex(char letter, string digits) => ((char.ToLowerInvariant(letter) - 'r') * 100) + int.Parse(digits, CultureInfo.InvariantCulture);

    private static string OldRarSuffix(int index) => string.Create(CultureInfo.InvariantCulture, $"{(char)('r' + (index / 100))}{index % 100:D2}");

    [GeneratedRegex(@"^(?<base>.+)\.part(?<n>\d+)\.rar$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PartRar();

    [GeneratedRegex(@"^(?<base>.+)\.(?<l>[r-y])(?<n>\d\d)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OldRarVolume();

    [GeneratedRegex(@"^(?<base>.+)\.z(?<n>\d\d+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SplitZip();

    [GeneratedRegex(@"^(?<base>.+\.[^.]+)\.(?<n>\d{3})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Numbered();
}
