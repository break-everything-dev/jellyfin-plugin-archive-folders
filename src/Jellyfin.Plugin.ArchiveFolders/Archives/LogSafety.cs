using System;
using System.Threading;

namespace Jellyfin.Plugin.ArchiveFolders.Archives;

/// <summary>
/// Keeps the loopback token out of everything the plugin logs (owner condition, SPEC_QUESTIONS 3).
/// Archive item paths and loopback URLs contain it; so can exception texts that quote them.
/// </summary>
public static class LogSafety
{
    private static string _token = string.Empty;

    /// <summary>Sets the token to hide.</summary>
    /// <param name="token">The token.</param>
    public static void SetToken(string token) => Volatile.Write(ref _token, token ?? string.Empty);

    /// <summary>Replaces the token in a text with a placeholder.</summary>
    /// <param name="text">Any text about to be logged.</param>
    /// <returns>The text without the token.</returns>
    public static string Redact(string? text)
    {
        var token = Volatile.Read(ref _token);
        return string.IsNullOrEmpty(text) || token.Length < 8 ? text ?? string.Empty : text.Replace(token, "<token>", StringComparison.Ordinal);
    }

    /// <summary>An exception as text (type, message, stack), without the token.</summary>
    /// <param name="ex">The exception.</param>
    /// <returns>The text.</returns>
    public static string Redact(Exception ex) => Redact(ex?.ToString());
}
