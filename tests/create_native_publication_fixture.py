"""Create a synthetic two-placement assembly only in new qualification artifact storage."""

import json
import os
from pathlib import Path

import NXOpen

directory = Path(os.environ["PARTFORGE_NX_PUBLICATION_FIXTURE_DIRECTORY"]).resolve()
artifacts = (Path(__file__).resolve().parents[1] / "artifacts").resolve()
if artifacts not in directory.parents or directory.exists():
    raise RuntimeError(
        "Publication fixtures require a new directory below nx_worker/artifacts"
    )
directory.mkdir(parents=True)
session = NXOpen.Session.GetSession()
child_name = "qualification-block.prt"
root_name = "qualification-assembly.prt"
part = session.Parts.NewDisplay(
    str(directory / child_name), NXOpen.Part.Units.Millimeters
)
builder = part.Features.CreateBlockFeatureBuilder(None)
try:
    builder.Type = NXOpen.Features.BlockFeatureBuilder.Types.OriginAndEdgeLengths
    builder.SetOriginAndLengths(NXOpen.Point3d(0.0, 0.0, 0.0), "10", "20", "30")
    builder.CommitFeature()
finally:
    builder.Destroy()
status = part.Save(
    NXOpen.BasePart.SaveComponents.FalseValue, NXOpen.BasePart.CloseAfterSave.FalseValue
)
if status:
    status.Dispose()
part.Close(
    NXOpen.BasePart.CloseWholeTree.TrueValue,
    NXOpen.BasePart.CloseModified.CloseModified,
    None,
)
root = session.Parts.NewDisplay(
    str(directory / root_name), NXOpen.Part.Units.Millimeters
)
identity = NXOpen.Matrix3x3()
identity.Xx = identity.Yy = identity.Zz = 1.0
placements = []
for index, origin in enumerate(((10.0, -20.0, 30.0), (-40.0, 50.0, 0.0)), 1):
    name = "QUALIFICATION_BLOCK_" + str(index)
    component, load_status = root.ComponentAssembly.AddComponent(
        str(directory / child_name),
        "Entire Part",
        name,
        NXOpen.Point3d(*origin),
        identity,
        -1,
    )
    if load_status:
        load_status.Dispose()
    if component is None:
        raise RuntimeError("NX did not create the synthetic component")
    placements.append(
        {
            "name": name,
            "transform": [
                1,
                0,
                0,
                origin[0],
                0,
                1,
                0,
                origin[1],
                0,
                0,
                1,
                origin[2],
                0,
                0,
                0,
                1,
            ],
        }
    )
status = root.Save(
    NXOpen.BasePart.SaveComponents.FalseValue, NXOpen.BasePart.CloseAfterSave.FalseValue
)
if status:
    status.Dispose()
root.Close(
    NXOpen.BasePart.CloseWholeTree.TrueValue,
    NXOpen.BasePart.CloseModified.CloseModified,
    None,
)
(directory / "fixture.json").write_text(
    json.dumps(
        {
            "root": root_name,
            "child": child_name,
            "placements": placements,
            "provenance": "Generated 10x20x30 mm block; two translated placements; no user CAD inputs",
        },
        indent=2,
    ),
    encoding="utf-8",
)
print("Created synthetic publication fixture: " + str(directory))
