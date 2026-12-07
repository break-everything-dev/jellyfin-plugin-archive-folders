using System;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Plugin.ArchiveFolders.Features;

/// <summary>
/// Runs the plugin's own image work for archive items (screen grabs, embedded images, cover art,
/// trickplay) one item at a time (owner decision 2026-12-07, T13). Each piece of that work
/// reads an archive entry through ffmpeg; several at once multiply decoder buffers and the
/// server's own allocations. When the last waiting piece of work is done (the end of a burst), the
/// freed memory is handed back to the system (<see cref="MemoryReturn"/>).
/// </summary>
public sealed class ImageWorkGate : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly MemoryReturn _memory;
    private int _pending;

    /// <summary>Initializes a new instance of the <see cref="ImageWorkGate"/> class.</summary>
    /// <param name="memory">Memory return after bursts.</param>
    public ImageWorkGate(MemoryReturn memory) => _memory = memory;

    /// <summary>Gets the number of image jobs running or waiting.</summary>
    public int Pending => Volatile.Read(ref _pending);

    /// <summary>Runs one item's image work when no other is running.</summary>
    /// <typeparam name="T">Result type.</typeparam>
    /// <param name="work">The work.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The work's result.</returns>
    public async Task<T> RunAsync<T>(Func<Task<T>> work, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        Interlocked.Increment(ref _pending);
        try
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                return await work().ConfigureAwait(false);
            }
            finally
            {
                _gate.Release();
            }
        }
        finally
        {
            if (Interlocked.Decrement(ref _pending) == 0)
            {
                _memory.AfterBurst();
            }
        }
    }

    /// <inheritdoc />
    public void Dispose() => _gate.Dispose();
}
