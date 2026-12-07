using System;
using Jellyfin.Plugin.ArchiveFolders.Configuration;
using MediaBrowser.Common.Plugins;

namespace Jellyfin.Plugin.ArchiveFolders;

/// <summary>Gives services access to the plugin instance and its settings, without static state (R6.4).</summary>
public sealed class PluginContext
{
    private readonly IPluginManager _pluginManager;

    /// <summary>Initializes a new instance of the <see cref="PluginContext"/> class.</summary>
    /// <param name="pluginManager">The plugin manager.</param>
    public PluginContext(IPluginManager pluginManager)
    {
        _pluginManager = pluginManager;
    }

    /// <summary>Gets the plugin instance.</summary>
    public Plugin Plugin => _pluginManager.GetPlugin(Plugin.PluginId)?.Instance as Plugin
        ?? throw new InvalidOperationException("The Archive Folders plugin instance is not loaded.");

    /// <summary>Gets the plugin's manifest status as the server sees it (Active, Disabled, Deleted...).</summary>
    public string Status => _pluginManager.GetPlugin(Plugin.PluginId)?.Manifest.Status.ToString() ?? "Missing";

    /// <summary>Gets the current settings.</summary>
    public PluginConfiguration Configuration => Plugin.Configuration;

    /// <summary>Saves the current settings.</summary>
    public void Save() => Plugin.SaveConfiguration();
}
