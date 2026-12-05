using Modelryx.NX.Automation;

namespace Modelryx.NX.Adapter;

internal static class NxRuntimeProbe
{
    public static (NxBackendProbe Probe, bool RuntimeConfigured) Read()
    {
        var directory = Environment.GetEnvironmentVariable("MODELRYX_NXOPEN_DIR");
        var nxOpen = string.IsNullOrWhiteSpace(directory) ? null : Path.Combine(directory, "NXOpen.dll");
        var nxUf = string.IsNullOrWhiteSpace(directory) ? null : Path.Combine(directory, "NXOpen.UF.dll");
        var assemblies = nxOpen is not null && nxUf is not null && File.Exists(nxOpen) && File.Exists(nxUf);
        var nativeRequested = string.Equals(Environment.GetEnvironmentVariable("MODELRYX_NX_NATIVE_ENABLED"),
            "true", StringComparison.OrdinalIgnoreCase);
        var ugiiBase = Environment.GetEnvironmentVariable("UGII_BASE_DIR");
        var nxBin = string.IsNullOrWhiteSpace(ugiiBase) ? null : Path.Combine(ugiiBase, "NXBIN");
        var nxRuntimePresent = nxBin is not null && Directory.Exists(nxBin) &&
            File.Exists(Path.Combine(nxBin, "libufun.dll"));
        var nxBinOnPath = nxBin is not null && Environment.GetEnvironmentVariable("PATH")?
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(path => Path.GetFullPath(path).Equals(Path.GetFullPath(nxBin), StringComparison.OrdinalIgnoreCase)) == true;
        var runtimeConfigured = nxRuntimePresent && nxBinOnPath;
        var nativeAttemptEnabled = assemblies && nativeRequested && runtimeConfigured;
        var runtimeDetail = string.IsNullOrWhiteSpace(ugiiBase)
            ? "UGII_BASE_DIR is not configured."
            : !nxRuntimePresent
                ? "UGII_BASE_DIR does not contain NXBIN\\libufun.dll."
                : !nxBinOnPath
                    ? "NXBIN is not present on PATH."
                    : null;
        var probe = new NxBackendProbe(
            nativeAttemptEnabled ? "CONFIGURED_UNQUALIFIED" : assemblies && nativeRequested ? "NX_RUNTIME_NOT_CONFIGURED" :
                assemblies ? "ASSEMBLIES_FOUND_UNVERIFIED" : "NOT_INSTALLED",
            assemblies,
            "UNVERIFIED",
            nativeAttemptEnabled,
            nativeAttemptEnabled
                ? "NXOpen simple-part extraction is enabled for development; startup and licensing remain unqualified."
                : assemblies && nativeRequested
                ? $"NX native processing was requested but the NX runtime is unavailable: {runtimeDetail}"
                : assemblies
                ? "NXOpen assemblies are present, but NX startup, licensing, and extraction are not qualified."
                : "MODELRYX_NXOPEN_DIR does not contain NXOpen.dll and NXOpen.UF.dll.");
        return (probe, runtimeConfigured);
    }
}
