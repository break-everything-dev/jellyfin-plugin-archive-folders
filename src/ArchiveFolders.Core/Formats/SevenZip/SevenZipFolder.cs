using System.Collections.Generic;

namespace ArchiveFolders.Core.Formats.SevenZip;

/// <summary>One 7z folder (a solid block): where its packed data is and how to decode it.</summary>
internal sealed record SevenZipFolder(SevenZipMethod Method, byte[] Properties, long PackOffset, long PackSize, long UnpackSize, string MethodName);
