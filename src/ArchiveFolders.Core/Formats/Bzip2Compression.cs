using System;
using System.Collections.Generic;
using ArchiveFolders.Core.Compression;
using ArchiveFolders.Core.IO;

namespace ArchiveFolders.Core.Formats;

/// <summary>bzip2: managed decoder, every block start is a seek point.</summary>
internal sealed class Bzip2Compression : ICompression
{
    public string Id => "bzip2";

    public string DisplayName => "bzip2";

    public string Suffix => ".bz2";

    public IReadOnlyList<string> TarSuffixes { get; } = [".tar.bz2", ".tbz2", ".tbz"];

    public string? CheckAvailability() => null;

    public bool MatchesContent(ReadOnlySpan<byte> header) => Bzip2Codec.Matches(header);

    public ISeekableCodec CreateCodec(IByteSource compressed, ArchiveContext context)
        => new Bzip2Codec(compressed, context.Budget, context.SeekPointSpacing);
}
