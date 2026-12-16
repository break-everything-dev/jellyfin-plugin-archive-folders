using Jellyfin.Plugin.ArchiveFolders.Configuration;
using Xunit;

namespace Jellyfin.Plugin.ArchiveFolders.Tests;

/// <summary>
/// Out of the box nothing changes the server (R5.1, R7.1): every library starts in Basic
/// mode, chosen per library, and the download tweak (ADR 0007) is off until the administrator turns it on.
/// </summary>
public sealed class ConfigurationTests
{
    [Fact]
    public void Defaults_ChangeNothing()
    {
        var config = new PluginConfiguration();
        Assert.False(config.DownloadTweak);
        Assert.False(config.FullModeForAll);
        Assert.False(config.ForceBasicMode);
        Assert.Empty(config.FullModeViews);
        Assert.Empty(config.InPlaceFolders);
    }
}
