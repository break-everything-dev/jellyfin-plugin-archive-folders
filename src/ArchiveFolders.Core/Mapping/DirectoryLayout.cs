using System.Collections.ObjectModel;

namespace ArchiveFolders.Core.Mapping;

/// <summary>How the files of one directory map to what the user sees.</summary>
public sealed class DirectoryLayout
{
    /// <summary>Gets files passed through unchanged.</summary>
    public Collection<string> PlainFiles { get; } = [];

    /// <summary>Gets archives (and split sets) that stand in for folders or files.</summary>
    public Collection<ArchiveSet> Archives { get; } = [];

    /// <summary>Gets files deliberately left out (recovery files, pieces of a set), with the reason.</summary>
    public Collection<(string Name, string Reason)> Ignored { get; } = [];
}
