using System.Text.Json;
using Modelryx.NX.Core;

namespace Modelryx.NX.Api;

public sealed record NxLicenseStatus(string Status, string Detail, DateTimeOffset? LastVerifiedAt,
    DateTimeOffset? CheckedAt, IReadOnlyList<NxLicenseFeatureState> Features);

/// <summary>Persist observed licensing, separately from operator qualification. Never acquires a license.</summary>
public sealed class NxLicenseMonitor(IConfiguration configuration)
{
    private readonly object gate = new();
    private readonly string path = Path.Combine(Path.GetFullPath(configuration["Worker:DataDirectory"] ?? "worker-data"), "license-evidence.json");
    private readonly string versionPath = Path.Combine(Path.GetFullPath(configuration["Worker:DataDirectory"] ?? "worker-data"), "nx-version.json");
    private string? nxVersion;
    private bool nxVersionLoaded;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private volatile bool startupCheckDone;

    /// <summary>False until the first license check since start has finished (IV-06).</summary>
    public bool StartupCheckDone => startupCheckDone;
    public void StartupCheckFinished() => startupCheckDone = true;

    public NxLicenseStatus Snapshot => Evaluate(Read(), Required(), DateTimeOffset.UtcNow,
        TimeSpan.FromSeconds(Math.Max(1, configuration.GetValue("Worker:LicenseEvidenceMaxAgeSeconds", 86400))));

    private string[] Required() => (configuration["Worker:NativeLicenseFeatures"] ?? "")
        .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    public void Observe(NxLicenseEvidence? evidence)
    {
        var now = DateTimeOffset.UtcNow;
        var features = evidence?.Features ?? [];
        var required = Required();
        var verified = required.Length > 0 && required.All(name => features.Any(feature =>
            feature.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && feature.Present &&
            (feature.CheckedOut || feature.ReservedInAdapter)));
        Write(new NxLicenseStatus(verified ? "VERIFIED" : "UNVERIFIED",
            verified ? "Required NX features were observed in use during native extraction." :
            required.Length == 0 ? "Configure NativeLicenseFeatures to verify the required license bundle." :
            "Required NX features were not all observed in use during native extraction.",
            verified ? now : null, now, features));
    }

    /// <summary>
    /// The NX release the last native run reported (license probe or job), kept across restarts so
    /// Modelryx can show it in CAD server availability. Null until NX has run on this worker.
    /// </summary>
    public string? NxVersion
    {
        get
        {
            lock (gate)
            {
                if (!nxVersionLoaded)
                {
                    try { nxVersion = File.Exists(versionPath) ? JsonSerializer.Deserialize<NxVersionRecord>(File.ReadAllText(versionPath), JsonOptions)?.NxVersion : null; }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { nxVersion = null; }
                    nxVersionLoaded = true;
                }
                return nxVersion;
            }
        }
    }

    public void RecordNxVersion(string? version)
    {
        if (string.IsNullOrWhiteSpace(version)) return;
        version = version.Trim();
        if (version.Length > 80 || version == NxVersion) return;
        lock (gate)
        {
            nxVersion = version;
            nxVersionLoaded = true;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(versionPath)!);
                File.WriteAllText(versionPath, JsonSerializer.Serialize(new NxVersionRecord(version, DateTimeOffset.UtcNow), JsonOptions));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>"Siemens NX 2406.3000" from the release NX reports; null before NX has run.</summary>
    public static string? DisplayVersion(string? release)
    {
        if (string.IsNullOrWhiteSpace(release)) return null;
        release = release.Trim();
        var text = release.StartsWith("NX", StringComparison.OrdinalIgnoreCase) ? "Siemens " + release : "Siemens NX " + release;
        return text.Length <= 100 ? text : text[..100];
    }

    private sealed record NxVersionRecord(string NxVersion, DateTimeOffset RecordedAt);

    public void ObserveFailure(string message)
    {
        if (!message.Contains("license", StringComparison.OrdinalIgnoreCase) &&
            !message.Contains("licensing", StringComparison.OrdinalIgnoreCase)) return;
        Write(new NxLicenseStatus("ERROR", message, Read()?.LastVerifiedAt, DateTimeOffset.UtcNow, []));
    }

    public static NxLicenseStatus Evaluate(NxLicenseStatus? observed, IReadOnlyList<string> required,
        DateTimeOffset now, TimeSpan maxAge)
    {
        if (observed is null) return new("UNVERIFIED", "No NX license evidence has been recorded.", null, null, []);
        if (observed.Status == "ERROR") return observed;
        if (required.Count == 0 || !required.All(name => observed.Features.Any(feature =>
                feature.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && feature.Present &&
                (feature.CheckedOut || feature.ReservedInAdapter))))
            return observed with { Status = "UNVERIFIED", Detail = "The configured required NX features have not been verified." };
        if (observed.LastVerifiedAt is null || observed.LastVerifiedAt > now || now - observed.LastVerifiedAt > maxAge)
            return observed with { Status = "STALE", Detail = "NX license evidence must be refreshed by native extraction." };
        return observed with { Status = "VERIFIED" };
    }

    private NxLicenseStatus? Read()
    {
        lock (gate)
        {
            try { return File.Exists(path) ? JsonSerializer.Deserialize<NxLicenseStatus>(File.ReadAllText(path), JsonOptions) : null; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return null; }
        }
    }

    private void Write(NxLicenseStatus observation)
    {
        lock (gate)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try { File.WriteAllText(temporary, JsonSerializer.Serialize(observation, JsonOptions)); File.Move(temporary, path, true); }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
    }
}
