using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using ArchiveFolders.Core.Compression;
using ArchiveFolders.Core.Formats;
using ArchiveFolders.Core.Mapping;
using ArchiveFolders.Core.View;
using Jellyfin.Plugin.ArchiveFolders.Full;
using Microsoft.Extensions.Logging.Abstractions;

namespace Jellyfin.Plugin.ArchiveFolders.Tests;

/// <summary>
/// A real folder X and a Full mode view of it mounted at V by the plugin's own <see cref="FuseMount"/>,
/// in this test process (which is therefore "the server" for the view). Needs Linux x86-64 and fuse3:
/// without them the tests fail, they are not skipped.
/// </summary>
internal sealed partial class MountedView : IDisposable
{
    private readonly FuseMount _mount;

    public MountedView(Action<string>? fill = null)
    {
        var top = Path.Combine(Path.GetTempPath(), "af-mount-" + Guid.NewGuid().ToString("N"));
        Top = top;
        Real = Path.Combine(top, "X");
        View = Path.Combine(top, "V");
        Directory.CreateDirectory(Real);
        Directory.CreateDirectory(View);
        fill?.Invoke(Real);
        _mount = new FuseMount(Real, View, root => new ArchiveView(root, warn => new ArchiveFileSystem(new FormatRegistry(), new ArchiveContext(new MemoryBudget(64L * 1024 * 1024)), new ArchiveOptions(), warn)), NullLogger.Instance);
        if (!_mount.TryMount(out var error))
        {
            throw new InvalidOperationException("Could not mount a view for the test: " + error);
        }
    }

    public string Top { get; }

    /// <summary>Gets the real folder X.</summary>
    public string Real { get; }

    /// <summary>Gets the view V.</summary>
    public string View { get; }

    public FuseMount Mount => _mount;

    public string R(string relative) => Path.Combine(Real, relative);

    public string V(string relative) => Path.Combine(View, relative);

    public static void MakeZip(string path, string entry, int size = 4096)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        using var s = zip.CreateEntry(entry, CompressionLevel.NoCompression).Open();
        var data = new byte[size];
        new Random(1).NextBytes(data);
        s.Write(data);
    }

    /// <summary>Calls open(2) directly, so the exact flags reach the view.</summary>
    /// <returns>The file descriptor, or minus errno.</returns>
    public static int OpenRaw(string path, int flags)
    {
        var fd = Open(path, flags, 0x1A4);
        return fd >= 0 ? fd : -Marshal.GetLastPInvokeError();
    }

    public static int FTruncateRaw(int fd, long length) => FTruncate(fd, length) == 0 ? 0 : -Marshal.GetLastPInvokeError();

    public static int CloseRaw(int fd) => Close(fd);

    /// <summary>Runs a shell command and returns its exit code and output.</summary>
    public static (int Code, string Output) Shell(string command)
    {
        using var p = Process.Start(new ProcessStartInfo("/bin/sh", ["-c", command]) { RedirectStandardOutput = true, RedirectStandardError = true })!;
        var output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, output);
    }

    public void Dispose()
    {
        _mount.Dispose();
        try
        {
            Directory.Delete(Top, true);
        }
        catch (IOException)
        {
            // A lazily unmounted view may still be busy for a moment; the temp folder is cleaned later.
        }
    }

    [LibraryImport("libc", EntryPoint = "open", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int Open(string path, int flags, uint mode);

    [LibraryImport("libc", EntryPoint = "ftruncate", SetLastError = true)]
    private static partial int FTruncate(int fd, long length);

    [LibraryImport("libc", EntryPoint = "close")]
    private static partial int Close(int fd);
}
