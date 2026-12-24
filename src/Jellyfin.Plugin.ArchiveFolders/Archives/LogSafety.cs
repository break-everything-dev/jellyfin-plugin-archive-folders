using System;
using System.Linq;
using System.Threading;

namespace Jellyfin.Plugin.ArchiveFolders.Archives;

/// <summary>
/// Keeps the loopback token out of everything the plugin logs (SPEC_QUESTIONS 3).
/// Archive item paths and loopback URLs contain it; so can exception texts that quote them.
/// </summary>
public static class LogSafety
{
    private static string[] _tokens = [];

    /// <summary>Sets the tokens to hide: the one in use and those used before.</summary>
    /// <param name="tokens">The tokens.</param>
    public static void SetTokens(params string?[] tokens) => Volatile.Write(ref _tokens, [.. (tokens ?? []).OfType<string>().Where(t => t.Length >= 8)]);

    /// <summary>Replaces the token in a text with a placeholder.</summary>
    /// <param name="text">Any text about to be logged.</param>
    /// <returns>The text without the token.</returns>
    public static string Redact(string? text)
    {
        text ??= string.Empty;
        foreach (var token in Volatile.Read(ref _tokens))
        {
            text = text.Replace(token, "<token>", StringComparison.Ordinal);
        }

        return text;
    }

    /// <summary>An exception as text (type, message, stack), without the token.</summary>
    /// <param name="ex">The exception.</param>
    /// <returns>The text.</returns>
    public static string Redact(Exception ex) => Redact(ex?.ToString());
}
