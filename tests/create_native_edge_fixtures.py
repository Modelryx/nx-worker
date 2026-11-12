"""Create new empty and sheet-only .prt files for incomplete-geometry checks."""
import os
from pathlib import Path
import NXOpen
import NXOpen.UF

directory = Path(os.environ["PARTFORGE_NX_TEST_FIXTURE_DIRECTORY"]).resolve()
directory.mkdir(parents=True, exist_ok=True)
session = NXOpen.Session.GetSession()
uf = NXOpen.UF.UFSession.GetUFSession()
for name in ("empty-part.prt", "sheet-part.prt"):
    selected = os.environ.get("PARTFORGE_NX_TEST_FIXTURE_NAME")
    if selected and selected != name:
        continue
    output = directory / name
    if output.exists():
        raise RuntimeError("Refusing to overwrite fixture: " + str(output))
    part = session.Parts.NewDisplay(str(output), NXOpen.Part.Units.Millimeters)
    if name == "sheet-part.prt":
        line = part.Curves.CreateLine(NXOpen.Point3d(0.0, 0.0, 0.0), NXOpen.Point3d(10.0, 0.0, 0.0))
        sign_type = getattr(NXOpen.UF, "FeatureSigns", None) or getattr(type(uf.Modl), "FeatureSigns", None)
        sign = next((getattr(sign_type, name) for name in dir(sign_type)
                     if name.lower().replace("_", "") == "nullsign"), None)
        if sign is None:
            raise RuntimeError("No null/create sign enum: " + str(dir(sign_type)))
        uf.Modl.CreateExtruded([line.Tag], "0", ["0", "20"], [0.0, 0.0, 0.0], [0.0, 1.0, 0.0], sign)
        bodies = list(part.Bodies)
        if len(bodies) != 1 or bodies[0].IsSolidBody:
            raise RuntimeError("Expected one sheet body")
    status = part.Save(NXOpen.BasePart.SaveComponents.FalseValue, NXOpen.BasePart.CloseAfterSave.FalseValue)
    if status:
        status.Dispose()
    part.Close(NXOpen.BasePart.CloseWholeTree.TrueValue, NXOpen.BasePart.CloseModified.CloseModified, None)
    print("Created " + str(output))
