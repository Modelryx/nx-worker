"""Dependency-free checks against the actual server bundle boundary."""
import base64
import json
import sys
import tempfile
import unittest
import zipfile
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "Modelryx/server/src/server"))
from modelryx.services.worker_output_bundles import validate_worker_bundle
from modelryx.services.worker_output_policy import (
    preferred_worker_outputs, validate_processing_profile,
)


class RepresentationBundleContractTests(unittest.TestCase):
    def test_saved_views_require_explicit_contract(self):
        profile = validate_processing_profile({
            "preferredOutputs": {"part": ["presentation-representations"]},
            "outputContracts": {"presentation-representations": "saved-views-v1"},
        }, ["part"], ["presentation-representations"])
        self.assertEqual(preferred_worker_outputs("part", False, ["presentation-representations"], profile), ["presentation-representations"])
        with self.assertRaises(ValueError):
            validate_processing_profile({"preferredOutputs": {"part": []}, "outputContracts": {"presentation-representations": "wrong"}}, ["part"], ["presentation-representations"])

    def test_saved_view_png_inventory_and_identity(self):
        png = base64.b64decode("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAusB9Wl2ZpAAAAAASUVORK5CYII=")
        with tempfile.TemporaryDirectory() as directory:
            for mode in ("valid", "truncated", "undeclared", "bad-view", "huge-image", "wrong-contract"):
                with self.subTest(mode=mode):
                    file = Path(directory) / (mode + ".zip")
                    image = png[:-12] if mode == "truncated" else png
                    if mode == "huge-image":
                        image = image[:16] + (9000).to_bytes(4, "big") + image[20:]
                    manifest = {"views": [{"file": "view.png", "viewName": "Front", "viewType": "other" if mode == "bad-view" else "saved"}], "failures": [], "discoveryComplete": True}
                    with zipfile.ZipFile(file, "w") as archive:
                        archive.writestr("manifest.json", json.dumps(manifest))
                        archive.writestr("view.png", image)
                        if mode == "undeclared": archive.writestr("extra.png", png)
                    def validate():
                        return validate_worker_bundle(file, "presentation-representations", 10000, 10000, contract="wrong" if mode == "wrong-contract" else "saved-views-v1")
                    if mode == "valid": self.assertEqual(validate()["views"][0]["viewName"], "Front")
                    else:
                        with self.assertRaises(RuntimeError): validate()


if __name__ == "__main__":
    unittest.main()
