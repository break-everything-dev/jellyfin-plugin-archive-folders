using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using ArchiveFolders.Core.Net;
using ArchiveFolders.Core.View;
using Jellyfin.Plugin.ArchiveFolders.Archives;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.ArchiveFolders.Full;

/// <summary>
/// One FUSE view of one real folder (ADR 0003, 0004), mounted at its own path (default) or over
/// the folder itself (in place, opt-in). Ordinary files and folders pass through for reading and
/// writing with their real attributes; archives, their pieces and everything inside them are
/// read-only. Symbolic links are shown as links that lead back into the view (ADR 0005). Which is
/// which is decided by <see cref="ArchiveView"/>, which is tested without a mount; the callbacks only
/// translate. Linux x86-64 only.
/// </summary>
internal sealed unsafe class FuseMount : IDisposable
{
    /// <summary>The filesystem type the views show in the mount table.</summary>
    internal const string FsType = "fuse.archivefolders";

    private const int OPath = 0x200000;
    private const int ODirectory = 0x10000;
    private const int OAccMode = 3;
    private const int OTrunc = 0x200;
    private const int OAppend = 0x400;
    private const int OCreat = 0x40;
    private const int StatSize = 144;

    /// <summary>
    /// The most FUSE worker threads one view runs at once (round 5 item 6 and its correction),
    /// where the installed libfuse can limit them (3.12 and later; older ones keep their default of
    /// 10). Twice the cores and at least 16: a scan probes about one film per core, and a seek in a
    /// compressed archive can hold a worker for seconds, so the others must still find one free.
    /// Only one idle worker is kept, so a view at rest costs two threads.
    /// </summary>
    internal static readonly int MaxWorkers = Math.Max(16, Environment.ProcessorCount * 2);

    private static readonly int ServerProcess = Environment.ProcessId;

    private readonly Func<string, ArchiveView> _newView;
    private readonly ILogger _logger;
    private readonly Dictionary<ulong, object> _handles = [];
    private readonly Lock _lock = new();
    private ulong _nextHandle;
    private ArchiveView? _view;
    private GCHandle _self;
    private IntPtr _fuse;
    private IntPtr _operations;
    private IntPtr[] _argv = [];
    private int _fd = -1;
    private Thread? _loop;
    private int _disposed;
    private long _refusals;
    private long _lastRefusalLog = -120_000;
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

    /// <summary>Gets how many requests from other processes the view has refused (R7.3).</summary>
    public long Refusals => Interlocked.Read(ref _refusals);

    /// <summary>Gets a value indicating whether the view is up.</summary>
    public bool IsMounted => _fuse != IntPtr.Zero && Volatile.Read(ref _disposed) == 0 && !_loopEnded;

    /// <summary>
    /// Which folder now stands at the source's path, if it is not the one the view shows: a drive or
    /// share was mounted there after the view came up, or came back. Null while it is the same one, or
    /// cannot be reached. Can wait on a share that does not answer.
    /// </summary>
    /// <returns>The other folder's identity, or null.</returns>
    public (ulong Device, ulong Inode)? OtherSource()
        => FuseNative.Identity(Source) is { } now && RealRoot is { } root && FuseNative.Identity(root) is { } shown && shown != now ? now : null;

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
        _view.MapLinks(Source, MountPoint);
        _self = GCHandle.Alloc(this);
        _operations = Marshal.AllocHGlobal(FuseNative.OperationsCount * IntPtr.Size);
        new Span<byte>((void*)_operations, FuseNative.OperationsCount * IntPtr.Size).Clear();
        var ops = (IntPtr*)_operations;
        ops[(int)FuseNative.Op.GetAttr] = (IntPtr)(delegate* unmanaged<byte*, byte*, IntPtr, int>)&GetAttr;
        ops[(int)FuseNative.Op.ReadLink] = (IntPtr)(delegate* unmanaged<byte*, byte*, nuint, int>)&ReadLink;
        ops[(int)FuseNative.Op.Open] = (IntPtr)(delegate* unmanaged<byte*, IntPtr, int>)&OpenFile;
        ops[(int)FuseNative.Op.Create] = (IntPtr)(delegate* unmanaged<byte*, uint, IntPtr, int>)&Create;
        ops[(int)FuseNative.Op.Read] = (IntPtr)(delegate* unmanaged<byte*, byte*, nuint, long, IntPtr, int>)&Read;
        ops[(int)FuseNative.Op.Write] = (IntPtr)(delegate* unmanaged<byte*, byte*, nuint, long, IntPtr, int>)&Write;
        ops[(int)FuseNative.Op.Flush] = (IntPtr)(delegate* unmanaged<byte*, IntPtr, int>)&Flush;
        ops[(int)FuseNative.Op.FSync] = (IntPtr)(delegate* unmanaged<byte*, int, IntPtr, int>)&FSync;
        ops[(int)FuseNative.Op.Release] = (IntPtr)(delegate* unmanaged<byte*, IntPtr, int>)&Release;
        ops[(int)FuseNative.Op.ReadDir] = (IntPtr)(delegate* unmanaged<byte*, IntPtr, IntPtr, long, IntPtr, int, int>)&ReadDir;
        ops[(int)FuseNative.Op.Truncate] = (IntPtr)(delegate* unmanaged<byte*, long, IntPtr, int>)&Truncate;
        ops[(int)FuseNative.Op.Unlink] = (IntPtr)(delegate* unmanaged<byte*, int>)&Unlink;
        ops[(int)FuseNative.Op.RmDir] = (IntPtr)(delegate* unmanaged<byte*, int>)&RmDir;
        ops[(int)FuseNative.Op.MkDir] = (IntPtr)(delegate* unmanaged<byte*, uint, int>)&MkDir;
        ops[(int)FuseNative.Op.Rename] = (IntPtr)(delegate* unmanaged<byte*, byte*, uint, int>)&Rename;
        ops[(int)FuseNative.Op.ChMod] = (IntPtr)(delegate* unmanaged<byte*, uint, IntPtr, int>)&ChMod;
        ops[(int)FuseNative.Op.ChOwn] = (IntPtr)(delegate* unmanaged<byte*, uint, uint, IntPtr, int>)&ChOwn;
        ops[(int)FuseNative.Op.UTimeNs] = (IntPtr)(delegate* unmanaged<byte*, IntPtr, IntPtr, int>)&UTimeNs;
        ops[(int)FuseNative.Op.StatFs] = (IntPtr)(delegate* unmanaged<byte*, IntPtr, int>)&StatFs;

        // auto_cache: the kernel keeps file pages between opens unless size or time changed (a file
        // replaced in the real folder). No auto_unmount: it does not work for these mounts on fuse3
        // up to 3.15 and keeps one fusermount3 process per view; one crash guard serves all views
        // (CrashGuard). default_permissions: the kernel checks modes as for the real folder.
        string[] args = ["archivefolders", "-o", "auto_cache,default_permissions,fsname=archivefolders,subtype=archivefolders"];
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
            var result = FuseNative.Loop(fuse, MaxWorkers);
            _loopEnded = true;
            if (Volatile.Read(ref _disposed) == 0)
            {
                _logger.LogError("Archive Folders: the Full mode view on {Folder} stopped (result {Result}); it is mounted again at the next check", MountPoint, result);
            }
        })
        { IsBackground = true, Name = "Archive Folders FUSE" };
        _loop.Start();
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
                CloseHandle(handle);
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

    private static void CloseHandle(object handle)
    {
        if (handle is ViewHandle view)
        {
            view.Dispose();
        }
        else if (handle is RealFile file)
        {
            _ = FuseNative.Close(file.Fd);
        }
    }

    /// <summary>
    /// R7.3, a view is for the server only (ADR 0006). Called only from open, create and the
    /// path-based changes, never from the shared <see cref="Guard"/>: changes are accepted only from
    /// a thread of the server process, opens for reading also from any process descended from it
    /// (ffmpeg, ffprobe, a wrapper). Looking (lookup, getattr, readdir, readlink, statfs) and
    /// everything on an open handle (read, write, flush, fsync, release, truncate and getattr on a
    /// handle) are never checked: FUSE reports no caller, or a different one, for several of them
    /// (docs/review5/item3-fuse-caller.txt). A caller reported as 0 (a pid namespace the server
    /// cannot see) or whose ancestry cannot be read is refused with EACCES.
    /// </summary>
    private static int Admit(FuseMount m, bool change)
    {
        // struct fuse_context: pid at offset 16, the calling thread's id.
        var pid = Marshal.ReadInt32(FuseNative.FuseGetContext(), 16);
        var relation = ProcessTree.RelationTo(pid, ServerProcess);
        if (relation == ProcessRelation.Server || (!change && relation == ProcessRelation.Descendant))
        {
            return 0;
        }

        Interlocked.Increment(ref m._refusals);
        var now = Environment.TickCount64;
        var last = Interlocked.Read(ref m._lastRefusalLog);
        if (now - last > 60_000 && Interlocked.CompareExchange(ref m._lastRefusalLog, now, last) == last)
        {
            m._logger.LogWarning(
                "Archive Folders: refused {Kind} on the Full mode view {View} from process {Pid} ({Name}): a view is reachable only by the server and, for reading, the programs it starts (logged once a minute)",
                change ? "a change" : "access",
                m.MountPoint,
                pid,
                ProcessName(pid));
        }

        return -FuseNative.EACCES;
    }

    private static string ProcessName(int pid)
    {
        try
        {
            return System.IO.File.ReadAllText($"/proc/{pid}/comm").Trim();
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            return "unknown";
        }
    }

    /// <summary>
    /// Whether an open asks for a change (R7.3): write access, O_TRUNC (which truncates even with
    /// O_RDONLY on Linux), O_APPEND or O_CREAT.
    /// </summary>
    private static bool IsChange(int flags) => (flags & OAccMode) != 0 || (flags & (OTrunc | OAppend | OCreat)) != 0;

    private static int Refusal(WriteTarget target) => target.Refusal switch
    {
        WriteRefusal.None => 0,
        WriteRefusal.ArchiveOwned => -FuseNative.EROFS,
        WriteRefusal.NoParent => -FuseNative.ENOENT,
        WriteRefusal.ParentNotDirectory => -FuseNative.ENOTDIR,
        _ => -FuseNative.EACCES,
    };

    /// <summary>The target of a change to an existing ordinary entry, or the error to return.</summary>
    private static int Existing(FuseMount m, string path, out WriteTarget target)
    {
        target = m._view!.ForWrite(path);
        var refused = Refusal(target);
        if (refused != 0)
        {
            return refused;
        }

        return target.Exists ? 0 : -FuseNative.ENOENT;
    }

    private static bool TryHandle(FuseMount m, IntPtr fileInfo, out object? handle)
    {
        handle = null;
        if (fileInfo == IntPtr.Zero)
        {
            return false;
        }

        var id = (ulong)Marshal.ReadInt64(fileInfo, FuseNative.FileHandleOffset);
        lock (m._lock)
        {
            return id != 0 && m._handles.TryGetValue(id, out handle);
        }
    }

    private static void Store(FuseMount m, IntPtr fileInfo, object handle)
    {
        lock (m._lock)
        {
            var id = ++m._nextHandle;
            m._handles[id] = handle;
            Marshal.WriteInt64(fileInfo, FuseNative.FileHandleOffset, (long)id);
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
            if (TryHandle(m, fileInfo, out var open) && open is RealFile file)
            {
                return FuseNative.FStat(file.Fd, stat);
            }

            // Ordinary files and folders: the real attributes (owner, mode, times, links).
            var real = m._view!.RealPathOf(p);
            if (real is not null)
            {
                var native = Marshal.StringToCoTaskMemUTF8(real);
                try
                {
                    return FuseNative.LStat((byte*)native, stat);
                }
                finally
                {
                    Marshal.FreeCoTaskMem(native);
                }
            }

            var entry = m._view.Stat(p);
            if (entry is null)
            {
                return -FuseNative.ENOENT;
            }

            FillStat(stat, entry);
            return 0;
        });
    }

    [UnmanagedCallersOnly]
    private static int ReadLink(byte* path, byte* buffer, nuint size)
    {
        var p = PathOf(path);
        return Guard(m =>
        {
            // Links are shown as links whose targets lead back into the view (ADR 0005).
            var target = m._view!.ReadLink(p);
            if (target is null)
            {
                return -FuseNative.EINVAL;
            }

            if (size == 0)
            {
                return -FuseNative.EINVAL;
            }

            var bytes = System.Text.Encoding.UTF8.GetBytes(target);
            var n = (int)Math.Min((ulong)bytes.Length, size - 1);
            bytes.AsSpan(0, n).CopyTo(new Span<byte>(buffer, n));
            buffer[n] = 0;
            return 0;
        });
    }

    [UnmanagedCallersOnly]
    private static int OpenFile(byte* path, IntPtr fileInfo)
    {
        var p = PathOf(path);
        var flags = Marshal.ReadInt32(fileInfo);
        return Guard(m =>
        {
            var change = IsChange(flags);
            var denied = Admit(m, change);
            if (denied != 0)
            {
                return denied;
            }

            if (change)
            {
                // A change: only an ordinary file may be opened for it. Archive-owned files that are
                // listed as files (an archive ignored for a name collision, recovery and checksum
                // files) are refused here as for every other change (R2).
                var refused = Existing(m, p, out var target);
                if (refused != 0)
                {
                    return refused;
                }

                if (target.IsDirectory)
                {
                    return -FuseNative.EISDIR;
                }

                var writable = FuseNative.Open(target.RealPath!, flags | FuseNative.ONoFollow, 0);
                if (writable < 0)
                {
                    return FuseNative.Errno();
                }

                Store(m, fileInfo, new RealFile(writable, p));
                return 0;
            }

            var real = m._view!.RealPathOf(p);
            if (real is not null)
            {
                // Ordinary file, read only: opened as asked, never through a link.
                var fd = FuseNative.Open(real, flags | FuseNative.ONoFollow, 0);
                if (fd < 0)
                {
                    return FuseNative.Errno();
                }

                Store(m, fileInfo, new RealFile(fd, p));
                return 0;
            }

            var handle = m._view.Open(p);
            if (handle is null)
            {
                return m._view.Stat(p)?.IsDirectory == true ? -FuseNative.EISDIR : -FuseNative.ENOENT;
            }

            Store(m, fileInfo, handle);
            return 0;
        });
    }

    [UnmanagedCallersOnly]
    private static int Create(byte* path, uint mode, IntPtr fileInfo)
    {
        var p = PathOf(path);
        var flags = Marshal.ReadInt32(fileInfo);
        return Guard(m =>
        {
            var denied = Admit(m, change: true);
            if (denied != 0)
            {
                return denied;
            }

            var target = m._view!.ForWrite(p);
            var refused = Refusal(target);
            if (refused != 0)
            {
                return refused;
            }

            if (target.IsDirectory)
            {
                return -FuseNative.EISDIR;
            }

            var fd = FuseNative.Open(target.RealPath!, flags | FuseNative.OCreat | FuseNative.ONoFollow, mode);
            if (fd < 0)
            {
                return FuseNative.Errno();
            }

            Store(m, fileInfo, new RealFile(fd, p));
            return 0;
        });
    }

    [UnmanagedCallersOnly]
    private static int Read(byte* path, byte* buffer, nuint size, long offset, IntPtr fileInfo)
    {
        return Guard(m =>
        {
            if (!TryHandle(m, fileInfo, out var handle))
            {
                return -FuseNative.EBADF;
            }

            if (handle is RealFile file)
            {
                var read = FuseNative.PRead(file.Fd, buffer, size, offset);
                return read < 0 ? FuseNative.Errno() : (int)read;
            }

            return ((ViewHandle)handle!).Read(offset, new Span<byte>(buffer, (int)Math.Min(size, int.MaxValue)));
        });
    }

    [UnmanagedCallersOnly]
    private static int Write(byte* path, byte* buffer, nuint size, long offset, IntPtr fileInfo)
    {
        return Guard(m =>
        {
            if (!TryHandle(m, fileInfo, out var handle))
            {
                return -FuseNative.EBADF;
            }

            if (handle is not RealFile file)
            {
                return -FuseNative.EROFS;
            }

            var written = FuseNative.PWrite(file.Fd, buffer, size, offset);
            return written < 0 ? FuseNative.Errno() : (int)written;
        });
    }

    [UnmanagedCallersOnly]
    private static int Flush(byte* path, IntPtr fileInfo) => 0;

    [UnmanagedCallersOnly]
    private static int FSync(byte* path, int dataOnly, IntPtr fileInfo)
    {
        return Guard(m =>
        {
            if (!TryHandle(m, fileInfo, out var handle) || handle is not RealFile file)
            {
                return 0;
            }

            return (dataOnly != 0 ? FuseNative.FDataSync(file.Fd) : FuseNative.FSync(file.Fd)) == 0 ? 0 : FuseNative.Errno();
        });
    }

    [UnmanagedCallersOnly]
    private static int Release(byte* path, IntPtr fileInfo)
    {
        var id = (ulong)Marshal.ReadInt64(fileInfo, FuseNative.FileHandleOffset);
        return Guard(m =>
        {
            object? handle;
            lock (m._lock)
            {
                if (!m._handles.Remove(id, out handle))
                {
                    return 0;
                }
            }

            CloseHandle(handle);
            return 0;
        });
    }

    [UnmanagedCallersOnly]
    private static int Truncate(byte* path, long length, IntPtr fileInfo)
    {
        var p = PathOf(path);
        return Guard(m =>
        {
            if (TryHandle(m, fileInfo, out var handle))
            {
                // A handle is never checked for its caller again (R7.3 point 4), but truncating
                // one is a change: an archive-owned file stays as it is however it was opened.
                if (handle is not RealFile file || m._view!.ForWrite(file.ViewPath).Refusal == WriteRefusal.ArchiveOwned)
                {
                    return -FuseNative.EROFS;
                }

                return FuseNative.FTruncate(file.Fd, length) == 0 ? 0 : FuseNative.Errno();
            }

            var denied = Admit(m, change: true);
            if (denied != 0)
            {
                return denied;
            }

            var refused = Existing(m, p, out var target);
            if (refused != 0)
            {
                return refused;
            }

            return target.IsDirectory ? -FuseNative.EISDIR : FuseNative.Truncate(target.RealPath!, length) == 0 ? 0 : FuseNative.Errno();
        });
    }

    [UnmanagedCallersOnly]
    private static int Unlink(byte* path)
    {
        var p = PathOf(path);
        return Guard(m =>
        {
            var denied = Admit(m, change: true);
            if (denied != 0)
            {
                return denied;
            }

            var refused = Existing(m, p, out var target);
            if (refused != 0)
            {
                return refused;
            }

            return target.IsDirectory ? -FuseNative.EISDIR : FuseNative.Unlink(target.RealPath!) == 0 ? 0 : FuseNative.Errno();
        });
    }

    [UnmanagedCallersOnly]
    private static int RmDir(byte* path)
    {
        var p = PathOf(path);
        return Guard(m =>
        {
            var denied = Admit(m, change: true);
            if (denied != 0)
            {
                return denied;
            }

            var refused = Existing(m, p, out var target);
            if (refused != 0)
            {
                return refused;
            }

            // A folder that looks empty in the view may still hold a hidden archive: rmdir on the
            // real folder then fails with ENOTEMPTY, and the archive stays.
            return !target.IsDirectory ? -FuseNative.ENOTDIR : FuseNative.RmDir(target.RealPath!) == 0 ? 0 : FuseNative.Errno();
        });
    }

    [UnmanagedCallersOnly]
    private static int MkDir(byte* path, uint mode)
    {
        var p = PathOf(path);
        return Guard(m =>
        {
            var denied = Admit(m, change: true);
            if (denied != 0)
            {
                return denied;
            }

            var target = m._view!.ForWrite(p);
            var refused = Refusal(target);
            if (refused != 0)
            {
                return refused;
            }

            return target.Exists ? -FuseNative.EEXIST : FuseNative.MkDir(target.RealPath!, mode) == 0 ? 0 : FuseNative.Errno();
        });
    }

    [UnmanagedCallersOnly]
    private static int Rename(byte* from, byte* to, uint flags)
    {
        var f = PathOf(from);
        var t = PathOf(to);
        return Guard(m =>
        {
            var denied = Admit(m, change: true);
            if (denied != 0)
            {
                return denied;
            }

            var refused = Existing(m, f, out var source);
            if (refused != 0)
            {
                return refused;
            }

            // Moving a folder would move any archive inside it (R2.1).
            if (source.IsDirectory && m._view!.HoldsArchives(source.RealPath!))
            {
                return -FuseNative.EROFS;
            }

            var target = m._view!.ForWrite(t);
            refused = Refusal(target);
            if (refused != 0)
            {
                return refused;
            }

            if (flags == FuseNative.RenameNoReplace)
            {
                if (target.Exists)
                {
                    return -FuseNative.EEXIST;
                }
            }
            else if (flags != 0)
            {
                return -FuseNative.EINVAL;
            }

            if (target.Exists && target.IsDirectory && m._view.HoldsArchives(target.RealPath!))
            {
                return -FuseNative.EROFS;
            }

            return FuseNative.Rename(source.RealPath!, target.RealPath!) == 0 ? 0 : FuseNative.Errno();
        });
    }

    [UnmanagedCallersOnly]
    private static int ChMod(byte* path, uint mode, IntPtr fileInfo)
    {
        var p = PathOf(path);
        return Guard(m =>
        {
            var denied = Admit(m, change: true);
            if (denied != 0)
            {
                return denied;
            }

            var refused = Existing(m, p, out var target);
            return refused != 0 ? refused : FuseNative.ChMod(target.RealPath!, mode) == 0 ? 0 : FuseNative.Errno();
        });
    }

    [UnmanagedCallersOnly]
    private static int ChOwn(byte* path, uint owner, uint group, IntPtr fileInfo)
    {
        var p = PathOf(path);
        return Guard(m =>
        {
            var denied = Admit(m, change: true);
            if (denied != 0)
            {
                return denied;
            }

            var refused = Existing(m, p, out var target);
            return refused != 0 ? refused : FuseNative.LChOwn(target.RealPath!, owner, group) == 0 ? 0 : FuseNative.Errno();
        });
    }

    [UnmanagedCallersOnly]
    private static int UTimeNs(byte* path, IntPtr times, IntPtr fileInfo)
    {
        var p = PathOf(path);
        return Guard(m =>
        {
            var denied = Admit(m, change: true);
            if (denied != 0)
            {
                return denied;
            }

            var refused = Existing(m, p, out var target);
            return refused != 0 ? refused : FuseNative.UTimeNsAt(FuseNative.AtFdCwd, target.RealPath!, times, FuseNative.AtSymlinkNoFollow) == 0 ? 0 : FuseNative.Errno();
        });
    }

    [UnmanagedCallersOnly]
    private static int StatFs(byte* path, IntPtr buffer)
    {
        // The real folder's filesystem: free space and limits are the ones writes really meet.
        return Guard(m => FuseNative.StatVfs(m.RealRoot!, buffer) == 0 ? 0 : FuseNative.Errno());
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

    /// <summary>An open real file: its descriptor and the view path it was opened by.</summary>
    private sealed record RealFile(int Fd, string ViewPath);
}
