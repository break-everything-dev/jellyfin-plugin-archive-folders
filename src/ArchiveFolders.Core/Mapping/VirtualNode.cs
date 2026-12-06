using System;

namespace ArchiveFolders.Core.Mapping;

/// <summary>A file or folder as the user sees it: real, or inside an archive.</summary>
public abstract class VirtualNode
{
    /// <summary>Initializes a new instance of the <see cref="VirtualNode"/> class.</summary>
    /// <param name="name">The name.</param>
    /// <param name="modified">Modification time (UTC).</param>
    protected VirtualNode(string name, DateTime modified)
    {
        Name = name;
        Modified = modified;
    }

    /// <summary>Gets the name.</summary>
    public string Name { get; }

    /// <summary>Gets the modification time (UTC).</summary>
    public DateTime Modified { get; }
}
