using Modelryx.NX.Core;
#if MODELRYX_NXOPEN
using NXOpen;
#endif

namespace Modelryx.NX.Adapter;

internal static class NxOpenLicenseProbe
{
    public static NxLicenseEvidence Read()
    {
#if MODELRYX_NXOPEN
        return CaptureLicenseEvidence(Session.GetSession());
#else
        throw new NotSupportedException("Rebuild the license probe with NXOpen assemblies.");
#endif
    }

#if MODELRYX_NXOPEN
    internal static NxLicenseEvidence CaptureLicenseEvidence(Session session)
    {
        var manager = session.LicenseManager;
        var reserved = (manager.GetReservedLicenses(null) ?? [])
            .Where(name => !string.IsNullOrWhiteSpace(name)).Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToArray();
        var required = (Environment.GetEnvironmentVariable("MODELRYX_NX_REQUIRED_LICENSES") ?? string.Empty)
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToArray();
        var reservedSet = reserved.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var features = required.Select(name =>
        {
            var present = manager.CheckPresence(name);
            return new NxLicenseFeatureState(name, present, present && manager.IsCheckedOut(name), reservedSet.Contains(name));
        }).ToArray();
        var status = features.Length == 0
            ? reserved.Length == 0 ? "NO_REQUIRED_FEATURES_CONFIGURED" : "SESSION_LICENSES_OBSERVED"
            : features.All(feature => feature.Present) ? "REQUIRED_FEATURES_PRESENT" : "REQUIRED_FEATURES_MISSING";
        string? release;
        try { release = session.ReleaseNumber; }
        catch (NXException) { release = null; }
        return new NxLicenseEvidence(status, features, reserved, string.IsNullOrWhiteSpace(release) ? null : release.Trim());
    }
#endif
}
