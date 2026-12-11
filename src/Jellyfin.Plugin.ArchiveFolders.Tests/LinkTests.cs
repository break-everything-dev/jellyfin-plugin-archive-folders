using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Jellyfin.Plugin.ArchiveFolders.Tests;

/// <summary>
/// Kickoff 5 finding 2 (ADR 0005): symbolic links in the real folder are shown in the view as the
/// server sees them in the real folder, and no link reaches an archive-owned file for writing.
/// </summary>
public sealed class LinkTests : IDisposable
{
    private const int OWrOnly = 1;
    private readonly string _outside = Path.Combine(Path.GetTempPath(), "af-outside-" + Guid.NewGuid().ToString("N"));
    private readonly byte[] _film = Enumerable.Range(0, 5000).Select(i => (byte)i).ToArray();
    private readonly MountedView _v;

    public LinkTests()
    {
        Directory.CreateDirectory(Path.Combine(_outside, "Dir", "sub"));
        File.WriteAllBytes(Path.Combine(_outside, "film.mkv"), _film);
        File.WriteAllText(Path.Combine(_outside, "Dir", "plain.txt"), "plain");
        MountedView.MakeZip(Path.Combine(_outside, "Dir", "Inner (2004).zip"), "inner.mkv");
        MountedView.MakeZip(Path.Combine(_outside, "Real.zip"), "linked.mkv");
        MountedView.MakeZip(Path.Combine(_outside, "Hidden (2005).zip"), "hidden.mkv");
        File.WriteAllText(Path.Combine(_outside, "x.par2"), "recovery");
        File.CreateSymbolicLink(Path.Combine(_outside, "hop.mkv"), Path.Combine(_outside, "film.mkv"));
        Directory.CreateSymbolicLink(Path.Combine(_outside, "HopDir"), Path.Combine(_outside, "Dir"));
        File.CreateSymbolicLink(Path.Combine(_outside, "hop-hidden.txt"), Path.Combine(_outside, "Hidden (2005).zip"));
        _v = new MountedView(real =>
        {
            File.WriteAllBytes(Path.Combine(real, "real.mkv"), _film);
            Directory.CreateDirectory(Path.Combine(real, "Sub"));
            File.WriteAllText(Path.Combine(real, "Sub", "a.txt"), "a");
            File.CreateSymbolicLink(Path.Combine(real, "rel-link.mkv"), "real.mkv");
            File.CreateSymbolicLink(Path.Combine(real, "abs-link.mkv"), Path.Combine(real, "real.mkv"));
            File.CreateSymbolicLink(Path.Combine(real, "out-link.mkv"), Path.Combine(_outside, "film.mkv"));
            Directory.CreateSymbolicLink(Path.Combine(real, "OutDir"), Path.Combine(_outside, "Dir"));
            Directory.CreateSymbolicLink(Path.Combine(real, "RelDir"), "Sub");
            File.CreateSymbolicLink(Path.Combine(real, "dangling"), "/nonexistent/af-test");
            File.CreateSymbolicLink(Path.Combine(real, "Linked (2003).zip"), Path.Combine(_outside, "Real.zip"));
            File.CreateSymbolicLink(Path.Combine(real, "sneaky.txt"), Path.Combine(_outside, "Hidden (2005).zip"));
            File.CreateSymbolicLink(Path.Combine(real, "sneaky2.txt"), Path.Combine(_outside, "x.par2"));
            File.CreateSymbolicLink(Path.Combine(real, "chain.mkv"), Path.Combine(_outside, "hop.mkv"));
            Directory.CreateSymbolicLink(Path.Combine(real, "ChainDir"), Path.Combine(_outside, "HopDir"));
            File.CreateSymbolicLink(Path.Combine(real, "chain-hidden.txt"), Path.Combine(_outside, "hop-hidden.txt"));
            File.CreateSymbolicLink(Path.Combine(real, "loopA"), "loopB");
            File.CreateSymbolicLink(Path.Combine(real, "loopB"), "loopA");
            Directory.CreateSymbolicLink(Path.Combine(real, "Self"), ".");
        });
    }

    public void Dispose()
    {
        _v.Dispose();
        Directory.Delete(_outside, true);
    }

    [Fact]
    public void EveryLinkIsListed_AsInTheRealFolder()
    {
        var real = Directory.GetFileSystemEntries(_v.Real).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToList();
        var view = Directory.GetFileSystemEntries(_v.View).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToList();
        var expected = real.Select(n => n == "Linked (2003).zip" ? "Linked (2003)" : n).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(expected, view);
        foreach (var name in new[] { "rel-link.mkv", "abs-link.mkv", "out-link.mkv", "OutDir", "RelDir", "dangling", "sneaky.txt" })
        {
            Assert.True(new FileInfo(_v.V(name)).LinkTarget is not null, name + " is a link in the view, as in the real folder");
        }
    }

    [Fact]
    public void LinkedFiles_ReadAsInTheRealFolder()
    {
        foreach (var name in new[] { "rel-link.mkv", "abs-link.mkv", "out-link.mkv" })
        {
            Assert.Equal(_film, File.ReadAllBytes(_v.V(name)));
        }

        // .NET answers for a dangling link from the link itself; the view must answer the same.
        Assert.Equal(File.Exists(_v.R("dangling")), File.Exists(_v.V("dangling")));
        Assert.Equal(Directory.Exists(_v.R("dangling")), Directory.Exists(_v.V("dangling")));
        Assert.Throws<FileNotFoundException>(() => File.ReadAllBytes(_v.V("dangling")));
    }

    [Fact]
    public void LinkedFolders_CanBeEntered_AndShowArchivesAsFolders()
    {
        Assert.True(Directory.Exists(_v.V("OutDir")));
        Assert.Equal("plain", File.ReadAllText(_v.V("OutDir/plain.txt")));
        Assert.True(Directory.Exists(_v.V("OutDir/Inner (2004)")));
        Assert.True(File.Exists(_v.V("OutDir/Inner (2004)/inner.mkv")));
        Assert.False(File.Exists(_v.V("OutDir/Inner (2004).zip")));
        Assert.True(Directory.Exists(_v.V("OutDir/sub")));
        Assert.Equal("a", File.ReadAllText(_v.V("RelDir/a.txt")));
    }

    [Fact]
    public void ALinkWithAnArchiveName_IsShownAsTheArchiveFolder()
    {
        Assert.True(Directory.Exists(_v.V("Linked (2003)")));
        Assert.True(File.Exists(_v.V("Linked (2003)/linked.mkv")));
    }

    [Fact]
    public void NoLink_ReachesAnArchiveOwnedFileForWriting()
    {
        var zip = File.ReadAllBytes(Path.Combine(_outside, "Hidden (2005).zip"));
        var par2 = File.ReadAllBytes(Path.Combine(_outside, "x.par2"));
        foreach (var name in new[] { "sneaky.txt", "sneaky2.txt", "Linked (2003)" })
        {
            var fd = MountedView.OpenRaw(_v.V(name), OWrOnly);
            if (fd >= 0)
            {
                MountedView.CloseRaw(fd);
            }

            Assert.True(fd < 0, $"open({name}, O_WRONLY) returned {fd}");
        }

        Assert.Equal(zip, File.ReadAllBytes(Path.Combine(_outside, "Hidden (2005).zip")));
        Assert.Equal(par2, File.ReadAllBytes(Path.Combine(_outside, "x.par2")));
    }

    [Fact]
    public void OrdinaryFilesBehindALink_AreWritable_AsInTheRealFolder()
    {
        File.AppendAllText(_v.V("OutDir/plain.txt"), "+");
        Assert.Equal("plain+", File.ReadAllText(Path.Combine(_outside, "Dir", "plain.txt")));
        File.WriteAllText(_v.V("OutDir/new.nfo"), "<movie/>");
        Assert.True(File.Exists(Path.Combine(_outside, "Dir", "new.nfo")));
    }

    [Fact]
    public void DeletingALinkedFolder_RemovesOnlyTheLink_AsInTheRealFolder()
    {
        Directory.Delete(_v.V("OutDir"), true);
        Assert.False(Path.Exists(_v.R("OutDir")));
        Assert.True(File.Exists(Path.Combine(_outside, "Dir", "plain.txt")));
        Assert.True(File.Exists(Path.Combine(_outside, "Dir", "Inner (2004).zip")));
        File.Delete(_v.V("out-link.mkv"));
        Assert.False(Path.Exists(_v.R("out-link.mkv")));
        Assert.True(File.Exists(Path.Combine(_outside, "film.mkv")));
    }

    [Fact]
    public void TheLinkNamespace_IsNotListed_AndShowsOnlyLinkTargets()
    {
        Assert.DoesNotContain(Directory.GetFileSystemEntries(_v.View), e => Path.GetFileName(e).StartsWith(".archivefolders", StringComparison.Ordinal));
        Assert.False(File.Exists(Path.Combine(_v.View, ".archivefolders-links", "etc", "passwd")));
    }

    [Fact]
    public void ChainsOfLinks_LeadWhereTheyLeadInTheRealFolder()
    {
        Assert.Equal(_film, File.ReadAllBytes(_v.V("chain.mkv")));
        Assert.Equal("plain", File.ReadAllText(_v.V("ChainDir/plain.txt")));
        Assert.Contains("Inner (2004)", Directory.GetDirectories(_v.V("ChainDir")).Select(Path.GetFileName));
        // In X this name is a file holding the zip's bytes; so it is in V, read-only.
        Assert.Equal(File.ReadAllBytes(_v.R("chain-hidden.txt")), File.ReadAllBytes(_v.V("chain-hidden.txt")));
        Assert.Equal(File.ReadAllBytes(_v.R("sneaky.txt")), File.ReadAllBytes(_v.V("sneaky.txt")));
        var before = File.ReadAllBytes(Path.Combine(_outside, "Hidden (2005).zip"));
        Assert.ThrowsAny<IOException>(() => File.WriteAllText(_v.V("chain-hidden.txt"), "x"));
        Assert.Equal(before, File.ReadAllBytes(Path.Combine(_outside, "Hidden (2005).zip")));
    }

    [Fact]
    public void LoopsAndSelfLinks_BehaveAsInTheRealFolder()
    {
        foreach (var name in new[] { "loopA", "loopB" })
        {
            var real = Record(() => File.ReadAllBytes(_v.R(name)));
            var view = Record(() => File.ReadAllBytes(_v.V(name)));
            Assert.Equal(real, view);
        }

        Assert.Equal(File.ReadAllBytes(_v.R("Self/real.mkv")), File.ReadAllBytes(_v.V("Self/real.mkv")));
        Assert.Equal(File.ReadAllBytes(_v.R("Self/Self/Self/real.mkv")), File.ReadAllBytes(_v.V("Self/Self/Self/real.mkv")));
    }

    [Fact]
    public void RenamingALink_RenamesTheLinkOnly()
    {
        File.Move(_v.V("out-link.mkv"), _v.V("renamed-link.mkv"));
        Assert.Equal(Path.Combine(_outside, "film.mkv"), new FileInfo(_v.R("renamed-link.mkv")).LinkTarget);
        Assert.True(File.Exists(Path.Combine(_outside, "film.mkv")));
        Directory.Move(_v.V("OutDir"), _v.V("RenamedDir"));
        Assert.Equal(Path.Combine(_outside, "Dir"), new DirectoryInfo(_v.R("RenamedDir")).LinkTarget);
        Assert.Equal("plain", File.ReadAllText(_v.V("RenamedDir/plain.txt")));
    }

    private static string Record(Action action)
    {
        try
        {
            action();
            return "ok";
        }
        catch (Exception ex)
        {
            return ex.GetType().Name;
        }
    }
}
