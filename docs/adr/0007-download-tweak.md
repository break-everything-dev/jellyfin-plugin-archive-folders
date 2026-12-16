# ADR 0007 - The download tweak (Basic mode, opt-in)

Date: 2026-12-17. Status: accepted by the owner for 0.1.1.0.

## Problem
R7.4 accepted "no Download for archive-backed items" in Basic mode, on the reading of blocker B1
that only a missing Download button was at stake. Testing every library type for 0.1.1
(`docs/REPORT_0.1.1.md`) showed more: Jellyfin web 12.4 loads a photo for its full-screen viewer
through the Download URL whenever the user may download (`src/components/slideshow/slideshow.js`,
`getImgUrl`), and its epub, PDF and comic readers load the book through the same URL
(`src/plugins/bookPlayer`, `pdfPlayer`, `comicsPlayer`). In Basic mode archived photos therefore
showed a broken-image icon when opened (reported by the owner, reproduced on a fresh server:
0/8 photos open from a tar.gz, 1/8 from a zip, the one being a loose file), and archived books
could not be read.

Why the server refuses: `LibraryController.GetDownload` returns `PhysicalFile(item.Path)`, so a
Photo with a plugin URL path gives 404; `Book`, `AudioBook`, `Video` and `Audio` say
`CanDownload() => IsFileProtocol`, so they throw "Item does not support downloading" (400).

B1 concluded "any compliant path: none" because it only looked for ways to make a real file exist
at `item.Path` (extraction, R5.4; or a mount, R1.3). It did not consider answering the endpoint.

## Decision
An MVC action filter, `Serving/ArchiveDownloads.cs`, registered through the plugin's
`IPluginServiceRegistrator` with `Configure<MvcOptions>(o => o.Filters.AddService<...>())`.

- It acts only on `GET Items/{itemId}/Download` (matched by the action's route template) and only
  while the owner has turned the tweak on (`DownloadTweak`, off by default, settings page section
  "Tweaks", README section "Tweaks").
- It lets the server's action run first, with the server's own authorisation policy
  (`Policies.Download`) and its own visibility check (`GetItemById(id, user)`).
- It replaces the answer only when the server answered with a file it cannot send whose path is a
  plugin path (photos), or threw `ArgumentException` for an item whose path is a plugin path
  (books, audiobooks, videos, songs).
- Before sending, it checks again with public server interfaces: `IAuthorizationContext` for the
  caller, `GetItemById<BaseItem>(id, user)` for visibility, `BaseItem.IsAuthorizedToDownload(user)`
  for the download permission. It then sends the entry from the archive (`ArchiveService.Find`,
  the same reader the loopback listener uses) with range support. Nothing is written to disk.
- Any error inside the filter leaves the server's own answer standing.

## Rule R1.2
R1.2 forbids patching the server, runtime code patching, private reflection and replacing or
decorating core server services. The filter uses the public plugin surface (the service
collection every plugin registers into) and ASP.NET Core's public filter mechanism; it touches no
server code or service. It does add to one server answer, which is why it is an opt-in tweak with
its own README section rather than default behaviour. The owner accepted this reading on
2026-12-17 after the risks were set out (below).

## Consequences
- With the tweak on, in Basic mode: archived photos open, books, PDFs and comics can be read, the
  Download button works for photos. Films and songs still show no Download button (the server's
  DTO says `CanDownload` from the item type); a direct Download request for them works.
- Downloads of non-photo items from archives are not written to the server's activity log (the
  server throws before it logs).
- Future server versions: if the route, the parameter name or the way the action fails changes,
  the filter stops matching and the server's own answer stands, which is the 0.1.0 behaviour.
  Nothing else depends on it. Full mode never needs it (real paths).
- Evidence: `docs/REPORT_0.1.1.md` (download checks: 64 archived items of every type in zip and
  tar.gz give the original bytes, with range requests; a user without download permission gets
  403, a user without access to the library 404, no login 401, exactly as for the plain twin;
  tweak off gives the server's 404/400 unchanged).
