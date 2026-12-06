using System;
using System.Collections.Generic;
using ArchiveFolders.Core.IO;

namespace ArchiveFolders.Core.Formats;

/// <summary>
/// A pluggable archive or compression format (R3.3). Adding a format means adding one
/// implementation and registering it in <see cref="FormatRegistry"/>; no host code changes.
/// </summary>
public interface IArchiveFormat
{
    /// <summary>Gets the stable identifier (for settings and messages), e.g. "zip".</summary>
    string Id { get; }

    /// <summary>Gets the display name, e.g. "ZIP".</summary>
    string DisplayName { get; }

    /// <summary>Gets the file name suffixes this format claims, longest first (".tar.gz" before ".gz").</summary>
    IReadOnlyList<string> Suffixes { get; }

    /// <summary>Gets a value indicating whether the format produces a single file rather than a folder.</summary>
    bool IsSingleFile { get; }

    /// <summary>Checks what the format needs on this host (R3.4).</summary>
    /// <returns>Null if available, otherwise the reason it is not.</returns>
    string? CheckAvailability();

    /// <summary>Checks the leading bytes.</summary>
    /// <param name="header">At least the first 512 bytes of the data (fewer if the data is shorter).</param>
    /// <returns>True if the content looks like this format.</returns>
    bool MatchesContent(ReadOnlySpan<byte> header);

    /// <summary>Opens the archive.</summary>
    /// <param name="source">The archive bytes (a split set already joined virtually).</param>
    /// <param name="context">Limits and shared resources.</param>
    /// <returns>A reader that owns <paramref name="source"/>.</returns>
    IArchiveReader Open(IByteSource source, ArchiveContext context);
}
