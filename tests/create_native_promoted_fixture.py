"""Promote geometry in a disposable, generated assembly to qualify whole-model STEP fallback."""
import json
import os
from pathlib import Path

import NXOpen

root = Path(os.environ["MODELRYX_NX_PROMOTED_FIXTURE_ROOT"]).resolve()
artifacts = Path(__file__).resolve().parents[1] / "artifacts"
if artifacts.resolve() not in root.parents or not (root.parent / "fixture.json").is_file():
    raise RuntimeError("Promotion fixture must be a generated disposable assembly below artifacts")
session = NXOpen.Session.GetSession()
part, status = session.Parts.OpenBaseDisplay(str(root))
try:
    first = part.ComponentAssembly.RootComponent.GetChildren()[0]
    body = first.FindOccurrence(list(first.Prototype.Bodies)[0])
    builder = part.Features.CreatePromotionBuilder(None)
    try:
        builder.Body.Add(body)
        feature = builder.CommitFeature()
        if not isinstance(feature, NXOpen.Features.Promotion):
            raise RuntimeError("NX did not create a native promotion feature")
    finally:
        builder.Destroy()
    saved = part.Save(NXOpen.BasePart.SaveComponents.FalseValue, NXOpen.BasePart.CloseAfterSave.FalseValue)
    if saved:
        saved.Dispose()
    (root.parent / "promotion-fixture.json").write_text(json.dumps({
        "feature": feature.Name, "occurrence": first.Name,
        "provenance": "Promoted one generated 10x20x30 mm component body into the assembly",
    }, indent=2), encoding="utf-8")
finally:
    if status:
        status.Dispose()
    part.Close(NXOpen.BasePart.CloseWholeTree.TrueValue, NXOpen.BasePart.CloseModified.CloseModified, None)
print("Created native promoted-assembly fixture")
