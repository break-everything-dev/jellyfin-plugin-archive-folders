using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using ArchiveFolders.Core.Compression;
using ArchiveFolders.Core.Formats;
using ArchiveFolders.Core.Mapping;
using ArchiveFolders.Core.View;
using Xunit;

namespace ArchiveFolders.Core.Tests;

/// <summary>
/// Kickoff 5 correction item 9 (R7.3, T22 d): names that differ only in case are different files,
/// as on the real filesystem. They never make a folder fail to list, in either mode.
/// </summary>
public sealed class CaseTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "af-case-" + Guid.NewGuid().ToString("N"));

    public CaseTests()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "Folder.jpg"), "upper");
        File.WriteAllText(Path.Combine(_root, "folder.jpg"), "lower");
        Directory.CreateDirectory(Path.Combine(_root, "movie"));
        MakeZip(Path.Combine(_root, "Movie.zip"), ["Movie.mkv"]);
        MakeZip(Path.Combine(_root, "Inner.zip"), ["Poster.jpg", "poster.jpg"]);
    }

    public void Dispose() => Directory.Delete(_root, true);

    [Fact]
    public void Detector_KeepsBothNames()
    {
        var layout = SplitSetDetector.Layout([new DirectoryFile("Folder.jpg", 5), new DirectoryFile("folder.jpg", 5), new DirectoryFile("A.zip", 9), new DirectoryFile("a.zip", 9)], new FormatRegistry());
        Assert.Equal(["Folder.jpg", "folder.jpg"], layout.PlainFiles.Order(StringComparer.Ordinal));
        Assert.Equal(["A", "a"], layout.Archives.Select(a => a.DisplayName).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Detector_SetsThatDifferOnlyInCase_AreTwoSets()
    {
        var layout = SplitSetDetector.Layout(
            [new DirectoryFile("A.part1.rar", 9), new DirectoryFile("A.part2.rar", 9), new DirectoryFile("a.part1.rar", 9), new DirectoryFile("a.part2.rar", 9), new DirectoryFile("B.zip.001", 9), new DirectoryFile("B.zip.002", 9), new DirectoryFile("B.ZIP.001", 9), new DirectoryFile("B.ZIP.002", 9)],
            new FormatRegistry());
        Assert.Equal(["A", "B", "B", "a"], layout.Archives.Select(a => a.DisplayName).Order(StringComparer.Ordinal));
        Assert.All(layout.Archives, a => Assert.Equal(2, a.Pieces.Count));
    }

    [Fact]
    public void View_ListsBoth_AndAnArchiveDoesNotLoseToAFolderThatDiffersInCase()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        using var view = new ArchiveView(_root, warn => new ArchiveFileSystem(new FormatRegistry(), new ArchiveContext(new MemoryBudget(64L * 1024 * 1024)), new ArchiveOptions(), warn), _ => { });
        var names = view.List("/")!.Select(e => e.Name).ToList();
        Assert.Contains("Folder.jpg", names);
        Assert.Contains("folder.jpg", names);
        Assert.Contains("movie", names);
        Assert.Contains("Movie", names);
        Assert.Equal(["Poster.jpg", "poster.jpg"], view.List("/Inner")!.Select(e => e.Name).Order(StringComparer.Ordinal));
        Assert.Equal(["Movie.mkv"], view.List("/Movie")!.Select(e => e.Name));
    }

    private static void MakeZip(string path, IEnumerable<string> entries)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var entry in entries)
        {
            using var s = zip.CreateEntry(entry, CompressionLevel.NoCompression).Open();
            s.Write(System.Text.Encoding.UTF8.GetBytes(entry));
        }
    }
}
