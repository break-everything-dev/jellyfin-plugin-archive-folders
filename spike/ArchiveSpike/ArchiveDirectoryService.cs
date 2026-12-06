using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.IO;

namespace ArchiveSpike;

/// <summary>Answers virtual archive paths itself and real paths through the server's own DirectoryService.</summary>
public sealed class ArchiveDirectoryService(IFileSystem fileSystem) : IDirectoryService
{
    private readonly DirectoryService _real = new(fileSystem);

    public FileSystemMetadata[] GetFileSystemEntries(string path)
    {
        if (!VirtualFs.IsVirtual(path)) return _real.GetFileSystemEntries(path);
        var (n, _) = VirtualFs.Find(path);
        if (n is null || !n.IsDir) return [];
        return n.Children.Values.Select(c => VirtualFs.Meta(path.TrimEnd('/') + "/" + c.Name, c)).ToArray();
    }

    public List<FileSystemMetadata> GetDirectories(string path) => GetFileSystemEntries(path).Where(e => e.IsDirectory).ToList();

    public List<FileSystemMetadata> GetFiles(string path) => GetFileSystemEntries(path).Where(e => !e.IsDirectory).ToList();

    public FileSystemMetadata? GetFile(string path)
    {
        var e = GetFileSystemEntry(path);
        return e is { IsDirectory: false } ? e : null;
    }

    public FileSystemMetadata? GetDirectory(string path)
    {
        var e = GetFileSystemEntry(path);
        return e is { IsDirectory: true } ? e : null;
    }

    public FileSystemMetadata? GetFileSystemEntry(string path)
    {
        if (!VirtualFs.IsVirtual(path)) return _real.GetFileSystemEntry(path);
        var (n, _) = VirtualFs.Find(path);
        return n is null ? null : VirtualFs.Meta(path, n);
    }

    public IReadOnlyList<string> GetFilePaths(string path) => GetFilePaths(path, false);

    public IReadOnlyList<string> GetFilePaths(string path, bool clearCache)
        => VirtualFs.IsVirtual(path) ? GetFiles(path).Select(f => f.FullName).ToList() : _real.GetFilePaths(path, clearCache);

    public void Invalidate(string path) => _real.Invalidate(path);

    public void Move(string source, string destination) => throw new NotSupportedException("archives are read-only");

    public bool IsAccessible(string path) => VirtualFs.IsVirtual(path) || _real.IsAccessible(path);
}
