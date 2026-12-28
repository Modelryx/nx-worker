using System.Text.Json;
using System.Text.Json.Nodes;
using System.IO.Compression;
using Modelryx.NX.Automation;
using Modelryx.NX.Core;

if (args.Length == 1 && args[0] == "-nx")
{
    var graphicalRequest = Environment.GetEnvironmentVariable("MODELRYX_NX_GRAPHICAL_REQUEST")
        ?? throw new InvalidDataException("Fake graphical request is missing.");
    await File.WriteAllTextAsync(Path.Combine(Path.GetDirectoryName(graphicalRequest)!, "graphics-launched.txt"), "test-owned process");
    args = ["--request", graphicalRequest];
}
if (args.Length == 2 && args[0] == "--license-probe")
{
    // Lets tests hold the startup probe open, to observe /ready while the worker is starting (IV-06).
    if (int.TryParse(Environment.GetEnvironmentVariable("MODELRYX_FAKE_PROBE_DELAY_MS"), out var probeDelay))
        await Task.Delay(probeDelay);
    var features = (Environment.GetEnvironmentVariable("MODELRYX_NX_REQUIRED_LICENSES") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries)
        .Select(name => new NxLicenseFeatureState(name, true, true, false)).ToArray();
    await File.WriteAllTextAsync(args[1], JsonSerializer.Serialize(new NxLicenseEvidence("REQUIRED_FEATURES_PRESENT", features, [], "NX 2406.3000"),
        new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    return 0;
}
if (args.Length != 2 || args[0] != "--request") return 2;
var request = JsonSerializer.Deserialize<NxAdapterRequest>(await File.ReadAllTextAsync(args[1]),
    new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? throw new InvalidDataException("Missing request.");
if (request.Arrangement == "test-timeout") await Task.Delay(TimeSpan.FromSeconds(10));
if (request.Arrangement == "test-large-stderr") await Console.Error.WriteAsync(new string('e', 200_000));
if (request.Arrangement is "test-diagnostics" or "test-diagnostics-overflow")
{
    var diagnostics = Environment.GetEnvironmentVariable("MODELRYX_NX_DIAGNOSTICS_DIR")
        ?? throw new InvalidOperationException("The adapter diagnostics directory was not configured.");
    if (!Path.GetFullPath(Directory.GetCurrentDirectory()).Equals(Path.GetFullPath(request.WorkspacePath), StringComparison.OrdinalIgnoreCase))
        throw new InvalidOperationException("The adapter working directory is not the job workspace.");
    Directory.CreateDirectory(diagnostics);
    await File.WriteAllTextAsync(Path.Combine(diagnostics, "adapter.log"),
        request.Arrangement == "test-diagnostics-overflow" ? new string('d', 8192) : "workspace-contained diagnostic");
}
var result = await new NxExtractionService(new FakeNxExtractionBackend(), "test-only").ExecuteAsync(request);
if (request.Arrangement == "test-long-result")
    result = result with { Warnings = [new string('x', 6000)] };
if (request.Arrangement == "test-oversized-result")
    result = result with { Warnings = [new string('x', 1_100_000)] };
if (request.Arrangement == "test-partial-without-warning")
    result = result with { Status = NxAdapterStatus.Partial, Warnings = [] };
if (request.Arrangement == "test-invalid-status") result = result with { Status = (NxAdapterStatus)999 };
if (request.Arrangement == "test-no-version") result = result with { AdapterVersion = "" };
if (request.Arrangement == "test-empty-warning") result = result with { Warnings = [""] };
if (request.Arrangement == "test-success-with-error") result = result with { Error = new NxAdapterError("TEST", "bad", false, "test") };
if (request.Arrangement == "test-invalid-error") result = result with { Status = NxAdapterStatus.Partial, Error = new NxAdapterError("", "bad", false, "test") };
if (request.Arrangement == "test-foreign-failure") result = result with { JobId = Guid.NewGuid(), Status = NxAdapterStatus.Failed, Error = new NxAdapterError("TEST", "foreign", true, "test") };
if (request.Arrangement == "test-version-failure") result = result with { ContractVersion = "9.0", Status = NxAdapterStatus.Failed, Error = new NxAdapterError("TEST", "foreign", true, "test") };
if (request.Arrangement == "test-failure-no-error") result = result with { Status = NxAdapterStatus.Failed, Error = null };
if (request.Arrangement == "test-nonportable-output") result = result with { Outputs = result.Outputs.Select(item => item.Role == "step" ? item with { RelativePath = "adapter//output/model.step" } : item).ToArray() };
if (request.Arrangement == "test-oversized-snapshot")
    await File.WriteAllTextAsync(Path.Combine(request.WorkspacePath, request.SnapshotPath), new string('x', 40000));
if (request.Arrangement == "test-mismatched-snapshot")
{
    var snapshotPath = Path.Combine(request.WorkspacePath, request.SnapshotPath);
    var snapshotJson = JsonNode.Parse(await File.ReadAllTextAsync(snapshotPath))!;
    snapshotJson["source_filename"] = "other.prt";
    await File.WriteAllTextAsync(snapshotPath, snapshotJson.ToJsonString());
}
if (request.Arrangement == "test-duplicate")
    result = result with { Outputs = result.Outputs.Concat([result.Outputs.Last()]).ToArray() };
if (request.Arrangement == "test-source-output")
    result = result with { Outputs = result.Outputs.Select(item => item.Role == "step"
        ? item with { RelativePath = request.RootPath } : item).ToArray() };
if (request.Arrangement == "test-unrequested")
    result = result with { Outputs = result.Outputs.Concat([new NxAdapterOutput("glb", "adapter/output/model.glb", "model/gltf-binary")]).ToArray() };
if (request.Arrangement == "test-snapshot-missing")
    result = result with { Outputs = result.Outputs.Where(item => item.Role != "native-snapshot").ToArray() };
if (request.Arrangement == "test-snapshot-path")
    result = result with { Outputs = result.Outputs.Select(item => item.Role == "native-snapshot" ? item with { RelativePath = request.RootPath } : item).ToArray() };
if (request.Arrangement == "test-snapshot-media")
    result = result with { Outputs = result.Outputs.Select(item => item.Role == "native-snapshot" ? item with { MediaType = "text/plain" } : item).ToArray() };
if (request.Arrangement == "test-snapshot-provenance")
    result = result with { Outputs = result.Outputs.Select(item => item.Role == "native-snapshot" ? item with { Provenance = null } : item).ToArray() };
if (request.Arrangement is "test-uppercase-invalid-step" or "test-invalid-preferred-step" or "test-assembly-invalid-step")
{
    await File.WriteAllTextAsync(Path.Combine(request.WorkspacePath, "adapter", "output", "model.step"), "invalid STEP");
    result = result with { Outputs = result.Outputs.Select(item => item.Role == "step" ? item with { Role = "STEP" } : item).ToArray() };
}
var resultJson = JsonSerializer.Serialize(result,
    new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true });
if (request.ResultPath is not null)
    await File.WriteAllTextAsync(Path.Combine(request.WorkspacePath, request.ResultPath), resultJson);
if (request.Arrangement is "test-native-stdout" or "test-large-stderr") Console.WriteLine("native translator progress");
Console.WriteLine(resultJson);
return result.Status == NxAdapterStatus.Failed ? 3 : 0;

internal sealed class FakeNxExtractionBackend : INxExtractionBackend
{
    public NxBackendProbe Probe() => new("TEST_ONLY", true, "TEST_ONLY", true,
        "SDK-free test backend.", "FAKE-NX-SDK-FREE");

    public Task<NxSnapshot> ExtractSnapshotAsync(NxAdapterRequest request, NxAdapterPaths paths,
        CancellationToken cancellationToken = default)
    {
        var snapshot = new NxSnapshot(
        Path.GetFileName(paths.Root), "FAKE-NX-SDK-FREE", "part", "Fake Adapter Part", "FAKE-001", "A",
        "Test-only recorded adapter output", "millimeter",
        new NxPhysical(1000, 600, .0078, 7800, "Steel",
            new Bounds3(new Point3(0, 0, 0), new Point3(10, 10, 10))),
        [], [new NxFeature("feature:1", "EXTRUDE(1)", "EXTRUDE", false)], [], []);
        if (request.Arrangement?.StartsWith("test-assembly-", StringComparison.Ordinal) == true)
        {
            double[] placement = [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1];
            var second = placement.ToArray(); second[3] = 100;
            return Task.FromResult(snapshot with { DocumentType = "assembly", Physical = null, Occurrences = [
                new NxOccurrence("assembly/part-0", "Part 0", "prototype", null, "part.prt", placement, false, true, "loaded"),
                new NxOccurrence("assembly/part-1", "Part 1", "prototype", null, "part.prt", second, false, true, "loaded")
            ] });
        }
        return Task.FromResult(request.Arrangement == "test-incomplete-metadata" ? snapshot with { Physical = null } : snapshot);
    }

    public async Task<IReadOnlyList<NxAdapterOutput>> ExportAsync(NxAdapterRequest request,
        NxAdapterPaths paths, NxSnapshot snapshot, CancellationToken cancellationToken = default)
    {
        var outputs = new List<NxAdapterOutput>();
        if (request.RequestedOutputs.Count == 1 && request.RequestedOutputs[0] is "drawing-representations" or "presentation-representations")
        {
            var role = request.RequestedOutputs[0];
            Directory.CreateDirectory(paths.OutputDirectory);
            var file = Path.Combine(paths.OutputDirectory, role + ".zip");
            using (var archive = ZipFile.Open(file, ZipArchiveMode.Create))
            {
                var manifest = role == "drawing-representations"
                    ? """{"drawings":[{"file":"drawing.pdf","sheetCount":1}],"failures":[],"discoveryComplete":true}"""
                    : """{"views":[{"file":"view.png","viewName":"Front","viewType":"saved"}],"failures":[],"discoveryComplete":true}""";
                using (var writer = new StreamWriter(archive.CreateEntry("manifest.json").Open())) await writer.WriteAsync(manifest);
                if (role == "drawing-representations")
                { using var writer = new StreamWriter(archive.CreateEntry("drawing.pdf").Open()); await writer.WriteAsync("%PDF-1.4\nfixture\n%%EOF"); }
                else
                {
                    using var stream = archive.CreateEntry("view.png").Open();
                    await stream.WriteAsync(Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAusB9Wl2ZpAAAAAASUVORK5CYII="));
                }
            }
            return [new(role, Path.GetRelativePath(paths.Workspace, file).Replace('\\', '/'), "application/zip",
                new Dictionary<string, string> { ["source_role"] = "authoritative-native", ["generator"] = "fake-representations" })];
        }
        if (request.RequestedOutputs.Contains("component-bundle", StringComparer.OrdinalIgnoreCase))
        {
            if (request.Arrangement is "test-assembly-promoted" or "test-assembly-no-step" or "test-assembly-invalid-step")
                throw new NxExportException("NX_EXPORT_UNAVAILABLE", "Promoted geometry cannot use prototype component export.");
            Directory.CreateDirectory(paths.OutputDirectory);
            var file = Path.Combine(paths.OutputDirectory, "component-geometry.zip");
            using (var archive = ZipFile.Open(file, ZipArchiveMode.Create))
            {
                using (var writer = new StreamWriter(archive.CreateEntry("manifest.json").Open()))
                    await writer.WriteAsync(JsonSerializer.Serialize(new { geometryUnits = "millimeter", components = new[] {
                        new { file = "geometry/part.step", occurrenceId = "assembly/part-0", partId = "prototype", nodeType = "part",
                            transformUnits = "millimeter", transform = snapshot.Occurrences[0].Transform },
                        new { file = "geometry/part.step", occurrenceId = "assembly/part-1", partId = "prototype", nodeType = "part",
                            transformUnits = "millimeter", transform = snapshot.Occurrences[1].Transform }
                    } }));
                using var geometry = new StreamWriter(archive.CreateEntry("geometry/part.step").Open());
                await geometry.WriteAsync("ISO-10303-21;\nHEADER;\nENDSEC;\nDATA;\nENDSEC;\nEND-ISO-10303-21;");
            }
            return [new NxAdapterOutput("component-bundle", Path.GetRelativePath(paths.Workspace, file).Replace('\\', '/'),
                "application/zip", new Dictionary<string, string> { ["source_role"] = "authoritative-native", ["generator"] = "test-component-step" })];
        }
        if (request.Arrangement == "test-direct-glb-unavailable" &&
            request.RequestedOutputs.Contains("glb", StringComparer.OrdinalIgnoreCase))
            throw new NxExportException("NX_GLB_EXPORT_FAILED", "Test NX Extended Reality feature unavailable.");
        if (request.Arrangement is "test-direct-glb-available" or "test-direct-glb-conflict" &&
            request.RequestedOutputs.Contains("glb", StringComparer.OrdinalIgnoreCase))
        {
            Directory.CreateDirectory(paths.OutputDirectory);
            var glb = Path.Combine(paths.OutputDirectory, "model.glb");
            var document = JsonNode.Parse("""{"asset":{"version":"2.0"},"scene":0,"scenes":[{"nodes":[0]}],"nodes":[{"mesh":0}],"meshes":[{"primitives":[]}]}""")!;
            if (request.Arrangement == "test-direct-glb-conflict")
                document["nodes"]![0]!["extras"] = JsonNode.Parse("""{"modelryx":{"partId":"wrong","occurrenceId":"wrong"}}""");
            var json = System.Text.Encoding.UTF8.GetBytes(document.ToJsonString());
            Array.Resize(ref json, (json.Length + 3) / 4 * 4);
            for (var i = 0; i < json.Length; i++) if (json[i] == 0) json[i] = (byte)' ';
            using (var writer = new BinaryWriter(File.Create(glb)))
            {
                writer.Write(0x46546c67u); writer.Write(2u); writer.Write((uint)(20 + json.Length));
                writer.Write((uint)json.Length); writer.Write(0x4e4f534au); writer.Write(json);
            }
            return [new NxAdapterOutput("glb", Path.GetRelativePath(paths.Workspace, glb).Replace('\\', '/'),
                "model/gltf-binary", new Dictionary<string, string> { ["source_role"] = "authoritative-native", ["generator"] = "test-nx-glb" })];
        }
        if (request.RequestedOutputs.Contains("step", StringComparer.OrdinalIgnoreCase))
        {
            if (request.Arrangement == "test-assembly-no-step")
                throw new NxExportException("NX_STEP_EXPORT_FAILED", "Assembly STEP unavailable.");
            Directory.CreateDirectory(paths.OutputDirectory);
            var step = Path.Combine(paths.OutputDirectory, "model.step");
            await File.WriteAllTextAsync(step,
                "ISO-10303-21;\nHEADER;\nFILE_DESCRIPTION(('modelryx test'),'2;1');\nENDSEC;\nDATA;\n" +
                (request.Arrangement == "test-direct-glb-unavailable" ? $"/* NX test job {request.JobId} */\n" : "") +
                "ENDSEC;\nEND-ISO-10303-21;\n",
                cancellationToken);
            outputs.Add(new NxAdapterOutput("step",
                Path.GetRelativePath(paths.Workspace, step).Replace('\\', '/'), "model/step",
                new Dictionary<string, string>
                {
                    ["source_role"] = "authoritative-native",
                    ["generator"] = "test-only-fake-nx-step"
                }));
        }
        return outputs;
    }
}


