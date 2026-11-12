"""Run with NX run_journal.exe; writes only a new fixture in the supplied directory."""
import os
from pathlib import Path
import NXOpen

directory = Path(os.environ["PARTFORGE_NX_TEST_FIXTURE_DIRECTORY"]).resolve()
directory.mkdir(parents=True, exist_ok=True)
session = NXOpen.Session.GetSession()
for name, units, lengths in (
    ("inch-block.prt", NXOpen.Part.Units.Inches, ("1", "2", "3")),
    ("metric-block.prt", NXOpen.Part.Units.Millimeters, ("25.4", "50.8", "76.2")),
):
    output = directory / name
    if output.exists():
        raise RuntimeError("Refusing to overwrite fixture: " + str(output))
    part = session.Parts.NewDisplay(str(output), units)
    builder = part.Features.CreateBlockFeatureBuilder(None)
    try:
        builder.Type = NXOpen.Features.BlockFeatureBuilder.Types.OriginAndEdgeLengths
        builder.SetOriginAndLengths(NXOpen.Point3d(0.0, 0.0, 0.0), *lengths)
        builder.CommitFeature()
    finally:
        builder.Destroy()
    status = part.Save(NXOpen.BasePart.SaveComponents.FalseValue, NXOpen.BasePart.CloseAfterSave.FalseValue)
    if status:
        status.Dispose()
    part.Close(NXOpen.BasePart.CloseWholeTree.TrueValue, NXOpen.BasePart.CloseModified.CloseModified, None)
    print("Created " + str(output))
