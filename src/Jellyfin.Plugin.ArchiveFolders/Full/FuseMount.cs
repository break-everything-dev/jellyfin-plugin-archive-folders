using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using ArchiveFolders.Core.View;
using Jellyfin.Plugin.ArchiveFolders.Archives;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.ArchiveFolders.Full;

/// <summary>
/// One read-only FUSE view mounted over one library folder (ADR 0003). The callbacks only translate
/// between libfuse and <see cref="ArchiveView"/>, which holds all the logic and is tested without a
/// mount. Linux x86-64 only; never run in the build sandbox (no FUSE there).
/// </summary>
internal sealed unsafe class FuseMount : IDisposable
{
    private const int OPath = 0x200000;
    private const int ODirectory = 0x10000;
    private const int OAccMode = 3;
    private const int StatSize = 144;

    private readonly string _folder;
    private readonly Func<string, ArchiveView> _newView;
    private readonly ILogger _logger;
    private readonly Dictionary<string, (ViewHandle Handle, int Count)> _handles = new(StringComparer.Ordinal);
    private readonly Lock _lock = new();
    private ArchiveView? _view;
    private GCHandle _self;
    private IntPtr _fuse;
    private IntPtr _operations;
    private IntPtr[] _argv = [];
    private int _fd = -1;
    private Thread? _loop;

    /// <summary>Initializes a new instance of the <see cref="FuseMount"/> class.</summary>
    /// <param name="folder">The library folder to mount over.</param>
    /// <param name="newView">Creates the view of a real root path.</param>
    /// <param name="logger">Logger.</param>
    public FuseMount(string folder, Func<string, ArchiveView> newView, ILogger logger)
    {
        _folder = folder;
        _newView = newView;
        _logger = logger;
    }

    /// <summary>Gets the library folder.</summary>
    public string Folder => _folder;

    /// <summary>Mounts the view over the folder.</summary>
    /// <param name="error">What failed, if it did.</param>
    /// <returns>True when mounted.</returns>
    public bool TryMount(out string error)
    {
        // Keep a handle on the real folder: once the view sits on top, the real files are reached
        // through /proc/self/fd/<fd>, which still points below the mount.
        _fd = FuseNative.Open(_folder, OPath | ODirectory);
        if (_fd < 0)
        {
            error = $"cannot open {_folder} (errno {Marshal.GetLastPInvokeError()})";
            return false;
        }

        _view = _newView($"/proc/self/fd/{_fd}");
        _self = GCHandle.Alloc(this);
        _operations = Marshal.AllocHGlobal(FuseNative.OperationsCount * IntPtr.Size);
        new Span<byte>((void*)_operations, FuseNative.OperationsCount * IntPtr.Size).Clear();
        var ops = (IntPtr*)_operations;
        ops[(int)FuseNative.Op.GetAttr] = (IntPtr)(delegate* unmanaged<byte*, byte*, IntPtr, int>)&GetAttr;
        ops[(int)FuseNative.Op.Open] = (IntPtr)(delegate* unmanaged<byte*, IntPtr, int>)&OpenFile;
        ops[(int)FuseNative.Op.Read] = (IntPtr)(delegate* unmanaged<byte*, byte*, nuint, long, IntPtr, int>)&Read;
        ops[(int)FuseNative.Op.Release] = (IntPtr)(delegate* unmanaged<byte*, IntPtr, int>)&Release;
        ops[(int)FuseNative.Op.ReadDir] = (IntPtr)(delegate* unmanaged<byte*, IntPtr, IntPtr, long, IntPtr, int, int>)&ReadDir;

        string[] args = ["archivefolders", "-o", "ro,auto_unmount,default_permissions,fsname=archivefolders,subtype=archivefolders"];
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

        if (FuseNative.FuseMount(_fuse, _folder) != 0)
        {
            error = $"fusermount3 refused to mount over {_folder}; make it writable for the user Jellyfin runs as, then restart Jellyfin";
            Dispose();
            return false;
        }

        _loop = new Thread(() =>
        {
            var result = FuseNative.FuseLoop(_fuse);
            if (result != 0)
            {
                _logger.LogError("Archive Folders: the FUSE view over {Folder} stopped with error {Result}", _folder, result);
            }
        })
        { IsBackground = true, Name = "Archive Folders FUSE " + _folder };
        _loop.Start();
        error = string.Empty;
        return true;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_fuse != IntPtr.Zero)
        {
            FuseNative.FuseExit(_fuse);
            FuseNative.FuseUnmount(_fuse);
            _loop?.Join(TimeSpan.FromSeconds(10));
            FuseNative.FuseDestroy(_fuse);
            _fuse = IntPtr.Zero;
        }

        lock (_lock)
        {
            foreach (var (handle, _) in _handles.Values)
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
            return work(mount);
        }
        catch (ArgumentException)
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
        *(uint*)(buffer + 24) = entry.IsDirectory ? 0x41EDu : 0x8124u;                // st_mode: dir 0755 / file 0444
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
            lock (m._lock)
            {
                if (m._handles.TryGetValue(p, out var open))
                {
                    m._handles[p] = (open.Handle, open.Count + 1);
                    return 0;
                }

                var handle = m._view!.Open(p);
                if (handle is null)
                {
                    return m._view.Stat(p)?.IsDirectory == true ? -FuseNative.EISDIR : -FuseNative.ENOENT;
                }

                m._handles[p] = (handle, 1);
                return 0;
            }
        });
    }

    [UnmanagedCallersOnly]
    private static int Read(byte* path, byte* buffer, nuint size, long offset, IntPtr fileInfo)
    {
        var p = PathOf(path);
        return Guard(m =>
        {
            ViewHandle handle;
            lock (m._lock)
            {
                if (!m._handles.TryGetValue(p, out var open))
                {
                    return -FuseNative.EBADF;
                }

                handle = open.Handle;
            }

            return handle.Read(offset, new Span<byte>(buffer, (int)Math.Min(size, int.MaxValue)));
        });
    }

    [UnmanagedCallersOnly]
    private static int Release(byte* path, IntPtr fileInfo)
    {
        var p = PathOf(path);
        return Guard(m =>
        {
            lock (m._lock)
            {
                if (m._handles.TryGetValue(p, out var open))
                {
                    if (open.Count <= 1)
                    {
                        m._handles.Remove(p);
                        open.Handle.Dispose();
                    }
                    else
                    {
                        m._handles[p] = (open.Handle, open.Count - 1);
                    }
                }
            }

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
            foreach (var name in new[] { ".", ".." }.Concat(list.Select(e => e.Name)))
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
