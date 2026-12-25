using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace Jellyfin.Plugin.ArchiveFolders;

/// <summary>
/// Writes that survive a power cut. A file is replaced as a whole, so it is always one complete
/// version; and what the plugin has done is on the disk before it notes that it is done.
/// </summary>
internal static partial class Durable
{
    private const int ReadOnly = 0;
    private const string LibC = "libc";

    /// <summary>
    /// Replaces a file: the new content is written beside it and flushed, then takes its place in one
    /// step. The file keeps its permissions, and a link stays a link. Where the folder does not allow
    /// that (a single file mounted into a container), the file is written in place and flushed.
    /// </summary>
    /// <param name="path">The file.</param>
    /// <param name="write">Writes the content.</param>
    public static void Replace(string path, Action<Stream> write)
    {
        var target = File.Exists(path) ? File.ResolveLinkTarget(path, true)?.FullName ?? path : path;
        var folder = Path.GetDirectoryName(target)!;
        Directory.CreateDirectory(folder);

        // In memory first: content that cannot be written costs nothing on the disk.
        using var content = new MemoryStream();
        write(content);
        var part = target + ".new";
        try
        {
            using (var stream = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                Write(content, stream);
            }

            if (!OperatingSystem.IsWindows() && File.Exists(target))
            {
                File.SetUnixFileMode(part, File.GetUnixFileMode(target));
            }

            File.Move(part, target, true);
            FlushFolder(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            var written = File.Exists(part) && new FileInfo(part).Length == content.Length;
            Delete(part);
            if (File.Exists(target) && !written && ex is not UnauthorizedAccessException)
            {
                // No room for the new version, for instance: the old one stays whole.
                throw;
            }

            using var stream = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.Read);
            Write(content, stream);
        }
    }

    /// <summary>
    /// Puts everything written so far to the file systems of these folders on the disk: the server's
    /// database and library files are not flushed by the server itself. Linux only; elsewhere, and
    /// where it fails, the system writes them out in its own time.
    /// </summary>
    /// <param name="folders">Folders, one of each file system.</param>
    public static void Flush(params IEnumerable<string> folders)
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        foreach (var folder in folders)
        {
            WithFolder(folder, SyncFs);
        }
    }

    /// <summary>Deletes a file if it can be deleted.</summary>
    /// <param name="path">The file.</param>
    public static void Delete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // In use or not removable by the server's user; left in place.
        }
    }

    private static void Write(MemoryStream content, FileStream stream)
    {
        content.Position = 0;
        content.CopyTo(stream);
        stream.Flush(true);
    }

    private static void FlushFolder(string folder)
    {
        if (!OperatingSystem.IsWindows())
        {
            WithFolder(folder, FSync);
        }
    }

    private static void WithFolder(string folder, Func<int, int> flush)
    {
        var fd = Open(folder, ReadOnly);
        if (fd >= 0)
        {
            _ = flush(fd);
            _ = Close(fd);
        }
    }

    [LibraryImport(LibC, EntryPoint = "open", StringMarshalling = StringMarshalling.Utf8)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int Open(string path, int flags);

    [LibraryImport(LibC, EntryPoint = "close")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int Close(int fd);

    [LibraryImport(LibC, EntryPoint = "fsync")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int FSync(int fd);

    [LibraryImport(LibC, EntryPoint = "syncfs")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int SyncFs(int fd);
}
