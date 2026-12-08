using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Events;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Providers;
using Microsoft.Extensions.Hosting;

namespace Jellyfin.Plugin.ArchiveFolders.Api;

/// <summary>
/// Counts the server's item refreshes (queued and running) for the status page, so an operator or
/// a test can tell when a refresh requested through the API has finished. The server reports the
/// queue but has no call for refreshes in progress; its RefreshStarted and RefreshCompleted events
/// bracket each one. Read-only: nothing here changes what the server does.
/// </summary>
public sealed class RefreshActivity : IHostedService
{
    private readonly IProviderManager _providers;
    private readonly ConcurrentDictionary<Guid, byte> _running = new();

    /// <summary>Initializes a new instance of the <see cref="RefreshActivity"/> class.</summary>
    /// <param name="providers">The server's provider manager.</param>
    public RefreshActivity(IProviderManager providers) => _providers = providers;

    /// <summary>Gets the number of item refreshes waiting in the server's queue.</summary>
    public int Queued => _providers.GetRefreshQueue().Count;

    /// <summary>Gets the number of item refreshes running now.</summary>
    public int Running => _running.Count;

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _providers.RefreshStarted += OnStarted;
        _providers.RefreshCompleted += OnCompleted;
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken)
    {
        _providers.RefreshStarted -= OnStarted;
        _providers.RefreshCompleted -= OnCompleted;
        return Task.CompletedTask;
    }

    private void OnStarted(object? sender, GenericEventArgs<BaseItem> e) => _running.TryAdd(e.Argument.Id, 0);

    private void OnCompleted(object? sender, GenericEventArgs<BaseItem> e) => _running.TryRemove(e.Argument.Id, out _);
}
