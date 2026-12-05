using System.Reflection;
using System.Text.Json;
using Modelryx.NX.Automation;
using Modelryx.NX.Adapter;
using Modelryx.NX.Core;

var json = new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true };
var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "0.1.0";
var (probe, runtimeConfigured) = NxRuntimeProbe.Read();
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
        if (!probe.NativeProcessingAvailable) throw new InvalidOperationException("NX native runtime is unavailable for licensing verification.");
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
            await NxAdapterResultFile.WriteAsync(resultPath, resultJson);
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
