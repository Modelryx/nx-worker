"""Import a STEP into a new derived .prt for opt-in licensed-host round-trip testing."""
import os
from pathlib import Path
import NXOpen

source = Path(os.environ["PARTFORGE_NX_TEST_STEP_INPUT"]).resolve()
output = Path(os.environ["PARTFORGE_NX_TEST_STEP_OUTPUT"]).resolve()
nx = Path(os.environ["UGII_BASE_DIR"])
if not source.is_file() or output.exists() or output.suffix.lower() != ".prt":
    raise RuntimeError("Expected an existing STEP and a new .prt output path")
session = NXOpen.Session.GetSession()
importer = session.DexManager.CreateStep242Importer()
try:
    importer.SettingsFile = str(nx / "TRANSLATORS" / "step242" / "step242ug.def")
    importer.ImportTo = NXOpen.Step242Importer.ImportToOption.NewPart
    importer.FlattenAssembly = True
    importer.FileOpenFlag = False
    importer.ProcessHoldFlag = True
    importer.ObjectTypes.Solids = True
    importer.ObjectTypes.Surfaces = True
    importer.InputFile = str(source)
    importer.OutputFile = str(output)
    importer.Commit()
finally:
    importer.Destroy()
if not output.is_file() or output.stat().st_size == 0:
    raise RuntimeError("NX did not produce the imported part")
print("Imported derived test part: " + str(output))
