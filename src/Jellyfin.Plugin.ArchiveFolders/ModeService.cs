using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.ArchiveFolders;

/// <summary>
/// The plugin's modes (spec 1a, R7.1-R7.3). Out of the box every library is in Basic mode and no
/// setting is changed. When a usable FUSE is present, Full mode is offered, and the administrator turns it
/// on for all libraries or chosen ones (<see cref="Full.FullModeService"/>). The mode of a library
/// is read from the server's own library settings: it is in Full mode when its folders are views
/// of this plugin (or real folders with the in-place opt-in). It changes only when the administrator
/// changes it (R7.2).
/// </summary>
public sealed class ModeService
{
    /// <summary>Basic mode.</summary>
    public const string Basic = "Basic";

    /// <summary>Full mode.</summary>
    public const string Full = "Full";

    /// <summary>Some libraries in each mode.</summary>
    public const string Mixed = "Mixed";

    private static readonly Lazy<string?> CallerCheck = new(CheckCallers);

    private readonly PluginContext _plugin;
    private readonly ILibraryManager _libraryManager;
    private readonly IServerApplicationPaths _paths;
    private readonly ILogger<ModeService> _logger;
    private bool _announced;

    /// <summary>Initializes a new instance of the <see cref="ModeService"/> class.</summary>
    /// <param name="plugin">Plugin access.</param>
    /// <param name="libraryManager">Library manager.</param>
    /// <param name="paths">Server paths.</param>
    /// <param name="logger">Logger.</param>
    public ModeService(PluginContext plugin, ILibraryManager libraryManager, IServerApplicationPaths paths, ILogger<ModeService> logger)
    {
        _plugin = plugin;
        _libraryManager = libraryManager;
        _paths = paths;
        _logger = logger;
    }

    /// <summary>Gets the folder under which views are mounted (ADR 0004 §1).</summary>
    public string ViewsRoot
    {
        get
        {
            var configured = _plugin.Configuration.ViewsRoot;
            return Path.TrimEndingDirectorySeparator(string.IsNullOrWhiteSpace(configured) ? Path.Combine(_paths.DataPath, "archive-folders", "views") : configured);
        }
    }

    /// <summary>Gets the mode of the server as a whole: Basic, Full or Mixed.</summary>
    public string Mode
    {
        get
        {
            var libraries = LibraryModes();
            var full = libraries.Count(l => l.Full);
            return full == 0 ? Basic : full == libraries.Count ? Full : Mixed;
        }
    }

    /// <summary>Gets a value indicating whether Full mode can be turned on now: FUSE is usable and Basic mode is not forced.</summary>
    public bool FullAvailable
    {
        get
        {
            DescribeFuse(out var usable);
            return usable && !_plugin.Configuration.ForceBasicMode;
        }
    }

    /// <summary>Gets why the mode is what it is, in plain words.</summary>
    public string Reason
    {
        get
        {
            var config = _plugin.Configuration;
            var fuse = DescribeFuse(out var usable);
            var libraries = LibraryModes();
            var full = libraries.Count(l => l.Full);
            string reason;
            if (full > 0 && !usable)
            {
                reason = $"Full mode is on for {full} of {libraries.Count} libraries, but FUSE is not usable now: {fuse}. Archives in those libraries are not shown until it is fixed; ordinary files stay available. Turn Full mode off for them to use Basic mode.";
            }
            else if (full > 0 && config.FullModeForAll && !config.ForceBasicMode)
            {
                reason = $"Full mode for all libraries is set: {full} of {libraries.Count} libraries are in Full mode (views under {ViewsRoot}). Libraries and folders added later are switched within a minute.";
            }
            else if (full > 0)
            {
                reason = $"Full mode for {full} of {libraries.Count} libraries (views under {ViewsRoot}); Basic mode for the others.";
            }
            else if (config.ForceBasicMode)
            {
                reason = "Basic mode is forced in the settings.";
            }
            else if (!usable)
            {
                reason = "No usable FUSE: " + fuse + ". Basic mode: archive items play through the plugin; see the documentation for the differences.";
            }
            else
            {
                reason = "Basic mode. Full mode is available (" + fuse + "): turn it on below, for all libraries or chosen ones.";
            }

            return reason;
        }
    }

    /// <summary>Gets what FUSE looks like on this host right now.</summary>
    public string FuseState => DescribeFuse(out _);

    /// <summary>Gets a change waiting for the administrator's confirmation or a restart, or null (kept for the settings page).</summary>
    public string? Pending => null;

    /// <summary>Gets a value indicating whether some library is in Basic mode (the loopback listener is needed).</summary>
    public bool AnyBasicLibrary
    {
        get
        {
            var libraries = LibraryModes();
            return libraries.Count == 0 || libraries.Any(l => !l.Full);
        }
    }

    /// <summary>Gets whether a library location is a view of this plugin (its folder lies under the view root).</summary>
    /// <param name="location">A library location.</param>
    /// <returns>True for views.</returns>
    public bool IsView(string location)
        => location is not null && Path.TrimEndingDirectorySeparator(location).StartsWith(ViewsRoot + "/", StringComparison.Ordinal);

    /// <summary>Gets whether a library location shows archives through Full mode (a view, or a real folder with the in-place opt-in).</summary>
    /// <param name="location">A library location.</param>
    /// <returns>True in Full mode.</returns>
    public bool IsFullLocation(string location)
        => IsView(location) || (_plugin.Configuration.InPlaceFolders ?? []).Contains(Path.TrimEndingDirectorySeparator(location), StringComparer.Ordinal);

    /// <summary>Gets every library with whether it is in Full mode (all its folders are).</summary>
    /// <returns>Name and mode per library.</returns>
    public IReadOnlyList<(string Name, bool Full)> LibraryModes()
        => _libraryManager.GetVirtualFolders()
            .Select(l => (l.Name, (l.Locations ?? []).Length > 0 && (l.Locations ?? []).All(IsFullLocation)))
            .ToList();

    /// <summary>Logs the mode once at start-up: a notice when there is no FUSE (R7.1), an error when Full libraries cannot be shown.</summary>
    public void Announce()
    {
        if (_announced)
        {
            return;
        }

        _announced = true;
        var fuse = DescribeFuse(out var usable);
        var full = LibraryModes().Count(l => l.Full);
        if (full > 0 && !usable)
        {
            _logger.LogError("Archive Folders: {Reason}", Reason);
        }
        else if (!usable)
        {
            _logger.LogWarning("Archive Folders: {Reason}", Reason);
        }
        else
        {
            _logger.LogInformation("Archive Folders: {Mode} mode. {Reason} ({Fuse})", Mode, Reason, fuse);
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
            .FirstOrDefault(IsProgram);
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

        var callers = CallerCheck.Value;
        if (callers is not null)
        {
            return "views could not tell the server and its ffmpeg from other programs (" + callers + "), so nothing could play from them (R7.3)";
        }

        usable = true;
        return "FUSE is available (" + helper + ")";
    }

    /// <summary>
    /// R7.3 point 5: a view serves only the server and the processes it starts, so the host must
    /// show them in /proc. Checked once per server run with a real child process.
    /// </summary>
    private static string? CheckCallers()
    {
        try
        {
            using var child = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("/bin/sh", ["-c", "read x"]) { UseShellExecute = false, RedirectStandardInput = true });
            if (child is null)
            {
                return "no child process could be started";
            }

            try
            {
                return global::ArchiveFolders.Core.Net.ProcessTree.CannotIdentify(Environment.ProcessId, child.Id);
            }
            finally
            {
                child.StandardInput.Close();
                if (!child.WaitForExit(5_000))
                {
                    child.Kill();
                }
            }
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return "no child process could be started: " + ex.Message;
        }
    }

    /// <summary>Whether a path is a program file, following links (a dangling link is not one: File.Exists says it is).</summary>
    private static bool IsProgram(string path)
    {
        try
        {
            var info = new FileInfo(path);
            var target = info.LinkTarget is null ? info : info.ResolveLinkTarget(returnFinalTarget: true) as FileInfo;
            return target is not null && target.Exists;
        }
        catch (IOException)
        {
            return false;
        }
    }
}
