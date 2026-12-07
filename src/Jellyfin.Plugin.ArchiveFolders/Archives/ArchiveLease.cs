using System;
using System.Threading;
using ArchiveFolders.Core.Mapping;

namespace Jellyfin.Plugin.ArchiveFolders.Archives;

/// <summary>Keeps an archive open while one of its nodes is in use.</summary>
public sealed class ArchiveLease : IDisposable
{
    private readonly ArchiveService _owner;
    private readonly OpenArchive _archive;
    private int _released;

    internal ArchiveLease(ArchiveService owner, OpenArchive archive, VirtualNode node)
    {
        _owner = owner;
        _archive = archive;
        Node = node;
    }

    /// <summary>Gets the node.</summary>
    public VirtualNode Node { get; private set; }

    /// <summary>Gets the real path of the archive's first piece.</summary>
    public string ArchivePath => _archive.FirstPiece;

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _released, 1) == 0)
        {
            _owner.Release(_archive);
        }
    }

    internal ArchiveLease WithNode(VirtualNode node)
    {
        Node = node;
        return this;
    }
}
