"""Create new block fixtures with useful native saved cameras before hashing/export."""
import os
from pathlib import Path
import runpy

import NXOpen
import NXOpen.UF

def prepare_cameras(part):
    work = part.ModelingViews.WorkView
    layout = part.Layouts.Current
    for view in list(part.ModelingViews):
        if view.Tag == work.Tag:
            continue
        # NX permits camera edits only while a view is displayed. Fit and save
        # these generated cameras before the worker's immutable hash baseline.
        layout.ReplaceView(work, view, True)
        view.Fit()
        # Batch and desktop viewports differ; leave a margin in this fixture.
        view.SetRotationTranslationScale(view.Matrix, view.Origin, view.Scale * 0.55)
        part.Views.SaveView(view)
        layout.ReplaceView(view, work, False)


runpy.run_path(str(Path(__file__).with_name("create_native_test_block.py")), run_name="__main__")
directory = Path(os.environ["MODELRYX_NX_TEST_FIXTURE_DIRECTORY"]).resolve()
session = NXOpen.Session.GetSession()
for name in ("metric-block.prt", "inch-block.prt"):
    part, status = session.Parts.OpenBaseDisplay(str(directory / name))
    if status:
        status.Dispose()
    prepare_cameras(part)
    status = part.Save(NXOpen.BasePart.SaveComponents.FalseValue, NXOpen.BasePart.CloseAfterSave.FalseValue)
    if status:
        status.Dispose()
    part.Close(NXOpen.BasePart.CloseWholeTree.TrueValue, NXOpen.BasePart.CloseModified.CloseModified, None)

if os.environ.get("MODELRYX_NX_TEST_EXPLOSION") == "true":
    assembly_directory = directory / "assembly"
    os.environ["MODELRYX_NX_PUBLICATION_FIXTURE_DIRECTORY"] = str(assembly_directory)
    runpy.run_path(str(Path(__file__).with_name("create_native_publication_fixture.py")), run_name="__main__")
    if os.environ.get("MODELRYX_NX_TEST_SELECTION") == "true":
        os.environ["MODELRYX_NX_SELECTION_FIXTURE_ROOT"] = str(assembly_directory / "qualification-assembly.prt")
        runpy.run_path(str(Path(__file__).with_name("create_native_selection_fixture.py")), run_name="__main__")
        (directory / "selection-fixture.json").write_text(
            (assembly_directory / "selection-fixture.json").read_text(encoding="utf-8"), encoding="utf-8")
    part, status = session.Parts.OpenBaseDisplay(str(assembly_directory / "qualification-assembly.prt"))
    if status:
        status.Dispose()
    explosion = part.ComponentAssembly.Explosions.Create("Modelryx_Separated")
    component = part.ComponentAssembly.RootComponent.GetChildren()[0]
    NXOpen.UF.UFSession.GetUFSession().Assem.ExplodeComponent(
        explosion.Tag, component.Tag,
        [[1.0, 0.0, 0.0, 120.0], [0.0, 1.0, 0.0, 0.0],
         [0.0, 0.0, 1.0, 0.0], [0.0, 0.0, 0.0, 1.0]])
    prepare_cameras(part)
    status = part.Save(NXOpen.BasePart.SaveComponents.FalseValue, NXOpen.BasePart.CloseAfterSave.FalseValue)
    if status:
        status.Dispose()
    part.Close(NXOpen.BasePart.CloseWholeTree.TrueValue, NXOpen.BasePart.CloseModified.CloseModified, None)
(directory / "graphics-fixture.ready").write_text("Saved cameras prepared\n", encoding="utf-8")
