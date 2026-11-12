"""Check normalized native snapshots with the authoritative server metadata validators."""
import argparse
import json
import subprocess
from pathlib import Path

from partforge.metadata.engineering_validator import validate_engineering_metadata
from partforge.metadata.validator import validate_part_metadata

parser = argparse.ArgumentParser()
parser.add_argument("evidence", type=Path)
parser.add_argument("--configuration", default="Enhancement")
args = parser.parse_args()
repo = Path(__file__).resolve().parents[2]
cli = repo / "nx_worker/src/PartForge.NX.Cli/bin" / args.configuration / "net8.0/PartForge.NX.Cli.dll"
snapshots = list(args.evidence.glob("**/nx.snapshot.json"))
assert snapshots, "No native snapshot evidence found"
for index, snapshot in enumerate(snapshots):
    output = args.evidence / "normalized-validation" / str(index)
    subprocess.run([str(repo / ".local/dotnet/dotnet.exe"), str(cli), str(snapshot), str(output)], check=True, capture_output=True)
    document = json.loads((output / "part-metadata.json").read_text(encoding="utf-8-sig"))
    validate_part_metadata(document)
    validate_engineering_metadata(document)
print(f"Validated {len(snapshots)} native snapshots with the authoritative schema and engineering validator")
