using System;
using System.Collections.Generic;
using ArchiveFolders.Core.Compression;
using ArchiveFolders.Core.IO;

namespace ArchiveFolders.Core.Formats;

/// <summary>Zstandard: decoded with the SharpCompress copy that ships with the host server.</summary>
internal sealed class ZstdCompression : ICompression
{
    public string Id => "zstd";

    public string DisplayName => "Zstandard";

    public string Suffix => ".zst";

    public IReadOnlyList<string> TarSuffixes { get; } = [".tar.zst", ".tzst"];

    public string? CheckAvailability() => HostDecoders.Check("SharpCompress.Compressors.ZStandard.DecompressionStream");

    public bool MatchesContent(ReadOnlySpan<byte> header)
        => header.Length >= 4 && header[0] == 0x28 && header[1] == 0xB5 && header[2] == 0x2F && header[3] == 0xFD;

    public ISeekableCodec CreateCodec(IByteSource compressed, ArchiveContext context)
        => HostDecoders.Zstd(compressed, context);
}
