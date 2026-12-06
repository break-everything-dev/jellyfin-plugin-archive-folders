using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ArchiveFolders.Core.Compression;
using ArchiveFolders.Core.Formats;
using ArchiveFolders.Core.Mapping;
using Xunit;

namespace ArchiveFolders.Core.Tests;

public class MappingTests
{
    public static TheoryData<string> Variants()
    {
        var data = new TheoryData<string>();
        foreach (var dir in Directory.EnumerateDirectories(Path.Combine(TestData.FixturesRoot, "archived")).Order(StringComparer.Ordinal))
        {
            data.Add(Path.GetFileName(dir));
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Variants))]
    public void Variant_LooksExactlyLikeThePlainLibrary(string variant)
    {
        var warnings = new List<string>();
        var budget = new MemoryBudget(256L * 1024 * 1024);
        using var fs = new ArchiveFileSystem(new FormatRegistry(), new ArchiveContext(budget), new ArchiveOptions(), warnings.Add);
        var actual = VirtualTree.Snapshot(Path.Combine(TestData.FixturesRoot, "archived", variant), fs);
        var expected = VirtualTree.SnapshotPlain(Path.Combine(TestData.FixturesRoot, "plain"));

        // A variant only holds the parts of the library it packs; compare those top-level folders.
        var tops = actual.Keys.Select(k => k.Split('/')[0]).ToHashSet();
        var wanted = expected.Where(e => tops.Contains(e.Key.Split('/')[0]));
        if (variant.StartsWith("single-", StringComparison.Ordinal) || variant == "raw-split-file")
        {
            wanted = wanted.Where(e => e.Key is "Movies/" or "Movies/Loose Movie (2015).mkv");
        }
        else if (variant == "nested-depth3")
        {
            wanted = wanted.Where(e => e.Key.StartsWith("Music/", StringComparison.Ordinal));
        }

        Assert.Equal(new SortedDictionary<string, string>(wanted.ToDictionary(), StringComparer.Ordinal), actual);
        Assert.Empty(warnings);
        Assert.True(budget.PeakBytes <= budget.CapBytes);
    }

    [Fact]
    public void NestedSwitchOff_InnerArchivesIgnored_WithWarning()
    {
        var warnings = new List<string>();
        using var fs = new ArchiveFileSystem(new FormatRegistry(), new ArchiveContext(new MemoryBudget(64L * 1024 * 1024)), new ArchiveOptions { NestedArchives = false }, warnings.Add);
        var actual = VirtualTree.Snapshot(Path.Combine(TestData.FixturesRoot, "archived", "nested-zip-store--zip-store"), fs);
        Assert.Contains("Shows/Test Show (2020)/", actual.Keys);
        Assert.DoesNotContain(actual.Keys, k => k.Contains("Season 01", StringComparison.Ordinal));
        Assert.Contains("Movies/Sintel Test (2010)/Sintel Test (2010).mp4", actual.Keys);
        Assert.Contains(warnings, w => w.Contains("switched off", StringComparison.Ordinal));
    }
}
