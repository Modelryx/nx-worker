"""Generate new metric/inch two-solid fixtures with explicit density and a nondefault WCS."""
import os
import ctypes
from pathlib import Path
import NXOpen
import NXOpen.UF

directory = Path(os.environ["PARTFORGE_NX_TEST_FIXTURE_DIRECTORY"]).resolve()
directory.mkdir(parents=True, exist_ok=True)
session = NXOpen.Session.GetSession()
uf = NXOpen.UF.UFSession.GetUFSession()
# NX2506's Python UF wrapper omits SetBodyDensity. Use the installed C API;
# uf_defs.h defines tag_t as unsigned int; uf_modl_types.h defines kg/m units as 4.
native_uf = ctypes.CDLL(str(Path(os.environ["UGII_BASE_DIR"]) / "NXBIN" / "libufun.dll"))
set_density = native_uf.UF_MODL_set_body_density
set_density.argtypes = (ctypes.c_uint, ctypes.c_int, ctypes.c_double)
set_density.restype = ctypes.c_int
for name, units, scale in (
    ("multibody-metric.prt", NXOpen.Part.Units.Millimeters, 1.0),
    ("multibody-inch.prt", NXOpen.Part.Units.Inches, 25.4),
):
    output = directory / name
    if output.exists():
        raise RuntimeError("Refusing to overwrite fixture: " + str(output))
    part = session.Parts.NewDisplay(str(output), units)
    identity = NXOpen.Matrix3x3()
    identity.Xx = identity.Yy = identity.Zz = 1.0
    part.WCS.SetOriginAndMatrix(NXOpen.Point3d(0.0, 0.0, 0.0), identity)
    for origin, lengths, density in (
        ((-5.0, 20.0, 30.0), (10.0, 20.0, 30.0), 1000.0),
        ((100.0, -40.0, 10.0), (20.0, 10.0, 10.0), 8000.0),
    ):
        builder = part.Features.CreateBlockFeatureBuilder(None)
        try:
            builder.Type = NXOpen.Features.BlockFeatureBuilder.Types.OriginAndEdgeLengths
            builder.SetOriginAndLengths(
                NXOpen.Point3d(*(value / scale for value in origin)),
                *(format(value / scale, ".17g") for value in lengths)
            )
            feature = builder.CommitFeature()
            body = feature.GetBodies()[0]
            status = set_density(body.Tag, 4, density)
            if status:
                raise RuntimeError("UF_MODL_set_body_density failed: " + str(status))
        finally:
            builder.Destroy()
    rotation = NXOpen.Matrix3x3()
    rotation.Xy = 1.0
    rotation.Yx = -1.0
    rotation.Zz = 1.0
    part.WCS.SetOriginAndMatrix(NXOpen.Point3d(800.0 / scale, 900.0 / scale, 1000.0 / scale), rotation)
    status = part.Save(NXOpen.BasePart.SaveComponents.FalseValue, NXOpen.BasePart.CloseAfterSave.FalseValue)
    if status:
        status.Dispose()
    part.Close(NXOpen.BasePart.CloseWholeTree.TrueValue, NXOpen.BasePart.CloseModified.CloseModified, None)
    print("Created " + str(output))
