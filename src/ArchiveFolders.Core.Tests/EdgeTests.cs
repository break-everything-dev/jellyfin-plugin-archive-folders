using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using ArchiveFolders.Core.Compression;
using ArchiveFolders.Core.Formats;
using ArchiveFolders.Core.IO;
using ArchiveFolders.Core.Mapping;
using Xunit;

namespace ArchiveFolders.Core.Tests;

/// <summary>Every file under edge/ is handled as the spec says (R3.6, R3.7, R5.5, A3, A4, T7).</summary>
public class EdgeTests
{
    private const long Cap = 64L * 1024 * 1024;

    [Fact]
    public void EdgeTree_IsHandledAsSpecified()
    {
        var edge = Path.Combine(TestData.FixturesRoot, "edge");
        var warnings = new List<string>();
        var budget = new MemoryBudget(Cap);
        var tempBefore = Directory.EnumerateFileSystemEntries(Path.GetTempPath()).Count();
        Dictionary<string, string> actual;
        using (var fs = new ArchiveFileSystem(new FormatRegistry(), new ArchiveContext(budget), new ArchiveOptions(), warnings.Add))
        {
            actual = new Dictionary<string, string>(VirtualTree.Snapshot(edge, fs));
        }

        string Hash(string path)
        {
            using var stream = File.OpenRead(path);
            return $"{stream.Length}:{Convert.ToHexString(SHA256.HashData(stream))}";
        }

        var movie = Hash(Path.Combine(edge, "Plain Neighbour (2001).mkv"));
        var expected = new Dictionary<string, string>
        {
            ["Collision (2001)/"] = "dir",
            ["Collision (2001)/Collision (2001).mkv"] = Hash(Path.Combine(edge, "Collision (2001)", "Collision (2001).mkv")),
            ["Comic 001.cbz"] = Hash(Path.Combine(edge, "Comic 001.cbz")),
            ["Nested (2001)/"] = "dir",
            ["Nested (2001)/inner/"] = "dir",
            ["Nested (2001)/inner/Nested (2001).mkv"] = movie,
            ["No Media (2001)/"] = "dir",
            ["No Media (2001)/readme.txt"] = NoMediaReadme(),
            ["Plain Neighbour (2001).mkv"] = movie,
            ["Quote (2001)\" -o af-injected.txt -user_agent \"x/"] = "dir",
            ["Quote (2001)\" -o af-injected.txt -user_agent \"x/Quote (2001).mkv"] = movie,
            ["Symlink (2001)/"] = "dir",
            ["Symlink (2001)/Symlink (2001).mkv"] = movie,
            ["Traversal (2001)/"] = "dir",
            ["Traversal (2001)/Traversal (2001).mkv"] = movie,
            ["Фильм ☃ (2019)/"] = "dir",
            ["Фильм ☃ (2019)/Фильм ☃ (2019).mkv"] = movie,
            ["Deep (2001)/"] = "dir",
        };
        // The fixture nests 12 archives: "Deep (2001).zip" holds level02.zip ... level12.zip holds the movie.
        // Levels 1-8 open; level09.zip would be level 9 and is ignored.
        var deep = "Deep (2001)/";
        for (var level = 2; level <= 8; level++)
        {
            deep += $"level{level:D2}/";
            expected[deep] = "dir";
        }

        Assert.Equal(expected.OrderBy(e => e.Key, StringComparer.Ordinal), actual.OrderBy(e => e.Key, StringComparer.Ordinal));

        void Warned(params string[] parts) => Assert.Contains(warnings, w => parts.All(p => w.Contains(p, StringComparison.Ordinal)));
        Warned("Bomb (2001).zip", "decompression bomb");
        Warned("Corrupt (2001).zip");
        Warned("Empty (2001).zip", "empty");
        Warned("Encrypted (2001).zip", "password");
        Warned("Incomplete (2001)", "Incomplete (2001).zip.002", "missing");
        Warned("Collision (2001).zip", "already exists");
        Warned("level09.zip", "limit of 8");
        Warned("../../escaped.txt", "unsafe path");
        Warned("/tmp/absolute-escaped.txt", "unsafe path");
        Warned("passwd.mkv", "links");
        Assert.DoesNotContain(warnings, w => w.Contains("Plain Neighbour", StringComparison.Ordinal) || w.Contains("Comic", StringComparison.Ordinal));
        Assert.True(budget.PeakBytes <= Cap, $"peak {budget.PeakBytes} over cap {Cap}");
        Assert.Equal(tempBefore, Directory.EnumerateFileSystemEntries(Path.GetTempPath()).Count());
        Assert.False(File.Exists("/tmp/absolute-escaped.txt"));
        Assert.False(File.Exists(Path.Combine(edge, "..", "escaped.txt")));
    }

    [SkippableFixtureFact]
    public void Bomb_WhenTheRatioCheckIsRaised_StreamsInsideTheMemoryCap()
    {
        var edge = Path.Combine(TestData.FixturesRoot, "edge");
        var warnings = new List<string>();
        var budget = new MemoryBudget(Cap);
        using var fs = new ArchiveFileSystem(new FormatRegistry(), new ArchiveContext(budget), new ArchiveOptions { MaxExpansionRatio = int.MaxValue }, warnings.Add);
        var set = fs.Layout([new DirectoryFile("Bomb (2001).zip", new FileInfo(Path.Combine(edge, "Bomb (2001).zip")).Length)]).Archives.Single();
        var file = Assert.IsType<VirtualFile>(Assert.IsType<VirtualDirectory>(fs.Open(edge, set)).Resolve("Bomb (2001).mkv"));
        using var stream = file.OpenRead().AsStream(ownsSource: true);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(new ZeroStream(512L << 20))), Convert.ToHexString(SHA256.HashData(stream)));
        Assert.Empty(warnings);
        Assert.True(budget.PeakBytes <= Cap, $"peak {budget.PeakBytes} over cap {Cap}");
    }

    [Fact]
    public void DepthLimit_IsConfigurable()
    {
        var warnings = new List<string>();
        using var fs = new ArchiveFileSystem(new FormatRegistry(), new ArchiveContext(new MemoryBudget(Cap)), new ArchiveOptions { MaxDepth = 12 }, warnings.Add);
        var set = fs.Layout([new DirectoryFile("Deep (2001).zip", new FileInfo(Path.Combine(TestData.FixturesRoot, "edge", "Deep (2001).zip")).Length)]).Archives.Single();
        var node = fs.Open(Path.Combine(TestData.FixturesRoot, "edge"), set);
        var path = string.Join('/', Enumerable.Range(2, 11).Select(l => $"level{l:D2}")) + "/Deep (2001).mkv";
        var file = Assert.IsType<VirtualFile>(Assert.IsType<VirtualDirectory>(node).Resolve(path));
        Assert.Equal(new FileInfo(Path.Combine(TestData.FixturesRoot, "edge", "Plain Neighbour (2001).mkv")).Length, file.Length);
        Assert.Empty(warnings);
    }

    private static string NoMediaReadme()
    {
        var bytes = "nothing to play here\n"u8.ToArray();
        return $"{bytes.Length}:{Convert.ToHexString(SHA256.HashData(bytes))}";
    }

    private sealed class ZeroStream(long length) : Stream
    {
        private long _position;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => length;

        public override long Position { get => _position; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var n = (int)Math.Min(count, length - _position);
            Array.Clear(buffer, offset, n);
            _position += n;
            return n;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
