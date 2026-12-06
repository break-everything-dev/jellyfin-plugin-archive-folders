using System;
using System.Collections.Generic;
using ArchiveFolders.Core.Compression;
using ArchiveFolders.Core.IO;

namespace ArchiveFolders.Core.Formats.Tar;

/// <summary>Plain tar: every entry is stored, read by offset.</summary>
internal sealed class TarFormat : IArchiveFormat
{
    public string Id => "tar";

    public string DisplayName => "TAR";

    public IReadOnlyList<string> Suffixes { get; } = [".tar"];

    public bool IsSingleFile => false;

    public string? CheckAvailability() => null;

    public bool MatchesContent(ReadOnlySpan<byte> header) => TarReader.LooksLikeTar(header);

    public IArchiveReader Open(IByteSource source, ArchiveContext context)
    {
        try
        {
            return new TarReader(source, context);
        }
        catch
        {
            source.Dispose();
            throw;
        }
    }
}
