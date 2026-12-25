using System;
using System.IO;
using System.Runtime.Versioning;
using System.Text;
using Jellyfin.Plugin.ArchiveFolders.Features;
using Jellyfin.Plugin.ArchiveFolders.Full;
using Xunit;

namespace Jellyfin.Plugin.ArchiveFolders.Tests;

/// <summary>Files the plugin writes are always one whole version, whatever goes wrong while writing.</summary>
public sealed class DurableTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("af-durable-").FullName;

    /// <inheritdoc />
    public void Dispose() => Directory.Delete(_root, true);

    [Fact]
    public void Replace_WritesTheWholeFile_AndLeavesNothingBeside()
    {
        var file = Path.Combine(_root, "new", "settings.xml");
        Durable.Replace(file, Text("one"));
        Durable.Replace(file, Text("two"));
        Assert.Equal("two", File.ReadAllText(file));
        Assert.Equal([file], Directory.GetFiles(Path.GetDirectoryName(file)!));
    }

    [Fact]
    public void Replace_ContentThatCannotBeWritten_KeepsTheOldFile()
    {
        var file = Path.Combine(_root, "settings.xml");
        Durable.Replace(file, Text("old"));
        Assert.Throws<InvalidOperationException>(() => Durable.Replace(file, s =>
        {
            s.Write("half of the n"u8);
            throw new InvalidOperationException();
        }));
        Assert.Equal("old", File.ReadAllText(file));
        Assert.Single(Directory.GetFiles(_root));
    }

    [Fact]
    public void Replace_TakesOverALeftoverOfAnEarlierPowerCut()
    {
        var file = Path.Combine(_root, "settings.xml");
        File.WriteAllText(file, "old");
        File.WriteAllText(file + ".new", "half of an earlier version, longer than what comes now");
        Durable.Replace(file, Text("now"));
        Assert.Equal("now", File.ReadAllText(file));
        Assert.Single(Directory.GetFiles(_root));
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void Replace_KeepsPermissions_AndALinkStaysALink()
    {
        var file = Path.Combine(_root, "real.xml");
        var link = Path.Combine(_root, "settings.xml");
        File.WriteAllText(file, "old");
        File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.CreateSymbolicLink(link, file);
        Durable.Replace(link, Text("new"));
        Assert.Equal("new", File.ReadAllText(file));
        Assert.Equal(file, new FileInfo(link).LinkTarget);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file));
    }

    [Fact]
    public void Replace_WhereNothingCanBePutBesideTheFile_WritesInPlace()
    {
        var file = Path.Combine(_root, "settings.xml");
        File.WriteAllText(file, "old and longer");

        // Something in the way of the new version, as when the file alone is mounted into a container.
        Directory.CreateDirectory(file + ".new");
        Durable.Replace(file, Text("new"));
        Assert.Equal("new", File.ReadAllText(file));
    }

    [Fact]
    public void Flush_FoldersThatAreNotThere_IsNoError()
        => Durable.Flush(_root, Path.Combine(_root, "missing"));

    [Fact]
    public void InPlaceJournal_GivesBackWhatItWasGiven()
    {
        var journal = new InPlaceJournal(Path.Combine(_root, "archive-folders"));
        Assert.Null(journal.Find("/media/films"));

        var user = Guid.NewGuid();
        var values = new IdentityCarry.Values(true, 3, true, 420_000_000, 7.5, true, new DateTime(2026, 12, 25, 1, 2, 3, DateTimeKind.Utc), 1, -1);
        journal.Keep("/media/films", [new IdentityCarry.Saved("Film (2001).zip/Film.mkv", "Some.Movie", true, Guid.NewGuid(), new() { [user] = values })]);
        journal.Keep("/media/shows", []);

        var saved = Assert.Single(journal.Find("/media/films")!);
        Assert.Equal(("Film (2001).zip/Film.mkv", "Some.Movie", true), (saved.Key, saved.Type, saved.IsVideo));
        Assert.Equal(values, saved.Data[user]);
        Assert.Empty(journal.Find("/media/shows")!);

        journal.Forget("/media/films");
        Assert.Null(journal.Find("/media/films"));
        journal.Clear();
        Assert.Empty(Directory.GetFiles(Path.Combine(_root, "archive-folders")));
    }

    [Fact]
    public void ArtworkSize_AFolderTheServerJustDeleted_CountsNothing()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "library", "ab", "item", ArchiveLocalImages.ArtworkFolder)).FullName;
        File.WriteAllText(Path.Combine(folder, "poster.jpg"), "12345");
        Assert.Equal(5, PluginDisk.ArtworkBytes(_root));
        Assert.Equal(0, PluginDisk.SizeOf(Path.Combine(_root, "gone")));
        Assert.Equal(5, PluginDisk.DeleteArtwork(_root));
        Assert.Equal(0, PluginDisk.ArtworkBytes(_root));
    }

    private static Action<Stream> Text(string text) => s => s.Write(Encoding.UTF8.GetBytes(text));
}
