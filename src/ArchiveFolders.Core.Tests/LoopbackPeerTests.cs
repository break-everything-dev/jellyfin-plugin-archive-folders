using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using ArchiveFolders.Core.Net;
using Xunit;

namespace ArchiveFolders.Core.Tests;

/// <summary>R5.7: the listener accepts only the server and its ffmpeg/ffprobe children (Linux).</summary>
public sealed class LoopbackPeerTests
{
    [Fact]
    public void ConnectionFromThisProcess_IsAllowed()
    {
        Assert.True(OperatingSystem.IsLinux(), "these tests need Linux /proc");
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var serverPort = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var client = new TcpClient();
        client.Connect(IPAddress.Loopback, serverPort);
        using var accepted = Accept(listener);
        var clientPort = ((IPEndPoint)accepted.Client.RemoteEndPoint!).Port;

        var (verdict, pid) = LoopbackPeer.Identify(clientPort, serverPort, []);

        Assert.Equal(PeerVerdict.Allowed, verdict);
        Assert.Equal(Environment.ProcessId, pid);
    }

    [Fact]
    public void ConnectionFromAChild_IsAllowedOnlyIfItsProgramIs()
    {
        Assert.True(OperatingSystem.IsLinux(), "these tests need Linux /proc");
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var serverPort = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var child = Process.Start(new ProcessStartInfo("/bin/bash", ["-c", $"exec 3<>/dev/tcp/127.0.0.1/{serverPort}; sleep 20; true"]))!;
        try
        {
            using var accepted = Accept(listener);
            var clientPort = ((IPEndPoint)accepted.Client.RemoteEndPoint!).Port;
            var bash = File.ResolveLinkTarget("/bin/bash", true)?.FullName ?? "/usr/bin/bash";

            var refused = LoopbackPeer.Identify(clientPort, serverPort, ["ffmpeg", "/usr/bin/ffprobe"]);
            var byPath = LoopbackPeer.Identify(clientPort, serverPort, [bash, "/usr/bin/bash"]);
            var byName = LoopbackPeer.Identify(clientPort, serverPort, ["bash"]);

            Assert.Equal(PeerVerdict.Refused, refused.Verdict);
            Assert.Equal(PeerVerdict.Allowed, byPath.Verdict);
            Assert.Equal(child.Id, byPath.Pid);
            Assert.Equal(PeerVerdict.Allowed, byName.Verdict);
        }
        finally
        {
            child.Kill();
            child.WaitForExit();
        }
    }

    [Fact]
    public void ConnectionFromAProcessThatIsNotAChild_IsRefused()
    {
        Assert.True(OperatingSystem.IsLinux(), "these tests need Linux /proc");
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var serverPort = ((IPEndPoint)listener.LocalEndpoint).Port;

        // A grandchild (bash starts bash): an allowed program, but not the server's own child.
        using var child = Process.Start(new ProcessStartInfo("/bin/bash", ["-c", $"/bin/bash -c 'exec 3<>/dev/tcp/127.0.0.1/{serverPort}; sleep 20; true'; true"]))!;
        try
        {
            using var accepted = Accept(listener);
            var clientPort = ((IPEndPoint)accepted.Client.RemoteEndPoint!).Port;

            Assert.Equal(PeerVerdict.Refused, LoopbackPeer.Identify(clientPort, serverPort, ["bash"]).Verdict);
        }
        finally
        {
            child.Kill(entireProcessTree: true);
            child.WaitForExit();
        }
    }

    [Fact]
    public void WhenProcCannotBeRead_TheVerdictIsUnknown()
    {
        var empty = Directory.CreateTempSubdirectory("peer-").FullName;
        try
        {
            Assert.Equal(PeerVerdict.Unknown, LoopbackPeer.Identify(40000, 8080, [], empty, 1234).Verdict);
        }
        finally
        {
            Directory.Delete(empty);
        }
    }

    [Fact]
    public void SocketOfAnotherUser_IsRefused()
    {
        var root = Directory.CreateTempSubdirectory("peer-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "1234", "net"));
            Directory.CreateDirectory(Path.Combine(root, "1234", "fd"));
            File.WriteAllText(Path.Combine(root, "1234", "status"), "Name:\tjellyfin\nUid:\t1000\t1000\t1000\t1000\n");
            File.WriteAllText(Path.Combine(root, "1234", "net", "tcp"), Table("0100007F:9C40", "0100007F:1F90", uid: 1001, inode: 555));

            Assert.Equal(PeerVerdict.Refused, LoopbackPeer.Identify(0x9C40, 0x1F90, [], root, 1234).Verdict);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void FindClientSocket_PicksTheClientEndOnly()
    {
        var table = Table("0100007F:1F90", "0100007F:9C40", uid: 1000, inode: 111)
            + Table("0100007F:9C40", "0100007F:1F90", uid: 1000, inode: 222).Split('\n', 2)[1];

        Assert.Equal((222L, 1000L), LoopbackPeer.FindClientSocket(table, 0x9C40, 0x1F90));
        Assert.Null(LoopbackPeer.FindClientSocket(table, 0x9C41, 0x1F90));
    }

    [Fact]
    public void FindClientSocket_ReadsDualModeSocketsInTcp6()
    {
        var table = Table("0000000000000000FFFF00000100007F:9C40", "0000000000000000FFFF00000100007F:1F90", uid: 1000, inode: 333);

        Assert.Equal((333L, 1000L), LoopbackPeer.FindClientSocket(table, 0x9C40, 0x1F90));
    }

    [Fact]
    public void ConnectionFromAnIpv4OnlySocket_IsAllowed()
    {
        Assert.True(OperatingSystem.IsLinux(), "these tests need Linux /proc");
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var serverPort = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var client = new TcpClient(AddressFamily.InterNetwork);
        client.Connect(IPAddress.Loopback, serverPort);
        using var accepted = Accept(listener);
        var clientPort = ((IPEndPoint)accepted.Client.RemoteEndPoint!).Port;

        Assert.Equal(PeerVerdict.Allowed, LoopbackPeer.Identify(clientPort, serverPort, []).Verdict);
    }

    private static string Table(string local, string remote, int uid, int inode) =>
        "  sl  local_address rem_address   st tx_queue rx_queue tr tm->when retrnsmt   uid  timeout inode\n"
        + $"   0: {local} {remote} 01 00000000:00000000 00:00000000 00000000  {uid}        0 {inode} 1 0000000000000000 20 4 30 10 -1\n";

    /// <summary>Accepts one connection, failing after 15 s instead of hanging the run.</summary>
    private static TcpClient Accept(TcpListener listener)
    {
        var task = listener.AcceptTcpClientAsync();
        Assert.True(task.Wait(TimeSpan.FromSeconds(15)), "the child never connected");
        return task.Result;
    }
}
