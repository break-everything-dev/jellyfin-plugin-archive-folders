using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using ArchiveFolders.Core.Compression;
using ArchiveFolders.Core.IO;

namespace ArchiveFolders.Core.Formats.Rar;

/// <summary>
/// RAR 4 and 5, single and multi-volume. Stored entries are read straight from the volumes by
/// offset (across volume boundaries). Compressed entries are decoded by the host's SharpCompress;
/// its RAR code is under the unRAR licence, so it is never bundled with the plugin (R6.5). Without
/// it, compressed RAR entries are reported as unavailable and everything else keeps working (R3.4).
/// </summary>
internal sealed class RarFormat : IArchiveFormat
{
    public string Id => "rar";

    public string DisplayName => "RAR";

    public IReadOnlyList<string> Suffixes { get; } = [".rar"];

    public bool IsSingleFile => false;

    // Compressed RAR needs the host's RAR decoder. Without it the format is unavailable as a whole
    // rather than shown with its compressed entries missing (spec T8).
    public string? CheckAvailability() => HostDecoders.Check("SharpCompress.Archives.Rar.RarArchive");

    public bool MatchesContent(ReadOnlySpan<byte> header) => RarHeaderReader.Version(header) != 0;

    public IArchiveReader Open(IByteSource source, ArchiveContext context)
    {
        ArgumentNullException.ThrowIfNull(source);
        try
        {
            // Pieces are RAR volumes only if each starts with a RAR signature; otherwise the set is one
            // RAR cut into byte pieces ("name.rar.001"...) and is read as a single joined archive.
            var volumes = source is ConcatByteSource concat && concat.Pieces.All(StartsAsRar) ? concat.Pieces : [source];
            var listing = RarHeaderReader.Read(volumes, context);
            var decoder = HostDecoders.Check("SharpCompress.Archives.Rar.RarArchive");
            var entries = listing.Files.Select(f => new ArchiveEntry(f.Name, f.Kind, f.Size, f.Modified)
            {
                IsEncrypted = f.Encrypted,
                IsStored = f.Stored,
                Unsupported = f.SizeUnknown ? "RAR entry of unknown size"
                    : f.Stored || f.Kind != EntryKind.File ? null
                    : decoder is null ? null : "compressed RAR needs a RAR decoder: " + decoder,
                Handle = f,
            }).ToList();
            return new Reader(source, volumes, listing, context, entries);
        }
        catch
        {
            source.Dispose();
            throw;
        }
    }

    private static bool StartsAsRar(IByteSource piece)
    {
        Span<byte> head = stackalloc byte[8];
        return RarHeaderReader.Version(head[..piece.ReadAtLeastAt(0, head)]) != 0;
    }

    private sealed class Reader : IArchiveReader
    {
        private readonly IByteSource _source;
        private readonly IReadOnlyList<IByteSource> _volumes;
        private readonly RarListing _listing;
        private readonly ArchiveContext _context;

        public Reader(IByteSource source, IReadOnlyList<IByteSource> volumes, RarListing listing, ArchiveContext context, List<ArchiveEntry> entries)
        {
            _source = source;
            _volumes = volumes;
            _listing = listing;
            _context = context;
            Entries = entries;
        }

        public IReadOnlyList<ArchiveEntry> Entries { get; }

        public IByteSource OpenEntry(ArchiveEntry entry)
        {
            ArgumentNullException.ThrowIfNull(entry);
            if (entry.Handle is not RarFile file || entry.Kind != EntryKind.File)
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

            if (file.Stored)
            {
                var slices = file.Pieces.Select(p => (IByteSource)new SliceByteSource(_volumes[p.Volume], p.Offset, p.Length)).ToList();
                var joined = slices.Count == 1 ? slices[0] : new ConcatByteSource(slices);
                if (joined.Length != file.Size)
                {
                    throw new ArchiveFormatException("Stored RAR entry sizes disagree.");
                }

                return joined;
            }

            return Compressed(file);
        }

        public void Dispose() => _source.Dispose();

        [MethodImpl(MethodImplOptions.NoInlining)]
        private DecodedByteSource Compressed(RarFile file)
        {
            // Solid archives can only be decoded front to back: the reader decodes (and discards)
            // every earlier entry of the solid stream. Non-solid entries open directly.
            var solid = _listing.Solid || file.Solid;
            var name = file.Name;
            var codec = new StreamCodec(
                () => solid ? OpenSolid(name) : OpenDirect(name),
                _context.Budget,
                Math.Min(file.DictionarySize, Math.Max(file.Size, 256 * 1024)) + (4L * 1024 * 1024),
                file.Size);
            return new DecodedByteSource(codec, file.Size);
        }

        private List<Stream> VolumeStreams() => _volumes.Select(v => v.AsStream()).ToList();

        private Stream OpenDirect(string name)
        {
            var archive = SharpCompress.Archives.Rar.RarArchive.OpenArchive(VolumeStreams());
            var match = archive.Entries.FirstOrDefault(e => Normalize(e.Key) == name)
                ?? throw new ArchiveFormatException($"RAR entry '{name}' not found by the decoder.");
            return new OwningStream(match.OpenEntryStream(), archive);
        }

        private Stream OpenSolid(string name)
        {
            var reader = SharpCompress.Readers.Rar.RarReader.OpenReader(VolumeStreams());
            while (reader.MoveToNextEntry())
            {
                if (!reader.Entry.IsDirectory && Normalize(reader.Entry.Key) == name)
                {
                    return new OwningStream(reader.OpenEntryStream(), reader);
                }
            }

            reader.Dispose();
            throw new ArchiveFormatException($"RAR entry '{name}' not found by the decoder.");
        }

        private static string Normalize(string? key) => (key ?? string.Empty).Replace('\\', '/');
    }
}
