using System.Collections.Generic;
using ArchiveFolders.Core.Formats;

namespace ArchiveFolders.Core.Mapping;

/// <summary>
/// One archive as the user should see it: a single file or an ordered set of pieces that
/// together form one archive (or one plain file, for "movie.mkv.001"...).
/// </summary>
public sealed class ArchiveSet
{
    /// <summary>Initializes a new instance of the <see cref="ArchiveSet"/> class.</summary>
    /// <param name="displayName">Folder name (archives) or file name (single compressed files, split plain files).</param>
    /// <param name="format">The format, or null for a split plain file.</param>
    /// <param name="pieces">Piece file names in reading order.</param>
    public ArchiveSet(string displayName, IArchiveFormat? format, IReadOnlyList<string> pieces)
    {
        DisplayName = displayName;
        Format = format;
        Pieces = pieces;
    }

    /// <summary>Gets the name shown in place of the archive.</summary>
    public string DisplayName { get; }

    /// <summary>Gets the archive format; null means the joined pieces are a plain file.</summary>
    public IArchiveFormat? Format { get; }

    /// <summary>Gets the piece names in reading order (one element for an ordinary archive).</summary>
    public IReadOnlyList<string> Pieces { get; }

    /// <summary>Gets a value indicating whether the set shows up as a file rather than a folder.</summary>
    public bool IsFile => Format is null || Format.IsSingleFile;

    /// <summary>Gets or sets the reason the set must be skipped (missing or truncated piece), or null.</summary>
    public string? Problem { get; set; }
}
