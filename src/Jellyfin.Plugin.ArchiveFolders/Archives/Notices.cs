using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.ArchiveFolders.Archives;

/// <summary>
/// Warnings about skipped archives and entries: each distinct message is logged once per run and
/// the most recent ones are kept in memory for the settings page.
/// </summary>
public sealed class Notices
{
    private const int Keep = 200;
    private readonly ILogger<Notices> _logger;
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
    private readonly LinkedList<string> _recent = new();
    private readonly object _lock = new();

    /// <summary>Initializes a new instance of the <see cref="Notices"/> class.</summary>
    /// <param name="logger">The logger.</param>
    public Notices(ILogger<Notices> logger)
    {
        _logger = logger;
    }

    /// <summary>Logs a warning once.</summary>
    /// <param name="message">The message.</param>
    public void Warn(string message)
    {
        message = LogSafety.Redact(message);
        lock (_lock)
        {
            if (!_seen.Add(message))
            {
                return;
            }

            _recent.AddFirst(message);
            if (_recent.Count > Keep)
            {
                _recent.RemoveLast();
            }
        }

        _logger.LogWarning("Archive Folders: {Message}", message);
    }

    /// <summary>Gets the most recent warnings, newest first.</summary>
    /// <returns>Messages.</returns>
    public IReadOnlyList<string> Recent()
    {
        lock (_lock)
        {
            return _recent.ToList();
        }
    }

    /// <summary>Forgets which messages were logged, so a new scan reports problems again.</summary>
    public void Reset()
    {
        lock (_lock)
        {
            _seen.Clear();
        }
    }
}
