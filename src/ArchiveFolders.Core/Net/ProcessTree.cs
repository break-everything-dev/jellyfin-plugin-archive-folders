using System;
using System.Globalization;
using System.IO;

namespace ArchiveFolders.Core.Net;

/// <summary>
/// Reads the process tree from <c>/proc</c>, using only what Linux shows any process about the
/// processes of its own user (no root, no ptrace). Shared by the archive listener's peer check
/// (<see cref="LoopbackPeer"/>) and the Full mode views' caller check (R7.3, ADR 0006).
/// </summary>
public static class ProcessTree
{
    private const int MaxDepth = 64;

    /// <summary>Reads a process's or thread's status.</summary>
    /// <param name="procRoot">The proc file system.</param>
    /// <param name="id">A process or thread id.</param>
    /// <returns>The status, or null if it cannot be read (gone, or hidden).</returns>
    public static ProcStatus? Status(string procRoot, int id)
    {
        int tgid = -1, ppid = -1;
        long uid = -1;
        try
        {
            foreach (var line in File.ReadLines(Path.Combine(procRoot, id.ToString(CultureInfo.InvariantCulture), "status")))
            {
                if (line.StartsWith("Tgid:", StringComparison.Ordinal))
                {
                    tgid = First(line);
                }
                else if (line.StartsWith("PPid:", StringComparison.Ordinal))
                {
                    ppid = First(line);
                }
                else if (line.StartsWith("Uid:", StringComparison.Ordinal))
                {
                    uid = First(line);
                    break;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        // A field the file does not have stays -1 (a thread id stands for its own process).
        return tgid > 0 || ppid >= 0 || uid >= 0 ? new ProcStatus(tgid > 0 ? tgid : id, ppid, uid) : null;
    }

    /// <summary>Finds how the process behind a process or thread id stands to the server.</summary>
    /// <param name="id">The id the kernel reported (a thread id is fine; 0 is the kernel).</param>
    /// <param name="server">The server's process id.</param>
    /// <param name="procRoot">The proc file system (a test can point it at a copy).</param>
    /// <returns>The relation; <see cref="ProcessRelation.Other"/> when it cannot be found.</returns>
    public static ProcessRelation RelationTo(int id, int server, string procRoot = "/proc")
    {
        if (id <= 0)
        {
            return ProcessRelation.Kernel;
        }

        if (id == server)
        {
            return ProcessRelation.Server;
        }

        var status = Status(procRoot, id);
        if (status is null)
        {
            return ProcessRelation.Other;
        }

        if (status.Value.Tgid == server)
        {
            return ProcessRelation.Server;
        }

        var parent = status.Value.PPid;
        for (var depth = 0; depth < MaxDepth && parent > 1; depth++)
        {
            if (parent == server)
            {
                return ProcessRelation.Descendant;
            }

            var next = Status(procRoot, parent);
            if (next is null)
            {
                return ProcessRelation.Other;
            }

            parent = next.Value.PPid;
        }

        return ProcessRelation.Other;
    }

    private static int First(string line)
    {
        var fields = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return fields.Length > 1 && int.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : -1;
    }
}
