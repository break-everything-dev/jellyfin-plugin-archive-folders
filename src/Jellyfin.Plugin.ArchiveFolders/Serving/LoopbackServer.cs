using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ArchiveFolders.Core.IO;
using ArchiveFolders.Core.Mapping;
using Jellyfin.Plugin.ArchiveFolders.Archives;
using MediaBrowser.Model.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.ArchiveFolders.Serving;

/// <summary>
/// Serves the bytes of archive entries to the server's own ffmpeg, ffprobe and stream relay, with
/// HTTP range support. Listens on the loopback interface only, on a port chosen once and stored,
/// behind a secret path segment (ADR 0002 §1). Nothing is written anywhere. Only GET and HEAD,
/// only with the token, only for entries of archives inside configured library folders
/// (ArchiveService.OpenRoot); the token is never logged. Stopped on disable and uninstall.
/// </summary>
public sealed class LoopbackServer : IHostedService, IAsyncDisposable
{
    private readonly PluginContext _plugin;
    private readonly ArchiveService _archives;
    private readonly ModeService _mode;
    private readonly ILogger<LoopbackServer> _logger;
    private WebApplication? _app;

    /// <summary>Initializes a new instance of the <see cref="LoopbackServer"/> class.</summary>
    /// <param name="plugin">Plugin access.</param>
    /// <param name="archives">Archive service.</param>
    /// <param name="mode">Mode service.</param>
    /// <param name="logger">Logger.</param>
    public LoopbackServer(PluginContext plugin, ArchiveService archives, ModeService mode, ILogger<LoopbackServer> logger)
    {
        _plugin = plugin;
        _archives = archives;
        _mode = mode;
        _logger = logger;
    }

    /// <summary>Gets a value indicating whether the listener is up.</summary>
    public bool IsRunning => _app is not null;

    /// <summary>Gets the port the listener is bound to, or 0.</summary>
    public int Port { get; private set; }

    /// <summary>Gets why the listener could not start (empty when it runs or is not needed).</summary>
    public string Error { get; private set; } = string.Empty;

    /// <inheritdoc />
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (!_mode.IsBasic)
        {
            return;
        }

        var config = _plugin.Configuration;
        LogSafety.SetToken(config.Token);
        var changed = false;
        if (string.IsNullOrEmpty(config.Token))
        {
            config.Token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
            LogSafety.SetToken(config.Token);
            changed = true;
        }

        if (config.LoopbackPort <= 0)
        {
            config.LoopbackPort = FreePort();
            changed = true;
        }

        if (changed)
        {
            _plugin.Save();
        }

        try
        {
            _app = await Start(config.LoopbackPort, config.Token, cancellationToken).ConfigureAwait(false);
        }
        catch (IOException ex)
        {
            // Archive item paths contain the port, so moving silently would orphan every item.
            // The administrator decides: free the port, or change it on the settings page (items are then
            // re-created at the new port by the next scan, losing nothing but the old item ids).
            Error = $"Archive items cannot play: loopback port {config.LoopbackPort} on 127.0.0.1 is in use by another program ({ex.Message}). "
                + "Stop that program, or choose another port in the Archive Folders settings, then restart Jellyfin.";
            _logger.LogError("Archive Folders: {Error}", Error);
            return;
        }

        Port = config.LoopbackPort;
        Error = string.Empty;
        _logger.LogInformation("Archive Folders: serving archive entries on 127.0.0.1:{Port}", Port);
    }

    /// <inheritdoc />
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_app is not null)
        {
            await _app.StopAsync(cancellationToken).ConfigureAwait(false);
            await _app.DisposeAsync().ConfigureAwait(false);
            _app = null;
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_app is not null)
        {
            await _app.DisposeAsync().ConfigureAwait(false);
            _app = null;
        }
    }

    private static int FreePort()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    private async Task<WebApplication> Start(int port, string token, CancellationToken cancellationToken)
    {
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        builder.Services.AddLogging();
        builder.WebHost.UseKestrelCore().ConfigureKestrel(options =>
        {
            options.Listen(IPAddress.Loopback, port);
            options.AddServerHeader = false;
        });
        var app = builder.Build();
        var prefix = Encoding.UTF8.GetBytes("/" + token + "/");
        app.Run(context => Serve(context, prefix));
        try
        {
            await app.StartAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or SocketException)
        {
            await app.DisposeAsync().ConfigureAwait(false);
            throw new IOException(ex.Message, ex);
        }

        return app;
    }

    private async Task Serve(HttpContext context, byte[] prefix)
    {
        var raw = context.Features.Get<IHttpRequestFeature>()?.RawTarget ?? string.Empty;
        var query = raw.IndexOf('?', StringComparison.Ordinal);
        var target = query >= 0 ? raw[..query] : raw;
        var bytes = Encoding.UTF8.GetBytes(target);
        if (!HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method))
        {
            context.Response.StatusCode = StatusCodes.Status405MethodNotAllowed;
            return;
        }

        if (bytes.Length <= prefix.Length
            || !CryptographicOperations.FixedTimeEquals(bytes.AsSpan(0, prefix.Length), prefix))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        ArchiveLease? lease = null;
        try
        {
            lease = _archives.Find(target[prefix.Length..], fromRequest: true);
            if (lease?.Node is not VirtualFile file)
            {
                lease?.Dispose();
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            context.Response.RegisterForDispose(lease);
            var stream = new ByteSourceStream(file.OpenRead(), ownsSource: true);
            context.Response.RegisterForDispose(stream);
            var result = Results.Stream(
                stream,
                MimeTypes.GetMimeType(file.Name) ?? "application/octet-stream",
                lastModified: new DateTimeOffset(DateTime.SpecifyKind(file.Modified, DateTimeKind.Utc)),
                enableRangeProcessing: true);
            await result.ExecuteAsync(context).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            lease?.Dispose();
            _logger.LogWarning("Archive Folders: error serving {Target} ({Error})", LogSafety.Redact(target[Math.Min(prefix.Length, target.Length)..]), LogSafety.Redact(ex));
            if (!context.Response.HasStarted)
            {
                context.Response.StatusCode = StatusCodes.Status500InternalServerError;
            }
        }
    }
}
