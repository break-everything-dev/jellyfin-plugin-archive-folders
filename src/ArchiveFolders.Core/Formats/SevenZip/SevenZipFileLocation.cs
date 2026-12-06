using System.Collections.Generic;

namespace ArchiveFolders.Core.Formats.SevenZip;

/// <summary>Where a file's bytes are inside its folder.</summary>
internal sealed record SevenZipFileLocation(SevenZipFolder Folder, long OffsetInFolder);
