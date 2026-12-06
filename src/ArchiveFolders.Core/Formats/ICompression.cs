using System;
using System.Collections.Generic;
using ArchiveFolders.Core.Compression;
using ArchiveFolders.Core.IO;

namespace ArchiveFolders.Core.Formats;

/// <summary>A stream compression (gzip, bzip2, xz, zstd) usable on its own or around tar.</summary>
internal interface ICompression
{
    string Id { get; }

    string DisplayName { get; }

    /// <summary>Gets the single-file suffix, e.g. ".gz".</summary>
    string Suffix { get; }

    /// <summary>Gets the tar suffixes, e.g. ".tar.gz", ".tgz".</summary>
    IReadOnlyList<string> TarSuffixes { get; }

    /// <summary>Checks what the compression needs on this host.</summary>
    /// <returns>Null if available, otherwise the reason.</returns>
    string? CheckAvailability();

    /// <summary>Checks magic bytes.</summary>
    /// <param name="header">Leading bytes.</param>
    /// <returns>True on a match.</returns>
    bool MatchesContent(ReadOnlySpan<byte> header);

    /// <summary>Creates a codec over the compressed data.</summary>
    /// <param name="compressed">Compressed bytes (owned by the codec).</param>
    /// <param name="context">Context.</param>
    /// <returns>The codec.</returns>
    ISeekableCodec CreateCodec(IByteSource compressed, ArchiveContext context);
}
