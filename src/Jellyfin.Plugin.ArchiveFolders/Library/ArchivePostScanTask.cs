using System;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Library;

namespace Jellyfin.Plugin.ArchiveFolders.Library;

/// <summary>After every library scan: brings archive items in step with the archives.</summary>
public sealed class ArchivePostScanTask : ILibraryPostScanTask
{
    private readonly ArchiveSync _sync;
    private readonly ModeService _mode;

    /// <summary>Initializes a new instance of the <see cref="ArchivePostScanTask"/> class.</summary>
    /// <param name="sync">Synchroniser.</param>
    /// <param name="mode">Mode service.</param>
    public ArchivePostScanTask(ArchiveSync sync, ModeService mode)
    {
        _sync = sync;
        _mode = mode;
    }

    /// <inheritdoc />
    public Task Run(IProgress<double> progress, CancellationToken cancellationToken)
        => _mode.IsBasic ? _sync.SyncAll(progress, cancellationToken) : Task.CompletedTask;
}
