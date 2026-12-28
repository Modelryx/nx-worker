"""Dependency-free checks against the actual server bundle boundary."""
import base64
import json
import os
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
    def test_component_bundle_profile_and_geometry(self):
        profile = validate_processing_profile({
            "preferredOutputs": {"assembly": ["component-geometry"]},
            "outputContracts": {"component-geometry": "component-geometry-step-v1"},
        }, ["assembly"], ["component-geometry"])
        self.assertEqual(preferred_worker_outputs("assembly", False, ["component-geometry"], profile), ["component-geometry"])
        with tempfile.TemporaryDirectory() as directory:
            file = Path(directory) / "components.zip"
            manifest = {"geometryUnits": "millimeter", "components": [{
                "file": "part.step", "partId": "prototype", "occurrenceId": "nx-root/left",
                "nodeType": "part", "transformUnits": "millimeter",
                "transform": [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1],
            }]}
            for truncated in (False, True):
                with zipfile.ZipFile(file, "w") as archive:
                    archive.writestr("manifest.json", json.dumps(manifest))
                    archive.writestr("part.step", "ISO-10303-21;\nHEADER;\nENDSEC;\nDATA;\nENDSEC;\n" +
                                     ("" if truncated else "END-ISO-10303-21;"))
                if truncated:
                    with self.assertRaises(RuntimeError):
                        validate_worker_bundle(file, "component-geometry", 100000, 100000, contract="component-geometry-step-v1")
                else:
                    self.assertEqual(len(validate_worker_bundle(file, "component-geometry", 100000, 100000,
                                                               contract="component-geometry-step-v1")["components"]), 1)

    def test_actual_component_api_evidence(self):
        if not (evidence := os.environ.get("MODELRYX_NX_COMPONENT_EVIDENCE")):
            self.skipTest("Set MODELRYX_NX_COMPONENT_EVIDENCE to the archive emitted by the API suite")
        result = validate_worker_bundle(Path(evidence), "component-geometry", 1000000, 1000000,
                                        contract="component-geometry-step-v1")
        self.assertEqual(len(result["components"]), 2)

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
