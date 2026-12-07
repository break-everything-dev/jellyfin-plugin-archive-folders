using System;

namespace ArchiveFolders.Core.View;

/// <summary>One entry of an <see cref="ArchiveView"/>.</summary>
/// <param name="Name">Entry name.</param>
/// <param name="IsDirectory">Whether it is a directory.</param>
/// <param name="Length">Length in bytes (0 for directories).</param>
/// <param name="Modified">Last write time (UTC).</param>
public sealed record ViewEntry(string Name, bool IsDirectory, long Length, DateTime Modified);
