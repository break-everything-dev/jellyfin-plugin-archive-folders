using System.Collections.Generic;

namespace ArchiveFolders.Core.Formats.SevenZip;

/// <summary>Coder chains this reader understands.</summary>
internal enum SevenZipMethod
{
    /// <summary>Stored.</summary>
    Copy,

    /// <summary>LZMA.</summary>
    Lzma,

    /// <summary>LZMA2.</summary>
    Lzma2,

    /// <summary>Deflate.</summary>
    Deflate,

    /// <summary>BZip2.</summary>
    Bzip2,

    /// <summary>AES-256 (encrypted).</summary>
    Encrypted,

    /// <summary>Anything else (BCJ chains, PPMd...).</summary>
    Unsupported,
}
