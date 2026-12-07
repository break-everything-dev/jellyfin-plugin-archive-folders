using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.ArchiveFolders.Archives;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Tasks;

namespace Jellyfin.Plugin.ArchiveFolders.Features;

/// <summary>
/// The daily "Generate Trickplay Images" task for videos inside archives (mirrors
/// TrickplayImagesTask, 12.4, whose per-video call skips anything that is not a local file).
/// </summary>
public sealed class ArchiveTrickplayTask : IScheduledTask
{
    private readonly ArchiveTrickplay _trickplay;
    private readonly ArchiveService _archives;
    private readonly ModeService _mode;
    private readonly ILibraryManager _libraryManager;

    /// <summary>Initializes a new instance of the <see cref="ArchiveTrickplayTask"/> class.</summary>
    /// <param name="trickplay">Archive trickplay.</param>
    /// <param name="archives">Archive service.</param>
    /// <param name="mode">Mode service.</param>
    /// <param name="libraryManager">Library manager.</param>
    public ArchiveTrickplayTask(ArchiveTrickplay trickplay, ArchiveService archives, ModeService mode, ILibraryManager libraryManager)
    {
        _trickplay = trickplay;
        _archives = archives;
        _mode = mode;
        _libraryManager = libraryManager;
    }

    /// <inheritdoc />
    public string Name => "Generate trickplay images inside archives";

    /// <inheritdoc />
    public string Key => "ArchiveFoldersTrickplay";

    /// <inheritdoc />
    public string Description => "Creates trickplay images for videos inside archives (Archive Folders, Basic mode).";

    /// <inheritdoc />
    public string Category => "Archive Folders";

    /// <inheritdoc />
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
        => [new TaskTriggerInfo { Type = TaskTriggerInfoType.DailyTrigger, TimeOfDayTicks = TimeSpan.FromHours(3).Ticks }];

    /// <inheritdoc />
    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(progress);
        if (!_mode.IsBasic)
        {
            progress.Report(100);
            return;
        }

        var videos = _libraryManager.GetItemList(new InternalItemsQuery
        {
            MediaTypes = [MediaType.Video],
            IsVirtualItem = false,
            IsFolder = false,
            Recursive = true,
            IncludeOwnedItems = true,
        }).OfType<Video>().Where(v => _archives.Paths.IsVirtual(v.Path)).ToList();

        for (var i = 0; i < videos.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await _trickplay.Refresh(videos[i], false, cancellationToken).ConfigureAwait(false);
            progress.Report(100d * (i + 1) / videos.Count);
        }

        progress.Report(100);
    }
}
