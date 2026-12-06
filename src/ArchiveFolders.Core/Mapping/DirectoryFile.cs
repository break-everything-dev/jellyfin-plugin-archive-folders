namespace ArchiveFolders.Core.Mapping;

/// <summary>A file seen in a (real or virtual) directory listing.</summary>
/// <param name="Name">File name without directory.</param>
/// <param name="Length">Size in bytes.</param>
public sealed record DirectoryFile(string Name, long Length);
