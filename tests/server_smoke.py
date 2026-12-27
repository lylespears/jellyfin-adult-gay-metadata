#!/usr/bin/env python3
"""Exercise the combined plugin on a disposable, loopback-only Jellyfin 12.4 server."""

import argparse
from contextlib import contextmanager
import hashlib
import json
from pathlib import Path
import secrets
import shutil
import socket
import subprocess
import tempfile
import time
from urllib.error import URLError
from urllib.parse import urlencode
from urllib.request import Request, urlopen
from uuid import UUID
import zipfile

ROOT = Path(__file__).resolve().parents[1]
PLUGIN_ID = "5187a69e-723a-4a8c-971d-fe16082506e1"
PLUGIN_NAME = "Gay Movie Metadata"
CONFIG = f"/Plugins/{PLUGIN_ID}/Configuration"
FILM = "90000000-0000-4000-8000-000000000001"
DUAL = "90000000-0000-4000-8000-000000000004"


def wait_for(action, description, seconds=90):
    deadline = time.monotonic() + seconds
    while time.monotonic() < deadline:
        result = action()
        if result:
            return result
        time.sleep(0.4)
    raise RuntimeError("Timed out waiting for " + description)


class Server:
    def __init__(self, root, args, install_bundle=False):
        self.root = root
        self.args = args
        with socket.socket() as probe:
            probe.bind(("127.0.0.1", 0))
            self.port = probe.getsockname()[1]
        self.url = f"http://127.0.0.1:{self.port}"
        self.token = None
        self.password = secrets.token_urlsafe(24)
        config = root / "config"
        config.mkdir()
        (config / "network.xml").write_text(
            f"<NetworkConfiguration><InternalHttpPort>{self.port}</InternalHttpPort>"
            f"<PublicHttpPort>{self.port}</PublicHttpPort><EnableRemoteAccess>false</EnableRemoteAccess>"
            "<LocalNetworkAddresses><string>127.0.0.1</string></LocalNetworkAddresses>"
            "<AutoDiscovery>false</AutoDiscovery><EnableUPnP>false</EnableUPnP></NetworkConfiguration>")
        if install_bundle:
            artifacts = ROOT / "artifacts"
            [entry] = json.loads((artifacts / "manifest.json").read_text())
            assert entry["name"] == PLUGIN_NAME
            version = entry["versions"][0]
            archive = artifacts / version["sourceUrl"].rsplit("/", 1)[1]
            assert hashlib.md5(archive.read_bytes(), usedforsecurity=False).hexdigest() == version["checksum"]
            with zipfile.ZipFile(archive) as bundle:
                bundle.extractall(root / "data" / "plugins" / f"{entry['name']}_{version['version']}")

    def request(self, path, body=None, method=None, as_text=False):
        auth = 'MediaBrowser Client="Provider smoke", Device="Local test", DeviceId="provider-smoke", Version="1"'
        if self.token:
            auth += f', Token="{self.token}"'
        data = None if body is None else json.dumps(body).encode()
        req = Request(self.url + path, data=data, method=method, headers={
            "Authorization": auth, "Content-Type": "application/json"})
        with urlopen(req, timeout=40) as response:
            content = response.read()
            if as_text:
                return content.decode()
            return json.loads(content) if content else None

    @contextmanager
    def running(self):
        server = self.args.server.resolve()
        cmd = [str(server), "--datadir", str(self.root / "data"), "--configdir", str(self.root / "config"),
               "--cachedir", str(self.root / "cache"), "--logdir", str(self.root / "logs"),
               "--webdir", str(server.parent / "jellyfin-web"), "--ffmpeg", self.args.ffmpeg, "--nonetchange"]
        with (self.root / "console.log").open("a") as log:
            process = subprocess.Popen(cmd, stdout=log, stderr=subprocess.STDOUT, cwd=self.root)
            try:
                def ready():
                    if process.poll() is not None:
                        raise RuntimeError(f"Jellyfin exited with {process.returncode}")
                    try:
                        return self.request("/System/Info/Public").get("Version") == "12.4.0"
                    except (URLError, TimeoutError, ValueError):
                        return False
                wait_for(ready, "Jellyfin 12.4")
                yield
            finally:
                process.terminate()
                try:
                    process.wait(timeout=20)
                except subprocess.TimeoutExpired:
                    process.kill()
                    process.wait()

    def login(self):
        self.token = None
        result = self.request("/Users/AuthenticateByName", {"Username": "catalog-test", "Pw": self.password})
        self.token = result["AccessToken"]

    def add_library(self, name, filenames, providers):
        directory = self.root / name
        for filename in filenames:
            movie = directory / filename
            movie.mkdir(parents=True)
            shutil.copyfile(self.root / "silent.mkv", movie / (filename + ".mkv"))
        params = urlencode(dict(name=name, collectionType="movies", paths=str(directory), refreshLibrary="false"))
        self.request("/Library/VirtualFolders?" + params, {"LibraryOptions": {
            "EnableRealtimeMonitor": False, "TypeOptions": [{"Type": "Movie", "MetadataFetchers": providers,
                "MetadataFetcherOrder": providers, "ImageFetchers": []}]}})

    def items(self):
        data = self.request("/Items?Recursive=true&IncludeItemTypes=Movie&Fields=Path,ProviderIds,People,Studios,Overview,ExternalUrls")
        return {Path(item["Path"]).stem: item for item in data["Items"]}

    def search(self, item, ids):
        return self.request("/Items/RemoteSearch/Movie", {"ItemId": item["Id"], "SearchInfo": {"ProviderIds": ids}})

    def apply(self, item, hit):
        self.request("/Items/RemoteSearch/Apply/" + item["Id"] + "?replaceAllImages=false", hit)

    def refresh(self, item):
        self.request(f"/Items/{item['Id']}/Refresh?metadataRefreshMode=FullRefresh&replaceAllMetadata=true"
                     "&imageRefreshMode=None&replaceAllImages=false", method="POST")

    def edit(self, item, **changes):
        path = "/Items/" + item["Id"]
        dto = self.request(path)
        self.request(path, dict(dto, **changes))

    def set_provider_order(self, library, providers):
        folder = next(v for v in self.request("/Library/VirtualFolders") if v["Name"] == library)
        options = folder["LibraryOptions"]
        movie = next(t for t in options["TypeOptions"] if t["Type"] == "Movie")
        movie.update(MetadataFetchers=providers, MetadataFetcherOrder=providers)
        self.request("/Library/VirtualFolders/LibraryOptions", {"Id": folder["ItemId"], "LibraryOptions": options})


def smoke(root, args):
    server = Server(root, args, install_bundle=True)
    wanted = set(args.sources)
    use_live = args.live_gevi and "GEVI" in wanted
    known = "Catalog First (1994)"
    manual = "Catalog Unidentified (1994)"
    disabled = "Catalog Disabled (1994)"
    tmdb_film = "A Trip to the Moon (1902)"
    scene_file = "Unidentified GEVI Scene (1999)"
    local_films = [
        dict(id=FILM, title="Catalog First", year=1994, studios=["Test Studio"], cast=["Test Performer"], directors=["Test Director"]),
        dict(id="90000000-0000-4000-8000-000000000002", title="Catalog Twin", year=1991),
        dict(id="90000000-0000-4000-8000-000000000003", title="Catalog Twin", year=1992),
        dict(id=DUAL, title="Up Front", year=1994, overview="Synthetic local catalog entry for the coexistence test.",
             directors=["Catalog Test Director"]),
        dict(id="90000000-0000-4000-8000-000000000005", title="Catalog Disabled", year=1994)]
    catalog = root / "films.json"
    catalog.write_text(json.dumps(local_films))
    subprocess.run([args.ffmpeg, "-v", "error", "-f", "lavfi", "-i", "color=size=32x32:duration=1:rate=1",
                    "-c:v", "mpeg4", str(root / "silent.mkv")], check=True)
    with server.running():
        server.request("/Startup/User")
        server.request("/Startup/User", {"Name": "catalog-test", "Password": server.password})
        server.request("/Startup/Complete", method="POST")
        server.login()
        plugins = server.request("/Plugins")
        [plugin] = [p for p in plugins if p["Status"] == "Active" and p["Name"] in {PLUGIN_NAME, "GEVI", "IAFD"}]
        assert (plugin["Name"], UUID(plugin["Id"]), plugin["HasImage"]) == (PLUGIN_NAME, UUID(PLUGIN_ID), True)
        with urlopen(f"{server.url}/Plugins/{plugin['Id']}/{plugin['Version']}/Image", timeout=15) as image:
            assert image.headers.get_content_type() == "image/png"
            assert image.read() == (ROOT / "assets" / "catalog.png").read_bytes()
        page = server.request("/web/ConfigurationPage?name=GayMovieMetadata", as_text=True)
        assert all(control in page for control in ("enableGevi", "enableIafd", "iafdCatalogFile"))
        initial = server.request(CONFIG)
        assert initial["EnableGevi"] and initial["EnableIafd"] and not initial["StandaloneGeviActive"]
        settings = dict(EnableGevi="GEVI" in wanted, EnableIafd="IAFD" in wanted,
                        CatalogFile=str(catalog), EnableWebsiteLookup=False)
        server.request(CONFIG, settings)
        if "IAFD" in wanted:
            server.add_library("IAFD movies", [known, manual, "Catalog Twin", "Catalog First (2005)"], ["IAFD"])
        if use_live:
            server.add_library("GEVI movies", ["Up Front (1994)", scene_file], [p for p in ("GEVI", "IAFD") if p in wanted])
        if args.live_tmdb:
            fetchers = [p for p in ("GEVI", "IAFD") if p in wanted] + ["TheMovieDb"]
            server.add_library("TMDb fallback", [tmdb_film], fetchers)
            folder = next(v for v in server.request("/Library/VirtualFolders") if v["Name"] == "TMDb fallback")
            movie_options = next(t for t in folder["LibraryOptions"]["TypeOptions"] if t["Type"] == "Movie")
            assert movie_options["MetadataFetcherOrder"] == fetchers
        server.add_library("Disabled", [disabled], [])
        server.request("/Library/Refresh", method="POST")
        def scanned():
            items = server.items()
            if disabled not in items:
                return False
            if "IAFD" in wanted and (items.get(known, {}).get("ProviderIds", {}).get("IAFD") != FILM
                                     or not {manual, "Catalog Twin", "Catalog First (2005)"}.issubset(items)):
                return False
            if use_live and (items.get("Up Front (1994)", {}).get("ProviderIds", {}).get("GEVI") != "1951" or scene_file not in items):
                return False
            if args.live_tmdb and items.get(tmdb_film, {}).get("ProviderIds", {}).get("Tmdb") != "775":
                return False
            return items
        items = wait_for(scanned, "ordinary library scan")
        if args.live_tmdb:
            assert not wanted.intersection(items[tmdb_film]["ProviderIds"])
            print("TMDb matched A Trip to the Moon (1902) after the enabled catalog providers returned no match.", flush=True)
        fields = server.request("/Items/" + items[disabled]["Id"] + "/ExternalIdInfos")
        assert {x["Key"] for x in fields} & {"GEVI", "IAFD"} == wanted
        assert not wanted.intersection(items[disabled].get("ProviderIds", {}))
        for key, value in (("GEVI", "1951"), ("IAFD", FILM)):
            assert not server.search(items[disabled], {key: value})
        if "IAFD" in wanted:
            assert "IAFD" not in items["Catalog Twin"].get("ProviderIds", {})
            assert "IAFD" not in items["Catalog First (2005)"].get("ProviderIds", {})
            assert items[known]["ProductionYear"] == 1994
            assert {p["Name"] for p in items[known]["People"]} >= {"Test Director", "Test Performer"}
            assert any(s["Name"] == "Test Studio" for s in items[known]["Studios"])
            for value in (FILM, "https://www.iafd.com/title.rme/id=" + FILM):
                hits = server.search(items[manual], {"IAFD": value})
                assert len(hits) == 1 and hits[0]["ProviderIds"]["IAFD"] == FILM
            assert not server.search(items[manual], {"IAFD": "wrong"})
            server.apply(items[manual], hits[0])
            assert server.items()[manual]["ProviderIds"]["IAFD"] == FILM
        if use_live:
            gevi = items["Up Front (1994)"]
            assert gevi["Name"] == "Up Front" and gevi["ProductionYear"] == 1994
            gevi_cast = {p["Name"] for p in gevi["People"] if p["Type"] == "Actor"}
            assert gevi_cast
            base = "https://gayeroticvideoindex.com/"
            matches = {hit["ProviderIds"]["GEVI"]: hit for hit in server.search(gevi, {"GEVI": "1951"})}
            assert set(matches) == {"1951", "episode/1951"}
            assert matches["1951"]["Name"].endswith(" (movie)") and matches["episode/1951"]["Name"].endswith(" (scene)")
            [movie_hit] = server.search(gevi, {"GEVI": base + "video/1951"})
            [scene_hit] = server.search(items[scene_file], {"GEVI": base + "episode/1951"})
            assert movie_hit["ProviderIds"]["GEVI"] == "1951" and scene_hit["ProviderIds"]["GEVI"] == "episode/1951"
            server.apply(items[scene_file], matches["episode/1951"])
            saved_scene = server.items()[scene_file]
            assert saved_scene["Name"] == scene_hit["Name"] and saved_scene["ProviderIds"]["GEVI"] == "episode/1951"
            assert any(link["Url"] == base + "episode/1951" for link in saved_scene["ExternalUrls"])
            title_hits = server.request("/Items/RemoteSearch/Movie", {
                "ItemId": gevi["Id"], "SearchProviderName": "GEVI", "SearchInfo": {"Name": "Up Front", "Year": 1994}})
            assert any(hit["ProviderIds"]["GEVI"] == "1951" for hit in title_hits)
            if "IAFD" in wanted:
                both_ids = {"IAFD": DUAL, "GEVI": "1951"}
                for order in (["IAFD", "GEVI"], ["GEVI", "IAFD"]):
                    server.set_provider_order("GEVI movies", order)
                    server.edit(gevi, ProviderIds=both_ids, Overview="", People=[])
                    server.refresh(gevi)
                    saved = wait_for(lambda: (item if (item := server.items()["Up Front (1994)"]).get("Overview") else None),
                                     "metadata refresh with both provider IDs")
                    assert saved["ProviderIds"] == both_ids
                    credits = {(p["Name"], p["Type"]) for p in saved["People"]}
                    if order[0] == "IAFD":
                        assert credits == {("Catalog Test Director", "Director")}
                    else:
                        assert all((actor, "Actor") in credits for actor in gevi_cast)
                        assert ("Catalog Test Director", "Director") not in credits
                print("Both IDs survived refresh and credits followed the library's provider order.", flush=True)
            server.apply(gevi, movie_hit)
            assert "IAFD" not in server.items()["Up Front (1994)"]["ProviderIds"]
        item = items[known] if "IAFD" in wanted else items[disabled]
        saved_ids = item.get("ProviderIds", {})
        for gevi_on, iafd_on in ((False, False), (True, False), (False, True), (True, True)):
            server.request(CONFIG, dict(settings, EnableGevi=gevi_on, EnableIafd=iafd_on))
            fields = server.request(f"/Items/{item['Id']}/ExternalIdInfos")
            keys = [f["Key"] for f in fields if f["Key"] in ("GEVI", "IAFD")]
            assert keys.count("GEVI") == int(gevi_on) and keys.count("IAFD") == int(iafd_on)
            if "IAFD" in wanted:
                assert bool(server.search(item, {"IAFD": FILM})) == iafd_on
                latest = server.request("/Items/" + item["Id"])
                assert latest["ProviderIds"] == saved_ids
                assert any(link["Name"] == "IAFD" for link in latest["ExternalUrls"]) == iafd_on
            if use_live:
                assert bool(server.search(items["Up Front (1994)"], {"GEVI": "1951"})) == gevi_on
        server.request(CONFIG, settings)
        print("Passed combined installation, scan, Identify, and all four live source-switch combinations.", flush=True)

    with server.running():
        server.login()
        restored = server.request(CONFIG)
        assert all(restored[key] == value for key, value in settings.items())
        local_films[0]["overview"] = "Refreshed from the edited test catalog."
        catalog.write_text(json.dumps(local_films))
        items = server.items()
        if use_live:
            scene = items[scene_file]
            server.edit(scene, Name="Awaiting scene refresh")
            server.refresh(scene)
            refreshed = wait_for(lambda: (item if (item := server.items()[scene_file])["Name"] == scene_hit["Name"] else None),
                                 "scene refresh from its saved GEVI ID")
            assert refreshed["ProviderIds"]["GEVI"] == "episode/1951"
            assert any(link["Url"] == base + "episode/1951" for link in refreshed["ExternalUrls"])
        for filename, key, value in [(manual, "IAFD", FILM), ("Up Front (1994)", "GEVI", "1951")]:
            if filename not in items:
                continue
            item = items[filename]
            server.edit(item, Overview="")
            server.refresh(item)
            refreshed = wait_for(lambda: (fresh if (fresh := server.items()[filename]).get("Overview") else None),
                                 "refreshed film overview")
            assert refreshed["ProviderIds"][key] == value
            assert any(link["Name"] == key for link in refreshed["ExternalUrls"])
            if key == "IAFD":
                assert refreshed["Overview"] == local_films[0]["overview"]
        print("Passed restart, refresh, provider-ID persistence and catalog link checks.", flush=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--server", type=Path, required=True, help="Path to the Jellyfin 12.4 server executable")
    parser.add_argument("--ffmpeg", default=shutil.which("ffmpeg"))
    parser.add_argument("--sources", "--plugins", choices=["GEVI", "IAFD"], nargs="+", default=["GEVI", "IAFD"])
    parser.add_argument("--live-gevi", action="store_true", help="Include a live search and film lookup on GEVI")
    parser.add_argument("--live-tmdb", action="store_true", help="Verify TMDb as a fallback after the selected providers")
    options = parser.parse_args()
    with tempfile.TemporaryDirectory(prefix="jellyfin-catalog-test-") as temp:
        folder = Path(temp).resolve()
        try:
            smoke(folder, options)
        except Exception:
            # Keep failure output focused on server diagnostics and omit request credentials.
            log = folder / "console.log"
            if log.exists():
                lines = log.read_text(errors="replace").splitlines()
                errors = [i for i, line in enumerate(lines) if "[ERR]" in line or
                          ("[WRN]" in line and ("GEVI" in line or "IAFD" in line))]
                for i in errors[-8:]:
                    print("\n".join(lines[i:i + 3]))
                print("\n".join(lines[-6:]))
            raise
