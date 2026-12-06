using System;
using System.Collections.Generic;
using ArchiveFolders.Core.IO;

namespace ArchiveFolders.Core.Formats;

/// <summary>An opened archive: its listing and access to entry bytes.</summary>
public interface IArchiveReader : IDisposable
{
    /// <summary>Gets the entries in archive order.</summary>
    IReadOnlyList<ArchiveEntry> Entries { get; }

    /// <summary>Opens the bytes of a file entry for random access. Nothing is extracted to disk.</summary>
    /// <param name="entry">An entry from <see cref="Entries"/>.</param>
    /// <returns>A source the caller disposes.</returns>
    IByteSource OpenEntry(ArchiveEntry entry);
}
