using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using ArchiveFolders.Core.Compression;
using ArchiveFolders.Core.Formats;
using ArchiveFolders.Core.Mapping;
using ArchiveFolders.Core.View;
using Xunit;

namespace ArchiveFolders.Core.Tests;

/// <summary>
/// The Full-mode filesystem operations (list, stat, open, read at offset) driven without a mount
/// (spec T16): every archived variant must look exactly like the plain folder.
/// </summary>
public partial class ArchiveViewTests
{
    public static TheoryData<string> Variants()
    {
        var data = new TheoryData<string>();
        var root = Path.Combine(TestData.FixturesRoot, "archived");
        var names = Directory.Exists(root) ? Directory.GetDirectories(root).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToList() : [];
        foreach (var v in names)
        {
            data.Add(v!);
        }

        return data;
    }

    [SkippableFixtureTheory]
    [MemberData(nameof(Variants))]
    public void View_OfEveryVariant_EqualsThePlainFolder(string variant)
    {
        var warnings = new List<string>();
        foreach (var kind in new[] { "Movies", "Shows", "Music" })
        {
            var archived = Path.Combine(TestData.FixturesRoot, "archived", variant, kind);
            if (!Directory.Exists(archived))
            {
                continue;
            }

            using var view = NewView(archived, warnings);
            var plain = Path.Combine(TestData.FixturesRoot, "plain", kind);
            var top = ExpectedTopNames(archived);
            Assert.Equal(top.Order(StringComparer.Ordinal), view.List("/")!.Select(e => e.Name));

            foreach (var name in top)
            {
                var path = Path.Combine(plain, name);
                if (Directory.Exists(path))
                {
                    CompareDirectory(view, plain, path);
                }
                else
                {
                    CompareFile(view, plain, path);
                }
            }
        }

        Assert.Empty(warnings);
    }

    [SkippableFixtureFact]
    public void View_OfEdgeCases_HidesPiecesAndSkipsBrokenSets()
    {
        var warnings = new List<string>();
        using var view = NewView(Path.Combine(TestData.FixturesRoot, "edge"), warnings);
        var names = view.List("/")!.Select(e => e.Name).ToList();
        Assert.DoesNotContain(names, n => n.StartsWith("Incomplete", StringComparison.Ordinal));
        Assert.Contains(warnings, w => w.Contains("Incomplete (2001)", StringComparison.Ordinal) && w.Contains(".002", StringComparison.Ordinal));
        Assert.Contains("Plain Neighbour (2001).mkv", names);
        Assert.Contains("Plain Neighbour (2001).par2", names);
        Assert.Single(names, n => n == "Collision (2001)");
        Assert.Contains("Collision (2001).mkv", view.List("/Collision (2001)")!.Select(e => e.Name));
        Assert.Contains("Фильм ☃ (2019)", names);
        Assert.Null(view.Stat("/Incomplete (2001)"));
        Assert.Throws<ArgumentException>(() => view.Stat("/../etc"));
    }

    [SkippableFixtureFact]
    public void View_KeepsAtMostTheConfiguredNumberOfArchivesOpen()
    {
        using var view = NewView(Path.Combine(TestData.FixturesRoot, "archived", "zip-store", "Movies"), [], maxOpen: 1);
        using var handle = view.Open("/Big Buck Test (2008)/Big Buck Test (2008).mkv")!;
        Assert.NotNull(view.List("/Sintel Test (2010)"));
        Assert.Equal(1, view.OpenArchives);

        // The evicted archive still serves the handle opened before.
        var buffer = new byte[4096];
        Assert.Equal(buffer.Length, handle.Read(handle.Length / 2, buffer));
    }

    private static ArchiveView NewView(string root, List<string> warnings, int maxOpen = 32)
        => new(root, warn => new ArchiveFileSystem(new FormatRegistry(), new ArchiveContext(new MemoryBudget(256L * 1024 * 1024)), new ArchiveOptions(), warn), w => warnings.Add(w), maxOpen);

    private static List<string> ExpectedTopNames(string archivedKind)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in Directory.EnumerateFileSystemEntries(archivedKind))
        {
            var name = Path.GetFileName(entry);
            if (File.Exists(entry))
            {
                string stripped;
                while ((stripped = ArchiveSuffix().Replace(name, string.Empty)) != name)
                {
                    name = stripped;
                }
            }

            names.Add(name);
        }

        return [.. names];
    }

    private static string ViewPath(string plainRoot, string path) => "/" + Path.GetRelativePath(plainRoot, path).Replace('\\', '/');

    private static void CompareDirectory(ArchiveView view, string plainRoot, string dir)
    {
        var listing = view.List(ViewPath(plainRoot, dir));
        Assert.NotNull(listing);
        var expected = Directory.EnumerateFileSystemEntries(dir).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(expected, listing.Select(e => e.Name));
        var stat = view.Stat(ViewPath(plainRoot, dir));
        Assert.True(stat!.IsDirectory);
        foreach (var entry in Directory.EnumerateFileSystemEntries(dir))
        {
            if (Directory.Exists(entry))
            {
                CompareDirectory(view, plainRoot, entry);
            }
            else
            {
                CompareFile(view, plainRoot, entry);
            }
        }
    }

    private static void CompareFile(ArchiveView view, string plainRoot, string file)
    {
        var path = ViewPath(plainRoot, file);
        var original = File.ReadAllBytes(file);
        var stat = view.Stat(path);
        Assert.NotNull(stat);
        Assert.False(stat.IsDirectory);
        Assert.Equal(original.Length, stat.Length);
        using var handle = view.Open(path);
        Assert.NotNull(handle);
        foreach (var offset in new long[] { original.Length / 2, 0, Math.Max(0, original.Length - 70_000), original.Length / 3 })
        {
            var buffer = new byte[Math.Min(65536, original.Length - (int)offset)];
            Assert.Equal(buffer.Length, handle.Read(offset, buffer));
            Assert.True(original.AsSpan((int)offset, buffer.Length).SequenceEqual(buffer), $"{path} at {offset}");
        }

        Assert.Equal(0, handle.Read(original.Length, new byte[16]));
    }

    [GeneratedRegex(@"\.(part\d+\.rar|rar|r\d\d|zip|z\d\d|7z(\.\d{3})?|tar\.(gz|bz2|xz|zst)|tar|tgz|tbz2?|txz|tzst|gz|bz2|xz|zst|\d{3})$", RegexOptions.IgnoreCase)]
    private static partial Regex ArchiveSuffix();
}
