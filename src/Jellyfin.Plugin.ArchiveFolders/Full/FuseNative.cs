using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace Jellyfin.Plugin.ArchiveFolders.Full;

/// <summary>
/// Minimal binding to the system's libfuse 3 high-level API (LGPL-2.1, loaded dynamically, never
/// bundled) and the few libc calls the pass-through needs. Linux x86-64 only; see ADR 0003 and 0004. Checked against libfuse 3.14 (Debian 12).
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
    internal const int EEXIST = 17;
    internal const int EINVAL = 22;
    internal const int EACCES = 13;
    internal const int WOk = 2;
    internal const int ONoFollow = 0x20000;
    internal const int OCreat = 0x40;
    internal const int OExcl = 0x80;
    internal const int AtFdCwd = -100;
    internal const int AtSymlinkNoFollow = 0x100;
    internal const uint RenameNoReplace = 1;

    // The soname every distribution ships for libfuse 3 (libfuse.so.2 is the old, incompatible API).
    private const string Library = "libfuse3.so.3";
    private const string LibC = "libc";
    private static readonly Lock _loadLock = new();
    private static IntPtr _handle;

    private static IntPtr _libc;
    private static delegate* unmanaged<byte*, byte*, int> _lstat;
    private static delegate* unmanaged<int, byte*, byte*, int> _lxstat;
    private static delegate* unmanaged<int, byte*, int> _fstat;
    private static delegate* unmanaged<int, int, byte*, int> _fxstat;

    /// <summary>Indexes of the callbacks used in <c>struct fuse_operations</c> (libfuse 3).</summary>
    internal enum Op
    {
        GetAttr = 0,
        ReadLink = 1,
        MkDir = 3,
        Unlink = 4,
        RmDir = 5,
        Rename = 7,
        ChMod = 9,
        ChOwn = 10,
        Truncate = 11,
        Open = 12,
        Read = 13,
        Write = 14,
        StatFs = 15,
        Flush = 16,
        Release = 17,
        FSync = 18,
        OpenDir = 23,
        ReadDir = 24,
        ReleaseDir = 25,
        Access = 29,
        Create = 30,
        UTimeNs = 32,
    }

    /// <summary>
    /// <c>lstat</c> into a <c>struct stat</c> buffer: exported by glibc 2.33 and later; older
    /// versions only export <c>__lxstat</c> (version 1 is the x86-64 layout).
    /// </summary>
    /// <param name="path">UTF-8 path, zero-terminated.</param>
    /// <param name="stat">The buffer.</param>
    /// <returns>0, or -errno.</returns>
    internal static int LStat(byte* path, byte* stat)
    {
        ResolveStat();
        var result = _lstat != null ? _lstat(path, stat) : _lxstat != null ? _lxstat(1, path, stat) : -1;
        return result == 0 ? 0 : -Marshal.GetLastSystemError();
    }

    /// <summary><c>fstat</c> into a <c>struct stat</c> buffer (or <c>__fxstat</c> on glibc before 2.33).</summary>
    /// <param name="fd">An open descriptor.</param>
    /// <param name="stat">The buffer.</param>
    /// <returns>0, or -errno.</returns>
    internal static int FStat(int fd, byte* stat)
    {
        ResolveStat();
        var result = _fstat != null ? _fstat(fd, stat) : _fxstat != null ? _fxstat(1, fd, stat) : -1;
        return result == 0 ? 0 : -Marshal.GetLastSystemError();
    }

    /// <summary>Which folder a path leads to: device and inode, links followed. Can wait on a share that does not answer.</summary>
    /// <param name="folder">The folder.</param>
    /// <returns>The identity, or null if the folder cannot be reached.</returns>
    internal static (ulong Device, ulong Inode)? Identity(string folder)
    {
        var path = Marshal.StringToCoTaskMemUTF8(folder + "/.");
        try
        {
            var stat = stackalloc ulong[18];
            return LStat((byte*)path, (byte*)stat) == 0 ? (stat[0], stat[1]) : null;
        }
        finally
        {
            Marshal.FreeCoTaskMem(path);
        }
    }

    /// <summary>The negated errno of the last libc call, for returning to FUSE.</summary>
    /// <returns>-errno.</returns>
    internal static int Errno() => -Marshal.GetLastPInvokeError();

    private static void ResolveStat()
    {
        if (_libc != IntPtr.Zero)
        {
            return;
        }

        lock (_loadLock)
        {
            if (_libc != IntPtr.Zero)
            {
                return;
            }

            var libc = NativeLibrary.Load("libc.so.6");
            _lstat = NativeLibrary.TryGetExport(libc, "lstat", out var f) ? (delegate* unmanaged<byte*, byte*, int>)f : null;
            _lxstat = NativeLibrary.TryGetExport(libc, "__lxstat", out f) ? (delegate* unmanaged<int, byte*, byte*, int>)f : null;
            _fstat = NativeLibrary.TryGetExport(libc, "fstat", out f) ? (delegate* unmanaged<int, byte*, int>)f : null;
            _fxstat = NativeLibrary.TryGetExport(libc, "__fxstat", out f) ? (delegate* unmanaged<int, int, byte*, int>)f : null;
            _libc = libc;
        }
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
    /// Runs the request loop with several worker threads, so one slow read (a seek in a compressed
    /// entry) never blocks every other request. With libfuse 3.12 and later the loop runs at most
    /// <paramref name="maxWorkers"/> workers and keeps one idle (<c>fuse_loop_mt_312</c> with a
    /// loop config); libfuse 3.2-3.11 cannot limit workers and uses its own default of 10
    /// (<c>fuse_loop_mt_31</c>). Falls back to the single-threaded loop if neither is there.
    /// </summary>
    /// <param name="fuse">The fuse handle.</param>
    /// <param name="maxWorkers">The most worker threads at once.</param>
    /// <returns>The loop's result.</returns>
    internal static int Loop(IntPtr fuse, int maxWorkers)
    {
        if (TryLoad(out _)
            && NativeLibrary.TryGetExport(_handle, "fuse_loop_mt_312", out var mt312)
            && NativeLibrary.TryGetExport(_handle, "fuse_loop_cfg_create", out var create)
            && NativeLibrary.TryGetExport(_handle, "fuse_loop_cfg_destroy", out var destroy)
            && NativeLibrary.TryGetExport(_handle, "fuse_loop_cfg_set_max_threads", out var setMax)
            && NativeLibrary.TryGetExport(_handle, "fuse_loop_cfg_set_idle_threads", out var setIdle))
        {
            var config = ((delegate* unmanaged<IntPtr>)create)();
            if (config != IntPtr.Zero)
            {
                try
                {
                    ((delegate* unmanaged<IntPtr, uint, void>)setMax)(config, (uint)maxWorkers);
                    ((delegate* unmanaged<IntPtr, uint, void>)setIdle)(config, 1);
                    return ((delegate* unmanaged<IntPtr, IntPtr, int>)mt312)(fuse, config);
                }
                finally
                {
                    ((delegate* unmanaged<IntPtr, void>)destroy)(config);
                }
            }
        }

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

    [LibraryImport(LibC, EntryPoint = "open", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    internal static partial int Open(string path, int flags, uint mode);

    [LibraryImport(LibC, EntryPoint = "close")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    internal static partial int Close(int fd);

    [LibraryImport(LibC, EntryPoint = "pread", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    internal static partial nint PRead(int fd, byte* buffer, nuint count, long offset);

    [LibraryImport(LibC, EntryPoint = "pwrite", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    internal static partial nint PWrite(int fd, byte* buffer, nuint count, long offset);

    [LibraryImport(LibC, EntryPoint = "ftruncate", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    internal static partial int FTruncate(int fd, long length);

    [LibraryImport(LibC, EntryPoint = "truncate", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    internal static partial int Truncate(string path, long length);

    [LibraryImport(LibC, EntryPoint = "fsync", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    internal static partial int FSync(int fd);

    [LibraryImport(LibC, EntryPoint = "fdatasync", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    internal static partial int FDataSync(int fd);

    [LibraryImport(LibC, EntryPoint = "unlink", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    internal static partial int Unlink(string path);

    [LibraryImport(LibC, EntryPoint = "rmdir", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    internal static partial int RmDir(string path);

    [LibraryImport(LibC, EntryPoint = "mkdir", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    internal static partial int MkDir(string path, uint mode);

    [LibraryImport(LibC, EntryPoint = "rename", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    internal static partial int Rename(string from, string to);

    [LibraryImport(LibC, EntryPoint = "chmod", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    internal static partial int ChMod(string path, uint mode);

    [LibraryImport(LibC, EntryPoint = "lchown", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    internal static partial int LChOwn(string path, uint owner, uint group);

    [LibraryImport(LibC, EntryPoint = "utimensat", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    internal static partial int UTimeNsAt(int dirFd, string path, IntPtr times, int flags);

    [LibraryImport(LibC, EntryPoint = "statvfs", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    internal static partial int StatVfs(string path, IntPtr buffer);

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
