using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using ArchiveFolders.Core.Compression;
using ArchiveFolders.Core.Formats;
using ArchiveFolders.Core.Mapping;
using ArchiveFolders.Core.View;
using Xunit;

namespace ArchiveFolders.Core.Tests;

/// <summary>
/// The archive-owned rule of separate views (ADR 0004 §3), without a mount: ordinary paths map to
/// the real folder for changes; archives, their pieces, the entry shown for a set and everything
/// inside it are refused.
/// </summary>
public sealed class ArchiveViewWriteTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "af-view-write-" + Guid.NewGuid().ToString("N"));

    public ArchiveViewWriteTests()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "plain.nfo"), "<movie/>");
        MakeZip(Path.Combine(_root, "Film (2000).zip"), "Film (2000).mkv");
        Directory.CreateDirectory(Path.Combine(_root, "Show", "Season 01"));
        MakeZip(Path.Combine(_root, "Show", "Season 01", "Episodes.zip"), "S01E01.mkv");
        Directory.CreateDirectory(Path.Combine(_root, "Plain Folder"));
        File.WriteAllText(Path.Combine(_root, "Plain Folder", "a.txt"), "a");
        Directory.CreateDirectory(Path.Combine(_root, "Collision (2001)"));
        MakeZip(Path.Combine(_root, "Collision (2001).zip"), "c.mkv");
        var zip = File.ReadAllBytes(Path.Combine(_root, "Film (2000).zip"));
        File.WriteAllBytes(Path.Combine(_root, "Split (2002).zip.001"), zip[..(zip.Length / 2)]);
        File.WriteAllBytes(Path.Combine(_root, "Split (2002).zip.002"), zip[(zip.Length / 2)..]);
        File.WriteAllText(Path.Combine(_root, "Film (2000).par2"), "recovery");
    }

    public void Dispose() => Directory.Delete(_root, true);

    [Fact]
    public void OrdinaryFiles_MapToTheRealFolder()
    {
        using var view = NewView();
        Assert.Equal(new WriteTarget(Path.Combine(_root, "plain.nfo"), true, false, WriteRefusal.None), view.ForWrite("/plain.nfo"));
        Assert.Equal(new WriteTarget(Path.Combine(_root, "new.jpg"), false, false, WriteRefusal.None), view.ForWrite("/new.jpg"));
        Assert.Equal(new WriteTarget(Path.Combine(_root, "Plain Folder"), true, true, WriteRefusal.None), view.ForWrite("/Plain Folder"));
        Assert.Equal(new WriteTarget(Path.Combine(_root, "Show", "Season 01", "poster.jpg"), false, false, WriteRefusal.None), view.ForWrite("/Show/Season 01/poster.jpg"));
        Assert.Equal(Path.Combine(_root, "plain.nfo"), view.RealPathOf("/plain.nfo"));
        Assert.Null(view.RealPathOf("/Film (2000)/Film (2000).mkv"));
    }

    [Fact]
    public void TheRoot_IsNamedAsTheFolderItself_EvenWhenReachedThroughALink()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var link = _root + "-link";
        File.CreateSymbolicLink(link, _root);
        try
        {
            using var view = new ArchiveView(link, warn => new ArchiveFileSystem(new FormatRegistry(), new ArchiveContext(new MemoryBudget(64L * 1024 * 1024)), new ArchiveOptions(), warn), _ => { });
            // POSIX resolves "link/." to the folder itself, so lstat and lchown act on the folder.
            var root = view.RealPathOf("/")!;
            Assert.Equal(link + "/.", root);
            Assert.True(Directory.Exists(root));
            Assert.Equal(root, view.ForWrite("/").RealPath);
        }
        finally
        {
            File.Delete(link);
        }
    }

    [Theory]
    [InlineData("/Film (2000).zip")]
    [InlineData("/Film (2000)")]
    [InlineData("/Film (2000)/Film (2000).mkv")]
    [InlineData("/Film (2000)/new.nfo")]
    [InlineData("/Split (2002).zip.001")]
    [InlineData("/Split (2002).zip.002")]
    [InlineData("/Split (2002)")]
    [InlineData("/Collision (2001).zip")]
    [InlineData("/Film (2000).par2")]
    [InlineData("/Show/Season 01/Episodes.zip")]
    [InlineData("/Show/Season 01/Episodes/S01E01.mkv")]
    public void ArchivesTheirPiecesAndTheirContents_AreReadOnly(string path)
    {
        using var view = NewView();
        Assert.Equal(WriteRefusal.ArchiveOwned, view.ForWrite(path).Refusal);
        Assert.Null(view.ForWrite(path).RealPath);
    }

    [Fact]
    public void MissingParentsAndFileParents_AreRefused()
    {
        using var view = NewView();
        Assert.Equal(WriteRefusal.NoParent, view.ForWrite("/No Such Folder/x.nfo").Refusal);
        Assert.Equal(WriteRefusal.ParentNotDirectory, view.ForWrite("/plain.nfo/x").Refusal);
        Assert.Throws<ArgumentException>(() => view.ForWrite("/../outside"));
    }

    [Fact]
    public void Links_AreNeverFollowedOrChanged()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        File.CreateSymbolicLink(Path.Combine(_root, "link.mkv"), "/etc/passwd");
        using var view = NewView();
        Assert.Equal(WriteRefusal.NotShown, view.ForWrite("/link.mkv").Refusal);
    }

    [Fact]
    public void FoldersHoldingAnArchiveAtAnyDepth_CannotMove()
    {
        using var view = NewView();
        Assert.True(view.HoldsArchives(Path.Combine(_root, "Show")));
        Assert.True(view.HoldsArchives(_root));
        Assert.False(view.HoldsArchives(Path.Combine(_root, "Plain Folder")));
        Assert.False(view.HoldsArchives(Path.Combine(_root, "Collision (2001)")));
    }

    [Fact]
    public void ChangesMadeInTheRealFolder_ShowInTheViewAtOnce()
    {
        using var view = NewView();
        Assert.Null(view.Stat("/added.mkv"));
        File.WriteAllText(Path.Combine(_root, "added.mkv"), "x");
        Directory.SetLastWriteTimeUtc(_root, DateTime.UtcNow.AddSeconds(5));
        Assert.NotNull(view.Stat("/added.mkv"));
        MakeZip(Path.Combine(_root, "Later (2003).zip"), "Later (2003).mkv");
        Directory.SetLastWriteTimeUtc(_root, DateTime.UtcNow.AddSeconds(10));
        Assert.True(view.Stat("/Later (2003)")!.IsDirectory);
        Assert.Equal(WriteRefusal.ArchiveOwned, view.ForWrite("/Later (2003).zip").Refusal);
    }

    private static void MakeZip(string path, string entryName)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        var entry = zip.CreateEntry(entryName, CompressionLevel.NoCompression);
        using var stream = entry.Open();
        stream.Write(TestData.Mixed(4096));
    }

    private ArchiveView NewView()
        => new(_root, warn => new ArchiveFileSystem(new FormatRegistry(), new ArchiveContext(new MemoryBudget(64L * 1024 * 1024)), new ArchiveOptions(), warn), _ => { });
}
