namespace ArchiveFolders.Core.View;

/// <summary>Why the view refuses to change a path (ADR 0004 §3).</summary>
public enum WriteRefusal
{
    /// <summary>Not refused: the path is ordinary and the change goes to the real folder.</summary>
    None,

    /// <summary>The path is an archive, a piece of a split set, the entry shown for a set, or inside one (read-only, R2).</summary>
    ArchiveOwned,

    /// <summary>The parent folder does not exist.</summary>
    NoParent,

    /// <summary>The parent is a file.</summary>
    ParentNotDirectory,

    /// <summary>The real folder has something at this name that the view does not show (a link): it is never followed or changed.</summary>
    NotShown,
}

/// <summary>Where a change to a view path lands in the real folder.</summary>
/// <param name="RealPath">The real path (also for a name that does not exist yet), or null when refused.</param>
/// <param name="Exists">Whether something ordinary exists there now.</param>
/// <param name="IsDirectory">Whether that is a directory.</param>
/// <param name="Refusal">Why the change is refused, or <see cref="WriteRefusal.None"/>.</param>
public readonly record struct WriteTarget(string? RealPath, bool Exists, bool IsDirectory, WriteRefusal Refusal);
