using System;
using System.IO;
using Microsoft.Win32.SafeHandles;

namespace ArchiveFolders.Core.IO;

/// <summary>
/// A file opened read-only with shared access (R2.3). The file is never written,
/// locked against writers, or touched in any other way.
/// </summary>
public sealed class FileByteSource : IByteSource
{
    private readonly SafeFileHandle _handle;

    /// <summary>
    /// Initializes a new instance of the <see cref="FileByteSource"/> class.
    /// </summary>
    /// <param name="path">Path of the file.</param>
    public FileByteSource(string path)
    {
        Path = path;
        _handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, FileOptions.RandomAccess);
        Length = RandomAccess.GetLength(_handle);
    }

    /// <summary>Gets the path of the file.</summary>
    public string Path { get; }

    /// <inheritdoc />
    public long Length { get; }

    /// <inheritdoc />
    public int ReadAt(long position, Span<byte> buffer)
    {
        if (position >= Length || buffer.IsEmpty)
        {
            return 0;
        }

        if (buffer.Length > Length - position)
        {
            buffer = buffer[..(int)(Length - position)];
        }

        return RandomAccess.Read(_handle, buffer, position);
    }

    /// <inheritdoc />
    public void Dispose() => _handle.Dispose();
}
