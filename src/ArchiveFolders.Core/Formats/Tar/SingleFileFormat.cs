using System;
using System.Collections.Generic;
using ArchiveFolders.Core.Compression;
using ArchiveFolders.Core.IO;

namespace ArchiveFolders.Core.Formats.Tar;

/// <summary>A single compressed file (movie.mkv.gz): one entry, named after the file minus the suffix.</summary>
internal sealed class SingleFileFormat : IArchiveFormat
{
    private readonly ICompression _compression;

    public SingleFileFormat(ICompression compression)
    {
        _compression = compression;
        Suffixes = [compression.Suffix];
    }

    public ICompression Compression => _compression;

    public string Id => _compression.Id;

    public string DisplayName => _compression.DisplayName;

    public IReadOnlyList<string> Suffixes { get; }

    public bool IsSingleFile => true;

    public string? CheckAvailability() => _compression.CheckAvailability();

    public bool MatchesContent(ReadOnlySpan<byte> header) => _compression.MatchesContent(header);

    public IArchiveReader Open(IByteSource source, ArchiveContext context)
        => new Reader(new DecodedByteSource(_compression.CreateCodec(source, context)));

    private sealed class Reader : IArchiveReader
    {
        private readonly DecodedByteSource _decoded;
        private readonly ArchiveEntry _entry;

        public Reader(DecodedByteSource decoded)
        {
            _decoded = decoded;

            // The name is decided by the caller (file name minus suffix); "" stands for "the file itself".
            _entry = new ArchiveEntry(string.Empty, EntryKind.File, decoded.Length, null) { Handle = decoded };
            Entries = [_entry];
        }

        public IReadOnlyList<ArchiveEntry> Entries { get; }

        public IByteSource OpenEntry(ArchiveEntry entry)
        {
            if (!ReferenceEquals(entry, _entry))
            {
                throw new ArgumentException("Not an entry of this file.", nameof(entry));
            }

            // Shares the decoder and its seek points; disposing the view does not close it.
            return new SliceByteSource(_decoded, 0, _decoded.Length);
        }

        public void Dispose() => _decoded.Dispose();
    }
}
