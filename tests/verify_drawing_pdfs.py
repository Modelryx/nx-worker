"""Validate PDF page counts and physical sizes against retained native drawing evidence."""
import argparse
import json
from pathlib import Path

from pypdf import PdfReader

parser = argparse.ArgumentParser()
parser.add_argument("evidence", type=Path)
args = parser.parse_args()
checks = []
for snapshot_path in args.evidence.glob("*/evidence/pdf/nx.snapshot.json"):
    native = json.loads(snapshot_path.read_text(encoding="utf-8-sig"))
    pdf = snapshot_path.parent / "output" / "drawing.pdf"
    document = PdfReader(pdf)
    sheets = native["drawing_sheets"]
    assert len(document.pages) == len(sheets), (pdf, len(document.pages), len(sheets))
    for page, sheet in zip(document.pages, sheets, strict=True):
        actual = sorted([float(page.mediabox.width) / 72 * 25.4, float(page.mediabox.height) / 72 * 25.4])
        expected = sorted([sheet["width_mm"], sheet["height_mm"]])
        assert all(abs(a - b) < 1.0 for a, b in zip(actual, expected, strict=True)), (actual, expected)
    checks.append({"pdf": str(pdf), "pages": len(document.pages), "native_sizes_match": True})
assert checks, "No qualified native drawing PDFs found"
print(json.dumps(checks, indent=2))
