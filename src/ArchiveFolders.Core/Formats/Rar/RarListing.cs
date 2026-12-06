using System;
using System.Collections.Generic;

namespace ArchiveFolders.Core.Formats.Rar;

/// <summary>Result of reading all volumes.</summary>
internal sealed class RarListing
{
    public RarListing(List<RarFile> files) => Files = files;

    public List<RarFile> Files { get; }

    public bool Solid { get; set; }
}
