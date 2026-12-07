using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using ArchiveFolders.Core.View;
using Jellyfin.Plugin.ArchiveFolders.Archives;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.ArchiveFolders.Full;

/// <summary>
/// One read-only FUSE view of one real folder (ADR 0003), mounted over the folder itself (in place)
/// or at a separate mount point. The callbacks only translate between libfuse and
/// <see cref="ArchiveView"/>, which holds all the logic and is tested without a mount.
/// Linux x86-64 only.
/// </summary>
internal sealed unsafe class FuseMount : IDisposable
{
    /// <summary>The filesystem type the views show in the mount table.</summary>
    internal const string FsType = "fuse.archivefolders";

    private const int OPath = 0x200000;
    private const int ODirectory = 0x10000;
    private const int OAccMode = 3;
    private const int StatSize = 144;

    private readonly Func<string, ArchiveView> _newView;
    private readonly ILogger _logger;
    private readonly Dictionary<ulong, ViewHandle> _handles = [];
    private readonly Lock _lock = new();
    private ulong _nextHandle;
    private ArchiveView? _view;
    private GCHandle _self;
    private IntPtr _fuse;
    private IntPtr _operations;
    private IntPtr[] _argv = [];
    private int _fd = -1;
    private Thread? _loop;
    private Process? _guard;
    private int _disposed;
    private volatile bool _loopEnded;

    /// <summary>Initializes a new instance of the <see cref="FuseMount"/> class.</summary>
    /// <param name="source">The real folder the view shows.</param>
    /// <param name="mountPoint">Where the view is mounted: the source itself (in place) or a separate folder.</param>
    /// <param name="newView">Creates the view of a real root path.</param>
    /// <param name="logger">Logger.</param>
    public FuseMount(string source, string mountPoint, Func<string, ArchiveView> newView, ILogger logger)
    {
        Source = source;
        MountPoint = mountPoint;
        _newView = newView;
        _logger = logger;
    }

    /// <summary>Gets the real folder.</summary>
    public string Source { get; }

    /// <summary>Gets the folder the view is mounted on.</summary>
    public string MountPoint { get; }

    /// <summary>Gets the real folder as the plugin reaches it under the mount (<c>/proc/self/fd/N</c>).</summary>
    public string? RealRoot => _fd >= 0 ? $"/proc/self/fd/{_fd}" : null;

    /// <summary>Gets a value indicating whether the view is up.</summary>
    public bool IsMounted => _fuse != IntPtr.Zero && Volatile.Read(ref _disposed) == 0 && !_loopEnded;

    /// <summary>Makes changed settings apply to what is listed next (see <see cref="ArchiveView.Invalidate"/>).</summary>
    public void Invalidate() => _view?.Invalidate();

    /// <summary>Checks whether the server's user may mount on a folder (fusermount3 requires write access).</summary>
    /// <param name="folder">The folder.</param>
    /// <returns>Null if it may, otherwise why not.</returns>
    public static string? MountRefusal(string folder)
    {
        if (FuseNative.Access(folder, FuseNative.WOk) != 0)
        {
            var errno = Marshal.GetLastPInvokeError();
            return errno == FuseNative.EROFS
                ? "the folder is on a read-only filesystem"
                : $"the user '{Environment.UserName}' has no write access to it";
        }

        return null;
    }

    /// <summary>Removes a view left over by a server that crashed (only views of this plugin).</summary>
    /// <param name="folder">The folder.</param>
    /// <param name="logger">Logger.</param>
    public static void RemoveStale(string folder, ILogger logger)
    {
        if (!MountTable.IsArchiveView(folder))
        {
            return;
        }

        logger.LogWarning("Archive Folders: removing a stale Full mode view over {Folder} (left by an earlier run)", folder);
        try
        {
            using var helper = Process.Start(new ProcessStartInfo("fusermount3", ["-u", "-z", folder]) { UseShellExecute = false, RedirectStandardError = true });
            helper?.WaitForExit(10_000);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            logger.LogWarning("Archive Folders: could not remove the stale view over {Folder}: {Error}", folder, ex.Message);
        }
    }

    /// <summary>Mounts the view.</summary>
    /// <param name="error">What failed, if it did.</param>
    /// <returns>True when mounted.</returns>
    public bool TryMount(out string error)
    {
        RemoveStale(MountPoint, _logger);

        // Keep a handle on the real folder: with the view on top of it, the real files are reached
        // through /proc/self/fd/<fd>, which still points below the mount.
        _fd = FuseNative.Open(Source, OPath | ODirectory);
        if (_fd < 0)
        {
            error = $"cannot open {Source} (errno {Marshal.GetLastPInvokeError()})";
            return false;
        }

        _view = _newView(RealRoot!);
        _self = GCHandle.Alloc(this);
        _operations = Marshal.AllocHGlobal(FuseNative.OperationsCount * IntPtr.Size);
        new Span<byte>((void*)_operations, FuseNative.OperationsCount * IntPtr.Size).Clear();
        var ops = (IntPtr*)_operations;
        ops[(int)FuseNative.Op.GetAttr] = (IntPtr)(delegate* unmanaged<byte*, byte*, IntPtr, int>)&GetAttr;
        ops[(int)FuseNative.Op.Open] = (IntPtr)(delegate* unmanaged<byte*, IntPtr, int>)&OpenFile;
        ops[(int)FuseNative.Op.Read] = (IntPtr)(delegate* unmanaged<byte*, byte*, nuint, long, IntPtr, int>)&Read;
        ops[(int)FuseNative.Op.Release] = (IntPtr)(delegate* unmanaged<byte*, IntPtr, int>)&Release;
        ops[(int)FuseNative.Op.ReadDir] = (IntPtr)(delegate* unmanaged<byte*, IntPtr, IntPtr, long, IntPtr, int, int>)&ReadDir;

        // auto_unmount: fusermount3 removes the view if the server dies. auto_cache: the kernel keeps
        // file pages between opens unless size or time changed (an archive replaced in place).
        string[] args = ["archivefolders", "-o", "ro,auto_unmount,auto_cache,default_permissions,fsname=archivefolders,subtype=archivefolders"];
        _argv = new IntPtr[args.Length + 1];
        for (var i = 0; i < args.Length; i++)
        {
            _argv[i] = Marshal.StringToCoTaskMemUTF8(args[i]);
        }

        var argv = Marshal.AllocHGlobal(IntPtr.Size * _argv.Length);
        Marshal.Copy(_argv, 0, argv, _argv.Length);
        var fuseArgs = new FuseNative.FuseArgs { Argc = args.Length, Argv = argv };
        _fuse = FuseNative.FuseNew(ref fuseArgs, _operations, (nuint)(FuseNative.OperationsCount * IntPtr.Size), GCHandle.ToIntPtr(_self));
        Marshal.FreeHGlobal(argv);
        if (_fuse == IntPtr.Zero)
        {
            error = "fuse_new failed";
            Dispose();
            return false;
        }

        if (FuseNative.FuseMount(_fuse, MountPoint) != 0)
        {
            error = $"fusermount3 refused to mount on {MountPoint}";
            FuseNative.FuseDestroy(_fuse);
            _fuse = IntPtr.Zero;
            Dispose();
            return false;
        }

        var fuse = _fuse;
        _loop = new Thread(() =>
        {
            var result = FuseNative.Loop(fuse);
            _loopEnded = true;
            if (Volatile.Read(ref _disposed) == 0)
            {
                _logger.LogError("Archive Folders: the Full mode view on {Folder} stopped (result {Result}); it is mounted again at the next check", MountPoint, result);
            }
        })
        { IsBackground = true, Name = "Archive Folders FUSE" };
        _loop.Start();
        _guard = StartCrashGuard(MountPoint, _logger);
        error = string.Empty;
        return true;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        try
        {
            _guard?.Kill();
        }
        catch (InvalidOperationException)
        {
            // Already gone.
        }

        _guard?.Dispose();
        _guard = null;

        if (_fuse != IntPtr.Zero)
        {
            // Unmounting (lazily, as fusermount3 -u -z does) ends the loop: its workers get ENODEV.
            FuseNative.FuseExit(_fuse);
            FuseNative.FuseUnmount(_fuse);
            if (_loop is not null && !_loop.Join(TimeSpan.FromSeconds(10)))
            {
                // A worker may still be inside a callback: keep everything it can reach alive.
                _logger.LogWarning("Archive Folders: the Full mode view on {Folder} did not stop within 10 s", MountPoint);
                return;
            }

            FuseNative.FuseDestroy(_fuse);
            _fuse = IntPtr.Zero;
        }

        lock (_lock)
        {
            foreach (var handle in _handles.Values)
            {
                handle.Dispose();
            }

            _handles.Clear();
        }

        _view?.Dispose();
        _view = null;
        foreach (var p in _argv)
        {
            Marshal.FreeCoTaskMem(p);
        }

        _argv = [];
        if (_operations != IntPtr.Zero)
        {
            Marshal.FreeHGlobal(_operations);
            _operations = IntPtr.Zero;
        }

        if (_self.IsAllocated)
        {
            _self.Free();
        }

        if (_fd >= 0)
        {
            _ = FuseNative.Close(_fd);
            _fd = -1;
        }
    }

    /// <summary>
    /// Starts the watchdog that removes the view if the server dies. fusermount3's own auto_unmount
    /// does not work for views without allow_other up to libfuse 3.15 (it tests the dead mount as
    /// root and gets EACCES instead of ENOTCONN; fixed upstream by check_ENOTCONN_as_owner), so a
    /// small shell child waits for the server's process to end and unmounts lazily, as the server's
    /// user. It is stopped when the view is removed normally.
    /// </summary>
    private static Process? StartCrashGuard(string mountPoint, ILogger logger)
    {
        const string Script = "p=$1; m=$2; while kill -0 \"$p\" 2>/dev/null; do sleep 2; done; fusermount3 -u -z -- \"$m\" 2>/dev/null";
        try
        {
            var start = new ProcessStartInfo("/bin/sh", ["-c", Script, "archivefolders-guard", Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture), mountPoint])
            {
                UseShellExecute = false,
                RedirectStandardInput = false,
                RedirectStandardOutput = false,
                RedirectStandardError = false,
            };
            return Process.Start(start);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            logger.LogWarning("Archive Folders: no crash guard for the view on {Folder} ({Error}); a stale view is removed at the next start", mountPoint, ex.Message);
            return null;
        }
    }

    private static FuseMount Current()
    {
        // struct fuse_context { struct fuse *fuse; uid_t uid; gid_t gid; pid_t pid; void *private_data; ... }
        var context = FuseNative.FuseGetContext();
        return (FuseMount)GCHandle.FromIntPtr(Marshal.ReadIntPtr(context, 24)).Target!;
    }

    private static string PathOf(byte* path) => Marshal.PtrToStringUTF8((IntPtr)path) ?? "/";

    private static int Guard(Func<FuseMount, int> work)
    {
        FuseMount? mount = null;
        try
        {
            mount = Current();
            if (mount._view is null)
            {
                return -FuseNative.EIO;
            }

            return work(mount);
        }
        catch (ArgumentException)
        {
            return -FuseNative.ENOENT;
        }
        catch (ObjectDisposedException)
        {
            return -FuseNative.EIO;
        }
        catch (Exception ex) when (ex is System.IO.FileNotFoundException or System.IO.DirectoryNotFoundException)
        {
            return -FuseNative.ENOENT;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            mount?._logger.LogWarning("Archive Folders: FUSE request failed ({Error})", LogSafety.Redact(ex));
            return -FuseNative.EIO;
        }
    }

    private static void FillStat(byte* buffer, ViewEntry entry)
    {
        new Span<byte>(buffer, StatSize).Clear();
        var context = FuseNative.FuseGetContext();
        *(ulong*)(buffer + 16) = entry.IsDirectory ? 2UL : 1UL;                       // st_nlink
        *(uint*)(buffer + 24) = entry.IsDirectory ? 0x416Du : 0x8124u;                // st_mode: dir 0555 / file 0444
        *(uint*)(buffer + 28) = (uint)Marshal.ReadInt32(context, 8);                  // st_uid
        *(uint*)(buffer + 32) = (uint)Marshal.ReadInt32(context, 12);                 // st_gid
        *(long*)(buffer + 48) = entry.Length;                                         // st_size
        *(long*)(buffer + 56) = 4096;                                                 // st_blksize
        *(long*)(buffer + 64) = (entry.Length + 511) / 512;                           // st_blocks
        var seconds = new DateTimeOffset(DateTime.SpecifyKind(entry.Modified, DateTimeKind.Utc)).ToUnixTimeSeconds();
        *(long*)(buffer + 72) = seconds;                                              // st_atime
        *(long*)(buffer + 88) = seconds;                                              // st_mtime
        *(long*)(buffer + 104) = seconds;                                             // st_ctime
    }

    [UnmanagedCallersOnly]
    private static int GetAttr(byte* path, byte* stat, IntPtr fileInfo)
    {
        var p = PathOf(path);
        return Guard(m =>
        {
            var entry = m._view!.Stat(p);
            if (entry is null)
            {
                return -FuseNative.ENOENT;
            }

            FillStat(stat, entry);
            return 0;
        });
    }

    [UnmanagedCallersOnly]
    private static int OpenFile(byte* path, IntPtr fileInfo)
    {
        var p = PathOf(path);
        var flags = Marshal.ReadInt32(fileInfo);
        if ((flags & OAccMode) != 0)
        {
            return -FuseNative.EROFS;
        }

        return Guard(m =>
        {
            var handle = m._view!.Open(p);
            if (handle is null)
            {
                return m._view.Stat(p)?.IsDirectory == true ? -FuseNative.EISDIR : -FuseNative.ENOENT;
            }

            lock (m._lock)
            {
                var id = ++m._nextHandle;
                m._handles[id] = handle;
                Marshal.WriteInt64(fileInfo, FuseNative.FileHandleOffset, (long)id);
            }

            return 0;
        });
    }

    [UnmanagedCallersOnly]
    private static int Read(byte* path, byte* buffer, nuint size, long offset, IntPtr fileInfo)
    {
        var id = (ulong)Marshal.ReadInt64(fileInfo, FuseNative.FileHandleOffset);
        return Guard(m =>
        {
            ViewHandle? handle;
            lock (m._lock)
            {
                if (!m._handles.TryGetValue(id, out handle))
                {
                    return -FuseNative.EBADF;
                }
            }

            return handle.Read(offset, new Span<byte>(buffer, (int)Math.Min(size, int.MaxValue)));
        });
    }

    [UnmanagedCallersOnly]
    private static int Release(byte* path, IntPtr fileInfo)
    {
        var id = (ulong)Marshal.ReadInt64(fileInfo, FuseNative.FileHandleOffset);
        return Guard(m =>
        {
            ViewHandle? handle;
            lock (m._lock)
            {
                if (!m._handles.Remove(id, out handle))
                {
                    return 0;
                }
            }

            handle.Dispose();
            return 0;
        });
    }

    [UnmanagedCallersOnly]
    private static int ReadDir(byte* path, IntPtr buffer, IntPtr filler, long offset, IntPtr fileInfo, int flags)
    {
        var p = PathOf(path);
        return Guard(m =>
        {
            var list = m._view!.List(p);
            if (list is null)
            {
                return m._view.Stat(p) is null ? -FuseNative.ENOENT : -FuseNative.ENOTDIR;
            }

            var fill = (delegate* unmanaged<IntPtr, IntPtr, IntPtr, long, int, int>)filler;
            foreach (var name in (IEnumerable<string>)[".", "..", .. System.Linq.Enumerable.Select(list, e => e.Name)])
            {
                var native = Marshal.StringToCoTaskMemUTF8(name);
                try
                {
                    if (fill(buffer, native, IntPtr.Zero, 0, 0) != 0)
                    {
                        break;
                    }
                }
                finally
                {
                    Marshal.FreeCoTaskMem(native);
                }
            }

            return 0;
        });
    }
}
