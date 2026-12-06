using System;
using System.Collections.Generic;
using ArchiveFolders.Core.Compression;
using ArchiveFolders.Core.IO;

namespace ArchiveFolders.Core.Formats;

/// <summary>gzip: managed inflater with in-memory seek points.</summary>
internal sealed class GzipCompression : ICompression
{
    public string Id => "gzip";

    public string DisplayName => "gzip";

    public string Suffix => ".gz";

    public IReadOnlyList<string> TarSuffixes { get; } = [".tar.gz", ".tgz"];

    public string? CheckAvailability() => null;

    public bool MatchesContent(ReadOnlySpan<byte> header) => header.Length >= 3 && header[0] == 0x1F && header[1] == 0x8B && header[2] == 8;

    public ISeekableCodec CreateCodec(IByteSource compressed, ArchiveContext context)
        => new DeflateCodec(compressed, true, context.Budget, context.SeekPointSpacing, null);
}
