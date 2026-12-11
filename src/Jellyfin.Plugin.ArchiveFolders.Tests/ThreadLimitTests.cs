using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Plugin.ArchiveFolders.Tests;

/// <summary>
/// Kickoff 5 item 6: each view runs at most a small fixed number of FUSE worker threads, however
/// many requests arrive at once. libfuse's workers inherit the name of the thread that runs the
/// loop ("Archive Folders FUSE", cut to 15 characters by Linux), so they are counted by name.
/// </summary>
public sealed class ThreadLimitTests : IDisposable
{
    private readonly MountedView _v = new(real =>
    {
        for (var i = 0; i < 40; i++)
        {
            Directory.CreateDirectory(Path.Combine(real, $"Folder {i}"));
            File.WriteAllBytes(Path.Combine(real, $"Folder {i}", "a.bin"), new byte[256 * 1024]);
            MountedView.MakeZip(Path.Combine(real, $"Folder {i}", $"Packed {i}.zip"), "inner.bin", 256 * 1024);
        }
    });

    public void Dispose() => _v.Dispose();

    [Fact]
    public async Task ManyRequestsAtOnce_UseAtMostTheFixedNumberOfWorkers()
    {
        var stop = DateTime.UtcNow.AddSeconds(4);
        var peak = 0;
        var names = new Dictionary<string, int>();
        var load = Enumerable.Range(0, 16).Select(t => Task.Run(() =>
        {
            var buffer = new byte[64 * 1024];
            while (DateTime.UtcNow < stop)
            {
                for (var i = t; i < 40; i += 4)
                {
                    _ = Directory.GetFileSystemEntries(_v.V($"Folder {i}"));
                    using var a = File.OpenRead(_v.V($"Folder {i}/a.bin"));
                    while (a.Read(buffer) > 0)
                    {
                    }

                    using var b = File.OpenRead(_v.V($"Folder {i}/Packed {i}/inner.bin"));
                    while (b.Read(buffer) > 0)
                    {
                    }
                }
            }
        })).ToArray();
        var all = Task.WhenAll(load);
        while (await Task.WhenAny(all, Task.Delay(50)) != all)
        {
            var now = Workers(out var seen);
            if (now > peak)
            {
                peak = now;
                names = seen;
            }
        }

        await all;

        Assert.True(peak >= 1, "the FUSE threads were found by name: " + string.Join(", ", names.Select(n => $"{n.Key}={n.Value}")));
        Assert.True(peak <= Full.FuseMount.MaxWorkers + 1, $"peak FUSE threads {peak} (loop + workers), limit {Full.FuseMount.MaxWorkers} workers + 1 loop thread");
    }

    private static int Workers(out Dictionary<string, int> names)
    {
        names = [];
        foreach (var task in Directory.EnumerateDirectories($"/proc/{Environment.ProcessId}/task"))
        {
            try
            {
                var name = File.ReadAllText(Path.Combine(task, "comm")).Trim();
                names[name] = names.GetValueOrDefault(name) + 1;
            }
            catch (IOException)
            {
                // The thread ended.
            }
        }

        return names.Where(n => n.Key.StartsWith("Archive Folder", StringComparison.Ordinal)).Sum(n => n.Value);
    }
}
