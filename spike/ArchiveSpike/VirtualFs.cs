using System.Collections.Concurrent;
using System.Text;
using MediaBrowser.Model.IO;

namespace ArchiveSpike;

public sealed class VNode
{
    public required string Name { get; init; }

    public bool IsDir { get; init; }

    public Dictionary<string, VNode> Children { get; } = new(StringComparer.Ordinal);

    public IByteSource? Source { get; init; }

    public long Size { get; init; }

    public DateTime Modified { get; init; }
}

/// <summary>Virtual file system over zip archives. Paths: {base}/ArchiveFolders/v/{key}/{Name}/...</summary>
public static class VirtualFs
{
    public const string Marker = "/ArchiveFolders/v/";
    private static readonly ConcurrentDictionary<string, (DateTime, VNode)> Cache = new();

    public static string BaseUrl { get; set; } = "http://127.0.0.1:8096";

    public static string Key(string archivePath) => Convert.ToBase64String(Encoding.UTF8.GetBytes(archivePath)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static string Unkey(string key)
    {
        var s = key.Replace('-', '+').Replace('_', '/');
        s += new string('=', (4 - (s.Length % 4)) % 4);
        return Encoding.UTF8.GetString(Convert.FromBase64String(s));
    }

    public static string DisplayName(string archivePath) => Path.GetFileNameWithoutExtension(archivePath);

    public static string RootUrl(string archivePath) => BaseUrl + Marker + Key(archivePath) + "/" + DisplayName(archivePath);

    public static bool IsVirtual(string path) => path.Contains(Marker, StringComparison.Ordinal);

    public static VNode Root(string archivePath)
    {
        var mtime = File.GetLastWriteTimeUtc(archivePath);
        if (Cache.TryGetValue(archivePath, out var hit) && hit.Item1 == mtime) return hit.Item2;
        var root = BuildDir(new FileSource(archivePath), DisplayName(archivePath), mtime, 0);
        Cache[archivePath] = (mtime, root);
        return root;
    }

    private static VNode BuildDir(IByteSource zip, string name, DateTime mtime, int depth)
    {
        var dir = new VNode { Name = name, IsDir = true, Modified = mtime };
        foreach (var e in MiniZip.List(zip))
        {
            var parts = e.Name.TrimStart('.', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0 || parts.Any(p => p == "..")) continue;
            var cur = dir;
            for (int i = 0; i < parts.Length - 1; i++)
            {
                if (!cur.Children.TryGetValue(parts[i], out var next))
                {
                    next = new VNode { Name = parts[i], IsDir = true, Modified = mtime };
                    cur.Children[parts[i]] = next;
                }

                cur = next;
            }

            if (e.Name.EndsWith('/')) continue;
            var leaf = parts[^1];
            var src = MiniZip.Open(zip, e);
            if (leaf.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && depth < 8)
            {
                var inner = BuildDir(src, Path.GetFileNameWithoutExtension(leaf), mtime, depth + 1);
                cur.Children[inner.Name] = inner;
            }
            else
            {
                cur.Children[leaf] = new VNode { Name = leaf, Source = src, Size = e.Size, Modified = mtime };
            }
        }

        return dir;
    }

    /// <summary>Resolve a virtual URL (or the part after the marker) to a node.</summary>
    public static (VNode? Node, string ArchivePath) Find(string url)
    {
        var i = url.IndexOf(Marker, StringComparison.Ordinal);
        var rest = i >= 0 ? url[(i + Marker.Length)..] : url;
        var segs = rest.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segs.Length < 2) return (null, string.Empty);
        var archive = Unkey(segs[0]);
        var node = Root(archive);
        if (!string.Equals(segs[1], node.Name, StringComparison.Ordinal)) return (null, archive);
        for (int k = 2; k < segs.Length; k++)
        {
            if (!node.Children.TryGetValue(Uri.UnescapeDataString(segs[k]), out var child)) return (null, archive);
            node = child;
        }

        return (node, archive);
    }

    public static FileSystemMetadata Meta(string url, VNode n) => new()
    {
        FullName = url,
        Name = n.Name,
        IsDirectory = n.IsDir,
        Exists = true,
        Length = n.IsDir ? 0 : n.Size,
        Extension = n.IsDir ? string.Empty : Path.GetExtension(n.Name),
        CreationTimeUtc = n.Modified,
        LastWriteTimeUtc = n.Modified,
    };
}
