using System;
using Jellyfin.Plugin.ArchiveFolders.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Controller;

namespace Jellyfin.Plugin.ArchiveFolders;

/// <summary>Gives services access to the plugin instance and its settings, without static state (R6.4).</summary>
public sealed class PluginContext
{
    private readonly IPluginManager _pluginManager;
    private readonly IServerApplicationPaths _paths;

    /// <summary>Initializes a new instance of the <see cref="PluginContext"/> class.</summary>
    /// <param name="pluginManager">The plugin manager.</param>
    /// <param name="paths">The server's folders.</param>
    public PluginContext(IPluginManager pluginManager, IServerApplicationPaths paths)
    {
        _pluginManager = pluginManager;
        _paths = paths;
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

    /// <summary>
    /// Saves settings that say something is done. What was done goes to the disk first: after a power
    /// cut the plugin may do work twice, but never takes work for done that was lost.
    /// </summary>
    public void SaveDone()
    {
        Flush();
        Save();
    }

    /// <summary>Puts the server's database and library settings on the disk (the server leaves that to the system).</summary>
    public void Flush() => Durable.Flush(_paths.DataPath, _paths.RootFolderPath);
}
