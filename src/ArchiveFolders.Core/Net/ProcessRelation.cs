namespace ArchiveFolders.Core.Net;

/// <summary>How a process stands to the server process.</summary>
public enum ProcessRelation
{
    /// <summary>The server process itself (any of its threads).</summary>
    Server,

    /// <summary>A process started by the server, directly or further down (ffmpeg, ffprobe).</summary>
    Descendant,

    /// <summary>Any other process, one that could not be read, or a caller FUSE reports as 0.</summary>
    Other,
}
