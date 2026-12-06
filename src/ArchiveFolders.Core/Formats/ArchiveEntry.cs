using System;

namespace ArchiveFolders.Core.Formats;

/// <summary>The kind of an archive entry.</summary>
public enum EntryKind
{
    /// <summary>A regular file.</summary>
    File,

    /// <summary>A directory.</summary>
    Directory,

    /// <summary>A symbolic or hard link. Never followed (R5.5).</summary>
    Link,

    /// <summary>Anything else (devices, FIFOs, sparse files...). Ignored.</summary>
    Other,
}

/// <summary>One entry as listed by an archive.</summary>
public sealed class ArchiveEntry
{
    /// <summary>Initializes a new instance of the <see cref="ArchiveEntry"/> class.</summary>
    /// <param name="rawName">Name exactly as stored in the archive (after decoding to text).</param>
    /// <param name="kind">Entry kind.</param>
    /// <param name="size">Uncompressed size in bytes.</param>
    /// <param name="modified">Modification time, if recorded.</param>
    public ArchiveEntry(string rawName, EntryKind kind, long size, DateTime? modified)
    {
        RawName = rawName;
        Kind = kind;
        Size = size;
        Modified = modified;
    }

    /// <summary>Gets the name exactly as stored.</summary>
    public string RawName { get; }

    /// <summary>Gets the entry kind.</summary>
    public EntryKind Kind { get; }

    /// <summary>Gets the uncompressed size.</summary>
    public long Size { get; }

    /// <summary>Gets the modification time, if recorded (UTC).</summary>
    public DateTime? Modified { get; }

    /// <summary>Gets or sets a value indicating whether the entry is encrypted.</summary>
    public bool IsEncrypted { get; set; }

    /// <summary>Gets or sets the reason the entry cannot be read (unsupported method...), or null if it can.</summary>
    public string? Unsupported { get; set; }

    /// <summary>Gets or sets a value indicating whether the entry is stored (uncompressed, readable by offset).</summary>
    public bool IsStored { get; set; }

    /// <summary>Gets or sets format-specific data used to open the entry.</summary>
    internal object? Handle { get; set; }
}
