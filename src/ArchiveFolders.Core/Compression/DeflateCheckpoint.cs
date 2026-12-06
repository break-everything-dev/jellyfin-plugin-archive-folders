namespace ArchiveFolders.Core.Compression;

/// <summary>A point where deflate decoding can resume: input bit position, output offset and preceding window.</summary>
/// <param name="BitPosition">Bit offset of the next block header in the compressed data.</param>
/// <param name="OutputPosition">Uncompressed offset at that point.</param>
/// <param name="Window">Up to the last 32 KiB of output before that point.</param>
internal sealed record DeflateCheckpoint(long BitPosition, long OutputPosition, byte[] Window);
