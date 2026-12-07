using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using ArchiveFolders.Core.IO;
using ArchiveFolders.Core.Mapping;

namespace ArchiveFolders.Core.Tests;

/// <summary>Walks a real directory the way a host would see it through <see cref="ArchiveFileSystem"/>.</summary>
internal static class VirtualTree
{
    public static SortedDictionary<string, string> Snapshot(string root, ArchiveFileSystem fs)
    {
        var result = new SortedDictionary<string, string>(StringComparer.Ordinal);
        WalkReal(root, string.Empty, fs, result);
        return result;
    }

    public static string Hash(byte[] data) => $"{data.Length}:{Convert.ToHexString(SHA256.HashData(data))}";

    public static SortedDictionary<string, string> SnapshotPlain(string root)
    {
        var result = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var dir in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories))
        {
            result[Path.GetRelativePath(root, dir) + "/"] = "dir";
        }

        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            using var stream = File.OpenRead(file);
            result[Path.GetRelativePath(root, file)] = $"{stream.Length}:{Convert.ToHexString(SHA256.HashData(stream))}";
        }

        return result;
    }

    private static void WalkReal(string dir, string rel, ArchiveFileSystem fs, SortedDictionary<string, string> result)
    {
        foreach (var sub in Directory.EnumerateDirectories(dir))
        {
            var name = Path.GetFileName(sub);
            result[rel + name + "/"] = "dir";
            WalkReal(sub, rel + name + "/", fs, result);
        }

        var files = Directory.EnumerateFiles(dir).Select(f => new DirectoryFile(Path.GetFileName(f), new FileInfo(f).Length)).ToList();
        var layout = fs.Layout(files, Directory.EnumerateDirectories(dir).Select(Path.GetFileName).OfType<string>().ToList(), dir);
        foreach (var plain in layout.PlainFiles)
        {
            using var stream = File.OpenRead(Path.Combine(dir, plain));
            result[rel + plain] = $"{stream.Length}:{Convert.ToHexString(SHA256.HashData(stream))}";
        }

        foreach (var set in layout.Archives)
        {
            var node = fs.Open(dir, set);
            if (node is not null)
            {
                WalkVirtual(node, rel, result);
            }
        }
    }

    private static void WalkVirtual(VirtualNode node, string rel, SortedDictionary<string, string> result)
    {
        switch (node)
        {
            case VirtualDirectory directory:
                result[rel + directory.Name + "/"] = "dir";
                foreach (var child in directory.Children)
                {
                    WalkVirtual(child, rel + directory.Name + "/", result);
                }

                break;
            case VirtualFile file:
                using (var source = file.OpenRead())
                using (var stream = source.AsStream())
                {
                    result[rel + file.Name] = $"{file.Length}:{Convert.ToHexString(SHA256.HashData(stream))}";
                }

                break;
        }
    }
}
