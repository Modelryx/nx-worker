"""Create new reference-only parts; no existing CAD sources are changed."""
import os
from pathlib import Path
import NXOpen
import NXOpen.Drawings

directory = Path(os.environ["MODELRYX_NX_REFERENCE_FIXTURE_DIRECTORY"]).resolve()
artifacts = Path(__file__).resolve().parents[1] / "artifacts"
if artifacts not in directory.parents or directory.exists():
    raise RuntimeError("Use a new fixture directory within this checkout's artifacts")
directory.mkdir(parents=True)
session = NXOpen.Session.GetSession()
for name, units, length in (
    ("reference-metric.prt", NXOpen.Part.Units.Millimeters, 25.4),
    ("reference-inch.prt", NXOpen.Part.Units.Inches, 1.0),
):
    part = session.Parts.NewDisplay(str(directory / name), units)
    part.Curves.CreateLine(NXOpen.Point3d(-length, 0.0, 0.0), NXOpen.Point3d(length, 0.0, 0.0))
    part.Points.CreatePoint(NXOpen.Point3d(0.0, length, 0.0))
    status = part.Save(NXOpen.BasePart.SaveComponents.FalseValue, NXOpen.BasePart.CloseAfterSave.FalseValue)
    if status: status.Dispose()
    part.Close(NXOpen.BasePart.CloseWholeTree.TrueValue, NXOpen.BasePart.CloseModified.CloseModified, None)
print("Created native reference-only metric/inch fixtures", flush=True)
model, load_status = session.Parts.OpenBaseDisplay(str(directory / "reference-metric.prt"))
if load_status: load_status.Dispose()
model_view = model.ModelingViews.FindObject("Front")
drawing = session.Parts.NewDisplay(str(directory / "related-drawing.prt"), NXOpen.Part.Units.Millimeters)
orientation = NXOpen.Matrix3x3()
orientation.Xx = orientation.Yy = orientation.Zz = 1.0
_, component_status = drawing.ComponentAssembly.AddComponent(str(directory / "reference-metric.prt"), "Entire Part", "MODEL",
    NXOpen.Point3d(0.0, 0.0, 0.0), orientation, 1)
if component_status: component_status.Dispose()
model_view = drawing.ModelingViews.FindObject("Front")
sheet = drawing.DrawingSheets.InsertSheet("Reference drawing", NXOpen.Drawings.DrawingSheet.Unit.Millimeters,
    210.0, 297.0, 1.0, 1.0, NXOpen.Drawings.DrawingSheet.ProjectionAngleType.ThirdAngle)
sheet.Open()
session.ApplicationSwitchImmediate("UG_APP_DRAFTING")
builder = drawing.DraftingViews.CreateBaseViewBuilder(None)
try:
    builder.SelectModelView.SelectedView = model_view
    builder.Placement.Placement.SetValue(None, None, NXOpen.Point3d(100.0, 100.0, 0.0))
    builder.Commit()
finally:
    builder.Destroy()
status = drawing.Save(NXOpen.BasePart.SaveComponents.FalseValue, NXOpen.BasePart.CloseAfterSave.FalseValue)
if status: status.Dispose()
drawing.Close(NXOpen.BasePart.CloseWholeTree.TrueValue, NXOpen.BasePart.CloseModified.CloseModified, None)
print("Created separate drawing with an external model view", flush=True)
