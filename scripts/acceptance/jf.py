"""Minimal Jellyfin API client for the acceptance suite (stdlib only)."""
import json
import os
import secrets
import time
import urllib.error
import urllib.parse
import urllib.request

AUTH = 'MediaBrowser Client="ArchiveFoldersTests", Device="acceptance", DeviceId="archive-folders-acceptance", Version="1.0"'


def test_password():
    """Password of the throwaway test server: $JF_PASSWORD, or a random one kept outside the repository."""
    if os.environ.get("JF_PASSWORD"):
        return os.environ["JF_PASSWORD"]
    path = os.environ.get("JF_PASSWORD_FILE", "/var/tmp/jf-admin-password")
    if not os.path.exists(path):
        with open(os.open(path, os.O_WRONLY | os.O_CREAT | os.O_EXCL, 0o600), "w") as f:
            f.write(secrets.token_urlsafe(18))
    with open(path) as f:
        return f.read().strip()


LOCAL_IMAGE_FETCHERS = {"Embedded Image Extractor", "Screen Grabber", "Image Extractor"}


class Jellyfin:
    def __init__(self, base="http://localhost:8096", user="admin", password=None):
        self.base = base
        self.user = user
        self.password = password or test_password()
        self.token = None
        self.user_id = None

    def call(self, method, path, body=None, query=None, raw=False, headers=None, timeout=120):
        try:
            return self._call(method, path, body, query, raw, headers, timeout)
        except urllib.error.HTTPError as e:
            # The server revokes a device's old token when the same device logs in again (another
            # client object of this harness); log in again once and repeat the request.
            if e.code != 401 or not self.token or path == "/Users/AuthenticateByName":
                raise
            auth = self._call("POST", "/Users/AuthenticateByName", {"Username": self.user, "Pw": self.password}, None, False, None, timeout)
            self.token = auth["AccessToken"]
            self.user_id = auth["User"]["Id"]
            return self._call(method, path, body, query, raw, headers, timeout)

    def _call(self, method, path, body, query, raw, headers, timeout):
        url = self.base + path
        if query:
            url += "?" + urllib.parse.urlencode(query, doseq=True)
        data = json.dumps(body).encode() if body is not None else None
        h = {"Authorization": AUTH + (f', Token="{self.token}"' if self.token else "")}
        if data is not None:
            h["Content-Type"] = "application/json"
        h.update(headers or {})
        req = urllib.request.Request(url, data=data, method=method, headers=h)
        with urllib.request.urlopen(req, timeout=timeout) as resp:
            payload = resp.read()
            if raw:
                return resp.status, dict(resp.headers), payload
            return json.loads(payload) if payload else None

    def setup(self):
        """Complete the first-run wizard (idempotent) and log in. Waits out the 503s of a starting server."""
        for _ in range(180):
            try:
                self.call("GET", "/Startup/Configuration" if not self.call("GET", "/System/Info/Public").get("StartupWizardCompleted") else "/System/Info/Public")
                break
            except urllib.error.HTTPError as e:
                if e.code not in (401, 503):
                    raise
                if e.code == 401:
                    break
                time.sleep(1)
        info = self.call("GET", "/System/Info/Public")
        if not info.get("StartupWizardCompleted"):
            self.call("POST", "/Startup/Configuration", {"UICulture": "en-US", "MetadataCountryCode": "US", "PreferredMetadataLanguage": "en"})
            self.call("GET", "/Startup/User")
            self.call("POST", "/Startup/User", {"Name": self.user, "Password": self.password})
            self.call("POST", "/Startup/RemoteAccess", {"EnableRemoteAccess": True, "EnableAutomaticPortMapping": False})
            self.call("POST", "/Startup/Complete")
        auth = self.call("POST", "/Users/AuthenticateByName", {"Username": self.user, "Pw": self.password})
        self.token = auth["AccessToken"]
        self.user_id = auth["User"]["Id"]

    def add_library(self, name, collection_type, paths, **extra):
        """Add a library with every remote metadata/image provider disabled (no network in tests).

        In Jellyfin 12.4 an empty fetcher list means "all enabled" (ProviderManager.cs:563), so remote
        metadata fetchers are disabled by listing a name that matches nothing, and image fetchers by
        listing only the local, dynamic ones (local image files always run, ProviderManager.cs:433).
        """
        available = self.call("GET", "/Libraries/AvailableOptions", query={"libraryContentType": collection_type or "", "isNewLibrary": "true"})
        type_options = [
            {
                "Type": t["Type"],
                "MetadataFetchers": ["(remote providers disabled for tests)"],
                "MetadataFetcherOrder": [],
                "ImageFetchers": [f["Name"] for f in t["ImageFetchers"] if f["Name"] in LOCAL_IMAGE_FETCHERS] or ["(remote providers disabled for tests)"],
                "ImageFetcherOrder": [],
                "ImageOptions": [],
            }
            for t in available["TypeOptions"]
        ]
        options = {
            "LibraryOptions": {
                "EnableRealtimeMonitor": False,
                "EnableInternetProviders": False,
                "MetadataSavers": [],
                "DisabledLocalMetadataReaders": [],
                "TypeOptions": type_options,
                "SaveLocalMetadata": False,
                "EnableChapterImageExtraction": False,
                "EnableTrickplayImageExtraction": False,
                "PathInfos": [{"Path": p} for p in paths],
            }
        }
        options["LibraryOptions"].update(extra)
        query = {"name": name, "refreshLibrary": "false"}
        if collection_type:
            query["collectionType"] = collection_type
        self.call("POST", "/Library/VirtualFolders", options, query)

    def scan(self, timeout=1800):
        self.call("POST", "/Library/Refresh")
        time.sleep(2)
        deadline = time.time() + timeout
        while time.time() < deadline:
            tasks = self.call("GET", "/ScheduledTasks", query={"isHidden": "false"})
            scan = [t for t in tasks if t.get("Key") == "RefreshLibrary"]
            if scan and scan[0]["State"] == "Idle":
                return
            time.sleep(2)
        raise TimeoutError("library scan did not finish")

    def items(self, **query):
        q = {"Recursive": "true", "Fields": "Path,MediaSources,MediaStreams,ProviderIds,ParentId", "userId": self.user_id}
        q.update(query)
        return self.call("GET", "/Items", query=q)["Items"]
