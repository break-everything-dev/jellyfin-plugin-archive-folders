using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Xunit.Abstractions;

namespace Jellyfin.Plugin.ArchiveFolders.Tests;

/// <summary>
/// Kickoff 5 correction, item 6: the worker limit must leave enough workers that slow seeks in
/// compressed archives cannot stall a library scan. Several seeks to the end of large xz files
/// (each decodes the whole stream) run at once, as a scan probing several compressed films does,
/// while looking up, listing and reading other paths of the same view must stay fast.
/// </summary>
public sealed class SlowSeekTests : IDisposable
{
    /// <summary>Slow seeks at once: more than a scan runs on this machine (one probe per core).</summary>
    private static readonly int Seeks = Environment.ProcessorCount + 2;

    private readonly ITestOutputHelper _output;
    private readonly MountedView _v = new(real =>
    {
        var (code, output) = MountedView.Shell(
            $"cd '{real}' && head -c 60000000 /dev/urandom | base64 -w0 > big.bin && xz -0 -T1 big.bin"
            + string.Concat(Enumerable.Range(1, Seeks - 1).Select(i => $" && cp big.bin.xz big{i}.bin.xz")));
        if (code != 0)
        {
            throw new InvalidOperationException("could not make the xz files: " + output);
        }

        Directory.CreateDirectory(Path.Combine(real, "Other"));
        File.WriteAllText(Path.Combine(real, "Other", "film.nfo"), "<movie/>");
    });

    public SlowSeekTests(ITestOutputHelper output) => _output = output;

    public void Dispose() => _v.Dispose();

    [Fact]
    public async Task SlowSeeks_DoNotStallLookupsListingsOrOtherReads()
    {
        var names = new[] { "big.bin" }.Concat(Enumerable.Range(1, Seeks - 1).Select(i => $"big{i}.bin")).ToArray();
        var seekTime = Stopwatch.StartNew();
        // One dedicated thread per seek, so the thread pool (shared with other test classes) cannot
        // hold a seek back and make the view look slower than it is.
        var seeks = names.Select(n =>
        {
            var finished = new TaskCompletionSource<double>();
            new Thread(() =>
            {
                using var f = new FileStream(_v.V(n), FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.None);
                f.Seek(-4096, SeekOrigin.End);
                var buffer = new byte[4096];
                _ = f.Read(buffer, 0, buffer.Length);
                finished.SetResult(seekTime.Elapsed.TotalSeconds);
            }) { IsBackground = true }.Start();
            return finished.Task;
        }).ToArray();
        await Task.Delay(300);

        var worst = TimeSpan.Zero;
        var probes = 0;
        while (seeks.Any(s => !s.IsCompleted))
        {
            var probe = Stopwatch.StartNew();
            _ = Directory.GetFileSystemEntries(_v.V("Other"));
            _ = await File.ReadAllTextAsync(_v.V("Other/film.nfo"));
            _ = File.Exists(_v.V($"Other/missing-{probes}.jpg"));
            probe.Stop();
            worst = probe.Elapsed > worst ? probe.Elapsed : worst;
            probes++;
            await Task.Delay(100);
        }

        var done = await Task.WhenAll(seeks);
        var line = $"{Seeks} slow seeks took {seekTime.Elapsed.TotalSeconds:F1} s (each done at {string.Join(", ", done.Order().Select(d => d.ToString("F1", System.Globalization.CultureInfo.InvariantCulture)))} s); {probes} lookup/list/read probes meanwhile, worst {worst.TotalMilliseconds:F0} ms; workers per view {Full.FuseMount.MaxWorkers}";
        _output.WriteLine(line);
        Assert.True(seekTime.Elapsed > TimeSpan.FromSeconds(1), "the seeks were not slow, so the test shows nothing: " + line);
        Assert.True(probes >= 3, line);
        Assert.True(worst < TimeSpan.FromSeconds(1), line);

        // No seek waited for another to give its worker back.
        Assert.True(done.Max() < (done.Min() * 1.5) + 1, line);
    }
}
