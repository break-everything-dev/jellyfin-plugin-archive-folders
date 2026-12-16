using System;
using System.Threading.Tasks;
using ArchiveFolders.Core.IO;
using ArchiveFolders.Core.Mapping;
using Jellyfin.Plugin.ArchiveFolders.Archives;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Net;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.ArchiveFolders.Serving;

/// <summary>
/// Basic mode: answers the server's own Download endpoint (<c>GET /Items/{itemId}/Download</c>) for
/// items inside archives. The server can only send a real file there (<c>PhysicalFile</c>), so it
/// answers 404 for a photo and 400 for a book, video or song inside an archive; the web client's
/// photo viewer and its epub, pdf and comic readers load items through that endpoint. The filter
/// lets the server's action run first, with its own authorisation, and only replaces the answer for
/// an item inside an archive, after checking again that the caller may see and download that item.
/// Every other request, and every item outside archives, keeps the server's answer unchanged.
/// It is a tweak the administrator turns on (<see cref="Configuration.PluginConfiguration.DownloadTweak"/>,
/// off by default): with it off the filter does nothing at all.
/// </summary>
public sealed class ArchiveDownloads : IAsyncActionFilter
{
    private const string DownloadRoute = "Items/{itemId}/Download";

    private readonly PluginContext _plugin;
    private readonly ArchiveService _archives;
    private readonly ILibraryManager _libraryManager;
    private readonly IAuthorizationContext _authorization;
    private readonly ILogger<ArchiveDownloads> _logger;

    /// <summary>Initializes a new instance of the <see cref="ArchiveDownloads"/> class.</summary>
    /// <param name="plugin">The plugin (for the setting).</param>
    /// <param name="archives">Archive service.</param>
    /// <param name="libraryManager">Library manager.</param>
    /// <param name="authorization">The server's request authorisation.</param>
    /// <param name="logger">Logger.</param>
    public ArchiveDownloads(PluginContext plugin, ArchiveService archives, ILibraryManager libraryManager, IAuthorizationContext authorization, ILogger<ArchiveDownloads> logger)
    {
        _plugin = plugin;
        _archives = archives;
        _libraryManager = libraryManager;
        _authorization = authorization;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        if (!TweakOn() || !IsDownload(context) || !context.ActionArguments.TryGetValue("itemId", out var value) || value is not Guid itemId)
        {
            await next().ConfigureAwait(false);
            return;
        }

        var executed = await next().ConfigureAwait(false);
        try
        {
            // The server answered with a file it cannot send (photo), or refused the item (book,
            // video, song): both only matter for an item inside an archive.
            var refused = executed.Exception is ArgumentException && !executed.ExceptionHandled;
            var unsendable = executed.Result is PhysicalFileResult physical && _archives.Paths.IsVirtual(physical.FileName);
            if (!refused && !unsendable)
            {
                return;
            }

            var auth = await _authorization.GetAuthorizationInfo(context.HttpContext).ConfigureAwait(false);
            var user = auth.User;
            if (user is null && !auth.IsApiKey)
            {
                return;
            }

            // Visible to this caller (the server's own check), and the caller may download.
            var item = user is null ? _libraryManager.GetItemById(itemId) : _libraryManager.GetItemById<BaseItem>(itemId, user);
            if (item?.Path is not { } path || !_archives.Paths.IsVirtual(path) || (user is not null && !item.IsAuthorizedToDownload(user)))
            {
                return;
            }

            var lease = _archives.Find(path);
            if (lease?.Node is not VirtualFile file)
            {
                lease?.Dispose();
                return;
            }

            var stream = new ByteSourceStream(file.OpenRead(), ownsSource: true);
            context.HttpContext.Response.RegisterForDispose(lease);
            context.HttpContext.Response.RegisterForDispose(stream);
            executed.Result = new FileStreamResult(stream, MimeTypes.GetMimeType(file.Name) ?? "application/octet-stream")
            {
                FileDownloadName = file.Name.Replace("\"", string.Empty, StringComparison.Ordinal),
                EnableRangeProcessing = true,
                LastModified = new DateTimeOffset(DateTime.SpecifyKind(file.Modified, DateTimeKind.Utc)),
            };
            executed.Exception = null;
            executed.ExceptionHandled = true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Never worse than the server alone: its own answer stands.
            _logger.LogWarning("Archive Folders: could not serve a download from an archive; the server's answer stands ({Error})", LogSafety.Redact(ex));
        }
    }

    private bool TweakOn()
    {
        try
        {
            return _plugin.Configuration.DownloadTweak;
        }
        catch (InvalidOperationException)
        {
            // The plugin is being removed: nothing to do.
            return false;
        }
    }

    private static bool IsDownload(ActionExecutingContext context)
        => string.Equals(context.HttpContext.Request.Method, "GET", StringComparison.OrdinalIgnoreCase)
            && context.ActionDescriptor is ControllerActionDescriptor action
            && string.Equals(action.AttributeRouteInfo?.Template, DownloadRoute, StringComparison.OrdinalIgnoreCase);
}
