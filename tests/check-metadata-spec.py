"""Validate this worker's sample metadata against the PartMetadata contract of the Modelryx server.

Set MODELRYX_METADATA_SAMPLES to a new directory, run the core tests, then:
    pip install "jsonschema>=4.23,<5"
    python tests/check-metadata-spec.py <samples directory> [part_metadata_v1.json]
Without a schema path the current contract is downloaded from the Modelryx main branch.
"""

import json
import sys
import urllib.request
from pathlib import Path

from jsonschema import Draft202012Validator, FormatChecker

CONTRACT = (
    "https://raw.githubusercontent.com/modelryx/modelryx/main/"
    "server/src/server/modelryx/metadata/schemas/part_metadata_v1.json"
)


def main() -> int:
    samples = sorted(Path(sys.argv[1]).glob("*.json"))
    if not samples:
        print("No sample metadata found. Run the core tests with MODELRYX_METADATA_SAMPLES set.")
        return 1
    if len(sys.argv) > 2:
        schema = json.loads(Path(sys.argv[2]).read_text(encoding="utf-8"))
    else:
        with urllib.request.urlopen(CONTRACT, timeout=30) as response:
            schema = json.load(response)
    validator = Draft202012Validator(schema, format_checker=FormatChecker())
    failed = False
    for path in samples:
        errors = list(validator.iter_errors(json.loads(path.read_text(encoding="utf-8-sig"))))
        print(f"{'FAILED' if errors else 'ok':6} {path.name}")
        for error in errors:
            print(f"       {'.'.join(map(str, error.absolute_path)) or '(root)'}: {error.message[:300]}")
        failed = failed or bool(errors)
    return int(failed)


if __name__ == "__main__":
    sys.exit(main())
