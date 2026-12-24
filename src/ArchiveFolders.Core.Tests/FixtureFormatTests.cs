using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using ArchiveFolders.Core.Compression;
using ArchiveFolders.Core.Formats;
using ArchiveFolders.Core.IO;
using Xunit;

namespace ArchiveFolders.Core.Tests;

/// <summary>Opens the generated fixtures with each format and compares with the plain originals.</summary>
public class FixtureFormatTests
{
    public static TheoryData<string, string> ArchiveVariants()
    {
        var data = new TheoryData<string, string>
        {
            { "zip-store", ".zip" },
            { "zip-deflate", ".zip" },
            { "tar", ".tar" },
            { "tar-gz", ".tar.gz" },
            { "tgz", ".tgz" },
            { "tar-bz2", ".tar.bz2" },
            { "tar-xz", ".tar.xz" },
            { "tar-xz-mt", ".tar.xz" },
            { "tar-zst", ".tar.zst" },
            { "7z-store", ".7z" },
            { "7z-lzma", ".7z" },
            { "7z-lzma2-mt", ".7z" },
        };
        if (!TestData.WithoutRar)
        {
            data.Add("rar-store", ".rar");
            data.Add("rar-compressed", ".rar");
        }

        return data;
    }

    [SkippableFixtureTheory]
    [MemberData(nameof(ArchiveVariants))]
    public void Archive_ListsAndReadsLikeThePlainFolder(string variant, string suffix)
    {
        var registry = new FormatRegistry();
        foreach (var (archiveRel, plainRel) in new[]
        {
            ("Movies/Big Buck Test (2008)", "Movies/Big Buck Test (2008)"),
            ("Shows/Test Show (2020)", "Shows/Test Show (2020)"),
            ("Music/Test Artist/Test Album (2021)", "Music/Test Artist/Test Album (2021)"),
        })
        {
            var path = Path.Combine(TestData.FixturesRoot, "archived", variant, archiveRel + suffix);
            var match = registry.MatchName(Path.GetFileName(path));
            Assert.NotNull(match);
            Assert.Null(registry.UnavailableReason(match.Value.Format));
            using var reader = match.Value.Format.Open(new FileByteSource(path), new ArchiveContext(new MemoryBudget(64L * 1024 * 1024)));
            var files = reader.Entries.Where(e => e.Kind == EntryKind.File).ToDictionary(e => e.RawName.TrimStart('.', '/'));
            var plainRoot = Path.Combine(TestData.FixturesRoot, "plain", plainRel);
            var expected = Directory.EnumerateFiles(plainRoot, "*", SearchOption.AllDirectories)
                .Select(f => Path.GetRelativePath(plainRoot, f).Replace('\\', '/')).OrderBy(x => x, StringComparer.Ordinal).ToList();
            Assert.Equal(expected, files.Keys.OrderBy(x => x, StringComparer.Ordinal).ToList());
            foreach (var name in expected)
            {
                var original = File.ReadAllBytes(Path.Combine(plainRoot, name));
                Assert.Equal(original.Length, files[name].Size);
                using var entry = reader.OpenEntry(files[name]);
                Assert.Equal(original.Length, entry.Length);
                var copy = new byte[original.Length];
                entry.ReadExactlyAt(0, copy);
                Assert.Equal(SHA256.HashData(original), SHA256.HashData(copy));

                // Reads from the end, then the middle (backwards), then the start.
                foreach (var pos in new long[] { original.Length - 1000, original.Length / 2, 17 })
                {
                    if (pos < 0)
                    {
                        continue;
                    }

                    var part = new byte[Math.Min(1000, original.Length - (int)pos)];
                    entry.ReadExactlyAt(pos, part);
                    Assert.True(original.AsSpan((int)pos, part.Length).SequenceEqual(part), $"{variant} {name} @ {pos}");
                }
            }
        }
    }

    [SkippableFixtureTheory]
    [InlineData("gz")]
    [InlineData("bz2")]
    [InlineData("xz")]
    [InlineData("zst")]
    public void SingleCompressedFile_IsTheFileItself(string ext)
    {
        var registry = new FormatRegistry();
        var path = Path.Combine(TestData.FixturesRoot, "archived", "single-" + ext, "Movies", "Loose Movie (2015).mkv." + ext);
        var match = registry.MatchName(Path.GetFileName(path));
        Assert.NotNull(match);
        Assert.True(match.Value.Format.IsSingleFile);
        Assert.Equal("Loose Movie (2015).mkv", match.Value.BaseName);
        using var reader = match.Value.Format.Open(new FileByteSource(path), new ArchiveContext(new MemoryBudget(64L * 1024 * 1024)));
        var original = File.ReadAllBytes(Path.Combine(TestData.FixturesRoot, "plain", "Movies", "Loose Movie (2015).mkv"));
        var entry = Assert.Single(reader.Entries);
        Assert.Equal(original.Length, entry.Size);
        using var data = reader.OpenEntry(entry);
        var copy = new byte[original.Length];
        data.ReadExactlyAt(0, copy);
        Assert.Equal(SHA256.HashData(original), SHA256.HashData(copy));
    }
}

/// <summary>A theory that is reported as failed (not skipped) when fixtures are missing: a test that cannot run is a failure.</summary>
public sealed class SkippableFixtureTheoryAttribute : TheoryAttribute
{
    public SkippableFixtureTheoryAttribute()
    {
        if (!Directory.Exists(Path.Combine(TestData.FixturesRoot, "plain")))
        {
            // Deliberately not Skip: missing fixtures must fail the run (spec section 3).
        }
    }
}

/// <summary>A fact over the generated fixtures; missing fixtures fail the run (spec section 3).</summary>
public sealed class SkippableFixtureFactAttribute : FactAttribute
{
}
