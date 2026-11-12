"""Run with NX run_journal.exe; modifies only a disposable package workspace."""
import os
from pathlib import Path
import NXOpen


root = Path(os.environ["PARTFORGE_NX_ASSEMBLY_ATTRIBUTE_ROOT"]).resolve()
if not root.is_file():
    raise RuntimeError("Assembly fixture root does not exist: " + str(root))

session = NXOpen.Session.GetSession()
part, load_status = session.Parts.OpenBaseDisplay(str(root))
try:
    root_component = part.ComponentAssembly.RootComponent
    children = root_component.GetChildren()
    if not children:
        raise RuntimeError("Assembly fixture has no component occurrences")
    children[0].SetUserAttribute(
        "PARTFORGE_OCCURRENCE_NOTE", -1, "fixture-placement-only", NXOpen.Update.Option.Now
    )
    part.SetUserAttribute(
        "PARTFORGE_ASSEMBLY_NOTE", -1, "fixture-root-only", NXOpen.Update.Option.Now
    )
    save_status = part.Save(
        NXOpen.BasePart.SaveComponents.FalseValue, NXOpen.BasePart.CloseAfterSave.FalseValue
    )
    if save_status:
        save_status.Dispose()
finally:
    if load_status:
        load_status.Dispose()
    part.Close(NXOpen.BasePart.CloseWholeTree.TrueValue, NXOpen.BasePart.CloseModified.CloseModified, None)

print("Added disposable occurrence attribute to " + str(root))
