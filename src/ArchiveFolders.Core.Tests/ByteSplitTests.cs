using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ArchiveFolders.Core.Compression;
using ArchiveFolders.Core.Formats;
using ArchiveFolders.Core.Mapping;
using Xunit;

namespace ArchiveFolders.Core.Tests;

/// <summary>An archive cut into byte pieces is one archive, whatever the joined name (R3.7, T15 finding).</summary>
public class ByteSplitTests
{
    public static TheoryData<string, string, string, string> Cuts()
    {
        var data = new TheoryData<string, string, string, string>
        {
            { "zip-deflate", "Big Buck Test (2008).zip", "Big Buck Test (2008).split.{0:D3}", "Big Buck Test (2008)" },
        };
        if (!TestData.WithoutRar)
        {
            data.Add("rar-store", "Big Buck Test (2008).rar", "Big Buck Test (2008).rar.{0:D3}", "Big Buck Test (2008)");
            data.Add("rar-store", "Big Buck Test (2008).rar", "Big Buck Test (2008).split.{0:D3}", "Big Buck Test (2008)");
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Cuts))]
    public void ByteSplitArchive_LooksLikeTheFolder(string variant, string archive, string pattern, string folder)
    {
        var work = Directory.CreateTempSubdirectory("af-split-");
        try
        {
            var bytes = File.ReadAllBytes(Path.Combine(TestData.FixturesRoot, "archived", variant, "Movies", archive));
            var size = (bytes.Length / 3) + 1;
            for (var i = 0; i * size < bytes.Length; i++)
            {
                File.WriteAllBytes(Path.Combine(work.FullName, string.Format(System.Globalization.CultureInfo.InvariantCulture, pattern, i + 1)), bytes.Skip(i * size).Take(size).ToArray());
            }

            var warnings = new List<string>();
            using var fs = new ArchiveFileSystem(new FormatRegistry(), new ArchiveContext(new MemoryBudget(64L * 1024 * 1024)), new ArchiveOptions(), warnings.Add);
            var actual = VirtualTree.Snapshot(work.FullName, fs);
            var expected = VirtualTree.SnapshotPlain(Path.Combine(TestData.FixturesRoot, "plain", "Movies"))
                .Where(e => e.Key.StartsWith(folder + "/", StringComparison.Ordinal))
                .ToDictionary();
            Assert.Equal(expected.OrderBy(e => e.Key, StringComparer.Ordinal), actual.OrderBy(e => e.Key, StringComparer.Ordinal));
            Assert.Empty(warnings);
        }
        finally
        {
            work.Delete(true);
        }
    }
}
