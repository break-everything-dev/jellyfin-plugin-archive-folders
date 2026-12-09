namespace ArchiveFolders.Core.Net;

/// <summary>What <c>/proc/&lt;id&gt;/status</c> says about a process or thread.</summary>
/// <param name="Tgid">The process the thread belongs to.</param>
/// <param name="PPid">The parent process.</param>
/// <param name="Uid">The real user id.</param>
public readonly record struct ProcStatus(int Tgid, int PPid, long Uid);
