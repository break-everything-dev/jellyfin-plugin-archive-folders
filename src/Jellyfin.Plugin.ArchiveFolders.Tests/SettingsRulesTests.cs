using System;
using System.IO;
using System.Linq;
using Jellyfin.Plugin.ArchiveFolders.Archives;
using Jellyfin.Plugin.ArchiveFolders.Configuration;
using Jellyfin.Plugin.ArchiveFolders.Features;
using Xunit;

namespace Jellyfin.Plugin.ArchiveFolders.Tests;

/// <summary>What the server accepts as settings, whatever the route they come by.</summary>
public sealed class SettingsRulesTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("af-rules-").FullName;

    /// <inheritdoc />
    public void Dispose() => Directory.Delete(_root, true);

    [Theory]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData("views", "full path")]
    [InlineData("../views", "full path")]
    [InlineData("/", "root of the file system")]
    [InlineData("/media", "contains")]
    [InlineData("/media/", "contains")]
    [InlineData("/media/films", "is the library folder")]
    [InlineData("/media/films/", "is the library folder")]
    [InlineData("/media/films/views", "lies inside")]
    [InlineData("/media/shows/../films/x", "lies inside")]
    [InlineData("/media/film", null)]
    [InlineData("/media/films-views", null)]
    [InlineData("/srv/views", null)]
    public void ViewsFolder(string folder, string? expected)
    {
        var problem = SettingsRules.ViewsFolderProblem(folder, ["/media/films", "/media/music/"]);
        if (expected is null)
        {
            Assert.Null(problem);
        }
        else
        {
            Assert.Contains(expected, problem, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ViewsFolder_ThroughALink_IsSeen()
    {
        var films = Directory.CreateDirectory(Path.Combine(_root, "films")).FullName;
        var link = Path.Combine(_root, "elsewhere");
        Directory.CreateSymbolicLink(link, films);
        Assert.Contains("lies inside", SettingsRules.ViewsFolderProblem(Path.Combine(link, "views"), [films]), StringComparison.Ordinal);
        Assert.Contains("lies inside", SettingsRules.ViewsFolderProblem(Path.Combine(films, "views"), [link]), StringComparison.Ordinal);
    }

    [Fact]
    public void WriteCheck_LeavesNothingBehind()
    {
        Assert.Null(SettingsRules.WriteProblem(_root));
        Assert.Null(SettingsRules.WriteProblem(Path.Combine(_root, "a", "b", "c")));
        Assert.Empty(Directory.EnumerateFileSystemEntries(_root));
        File.WriteAllText(Path.Combine(_root, "file"), string.Empty);
        Assert.Contains("is a file", SettingsRules.WriteProblem(Path.Combine(_root, "file", "views")), StringComparison.Ordinal);
        Assert.Contains("cannot create", SettingsRules.WriteProblem("/proc/views"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(65535, true)]
    [InlineData(65536, false)]
    public void Port(int port, bool allowed) => Assert.Equal(allowed, SettingsRules.PortProblem(port) is null);

    [Fact]
    public void Values_OutOfRangeOrUnknown_AreEachNamed()
    {
        string[] formats = ["zip", "tar.gzip"];
        Assert.Empty(SettingsRules.ValueProblems(new PluginConfiguration(), formats, FeatureGuard.All));
        Assert.Empty(SettingsRules.ValueProblems(new PluginConfiguration { DisabledFormats = ["ZIP"], DisabledFeatures = [FeatureGuard.Trickplay] }, formats, FeatureGuard.All));
        var problems = SettingsRules.ValueProblems(
            new PluginConfiguration { LoopbackPort = 70000, MaxDepth = 0, MemoryCapMb = 8, DisabledFormats = ["zipp"], DisabledFeatures = ["Trick play"] }, formats, FeatureGuard.All).ToList();
        Assert.Collection(
            problems,
            p => Assert.Contains("70000", p, StringComparison.Ordinal),
            p => Assert.Contains("depth", p, StringComparison.Ordinal),
            p => Assert.Contains("16384", p, StringComparison.Ordinal),
            p => Assert.Contains("'zipp'", p, StringComparison.Ordinal),
            p => Assert.Contains("'Trick play'", p, StringComparison.Ordinal));
    }

    [Fact]
    public void SavingSettings_KeepsThePluginsOwnRecords()
    {
        var current = new PluginConfiguration
        {
            Token = "current", RetiredTokens = ["old"], FirstStartedUtc = DateTime.UnixEpoch, PathFormat = 1, FullModeViews = ["a/b\t/media/b"],
            InPlaceFolders = ["/media/c"], SuspendedFolders = ["view\t/media/d"], CreatedFolders = ["/srv/views"],
            UnfinishedSwitches = ["full\tFilms"], ScanNeeded = true,
        };
        var next = new PluginConfiguration { MaxDepth = 3, Token = "stale", FullModeViews = [] };
        next.KeepRecords(current);
        Assert.Equal(3, next.MaxDepth);
        Assert.Equal(
            (current.Token, current.RetiredTokens, current.FirstStartedUtc, current.PathFormat, current.FullModeViews, current.InPlaceFolders, current.SuspendedFolders, current.CreatedFolders, current.UnfinishedSwitches, current.ScanNeeded),
            (next.Token, next.RetiredTokens, next.FirstStartedUtc, next.PathFormat, next.FullModeViews, next.InPlaceFolders, next.SuspendedFolders, next.CreatedFolders, next.UnfinishedSwitches, next.ScanNeeded));
    }

    [Fact]
    public void ReplacedToken_StillMarksItemsAsOurs_ButNotAsCurrent()
    {
        var before = new VirtualPaths(50000, new string('a', 32));
        var after = new VirtualPaths(50001, new string('b', 32), [before.Token]);
        var item = VirtualPaths.Child(before.Root("/media/x.zip", "x"), "film.mkv");
        Assert.True(after.IsVirtual(item));
        Assert.False(after.IsCurrent(item));
        Assert.Equal(VirtualPaths.Child(after.Root("/media/x.zip", "x"), "film.mkv"), after.ToCurrent(item));
        Assert.Equal("/media/x.zip", after.Parse(item)!.Value.ArchivePath);
        Assert.False(new VirtualPaths(50001, after.Token).IsVirtual(item));
    }

    [Fact]
    public void Logs_HideEveryToken()
    {
        try
        {
            LogSafety.SetTokens("0123456789abcdef", null, "fedcba9876543210");
            Assert.Equal("x <token> y <token> z", LogSafety.Redact("x 0123456789abcdef y fedcba9876543210 z"));
        }
        finally
        {
            LogSafety.SetTokens();
        }
    }

    [Theory]
    [InlineData(960, 540, true)]
    [InlineData(960, 541, false)]
    [InlineData(1920, 1080, false)]
    public void DrawnCover_IsToldFromOtherImages(int width, int height, bool drawn)
    {
        var file = Path.Combine(_root, "poster.png");
        File.WriteAllBytes(file, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, .. "IHDR"u8, (byte)(width >> 24), (byte)(width >> 16), (byte)(width >> 8), (byte)width, (byte)(height >> 24), (byte)(height >> 16), (byte)(height >> 8), (byte)height, 8, 2]);
        Assert.Equal(drawn, PluginDisk.IsDrawnCover(file));
        File.WriteAllText(file, "not an image");
        Assert.False(PluginDisk.IsDrawnCover(file));
        Assert.False(PluginDisk.IsDrawnCover(Path.Combine(_root, "missing.png")));
    }
}
