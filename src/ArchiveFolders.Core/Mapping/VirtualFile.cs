using System;
using ArchiveFolders.Core.IO;

namespace ArchiveFolders.Core.Mapping;

/// <summary>A file inside an archive (or a split/compressed file standing in for itself).</summary>
public sealed class VirtualFile : VirtualNode
{
    private readonly Func<IByteSource> _open;

    /// <summary>Initializes a new instance of the <see cref="VirtualFile"/> class.</summary>
    /// <param name="name">The name.</param>
    /// <param name="modified">Modification time.</param>
    /// <param name="length">Size in bytes.</param>
    /// <param name="isStored">Whether bytes are read by offset (no decompression on the way).</param>
    /// <param name="open">Opens the bytes.</param>
    public VirtualFile(string name, DateTime modified, long length, bool isStored, Func<IByteSource> open)
        : base(name, modified)
    {
        Length = length;
        IsStored = isStored;
        _open = open;
    }

    /// <summary>Gets the size.</summary>
    public long Length { get; }

    /// <summary>Gets a value indicating whether every layer down to the disk is stored (offset reads only).</summary>
    public bool IsStored { get; }

    /// <summary>Opens the bytes for random access. Nothing is written anywhere. The caller disposes the result.</summary>
    /// <returns>The bytes.</returns>
    public IByteSource OpenRead() => _open();
}
