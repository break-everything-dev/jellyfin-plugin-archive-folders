using System;
using System.IO;
using System.Threading;
using Xunit;

namespace Jellyfin.Plugin.ArchiveFolders.Tests;

/// <summary>
/// Kickoff 5 finding 3 (R7.3 as the owner restated it, ADR 0006): a view is the server's own.
/// Changes come only from the server process, opens for reading only from it and its descendants;
/// looking (lookup, getattr, readdir) is not restricted. Here the test
/// process plays the server; a process started with <c>setsid -f</c> is detached (its parent exits,
/// so it is no longer below this process) and plays any other program of the same user, such as a
/// backup tool or a recursive delete.
/// </summary>
public sealed class ServerOnlyTests : IDisposable
{
    private readonly MountedView _v = new(real =>
    {
        File.WriteAllText(Path.Combine(real, "film.mkv"), "media");
        Directory.CreateDirectory(Path.Combine(real, "Folder"));
        File.WriteAllText(Path.Combine(real, "Folder", "a.nfo"), "nfo");
        MountedView.MakeZip(Path.Combine(real, "Packed (2001).zip"), "Packed (2001).mkv");
    });

    public void Dispose() => _v.Dispose();

    [Fact]
    public void AnotherProcess_CanLook_ButCannotOpenOrChangeAnything()
    {
        // R7.3: 1 (changes only from the server), 2 (opens only from it and its descendants),
        // 3 (looking is not restricted). T22 (b) does the same against a running server.
        var v = _v.View;
        var (code, output) = Detached(
            $"ls '{v}' >/dev/null 2>&1; echo ls=$?;"
            + $"stat '{v}/film.mkv' >/dev/null 2>&1; echo stat=$?;"
            + $"cat '{v}/film.mkv' >/dev/null 2>&1; echo cat=$?;"
            + $"cat '{v}/Packed (2001)/Packed (2001).mkv' >/dev/null 2>&1; echo inner=$?;"
            + $"echo x >> '{v}/Folder/a.nfo' 2>/dev/null; echo append=$?;"
            + $"truncate -s 0 '{v}/film.mkv' 2>/dev/null; echo truncate=$?;"
            + $"touch '{v}/film.mkv' 2>/dev/null; echo touch=$?;"
            + $"chmod 600 '{v}/film.mkv' 2>/dev/null; echo chmod=$?;"
            + $"mkdir '{v}/NewDir' 2>/dev/null; echo mkdir=$?;"
            + $"echo x > '{v}/new.txt' 2>/dev/null; echo create=$?;"
            + $"mv '{v}/film.mkv' '{v}/moved.mkv' 2>/dev/null; echo mv=$?;"
            + $"rm -f '{v}/film.mkv' 2>/dev/null; echo rm=$?;"
            + $"rm -rf '{v}/Folder' 2>/dev/null; echo rmrf=$?;"
            + $"cp -r '{v}' '{_v.Top}/backup' 2>/dev/null; echo cp=$?");
        Assert.Equal(0, code);
        Assert.Contains("ls=0", output, StringComparison.Ordinal);
        Assert.Contains("stat=0", output, StringComparison.Ordinal);
        foreach (var op in new[] { "cat", "inner", "append", "truncate", "touch", "chmod", "mkdir", "create", "mv", "rm", "rmrf", "cp" })
        {
            Assert.DoesNotContain(op + "=0", output, StringComparison.Ordinal);
        }

        Assert.Equal("media", File.ReadAllText(_v.R("film.mkv")));
        Assert.Equal("nfo", File.ReadAllText(_v.R("Folder/a.nfo")));
        Assert.False(File.Exists(_v.R("new.txt")));
        Assert.False(Directory.Exists(_v.R("NewDir")));
        Assert.Empty(Directory.Exists(Path.Combine(_v.Top, "backup")) ? Directory.GetFiles(Path.Combine(_v.Top, "backup"), "*", SearchOption.AllDirectories) : []);
        Assert.True(_v.Mount.Refusals > 0);
    }

    [Fact]
    public void AChildOfTheServer_CanRead_ButNotChange()
    {
        var v = _v.View;
        var (_, output) = MountedView.Shell(
            $"cat '{v}/film.mkv'; echo; echo cat=$?;"
            + $"cat '{v}/Packed (2001)/Packed (2001).mkv' >/dev/null; echo inner=$?;"
            + $"ls '{v}/Folder'; echo ls=$?;"
            + $"rm -f '{v}/film.mkv' 2>/dev/null; echo rm=$?;"
            + $"echo x > '{v}/new.txt' 2>/dev/null; echo create=$?;"
            + $"echo x >> '{v}/Folder/a.nfo' 2>/dev/null; echo append=$?");
        Assert.Contains("media", output, StringComparison.Ordinal);
        Assert.Contains("cat=0", output, StringComparison.Ordinal);
        Assert.Contains("inner=0", output, StringComparison.Ordinal);
        Assert.Contains("a.nfo", output, StringComparison.Ordinal);
        Assert.DoesNotContain("rm=0", output, StringComparison.Ordinal);
        Assert.DoesNotContain("create=0", output, StringComparison.Ordinal);
        Assert.DoesNotContain("append=0", output, StringComparison.Ordinal);
        Assert.True(File.Exists(_v.R("film.mkv")));
        Assert.Equal("nfo", File.ReadAllText(_v.R("Folder/a.nfo")));
    }

    [Fact]
    public void TheServerItself_StillReadsAndChanges()
    {
        Assert.Equal("media", File.ReadAllText(_v.V("film.mkv")));
        File.WriteAllText(_v.V("Folder/b.nfo"), "b");
        Assert.Equal("b", File.ReadAllText(_v.R("Folder/b.nfo")));
        File.Delete(_v.V("Folder/b.nfo"));
        Assert.False(File.Exists(_v.R("Folder/b.nfo")));
    }

    /// <summary>Runs a command in a process that is not below this one, and waits for its output.</summary>
    private (int Code, string Output) Detached(string command)
    {
        var result = Path.Combine(_v.Top, "detached-" + Guid.NewGuid().ToString("N"));
        var (code, _) = MountedView.Shell($"setsid -f sh -c '{command.Replace("'", "'\\''", StringComparison.Ordinal)}' > '{result}.tmp' 2>&1 < /dev/null; true");
        var script = $"while [ ! -s '{result}.tmp' ] || ! grep -q 'cp=' '{result}.tmp'; do sleep 0.1; done";
        _ = MountedView.Shell($"timeout 30 sh -c \"{script}\"");
        Thread.Sleep(100);
        return (code, File.ReadAllText(result + ".tmp"));
    }
}
