using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.ArchiveFolders.Full;

/// <summary>
/// One watchdog for all views (ADR 0004 §7): a single <c>/bin/sh</c> child that waits for the
/// server's process to end, then unmounts every view lazily, as the server's user, and puts back
/// the link to the real folder where a separate view was. fusermount3's own auto_unmount does not
/// work for these mounts up to libfuse 3.15. The child is started again whenever the set of views
/// changes; its command line carries only paths.
/// </summary>
internal sealed class CrashGuard : IDisposable
{
    private const string Script =
        "p=$1; shift; while kill -0 \"$p\" 2>/dev/null; do sleep 2; done; "
        + "while [ $# -ge 2 ]; do fusermount3 -u -z -- \"$1\" 2>/dev/null; "
        + "if [ -n \"$2\" ]; then rmdir -- \"$1\" 2>/dev/null && ln -s -- \"$2\" \"$1\"; fi; shift 2; done";

    private readonly ILogger _logger;
    private readonly object _lock = new();
    private Process? _process;
    private string _key = string.Empty;

    /// <summary>Initializes a new instance of the <see cref="CrashGuard"/> class.</summary>
    /// <param name="logger">Logger.</param>
    public CrashGuard(ILogger logger) => _logger = logger;

    /// <summary>Gets a value indicating whether the watchdog runs.</summary>
    public bool IsAlive
    {
        get
        {
            lock (_lock)
            {
                return _process is { HasExited: false };
            }
        }
    }

    /// <summary>Makes the watchdog cover exactly these views (starting it again if the set changed or it died).</summary>
    /// <param name="views">Each view's mount point, and the real folder to link there afterwards (empty for a view in place).</param>
    public void Update(IReadOnlyList<(string MountPoint, string LinkTarget)> views)
    {
        var key = string.Join('\n', views.Select(v => v.MountPoint + "\t" + v.LinkTarget));
        lock (_lock)
        {
            if (key == _key && _process is { HasExited: false })
            {
                return;
            }

            if (_process is not null && key == _key && _process.HasExited && views.Count > 0)
            {
                _logger.LogWarning("Archive Folders: the Full mode crash guard had stopped; starting it again");
            }

            StopProcess();
            _key = key;
            if (views.Count == 0)
            {
                return;
            }

            var args = new List<string> { "-c", Script, "archivefolders-guard", Environment.ProcessId.ToString(CultureInfo.InvariantCulture) };
            foreach (var (mountPoint, linkTarget) in views)
            {
                args.Add(mountPoint);
                args.Add(linkTarget);
            }

            try
            {
                _process = Process.Start(new ProcessStartInfo("/bin/sh", args) { UseShellExecute = false });
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                _logger.LogWarning("Archive Folders: no crash guard for the Full mode views ({Error}); stale views are removed at the next start", ex.Message);
                _process = null;
            }
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_lock)
        {
            StopProcess();
            _key = string.Empty;
        }
    }

    private void StopProcess()
    {
        if (_process is null)
        {
            return;
        }

        try
        {
            if (!_process.HasExited)
            {
                _process.Kill();
            }
        }
        catch (InvalidOperationException)
        {
            // Already gone.
        }

        _process.Dispose();
        _process = null;
    }
}
