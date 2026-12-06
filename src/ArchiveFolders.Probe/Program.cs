using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using ArchiveFolders.Core.Compression;
using ArchiveFolders.Core.Formats;
using ArchiveFolders.Core.IO;
using ArchiveFolders.Core.Mapping;

namespace ArchiveFolders.Probe;

/// <summary>
/// Lists every archive set in a directory the way the plugin's library reads it and prints one JSON
/// object per set: format, status, and for each file entry its name, size and SHA-256 of the bytes.
/// Archives inside archives are not expanded (the reference tools do not expand them either).
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.Length == 4 && args[0] == "bench")
        {
            return Bench(args[1], args[2], args[3]);
        }

        if (args.Length != 1 || !Directory.Exists(args[0]))
        {
            Console.Error.WriteLine("usage: ArchiveFolders.Probe <directory> | bench <archive> <entry path> <original file>");
            return 2;
        }

        var directory = args[0];
        var registry = new FormatRegistry();
        var files = Directory.EnumerateFiles(directory).Select(f => new DirectoryFile(Path.GetFileName(f), new FileInfo(f).Length)).ToList();
        var layout = SplitSetDetector.Layout(files, registry);
        foreach (var plain in layout.PlainFiles.OrderBy(p => p, StringComparer.Ordinal))
        {
            Emit(new Dictionary<string, object?> { ["pieces"] = new[] { plain }, ["status"] = "not-an-archive" });
        }

        foreach (var listed in layout.Archives)
        {
            var set = listed;
            if (set.Format is null && set.Problem is null)
            {
                using var first = new FileByteSource(Path.Combine(directory, set.Pieces[0]));
                var head = new byte[512];
                set = SplitSetDetector.IdentifyByContent(set, head.AsSpan(0, first.ReadAtLeastAt(0, head)), registry);
            }

            Emit(Probe(directory, set, registry));
        }

        return 0;
    }

    private static Dictionary<string, object?> Probe(string directory, ArchiveSet set, FormatRegistry registry)
    {
        var result = new Dictionary<string, object?> { ["pieces"] = set.Pieces, ["format"] = set.Format?.Id };
        if (set.Problem is not null)
        {
            result["status"] = "skipped";
            result["reason"] = set.Problem;
            return result;
        }

        if (set.Format is null)
        {
            result["status"] = "not-an-archive";
            return result;
        }

        var context = new ArchiveContext(new MemoryBudget(256L * 1024 * 1024));
        var sources = set.Pieces.Select(p => (IByteSource)new FileByteSource(Path.Combine(directory, p))).ToList();
        IByteSource source = sources.Count == 1 ? sources[0] : new ConcatByteSource(sources);
        var format = set.Format;
        var header = new byte[512];
        var n = source.ReadAtLeastAt(0, header);
        if (!format.MatchesContent(header.AsSpan(0, n)))
        {
            format = registry.All.FirstOrDefault(f => !f.IsSingleFile && f.MatchesContent(header.AsSpan(0, n))) ?? format;
            result["format"] = format.Id;
        }

        IArchiveReader reader;
        try
        {
            reader = format.Open(source, context);
        }
        catch (Exception ex)
        {
            result["status"] = "skipped";
            result["reason"] = $"{ex.GetType().Name}: {ex.Message}";
            return result;
        }

        using (reader)
        {
            var entries = new List<Dictionary<string, object?>>();
            foreach (var entry in reader.Entries.Where(e => e.Kind == EntryKind.File))
            {
                var item = new Dictionary<string, object?>
                {
                    ["name"] = format.IsSingleFile ? Path.GetFileName(set.DisplayName) : entry.RawName.Replace('\\', '/').TrimStart('/'),
                    ["size"] = entry.Size,
                };
                if (ArchiveFileSystem.Clean(entry.RawName) is null && !format.IsSingleFile)
                {
                    item["skipped"] = "unsafe path (absolute, drive letter or '..'): never exposed";
                }
                else if (entry.IsEncrypted)
                {
                    item["skipped"] = "encrypted";
                }
                else if (entry.Unsupported is not null)
                {
                    item["skipped"] = entry.Unsupported;
                }
                else
                {
                    try
                    {
                        using var bytes = reader.OpenEntry(entry);
                        using var stream = bytes.AsStream();
                        item["sha256"] = Convert.ToHexString(SHA256.HashData(stream)).ToUpperInvariant();
                        item["size"] = bytes.Length;
                    }
                    catch (Exception ex)
                    {
                        item["error"] = $"{ex.GetType().Name}: {ex.Message}";
                    }
                }

                entries.Add(item);
            }

            result["status"] = "ok";
            result["entries"] = entries;
            result["peakMemory"] = context.Budget.PeakBytes;
        }

        return result;
    }

    /// <summary>
    /// Times what a player does: open and read the start, jump to the middle, seek back to a position
    /// already played, jump near the end, seek back again. Every read is compared with the original.
    /// </summary>
    private static int Bench(string archive, string entryPath, string original)
    {
        const int Chunk = 64 * 1024;
        var budget = new MemoryBudget(256L * 1024 * 1024);
        var timer = System.Diagnostics.Stopwatch.StartNew();
        using var fs = new ArchiveFileSystem(new FormatRegistry(), new ArchiveContext(budget), new ArchiveOptions(), w => Console.Error.WriteLine("warning: " + w));
        var directory = Path.GetDirectoryName(Path.GetFullPath(archive))!;
        var layout = fs.Layout([new DirectoryFile(Path.GetFileName(archive), new FileInfo(archive).Length)]);
        var node = fs.Open(directory, layout.Archives.Single()) as VirtualDirectory;
        if (node?.Resolve(entryPath) is not VirtualFile file)
        {
            Console.Error.WriteLine("entry not found");
            return 1;
        }

        using var source = file.OpenRead();
        using var reference = File.OpenRead(original);
        var result = new Dictionary<string, object?> { ["archive"] = Path.GetFileName(archive), ["stored"] = file.IsStored, ["length"] = file.Length };
        var buffer = new byte[Chunk];
        var expected = new byte[Chunk];
        var ok = true;
        void Step(string name, double fraction)
        {
            var position = (long)(file.Length * fraction);
            var start = timer.Elapsed;
            var n = source.ReadAtLeastAt(position, buffer);
            result[name + "Ms"] = Math.Round((timer.Elapsed - start).TotalMilliseconds, 1);
            reference.Position = position;
            reference.ReadExactly(expected, 0, n);
            ok &= buffer.AsSpan(0, n).SequenceEqual(expected.AsSpan(0, n));
        }

        Step("firstByte", 0);
        result["firstByteMs"] = Math.Round(timer.Elapsed.TotalMilliseconds, 1); // open + listing + first read
        Step("jumpTo50", 0.5);
        Step("backTo25", 0.25);
        Step("jumpTo90", 0.9);
        Step("backTo10", 0.1);
        result["bytesEqual"] = ok;
        result["peakMemoryMB"] = Math.Round(budget.PeakBytes / 1048576.0, 1);
        Emit(result);
        return ok ? 0 : 1;
    }

    private static void Emit(Dictionary<string, object?> value) => Console.WriteLine(JsonSerializer.Serialize(value));
}
