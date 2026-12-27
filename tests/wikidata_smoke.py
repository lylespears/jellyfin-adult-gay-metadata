#!/usr/bin/env python3
"""Test the managed public Wikidata index on disposable Jellyfin 12.4, without a user catalog."""

import argparse
import json
from pathlib import Path
import shutil
import subprocess
import tempfile
from urllib.error import HTTPError

from server_smoke import CONFIG, PLUGIN_NAME, ROOT, Server, wait_for


UP_FRONT = "Up Front (1994)"
BOYS = "Boys in the Sand - Casey Donovan (1971)"
FILMS = {
    UP_FRONT: ("Up Front", 1994, "b97aa74c-1285-4852-af36-9c6fb8044689"),
    BOYS: ("Boys in the Sand", 1971, "3c3b0fc3-7b8a-4352-bea8-c7dee442ebd6"),
}
BOYS_IDS = {"Tmdb": "154123", "Imdb": "tt0181990"}
WRONG_YEAR = "Up Front (2004)"
SCENE = "Ennio Guardi & Justin Conway Raw (2013)"
EXISTING = "Collection reel A"
CONFIRMED_SCENE = "Collection reel B"
DISABLED = "Collection reel C"
IMDB_ONLY = "Collection reel D"


def run_scheduled_task(server, key):
    task = next(t for t in server.request("/ScheduledTasks") if t["Key"] == key)
    status_path = "/ScheduledTasks/" + task["Id"]
    wait_for(lambda: server.request(status_path)["State"] == "Idle", key + " idle")
    before = (server.request(status_path).get("LastExecutionResult") or {}).get("EndTimeUtc")
    server.request("/ScheduledTasks/Running/" + task["Id"], method="POST")

    def finished():
        current = server.request(status_path)
        last = current.get("LastExecutionResult") or {}
        if current["State"] == "Idle" and last.get("EndTimeUtc") not in (None, before):
            return last
        return None

    result = wait_for(finished, key, 150)
    assert result["Status"] == "Completed", (key, result.get("ErrorMessage"), result.get("LongErrorMessage"))


def preserved_metadata(item):
    return {key: item.get(key) for key in ("Name", "ProductionYear", "Overview", "People", "Studios", "Genres", "Tags")}


def iafd_links(item):
    return [link["Url"] for link in item.get("ExternalUrls", []) if link["Name"] == "IAFD"]


def smoke(root, args):
    server = Server(root, args, install_bundle=True)
    subprocess.run([args.ffmpeg, "-v", "error", "-f", "lavfi", "-i", "color=size=32x32:duration=1:rate=1",
                    "-c:v", "mpeg4", str(root / "silent.mkv")], check=True)
    package_version = json.loads((ROOT / "artifacts" / "manifest.json").read_text())[0]["versions"][0]["version"]
    with server.running():
        server.request("/Startup/User")
        server.request("/Startup/User", {"Name": "catalog-test", "Password": server.password})
        server.request("/Startup/Complete", method="POST")
        server.login()
        active = [p for p in server.request("/Plugins") if p["Name"] == PLUGIN_NAME and p["Status"] == "Active"]
        assert [p["Version"] for p in active] == [package_version]
        config = server.request(CONFIG)
        assert config["EnableIafd"] and config["EnableWikidataIndex"] and not config["CatalogFile"]
        server.request(CONFIG, dict(config, EnableWebsiteLookup=False))
        assert not list(root.rglob("iafd-catalog.json"))
        run_scheduled_task(server, "GayMovieMetadataWikidata")
        [cache_path] = root.rglob("wikidata-films-v1.json")
        cache = json.loads(cache_path.read_text())
        assert cache["Count"] == len(cache["Rows"]) > 0
        print(f"Jellyfin downloaded {cache['Count']} Wikidata films with plugin {package_version}.", flush=True)

        server.add_library("Existing copies", [EXISTING, CONFIRMED_SCENE, IMDB_ONLY], [])
        server.add_library("Downloader disabled", [DISABLED], [])
        run_scheduled_task(server, "RefreshLibrary")
        items = server.items()
        imported_ids = {"Tmdb": "0154123", "Imdb": "TT0181990"}
        existing_ids = dict(imported_ids, Collection="shelf-A")
        numeric_id = {"Imdb": "0181990"}
        scene_ids = dict(BOYS_IDS, GEVI="episode/1951")
        server.edit(items[EXISTING], Name="Library edition", Overview="A synopsis supplied by the library.",
                    ProductionYear=1971, ProviderIds=existing_ids, Genres=["Library genre"], Tags=["Preserved tag"],
                    Studios=[{"Name": "Library studio"}], People=[{"Name": "Existing actor", "Role": "Lead", "Type": "Actor"}])
        server.edit(items[CONFIRMED_SCENE], ProviderIds=scene_ids)
        server.edit(items[DISABLED], ProviderIds=BOYS_IDS)
        server.edit(items[IMDB_ONLY], Name="Numeric IMDb edition", ProviderIds=numeric_id)
        detail_path = "/Items/" + items[EXISTING]["Id"]
        original = server.request(detail_path)
        before = preserved_metadata(original)
        assert original["ProviderIds"] == existing_ids and not iafd_links(original)
        assert (before["Name"], before["ProductionYear"], before["Overview"]) == (
            "Library edition", 1971, "A synopsis supplied by the library.")
        assert [(p["Name"], p["Type"], p.get("Role")) for p in before["People"]] == [("Existing actor", "Actor", "Lead")]
        assert [studio["Name"] for studio in before["Studios"]] == ["Library studio"]
        assert before["Genres"] == ["Library genre"] and before["Tags"] == ["Preserved tag"]

        server.set_provider_order("Existing copies", ["IAFD"])
        server.add_library("Public film examples", [*FILMS, WRONG_YEAR, SCENE], ["IAFD"])
        run_scheduled_task(server, "RefreshLibrary")
        items = server.items()
        for filename, (title, year, iafd_id) in FILMS.items():
            movie = items[filename]
            assert (movie["Name"], movie["ProductionYear"], movie["ProviderIds"].get("IAFD")) == (title, year, iafd_id), filename
            assert iafd_links(movie) == ["https://www.iafd.com/title.rme/id=" + iafd_id], filename
            hits = server.smart_search(movie, "IAFD", "Filename")
            assert [(h["SearchProviderName"], h["ProviderIds"]["IAFD"]) for h in hits] == [("IAFD", iafd_id)], filename
        assert {p["Name"] for p in items[BOYS]["People"]} >= {"Casey Donovan", "Wakefield Poole"}
        for filename in (WRONG_YEAR, SCENE, CONFIRMED_SCENE, DISABLED):
            movie = items[filename]
            assert "IAFD" not in movie["ProviderIds"] and not iafd_links(movie), filename
            assert not server.smart_search(movie, "IAFD", "Filename"), filename
        assert items[CONFIRMED_SCENE]["ProviderIds"] == scene_ids
        assert items[DISABLED]["ProviderIds"] == BOYS_IDS
        print("Scheduled scan and manual filename search agreed on both films, the wrong year, and the scene controls.", flush=True)

        film_id = FILMS[BOYS][2]
        numeric_movie = items[IMDB_ONLY]
        assert numeric_movie["ProviderIds"] == dict(numeric_id, IAFD=film_id) and numeric_movie["Name"] == "Numeric IMDb edition"
        [numeric_hit] = server.smart_search(numeric_movie, "IAFD", "Filename")
        assert numeric_hit["ProviderIds"] == dict(numeric_id, IAFD=film_id)
        linked_ids = dict(existing_ids, IAFD=film_id)
        scanned = server.request(detail_path)
        assert scanned["ProviderIds"] == linked_ids and preserved_metadata(scanned) == before
        assert iafd_links(scanned) == ["https://www.iafd.com/title.rme/id=" + film_id]
        # Recreate the initial state so native Identify and Apply must save the ID themselves.
        server.edit(scanned, ProviderIds=existing_ids)
        pending = server.request(detail_path)
        assert pending["ProviderIds"] == existing_ids and preserved_metadata(pending) == before
        [hit] = server.smart_search(pending, "IAFD", "Filename")
        assert hit["SearchProviderName"] == "IAFD" and hit["ProviderIds"] == dict(imported_ids, IAFD=film_id)
        server.apply(pending, hit)
        applied = server.request(detail_path)
        assert applied["ProviderIds"] == linked_ids and preserved_metadata(applied) == before
        assert iafd_links(applied) == iafd_links(scanned) and not list(root.rglob("iafd-catalog.json"))
        print("Scan and native Identify Apply each added only the verified IAFD link to the previously identified movie.", flush=True)

        for changed_ids in ({"Collection": "shelf-A"}, {"Collection": "shelf-A", "Tmdb": "775", "Imdb": "tt0000417"}):
            server.edit(applied, ProviderIds=linked_ids)
            [typed] = server.search(applied, {"IAFD": "https://www.iafd.com/title.rme/id=" + film_id})
            assert typed["SearchProviderName"] == "IAFD" and typed["ProviderIds"] == dict(imported_ids, IAFD=film_id)
            # Another edit removes or replaces the film IDs while the native Identify dialog is open.
            server.edit(applied, ProviderIds=changed_ids)
            try:
                server.apply(applied, typed)
            except HTTPError as error:
                assert error.code == 409, error.code
            else:
                raise AssertionError("Stale native Identify result was accepted.")
            latest = server.request(detail_path)
            assert latest["ProviderIds"] == changed_ids and preserved_metadata(latest) == before and not iafd_links(latest)
        print("Imported ID spellings were preserved, and stale typed-URL results returned HTTP 409 without changing the item.", flush=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--server", type=Path, required=True, help="Path to the Jellyfin 12.4 executable")
    parser.add_argument("--ffmpeg", default=shutil.which("ffmpeg"))
    options = parser.parse_args()
    with tempfile.TemporaryDirectory(prefix="jellyfin-wikidata-test-") as temp:
        folder = Path(temp).resolve()
        try:
            smoke(folder, options)
        except Exception:
            log = folder / "console.log"
            if log.exists():
                lines = log.read_text(errors="replace").splitlines()
                print("\n".join(line for line in lines if "Wikidata" in line or "previously identified movies" in line))
            raise
