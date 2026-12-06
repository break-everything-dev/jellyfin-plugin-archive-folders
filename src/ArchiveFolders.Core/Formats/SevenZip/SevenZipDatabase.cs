using System.Collections.Generic;

namespace ArchiveFolders.Core.Formats.SevenZip;

/// <summary>Parsed archive listing.</summary>
internal sealed record SevenZipDatabase(List<ArchiveEntry> Entries);
