using System;
using System.Runtime.CompilerServices;
using ArchiveFolders.Core.Compression;
using ArchiveFolders.Core.IO;

namespace ArchiveFolders.Core.Formats.SevenZip;

/// <summary>Creates a codec for one 7z folder.</summary>
internal static class SevenZipDecoders
{
    public static ISeekableCodec Create(SevenZipFolder folder, IByteSource packed, ArchiveContext context)
    {
        switch (folder.Method)
        {
            case SevenZipMethod.Copy:
                return new StreamCodec(() => packed.AsStream(), context.Budget, 64 * 1024, folder.UnpackSize, packed);
            case SevenZipMethod.Deflate:
                return new DeflateCodec(packed, false, context.Budget, context.SeekPointSpacing, folder.UnpackSize);
            case SevenZipMethod.Bzip2:
                return new Bzip2Codec(packed, context.Budget, context.SeekPointSpacing);
            case SevenZipMethod.Lzma:
            case SevenZipMethod.Lzma2:
                var reason = HostDecoders.Check("SharpCompress.Compressors.LZMA.LzmaStream");
                if (reason is not null)
                {
                    throw new ArchiveFormatException("LZMA unavailable: " + reason);
                }

                return Lzma(folder, packed, context);
            default:
                throw new ArchiveFormatException($"7z method {folder.MethodName} is not supported.");
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static ISeekableCodec Lzma(SevenZipFolder folder, IByteSource packed, ArchiveContext context)
    {
        var props = folder.Properties;
        long dictionary = folder.Method == SevenZipMethod.Lzma
            ? (props.Length >= 5 ? System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(props.AsSpan(1)) : 1L << 24)
            : (props.Length >= 1 ? Lzma2Dictionary(props[0]) : 1L << 24);
        var session = Math.Min(dictionary, folder.UnpackSize) + (2L * 1024 * 1024);
        if (folder.Method == SevenZipMethod.Lzma2 && props.Length == 1)
        {
            return new Lzma2ChunkCodec(packed, context.Budget, session, props[0], folder.PackSize, folder.UnpackSize);
        }

        return new StreamCodec(
            () => SharpCompress.Compressors.LZMA.LzmaStream.Create(props, new System.IO.BufferedStream(packed.AsStream(), 1 << 20), folder.PackSize, folder.UnpackSize, false),
            context.Budget,
            session,
            folder.UnpackSize,
            packed);
    }

    private static long Lzma2Dictionary(byte p) => p >= 40 ? uint.MaxValue : (2L | (p & 1)) << ((p / 2) + 11);
}
