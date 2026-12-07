using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace ArchiveFolders.Core.Net;

/// <summary>What <see cref="LoopbackPeer.Identify"/> found out about the other end of a connection.</summary>
public enum PeerVerdict
{
    /// <summary>The peer is the server process itself or one of its allowed children.</summary>
    Allowed,

    /// <summary>The peer is some other process (or another user's): refuse the connection.</summary>
    Refused,

    /// <summary>The peer could not be found (no /proc, or the socket is not listed): the token alone decides.</summary>
    Unknown,
}

/// <summary>
/// Finds which process is at the other end of a loopback TCP connection, using only what Linux
/// shows a process about itself and its own children in <c>/proc</c> (no root, no ptrace). The
/// client socket is looked up in <c>/proc/self/net/tcp</c> by its two ports (or in <c>tcp6</c>: a
/// dual-mode socket, as .NET's own HTTP client uses, shows there as ::ffff:127.0.0.1); its inode is then
/// searched among the open files of the server process and of its direct children whose
/// executable is one of the allowed ones (ffmpeg, ffprobe). A socket that belongs to another user
/// is refused at once. Other platforms, and hosts where <c>/proc</c> cannot be read, give
/// <see cref="PeerVerdict.Unknown"/>.
/// </summary>
public static class LoopbackPeer
{
    private const string Ipv4Loopback = "0100007F";

    // ::ffff:127.0.0.1 as /proc/net/tcp6 prints it (four 32-bit words, each in host byte order).
    private const string MappedLoopback = "0000000000000000FFFF00000100007F";

    /// <summary>Identifies the process at the other end of a connection to this process.</summary>
    /// <param name="clientPort">The connection's remote (client) port, as the server sees it.</param>
    /// <param name="serverPort">The connection's local (server) port.</param>
    /// <param name="allowedExecutables">Full paths or file names of the child programs allowed to connect.</param>
    /// <param name="procRoot">The proc file system (a test can point it at a copy).</param>
    /// <param name="selfPid">This process's id (a test can pretend to be another one).</param>
    /// <param name="extraPids">Further processes allowed to connect (the acceptance suite's own, set by whoever starts the server).</param>
    /// <returns>The verdict, and the peer's process id when one was found.</returns>
    public static (PeerVerdict Verdict, int Pid) Identify(int clientPort, int serverPort, IReadOnlyCollection<string> allowedExecutables, string procRoot = "/proc", int selfPid = 0, IReadOnlyCollection<int>? extraPids = null)
    {
        ArgumentNullException.ThrowIfNull(allowedExecutables);
        if (!OperatingSystem.IsLinux() && procRoot == "/proc")
        {
            return (PeerVerdict.Unknown, 0);
        }

        selfPid = selfPid == 0 ? Environment.ProcessId : selfPid;
        (long Inode, long Uid)? socket = null;
        foreach (var name in new[] { "tcp", "tcp6" })
        {
            try
            {
                var table = File.ReadAllText(Path.Combine(procRoot, selfPid.ToString(CultureInfo.InvariantCulture), "net", name));
                socket = FindClientSocket(table, clientPort, serverPort);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            if (socket is not null)
            {
                break;
            }
        }

        if (socket is null)
        {
            return (PeerVerdict.Unknown, 0);
        }

        var (inode, uid) = socket.Value;
        if (inode == 0)
        {
            return (PeerVerdict.Unknown, 0);
        }

        if (uid != OwnerUid(procRoot, selfPid))
        {
            return (PeerVerdict.Refused, 0);
        }

        if (OwnsSocket(procRoot, selfPid, inode))
        {
            return (PeerVerdict.Allowed, selfPid);
        }

        foreach (var child in Children(procRoot, selfPid))
        {
            if (IsAllowedProgram(procRoot, child, allowedExecutables) && OwnsSocket(procRoot, child, inode))
            {
                return (PeerVerdict.Allowed, child);
            }
        }

        foreach (var pid in extraPids ?? [])
        {
            if (OwnsSocket(procRoot, pid, inode))
            {
                return (PeerVerdict.Allowed, pid);
            }
        }

        return (PeerVerdict.Refused, 0);
    }

    /// <summary>
    /// Finds the client end of a loopback IPv4 connection in a <c>/proc/net/tcp</c> or
    /// <c>tcp6</c> table: the socket whose local port is the client port and whose remote end is
    /// the server port (as 127.0.0.1, or ::ffff:127.0.0.1 in tcp6).
    /// </summary>
    /// <param name="table">The table's text.</param>
    /// <param name="clientPort">The client port.</param>
    /// <param name="serverPort">The server port.</param>
    /// <returns>The socket's inode and owner uid, or null if it is not listed.</returns>
    public static (long Inode, long Uid)? FindClientSocket(string table, int clientPort, int serverPort)
    {
        ArgumentNullException.ThrowIfNull(table);
        var client = ":" + clientPort.ToString("X4", CultureInfo.InvariantCulture);
        var server = ":" + serverPort.ToString("X4", CultureInfo.InvariantCulture);
        foreach (var line in table.Split('\n').Skip(1))
        {
            // sl local_address rem_address st tx_queue:rx_queue tr:tm->when retrnsmt uid timeout inode ...
            var f = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (f.Length < 10 || !IsLoopback(f[1], client) || !IsLoopback(f[2], server))
            {
                continue;
            }

            if (long.TryParse(f[7], NumberStyles.None, CultureInfo.InvariantCulture, out var uid)
                && long.TryParse(f[9], NumberStyles.None, CultureInfo.InvariantCulture, out var inode))
            {
                return (inode, uid);
            }
        }

        return null;
    }

    private static bool IsLoopback(string field, string port)
        => field.Equals(Ipv4Loopback + port, StringComparison.OrdinalIgnoreCase)
            || field.Equals(MappedLoopback + port, StringComparison.OrdinalIgnoreCase);

    private static long OwnerUid(string procRoot, int pid)
    {
        try
        {
            foreach (var line in File.ReadLines(Path.Combine(procRoot, pid.ToString(CultureInfo.InvariantCulture), "status")))
            {
                if (line.StartsWith("Uid:", StringComparison.Ordinal))
                {
                    var f = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                    return f.Length > 1 && long.TryParse(f[1], NumberStyles.None, CultureInfo.InvariantCulture, out var uid) ? uid : -1;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return -1;
        }

        return -1;
    }

    private static bool OwnsSocket(string procRoot, int pid, long inode)
    {
        var target = "socket:[" + inode.ToString(CultureInfo.InvariantCulture) + "]";
        try
        {
            foreach (var fd in Directory.EnumerateFileSystemEntries(Path.Combine(procRoot, pid.ToString(CultureInfo.InvariantCulture), "fd")))
            {
                try
                {
                    if (new FileInfo(fd).LinkTarget == target)
                    {
                        return true;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // The descriptor was closed while we looked: not this one.
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }

        return false;
    }

    private static List<int> Children(string procRoot, int parent)
    {
        var children = new List<int>();
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(procRoot))
            {
                if (!int.TryParse(Path.GetFileName(dir), NumberStyles.None, CultureInfo.InvariantCulture, out var pid) || pid == parent)
                {
                    continue;
                }

                try
                {
                    // "pid (comm) state ppid ...": comm may contain spaces and parentheses.
                    var stat = File.ReadAllText(Path.Combine(dir, "stat"));
                    var f = stat[(stat.LastIndexOf(')') + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (f.Length > 1 && int.TryParse(f[1], NumberStyles.None, CultureInfo.InvariantCulture, out var ppid) && ppid == parent)
                    {
                        children.Add(pid);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Gone, or not ours to read: not a child we would accept.
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return children;
        }

        return children;
    }

    private static bool IsAllowedProgram(string procRoot, int pid, IReadOnlyCollection<string> allowed)
    {
        string? exe;
        try
        {
            exe = new FileInfo(Path.Combine(procRoot, pid.ToString(CultureInfo.InvariantCulture), "exe")).LinkTarget;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }

        if (string.IsNullOrEmpty(exe))
        {
            return false;
        }

        var name = Path.GetFileName(exe);
        return allowed.Any(a => a.Contains('/', StringComparison.Ordinal) ? string.Equals(a, exe, StringComparison.Ordinal) : string.Equals(a, name, StringComparison.Ordinal));
    }
}
