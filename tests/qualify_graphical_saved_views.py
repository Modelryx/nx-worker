"""Run from NX Tools > Journal > Play against a private graphical-request.json.

This qualifies the native graphics API; it does not certify the standalone worker transport.
"""
import hashlib
import json
import os
from pathlib import Path

import NXOpen
import NXOpen.Gateway

workspace = Path(os.environ["UGII_TMP_DIR"]).resolve()
artifacts = (Path(__file__).resolve().parents[1] / "artifacts").resolve()
if artifacts not in workspace.parents:
    raise RuntimeError("Use a private workspace inside this checkout's artifacts")
request = json.loads((workspace / "graphical-request.json").read_text(encoding="utf-8-sig"))
source = (workspace / request["source"]).resolve()
if workspace not in source.parents or source.suffix.lower() != ".prt":
    raise RuntimeError("Use only the private copied native source")
session = NXOpen.Session.GetSession()
if list(session.Parts):
    raise RuntimeError("Use the empty test-owned NX session; user documents must stay untouched")
before = hashlib.sha256(source.read_bytes()).hexdigest()
part, status = session.Parts.OpenBaseDisplay(str(source))
if status:
    status.Dispose()
session.ApplicationSwitchImmediate("UG_APP_MODELING")
work = part.ModelingViews.WorkView
original = (work.Matrix, work.Origin, work.Scale)
output = workspace / "graphical-saved-views"
output.mkdir()
views, failures = [], []
for index, view in enumerate(sorted(part.ModelingViews, key=lambda item: item.Name)):
    if view.Tag == work.Tag:
        continue
    builder = None
    try:
        work.SetRotationTranslationScale(view.Matrix, view.Origin, view.Scale)
        work.Fit()
        file = "view-%04d.png" % (index + 1)
        builder = part.Views.CreateImageExportBuilder()
        builder.RegionMode = False
        builder.FileFormat = NXOpen.Gateway.ImageExportBuilder.FileFormats.Png
        builder.BackgroundOption = NXOpen.Gateway.ImageExportBuilder.BackgroundOptions.Original
        builder.FileName = str(output / file)
        builder.Commit()
        views.append({"file": file, "viewName": view.Name, "viewType": "saved"})
    except Exception as error:
        failures.append({"viewName": view.Name, "error": str(error)})
    finally:
        if builder:
            builder.Destroy()
work.SetRotationTranslationScale(*original)
after = hashlib.sha256(source.read_bytes()).hexdigest()
manifest = {"views": views, "failures": failures, "discoveryComplete": True,
    "nxRelease": session.ReleaseNumber, "isBatch": bool(session.IsBatch), "sourceSha256Before": before,
    "sourceSha256After": after, "sourceUnchanged": before == after,
    "qualificationScope": "interactive-native-image-export"}
(output / "manifest.json").write_text(json.dumps(manifest, indent=2), encoding="utf-8")
