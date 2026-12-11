using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using ArchiveFolders.Core.Formats;
using ArchiveFolders.Core.IO;

namespace ArchiveFolders.Core.Mapping;

/// <summary>
/// The archive-is-a-folder mapping (R4.1) at every level (R3.6): opens archive sets read-only,
/// presents their entries as <see cref="VirtualDirectory"/>/<see cref="VirtualFile"/> trees,
/// and skips anything broken or hostile with a warning instead of failing (R5.5).
/// </summary>
public sealed class ArchiveFileSystem : IDisposable
{
    private readonly FormatRegistry _registry;
    private readonly ArchiveContext _context;
    private readonly ArchiveOptions _options;
    private readonly Action<string> _warn;
    private readonly ConcurrentBag<IDisposable> _owned = [];
    private int _disposed;

    /// <summary>Initializes a new instance of the <see cref="ArchiveFileSystem"/> class.</summary>
    /// <param name="registry">Formats.</param>
    /// <param name="context">Shared memory budget and limits.</param>
    /// <param name="options">Mapping options.</param>
    /// <param name="warn">Receives one message per skipped archive, entry or level.</param>
    public ArchiveFileSystem(FormatRegistry registry, ArchiveContext context, ArchiveOptions options, Action<string>? warn = null)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _warn = warn ?? (_ => { });
    }

    /// <summary>Gets the format registry.</summary>
    public FormatRegistry Registry => _registry;

    /// <summary>Lays out a real directory: plain files, archives standing in for folders/files, and ignored files.</summary>
    /// <param name="files">The directory's files.</param>
    /// <param name="directories">Names of the directory's real sub-folders: a real folder or file always wins over an archive that would take its name (A3).</param>
    /// <param name="directory">The directory, for warnings.</param>
    /// <returns>The layout.</returns>
    public DirectoryLayout Layout(IReadOnlyCollection<DirectoryFile> files, IReadOnlyCollection<string>? directories = null, string? directory = null)
    {
        var layout = SplitSetDetector.Layout(files, _registry);
        // A3 collisions as the real filesystem sees names: exact on Linux, where `movie` and
        // `Movie` are two folders; without case on Windows and macOS, where they would be one.
        var taken = new HashSet<string>(directories ?? [], OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
        taken.UnionWith(layout.PlainFiles);
        foreach (var set in layout.Archives.ToList())
        {
            if (taken.Contains(set.DisplayName))
            {
                layout.Archives.Remove(set);
                foreach (var piece in set.Pieces)
                {
                    layout.Ignored.Add((piece, $"'{set.DisplayName}' already exists"));
                }

                _warn($"Ignoring archive '{Path.Combine(directory ?? string.Empty, set.Pieces[0])}': '{set.DisplayName}' already exists next to it; the real one wins.");
            }
            else
            {
                taken.Add(set.DisplayName);
            }
        }

        return layout;
    }

    /// <summary>
    /// Opens an archive set found in a real directory. Returns null (after a warning) when the set
    /// must be skipped: missing piece, unavailable format, encrypted, corrupt.
    /// </summary>
    /// <param name="directory">The real directory holding the pieces.</param>
    /// <param name="set">The set from <see cref="Layout"/>.</param>
    /// <returns>A folder or file node, or null.</returns>
    public VirtualNode? Open(string directory, ArchiveSet set)
    {
        ArgumentNullException.ThrowIfNull(set);
        var label = Path.Combine(directory, set.Pieces.Count > 0 ? set.Pieces[0] : set.DisplayName);
        if (set.Problem is not null)
        {
            _warn($"Skipping split set '{set.DisplayName}' in '{directory}': {set.Problem}.");
            return null;
        }

        var modified = DateTime.MinValue;
        var pieces = new List<IByteSource>();
        try
        {
            foreach (var piece in set.Pieces)
            {
                var path = Path.Combine(directory, piece);
                var time = File.GetLastWriteTimeUtc(path);
                modified = time > modified ? time : modified;
                pieces.Add(new FileByteSource(path));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            pieces.ForEach(p => p.Dispose());
            _warn($"Skipping '{label}': cannot read it ({ex.Message}).");
            return null;
        }

        IByteSource source = pieces.Count == 1 ? pieces[0] : new ConcatByteSource(pieces);
        set = SplitSetDetector.IdentifyByContent(set, Header(pieces[0]), _registry);
        return OpenSource(source, set.Format, set.DisplayName, modified, 1, label, allStored: true, set.Pieces);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        foreach (var item in _owned)
        {
            item.Dispose();
        }
    }

    private static byte[] Header(IByteSource source)
    {
        var header = new byte[512];
        return header[..source.ReadAtLeastAt(0, header)];
    }

    /// <summary>Normalises an entry name to a safe relative path, or null if it is absolute, has a drive letter, '..', or NUL/colon parts.</summary>
    /// <param name="raw">Name as stored in the archive.</param>
    /// <returns>The relative path with '/' separators, or null.</returns>
    internal static string? Clean(string raw)
    {
        var name = raw.Replace('\\', '/');
        if (name.StartsWith('/') || (name.Length >= 2 && name[1] == ':' && char.IsAsciiLetter(name[0])))
        {
            return null;
        }

        var parts = name.Split('/', StringSplitOptions.RemoveEmptyEntries).Where(p => p != ".").ToList();
        if (parts.Count == 0 || parts.Any(p => p == ".." || p.IndexOfAny(['\0', ':']) >= 0))
        {
            return null;
        }

        return string.Join('/', parts);
    }

    private VirtualNode? OpenSource(IByteSource source, IArchiveFormat? format, string displayName, DateTime modified, int depth, string label, bool allStored, IReadOnlyList<string>? pieceNames = null)
    {
        if (format is null)
        {
            _owned.Add(source);
            return new VirtualFile(displayName, modified, source.Length, allStored, () => new SliceView(source));
        }

        var reason = _registry.UnavailableReason(format);
        if (reason is not null)
        {
            source.Dispose();
            _warn($"Skipping '{label}': {format.DisplayName} is unavailable - {reason}.");
            return null;
        }

        IArchiveReader reader;
        try
        {
            reader = format.Open(ConfirmFormat(source, ref format, label), _context);
        }
        catch (Exception ex) when (ex is ArchiveFormatException or IOException or InvalidDataException or NotSupportedException or InsufficientMemoryException or OverflowException or ArgumentException or IndexOutOfRangeException or InvalidOperationException)
        {
            var piece = ex is ArchiveFormatException { PieceIndex: int i } && pieceNames is not null && i >= 0 && i < pieceNames.Count
                ? $" (piece '{pieceNames[i]}' is truncated or damaged)"
                : string.Empty;
            _warn($"Skipping '{label}': {ex.Message}{piece}");
            return null;
        }

        _owned.Add(reader);
        if (!reader.Entries.Any(e => e.Kind == EntryKind.File))
        {
            _warn($"Skipping '{label}': the archive is empty.");
            return null;
        }

        if (reader.Entries.Any(e => e.IsEncrypted))
        {
            _warn($"Skipping '{label}': it is password protected.");
            return null;
        }

        var expanded = reader.Entries.Where(e => e.Kind == EntryKind.File).Aggregate(0L, (sum, e) => sum > long.MaxValue - e.Size ? long.MaxValue : sum + e.Size);
        if (expanded > _options.BombMinBytes && expanded / Math.Max(1, source.Length) > _options.MaxExpansionRatio)
        {
            _warn($"Skipping '{label}': it looks like a decompression bomb ({source.Length:N0} bytes expand to {expanded:N0}, more than {_options.MaxExpansionRatio} times).");
            return null;
        }

        if (format.IsSingleFile)
        {
            var entry = reader.Entries[0];
            return new VirtualFile(displayName, modified, entry.Size, false, () => reader.OpenEntry(entry));
        }

        return BuildTree(reader, displayName, modified, depth, label, allStored);
    }

    private IByteSource ConfirmFormat(IByteSource source, ref IArchiveFormat format, string label)
    {
        var header = new byte[512];
        var n = source.ReadAtLeastAt(0, header);
        if (format.MatchesContent(header.AsSpan(0, n)))
        {
            return source;
        }

        var actual = _registry.All.FirstOrDefault(f => !f.IsSingleFile && _registry.UnavailableReason(f) is null && f.MatchesContent(header.AsSpan(0, n)));
        if (actual is not null && actual.Id != format.Id)
        {
            _warn($"'{label}' is named as {format.DisplayName} but contains {actual.DisplayName}; reading it as {actual.DisplayName}.");
            format = actual;
        }

        return source;
    }

    private VirtualDirectory BuildTree(IArchiveReader reader, string displayName, DateTime modified, int depth, string label, bool allStored)
    {
        // Folder skeleton from entry paths; files keep their entry.
        var root = new Folder();
        var count = 0;
        foreach (var entry in reader.Entries)
        {
            if (++count > _options.MaxNodes)
            {
                _warn($"'{label}' has more than {_options.MaxNodes} entries; the rest are ignored.");
                break;
            }

            var name = Clean(entry.RawName);
            if (name is null)
            {
                if (entry.RawName.Trim('.', '/').Length > 0 || entry.Kind == EntryKind.File)
                {
                    _warn($"Ignoring entry '{entry.RawName}' in '{label}': unsafe path (absolute, drive letter or '..').");
                }

                continue;
            }

            switch (entry.Kind)
            {
                case EntryKind.Link:
                case EntryKind.Other:
                    _warn($"Ignoring entry '{entry.RawName}' in '{label}': links and special files are never followed.");
                    continue;
                case EntryKind.File when entry.Unsupported is not null:
                    _warn($"Ignoring entry '{entry.RawName}' in '{label}': {entry.Unsupported}.");
                    continue;
            }

            var parts = name.Split('/');
            var folder = root;
            var dirParts = entry.Kind == EntryKind.Directory ? parts.Length : parts.Length - 1;
            for (var i = 0; i < dirParts; i++)
            {
                folder = folder.Sub(parts[i], entry.Modified);
            }

            if (entry.Kind == EntryKind.File)
            {
                folder.Files[parts[^1]] = entry;
            }
        }

        return Materialize(reader, root, displayName, modified, depth, label, allStored);
    }

    private VirtualDirectory Materialize(IArchiveReader reader, Folder folder, string name, DateTime modified, int depth, string label, bool allStored)
    {
        return new VirtualDirectory(name, modified, () =>
        {
            var children = new List<VirtualNode>();
            foreach (var (subName, sub) in folder.Folders)
            {
                children.Add(Materialize(reader, sub, subName, sub.Modified ?? modified, depth, label + "/" + subName, allStored));
            }

            var files = folder.Files.Select(f => new DirectoryFile(f.Key, f.Value.Size)).ToList();
            var layout = SplitSetDetector.Layout(files, _registry);
            foreach (var plain in layout.PlainFiles)
            {
                if (folder.Folders.ContainsKey(plain))
                {
                    _warn($"Ignoring file '{plain}' in '{label}': a folder has the same name.");
                    continue;
                }

                var entry = folder.Files[plain];
                children.Add(new VirtualFile(plain, entry.Modified ?? modified, entry.Size, allStored && entry.IsStored, () => reader.OpenEntry(entry)));
            }

            foreach (var (ignored, why) in layout.Ignored)
            {
                if (!why.StartsWith("piece of ", StringComparison.Ordinal))
                {
                    _warn($"Ignoring '{ignored}' in '{label}': {why}.");
                }
            }

            foreach (var set in layout.Archives)
            {
                var inner = Nested(reader, folder, set, depth, label, allStored, children);
                if (inner is not null)
                {
                    children.Add(inner);
                }
            }

            return children;
        });
    }

    private VirtualNode? Nested(IArchiveReader reader, Folder folder, ArchiveSet set, int depth, string label, bool allStored, List<VirtualNode> siblings)
    {
        var innerLabel = label + "/" + set.Pieces[0];
        if (!_options.NestedArchives)
        {
            _warn($"Ignoring inner archive '{innerLabel}': archives inside archives are switched off.");
            return null;
        }

        if (depth + 1 > _options.MaxDepth)
        {
            _warn($"Ignoring inner archive '{innerLabel}': deeper than the limit of {_options.MaxDepth} levels.");
            return null;
        }

        if (siblings.Any(s => string.Equals(s.Name, set.DisplayName, StringComparison.Ordinal)) || folder.Folders.ContainsKey(set.DisplayName))
        {
            _warn($"Ignoring inner archive '{innerLabel}': '{set.DisplayName}' already exists next to it.");
            return null;
        }

        if (set.Problem is not null)
        {
            _warn($"Skipping split set '{set.DisplayName}' in '{label}': {set.Problem}.");
            return null;
        }

        try
        {
            var entries = set.Pieces.Select(p => folder.Files[p]).ToList();
            var sources = entries.Select(reader.OpenEntry).ToList();
            var source = sources.Count == 1 ? sources[0] : new ConcatByteSource(sources);
            set = SplitSetDetector.IdentifyByContent(set, Header(sources[0]), _registry);
            var stored = allStored && entries.All(e => e.IsStored);
            var modified = entries.Max(e => e.Modified) ?? DateTime.UnixEpoch;
            return OpenSource(source, set.Format, set.DisplayName, modified, depth + 1, innerLabel, stored);
        }
        catch (Exception ex) when (ex is ArchiveFormatException or IOException or InsufficientMemoryException)
        {
            _warn($"Skipping inner archive '{innerLabel}': {ex.Message}");
            return null;
        }
    }

    private sealed class Folder
    {
        public SortedDictionary<string, Folder> Folders { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, ArchiveEntry> Files { get; } = new(StringComparer.Ordinal);

        public DateTime? Modified { get; private set; }

        public Folder Sub(string name, DateTime? modified)
        {
            if (!Folders.TryGetValue(name, out var sub))
            {
                sub = new Folder();
                Folders[name] = sub;
            }

            sub.Modified ??= modified;
            return sub;
        }
    }

    /// <summary>A non-owning view so callers can dispose what they open without closing the shared source.</summary>
    private sealed class SliceView : IByteSource
    {
        private readonly IByteSource _inner;

        public SliceView(IByteSource inner) => _inner = inner;

        public long Length => _inner.Length;

        public int ReadAt(long position, Span<byte> buffer) => _inner.ReadAt(position, buffer);

        public void Dispose()
        {
        }
    }
}
