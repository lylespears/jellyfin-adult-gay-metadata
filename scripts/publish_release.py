"""Publish the tested build and its catalog together when GitHub receives a version tag."""

import json
import os
from pathlib import Path
import subprocess
import tempfile

from package import json_bytes


def version_key(version):
    return tuple(map(int, version["version"].split(".")))


def merge_catalog(previous, current):
    # Only advertise current packages. IAFD 1.x shares the bundle's GUID but
    # cannot serve as an older version of the combined product.
    history = {(entry["guid"], entry["name"]): entry for entry in previous}
    entries = []
    for entry in current:
        prior = history.get((entry["guid"], entry["name"]), {})
        versions = {v["version"]: v for v in prior.get("versions", [])}
        versions.update({v["version"]: v for v in entry["versions"]})
        entries.append({
            **prior, **entry, "versions": sorted(versions.values(), key=version_key, reverse=True)
        })
    return entries


def get_release(repo, tag=None):
    command = ["gh", "release", "view", "--repo", repo, "--json", "tagName,isDraft,assets"]
    if tag is not None:
        command.append(tag)
    response = subprocess.run(command, capture_output=True, text=True)
    if response.returncode == 0:
        return json.loads(response.stdout)
    if "release not found" in response.stderr.lower() or "(HTTP 404)" in response.stderr:
        return None
    raise RuntimeError(response.stderr.strip())


def publish():
    repo = os.environ["GITHUB_REPOSITORY"]
    tag = os.environ["GITHUB_REF_NAME"]
    dist = Path("artifacts")
    current = json.loads((dist / "manifest.json").read_text())
    archives = [dist / e["versions"][0]["sourceUrl"].rsplit("/", 1)[1] for e in current]
    files = [*archives, dist / "catalog.png"]
    if not all(p.is_file() for p in files):
        raise FileNotFoundError("The tested release packages or catalog artwork are missing.")

    existing = get_release(repo, tag)
    if existing and not existing["isDraft"]:
        uploaded = {asset["name"] for asset in existing["assets"] if asset["state"] == "uploaded"}
        if not {"manifest.json", *(p.name for p in files)}.issubset(uploaded):
            raise RuntimeError(f"Published release {tag} is missing catalog assets.")
        print(f"Release {tag} is already published.")
        return

    def release(*args):
        subprocess.run(["gh", "release", *args, "--repo", repo], check=True)

    with tempfile.TemporaryDirectory() as directory:
        temp = Path(directory)
        manifest = temp / "manifest.json"
        latest = get_release(repo)
        previous = []
        if latest:
            release("download", latest["tagName"], "--pattern", "manifest.json", "--output", str(manifest))
            previous = json.loads(manifest.read_text())
        manifest.write_bytes(json_bytes(merge_catalog(previous, current)))

        if not existing:
            notes = temp / "notes.md"
            notes.write_text(current[0]["versions"][0]["changelog"] + "\n\n"
                             + f"[Jellyfin catalog](https://github.com/{repo}/releases/latest/download/manifest.json)"
                             + f" · [Setup guide](https://github.com/{repo}/blob/{tag}/README.md)\n")
            release("create", tag, "--draft", "--verify-tag", "--title", f"Gay Movie Metadata {tag}",
                    "--notes-file", str(notes))
        # Retrying an interrupted draft completes its attachments before the catalog goes live.
        release("upload", tag, *map(str, files), str(manifest), "--clobber")
        newest = max(version_key(v) for entry in current for v in entry["versions"])
        prior_versions = (version_key(v) for entry in previous for v in entry["versions"])
        promote = newest >= max(prior_versions, default=())
        release("edit", tag, "--draft=false", "--latest=" + str(promote).lower())


if __name__ == "__main__":
    publish()
