using System;
using System.IO;
using System.Linq;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.ArchiveFolders;

/// <summary>
/// Chooses the plugin's mode (spec 1a): Full when a usable FUSE is present, Basic otherwise or when
/// forced. The choice is stored and sticky (R7.2): it changes only when the administrator changes the
/// setting, and a Full-mode mount that fails is reported, never a silent switch.
/// </summary>
public sealed class ModeService
{
    /// <summary>Basic mode.</summary>
    public const string Basic = "Basic";

    /// <summary>Full mode.</summary>
    public const string Full = "Full";

    private const string ForcedReason = "forced";

    private readonly PluginContext _plugin;
    private readonly ILogger<ModeService> _logger;
    private string? _mode;

    /// <summary>Initializes a new instance of the <see cref="ModeService"/> class.</summary>
    /// <param name="plugin">Plugin access.</param>
    /// <param name="logger">Logger.</param>
    public ModeService(PluginContext plugin, ILogger<ModeService> logger)
    {
        _plugin = plugin;
        _logger = logger;
    }

    /// <summary>Gets the mode in effect for this run.</summary>
    public string Mode => _mode ??= Choose();

    /// <summary>Gets a value indicating whether Basic mode is in effect.</summary>
    public bool IsBasic => Mode == Basic;

    /// <summary>Gets why the mode is what it is, in plain words.</summary>
    public string Reason { get; private set; } = string.Empty;

    /// <summary>Gets what FUSE looks like on this host right now.</summary>
    public string FuseState => DescribeFuse(out _);

    /// <summary>Gets a pending change (the setting was changed; it applies after a restart), or null.</summary>
    public string? Pending
    {
        get
        {
            var config = _plugin.Configuration;
            string wanted;
            if (config.ForceBasicMode)
            {
                wanted = Basic;
            }
            else if (Mode == Basic && config.ModeReason == ForcedReason)
            {
                DescribeFuse(out var usable);
                wanted = usable ? Full : Basic;
            }
            else
            {
                wanted = Mode;
            }

            if (wanted == Mode)
            {
                return null;
            }

            return $"After the next restart the plugin will run in {wanted} mode. Archive items will be re-created; watch state of items without online ids may be lost.";
        }
    }

    /// <summary>Checks whether this host has a FUSE the server's user can use without root.</summary>
    /// <param name="usable">True if usable.</param>
    /// <returns>A plain description.</returns>
    public static string DescribeFuse(out bool usable)
    {
        usable = false;
        if (!OperatingSystem.IsLinux())
        {
            return "FUSE mode is available on Linux only";
        }

        if (!File.Exists("/dev/fuse"))
        {
            return "/dev/fuse is missing (FUSE is not installed or not passed into the container)";
        }

        var path = (Environment.GetEnvironmentVariable("PATH") ?? "/usr/bin:/bin").Split(':', StringSplitOptions.RemoveEmptyEntries);
        var helper = new[] { "fusermount3", "fusermount" }
            .SelectMany(n => path.Select(p => Path.Combine(p, n)))
            .FirstOrDefault(File.Exists);
        if (helper is null)
        {
            return "the unprivileged FUSE helper (fusermount3) is not installed";
        }

        if (System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture != System.Runtime.InteropServices.Architecture.X64)
        {
            return "the FUSE layer of this version supports x86-64 Linux only (this is " + System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture + ")";
        }

        if (!Jellyfin.Plugin.ArchiveFolders.Full.FuseNative.TryLoad(out var why))
        {
            return "libfuse3 cannot be loaded (" + why + "); install the fuse3 package";
        }

        try
        {
            using var device = new FileStream("/dev/fuse", FileMode.Open, FileAccess.ReadWrite);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "the server's user may not open /dev/fuse (" + ex.Message + ")";
        }

        usable = true;
        return "FUSE is available (" + helper + ")";
    }

    private string Choose()
    {
        var config = _plugin.Configuration;
        var fuse = DescribeFuse(out var usable);
        string mode;
        if (config.ForceBasicMode)
        {
            mode = Basic;
            Reason = "Basic mode is forced in the settings.";
        }
        else if (config.Mode is Basic or Full && !(config.Mode == Basic && config.ModeReason == ForcedReason))
        {
            mode = config.Mode;
            Reason = config.ModeReason + " (chosen at first start; the mode is kept until you change the setting)";
            if (mode == Full && !usable)
            {
                Reason = "Full mode was chosen at first start, but FUSE is no longer usable: " + fuse + ". Archive folders are not shown until it is fixed, or until you force Basic mode.";
                _logger.LogError("Archive Folders: {Reason}", Reason);
            }
        }
        else if (usable)
        {
            mode = Full;
            Reason = fuse;
        }
        else
        {
            mode = Basic;
            Reason = "No usable FUSE: " + fuse + ". Basic mode: archive items play through the plugin; see the documentation for the differences.";
            _logger.LogWarning("Archive Folders: {Reason}", Reason);
        }

        var stored = config.ForceBasicMode ? ForcedReason : Reason;
        if (config.Mode != mode || (config.ForceBasicMode && config.ModeReason != ForcedReason) || string.IsNullOrEmpty(config.ModeReason))
        {
            if (!string.IsNullOrEmpty(config.Mode) && config.Mode != mode)
            {
                _logger.LogWarning("Archive Folders: mode changes from {Old} to {New}; archive items will be re-created", config.Mode, mode);
            }

            config.Mode = mode;
            config.ModeReason = stored;
            _plugin.Save();
        }

        _logger.LogInformation("Archive Folders: {Mode} mode. {Reason}", mode, Reason);
        return mode;
    }
}
