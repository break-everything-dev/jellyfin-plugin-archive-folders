using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Hosting;

namespace Jellyfin.Plugin.ArchiveFolders.Features;

/// <summary>
/// Hands memory freed after a burst of archive work back to the system with glibc's
/// <c>malloc_trim(0)</c> (owner decision 2026-12-07, T13). glibc keeps freed memory in its
/// per-thread arenas; after a burst of decoding on many threads that shows as resident memory the
/// server no longer uses. Linux with glibc only: elsewhere (musl, Windows, macOS) it does nothing.
/// Isolated like every other feature (R7.5): if the call is missing or fails it switches itself off
/// with one warning. At most once every 10 seconds; it runs off the caller's thread. Bursts are
/// the plugin's image work (<see cref="ImageWorkGate"/>) and library scans. Basic mode only.
/// </summary>
public sealed partial class MemoryReturn : IHostedService
{
    private readonly FeatureGuard _guard;
    private readonly ModeService _mode;
    private readonly ITaskManager _tasks;
    private long _last;
    private int _running;

    /// <summary>Initializes a new instance of the <see cref="MemoryReturn"/> class.</summary>
    /// <param name="guard">Feature guard.</param>
    /// <param name="mode">Mode service.</param>
    /// <param name="tasks">The server's task manager (for the end of library scans).</param>
    public MemoryReturn(FeatureGuard guard, ModeService mode, ITaskManager tasks)
    {
        _guard = guard;
        _mode = mode;
        _tasks = tasks;
    }

    /// <summary>Gets how many times memory was handed back (for the settings page and tests).</summary>
    public int Count { get; private set; }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (_mode.IsBasic)
        {
            _tasks.TaskCompleted += OnTaskCompleted;
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken)
    {
        _tasks.TaskCompleted -= OnTaskCompleted;
        return Task.CompletedTask;
    }

    /// <summary>Called at the end of a burst of work; trims if it may.</summary>
    public void AfterBurst()
    {
        if (!OperatingSystem.IsLinux() || !_mode.IsBasic || !_guard.IsOn(FeatureGuard.MemoryReturn))
        {
            return;
        }

        var now = Environment.TickCount64;
        if (now - Interlocked.Read(ref _last) < 10_000 || Interlocked.Exchange(ref _running, 1) == 1)
        {
            return;
        }

        Interlocked.Exchange(ref _last, now);
        ThreadPool.UnsafeQueueUserWorkItem(
            _ =>
            {
                try
                {
                    _guard.Run(
                        FeatureGuard.MemoryReturn,
                        () =>
                        {
                            // 1 if memory was released, 0 if there was none to release: both fine.
                            _ = MallocTrim(0);
                            Count++;
                            return true;
                        },
                        false);
                }
                finally
                {
                    Interlocked.Exchange(ref _running, 0);
                }
            },
            null);
    }

    private void OnTaskCompleted(object? sender, TaskCompletionEventArgs e)
    {
        if (e.Task.ScheduledTask?.Key == "RefreshLibrary")
        {
            AfterBurst();
        }
    }

    [LibraryImport("libc", EntryPoint = "malloc_trim")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int MallocTrim(nuint pad);
}
