using System;
using System.IO;
using ArchiveFolders.Core.Net;
using Xunit;

namespace ArchiveFolders.Core.Tests;

/// <summary>
/// The caller check of Full mode views (R7.3 point 5, ADR 0006), on a made-up /proc and on the real
/// one. FUSE reports a thread id; 0 means a caller the view cannot see and is never accepted.
/// </summary>
public sealed class ProcessTreeTests : IDisposable
{
    private readonly string _proc = Path.Combine(Path.GetTempPath(), "af-proc-" + Guid.NewGuid().ToString("N"));

    public ProcessTreeTests()
    {
        // 100 = server with threads 100 and 105 (known only from its task folder), 200 = its ffmpeg
        // with demuxer thread 205, 300 = a shell under ffmpeg, 400 = unrelated, 500 = a process
        // whose parent 501 cannot be read.
        Write(100, 100, 1);
        Directory.CreateDirectory(Path.Combine(_proc, "100", "task", "100"));
        Directory.CreateDirectory(Path.Combine(_proc, "100", "task", "105"));
        Write(200, 200, 100);
        Write(205, 200, 100);
        Write(300, 300, 200);
        Write(400, 400, 1);
        Write(500, 500, 501);
    }

    public void Dispose() => Directory.Delete(_proc, true);

    [Theory]
    [InlineData(0, ProcessRelation.Other)]
    [InlineData(-1, ProcessRelation.Other)]
    [InlineData(100, ProcessRelation.Server)]
    [InlineData(105, ProcessRelation.Server)]
    [InlineData(200, ProcessRelation.Descendant)]
    [InlineData(205, ProcessRelation.Descendant)]
    [InlineData(300, ProcessRelation.Descendant)]
    [InlineData(400, ProcessRelation.Other)]
    [InlineData(500, ProcessRelation.Other)]
    [InlineData(999, ProcessRelation.Other)]
    public void Relation(int id, ProcessRelation expected)
        => Assert.Equal(expected, ProcessTree.RelationTo(id, 100, _proc));

    [Fact]
    public void RealProc_ThisProcessAndItsThreads()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        Assert.Equal(ProcessRelation.Server, ProcessTree.RelationTo(Environment.ProcessId, Environment.ProcessId));
        Assert.Equal(ProcessRelation.Other, ProcessTree.RelationTo(1, Environment.ProcessId));
        foreach (var task in Directory.GetDirectories($"/proc/{Environment.ProcessId}/task"))
        {
            Assert.Equal(ProcessRelation.Server, ProcessTree.RelationTo(int.Parse(Path.GetFileName(task), System.Globalization.CultureInfo.InvariantCulture), Environment.ProcessId));
        }
    }

    private void Write(int id, int tgid, int ppid)
    {
        Directory.CreateDirectory(Path.Combine(_proc, id.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        File.WriteAllText(Path.Combine(_proc, id.ToString(System.Globalization.CultureInfo.InvariantCulture), "status"), $"Name:\tx\nTgid:\t{tgid}\nNgid:\t0\nPid:\t{id}\nPPid:\t{ppid}\nUid:\t1000\t1000\t1000\t1000\n");
    }
}
