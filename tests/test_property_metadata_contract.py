"""Check NX goldens and optional SDK-free property evidence against the server contract."""

import json
import os
from pathlib import Path

import pytest
from jsonschema import Draft202012Validator, FormatChecker


def test_property_metadata_matches_server_schema():
    worker = Path(__file__).resolve().parents[1]
    server_root = Path(os.environ.get("MODELRYX_SERVER_ROOT", worker.parent.parent / "Modelryx"))
    schema_path = server_root / "server/src/server/modelryx/metadata/schemas/part_metadata_v1.json"
    if not schema_path.is_file():
        pytest.skip("Set MODELRYX_SERVER_ROOT to validate against the server checkout")
    validator = Draft202012Validator(json.loads(schema_path.read_text()), format_checker=FormatChecker())
    paths = list((worker / "fixtures/golden").glob("*.part-metadata.json"))
    if evidence := os.environ.get("MODELRYX_NX_PROPERTY_EVIDENCE"):
        evidence_paths = list(Path(evidence).glob("*.json"))
        assert evidence_paths, "Run the SDK-free core suite to generate property evidence first"
        paths.extend(evidence_paths)
    assert paths
    for path in paths:
        errors = list(validator.iter_errors(json.loads(path.read_text())))
        assert not errors, f"{path.name}: {errors[0].message}"
