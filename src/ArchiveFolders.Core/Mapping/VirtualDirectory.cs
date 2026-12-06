using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace ArchiveFolders.Core.Mapping;

/// <summary>A folder inside an archive, or an archive standing in for a folder.</summary>
public sealed class VirtualDirectory : VirtualNode
{
    private readonly Func<IReadOnlyList<VirtualNode>> _build;
    private readonly Lock _lock = new();
    private IReadOnlyList<VirtualNode>? _children;

    /// <summary>Initializes a new instance of the <see cref="VirtualDirectory"/> class.</summary>
    /// <param name="name">The name.</param>
    /// <param name="modified">Modification time.</param>
    /// <param name="build">Builds the children on first use (nested archives are opened lazily).</param>
    public VirtualDirectory(string name, DateTime modified, Func<IReadOnlyList<VirtualNode>> build)
        : base(name, modified)
    {
        _build = build;
    }

    /// <summary>Gets the children, sorted by name (ordinal).</summary>
    public IReadOnlyList<VirtualNode> Children
    {
        get
        {
            lock (_lock)
            {
                return _children ??= [.. _build().OrderBy(c => c.Name, StringComparer.Ordinal)];
            }
        }
    }

    /// <summary>Finds a child by exact name.</summary>
    /// <param name="name">The name.</param>
    /// <returns>The child or null.</returns>
    public VirtualNode? Child(string name) => Children.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.Ordinal));

    /// <summary>Resolves a relative path such as "Season 01/Episode.mkv".</summary>
    /// <param name="relativePath">Path with '/' separators.</param>
    /// <returns>The node or null.</returns>
    public VirtualNode? Resolve(string relativePath)
    {
        ArgumentNullException.ThrowIfNull(relativePath);
        VirtualNode current = this;
        foreach (var part in relativePath.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (current is not VirtualDirectory directory || directory.Child(part) is not { } next)
            {
                return null;
            }

            current = next;
        }

        return current;
    }
}
