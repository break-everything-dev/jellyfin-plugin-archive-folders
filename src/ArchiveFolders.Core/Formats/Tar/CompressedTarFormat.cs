using System;
using System.Collections.Generic;
using ArchiveFolders.Core.Compression;
using ArchiveFolders.Core.IO;

namespace ArchiveFolders.Core.Formats.Tar;

/// <summary>tar inside a stream compression (tar.gz, tar.bz2, tar.xz, tar.zst).</summary>
internal sealed class CompressedTarFormat : IArchiveFormat
{
    private readonly ICompression _compression;

    public CompressedTarFormat(ICompression compression)
    {
        _compression = compression;
        Suffixes = compression.TarSuffixes;
    }

    public string Id => "tar." + _compression.Id;

    public string DisplayName => "TAR + " + _compression.DisplayName;

    public IReadOnlyList<string> Suffixes { get; }

    public bool IsSingleFile => false;

    public string? CheckAvailability() => _compression.CheckAvailability();

    // Content alone cannot tell tar.gz from a gzip-compressed file without decoding; this only checks the compression.
    public bool MatchesContent(ReadOnlySpan<byte> header) => _compression.MatchesContent(header);

    public IArchiveReader Open(IByteSource source, ArchiveContext context)
    {
        var decoded = new DecodedByteSource(_compression.CreateCodec(source, context));
        try
        {
            return new TarReader(decoded, context, compressed: true);
        }
        catch
        {
            decoded.Dispose();
            throw;
        }
    }
}
