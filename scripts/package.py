#!/usr/bin/env python3
"""Package the two Release builds for manual or private Jellyfin catalog installation."""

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
    args = parser.parse_args()
    base_url = args.base_url.rstrip("/")
    url = urlsplit(base_url)
    if url.scheme not in ("http", "https") or not url.hostname or url.username or url.password or url.query or url.fragment:
        parser.error("--base-url must be an absolute HTTP(S) directory URL")
    args.output.mkdir(exist_ok=True, parents=True)
    props = ET.parse(ROOT / "Directory.Build.props")
    version = props.findtext(".//Version")
    abi = props.findtext(".//JellyfinVersion") + ".0"
    framework = props.findtext(".//TargetFramework")
    stamp = datetime.now(timezone.utc).isoformat(timespec="seconds")
    manifest = []
    for name in ("GEVI", "IAFD"):
        assembly = "Jellyfin.Plugin." + name
        project = ROOT / "src" / assembly
        guid = re.search(r'const string PluginId = "([0-9a-f-]{36})"', (project / "Plugin.cs").read_text()).group(1)
        description = ET.parse(project / (assembly + ".csproj")).findtext(".//Description")
        entry = dict(guid=guid, name=name, description=description, overview=description,
                     category="Metadata", owner="lylespears")
        dlls = [assembly + ".dll", "Jellyfin.MovieMetadata.Core.dll", "HtmlAgilityPack.dll"]
        meta = dict(entry, version=version, targetAbi=abi, assemblies=dlls)
        files = {dll: (project / "bin" / "Release" / framework / dll).read_bytes() for dll in dlls}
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
        entry["versions"] = [dict(version=version, targetAbi=abi, timestamp=stamp,
                                  sourceUrl=f"{base_url}/{archive.name}", checksum=digest,
                                  changelog="Initial Jellyfin 12.4 movie metadata provider.")]
        manifest.append(entry)
        print(archive)
    (args.output / "manifest.json").write_bytes(json_bytes(manifest))


if __name__ == "__main__":
    main()
