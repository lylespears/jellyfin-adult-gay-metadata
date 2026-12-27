#!/usr/bin/env python3
"""Migrate real v1 packages and saved movie IDs on a disposable Jellyfin 12.4 server."""

import argparse
from contextlib import contextmanager
from functools import partial
import hashlib
from http.server import SimpleHTTPRequestHandler, ThreadingHTTPServer
import json
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
from threading import Thread
from urllib.parse import quote, urlencode
from uuid import UUID
import zipfile

from server_smoke import CONFIG, FILM, PLUGIN_ID, PLUGIN_NAME, ROOT, Server, wait_for

OLD_GEVI_ID = "9391f50e-8844-4e1a-bbdb-b7ac2fea74bc"


@contextmanager
def candidate_catalog(root, public_url):
    if public_url:
        yield public_url
        return

    class Files(SimpleHTTPRequestHandler):
        def log_message(self, *args):
            pass

    site = root / "catalog"
    with ThreadingHTTPServer(("127.0.0.1", 0), partial(Files, directory=str(site))) as http:
        base = f"http://127.0.0.1:{http.server_port}"
        subprocess.run([sys.executable, str(ROOT / "scripts/package.py"), "--base-url", base, "--output", str(site)], check=True)
        worker = Thread(target=http.serve_forever, daemon=True)
        worker.start()
        try:
            yield base + "/manifest.json"
        finally:
            http.shutdown()
            worker.join()


def run_update_task(server):
    task = next(t for t in server.request("/ScheduledTasks") if t["Key"] == "PluginUpdates")
    url = "/ScheduledTasks/" + task["Id"]
    wait_for(lambda: server.request(url)["State"] == "Idle", "idle updater")
    previous = (server.request(url).get("LastExecutionResult") or {}).get("EndTimeUtc")
    server.request("/ScheduledTasks/Running/" + task["Id"], method="POST")

    def finished():
        status = server.request(url)
        last = status.get("LastExecutionResult") or {}
        return last if status["State"] == "Idle" and last.get("EndTimeUtc") not in (None, previous) else None

    assert wait_for(finished, "native package update")["Status"] == "Completed"


def migrate(root, args, feed):
    server = Server(root, args)
    previous = set(args.previous_plugins)
    remove_early = "GEVI" in previous and args.remove_gevi_before_restart
    legacy = json.loads((args.previous / "manifest.json").read_text())
    for name in previous:
        entry = next(p for p in legacy if p["name"] == name)
        version = entry["versions"][0]
        archive = args.previous / version["sourceUrl"].rsplit("/", 1)[1]
        assert version["version"].startswith("1.") and hashlib.md5(archive.read_bytes(), usedforsecurity=False).hexdigest() == version["checksum"]
        with zipfile.ZipFile(archive) as package:
            package.extractall(root / "data/plugins" / (name + "_" + version["version"]))

    ids = {k: v for k, v in (("GEVI", "1951"), ("IAFD", FILM)) if k in previous}
    filename = "Previously identified (1994)"
    path = root / "my-iafd-films.json"
    path.write_text(json.dumps([dict(id=FILM, title="Previously identified", year=1994)]))
    order = [key for key in ("IAFD", "GEVI") if key in previous]
    subprocess.run([args.ffmpeg, "-v", "error", "-f", "lavfi", "-i", "color=size=32x32:duration=1:rate=1",
                    "-c:v", "mpeg4", str(root / "silent.mkv")], check=True)
    with server.running():
        server.request("/Startup/User")
        server.request("/Startup/User", {"Name": "catalog-test", "Password": server.password})
        server.request("/Startup/Complete", method="POST")
        server.login()
        if "IAFD" in previous:
            server.request(CONFIG, dict(CatalogFile=str(path), EnableWebsiteLookup=False))
        server.add_library("Movies", [filename], [])
        server.request("/Library/Refresh", method="POST")
        item = wait_for(lambda: server.items().get(filename), "legacy movie")
        server.edit(item, ProviderIds=ids)
        server.set_provider_order("Movies", order)
        server.request("/Repositories", [dict(Name=PLUGIN_NAME, Url=feed, Enabled=True)])
        [package] = server.request("/Packages")
        assert package["name"] == PLUGIN_NAME and UUID(package["guid"]) == UUID(PLUGIN_ID)
        if "IAFD" in previous:
            run_update_task(server)
        else:
            query = urlencode(dict(assemblyGuid=PLUGIN_ID, repositoryUrl=feed))
            server.request("/Packages/Installed/" + quote(PLUGIN_NAME) + "?" + query, method="POST")
        if remove_early:
            server.request("/Plugins/" + OLD_GEVI_ID, method="DELETE")

    with server.running():
        server.login()
        active = [p for p in server.request("/Plugins") if p["Status"] == "Active" and UUID(p["Id"]) == UUID(PLUGIN_ID)]
        assert [p["Name"] for p in active] == [PLUGIN_NAME], active
        config = server.request(CONFIG)
        assert config["StandaloneGeviActive"] == ("GEVI" in previous and not remove_early)
        if remove_early:
            # The old GEVI folder is already gone. Select the desired sources as in the setup guide.
            server.request(CONFIG, dict(config, EnableGevi=True, EnableIafd="IAFD" in previous))
            config = server.request(CONFIG)
        assert config["EnableIafd"] == ("IAFD" in previous) and config["EnableGevi"] == ("GEVI" in previous), config
        if "IAFD" in previous:
            assert config["CatalogFile"] == str(path) and not config["EnableWebsiteLookup"]
            assert len(server.search(item, {"IAFD": FILM})) == 1
        fields = server.request(f"/Items/{item['Id']}/ExternalIdInfos")
        assert sorted(f["Key"] for f in fields if f["Key"] in ("IAFD", "GEVI")) == sorted(previous)
        if "GEVI" in previous:
            if args.live_gevi:
                assert len(server.search(item, {"GEVI": "https://gayeroticvideoindex.com/video/1951"})) == 1
            if not remove_early:
                server.request("/Plugins/" + OLD_GEVI_ID, method="DELETE")

    with server.running():
        server.login()
        active = {p["Name"] for p in server.request("/Plugins") if p["Status"] == "Active"}
        assert active.intersection({"GEVI", "IAFD", PLUGIN_NAME}) == {PLUGIN_NAME}
        config = server.request(CONFIG)
        assert not config["StandaloneGeviActive"]
        assert config["EnableIafd"] == ("IAFD" in previous) and config["EnableGevi"] == ("GEVI" in previous)
        options = next(v for v in server.request("/Library/VirtualFolders") if v["Name"] == "Movies")["LibraryOptions"]
        movie_options = next(t for t in options["TypeOptions"] if t["Type"] == "Movie")
        assert movie_options["MetadataFetcherOrder"] == movie_options["MetadataFetchers"] == order
        assert server.items()[filename]["ProviderIds"] == ids
        if args.live_gevi and "GEVI" in previous:
            assert len(server.search(item, {"GEVI": "https://gayeroticvideoindex.com/video/1951"})) == 1
        server.request(CONFIG, dict(config, EnableGevi=False, EnableIafd=False))
        assert not any(f["Key"] in ("GEVI", "IAFD") for f in server.request(f"/Items/{item['Id']}/ExternalIdInfos"))
        assert server.items()[filename]["ProviderIds"] == ids
        print(f"Migrated {' + '.join(sorted(previous))} to one active plugin with saved IDs and library order.", flush=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--server", required=True, type=Path)
    parser.add_argument("--ffmpeg", default=shutil.which("ffmpeg"))
    parser.add_argument("--previous", required=True, type=Path, help="Directory containing the v1 manifest and its ZIPs")
    parser.add_argument("--previous-plugins", choices=["GEVI", "IAFD"], nargs="+", default=["GEVI", "IAFD"])
    parser.add_argument("--remove-gevi-before-restart", action="store_true", help="Remove standalone GEVI before starting the combined plugin")
    parser.add_argument("--catalog-url", help="Use a public catalog instead of serving the local candidate")
    parser.add_argument("--live-gevi", action="store_true", help="Verify one live GEVI match before and after standalone removal")
    options = parser.parse_args()
    with tempfile.TemporaryDirectory(prefix="jellyfin-plugin-migration-") as tmp:
        root = Path(tmp)
        with candidate_catalog(root, options.catalog_url) as url:
            migrate(root, options, url)
