#!/usr/bin/env python3
"""Package the two Release builds, their artwork and a Jellyfin catalog."""

import argparse
from datetime import datetime, timezone
import hashlib
import json
from pathlib import Path
import re
from urllib.parse import urlsplit
import xml.etree.ElementTree as ET
import zipfile

ROOT = Path(__file__).resolve().parents[1]


def json_bytes(value):
    return (json.dumps(value, indent=2) + "\n").encode()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--base-url", default="http://127.0.0.1:8765",
                        help="HTTP(S) URL where the Jellyfin server can reach the output directory")
    parser.add_argument("--output", type=Path, default=ROOT / "artifacts")
    parser.add_argument("--expected-tag", help="Require the source version to match this release tag")
    args = parser.parse_args()
    base_url = args.base_url.rstrip("/")
    url = urlsplit(base_url)
    if url.scheme not in ("http", "https") or not url.hostname or url.username or url.password or url.query or url.fragment:
        parser.error("--base-url must be an absolute HTTP(S) directory URL")
    args.output.mkdir(exist_ok=True, parents=True)
    props = ET.parse(ROOT / "Directory.Build.props")
    version = props.findtext(".//Version")
    if not version or not re.fullmatch(r"\d+\.\d+\.\d+\.\d+", version):
        parser.error("Version must have four numeric components")
    tag = "v" + version.removesuffix(".0")
    if args.expected_tag is not None and args.expected_tag != tag:
        parser.error(f"Tag {args.expected_tag} does not match the source version {version} (expected {tag})")
    abi = props.findtext(".//JellyfinVersion") + ".0"
    framework = props.findtext(".//TargetFramework")
    notes = props.findtext(".//PackageReleaseNotes") or f"Release {version}."
    stamp = datetime.now(timezone.utc).isoformat(timespec="seconds")
    icon = (ROOT / "assets" / "catalog.png").read_bytes()
    (args.output / "catalog.png").write_bytes(icon)
    manifest = []
    for name in ("GEVI", "IAFD"):
        assembly = "Jellyfin.Plugin." + name
        project = ROOT / "src" / assembly
        guid = re.search(r'const string PluginId = "([0-9a-f-]{36})"', (project / "Plugin.cs").read_text()).group(1)
        description = ET.parse(project / (assembly + ".csproj")).findtext(".//Description")
        entry = dict(guid=guid, name=name, description=description, overview=description,
                     category="Metadata", owner="lylespears")
        dlls = [assembly + ".dll", "Jellyfin.MovieMetadata.Core.dll", "HtmlAgilityPack.dll"]
        meta = dict(entry, version=version, targetAbi=abi, assemblies=dlls, imagePath="catalog.png")
        files = {dll: (project / "bin" / "Release" / framework / dll).read_bytes() for dll in dlls}
        files["catalog.png"] = icon
        files["meta.json"] = json_bytes(meta)
        files["HtmlAgilityPack-LICENSE.txt"] = (ROOT / "third-party" / "HtmlAgilityPack-LICENSE.txt").read_bytes()
        archive = args.output / f"{assembly}_{version}.zip"
        with zipfile.ZipFile(archive, "w") as bundle:
            for file_name, data in files.items():
                info = zipfile.ZipInfo(file_name, (2026, 1, 1, 0, 0, 0))
                info.compress_type = zipfile.ZIP_DEFLATED
                info.external_attr = 0o100644 << 16
                bundle.writestr(info, data)
        digest = hashlib.md5(archive.read_bytes(), usedforsecurity=False).hexdigest()
        entry["imageUrl"] = f"{base_url}/catalog.png"
        entry["versions"] = [dict(version=version, targetAbi=abi, timestamp=stamp,
                                  sourceUrl=f"{base_url}/{archive.name}", checksum=digest,
                                  changelog=notes)]
        manifest.append(entry)
        print(archive)
    (args.output / "manifest.json").write_bytes(json_bytes(manifest))


if __name__ == "__main__":
    main()
