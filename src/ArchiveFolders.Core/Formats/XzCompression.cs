using System;
using System.Collections.Generic;
using ArchiveFolders.Core.Compression;
using ArchiveFolders.Core.IO;

namespace ArchiveFolders.Core.Formats;

/// <summary>xz: decoded with the SharpCompress copy that ships with the host server.</summary>
internal sealed class XzCompression : ICompression
{
    public string Id => "xz";

    public string DisplayName => "xz";

    public string Suffix => ".xz";

    public IReadOnlyList<string> TarSuffixes { get; } = [".tar.xz", ".txz"];

    public string? CheckAvailability() => HostDecoders.Check("SharpCompress.Compressors.Xz.XZStream");

    public bool MatchesContent(ReadOnlySpan<byte> header)
        => header.Length >= 6 && header[0] == 0xFD && header[1] == (byte)'7' && header[2] == (byte)'z' && header[3] == (byte)'X' && header[4] == (byte)'Z' && header[5] == 0;

    public ISeekableCodec CreateCodec(IByteSource compressed, ArchiveContext context)
        => HostDecoders.Xz(compressed, context);
}
