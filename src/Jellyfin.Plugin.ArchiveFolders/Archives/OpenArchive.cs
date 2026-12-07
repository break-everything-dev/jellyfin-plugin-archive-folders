using System;
using ArchiveFolders.Core.Mapping;

namespace Jellyfin.Plugin.ArchiveFolders.Archives;

/// <summary>An archive set held open by <see cref="ArchiveService"/>.</summary>
internal sealed class OpenArchive : IDisposable
{
    private readonly ArchiveFileSystem _fileSystem;

    public OpenArchive(string firstPiece, string stamp, ArchiveFileSystem fileSystem, VirtualNode root)
    {
        FirstPiece = firstPiece;
        Stamp = stamp;
        _fileSystem = fileSystem;
        Root = root;
    }

    public string FirstPiece { get; }

    public string Stamp { get; }

    public VirtualNode Root { get; }

    public int Leases { get; set; }

    public DateTime LastUsed { get; set; }

    public bool Stale { get; set; }

    public void Dispose() => _fileSystem.Dispose();
}
