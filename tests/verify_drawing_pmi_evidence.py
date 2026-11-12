"""Compare native drawing/PMI output and PDF content with generated qualification facts."""

import argparse
import json
import math
import subprocess
from pathlib import Path

from partforge.metadata.engineering_validator import validate_engineering_metadata
from partforge.metadata.validator import validate_part_metadata
from pypdf import PdfReader

parser = argparse.ArgumentParser()
parser.add_argument("evidence", type=Path)
parser.add_argument("--configuration", default="Enhancement")
args = parser.parse_args()
repo = Path(__file__).resolve().parents[2]
expected = json.loads((args.evidence / "expected.json").read_text(encoding="utf-8-sig"))
checks = []


def check(condition, message):
    checks.append({"check": message, "passed": bool(condition)})
    (args.evidence / "semantic-checks.json").write_text(json.dumps(checks, indent=2))
    if not condition:
        raise AssertionError(message)


for document in expected["documents"]:
    directory = args.evidence / Path(document["filename"]).stem
    native = json.loads(
        (directory / "evidence/pdf/nx.snapshot.json").read_text(encoding="utf-8-sig")
    )
    sheets = native["drawing_sheets"]
    check(
        native["document_type"] == "drawing" and len(sheets) == 2,
        "Two native sheets retained in order",
    )
    pdf = PdfReader(directory / "evidence/pdf/output/drawing.pdf")
    check(len(pdf.pages) == 2, "Native PDF retains both sheets")
    for index, truth in enumerate(document["sheets"]):
        page = index + 1
        sheet = sheets[index]
        check(
            sheet["name"] == truth["name"], "Native sheet order matches generated order"
        )
        expected_size = (420.0, 297.0) if page == 1 else (279.4, 215.9)
        check(
            all(
                math.isclose(a, b, abs_tol=0.001)
                for a, b in zip(
                    (sheet["width_mm"], sheet["height_mm"]),
                    expected_size,
                    strict=True,
                )
            ),
            "Metric/inch sheet sizes normalize to physical millimeters",
        )
        check(
            sheet["title_block_attributes"].get("DRAWING_NUMBER")
            == truth["title_value"],
            "Modern title-block value belongs to its native sheet",
        )
        entities = [
            entity for entity in native["drawing_entities"] if entity["page"] == page
        ]
        check(
            any(
                entity["type"] == "note" and entity["text"] == truth["note"]
                for entity in entities
            ),
            "Drawing note has an exact native sheet association",
        )
        scale = 1.0 if document["part_units"] == "metric" else 1.0 / 25.4
        check(
            any(
                entity["type"] == "dimension"
                and math.isclose(
                    entity.get("properties", {}).get("native_computed_size", -1),
                    40.0 * scale,
                    abs_tol=1e-6,
                )
                for entity in entities
            ),
            "Drawing dimension retains its native value and sheet",
        )
        check(
            any(
                entity["type"] == "gdt" and "0.02" in entity["text"]
                for entity in entities
            ),
            "Native drawing GD&T retains tolerance text and sheet",
        )
        text = " ".join(pdf.pages[index].extract_text().split())
        compact = "".join(text.split())
        if linked := document.get("linked_revision"):
            expression = truth["linked_revision_expression"]
            check(
                linked["attribute"] in expression
                and sheet["title_block_attributes"].get("REVISION") == expression
                and any(
                    entity["type"] == "title_block_cell"
                    and (properties := entity.get("properties") or {}).get("label")
                    == "REVISION"
                    and properties.get("native_expression_text") == expression
                    and properties.get("native_evaluated_text") == linked["evaluated"]
                    and properties.get("native_display_text") == linked["evaluated"]
                    for entity in entities
                ),
                "Linked title block retains exact native expression and updated attribute value",
            )
            check(
                linked["evaluated"] in text.split()
                and linked["initial"] not in text.split(),
                "Native PDF contains updated linked revision rather than its initial value",
            )
        check(
            truth["note"] in text and "".join(truth["title_value"].split()) in compact,
            "PDF page contains its own native note and title-block value",
        )
        other = document["sheets"][1 - index]
        check(
            other["note"] not in text
            and "".join(other["title_value"].split()) not in compact,
            "PDF pages do not mix sheet-specific annotations",
        )
        actual_size = [
            float(pdf.pages[index].mediabox.width) / 72 * 25.4,
            float(pdf.pages[index].mediabox.height) / 72 * 25.4,
        ]
        check(
            all(
                abs(a - b) < 1 for a, b in zip(actual_size, expected_size, strict=True)
            ),
            "PDF physical page size matches the native sheet within 1 mm",
        )
    pmi = native["pmi"]
    check(
        any(
            entity["type"] == "Note" and "NATIVE MODEL NOTE" in entity["text"]
            for entity in pmi
        ),
        "Semantic PMI note text is retained",
    )
    dimensions = [entity for entity in pmi if entity["type"] == "Dimension"]
    check(
        any(
            entity["properties"].get("dimension_type") == "Linear"
            and entity["properties"].get("native_dimension_value_unit")
            == ("millimeter" if document["part_units"] == "metric" else "inch")
            and math.isclose(
                entity["properties"].get("native_dimension_value", -1),
                document["native_pmi_length"],
                abs_tol=1e-6,
            )
            for entity in dimensions
        ),
        "Semantic PMI dimension retains native type and nominal value",
    )
    check(
        all(
            entity["text"] and entity["properties"].get("display_instances")
            for entity in dimensions
        ),
        "PMI dimension display text is retained alongside semantic evidence",
    )
    check(
        any(
            entity["type"] == "FeatureControlFrame"
            and entity["properties"].get("characteristic") == "Flatness"
            and any(
                frame["tolerance_text"] == "0.02"
                for frame in entity["properties"].get("frames", [])
            )
            for entity in pmi
        ),
        "PMI flatness frame retains native characteristic and tolerance",
    )
    if advanced := document.get("advanced_pmi"):
        check(
            len(pmi) == document["pmi_count"],
            "All advanced semantic PMI entities retained",
        )
        check(
            any(
                entity["properties"].get("dimension_type") == "Angular"
                and entity["properties"].get("native_dimension_value_unit") == "degree"
                and math.isclose(
                    entity["properties"].get("native_dimension_value", -1),
                    advanced["angle_degrees"],
                    abs_tol=1e-6,
                )
                and any(
                    math.isclose(
                        display.get("dimension", {}).get("native_computed_size", -1),
                        advanced["angle_degrees"],
                        abs_tol=1e-6,
                    )
                    for display in entity["properties"].get("display_instances", [])
                )
                for entity in dimensions
            ),
            "Angular PMI semantic and display values remain degrees in metric and inch parts",
        )
        check(
            any(
                entity["type"] == "Datum"
                and entity["properties"].get("datum_label") == advanced["datum"]
                for entity in pmi
            ),
            "Native datum feature symbol retains its semantic label",
        )
        check(
            any(
                entity["type"] == "FeatureControlFrame"
                and entity["properties"].get("characteristic") == "Position"
                and (frames := entity["properties"].get("frames", []))
                and [frame["tolerance_text"] for frame in frames]
                == advanced["composite_tolerances"]
                and all(
                    frame["native_frame_index"] == index
                    and frame["primary_datum_references"]
                    == [
                        {
                            "label": advanced["datum"],
                            "material_modifier": "RegardlessOfFeatureSize",
                            "free_state": False,
                            "projected": False,
                        }
                    ]
                    and frame["secondary_datum_references"] == []
                    and frame["tertiary_datum_references"] == []
                    for index, frame in enumerate(frames)
                )
                for entity in pmi
            ),
            "Composite position frame retains both ordered tolerances and datum modifiers",
        )
    output = directory / "normalized-validation"
    cli = (
        repo
        / "nx_worker/src/PartForge.NX.Cli/bin"
        / args.configuration
        / "net8.0/PartForge.NX.Cli.dll"
    )
    subprocess.run(
        [
            str(repo / ".local/dotnet/dotnet.exe"),
            str(cli),
            str(directory / "evidence/pdf/nx.snapshot.json"),
            str(output),
        ],
        check=True,
        capture_output=True,
    )
    metadata = json.loads(
        (output / "part-metadata.json").read_text(encoding="utf-8-sig")
    )
    validate_part_metadata(metadata)
    validate_engineering_metadata(metadata)
    check(
        True,
        "Normalized drawing/PMI satisfies authoritative metadata and engineering validators",
    )
print(
    f"PASS: {len(checks)} native semantic/PDF/schema checks; evidence: {args.evidence.resolve()}"
)
