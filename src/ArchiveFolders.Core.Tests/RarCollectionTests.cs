using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ArchiveFolders.Core.Compression;
using ArchiveFolders.Core.Formats;
using ArchiveFolders.Core.Mapping;
using Xunit;

namespace ArchiveFolders.Core.Tests;

/// <summary>
/// RAR archives made by many versions of RAR (1.5 to 5, stored, compressed, solid, in volumes, cut in
/// pieces): the SharpCompress test collection, fetched by scripts/fetch-rar-archives.sh. Each holds the
/// same three files; their hashes were taken from what unrar extracts. Only RARLAB's own program can
/// write RAR archives and its licence is a paid one, so the project does not need it to test reading
/// them. A missing collection fails the run, like missing fixtures.
/// </summary>
public class RarCollectionTests
{
    private const string Exe = "8557928804F57ECC340B3BB38B095A3607474EC8DEB0076F316FCFE02B562106";
    private const string Picture = "B251C7501FB0F55DD4A92FEABE0A6F5733BC40A02679498155FAE9B30138FC53";
    private const string Text = "4D581D93D369F6E1C9B295FF38D82DABD577F927DFAF0C35818C015C85E322D9";

    private static string Collection => Environment.GetEnvironmentVariable("AF_RAR_ARCHIVES") ?? "/tmp/t15/sharpcompress/tests/TestArchives/Archives";

    [Theory]
    [InlineData("Rar15.rar", 1)]
    [InlineData("Rar2.rar", 1)]
    [InlineData("Rar2.multi.r*", 7)]
    [InlineData("Rar4.rar", 1)]
    [InlineData("Rar4.multi.part*.rar", 7)]
    [InlineData("Rar4.split.0*", 6)]
    [InlineData("Rar.rar", 1)]
    [InlineData("Rar.none.rar", 1)]
    [InlineData("Rar.comment.rar", 1)]
    [InlineData("Rar.solid.rar", 1)]
    [InlineData("Rar.multi.part*.rar", 6)]
    [InlineData("Rar.multi.solid.part*.rar", 6)]
    [InlineData("Rar5.rar", 1)]
    [InlineData("Rar5.none.rar", 1)]
    [InlineData("Rar5.comment.rar", 1)]
    [InlineData("Rar5.solid.rar", 1)]
    [InlineData("Rar5.crc_blake2.rar", 1)]
    [InlineData("Rar5.multi.part*.rar", 6)]
    public void Archive_HoldsItsThreeFiles(string pieces, int count)
    {
        var (files, warnings) = Read(pieces, count);
        Assert.Empty(warnings);
        Assert.Equal(new[] { Exe, Picture, Text }.Order(StringComparer.Ordinal), files.Values.Select(v => v.Split(':')[1]).Order(StringComparer.Ordinal));
        Assert.Contains(files, f => f.Value.EndsWith(Exe, StringComparison.Ordinal) && f.Key.EndsWith("/exe/test.exe", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(files, f => f.Value.EndsWith(Picture, StringComparison.Ordinal) && f.Key.EndsWith("/jpg/test.jpg", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("Rar.Encrypted.rar")]
    [InlineData("Rar.encrypted_filesOnly.rar")]
    [InlineData("Rar.encrypted_filesAndHeader.rar")]
    public void EncryptedArchive_IsSkipped_WithAWarning(string archive)
    {
        var (files, warnings) = Read(archive, 1);
        Assert.Empty(files);
        Assert.Contains(warnings, w => w.Contains(archive, StringComparison.Ordinal));
    }

    private static (Dictionary<string, string> Files, List<string> Warnings) Read(string pieces, int count)
    {
        var work = Directory.CreateTempSubdirectory("af-rar-");
        try
        {
            var found = Directory.GetFiles(Collection, pieces);
            Assert.Equal(count, found.Length);
            foreach (var piece in found)
            {
                File.Copy(piece, Path.Combine(work.FullName, Path.GetFileName(piece)));
            }

            var warnings = new List<string>();
            using var fs = new ArchiveFileSystem(new FormatRegistry(), new ArchiveContext(new MemoryBudget(64L * 1024 * 1024)), new ArchiveOptions(), warnings.Add);
            return (VirtualTree.Snapshot(work.FullName, fs).Where(e => e.Value != "dir").ToDictionary(), warnings);
        }
        finally
        {
            work.Delete(true);
        }
    }
}
