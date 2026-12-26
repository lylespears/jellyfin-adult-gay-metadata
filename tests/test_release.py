import hashlib
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
import xml.etree.ElementTree as ET
from zipfile import ZipFile

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "scripts"))
from publish_release import merge_catalog


class ReleaseTests(unittest.TestCase):
    def test_both_install_archives_and_catalog_serve_the_same_png(self):
        dist = ROOT / "artifacts"
        icon = (ROOT / "assets" / "catalog.png").read_bytes()
        self.assertTrue(icon.startswith(b"\x89PNG\r\n\x1a\n"))
        self.assertEqual((dist / "catalog.png").read_bytes(), icon)
        catalog = json.loads((dist / "manifest.json").read_text())
        self.assertEqual({entry["name"] for entry in catalog}, {"GEVI", "IAFD"})
        expected_version = ET.parse(ROOT / "Directory.Build.props").findtext(".//Version")
        for entry in catalog:
            version = entry["versions"][0]
            self.assertEqual(version["version"], expected_version)
            base, name = version["sourceUrl"].rsplit("/", 1)
            self.assertEqual(entry["imageUrl"], base + "/catalog.png")
            archive = dist / name
            self.assertEqual(hashlib.md5(archive.read_bytes(), usedforsecurity=False).hexdigest(), version["checksum"])
            with ZipFile(archive) as package:
                meta = json.loads(package.read("meta.json"))
                self.assertEqual(meta["guid"], entry["guid"])
                self.assertEqual(meta["version"], expected_version)
                self.assertEqual(package.read(meta["imagePath"]), icon)
                self.assertTrue(set(meta["assemblies"]).issubset(package.namelist()))

    def test_catalog_keeps_previous_versions_and_new_artwork_on_retry(self):
        old = {"guid": "a", "versions": [{"version": "1.0.2.0", "checksum": "older"}]}
        other = {"guid": "b", "versions": [{"version": "1.0.0.0"}]}
        new = {"guid": "a", "imageUrl": "new.png", "versions": [{"version": "1.0.10.0", "checksum": "newer"}]}
        merged = merge_catalog([old, other], [new])
        self.assertEqual(merged[0]["versions"], [*new["versions"], *old["versions"]])
        self.assertEqual(merged[0]["imageUrl"], "new.png")
        self.assertEqual(merged[1], other)
        self.assertEqual(merge_catalog(merged, [new]), merged)

    def test_mismatched_release_tag_fails_before_packaging(self):
        with tempfile.TemporaryDirectory() as output:
            result = subprocess.run([sys.executable, str(ROOT / "scripts/package.py"), "--expected-tag", "v0.0.0",
                                     "--output", output], capture_output=True, text=True)
            self.assertNotEqual(result.returncode, 0)
            self.assertIn("does not match", result.stderr)
            self.assertFalse(list(Path(output).iterdir()))
