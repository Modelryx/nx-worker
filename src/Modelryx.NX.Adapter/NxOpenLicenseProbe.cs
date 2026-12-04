using Modelryx.NX.Core;

namespace Modelryx.NX.Adapter;

internal static class NxOpenLicenseProbe
{
    public static NxLicenseEvidence Read()
    {
#if MODELRYX_NXOPEN
        return NxOpenSimplePartBackend.CaptureLicenseEvidence(NXOpen.Session.GetSession());
#else
        throw new NotSupportedException("Rebuild the license probe with NXOpen assemblies.");
#endif
    }
}
