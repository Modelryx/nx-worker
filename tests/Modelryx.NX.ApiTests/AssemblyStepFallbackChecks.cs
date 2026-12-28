using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Modelryx.NX.Api;

internal static class AssemblyStepFallbackChecks
{
    private sealed record Case(string Name, string Mode = "test-assembly-bundle", bool Components = true,
        bool Supported = true, bool FailComponents = false, bool Omit = false, bool Required = true,
        bool RequireComponents = false, bool Production = false, bool Qualified = true, bool StepQualified = true,
        bool Enabled = true, bool Configured = true, bool Conflict = false, bool InvalidGlb = false, bool Success = true, bool Root = true);

    public static async Task RunAsync(string directory, IConfiguration configuration, IConfiguration converterSettings,
        CadJobRequest request, byte[] source, byte[] components, byte[] omitted, byte[] whole)
    {
        void Check(bool value, string message) { if (!value) throw new Exception("Assembly STEP fallback: " + message); }
        Check(NativeCapabilities.PreferredOutputs(true, assemblyQualified: true, assemblyStepGlbQualified: true)["assembly"]
            .SequenceEqual(["glb"]), "root-only GLB capability does not advertise component geometry");
        Check(!NativeCapabilities.AssemblyStepGlbAvailable(true, true, true, true, false, true) &&
            !NativeCapabilities.AssemblyStepGlbAvailable(true, true, true, false, true, true) &&
            !NativeCapabilities.AssemblyStepGlbAvailable(true, false, true, true, true, true) &&
            !NativeCapabilities.AssemblyStepGlbAvailable(false, false, false, false, false, true) &&
            NativeCapabilities.AssemblyStepGlbAvailable(false, false, true, false, false, true) &&
            !NativeCapabilities.AssemblyStepGlbAvailable(false, false, true, false, false, false),
            "qualification, assembly STEP export and explicit enablement gate production fallback");

        foreach (var test in new[] {
            new Case("promoted", "test-assembly-promoted"),
            new Case("unsupported-converter", Supported: false),
            new Case("converter-failure", FailComponents: true),
            new Case("incomplete-bindings", Omit: true),
            new Case("component-preferred", Root: false),
            new Case("step-only", Components: false),
            new Case("production-step-only", Components: false, Production: true),
            new Case("unqualified", Components: false, Production: true, Qualified: false, Success: false),
            new Case("unqualified-step", Components: false, Production: true, StepQualified: false, Success: false),
            new Case("disabled", Components: false, Enabled: false, Success: false),
            new Case("no-step-required", "test-assembly-no-step", Success: false),
            new Case("no-step-preferred", "test-assembly-no-step", Required: false, Success: false),
            new Case("invalid-step", "test-assembly-invalid-step", Success: false),
            new Case("invalid-converter-output", "test-assembly-promoted", InvalidGlb: true, Success: false),
            new Case("conflicting-root", "test-assembly-promoted", Conflict: true, Success: false),
            new Case("conflicting-preferred", "test-assembly-promoted", Required: false, Conflict: true, Success: false),
            new Case("unconfigured-required", "test-assembly-promoted", Configured: false, Success: false),
            new Case("unconfigured-preferred", "test-assembly-promoted", Required: false, Configured: false, Success: false),
            new Case("required-components", "test-assembly-promoted", RequireComponents: true, Success: false)
        })
        {
            var id = Guid.NewGuid();
            var settings = new ConfigurationBuilder().AddConfiguration(configuration).AddInMemoryCollection(
                new Dictionary<string, string?> {
                    ["Worker:DataDirectory"] = Path.Combine(directory, "assembly-step-" + test.Name),
                    ["Worker:NativeTimeoutSeconds"] = "15",
                    ["Worker:AssemblyGlbEnabled"] = test.Components.ToString(),
                    ["Worker:AssemblyGlbQualified"] = "true",
                    ["Worker:AssemblyStepGlbEnabled"] = test.Enabled.ToString(),
                    ["Worker:AssemblyStepGlbQualified"] = test.Qualified.ToString(),
                    ["Worker:AssemblyStepExportQualified"] = test.StepQualified.ToString(),
                    ["Worker:NativeProcessingQualified"] = test.Production.ToString(),
                    ["Worker:AssemblyProcessingQualified"] = "true",
                    ["Worker:AllowUnqualifiedAdapter"] = "true"
                }).Build();
            var store = new JobStore(settings); store.Load();
            await store.CreateAsync(request with { JobId = id, DocumentKind = "assembly",
                Configuration = new ConfigurationContract(test.Mode),
                RequiredOutputs = test.RequireComponents ? ["native-snapshot", "model-preview", "glb", "component-geometry"] :
                    test.Required ? ["native-snapshot", "model-preview", "glb"] : ["native-snapshot", "model-preview"],
                PreferredOutputs = test.Required ? [] : ["glb"] }, new MemoryStream(source), CancellationToken.None);
            var handler = new StepWorkerHandler(test.Omit ? omitted : components, supportsComponents: test.Supported,
                stepGlb: test.InvalidGlb ? [1, 2, 3] : test.Conflict ? components : whole, failComponents: test.FailComponents);
            using var http = new HttpClient(handler);
            var converter = test.Configured ? converterSettings : new ConfigurationBuilder().Build();
            using var processor = new JobProcessor(new JobQueue(), store, new JobCancellationRegistry(),
                new StepWorkerClient(http, converter), settings, new WorkerMetrics(), NullLogger<JobProcessor>.Instance);
            await processor.StartAsync(CancellationToken.None);
            try
            {
                var until = DateTimeOffset.UtcNow.AddSeconds(30);
                while (DateTimeOffset.UtcNow < until && store.Get(id)?.State is not
                    (JobState.ReadyToPublish or JobState.Partial or JobState.Failed or JobState.Expired)) await Task.Delay(30);
                var job = store.Get(id)!;
                var output = Path.Combine(store.DirectoryFor(id), "output");
                if (test.Success)
                {
                    Check(job.State == JobState.Partial, $"{test.Name}: {job.State}, {job.Error?.Message}");
                    var artifact = job.Result!.Outputs.Single(item => item.Role == "glb");
                    var navigation = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(output, "model-preview.json")))!;
                    var items = navigation["items"]!.AsArray();
                    Check(items.Count == 3, test.Name + " retains native child navigation");
                    if (test.Root)
                    {
                        Check(artifact.Provenance?["conversion"] == "assembly-step-to-glb-fallback" &&
                            artifact.Provenance?["binding_scope"] == "assembly-root" && artifact.Provenance?["source_role"] == "step",
                            test.Name + " publishes root fallback provenance");
                        Check(items.Count(item => item?["renderOccurrenceIds"] is not null) == 1 &&
                            items.Single(item => item?["renderOccurrenceIds"] is not null)!["occurrenceId"]!.GetValue<string>() ==
                            navigation["rootOccurrenceId"]!.GetValue<string>(), test.Name + " binds only the root");
                        Check(job.Result.Warnings.Any(w => w.Contains("per-component selection is unavailable")),
                            test.Name + " discloses reduced selection");
                    }
                    else Check(artifact.Provenance?["conversion"] == "component-step-to-glb" &&
                        handler.Requests.Count(path => path == "POST api/v1/jobs") == 1, "valid component conversion stays preferred");
                    Check(job.Result.Outputs.All(item => item.Role is not ("step" or "component-bundle" or "component-geometry")),
                        test.Name + " does not expose intermediate outputs");
                }
                else
                {
                    Check(job.State == (test.Required ? JobState.Failed : JobState.Partial),
                        $"{test.Name}: {job.State}, {job.Error?.Message}");
                    Check(job.Result?.Outputs.All(item => item.Role != "glb") != false, test.Name + " never publishes rejected GLB");
                    if (!test.RequireComponents) Check(!File.Exists(Path.Combine(output, "model.glb")), test.Name + " cleans rejected GLB");
                }
                var adapterRequest = JsonNode.Parse(await File.ReadAllTextAsync(
                    Path.Combine(store.DirectoryFor(id), "workspace", "adapter-request.json")))!;
                var requestedStep = adapterRequest["requestedOutputs"]!.AsArray().Any(role => role!.GetValue<string>() == "step");
                Check(requestedStep == (test.Enabled && (!test.Production || test.Qualified && test.StepQualified)),
                    test.Name + " requests STEP only when fallback is authorized");
                Check(test.Configured || handler.Requests.Count == 0, test.Name + " does not contact an unconfigured converter");
            }
            finally { await processor.StopAsync(CancellationToken.None); }
        }
        foreach (var cancel in new[] { true, false })
        {
            var id = Guid.NewGuid();
            var settings = new ConfigurationBuilder().AddConfiguration(configuration).AddInMemoryCollection(
                new Dictionary<string, string?> {
                    ["Worker:DataDirectory"] = Path.Combine(directory, "assembly-step-stop-" + cancel),
                    ["Worker:NativeTimeoutSeconds"] = "15", ["Worker:AssemblyGlbEnabled"] = "true",
                    ["Worker:AssemblyStepGlbEnabled"] = "true", ["Worker:AllowUnqualifiedAdapter"] = "true"
                }).Build();
            var store = new JobStore(settings); store.Load();
            await store.CreateAsync(request with { JobId = id, DocumentKind = "assembly",
                Configuration = new ConfigurationContract("test-assembly-bundle"),
                RequiredOutputs = ["native-snapshot"], PreferredOutputs = ["glb"],
                ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(cancel ? 60 : 8) }, new MemoryStream(source), CancellationToken.None);
            var handler = new StepWorkerHandler(components, stepGlb: whole, componentDelay: TimeSpan.FromSeconds(30));
            using var http = new HttpClient(handler);
            var cancellations = new JobCancellationRegistry();
            using var processor = new JobProcessor(new JobQueue(), store, cancellations, new StepWorkerClient(http, converterSettings),
                settings, new WorkerMetrics(), NullLogger<JobProcessor>.Instance);
            await processor.StartAsync(CancellationToken.None);
            try
            {
                await handler.ComponentStarted.Task.WaitAsync(TimeSpan.FromSeconds(20));
                if (cancel) await store.RequestCancellationAsync(id, () => cancellations.Cancel(id));
                var until = DateTimeOffset.UtcNow.AddSeconds(20);
                while (DateTimeOffset.UtcNow < until && store.Get(id)?.State is not
                    (JobState.Cancelled or JobState.Expired or JobState.Failed or JobState.Partial)) await Task.Delay(30);
                var job = store.Get(id)!;
                Check((cancel ? job.State == JobState.Cancelled : job.State == JobState.Failed && job.Error?.Code == "NX_ADAPTER_TIMEOUT") && job.Result is null &&
                    handler.Requests.Count(path => path == "POST api/v1/jobs") == 1 &&
                    !File.Exists(Path.Combine(store.DirectoryFor(id), "output", "model.glb")),
                    $"stopped component conversion must not retry STEP or publish output: {job.State}, {job.Error?.Message}");
            }
            finally { await processor.StopAsync(CancellationToken.None); }
        }
        Console.WriteLine("PASS: 21 assembly STEP fallback orchestration, qualification and cancellation/expiry cases.");
    }
}
