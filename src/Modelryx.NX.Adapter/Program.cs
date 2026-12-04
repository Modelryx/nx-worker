using System.Reflection;
using System.Text.Json;
using Modelryx.NX.Automation;
using Modelryx.NX.Adapter;
using Modelryx.NX.Core;

var json = new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true };
var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "0.1.0";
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
var service = new NxExtractionService(NxOpenBackendFactory.Create(probe), version);

if (args.Length == 1 && args[0] == "--probe")
{
    var reportedProbe = service.Probe();
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        contractVersion = "1.0",
        adapterVersion = version,
        reportedProbe.Status,
        reportedProbe.AssembliesAvailable,
        runtimeConfigured,
        reportedProbe.LicenseStatus,
        reportedProbe.NativeProcessingAvailable,
        reportedProbe.Detail
    }, json));
    return 0;
}
if (args.Length == 2 && args[0] == "--license-probe")
{
    try
    {
        if (!nativeAttemptEnabled) throw new InvalidOperationException("NX native runtime is unavailable for licensing verification.");
        var evidence = NxOpenLicenseProbe.Read();
        var result = Path.GetFullPath(args[1]);
        if (File.Exists(result)) throw new IOException("License probe output already exists.");
        File.WriteAllText(result, JsonSerializer.Serialize(evidence, json));
        return 0;
    }
    catch (Exception error) { Console.Error.WriteLine(error.Message); return 3; }
}
if (args.Length != 2 || args[0] != "--request")
{
    Console.Error.WriteLine("Usage: Modelryx.NX.Adapter --probe | --request <adapter-request.json>");
    return 2;
}

return NxMainThreadContext.Run(async () =>
{
    NxAdapterRequest? request = null;
    try
    {
        request = JsonSerializer.Deserialize<NxAdapterRequest>(await File.ReadAllTextAsync(args[1]), json)
            ?? throw new InvalidDataException("NX adapter request is empty.");
        var paths = AdapterRequestValidator.Validate(request);
        if (request.RequestedOutputs.Contains("drawing-pdf", StringComparer.OrdinalIgnoreCase) && paths.Result is null)
            throw new InvalidDataException("Native drawing PDF requires a resultPath because translator diagnostics may use stdout.");
        var result = await service.ExecuteAsync(request);
        var resultJson = JsonSerializer.Serialize(result, json);
        if (paths.Result is { } resultPath)
        {
            WorkspacePathGuard.RejectLinks(paths.Workspace, resultPath);
            Directory.CreateDirectory(Path.GetDirectoryName(resultPath)!);
            var temporary = resultPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await File.WriteAllTextAsync(temporary, resultJson);
                File.Move(temporary, resultPath, false);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
        Console.WriteLine(resultJson);
        return result.Status == NxAdapterStatus.Failed ? 3 : 0;
    }
    catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
    {
        if (request is null) Console.Error.WriteLine(error.Message);
        else
        {
            var result = new NxAdapterResult("1.0", request.JobId, NxAdapterStatus.Failed, null,
                version, [], [], new NxAdapterError("NX_REQUEST_INVALID", error.Message, false, "validating_request"));
            Console.WriteLine(JsonSerializer.Serialize(result, json));
        }
        return 2;
    }
});

