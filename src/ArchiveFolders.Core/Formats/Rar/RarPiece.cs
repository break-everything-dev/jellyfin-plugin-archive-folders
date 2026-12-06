using System;
using System.Collections.Generic;

namespace ArchiveFolders.Core.Formats.Rar;

/// <summary>One stretch of a file's packed data inside one volume.</summary>
/// <param name="Volume">Volume index.</param>
/// <param name="Offset">Offset in that volume.</param>
/// <param name="Length">Packed bytes.</param>
internal sealed record RarPiece(int Volume, long Offset, long Length);
