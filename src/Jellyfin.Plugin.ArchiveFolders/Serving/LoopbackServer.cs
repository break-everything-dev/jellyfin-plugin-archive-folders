using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ArchiveFolders.Core.IO;
using ArchiveFolders.Core.Mapping;
using ArchiveFolders.Core.Net;
using Jellyfin.Plugin.ArchiveFolders.Archives;
using Jellyfin.Plugin.ArchiveFolders.Configuration;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Model.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Connections.Features;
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
/// On Linux, a request is served only to the server process itself and its ffmpeg and ffprobe
/// children (R5.7, found through /proc, once per connection); the token is a second factor. Where
/// the peer cannot be found the token alone decides, and that is logged once. Checked in this
/// order: method, token, peer, archive. There is no way to widen the allowed peers.
/// </summary>
public sealed class LoopbackServer : IHostedService, IAsyncDisposable
{
    private readonly PluginContext _plugin;
    private readonly ArchiveService _archives;
    private readonly ModeService _mode;
    private readonly ILogger<LoopbackServer> _logger;
    private readonly IMediaEncoder _encoder;
    private readonly ILibraryManager _libraryManager;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private WebApplication? _app;
    private string _address = string.Empty;
    private string _failedAddress = string.Empty;
    private int _unknownLogged;
    private long _lastRefusalLog;

    /// <summary>Initializes a new instance of the <see cref="LoopbackServer"/> class.</summary>
    /// <param name="plugin">Plugin access.</param>
    /// <param name="archives">Archive service.</param>
    /// <param name="mode">Mode service.</param>
    /// <param name="encoder">The server's media encoder (for the ffmpeg and ffprobe paths).</param>
    /// <param name="libraryManager">Library manager.</param>
    /// <param name="logger">Logger.</param>
    public LoopbackServer(PluginContext plugin, ArchiveService archives, ModeService mode, IMediaEncoder encoder, ILibraryManager libraryManager, ILogger<LoopbackServer> logger)
    {
        _libraryManager = libraryManager;
        _encoder = encoder;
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

    /// <summary>
    /// Brings the listener in line with the settings and the libraries: it runs exactly while some
    /// library is in Basic mode (R5.7), at the port and with the token of the settings. After a
    /// change of either, a library scan makes the archive items again at the new address.
    /// </summary>
    /// <param name="needed">True when a library is about to switch to Basic mode: the listener runs whatever the libraries are now.</param>
    /// <returns>A task.</returns>
    public async Task Refresh(bool needed = false)
    {
        var moved = false;
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var wanted = needed || _mode.AnyBasicLibrary;
            var address = Address();
            if (IsRunning && (!wanted || address != _address))
            {
                moved = wanted;
                _logger.LogInformation("Archive Folders: {Reason}", wanted ? "the loopback port or token changed; restarting the loopback listener" : "every library is in Full mode; stopping the loopback listener");
                await Stop(CancellationToken.None).ConfigureAwait(false);
            }

            if (wanted && !IsRunning && address != _failedAddress)
            {
                moved |= _failedAddress.Length > 0;
                await Start(CancellationToken.None).ConfigureAwait(false);
            }

            moved &= IsRunning;
        }
        finally
        {
            _gate.Release();
        }

        if (moved)
        {
            _libraryManager.QueueLibraryScan();
        }
    }

    /// <summary>
    /// Replaces the secret part of the addresses archive items are served at. The old one stops
    /// working at once; the items are made again by a library scan, which this starts, and keep
    /// their watch state.
    /// </summary>
    /// <returns>A task.</returns>
    public async Task ReplaceToken()
    {
        var config = _plugin.Configuration;
        config.RetiredTokens = [.. (config.RetiredTokens ?? []).Append(config.Token).Where(t => !string.IsNullOrEmpty(t)).Distinct(StringComparer.Ordinal)];
        config.Token = NewToken();
        config.ScanNeeded = true;
        _plugin.Save();
        _logger.LogInformation("Archive Folders: the token of the loopback listener was replaced");
        await Refresh().ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        _plugin.Plugin.ConfigurationChanged += OnConfigurationChanged;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_mode.AnyBasicLibrary)
            {
                await Start(cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private static string NewToken() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));

    private string Address() => _plugin.Configuration.LoopbackPort.ToString(System.Globalization.CultureInfo.InvariantCulture) + "/" + _plugin.Configuration.Token;

    private void OnConfigurationChanged(object? sender, MediaBrowser.Model.Plugins.BasePluginConfiguration e)
    {
        // Not while the plugin is only waiting for a restart to be gone.
        if (_plugin.Status is not ("Disabled" or "Deleted"))
        {
            _ = Refresh();
        }
    }

    private async Task Start(CancellationToken cancellationToken)
    {
        if (IsRunning)
        {
            return;
        }

        var config = _plugin.Configuration;
        if (SettingsRules.PortProblem(config.LoopbackPort) is { } problem)
        {
            Fail($"Archive items cannot play: {problem} Choose another port in the Archive Folders settings.");
            return;
        }

        var changed = false;
        if (string.IsNullOrEmpty(config.Token))
        {
            config.Token = NewToken();
            changed = true;
        }

        LogSafety.SetTokens([config.Token, .. config.RetiredTokens ?? []]);
        if (config.LoopbackPort == 0)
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
            Fail($"Archive items cannot play: loopback port {config.LoopbackPort} on 127.0.0.1 is in use by another program ({ex.Message}). "
                + "Stop that program and restart Jellyfin, or choose another port in the Archive Folders settings.");
            return;
        }

        Port = config.LoopbackPort;
        Error = string.Empty;
        _address = Address();
        _failedAddress = string.Empty;
        _logger.LogInformation("Archive Folders: serving archive entries on 127.0.0.1:{Port}", Port);
    }

    private void Fail(string error)
    {
        Error = error;
        _failedAddress = Address();
        _logger.LogError("Archive Folders: {Error}", error);
    }

    /// <inheritdoc />
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await Stop(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task Stop(CancellationToken cancellationToken)
    {
        if (_app is not null)
        {
            await _app.StopAsync(cancellationToken).ConfigureAwait(false);
            await _app.DisposeAsync().ConfigureAwait(false);
            _app = null;
            Port = 0;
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

        _gate.Dispose();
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

    /// <summary>The programs allowed to connect besides the server itself: its ffmpeg and ffprobe.</summary>
    /// <returns>Full paths (as configured and with links resolved), or bare names if none is configured.</returns>
    private List<string> AllowedPrograms()
    {
        var allowed = new List<string>();
        foreach (var path in new[] { _encoder.EncoderPath, _encoder.ProbePath })
        {
            if (string.IsNullOrEmpty(path))
            {
                continue;
            }

            allowed.Add(path);
            try
            {
                var target = File.ResolveLinkTarget(path, returnFinalTarget: true);
                if (target is not null)
                {
                    allowed.Add(target.FullName);
                }
            }
            catch (IOException)
            {
                // Not a link, or unreadable: the configured path is all there is.
            }
        }

        if (allowed.Count == 0)
        {
            allowed.AddRange(["ffmpeg", "ffprobe"]);
        }

        return allowed;
    }

    /// <summary>Whether this request's connection comes from an allowed process (decided once per connection).</summary>
    private bool PeerAllowed(HttpContext context)
    {
        var items = context.Features.Get<IConnectionItemsFeature>()?.Items;
        if (items is not null && items.TryGetValue(typeof(PeerVerdict), out var known) && known is bool cached)
        {
            return cached;
        }

        var remote = context.Connection.RemoteIpAddress is null ? 0 : context.Connection.RemotePort;
        var (verdict, _) = LoopbackPeer.Identify(remote, context.Connection.LocalPort, AllowedPrograms());
        bool allowed;
        switch (verdict)
        {
            case PeerVerdict.Refused:
                var now = Environment.TickCount64;
                if (now - Interlocked.Read(ref _lastRefusalLog) > 60_000)
                {
                    Interlocked.Exchange(ref _lastRefusalLog, now);
                    _logger.LogWarning("Archive Folders: refused a request to the archive listener from a process that is not Jellyfin or its ffmpeg/ffprobe (client port {Port})", remote);
                }

                allowed = false;
                break;
            case PeerVerdict.Unknown:
                if (OperatingSystem.IsLinux() && Interlocked.Exchange(ref _unknownLogged, 1) == 0)
                {
                    _logger.LogWarning("Archive Folders: cannot tell which process connects to the archive listener (/proc does not show it); the secret token alone protects it");
                }

                allowed = true;
                break;
            default:
                allowed = true;
                break;
        }

        if (items is not null)
        {
            items[typeof(PeerVerdict)] = allowed;
        }

        return allowed;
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

        if (!PeerAllowed(context))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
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
