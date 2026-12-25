using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.ArchiveFolders.Full;

/// <summary>
/// One watchdog for all views (ADR 0004 §7): a single <c>/bin/sh</c> child that waits for the
/// server's process to end, then ends every view's connection, unmounts the view lazily, as the
/// server's user, and puts back the link to the real folder where a separate view was. fusermount3's
/// own auto_unmount does not work for these mounts up to libfuse 3.15. The child is started again
/// whenever the set of views changes; its command line carries only paths and connection numbers.
/// <para>
/// Ending the connection comes first, and matters most: a server that is killed while one of its own
/// threads reads through a view cannot go away. The thread waits for an answer that only the killed
/// process could give, and the kernel waits for the thread. Until the connection ends, the dead
/// process keeps its port, and the server cannot be started again. Such a process still exists, as a
/// zombie, so the watchdog looks at its state and not only at its being there. The owner of a view may
/// end its connection where the fusectl file system is mounted (any systemd host); root may
/// everywhere, with <c>umount -f</c>.
/// </para>
/// </summary>
internal sealed class CrashGuard : IDisposable
{
    // $1 the server's process; then per view its connection number, its path, and the link's target.
    // Numbers are used again once a view is gone, and a server started meanwhile may have a new view
    // at the path: only a view that still has its number is touched.
    private const string Script = """
        trap '' HUP INT TERM
        p=$1; shift
        ours() { grep -q "^[0-9]* [0-9]* 0:$1 .* - fuse[.]archivefolders " /proc/self/mountinfo; }
        while { read -r s < "/proc/$p/stat"; } 2>/dev/null; do
          case ${s##*) } in [ZX]*) break;; esac
          sleep 2
        done
        for a in "$@"; do
          case $a in connection:*) ours "${a#*:}" && { echo 1 > "/sys/fs/fuse/connections/${a#*:}/abort"; } 2>/dev/null;; esac
        done
        while [ $# -ge 3 ]; do
          if ours "${1#*:}"; then umount -f -- "$2" 2>/dev/null || fusermount3 -u -z -- "$2" 2>/dev/null; fi
          if [ -n "$3" ]; then rmdir -- "$2" 2>/dev/null && ln -s -- "$3" "$2"; fi
          shift 3
        done
        """;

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
    /// <param name="views">Each view's connection number, its mount point, and the real folder to link there afterwards (empty for a view in place).</param>
    public void Update(IReadOnlyList<(string Connection, string MountPoint, string LinkTarget)> views)
    {
        var key = string.Join('\n', views.Select(v => v.Connection + "\t" + v.MountPoint + "\t" + v.LinkTarget));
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
            foreach (var (connection, mountPoint, linkTarget) in views)
            {
                args.Add("connection:" + connection);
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
