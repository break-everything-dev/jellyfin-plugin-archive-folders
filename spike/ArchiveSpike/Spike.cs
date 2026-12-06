using System.Net;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Resolvers;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace ArchiveSpike;

public sealed class SpikePlugin : BasePlugin<BasePluginConfiguration>
{
    public SpikePlugin(IApplicationPaths paths, IXmlSerializer xml) : base(paths, xml) { }

    public override string Name => "ArchiveSpike";

    public override Guid Id => Guid.Parse("6f3b1d2e-5a4c-4e8b-9d7f-0a1b2c3d4e5f");
}

/// <summary>Claims Name.zip and resolves it, through the built-in resolvers, as the folder Name.</summary>
public sealed class ArchiveResolver(ILibraryManager libraryManager, IFileSystem fileSystem, IServerApplicationHost host, ILogger<ArchiveResolver> logger) : IItemResolver
{
    [ThreadStatic]
    private static bool _inside;

    public ResolverPriority Priority => ResolverPriority.Plugin;

    public BaseItem? ResolvePath(ItemResolveArgs args)
    {
        if (_inside || args.IsDirectory || args.Parent is null || VirtualFs.IsVirtual(args.Path)
            || !args.Path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        VirtualFs.BaseUrl = host.GetLocalApiUrl("127.0.0.1", "http");
        try
        {
            VirtualFs.Root(args.Path);
            var url = VirtualFs.RootUrl(args.Path);
            var ds = new ArchiveDirectoryService(fileSystem);
            var meta = ds.GetFileSystemEntry(url)!;
            _inside = true;
            try
            {
                var item = libraryManager.ResolvePath(meta, args.Parent, ds, args.CollectionType);
                logger.LogInformation("ArchiveSpike: {Archive} -> {Type} {Path}", args.Path, item?.GetType().Name, item?.Path);
                return item;
            }
            finally
            {
                _inside = false;
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "ArchiveSpike: skipping {Archive}", args.Path);
            return null;
        }
    }
}

/// <summary>After a scan: create children of archive folders (the server never enumerates non-file folders) and probe remote items.</summary>
public sealed class ArchiveSyncTask(ILibraryManager libraryManager, IFileSystem fileSystem, IProviderManager providerManager, ILogger<ArchiveSyncTask> logger) : ILibraryPostScanTask
{
    public async Task Run(IProgress<double> progress, CancellationToken cancellationToken)
    {
        var ds = new ArchiveDirectoryService(fileSystem);
        var roots = libraryManager.GetItemList(new InternalItemsQuery { Recursive = true })
            .Where(i => i.Path is not null && VirtualFs.IsVirtual(i.Path)).ToList();
        logger.LogInformation("ArchiveSpike sync: {Count} archive-backed items", roots.Count);
        foreach (var item in roots.OfType<Folder>().ToList())
        {
            await SyncFolder(item, ds, cancellationToken).ConfigureAwait(false);
        }

        var all = libraryManager.GetItemList(new InternalItemsQuery { Recursive = true })
            .Where(i => i.Path is not null && VirtualFs.IsVirtual(i.Path)).ToList();
        foreach (var item in all)
        {
            var opts = new MetadataRefreshOptions(ds)
            {
                EnableRemoteContentProbe = true,
                MetadataRefreshMode = MetadataRefreshMode.FullRefresh,
                ImageRefreshMode = MetadataRefreshMode.FullRefresh,
            };
            await providerManager.RefreshSingleItem(item, opts, cancellationToken).ConfigureAwait(false);
        }

        logger.LogInformation("ArchiveSpike sync: refreshed {Count} items", all.Count);
    }

    private async Task SyncFolder(Folder folder, ArchiveDirectoryService ds, CancellationToken ct)
    {
        var libraryOptions = libraryManager.GetLibraryOptions(folder);
        var collectionType = libraryManager.GetContentType(folder);
        var resolved = libraryManager.ResolvePaths(ds.GetFileSystemEntries(folder.Path), ds, folder, libraryOptions, collectionType).ToList();
        var existing = folder.Children.ToDictionary(c => c.Id);
        var created = resolved.Where(r => !existing.ContainsKey(r.Id)).ToList();
        foreach (var c in created)
        {
            c.SetParent(folder);
        }

        if (created.Count > 0)
        {
            libraryManager.CreateItems(created, folder, ct);
        }

        logger.LogInformation("ArchiveSpike sync: {Folder} resolved {Resolved}, created {Created}", folder.Path, resolved.Count, created.Count);
        foreach (var sub in resolved.OfType<Folder>())
        {
            var actual = libraryManager.GetItemById(sub.Id) as Folder ?? sub;
            await SyncFolder(actual, ds, ct).ConfigureAwait(false);
        }
    }
}

/// <summary>Serves bytes of archive entries with HTTP range support. Nothing is written anywhere.</summary>
[ApiController]
[AllowAnonymous]
[Route("ArchiveFolders/v")]
public sealed class ArchiveStreamController : ControllerBase
{
    [HttpGet("{**rest}")]
    [HttpHead("{**rest}")]
    public ActionResult Get([FromRoute] string rest)
    {
        var (node, _) = VirtualFs.Find(rest);
        if (node is null || node.IsDir || node.Source is null)
        {
            return NotFound();
        }

        var stream = node.Source.OpenRead();
        return File(stream, "application/octet-stream", enableRangeProcessing: true);
    }
}
