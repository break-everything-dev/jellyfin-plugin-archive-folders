using System;
using System.Collections.Generic;
using System.Linq;
using ArchiveFolders.Core.Compression;
using ArchiveFolders.Core.IO;

namespace ArchiveFolders.Core.Formats.SevenZip;

/// <summary>
/// 7z: headers parsed here; "copy" (stored) folders are read straight by offset, LZMA/LZMA2
/// folders are decoded on the fly with the host's SharpCompress, from the start of the folder
/// (solid blocks can only be decoded from their start, A9). Volumes (.7z.001...) arrive joined.
/// </summary>
internal sealed class SevenZipFormat : IArchiveFormat
{
    public string Id => "7z";

    public string DisplayName => "7z";

    public IReadOnlyList<string> Suffixes { get; } = [".7z"];

    public bool IsSingleFile => false;

    // 7z compresses its own headers with LZMA by default, so without the host's LZMA decoder the
    // format as a whole is unavailable (spec T8: the format is skipped, its archives not shown).
    public string? CheckAvailability() => HostDecoders.Check("SharpCompress.Compressors.LZMA.LzmaStream");

    public bool MatchesContent(ReadOnlySpan<byte> header)
        => header.Length >= 6 && header[0] == (byte)'7' && header[1] == (byte)'z' && header[2] == 0xBC && header[3] == 0xAF && header[4] == 0x27 && header[5] == 0x1C;

    public IArchiveReader Open(IByteSource source, ArchiveContext context)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(context);
        try
        {
            var database = SevenZipHeaderReader.Read(source, context);
            return new Reader(source, context, database);
        }
        catch
        {
            source.Dispose();
            throw;
        }
    }

    private sealed class Reader : IArchiveReader
    {
        private readonly IByteSource _source;
        private readonly ArchiveContext _context;

        public Reader(IByteSource source, ArchiveContext context, SevenZipDatabase database)
        {
            _source = source;
            _context = context;
            Entries = database.Entries;
        }

        public IReadOnlyList<ArchiveEntry> Entries { get; }

        public IByteSource OpenEntry(ArchiveEntry entry)
        {
            ArgumentNullException.ThrowIfNull(entry);

            // "Empty stream" files (7zFormat.txt kEmptyStream) have no data and no location.
            if (entry.Kind == EntryKind.File && entry.Handle is null && entry.Size == 0)
            {
                return new SliceByteSource(_source, 0, 0);
            }

            if (entry.Handle is not SevenZipFileLocation location || entry.Kind != EntryKind.File)
            {
                throw new ArgumentException("Not a file entry of this archive.", nameof(entry));
            }

            if (entry.IsEncrypted)
            {
                throw new ArchiveFormatException("Entry is encrypted.");
            }

            if (entry.Unsupported is not null)
            {
                throw new ArchiveFormatException(entry.Unsupported);
            }

            if (entry.Size == 0)
            {
                return new SliceByteSource(_source, 0, 0);
            }

            var folder = location.Folder;
            var packed = new SliceByteSource(_source, folder.PackOffset, folder.PackSize);
            if (folder.Method == SevenZipMethod.Copy)
            {
                return new SliceByteSource(packed, location.OffsetInFolder, entry.Size, ownsInner: true);
            }

            // Decode the folder from its start; the entry is a window onto the decoded folder.
            var codec = SevenZipDecoders.Create(folder, packed, _context);
            var decoded = new DecodedByteSource(codec, folder.UnpackSize);
            return new SliceByteSource(decoded, location.OffsetInFolder, entry.Size, ownsInner: true);
        }

        public void Dispose() => _source.Dispose();
    }
}
