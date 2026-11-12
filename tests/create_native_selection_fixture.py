"""Add selection fixtures only to an explicitly isolated artifact copy, never installed samples."""
import os
from pathlib import Path

import NXOpen

root = Path(os.environ["PARTFORGE_NX_SELECTION_FIXTURE_ROOT"]).resolve()
artifacts = Path(__file__).resolve().parents[1] / "artifacts"
if artifacts.resolve() not in root.parents or not root.is_file():
    raise RuntimeError("Selection fixture must be an existing disposable copy below nx_worker/artifacts")
session = NXOpen.Session.GetSession()
part, status = session.Parts.OpenBaseDisplay(str(root))
try:
    assembly = part.ComponentAssembly
    original = assembly.ActiveArrangement
    children = assembly.RootComponent.GetChildren()
    if len(children) < 2:
        raise RuntimeError("Fixture requires at least two root components")
    service = assembly.Arrangements.Create(original, "PartForge_Service")
    assembly.ActiveArrangement = service
    errors = assembly.SuppressComponents([children[0]], [service])
    if errors:
        errors.Dispose()
    assembly.ActiveArrangement = original
    refset = part.CreateReferenceSet()
    refset.SetName("PartForge_Subset")
    print("Native reference-set name: " + refset.Name)
    refset.SetAddComponentsAutomatically(False, False)
    initial_members = refset.AskAllDirectMembers()
    if initial_members:
        refset.RemoveObjectsFromReferenceSet(initial_members)
    refset.AddObjectsToReferenceSet([children[-1]])
    builder = part.Features.CreateBlockFeatureBuilder(None)
    try:
        builder.Type = NXOpen.Features.BlockFeatureBuilder.Types.OriginAndEdgeLengths
        builder.SetOriginAndLengths(NXOpen.Point3d(-10.0, -10.0, -10.0), "5", "5", "5")
        builder.CommitFeature()
    finally:
        builder.Destroy()
    saved = part.Save(NXOpen.BasePart.SaveComponents.FalseValue, NXOpen.BasePart.CloseAfterSave.FalseValue)
    if saved:
        saved.Dispose()
finally:
    if status:
        status.Dispose()
    part.Close(NXOpen.BasePart.CloseWholeTree.TrueValue, NXOpen.BasePart.CloseModified.CloseModified, None)
print("Created disposable arrangement and reference-set selection fixture")
