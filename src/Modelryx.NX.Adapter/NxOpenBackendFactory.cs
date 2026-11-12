using Modelryx.NX.Automation;

namespace Modelryx.NX.Adapter;

internal static class NxOpenBackendFactory
{
    public static INxExtractionBackend Create(NxBackendProbe probe)
    {
#if MODELRYX_NXOPEN
        return probe.NativeProcessingAvailable
            ? new NxOpenSimplePartBackend(probe)
            : new UnavailableNxExtractionBackend(probe);
#else
        return new UnavailableNxExtractionBackend(probe with
        {
            Status = probe.AssembliesAvailable ? "ADAPTER_BUILT_WITHOUT_NXOPEN" : probe.Status,
            NativeProcessingAvailable = false,
            Detail = probe.AssembliesAvailable
                ? "Rebuild the adapter with NxOpenDirectory pointing to the Siemens managed assemblies."
                : probe.Detail
        });
#endif
    }
}

