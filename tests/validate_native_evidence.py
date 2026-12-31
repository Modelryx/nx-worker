"""Check normalized native snapshots with the authoritative server metadata validators."""
import argparse
import json
import subprocess
from pathlib import Path

from modelryx.metadata.engineering_validator import validate_engineering_metadata
from modelryx.metadata.version2 import validate_part_metadata_v2

parser = argparse.ArgumentParser()
parser.add_argument("evidence", type=Path)
parser.add_argument("--configuration", default="Enhancement")
args = parser.parse_args()
worker_root = Path(__file__).resolve().parents[1]
cli = worker_root / "src/Modelryx.NX.Cli/bin" / args.configuration / "net8.0/Modelryx.NX.Cli.dll"
snapshots = list(args.evidence.glob("**/nx.snapshot.json"))
assert snapshots, "No native snapshot evidence found"
for index, snapshot in enumerate(snapshots):
    output = args.evidence / "normalized-validation" / str(index)
    subprocess.run(["dotnet", str(cli), str(snapshot), str(output)], check=True, capture_output=True)
    document = json.loads((output / "part-metadata.json").read_text(encoding="utf-8-sig"))
    validate_part_metadata_v2(document)
    validate_engineering_metadata(document)
print(f"Validated {len(snapshots)} native snapshots with the authoritative schema and engineering validator")
