using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Jellyfin.Plugin.ArchiveFolders.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.ArchiveFolders;

/// <summary>
/// The Archive Folders plugin: archives in a library behave as the folders they contain.
/// </summary>
public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    /// <summary>The plugin id.</summary>
    public static readonly Guid PluginId = Guid.Parse("5beb5bdc-8eab-4c7b-af95-22a14a9763f4");

    /// <summary>
    /// Initializes a new instance of the <see cref="Plugin"/> class.
    /// </summary>
    /// <param name="applicationPaths">Instance of the <see cref="IApplicationPaths"/> interface.</param>
    /// <param name="xmlSerializer">Instance of the <see cref="IXmlSerializer"/> interface.</param>
    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
    }

    /// <summary>
    /// Raised first when the plugin is being uninstalled: libraries in Full mode go back to their
    /// real folders. Switching back revalidates them, which can make library images, so it comes
    /// before <see cref="Uninstalling"/>, whose clean-up removes those.
    /// </summary>
    public event EventHandler? LeavingFullMode;

    /// <summary>Raised when the plugin is being uninstalled, before its folder is removed.</summary>
    public event EventHandler? Uninstalling;

    /// <summary>Gets or sets the check settings must pass before they are saved: one sentence per problem.</summary>
    internal Func<PluginConfiguration, IReadOnlyList<string>>? SettingsCheck { get; set; }

    /// <inheritdoc />
    public override string Name => "Archive Folders";

    /// <inheritdoc />
    public override Guid Id => PluginId;

    /// <inheritdoc />
    public override string Description => "Archives (zip, rar, tar, 7z, gz...) in a library behave like the folders they contain, without extracting anything.";

    /// <inheritdoc />
    public IEnumerable<PluginPageInfo> GetPages()
    {
        return
        [
            new PluginPageInfo
            {
                Name = Name,
                EmbeddedResourcePath = string.Format(CultureInfo.InvariantCulture, "{0}.Configuration.configPage.html", GetType().Namespace)
            }
        ];
    }

    /// <summary>
    /// Saves settings from the settings page or the configuration API. Settings that would break a
    /// library are refused as a whole (the server answers 400), and the plugin's own records are kept.
    /// </summary>
    /// <param name="configuration">The new settings.</param>
    public override void UpdateConfiguration(BasePluginConfiguration configuration)
    {
        if (configuration is PluginConfiguration next)
        {
            next.KeepRecords(Configuration);
            if (SettingsCheck?.Invoke(next) is { Count: > 0 } problems)
            {
                throw new ArgumentException("Archive Folders: settings not saved. " + string.Join(" ", problems), nameof(configuration));
            }
        }

        base.UpdateConfiguration(configuration);
    }

    /// <inheritdoc />
    public override void OnUninstalling()
    {
        // Remove every item and file the plugin created (R5.2) while the plugin's services still run.
        LeavingFullMode?.Invoke(this, EventArgs.Empty);
        Uninstalling?.Invoke(this, EventArgs.Empty);
        base.OnUninstalling();

        // The server removes the plugin's folder but keeps its settings file; a clean uninstall
        // leaves nothing behind (R5.2), so it goes too.
        try
        {
            File.Delete(ConfigurationFilePath);
        }
        catch (IOException)
        {
            // In use or gone; nothing more to do.
        }
        catch (UnauthorizedAccessException)
        {
            // Not removable by the server's user; left in place.
        }
    }
}
