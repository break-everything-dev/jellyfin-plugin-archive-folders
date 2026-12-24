"""Normalised API dump of a library, and the T2 comparison (spec section 3, T2 and T16).

Items are keyed by their place in the hierarchy (names from the library root down), so the dump of
an archive library can be compared with the dump of the plain-folder control library.
"""
import re
import urllib.parse

FIELDS = ",".join([
    "Path", "MediaSources", "MediaStreams", "ProviderIds", "ParentId", "Chapters", "Overview", "Genres",
    "SortName", "Tags", "Studios", "People", "OriginalTitle", "Trickplay", "CanDownload", "CanDelete",
    "PremiereDate", "ProductionYear", "Width", "Height", "MediaSourceCount", "ExtraIds", "SpecialFeatureCount",
])

# Item fields that carry ids, paths, dates or tags derived from them (T2 allowed differences).
DROP = {
    "Id", "ParentId", "Path", "DateCreated", "DateLastMediaAdded", "DateModified", "Etag", "ServerId",
    "SeriesId", "SeasonId", "AlbumId", "ParentBackdropItemId", "ParentLogoItemId", "ParentThumbItemId",
    "ParentPrimaryImageItemId", "ParentArtItemId",
    "ImageBlurHashes", "PrimaryImageAspectRatio", "UserData",
    "ExtraIds", "DisplayPreferencesId", "ChannelId", "PlayAccess", "LocationType", "IsFolder",
    "GenreItems", "DateLastSaved", "DateLastRefreshed",
}
SOURCE_DROP = {"Id", "Path", "ETag", "Size", "Name", "DefaultAudioStreamIndex", "DefaultSubtitleStreamIndex"}
STREAM_DROP = {"Path", "DeliveryUrl"}

# Basic mode (T16): the download flag and endpoint, the delete flag, protocol and path fields.
BASIC_ITEM = {"CanDownload", "CanDelete"}
BASIC_SOURCE = {"Protocol", "Path"}


def _hier(items):
    by_id = {i["Id"]: i for i in items}

    def label(it):
        # Leaf items are named after their file, so two episodes with one title stay apart.
        if not it.get("IsFolder") and it.get("Path"):
            base = it["Path"].replace("\\", "/").rstrip("/").rsplit("/", 1)[-1]
            if it["Path"].startswith("http://127.0.0.1:"):
                base = urllib.parse.unquote(base)
            return f'{it["Type"]}:{it["Name"]}[{base}]'
        return f'{it["Type"]}:{it["Name"]}'

    def key(item):
        parts = []
        cur = item
        while cur is not None:
            parts.append(label(cur))
            cur = by_id.get(cur.get("ParentId"))
        return "/".join(reversed(parts))

    return {key(i): i for i in items}


def _norm_stream(s):
    return {k: v for k, v in sorted(s.items()) if k not in STREAM_DROP}


def _norm_source(src, item_container, container_differs):
    out = {k: v for k, v in sorted(src.items()) if k not in SOURCE_DROP and k != "MediaStreams" and k != "MediaAttachments"}
    if container_differs:
        out.pop("Bitrate", None)
        out.pop("Container", None)
    out["MediaStreams"] = [_norm_stream(s) for s in src.get("MediaStreams") or []]
    return out


def normalise(items, root=None):
    """Turns /Items output into {hierarchy key: comparable dict}. With the library's real root,
    each entry also records the top-level name it lives under (to restrict a control library)."""
    result = {}
    for key, item in _hier(items).items():
        n = {}
        if root and item.get("Path", "").startswith(root.rstrip("/") + "/"):
            n["_top"] = item["Path"][len(root.rstrip("/")) + 1:].split("/", 1)[0]
        for k, v in sorted(item.items()):
            if k in DROP:
                continue
            if k == "ImageTags":
                n["Images"] = sorted(v.keys())
            elif k.endswith("ImageTag"):
                # Image tags are MD5(item path + image date) (ImageProcessor.GetImageCacheTag, 12.4):
                # only whether the image exists is comparable.
                n[k] = bool(v)
            elif k.endswith("ImageTags") and isinstance(v, list):
                n[k] = len(v)
            elif k == "Chapters":
                n["Chapters"] = [{"Start": c.get("StartPositionTicks"), "Name": c.get("Name"), "Image": bool(c.get("ImageTag"))} for c in v]
            elif k == "MediaSources":
                n["MediaSources"] = [_norm_source(s, item.get("Container"), False) for s in v]
            elif k == "MediaStreams":
                n["MediaStreams"] = [_norm_stream(s) for s in v]
            elif k == "Trickplay":
                n["Trickplay"] = sorted({w for per_source in v.values() for w in per_source.keys()})
            elif k in ("Studios", "ArtistItems", "AlbumArtists"):
                # Name/id pairs: the ids are derived from names, the names are compared.
                n[k] = sorted(x.get("Name") for x in v)
            elif k == "People":
                n["People"] = sorted((p.get("Name"), p.get("Type"), p.get("Role")) for p in v)
            else:
                n[k] = v
        n.setdefault("Images", [])
        n.setdefault("Trickplay", [])
        result[key] = n
    return result


def library_dump(jf, library_id, root=None):
    items = jf.call("GET", "/Items", query={
        "Recursive": "true", "ParentId": library_id, "Fields": FIELDS, "userId": jf.user_id,
        "SortBy": "SortName", "EnableImages": "true",
        "EnableImageTypes": "Primary,Art,Backdrop,Banner,Logo,Thumb,Disc,Box,Screenshot,Menu,Chapter,BoxRear,Profile",
    })["Items"]
    return normalise(items, root)


ARCHIVE_SUFFIX = re.compile(
    r"\.(part\d+\.rar|rar|r\d\d|zip|z\d\d|7z(\.\d{3})?|tar\.(gz|bz2|xz|zst)|tar|tgz|tbz2?|txz|tzst|gz|bz2|xz|zst|\d{3})$",
    re.IGNORECASE)


def expected_top_names(variant_dir):
    """Names the entries of an archived variant's folder stand for (R4.1)."""
    import os
    names = set()
    for entry in os.listdir(variant_dir):
        name = entry
        if os.path.isfile(os.path.join(variant_dir, entry)):
            # A raw split of an archive stands for the archive, which stands for its content.
            while (stripped := ARCHIVE_SUFFIX.sub("", name)) != name:
                name = stripped
        names.add(name)
    return names


def restrict(plain, names):
    """Keeps the plain entries whose top-level file or folder the variant also contains."""
    return {k: v for k, v in plain.items() if "_top" not in v or v["_top"] in names}


def compare(plain, archived, basic_mode, container_differs=False):
    """Returns a list of differences beyond the allowed ones."""
    diffs = []
    for key in sorted(set(plain) | set(archived)):
        if key not in archived:
            diffs.append(f"missing in archive library: {key}")
            continue
        if key not in plain:
            diffs.append(f"extra in archive library: {key}")
            continue
        a, b = plain[key], archived[key]
        for field in sorted((set(a) | set(b)) - {"_top"}):
            if basic_mode and field in BASIC_ITEM:
                continue
            va, vb = a.get(field), b.get(field)
            if field == "MediaSources" and va is not None and vb is not None:
                va = [_strip_source(s, basic_mode, container_differs) for s in va]
                vb = [_strip_source(s, basic_mode, container_differs) for s in vb]
            if field == "Container" and container_differs:
                continue
            if va != vb:
                for where, x, y in _deep(field, va, vb):
                    diffs.append(f"{key}: {where}: plain={_short(x)} archive={_short(y)}")
    return diffs


def _deep(where, a, b):
    """Yields the innermost differing paths of two values."""
    if isinstance(a, dict) and isinstance(b, dict):
        for k in sorted(set(a) | set(b)):
            if a.get(k) != b.get(k):
                yield from _deep(f"{where}.{k}", a.get(k), b.get(k))
    elif isinstance(a, list) and isinstance(b, list) and len(a) == len(b):
        for i, (x, y) in enumerate(zip(a, b)):
            if x != y:
                yield from _deep(f"{where}[{i}]", x, y)
    else:
        yield where, a, b


def _strip_source(src, basic_mode, container_differs):
    s = dict(src)
    if basic_mode:
        for k in BASIC_SOURCE:
            s.pop(k, None)
    if container_differs:
        s.pop("Bitrate", None)
        s.pop("Container", None)
    return s


def _short(v, n=300):
    text = repr(v)
    return text if len(text) <= n else text[:n] + "..."


def strip_variant(name):
    """Library names are '<Kind> <variant>'."""
    return re.sub(r"\s.*$", "", name)
