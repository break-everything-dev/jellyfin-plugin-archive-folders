using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace Jellyfin.Plugin.ArchiveFolders.Full;

/// <summary>
/// Minimal binding to the system's libfuse 3 high-level API (LGPL-2.1, loaded dynamically, never
/// bundled). Linux x86-64 only; see ADR 0003. Checked against libfuse 3.14 (Debian 12).
/// </summary>
internal static unsafe partial class FuseNative
{
    /// <summary>Size of <c>struct fuse_operations</c> as declared here (42 callbacks).</summary>
    internal const int OperationsCount = 42;

    /// <summary>Offset of <c>fh</c> in <c>struct fuse_file_info</c>.</summary>
    internal const int FileHandleOffset = 16;

    internal const int EROFS = 30;
    internal const int ENOENT = 2;
    internal const int ENOTDIR = 20;
    internal const int EISDIR = 21;
    internal const int EIO = 5;
    internal const int EBADF = 9;
    internal const int WOk = 2;

    // The soname every distribution ships for libfuse 3 (libfuse.so.2 is the old, incompatible API).
    private const string Library = "libfuse3.so.3";
    private const string LibC = "libc";
    private static readonly Lock _loadLock = new();
    private static IntPtr _handle;

    /// <summary>Indexes of the callbacks used in <c>struct fuse_operations</c> (libfuse 3).</summary>
    internal enum Op
    {
        GetAttr = 0,
        Open = 12,
        Read = 13,
        Write = 14,
        StatFs = 15,
        Release = 17,
        OpenDir = 23,
        ReadDir = 24,
        ReleaseDir = 25,
        Access = 29,
    }

    /// <summary>Checks that libfuse 3 can be loaded.</summary>
    /// <param name="reason">Why not, if it cannot.</param>
    /// <returns>True if it can.</returns>
    internal static bool TryLoad(out string reason)
    {
        lock (_loadLock)
        {
            if (_handle != IntPtr.Zero)
            {
                reason = string.Empty;
                return true;
            }

            if (NativeLibrary.TryLoad(Library, out _handle))
            {
                reason = string.Empty;
                return true;
            }

            reason = Library + " not found";
            return false;
        }
    }

    /// <summary>
    /// Runs the request loop with several worker threads (<c>fuse_loop_mt_31</c>, libfuse 3.2 and
    /// later), so one slow read (a seek in a compressed entry) never blocks every other request.
    /// Falls back to the single-threaded loop if the library lacks it.
    /// </summary>
    /// <param name="fuse">The fuse handle.</param>
    /// <returns>The loop's result.</returns>
    internal static int Loop(IntPtr fuse)
    {
        if (TryLoad(out _) && NativeLibrary.TryGetExport(_handle, "fuse_loop_mt_31", out var mt))
        {
            return ((delegate* unmanaged<IntPtr, int, int>)mt)(fuse, 0);
        }

        return FuseLoop(fuse);
    }

    [LibraryImport(Library, EntryPoint = "fuse_new")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    internal static partial IntPtr FuseNew(ref FuseArgs args, IntPtr operations, nuint operationsSize, IntPtr privateData);

    [LibraryImport(Library, EntryPoint = "fuse_mount", StringMarshalling = StringMarshalling.Utf8)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    internal static partial int FuseMount(IntPtr fuse, string mountpoint);

    [LibraryImport(Library, EntryPoint = "fuse_exit")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    internal static partial void FuseExit(IntPtr fuse);

    [LibraryImport(Library, EntryPoint = "fuse_unmount")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    internal static partial void FuseUnmount(IntPtr fuse);

    [LibraryImport(Library, EntryPoint = "fuse_destroy")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    internal static partial void FuseDestroy(IntPtr fuse);

    [LibraryImport(Library, EntryPoint = "fuse_get_context")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    internal static partial IntPtr FuseGetContext();

    [LibraryImport(LibC, EntryPoint = "open", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    internal static partial int Open(string path, int flags);

    [LibraryImport(LibC, EntryPoint = "close")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    internal static partial int Close(int fd);

    [LibraryImport(LibC, EntryPoint = "access", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    internal static partial int Access(string path, int mode);

    [LibraryImport(Library, EntryPoint = "fuse_loop")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int FuseLoop(IntPtr fuse);

    /// <summary><c>struct fuse_args</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct FuseArgs
    {
        public int Argc;
        public IntPtr Argv;
        public int Allocated;
    }
}
