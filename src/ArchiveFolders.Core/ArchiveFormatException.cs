using System;

namespace ArchiveFolders.Core;

/// <summary>Thrown when archive data is corrupt, truncated or not what it claims to be.</summary>
public class ArchiveFormatException : Exception
{
    /// <summary>Initializes a new instance of the <see cref="ArchiveFormatException"/> class.</summary>
    public ArchiveFormatException()
    {
    }

    /// <summary>Initializes a new instance of the <see cref="ArchiveFormatException"/> class.</summary>
    /// <param name="message">The message.</param>
    public ArchiveFormatException(string message)
        : base(message)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="ArchiveFormatException"/> class.</summary>
    /// <param name="message">The message.</param>
    /// <param name="innerException">The cause.</param>
    public ArchiveFormatException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>Gets the zero-based index of the piece of a split set that is damaged, when known.</summary>
    public int? PieceIndex { get; init; }
}
