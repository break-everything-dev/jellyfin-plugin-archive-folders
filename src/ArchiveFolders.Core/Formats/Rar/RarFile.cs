using System;
using System.Collections.Generic;

namespace ArchiveFolders.Core.Formats.Rar;

/// <summary>A RAR file entry and where its data is.</summary>
internal sealed class RarFile
{
    public RarFile(string name) => Name = name;

    public string Name { get; }

    public EntryKind Kind { get; init; }

    public long Size { get; init; }

    public DateTime? Modified { get; init; }

    public bool Stored { get; init; }

    public bool Encrypted { get; init; }

    public bool Solid { get; init; }

    public bool SizeUnknown { get; init; }

    public int Version { get; init; }

    public long DictionarySize { get; init; }

    public List<RarPiece> Pieces { get; } = [];

    public bool ExpectsMore { get; set; }
}
