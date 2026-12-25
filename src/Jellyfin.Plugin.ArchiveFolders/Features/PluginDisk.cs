using System;
using System.IO;
using System.Linq;

namespace Jellyfin.Plugin.ArchiveFolders.Features;

/// <summary>
/// What the plugin itself puts on disk outside its configuration: artwork copied from archives
/// (in item metadata folders, <see cref="ArchiveLocalImages.ArtworkFolder"/>) and the short-lived
/// NFO folders in the server's temp directory (<see cref="NfoTempPrefix"/>).
/// </summary>
internal static class PluginDisk
{
    /// <summary>Prefix of the temporary NFO folders (ArchiveNfo).</summary>
    public const string NfoTempPrefix = "archivefolders-nfo-";

    private static readonly EnumerationOptions _artworkSearch = new() { RecurseSubdirectories = true, MaxRecursionDepth = 3, IgnoreInaccessible = true };

    /// <summary>Gets the artwork folders below the server's internal metadata path (library/xx/item-id/archive-artwork).</summary>
    /// <param name="internalMetadataPath">The server's internal metadata path.</param>
    /// <returns>The folders.</returns>
    public static string[] ArtworkFolders(string internalMetadataPath)
    {
        var library = Path.Combine(internalMetadataPath, "library");
        return Directory.Exists(library) ? Directory.GetDirectories(library, ArchiveLocalImages.ArtworkFolder, _artworkSearch) : [];
    }

    /// <summary>Gets the total size of copied artwork.</summary>
    /// <param name="internalMetadataPath">The server's internal metadata path.</param>
    /// <returns>Bytes.</returns>
    public static long ArtworkBytes(string internalMetadataPath)
        => ArtworkFolders(internalMetadataPath).Sum(SizeOf);

    /// <summary>Gets the size of the files in a folder. The server deletes item folders at any time: one that is gone counts nothing.</summary>
    /// <param name="folder">The folder.</param>
    /// <returns>Bytes.</returns>
    public static long SizeOf(string folder)
    {
        try
        {
            return new DirectoryInfo(folder).EnumerateFiles().Sum(f => f.Length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    /// <summary>Deletes all copied artwork.</summary>
    /// <param name="internalMetadataPath">The server's internal metadata path.</param>
    /// <returns>Bytes freed.</returns>
    public static long DeleteArtwork(string internalMetadataPath)
    {
        long freed = 0;
        foreach (var dir in ArtworkFolders(internalMetadataPath))
        {
            freed += SizeOf(dir);
            try
            {
                Directory.Delete(dir, true);
            }
            catch (DirectoryNotFoundException)
            {
                // The server was quicker.
            }

            // library/xx/item-id, then library/xx: removed only if the artwork was all they held.
            var item = Path.GetDirectoryName(dir);
            if (DeleteIfEmpty(item))
            {
                DeleteIfEmpty(Path.GetDirectoryName(item));
            }
        }

        return freed;
    }

    /// <summary>Deletes a folder if it exists and is empty.</summary>
    /// <param name="dir">The folder.</param>
    /// <returns>True if it was deleted.</returns>
    public static bool DeleteIfEmpty(string? dir)
    {
        if (dir is null || !Directory.Exists(dir) || Directory.EnumerateFileSystemEntries(dir).Any())
        {
            return false;
        }

        try
        {
            Directory.Delete(dir);
            return true;
        }
        catch (IOException)
        {
            // Something was written there meanwhile; it is not ours.
            return false;
        }
    }

    /// <summary>Deletes NFO temp folders left behind (a crash between copy and delete).</summary>
    /// <param name="tempDirectory">The server's temp directory.</param>
    /// <returns>The number of folders removed.</returns>
    public static int DeleteNfoTemp(string tempDirectory)
    {
        if (!Directory.Exists(tempDirectory))
        {
            return 0;
        }

        var count = 0;
        foreach (var dir in Directory.GetDirectories(tempDirectory, NfoTempPrefix + "*"))
        {
            try
            {
                Directory.Delete(dir, true);
                count++;
            }
            catch (IOException)
            {
                // In use by a refresh right now; that refresh deletes it itself.
            }
            catch (UnauthorizedAccessException)
            {
                // Not ours to remove.
            }
        }

        return count;
    }

    /// <summary>Whether a file looks like a library cover drawn by the server: a PNG of 960 by 540 (CollectionFolderImageProvider, 12.4).</summary>
    /// <param name="path">An image file.</param>
    /// <returns>True for a drawn cover; false for anything else, unreadable files included.</returns>
    public static bool IsDrawnCover(string path)
    {
        try
        {
            Span<byte> header = stackalloc byte[24];
            using var file = File.OpenRead(path);
            return file.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) == header.Length
                && header[..8].SequenceEqual((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A])
                && System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(header[16..]) == 960
                && System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(header[20..]) == 540;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
