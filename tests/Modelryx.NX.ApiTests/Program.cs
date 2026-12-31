using System.Security.Cryptography;
using System.Reflection;
using System.IO.Compression;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Modelryx.NX.Api;
using Modelryx.NX.Core;

if (args.Length > 0)
{
    if (args.Length == 2 && args[0] == "--graphical-evidence")
    {
        await GraphicalPublicationChecks.RunAsync(args[1]);
        return;
    }
    if (args.Length != 3 || args[0] != "--native-shutdown")
        throw new ArgumentException("Usage: --native-shutdown <repository-directory> <NX-directory>");
    await NativeShutdownChecks.RunAsync(args[1], args[2]);
    return;
}

static void Assert(bool condition, string message) { if (!condition) throw new Exception($"Assertion failed: {message}"); }
static byte[] MinimalGlb(string? rootPartId = null)
{
    var document = rootPartId is null ? "{\"asset\":{\"version\":\"2.0\"}}" : JsonSerializer.Serialize(new
    {
        asset = new { version = "2.0" }, scene = 0, scenes = new[] { new { nodes = new[] { 0 } } },
        nodes = new[] { new { mesh = 0, extras = new { modelryx = new { partId = rootPartId, occurrenceId = "nx-root" } } } },
        meshes = new[] { new { primitives = new[] { new { attributes = new { POSITION = 0 } } } } },
        accessors = new[] { new { bufferView = 0, componentType = 5126, count = 3, type = "VEC3", min = new[] { 0, 0, 0 }, max = new[] { 1, 1, 0 } } },
        bufferViews = new[] { new { buffer = 0, byteLength = 36 } },
        buffers = new[] { new { byteLength = 36, uri = "data:application/octet-stream;base64," + Convert.ToBase64String(
            new float[] { 0, 0, 0, 1, 0, 0, 0, 1, 0 }.SelectMany(BitConverter.GetBytes).ToArray()) } }
    });
    return PackGlb(document);
}
static byte[] PackGlb(string document)
{
    var json = System.Text.Encoding.UTF8.GetBytes(document);
    Array.Resize(ref json, (json.Length + 3) / 4 * 4);
    for (var index = 0; index < json.Length; index++) if (json[index] == 0) json[index] = (byte)' ';
    using var stream = new MemoryStream();
    using var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true);
    writer.Write(0x46546C67u); writer.Write(2u); writer.Write((uint)(12 + 8 + json.Length));
    writer.Write((uint)json.Length); writer.Write(0x4E4F534Au); writer.Write(json);
    return stream.ToArray();
}
static byte[] AssemblyGlb(bool omitPlacement = false)
{
    var baseline = MinimalGlb("prototype");
    var document = JsonNode.Parse(baseline.AsSpan(20, (int)BitConverter.ToUInt32(baseline, 12)))!;
    var first = document["nodes"]![0]!.DeepClone();
    first["extras"]!["modelryx"]!["occurrenceId"] = "assembly/part-0";
    var second = first.DeepClone();
    second["extras"]!["modelryx"]!["occurrenceId"] = "assembly/part-1";
    second["translation"] = new JsonArray(100, 0, 0);
    document["nodes"] = new JsonArray(first, second, new JsonObject { ["children"] = new JsonArray(0, 1), ["scale"] = new JsonArray(.001, .001, .001) });
    if (omitPlacement) document["nodes"]![2]!["children"] = new JsonArray(0);
    document["scenes"]![0]!["nodes"] = new JsonArray(2);
    document["accessors"]![0]!["max"] = new JsonArray(100, 100, 0);
    document["buffers"]![0]!["uri"] = "data:application/octet-stream;base64," + Convert.ToBase64String(
        new float[] { 0, 0, 0, 100, 0, 0, 0, 100, 0 }.SelectMany(BitConverter.GetBytes).ToArray());
    return PackGlb(document.ToJsonString());
}
{
    var previousSharedKey = Environment.GetEnvironmentVariable("MODELRYX_INTERNAL_WORKER_KEY");
    try
    {
        static IConfiguration KeySettings(string? step, string? worker) => new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["StepWorker:ApiKey"] = step, ["Worker:ApiKey"] = worker }).Build();
        Environment.SetEnvironmentVariable("MODELRYX_INTERNAL_WORKER_KEY", null);
        Assert(StepWorkerClient.StepWorkerKey(KeySettings("step-key", "worker-key")) == "step-key" &&
               StepWorkerClient.StepWorkerKey(KeySettings(null, "worker-key")) == "worker-key" &&
               StepWorkerClient.StepWorkerKey(KeySettings(null, null)) is null,
            "STEP key prefers the dedicated key and keeps the single-key fallback");
        Environment.SetEnvironmentVariable("MODELRYX_INTERNAL_WORKER_KEY", "shared-key");
        Assert(StepWorkerClient.StepWorkerKey(KeySettings("step-key", "worker-key")) == "step-key" &&
               StepWorkerClient.StepWorkerKey(KeySettings("", "worker-key")) == "shared-key",
            "STEP key uses the legacy shared key before the worker key");
    }
    finally { Environment.SetEnvironmentVariable("MODELRYX_INTERNAL_WORKER_KEY", previousSharedKey); }
}
var largeText = new string('x', 9000);
var boundedText = await BoundedStreamReader.ReadAsync(new StringReader(largeText), 5000);
Assert(boundedText.Truncated && boundedText.Text.Length == 5000, "adapter stream is drained with bounded storage");
var completeText = await BoundedStreamReader.ReadAsync(new StringReader(largeText), 10000);
Assert(!completeText.Truncated && completeText.Text == largeText, "adapter results over 4000 characters remain intact");
var boundedQueue = new JobQueue();
var queuedIds = Enumerable.Range(0, 32).Select(_ => Guid.NewGuid()).ToArray();
foreach (var queuedId in queuedIds) await boundedQueue.EnqueueAsync(queuedId, CancellationToken.None);
await boundedQueue.EnqueueAsync(queuedIds[0], CancellationToken.None);
var waitingId = Guid.NewGuid();
using (var cancelledWrite = new CancellationTokenSource())
{
    var blockedWrite = boundedQueue.EnqueueAsync(waitingId, cancelledWrite.Token).AsTask();
    Assert(!blockedWrite.IsCompleted, "full job queue applies backpressure");
    cancelledWrite.Cancel();
    try { await blockedWrite; throw new Exception("Assertion failed: cancelled queue write must fail"); }
    catch (OperationCanceledException) { }
}
await using (var reader = boundedQueue.ReadAllAsync(CancellationToken.None).GetAsyncEnumerator())
{
    Assert(await reader.MoveNextAsync() && reader.Current == queuedIds[0], "queue preserves submission order");
    await boundedQueue.EnqueueAsync(waitingId, CancellationToken.None);
    for (var index = 1; index < queuedIds.Length; index++)
        Assert(await reader.MoveNextAsync() && reader.Current == queuedIds[index], "duplicate queue entry does not change order");
    Assert(await reader.MoveNextAsync() && reader.Current == waitingId, "cancelled pending write can be enqueued again");
}
Assert(NativeCapabilities.DocumentKinds(false).Length == 0 && NativeCapabilities.Features(false).Length == 0,
    "unqualified worker does not advertise native processing");
Assert(NativeCapabilities.DocumentKinds(true).SequenceEqual(["part"]) &&
       NativeCapabilities.Features(true).SequenceEqual(["metadata-v1", "model-preview-v1"]),
    "qualified capabilities remain limited to simple-part metadata and preview");
Assert(NativeCapabilities.OutputRoles(false).Length == 0 &&
       NativeCapabilities.OutputRoles(true).SequenceEqual(["native-snapshot", "part-metadata", "model-preview"]),
    "publication roles are advertised only for qualified production processing");
Assert(!NativeCapabilities.Available(false, true, true) && !NativeCapabilities.Available(true, false, true) &&
       !NativeCapabilities.Available(true, true, false) && NativeCapabilities.Available(true, true, true),
    "native capabilities require an adapter, enabled processing and qualification");
var qualifiedProfile = NativeCapabilities.PreferredOutputs(true, assemblyQualified: true,
    drawingQualified: true, glbQualified: true, drawingPdfEnabled: true);
Assert(qualifiedProfile.Keys.SequenceEqual(["part", "assembly", "drawing"]) &&
       qualifiedProfile["part"].SequenceEqual(["glb"]) && qualifiedProfile["assembly"].Length == 0 &&
       qualifiedProfile["drawing"].SequenceEqual(["drawing-pdf"]) &&
       NativeCapabilities.OutputRoles(true, qualifiedProfile.Values.SelectMany(roles => roles))
           .SequenceEqual(["native-snapshot", "part-metadata", "model-preview", "glb", "drawing-pdf"]),
    "qualified optional roles match the server's per-document processing profile");
Assert(NativeCapabilities.PreferredOutputs(true, assemblyQualified: true, assemblyGlbQualified: true)["assembly"].SequenceEqual(["glb", "component-geometry"]) &&
       !NativeCapabilities.PreferredOutputs(true, assemblyGlbQualified: true).ContainsKey("assembly"),
    "assembly GLB advertisement requires assembly qualification");
Assert(NativeCapabilities.AssemblyGlbAvailable(true, true, true, true, false) &&
       !NativeCapabilities.AssemblyGlbAvailable(true, true, true, false, true) &&
       !NativeCapabilities.AssemblyGlbAvailable(true, false, true, true, true) &&
       !NativeCapabilities.AssemblyGlbAvailable(true, true, false, true, true) &&
       NativeCapabilities.AssemblyGlbAvailable(false, false, true, false, true) &&
       !NativeCapabilities.AssemblyGlbAvailable(false, false, true, false, false),
    "production assembly GLB requires independent qualification; development requires explicit opt-in");
Assert(NativeCapabilities.PreferredOutputs(false, true, true, true, true).Count == 0 &&
       NativeCapabilities.PreferredOutputs(true, drawingPdfEnabled: true).Keys.SequenceEqual(["part"]),
    "optional settings cannot qualify a host or enable drawing publication on their own");
Assert(NativeCapabilities.DevelopmentDocumentKinds(true, true).Contains("drawing") &&
       NativeCapabilities.DevelopmentFeatures(true, true).Contains("drawing-metadata-v1") &&
       NativeCapabilities.DevelopmentDocumentKinds(false, true).Length == 0,
    "development drawing capabilities require both native development availability and drawing enablement");
Assert(!NativeCapabilities.DevelopmentAvailable(false, true, true, false) &&
       !NativeCapabilities.DevelopmentAvailable(true, false, true, false) &&
       !NativeCapabilities.DevelopmentAvailable(true, true, false, false) &&
       !NativeCapabilities.DevelopmentAvailable(true, true, true, true) &&
       NativeCapabilities.DevelopmentAvailable(true, true, true, false) &&
       NativeCapabilities.DevelopmentDocumentKinds(true).SequenceEqual(["part", "assembly"]) &&
       NativeCapabilities.DevelopmentFeatures(true).SequenceEqual(["metadata-v1", "model-preview-v1", "assembly-occurrences-v1", "dependency-discovery-v1"]),
    "development capability disclosure is explicit, narrowly scoped, and never production-qualified");
var root = Path.Combine(Path.GetTempPath(), $"modelryx-nx-api-test-{Guid.NewGuid():N}");
try
{
    var licenseConfiguration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    { ["Worker:DataDirectory"] = Path.Combine(root, "license"), ["Worker:NativeLicenseFeatures"] = "modeling" }).Build();
    var licenseMonitor = new NxLicenseMonitor(licenseConfiguration);
    Assert(licenseMonitor.Snapshot.Status == "UNVERIFIED", "new host has no license evidence");
    licenseMonitor.Observe(new NxLicenseEvidence("REQUIRED_FEATURES_PRESENT", [new("modeling", true, false, false)], []));
    Assert(licenseMonitor.Snapshot.Status == "UNVERIFIED", "available feature alone does not prove checkout");
    licenseMonitor.Observe(new NxLicenseEvidence("REQUIRED_FEATURES_PRESENT", [new("modeling", true, true, false)], []));
    Assert(new NxLicenseMonitor(licenseConfiguration).Snapshot.Status == "VERIFIED", "observed checkout survives restart");
    Assert(NxLicenseMonitor.Evaluate(licenseMonitor.Snapshot, ["translator"], DateTimeOffset.UtcNow, TimeSpan.FromHours(1)).Status == "UNVERIFIED",
        "changing the required feature bundle invalidates old evidence");
    Assert(NxLicenseMonitor.Evaluate(licenseMonitor.Snapshot, ["modeling"], DateTimeOffset.UtcNow.AddDays(2), TimeSpan.FromHours(1)).Status == "STALE",
        "old evidence cannot certify readiness");
    licenseMonitor.ObserveFailure("NX license checkout failed");
    Assert(licenseMonitor.Snapshot.Status == "ERROR", "a later native license failure invalidates success");
    Assert(licenseMonitor.NxVersion is null, "no NX version before NX has run");
    licenseMonitor.RecordNxVersion("  NX 2406.3000 ");
    Assert(new NxLicenseMonitor(licenseConfiguration).NxVersion == "NX 2406.3000", "the NX release survives restart");
    Assert(NxLicenseMonitor.DisplayVersion("NX 2406.3000") == "Siemens NX 2406.3000" &&
           NxLicenseMonitor.DisplayVersion("2412") == "Siemens NX 2412" && NxLicenseMonitor.DisplayVersion(null) is null,
        "NX version display text");
    var publishMethod = typeof(JobStore).GetMethod("PublishDirectoryAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
    Task Publish(string from, string to, CancellationToken token, Action<string, string> move) =>
        (Task)publishMethod.Invoke(null, [from, to, token, move])!;
    var publicationSource = Path.Combine(root, "publish-source");
    var publicationTarget = Path.Combine(root, "publish-target");
    Directory.CreateDirectory(publicationSource);
    await File.WriteAllTextAsync(Path.Combine(publicationSource, "source.upload"), "preserve source");
    var renameAttempts = 0;
    await Publish(publicationSource, publicationTarget, CancellationToken.None, (from, to) =>
    {
        if (++renameAttempts < 3) throw new IOException("transient directory lock", unchecked((int)0x80070005));
        Directory.Move(from, to);
    });
    Assert(renameAttempts == 3 && !Directory.Exists(publicationSource) &&
        await File.ReadAllTextAsync(Path.Combine(publicationTarget, "source.upload")) == "preserve source",
        "transient Windows directory publication errors retry without changing source bytes");
    var retryMoveMethod = typeof(JobStore).GetMethod("RetryAtomicMoveAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
    var journalBefore = Path.Combine(root, "journal-before.json");
    var journalReplacement = Path.Combine(root, "journal-replacement.json");
    await File.WriteAllTextAsync(journalBefore, "old journal");
    await File.WriteAllTextAsync(journalReplacement, "new journal");
    renameAttempts = 0;
    await (Task)retryMoveMethod.Invoke(null, [(Action)(() =>
    {
        Assert(File.ReadAllText(journalBefore) == "old journal", "old journal retained until atomic replacement succeeds");
        if (++renameAttempts < 3) throw new UnauthorizedAccessException("transient journal lock");
        File.Move(journalReplacement, journalBefore, true);
    }), CancellationToken.None])!;
    Assert(renameAttempts == 3 && await File.ReadAllTextAsync(journalBefore) == "new journal",
        "transient journal access errors retry atomically");
    renameAttempts = 0;
    try
    {
        await Publish("unused", "unused", CancellationToken.None, (_, _) =>
        { renameAttempts++; throw new IOException("persistent sharing violation", unchecked((int)0x80070020)); });
        throw new Exception("Assertion failed: persistent publication failure must propagate");
    }
    catch (IOException) { Assert(renameAttempts == 5, "publication retry is bounded"); }
    renameAttempts = 0;
    try
    {
        await Publish("unused", "unused", CancellationToken.None, (_, _) =>
        { renameAttempts++; throw new IOException("disk full", unchecked((int)0x80070070)); });
        throw new Exception("Assertion failed: unrelated storage failure must propagate");
    }
    catch (IOException) { Assert(renameAttempts == 1, "unrelated storage errors are not retried"); }
    using (var cancelledPublish = new CancellationTokenSource())
    {
        renameAttempts = 0;
        try
        {
            await Publish("unused", "unused", cancelledPublish.Token, (_, _) =>
            {
                renameAttempts++;
                cancelledPublish.Cancel();
                throw new IOException("sharing violation", unchecked((int)0x80070020));
            });
            throw new Exception("Assertion failed: publication cancellation must propagate");
        }
        catch (OperationCanceledException) { Assert(renameAttempts == 1, "publication retry observes cancellation"); }
    }
    var buildConfiguration = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration ?? "Debug";
    await WorkerBoundaryChecks.CheckNativeConfigurationAsync(root, buildConfiguration);
    var fakeAdapter = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "tests",
        "Modelryx.NX.FakeAdapter", "bin", buildConfiguration, "net8.0", "Modelryx.NX.FakeAdapter.exe"));
    var probeConfiguration = new ConfigurationBuilder().AddConfiguration(licenseConfiguration).AddInMemoryCollection(
        new Dictionary<string, string?> { ["Worker:AdapterExecutable"] = fakeAdapter }).Build();
    using (var probeService = new NxLicenseProbeService(probeConfiguration, licenseMonitor, new NxNativeExecutionGate(),
               NullLogger<NxLicenseProbeService>.Instance))
    {
        await probeService.StartAsync(CancellationToken.None);
        try
        {
            var until = DateTimeOffset.UtcNow.AddSeconds(15);
            while (DateTimeOffset.UtcNow < until && licenseMonitor.Snapshot.Status != "VERIFIED") await Task.Delay(50);
            Assert(licenseMonitor.Snapshot.Status == "VERIFIED", "periodic disposable license probe refreshes failed evidence without a CAD job");
        }
        finally { await probeService.StopAsync(CancellationToken.None); }
    }
    var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["Worker:DataDirectory"] = root,
        ["Worker:AdapterExecutable"] = fakeAdapter,
        ["Worker:NativeTimeoutSeconds"] = "3",
        ["Worker:MaxNativeDiagnosticsBytes"] = "4096",
        ["Worker:MaxSnapshotBytes"] = "32768",
        ["Worker:MaxAttempts"] = "1"
    }).Build();
    var stepSource = Path.Combine(root, "converter-source.step");
    var singlePartGlb = Path.Combine(root, "single-part-step.glb");
    var stepDocument = JsonNode.Parse(MinimalGlb("step-model").AsSpan(20, (int)BitConverter.ToUInt32(MinimalGlb("step-model"), 12)))!;
    stepDocument["nodes"]![0]!["extras"]!["modelryx"]!.AsObject().Remove("occurrenceId");
    await File.WriteAllBytesAsync(singlePartGlb, PackGlb(stepDocument.ToJsonString()));
    var singleNavigation = JsonNode.Parse("""{"rootOccurrenceId":"nx-root","items":[{"occurrenceId":"nx-root","partId":"nx-root","nodeType":"part"}]}""")!.AsObject();
    NxPreviewBindings.BindSinglePartStepGeometry(singleNavigation, singlePartGlb);
    var singleBound = NxPreviewBindings.Bind(singleNavigation, singlePartGlb);
    Assert(singleBound["items"]?[0]?["renderOccurrenceIds"]?[0]?.GetValue<string>() == "nx-root",
        "STEP part GLB receives explicit NX root binding");
    var boundBytes = await File.ReadAllBytesAsync(singlePartGlb);
    var boundDocument = JsonNode.Parse(boundBytes.AsSpan(20, (int)BitConverter.ToUInt32(boundBytes, 12)))!;
    Assert(boundDocument["nodes"]?[0]?["extras"]?["modelryx"]?["occurrenceId"]?.GetValue<string>() == "nx-root" &&
           boundDocument["nodes"]?[0]?["extras"]?["modelryx"]?["partId"]?.GetValue<string>() == "nx-root",
        "STEP part mesh carries matching viewer selection identity");
    var realPartGlb = Environment.GetEnvironmentVariable("MODELRYX_NX_SINGLE_PART_GLB");
    if (!string.IsNullOrWhiteSpace(realPartGlb))
    {
        var realCopy = Path.Combine(root, "real-step-part.glb");
        File.Copy(realPartGlb, realCopy);
        NxPreviewBindings.BindSinglePartStepGeometry(singleNavigation, realCopy);
        Assert(NxPreviewBindings.Bind(singleNavigation, realCopy)["items"]?[0]?["renderOccurrenceIds"]?[0]?.GetValue<string>() == "nx-root",
            "real STEP-converted NX part has a validated root binding");
    }
    var assemblyNavigation = JsonNode.Parse("""{"rootOccurrenceId":"nx-root","items":[{"occurrenceId":"nx-root","partId":"nx-root","nodeType":"assembly"}]}""")!.AsObject();
    try { NxPreviewBindings.BindSinglePartStepGeometry(assemblyNavigation, singlePartGlb); throw new Exception("Assembly unexpectedly bound as a single part."); }
    catch (InvalidDataException) { }
    var convertedGlb = Path.Combine(root, "converter-result.glb");
    await File.WriteAllTextAsync(stepSource,
        "ISO-10303-21;\nHEADER;\nFILE_DESCRIPTION(('modelryx test'),'2;1');\nENDSEC;\nDATA;\nENDSEC;\nEND-ISO-10303-21;\n");
    var stepHandler = new StepWorkerHandler(MinimalGlb());
    var stepConfiguration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["StepWorker:ServiceUrl"] = "https://step-worker.test/",
        ["StepWorker:ApiKey"] = "step-worker-key",
        ["StepWorker:PollMilliseconds"] = "10"
    }).Build();
    using (var stepHttp = new HttpClient(stepHandler))
    {
        var converted = await new StepWorkerClient(stepHttp, stepConfiguration)
            .ConvertStepToGlbAsync(stepSource, convertedGlb, CancellationToken.None);
        Assert(converted && File.ReadAllBytes(convertedGlb).SequenceEqual(MinimalGlb()) &&
               stepHandler.Requests.SequenceEqual(["POST api/v1/jobs", "GET api/v1/jobs/step-job/glb"]) &&
               stepHandler.UsedWorkerKey && stepHandler.UsedIdempotencyKey,
            "STEP worker fallback submits authenticated idempotent conversion and validates its GLB response");
    }
    // A conversion that nobody waits for is cancelled, and the same file never joins an older conversion.
    var heldHandler = new StepWorkerHandler(MinimalGlb(), hold: true);
    using (var heldHttp = new HttpClient(heldHandler))
    {
        var client = new StepWorkerClient(heldHttp, stepConfiguration);
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
            try
            {
                await client.ConvertStepToGlbAsync(stepSource, Path.Combine(root, "held.glb"), stop.Token);
                throw new Exception("A cancelled STEP conversion returned.");
            }
            catch (OperationCanceledException) { }
            Assert(heldHandler.Requests.Count(value => value == "POST api/v1/jobs/step-job/cancel") == attempt,
                "an abandoned conversion is cancelled at the STEP server");
        }
        Assert(heldHandler.Keys.Count == 2 && heldHandler.Keys.Distinct().Count() == 2, "each conversion has its own key");
    }
    var unconfiguredStep = await new StepWorkerClient(new HttpClient(new StepWorkerHandler(MinimalGlb())),
        new ConfigurationBuilder().AddInMemoryCollection().Build())
        .ConvertStepToGlbAsync(stepSource, Path.Combine(root, "not-created.glb"), CancellationToken.None);
    Assert(!unconfiguredStep, "STEP worker fallback remains disabled until explicitly configured");
    var store = new JobStore(configuration);
    store.Load();
    var bytes = "synthetic nx upload"u8.ToArray();
    var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    var id = Guid.NewGuid();
    var request = new CadJobRequest("1.0", id, 1, "siemens_nx", "part",
        new SourceContract("b309ba95-6dfc-46dc-a922-9ced0c22e79f", hash, bytes.Length, "root.prt"), null,
        ["native-snapshot", "part-metadata"], null, DateTimeOffset.UtcNow.AddHours(1));
    await WorkerBoundaryChecks.CheckConverterCancellationAsync(root, configuration, request, bytes);
    await AssemblyStepFallbackChecks.RunAsync(root, configuration, stepConfiguration, request, bytes, AssemblyGlb(), AssemblyGlb(true), MinimalGlb("nx-root"));
    var defaultConfiguration = new ConfigurationBuilder().AddConfiguration(configuration)
        .AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Worker:DataDirectory"] = Path.Combine(root, "default-step-preview")
        }).Build();
    var defaultStore = new JobStore(defaultConfiguration);
    defaultStore.Load();
    var defaultId = Guid.NewGuid();
    await defaultStore.CreateAsync(request with { JobId = defaultId,
        RequiredOutputs = ["native-snapshot", "glb"],
        Configuration = new ConfigurationContract("test-direct-glb-available") },
        new MemoryStream(bytes), CancellationToken.None);
    var defaultHandler = new StepWorkerHandler(MinimalGlb("nx-root"));
    using (var defaultHttp = new HttpClient(defaultHandler))
    using (var defaultProcessor = new JobProcessor(new JobQueue(), defaultStore, new JobCancellationRegistry(),
        new StepWorkerClient(defaultHttp, stepConfiguration), defaultConfiguration, new WorkerMetrics(),
        NullLogger<JobProcessor>.Instance))
    {
        await defaultProcessor.StartAsync(CancellationToken.None);
        try
        {
            var defaultDeadline = DateTimeOffset.UtcNow.AddSeconds(30);
            while (DateTimeOffset.UtcNow < defaultDeadline && defaultStore.Get(defaultId)?.State is not
                   (JobState.ReadyToPublish or JobState.Partial or JobState.Failed)) await Task.Delay(50);
            var job = defaultStore.Get(defaultId)!;
            Assert(job.Result?.Outputs.SingleOrDefault(item => item.Role == "glb")?.Provenance?["source_role"] == "step" &&
                   defaultHandler.Requests.Contains("POST api/v1/jobs"),
                $"unqualified worker uses STEP even when direct export is available: {job.Error?.Message}");
            Assert(job.Result!.Outputs.Select(item => item.Role).ToHashSet().SetEquals(["native-snapshot", "glb"]) &&
                   File.Exists(Path.Combine(defaultStore.DirectoryFor(defaultId), "output", "model.step")),
                "STEP fallback stays internal and only requested roles are published");
        }
        finally { await defaultProcessor.StopAsync(CancellationToken.None); }
    }
    var fallbackConfiguration = new ConfigurationBuilder().AddConfiguration(configuration)
        .AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Worker:DataDirectory"] = Path.Combine(root, "direct-glb-fallback"),
            ["Worker:NativeGlbQualified"] = "true"
        }).Build();
    var directConfiguration = new ConfigurationBuilder().AddConfiguration(configuration)
        .AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Worker:DataDirectory"] = Path.Combine(root, "development-direct-glb"),
            ["Worker:NativeGlbQualified"] = "true"
        }).Build();
    var directStore = new JobStore(directConfiguration);
    directStore.Load();
    var directId = Guid.NewGuid();
    await directStore.CreateAsync(request with { JobId = directId,
        RequiredOutputs = ["native-snapshot", "glb"],
        Configuration = new ConfigurationContract("test-direct-glb-available") },
        new MemoryStream(bytes), CancellationToken.None);
    using (var directProcessor = new JobProcessor(new JobQueue(), directStore, new JobCancellationRegistry(),
        directConfiguration, new WorkerMetrics(), NullLogger<JobProcessor>.Instance))
    {
        await directProcessor.StartAsync(CancellationToken.None);
        try
        {
            var directDeadline = DateTimeOffset.UtcNow.AddSeconds(30);
            while (DateTimeOffset.UtcNow < directDeadline && directStore.Get(directId)?.State is not
                   (JobState.ReadyToPublish or JobState.Partial or JobState.Failed)) await Task.Delay(50);
            var job = directStore.Get(directId)!;
            Assert(job.Result?.Outputs.SingleOrDefault(item => item.Role == "glb")?.Provenance?["source_role"] == "authoritative-native",
                $"qualified part publishes native GLB without STEP conversion: {job.Error?.Message}");
            var preview = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(directStore.DirectoryFor(directId), "output", "model-preview.json")))!;
            Assert(preview["items"]?[0]?["renderOccurrenceIds"]?[0]?.GetValue<string>() == "nx-root",
                "direct GLB mesh is bound to the native part root");
        }
        finally { await directProcessor.StopAsync(CancellationToken.None); }
    }
    var conflictId = Guid.NewGuid();
    await directStore.CreateAsync(request with { JobId = conflictId,
        RequiredOutputs = ["native-snapshot", "glb"],
        Configuration = new ConfigurationContract("test-direct-glb-conflict") },
        new MemoryStream(bytes), CancellationToken.None);
    var conflictHandler = new StepWorkerHandler(MinimalGlb("nx-root"));
    using (var conflictHttp = new HttpClient(conflictHandler))
    using (var conflictProcessor = new JobProcessor(new JobQueue(), directStore, new JobCancellationRegistry(),
        new StepWorkerClient(conflictHttp, stepConfiguration), directConfiguration, new WorkerMetrics(),
        NullLogger<JobProcessor>.Instance))
    {
        await conflictProcessor.StartAsync(CancellationToken.None);
        try
        {
            var conflictDeadline = DateTimeOffset.UtcNow.AddSeconds(30);
            while (DateTimeOffset.UtcNow < conflictDeadline && directStore.Get(conflictId)?.State is not
                   (JobState.ReadyToPublish or JobState.Partial or JobState.Failed)) await Task.Delay(50);
            var job = directStore.Get(conflictId)!;
            Assert(job.Result?.Outputs.SingleOrDefault(item => item.Role == "glb")?.Provenance?["source_role"] == "step" &&
                   job.Result.Warnings.Any(warning => warning.Contains("Direct GLB occurrence bindings were rejected")),
                $"invalid native GLB falls back to STEP with truthful provenance: {job.Error?.Message}");
        }
        finally { await conflictProcessor.StopAsync(CancellationToken.None); }
    }
    var fallbackStore = new JobStore(fallbackConfiguration);
    fallbackStore.Load();
    var fallbackIds = new[] { Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid() };
    foreach (var fallbackId in fallbackIds)
        await fallbackStore.CreateAsync(request with
        {
            JobId = fallbackId,
            RequiredOutputs = fallbackId != fallbackIds[1] ? ["native-snapshot", "glb"] : ["native-snapshot"],
            PreferredOutputs = fallbackId != fallbackIds[1] ? [] : ["glb"],
            Configuration = new ConfigurationContract("test-direct-glb-unavailable")
        }, new MemoryStream(bytes), CancellationToken.None);
    var fallbackHandler = new StepWorkerHandler(MinimalGlb("nx-root"), MinimalGlb("conflicting-prototype"), fallbackIds[0].ToString());
    using (var fallbackHttp = new HttpClient(fallbackHandler))
    using (var fallbackProcessor = new JobProcessor(new JobQueue(), fallbackStore, new JobCancellationRegistry(),
        new StepWorkerClient(fallbackHttp, stepConfiguration), fallbackConfiguration, new WorkerMetrics(),
        NullLogger<JobProcessor>.Instance))
    {
        await fallbackProcessor.StartAsync(CancellationToken.None);
        try
        {
            var fallbackDeadline = DateTimeOffset.UtcNow.AddSeconds(30);
            while (DateTimeOffset.UtcNow < fallbackDeadline && fallbackIds.Any(jobId =>
                fallbackStore.Get(jobId)?.State is not (JobState.ReadyToPublish or JobState.Partial or JobState.Failed)))
                await Task.Delay(50);
            foreach (var fallbackId in fallbackIds)
            {
                var fallbackJob = fallbackStore.Get(fallbackId)!;
                if (fallbackId == fallbackIds[2])
                {
                    Assert(fallbackJob.State == JobState.Failed && fallbackJob.Error?.Code == "NX_OUTPUT_INVALID" &&
                           fallbackJob.Error.Message.Contains("Required GLB occurrence bindings are invalid"),
                        "conflicting required GLB fails publication with its binding diagnostic");
                    continue;
                }
                Assert(fallbackJob.State == JobState.Partial,
                    $"failed direct GLB is recovered through STEP conversion: {fallbackJob.Error?.Message}");
                Assert(fallbackJob.Result!.Outputs.All(output => output.Role != "step") &&
                       File.Exists(Path.Combine(fallbackStore.DirectoryFor(fallbackId), "output", "model.step")) &&
                       fallbackJob.Result.Warnings.Any(warning => warning.Contains("NX_GLB_EXPORT_FAILED")),
                    "fallback keeps STEP internal and preserves the direct-export diagnostic");
                var publishedPreview = JsonNode.Parse(await File.ReadAllTextAsync(
                    Path.Combine(fallbackStore.DirectoryFor(fallbackId), "output", "model-preview.json")))!;
                if (fallbackId == fallbackIds[0])
                {
                    var glbOutput = fallbackJob.Result.Outputs.Single(output => output.Role == "glb");
                    Assert(glbOutput.Provenance?["source_role"] == "step" &&
                           glbOutput.Provenance?["conversion"] == "step-to-glb-fallback" &&
                           File.ReadAllBytes(Path.Combine(fallbackStore.DirectoryFor(fallbackId), "output", "model.glb"))
                               .SequenceEqual(MinimalGlb("nx-root")), "validated fallback GLB retains bytes and STEP provenance");
                    Assert(publishedPreview["items"]?[0]?["renderOccurrenceIds"]?[0]?.GetValue<string>() == "nx-root",
                        "API publishes an explicit GLB root binding after validated conversion");
                }
                else
                    Assert(publishedPreview["items"]?[0]?["renderOccurrenceIds"] is null &&
                           fallbackJob.Result.Warnings.Any(warning => warning.Contains("bindings were rejected")) &&
                           fallbackJob.Result.Outputs.All(output => output.Role != "glb") &&
                           !File.Exists(Path.Combine(fallbackStore.DirectoryFor(fallbackId), "output", "model.glb")),
                        "conflicting preferred GLB is excluded while preserving native outputs and unbound navigation");
            }
            Assert(fallbackHandler.Requests.Count == 6 && fallbackHandler.UsedWorkerKey && fallbackHandler.UsedIdempotencyKey,
                "consecutive adapter jobs reuse one authenticated STEP converter client");
        }
        finally { await fallbackProcessor.StopAsync(CancellationToken.None); }
    }
    foreach (var (supported, required, omitted, production) in new[] { (true, true, false, false), (false, false, false, false), (false, true, false, false), (true, true, true, false), (true, true, false, true) })
    {
        var assemblyId = Guid.NewGuid();
        var assemblyConfiguration = new ConfigurationBuilder().AddConfiguration(configuration).AddInMemoryCollection(
            new Dictionary<string, string?> { ["Worker:DataDirectory"] = Path.Combine(root, assemblyId.ToString("N")),
                ["Worker:AssemblyGlbEnabled"] = "true", ["Worker:AllowUnqualifiedAdapter"] = "true",
                ["Worker:NativeProcessingQualified"] = production.ToString(),
                ["Worker:AssemblyProcessingQualified"] = production.ToString(),
                ["Worker:AssemblyGlbQualified"] = production.ToString() }).Build();
        var assemblyStore = new JobStore(assemblyConfiguration); assemblyStore.Load();
        await assemblyStore.CreateAsync(request with { JobId = assemblyId, DocumentKind = "assembly",
            Configuration = new ConfigurationContract("test-assembly-bundle"),
            RequiredOutputs = required ? ["native-snapshot", "glb", "component-geometry"] : ["native-snapshot"],
            PreferredOutputs = required ? [] : ["glb"] }, new MemoryStream(bytes), CancellationToken.None);
        var handler = new StepWorkerHandler(AssemblyGlb(omitted), supportsComponents: supported);
        using var http = new HttpClient(handler);
        using var assemblyProcessor = new JobProcessor(new JobQueue(), assemblyStore, new JobCancellationRegistry(),
            new StepWorkerClient(http, stepConfiguration), assemblyConfiguration, new WorkerMetrics(), NullLogger<JobProcessor>.Instance);
        await assemblyProcessor.StartAsync(CancellationToken.None);
        try
        {
            var until = DateTimeOffset.UtcNow.AddSeconds(30);
            while (DateTimeOffset.UtcNow < until && assemblyStore.Get(assemblyId)?.State is not (JobState.ReadyToPublish or JobState.Partial or JobState.Failed))
                await Task.Delay(50);
            var job = assemblyStore.Get(assemblyId)!;
            if (omitted)
            {
                Assert(job.State == JobState.Failed && job.Error?.Message.Contains("omitted explicit component bindings") == true,
                    "converted assembly GLB cannot silently omit a required placement");
            }
            else if (supported)
            {
                Assert(job.State == JobState.Partial && handler.UsedComponentUpload && handler.UsedWorkerKey && handler.UsedIdempotencyKey,
                    $"assembly GLB uses authenticated component-bundle conversion: {job.Error?.Message}");
                var glb = job.Result!.Outputs.Single(item => item.Role == "glb");
                var bundle = job.Result.Outputs.Single(item => item.Role == "component-geometry");
                Assert(bundle.MediaType == "application/zip" && bundle.Provenance?["generator"] is not null &&
                       bundle.Size > 0 && bundle.Sha256.Length == 64 &&
                       bundle.DownloadUrl.EndsWith("/outputs/component-geometry"),
                    "public component bundle retains verified bytes, provenance and a scoped download role");
                Assert(glb.Provenance?["source_role"] == "component-bundle" &&
                       glb.Provenance?["conversion"] == "component-step-to-glb" &&
                       job.Result.Outputs.All(item => item.Role != "component-bundle"), "assembly GLB provenance retains its internal component source");
                var output = Path.Combine(assemblyStore.DirectoryFor(assemblyId), "output");
                var preview = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(output, "model-preview.json")))!;
                Assert(preview["items"]!.AsArray().Count(item => item?["renderOccurrenceIds"] is not null) == 2,
                    "all converted assembly placements have explicit preview bindings");
                var evidence = Environment.GetEnvironmentVariable("MODELRYX_NX_ASSEMBLY_EVIDENCE");
                if (!string.IsNullOrWhiteSpace(evidence))
                {
                    if (Directory.Exists(evidence)) throw new InvalidOperationException("Assembly evidence directory must be new.");
                    Directory.CreateDirectory(evidence);
                    foreach (var name in new[] { "model.glb", "model-preview.json" })
                        File.Copy(Path.Combine(output, name), Path.Combine(evidence, name), false);
                }
            }
            else
            {
                Assert(job.State == (required ? JobState.Failed : JobState.Partial) &&
                       handler.Requests.SequenceEqual(["GET capabilities"]),
                    "legacy converter is rejected before uploading a millimeter assembly bundle");
            }
        }
        finally { await assemblyProcessor.StopAsync(CancellationToken.None); }
    }
    {
        var bundleId = Guid.NewGuid();
        var bundleConfiguration = new ConfigurationBuilder().AddConfiguration(configuration).AddInMemoryCollection(
            new Dictionary<string, string?> { ["Worker:DataDirectory"] = Path.Combine(root, bundleId.ToString("N")),
                ["Worker:AssemblyGlbEnabled"] = "true", ["Worker:AllowUnqualifiedAdapter"] = "true" }).Build();
        var bundleStore = new JobStore(bundleConfiguration); bundleStore.Load();
        await bundleStore.CreateAsync(request with { JobId = bundleId, DocumentKind = "assembly",
            Configuration = new ConfigurationContract("test-assembly-bundle"),
            RequiredOutputs = ["native-snapshot", "component-geometry"], PreferredOutputs = [] }, new MemoryStream(bytes), CancellationToken.None);
        var handler = new StepWorkerHandler(AssemblyGlb(), supportsComponents: false);
        using var client = new HttpClient(handler);
        using var bundleProcessor = new JobProcessor(new JobQueue(), bundleStore, new JobCancellationRegistry(),
            new StepWorkerClient(client, stepConfiguration), bundleConfiguration, new WorkerMetrics(), NullLogger<JobProcessor>.Instance);
        await bundleProcessor.StartAsync(CancellationToken.None);
        try
        {
            var until = DateTimeOffset.UtcNow.AddSeconds(30);
            while (DateTimeOffset.UtcNow < until && bundleStore.Get(bundleId)?.State is not (JobState.ReadyToPublish or JobState.Partial or JobState.Failed))
                await Task.Delay(50);
            var bundleJob = bundleStore.Get(bundleId)!;
            Assert(bundleJob.Result?.Outputs.Any(item => item.Role == "component-geometry") == true && handler.Requests.Count == 0,
                $"public component geometry publishes without contacting a GLB converter: {bundleJob.Error?.Message}");
            var bundlePath = Path.Combine(bundleStore.DirectoryFor(bundleId), "output", "component-meshes.zip");
            Assert(NxComponentBundleValidator.Validate(bundlePath).Count == 2, "public component bundle preserves both placements");
            if (Environment.GetEnvironmentVariable("MODELRYX_NX_COMPONENT_EVIDENCE") is { Length: > 0 } evidence)
                File.Copy(bundlePath, evidence, overwrite: true);
        }
        finally { await bundleProcessor.StopAsync(CancellationToken.None); }
    }
    foreach (var role in new[] { "drawing-representations", "presentation-representations" })
    {
        var representationId = Guid.NewGuid();
        var settings = new ConfigurationBuilder().AddConfiguration(configuration).AddInMemoryCollection(
            new Dictionary<string, string?> { ["Worker:DataDirectory"] = Path.Combine(root, representationId.ToString("N")),
                ["Worker:GraphicalProcessingEnabled"] = (role == "presentation-representations").ToString(),
                ["Worker:GraphicalExecutable"] = fakeAdapter }).Build();
        var representations = new JobStore(settings); representations.Load();
        await representations.CreateAsync(request with { JobId = representationId, RequiredOutputs = ["native-snapshot", role], PreferredOutputs = [] },
            new MemoryStream(bytes), CancellationToken.None);
        using var representationProcessor = new JobProcessor(new JobQueue(), representations, new JobCancellationRegistry(), settings,
            new WorkerMetrics(), NullLogger<JobProcessor>.Instance);
        await representationProcessor.StartAsync(CancellationToken.None);
        try
        {
            var until = DateTimeOffset.UtcNow.AddSeconds(30);
            while (DateTimeOffset.UtcNow < until && representations.Get(representationId)?.State is not (JobState.ReadyToPublish or JobState.Partial or JobState.Failed)) await Task.Delay(50);
            var job = representations.Get(representationId)!;
            if (role == "presentation-representations")
                Assert(File.Exists(Path.Combine(representations.DirectoryFor(representationId), "workspace", "graphics-launched.txt")),
                    "saved-view job uses the graphical startup transport");
            Assert(job.State is JobState.ReadyToPublish or JobState.Partial, $"{role} publishes through the adapter boundary: {job.Error?.Message}");
            var artifact = job.Result!.Outputs.Single(item => item.Role == role);
            var path = Path.Combine(representations.DirectoryFor(representationId), "output", role + ".zip");
            Assert(artifact.MediaType == "application/zip" && artifact.Size == new FileInfo(path).Length &&
                artifact.Sha256 == Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(path))).ToLowerInvariant(),
                "representation publication preserves bounded artifact bytes and digest");
            var recovered = new JobStore(settings); recovered.Load();
            Assert(recovered.Get(representationId)?.Result?.Outputs.Any(item => item.Role == role) == true,
                "published representation contracts survive journal recovery");
        }
        finally { await representationProcessor.StopAsync(CancellationToken.None); }
    }
    var interruptedId = Guid.NewGuid();
    var interruptedRequest = request with { JobId = interruptedId };
    try
    {
        await store.CreateAsync(interruptedRequest, new FailingUploadStream(), CancellationToken.None);
        throw new Exception("Assertion failed: interrupted upload must fail");
    }
    catch (IOException) { }
    Assert(!Directory.Exists(store.DirectoryFor(interruptedId)) && store.Get(interruptedId) is null &&
           !Directory.EnumerateDirectories(store.Root, ".creating-*").Any(), "failed upload leaves no job or temporary directory");
    Assert((await store.CreateAsync(interruptedRequest, new MemoryStream(bytes), CancellationToken.None)).Created,
        "job ID can be retried after interrupted upload");
    await store.UpdateAsync(interruptedId, JobState.Cancelled, 100, "cancelled");
    await store.RemoveTerminalAsync(interruptedId);
    var concurrentId = Guid.NewGuid();
    using (var gatedUpload = new GatedUploadStream(bytes))
    {
        var creation = store.CreateAsync(request with { JobId = concurrentId }, gatedUpload, CancellationToken.None);
        await gatedUpload.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var cleanup = store.RemoveTerminalAsync(concurrentId);
        try
        {
            Assert(!cleanup.IsCompleted, "cleanup waits for same-job creation");
        }
        finally { gatedUpload.Release.TrySetResult(); }
        Assert((await creation).Created && !await cleanup && store.Get(concurrentId)?.State == JobState.Queued,
            "cleanup cannot remove or race a newly created active job");
    }
    await store.UpdateAsync(concurrentId, JobState.Cancelled, 100, "cancelled");
    await store.RemoveTerminalAsync(concurrentId);
    Assert(JobRequestValidator.Validate(request, bytes.Length, DateTimeOffset.UtcNow) is null, "valid submission accepted");
    Assert(JobRequestValidator.Validate(request with { DocumentKind = "assembly", RequiredOutputs = ["component-geometry"] },
        bytes.Length, DateTimeOffset.UtcNow) is null, "public component geometry requests are accepted");
    foreach (var invalidSnapshot in new[] { "snapshot-1", Guid.Empty.ToString(), Guid.NewGuid().ToString("N") })
        Assert(JobRequestValidator.Validate(request with { Source = request.Source with { SnapshotId = invalidSnapshot } },
            bytes.Length, DateTimeOffset.UtcNow) is not null, "snapshot identity must be a nonempty canonical UUID");
    Assert(JobRequestValidator.Validate(request with { RequiredOutputs = ["native-snapshot", "NATIVE-SNAPSHOT"] },
        bytes.Length, DateTimeOffset.UtcNow) is not null &&
        JobRequestValidator.Validate(request with { PreferredOutputs = ["glb", "glb"] },
        bytes.Length, DateTimeOffset.UtcNow) is not null, "duplicate roles are rejected");
    var mediaId = Guid.NewGuid();
    var mediaRequest = request with { JobId = mediaId };
    await store.CreateAsync(mediaRequest, new MemoryStream(bytes), CancellationToken.None, sourceIsPackage: true);
    var mediaRecovery = new JobStore(configuration);
    mediaRecovery.Load();
    Assert(mediaRecovery.Get(mediaId)?.SourceIsPackage == true, "upload media type survives restart");
    try
    {
        await store.CreateAsync(mediaRequest, new MemoryStream(bytes), CancellationToken.None);
        throw new Exception("Assertion failed: media type change must conflict");
    }
    catch (InvalidOperationException) { }
    await store.UpdateAsync(mediaId, JobState.Cancelled, 100, "cancelled");

    Assert(JobRequestValidator.Validate(request with { Source = request.Source with { RootPath = "components//root.prt" } }, bytes.Length, DateTimeOffset.UtcNow) is not null &&
           JobRequestValidator.Validate(request with { Source = request.Source with { RootPath = "CON.prt" } }, bytes.Length, DateTimeOffset.UtcNow) is not null,
        "submission rejects non-portable root paths");
    Assert(JobRequestValidator.Validate(request with { Source = request.Source with { SnapshotId = " " } }, bytes.Length, DateTimeOffset.UtcNow) is not null &&
           JobRequestValidator.Validate(request with { Source = request.Source with { Size = 0 } }, 0, DateTimeOffset.UtcNow) is not null,
        "missing source snapshot identity and empty source rejected");
    Assert(JobRequestValidator.Validate(request with { DocumentKind = "unknown" }, bytes.Length, DateTimeOffset.UtcNow) is not null &&
           JobRequestValidator.Validate(request with { DocumentKind = "DRAWING" }, bytes.Length, DateTimeOffset.UtcNow) is null,
        "document kind follows accepted case-insensitive contract");
    Assert(JobRequestValidator.Validate(request with { CadSystem = null! }, bytes.Length, DateTimeOffset.UtcNow) is not null &&
           JobRequestValidator.Validate(request with { Source = null! }, bytes.Length, DateTimeOffset.UtcNow) is not null &&
           JobRequestValidator.Validate(request with { Source = request.Source with { Sha256 = null! } }, bytes.Length, DateTimeOffset.UtcNow) is not null &&
           JobRequestValidator.Validate(request with { Source = request.Source with { RootPath = null! } }, bytes.Length, DateTimeOffset.UtcNow) is not null &&
           JobRequestValidator.Validate(request with { Source = request.Source with { RootPath = "../root.prt" } }, bytes.Length, DateTimeOffset.UtcNow) is not null,
        "malformed submission fields rejected");
    var created = await store.CreateAsync(request, new MemoryStream(bytes), CancellationToken.None);
    Assert(created.Created && created.Job.Id == id, "job created");
    var duplicate = await store.CreateAsync(request, new MemoryStream(bytes), CancellationToken.None);
    Assert(!duplicate.Created && duplicate.Job.Id == id, "idempotent duplicate returned");
    var forgedId = Guid.NewGuid();
    var forgedJob = created.Job with { Id = forgedId, Request = request with { JobId = forgedId } };
    var nestedDirectory = Path.Combine(store.DirectoryFor(id), "workspace", "source");
    Directory.CreateDirectory(nestedDirectory);
    await File.WriteAllTextAsync(Path.Combine(nestedDirectory, "job.json"),
        JsonSerializer.Serialize(forgedJob, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    var mismatchedDirectory = Path.Combine(store.Root, Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(mismatchedDirectory);
    await File.WriteAllTextAsync(Path.Combine(mismatchedDirectory, "job.json"),
        JsonSerializer.Serialize(forgedJob, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    var reloadedStore = new JobStore(configuration);
    var invalidJournalIds = new List<Guid>();
    foreach (var makeInvalid in new Func<JobRecord, JobRecord>[]
    {
        job => job with { Request = job.Request with { Source = null! } },
        job => job with { State = (JobState)999 },
        job => job with { ProcessingAttempts = -1 },
        job => job with { Progress = 101 },
        job => job with { Stage = " " },
        job => job with { State = JobState.ReadyToPublish, Result = null }
    })
    {
        var invalidId = Guid.NewGuid();
        invalidJournalIds.Add(invalidId);
        var invalidDirectory = store.DirectoryFor(invalidId);
        Directory.CreateDirectory(invalidDirectory);
        var invalid = makeInvalid(created.Job with { Id = invalidId, Request = request with { JobId = invalidId } });
        await File.WriteAllTextAsync(Path.Combine(invalidDirectory, "job.json"),
            JsonSerializer.Serialize(invalid, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    }
    reloadedStore.Load();
    Assert(reloadedStore.Get(id) is not null && reloadedStore.Get(forgedId) is null,
        "recovery ignores nested and mismatched job journals");
    Assert(invalidJournalIds.All(invalidId => reloadedStore.Get(invalidId) is null),
        "recovery ignores journals with invalid requests, state, attempts, progress, or stage");
    foreach (var conflict in new[]
    {
        request with { Source = request.Source with { RootPath = "other.prt" } },
        request with { RequiredOutputs = ["native-snapshot", "step"] },
        request with { Configuration = new ConfigurationContract("other") }
    })
    {
        try { await store.CreateAsync(conflict, new MemoryStream(bytes), CancellationToken.None); }
        catch (InvalidOperationException) { continue; }
        throw new Exception("Assertion failed: conflicting job request rejected");
    }
    var journalPath = Path.Combine(store.DirectoryFor(id), "job.json");
    var savedJournalPath = Path.Combine(store.DirectoryFor(id), "saved-job.json");
    File.Move(journalPath, savedJournalPath);
    Directory.CreateDirectory(journalPath);
    try
    {
        try
        {
            await store.UpdateAsync(id, JobState.Extracting, 40, "test-write-failure");
            throw new Exception("Assertion failed: blocked journal write must fail");
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        Assert(store.Get(id)?.State == JobState.Queued, "failed journal write leaves in-memory state unchanged");
    }
    finally
    {
        Directory.Delete(journalPath);
        File.Move(savedJournalPath, journalPath);
    }
    await store.UpdateAsync(id, JobState.Failed, 100, "test_failure",
        new JobError("TEST_FAILURE", "test", false, "test_failure"));
    var metrics = new WorkerMetrics(); metrics.Submitted(false); metrics.Submitted(true); metrics.Retried();
    var recoveryConfiguration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["Worker:DataDirectory"] = Path.Combine(root, "recovery"),
        ["Worker:AdapterExecutable"] = fakeAdapter,
        ["Worker:NativeTimeoutSeconds"] = "1",
        ["Worker:MaxAttempts"] = "2",
        ["Worker:RetryDelayMilliseconds"] = "0",
        // These checks use a hanging adapter to drive the worker's own retry path.
        ["Worker:RetryTimeouts"] = "true"
    }).Build();
    var recoveryStore = new JobStore(recoveryConfiguration);
    var recoveryIds = new List<Guid>();
    for (var index = 0; index < 40; index++)
    {
        var recoveryId = Guid.NewGuid();
        recoveryIds.Add(recoveryId);
        await recoveryStore.CreateAsync(request with { JobId = recoveryId, ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1) },
            new MemoryStream(bytes), CancellationToken.None);
    }
    var recoveredRetry = Guid.NewGuid();
    await recoveryStore.CreateAsync(request with { JobId = recoveredRetry,
        Configuration = new ConfigurationContract("test-timeout") }, new MemoryStream(bytes), CancellationToken.None);
    var exhaustedId = Guid.NewGuid();
    await recoveryStore.CreateAsync(request with { JobId = exhaustedId }, new MemoryStream(bytes), CancellationToken.None);
    await recoveryStore.UpdateAsync(exhaustedId, JobState.Queued, 0, "recovered", processingAttempts: 2);
    var recoveryProcessor = new JobProcessor(new JobQueue(), recoveryStore, new JobCancellationRegistry(),
        recoveryConfiguration, new WorkerMetrics(), NullLogger<JobProcessor>.Instance);
    await recoveryProcessor.StartAsync(CancellationToken.None);
    var recoveryDeadline = DateTimeOffset.UtcNow.AddSeconds(20);
    while (DateTimeOffset.UtcNow < recoveryDeadline && (recoveryIds.Any(item => recoveryStore.Get(item)?.State != JobState.Expired) ||
           recoveryStore.Get(recoveredRetry)?.State != JobState.Failed || recoveryStore.Get(exhaustedId)?.State != JobState.Failed))
        await Task.Delay(50);
    Assert(recoveryIds.All(item => recoveryStore.Get(item)?.State == JobState.Expired), "recovery exceeds bounded queue capacity without deadlock");
    Assert(recoveryStore.Get(recoveredRetry)?.Error?.Code == "NX_ADAPTER_TIMEOUT" &&
           recoveryStore.Get(recoveredRetry)?.ProcessingAttempts == 2, "retry completes while recovery queue is full");
    Assert(recoveryStore.Get(exhaustedId)?.State == JobState.Failed &&
           recoveryStore.Get(exhaustedId)?.Error?.Code == "NX_RETRY_LIMIT_EXCEEDED" &&
           recoveryStore.Get(exhaustedId)?.ProcessingAttempts == 2, "recovery does not exceed configured attempt limit");
    await recoveryProcessor.StopAsync(CancellationToken.None);

    // IV-05: by default a native timeout is not retried by the worker. It fails as retryable so
    // Modelryx owns the retry, and a native run never outlives the job's expiry.
    var ownerConfiguration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["Worker:DataDirectory"] = Path.Combine(root, "retry-owner"),
        ["Worker:AdapterExecutable"] = fakeAdapter,
        ["Worker:NativeTimeoutSeconds"] = "2",
        ["Worker:MaxAttempts"] = "3",
        ["Worker:RetryDelayMilliseconds"] = "0"
    }).Build();
    var ownerStore = new JobStore(ownerConfiguration);
    var ownerQueue = new JobQueue();
    var ownerProcessor = new JobProcessor(ownerQueue, ownerStore, new JobCancellationRegistry(), ownerConfiguration,
        new WorkerMetrics(), NullLogger<JobProcessor>.Instance);
    await ownerProcessor.StartAsync(CancellationToken.None);
    try
    {
        var ownerTimeoutId = Guid.NewGuid();
        await ownerStore.CreateAsync(request with { JobId = ownerTimeoutId, Configuration = new ConfigurationContract("test-timeout") },
            new MemoryStream(bytes), CancellationToken.None);
        await ownerQueue.EnqueueAsync(ownerTimeoutId, CancellationToken.None);
        var ownerExpiringId = Guid.NewGuid();
        await ownerStore.CreateAsync(request with { JobId = ownerExpiringId, Configuration = new ConfigurationContract("test-timeout"),
            ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(6) }, new MemoryStream(bytes), CancellationToken.None);
        var ownerDeadline = DateTimeOffset.UtcNow.AddSeconds(20);
        while (DateTimeOffset.UtcNow < ownerDeadline && ownerStore.Get(ownerTimeoutId)?.State != JobState.Failed) await Task.Delay(50);
        var ownerTimedOut = ownerStore.Get(ownerTimeoutId)!;
        Assert(ownerTimedOut.State == JobState.Failed && ownerTimedOut.ProcessingAttempts == 1 &&
               ownerTimedOut.Error?.Code == "NX_ADAPTER_TIMEOUT" && ownerTimedOut.Error.Retryable,
            $"a native timeout fails once as retryable for Modelryx, actual {ownerTimedOut.State} after {ownerTimedOut.ProcessingAttempts}: {ownerTimedOut.Error?.Code}");
        // Raise the native timeout so only the job's expiry can stop the next run.
        ownerConfiguration["Worker:NativeTimeoutSeconds"] = "120";
        await ownerQueue.EnqueueAsync(ownerExpiringId, CancellationToken.None);
        ownerDeadline = DateTimeOffset.UtcNow.AddSeconds(30);
        while (DateTimeOffset.UtcNow < ownerDeadline && ownerStore.Get(ownerExpiringId)?.State is not (JobState.Failed or JobState.Expired))
            await Task.Delay(50);
        var ownerExpiring = ownerStore.Get(ownerExpiringId)!;
        Assert(ownerExpiring.State == JobState.Failed && ownerExpiring.ProcessingAttempts == 1 &&
               ownerExpiring.Error?.Message.Contains("when the job expired", StringComparison.Ordinal) == true,
            $"a native run stops at the job's expiry, actual {ownerExpiring.State}: {ownerExpiring.Error?.Message}");
    }
    finally { await ownerProcessor.StopAsync(CancellationToken.None); }

    var delayConfiguration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["Worker:DataDirectory"] = Path.Combine(root, "retry-cancellation"),
        ["Worker:AdapterExecutable"] = fakeAdapter,
        ["Worker:NativeTimeoutSeconds"] = "2",
        ["Worker:MaxAttempts"] = "2",
        ["Worker:RetryDelayMilliseconds"] = "20000",
        ["Worker:RetryTimeouts"] = "true"
    }).Build();
    var delayStore = new JobStore(delayConfiguration);
    var delayQueue = new JobQueue();
    var delayCancellations = new JobCancellationRegistry();
    var delayProcessor = new JobProcessor(delayQueue, delayStore, delayCancellations, delayConfiguration,
        new WorkerMetrics(), NullLogger<JobProcessor>.Instance);
    await delayProcessor.StartAsync(CancellationToken.None);
    try
    {
        var delayId = Guid.NewGuid();
        await delayStore.CreateAsync(request with { JobId = delayId, Configuration = new ConfigurationContract("test-timeout") },
            new MemoryStream(bytes), CancellationToken.None);
        await delayQueue.EnqueueAsync(delayId, CancellationToken.None);
        var delayDeadline = DateTimeOffset.UtcNow.AddSeconds(10);
        while (DateTimeOffset.UtcNow < delayDeadline && delayStore.Get(delayId)?.Stage != "retry_scheduled") await Task.Delay(50);
        Assert(delayStore.Get(delayId)?.Stage == "retry_scheduled", "retry delay started");
        var nextId = Guid.NewGuid();
        await delayStore.CreateAsync(request with { JobId = nextId }, new MemoryStream(bytes), CancellationToken.None);
        await delayQueue.EnqueueAsync(nextId, CancellationToken.None);
        Assert(await delayStore.RequestCancellationAsync(delayId, () => delayCancellations.Cancel(delayId)) == CancellationOutcome.Accepted,
            "retrying job can be cancelled");
        var nextDeadline = DateTimeOffset.UtcNow.AddSeconds(8);
        while (DateTimeOffset.UtcNow < nextDeadline && delayStore.Get(nextId)?.State != JobState.ReadyToPublish) await Task.Delay(50);
        Assert(delayStore.Get(delayId)?.State == JobState.Cancelled && delayStore.Get(nextId)?.State == JobState.ReadyToPublish,
            "cancelled retry releases the worker without waiting for its delay");
    }
    finally { await delayProcessor.StopAsync(CancellationToken.None); }
    var rendered = metrics.Render(store);
    Assert(rendered.Contains("modelryx_nx_jobs_submitted_total 2"), "submitted metric");
    Assert(rendered.Contains("modelryx_nx_failures{code=\"TEST_FAILURE\"} 1"), "failure metric");
    var directory = store.DirectoryFor(id);
    Assert(Directory.Exists(directory), "terminal job directory exists before cleanup");
    Assert(await store.RemoveTerminalAsync(id), "terminal job removed");
    Assert(!Directory.Exists(directory) && store.Get(id) is null, "terminal job data and index removed");

    var activeId = Guid.NewGuid();
    var activeRequest = request with { JobId = activeId };
    await store.CreateAsync(activeRequest, new MemoryStream(bytes), CancellationToken.None);
    Assert(!await store.RemoveTerminalAsync(activeId), "active job cleanup refused");
    Assert(Directory.Exists(store.DirectoryFor(activeId)), "active job directory preserved");
    await store.UpdateAsync(activeId, JobState.Cancelled, 100, "cancelled");
    Assert(await store.RemoveTerminalAsync(activeId), "cancelled test job removed");

    var cancellationId = Guid.NewGuid();
    await store.CreateAsync(request with { JobId = cancellationId }, new MemoryStream(bytes), CancellationToken.None);
    await store.UpdateAsync(cancellationId, JobState.Extracting, 40, "extracting");
    var signalled = false;
    Assert(await store.RequestCancellationAsync(cancellationId, () => signalled = true) == CancellationOutcome.Accepted && signalled,
        "active cancellation is persisted and signalled");
    try
    {
        await store.UpdateAsync(cancellationId, JobState.ReadyToPublish, 100, "ready_to_publish");
        throw new Exception("Assertion failed: cancelled active job cannot complete");
    }
    catch (OperationCanceledException) { }
    await store.UpdateAsync(cancellationId, JobState.Cancelled, 100, "cancelled");
    Assert(await store.RequestCancellationAsync(cancellationId, () => throw new Exception("must not signal")) == CancellationOutcome.AlreadyTerminal,
        "terminal cancellation is rejected without altering state");
    await store.UpdateAsync(cancellationId, JobState.ReadyToPublish, 100, "late_completion");
    Assert(store.Get(cancellationId)?.State == JobState.Cancelled, "terminal state cannot be overwritten");
    var cancelUnknownId = Guid.NewGuid();
    await store.CreateAsync(request with { JobId = cancelUnknownId }, new MemoryStream(bytes), CancellationToken.None);
    await store.UpdateAsync(cancelUnknownId, JobState.Extracting, 40, "extracting");
    await store.RequestCancellationAsync(cancelUnknownId, () => { });
    await store.UpdateAsync(cancelUnknownId, JobState.Failed, 100, "native_extraction",
        new JobError("NX_ADAPTER_TERMINATION_UNCONFIRMED", "Pipe remains open.", false, "native_extraction"));
    Assert(store.Get(cancelUnknownId)?.Error?.Code == "NX_ADAPTER_TERMINATION_UNCONFIRMED" &&
           !await store.RemoveTerminalAsync(cancelUnknownId), "unconfirmed descendants remain protected after cancellation");
    var restartCases = new[]
    {
        (State: JobState.Reconstructing, Expected: JobState.Cancelled),
        (State: JobState.Extracting, Expected: JobState.Failed),
        (State: JobState.Validating, Expected: JobState.Cancelled)
    };
    var restartIds = new List<(Guid Id, JobState Expected)>();
    foreach (var testCase in restartCases)
    {
        var restartId = Guid.NewGuid();
        await store.CreateAsync(request with { JobId = restartId }, new MemoryStream(bytes), CancellationToken.None);
        await store.UpdateAsync(restartId, testCase.State, 40, "active");
        Assert(await store.RequestCancellationAsync(restartId, () => { }) == CancellationOutcome.Accepted,
            "restart fixture cancellation accepted");
        restartIds.Add((restartId, testCase.Expected));
    }
    var interruptedAdapterId = Guid.NewGuid();
    await store.CreateAsync(request with { JobId = interruptedAdapterId }, new MemoryStream(bytes), CancellationToken.None);
    await store.UpdateAsync(interruptedAdapterId, JobState.Extracting, 40, "starting_nx_adapter");
    var interruptedValidationId = Guid.NewGuid();
    await store.CreateAsync(request with { JobId = interruptedValidationId }, new MemoryStream(bytes), CancellationToken.None);
    await store.UpdateAsync(interruptedValidationId, JobState.Validating, 80, "validating_outputs");
    var restartStore = new JobStore(configuration);
    restartStore.Load();
    Assert(restartIds.All(item => restartStore.Get(item.Id)?.State == item.Expected),
        "restart retains cancellation without relaunching adapter");
    var unknownId = restartIds.Single(item => item.Expected == JobState.Failed).Id;
    Assert(restartStore.Get(unknownId)?.Error?.Code == "NX_ADAPTER_TERMINATION_UNCONFIRMED" &&
           restartStore.Get(unknownId)?.Error?.Retryable == false, "restart reports unconfirmed adapter termination");
    Assert(restartStore.Get(interruptedAdapterId)?.State == JobState.Failed &&
           restartStore.Get(interruptedAdapterId)?.Error?.Code == "NX_ADAPTER_TERMINATION_UNCONFIRMED",
        "restart never automatically relaunches an unconfirmed adapter");
    var recoveredJournal = JsonSerializer.Deserialize<JobRecord>(await File.ReadAllTextAsync(
        Path.Combine(restartStore.DirectoryFor(interruptedValidationId), "job.json")), new JsonSerializerOptions(JsonSerializerDefaults.Web));
    Assert(recoveredJournal?.State == JobState.Queued && recoveredJournal.Stage == "recovered",
        "safe recovery state is persisted to the journal");
    Assert(!await restartStore.RemoveTerminalAsync(interruptedAdapterId) &&
           Directory.Exists(restartStore.DirectoryFor(interruptedAdapterId)),
        "retention preserves workspace when adapter termination is unconfirmed");
    var failedTerminationId = Guid.NewGuid();
    await store.CreateAsync(request with { JobId = failedTerminationId }, new MemoryStream(bytes), CancellationToken.None);
    await store.UpdateAsync(failedTerminationId, JobState.Failed, 100, "native_extraction",
        new JobError("NX_ADAPTER_TERMINATION_FAILED", "Unconfirmed process exit.", false, "native_extraction"));
    Assert(!await store.RemoveTerminalAsync(failedTerminationId) && Directory.Exists(store.DirectoryFor(failedTerminationId)),
        "retention preserves workspace after failed adapter termination");
    Assert(metrics.Render(store).Contains("modelryx_nx_jobs_retained_unconfirmed_termination 2"),
        "metrics expose retained unconfirmed adapter termination");
    var secondRestartStore = new JobStore(configuration);
    secondRestartStore.Load();
    Assert(restartIds.All(item => secondRestartStore.Get(item.Id)?.State == item.Expected),
        "cancellation recovery result is persisted");

    Assert(File.Exists(fakeAdapter), "test-only fake adapter built");
    var successId = Guid.NewGuid();
    var successRequest = request with
    {
        JobId = successId,
        RequiredOutputs = ["native-snapshot", "part-metadata", "model-preview", "STEP"]
    };
    await store.CreateAsync(successRequest, new MemoryStream(bytes), CancellationToken.None);
    var badSourceId = Guid.NewGuid();
    await store.CreateAsync(request with { JobId = badSourceId, Source = request.Source with { Sha256 = new string('0', 64) } },
        new MemoryStream(bytes), CancellationToken.None);
    var partialId = Guid.NewGuid();
    await store.CreateAsync(request with { JobId = partialId,
        Configuration = new ConfigurationContract("test-partial-without-warning") },
        new MemoryStream(bytes), CancellationToken.None);
    var invalidPreferredId = Guid.NewGuid();
    await store.CreateAsync(request with { JobId = invalidPreferredId,
        Configuration = new ConfigurationContract("test-invalid-preferred-step"), PreferredOutputs = ["step"] },
        new MemoryStream(bytes), CancellationToken.None);
    var incompleteMetadataId = Guid.NewGuid();
    await store.CreateAsync(request with { JobId = incompleteMetadataId,
        Configuration = new ConfigurationContract("test-incomplete-metadata") },
        new MemoryStream(bytes), CancellationToken.None);
    var missingPreferredId = Guid.NewGuid();
    await store.CreateAsync(request with { JobId = missingPreferredId, PreferredOutputs = ["glb"] },
        new MemoryStream(bytes), CancellationToken.None);
    var missingRequiredId = Guid.NewGuid();
    await store.CreateAsync(request with { JobId = missingRequiredId, RequiredOutputs = ["native-snapshot", "glb"] },
        new MemoryStream(bytes), CancellationToken.None);
    byte[] packageBytes;
    using (var package = new MemoryStream())
    {
        using (var archive = new ZipArchive(package, ZipArchiveMode.Create, true))
        {
            foreach (var (name, content) in new[]
            {
                ("root.prt", "native root"),
                ("adapter-request.json", "source request evidence"),
                ("adapter/nx.snapshot.json", "source snapshot evidence"),
                ("adapter/output/model.step", "source representation evidence")
            })
            {
                using var writer = new StreamWriter(archive.CreateEntry(name).Open());
                writer.Write(content);
            }
        }
        packageBytes = package.ToArray();
    }
    // ZIP-like native bytes stay intact; only the declared media type selects reconstruction.
    using (var stagingProcessor = new JobProcessor(new JobQueue(), store, new JobCancellationRegistry(),
        new StepWorkerClient(new HttpClient(), configuration), configuration, metrics, NullLogger<JobProcessor>.Instance))
    {
        var stageSource = typeof(JobProcessor).GetMethod("StageSourceAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var upload = Path.Combine(root, "zip-like-native.upload");
        await File.WriteAllBytesAsync(upload, packageBytes);
        var staged = await (Task<string>)stageSource.Invoke(stagingProcessor,
            [upload, Path.Combine(root, "native-staging"), "root.prt", false, CancellationToken.None])!;
        Assert((await File.ReadAllBytesAsync(staged)).SequenceEqual(packageBytes),
            "native media type preserves ZIP-like bytes instead of extracting them");
    }
    var packageId = Guid.NewGuid();
    var packageRequest = request with { JobId = packageId,
        Source = new SourceContract("96151b4c-ac01-4e5e-84ec-c55c21441a5a", Convert.ToHexString(SHA256.HashData(packageBytes)).ToLowerInvariant(),
            packageBytes.Length, "root.prt") };
    await store.CreateAsync(packageRequest, new MemoryStream(packageBytes), CancellationToken.None, sourceIsPackage: true);
    var invalidJobs = new List<Guid>();
    foreach (var mode in new[] { "test-duplicate", "test-source-output", "test-unrequested", "test-uppercase-invalid-step",
        "test-snapshot-missing", "test-snapshot-path", "test-snapshot-media", "test-snapshot-provenance",
        "test-invalid-status", "test-no-version", "test-empty-warning", "test-success-with-error", "test-invalid-error",
        "test-oversized-snapshot", "test-mismatched-snapshot", "test-foreign-failure", "test-version-failure",
        "test-failure-no-error", "test-nonportable-output" })
    {
        var invalidId = Guid.NewGuid();
        invalidJobs.Add(invalidId);
        await store.CreateAsync(successRequest with { JobId = invalidId, Configuration = new ConfigurationContract(mode) },
            new MemoryStream(bytes), CancellationToken.None);
    }
    var longId = Guid.NewGuid();
    var oversizedId = Guid.NewGuid();
    var timeoutId = Guid.NewGuid();
    var stderrId = Guid.NewGuid();
    var diagnosticsId = Guid.NewGuid();
    var diagnosticsOverflowId = Guid.NewGuid();
    await store.CreateAsync(request with { JobId = longId, Configuration = new ConfigurationContract("test-long-result") },
        new MemoryStream(bytes), CancellationToken.None);
    await store.CreateAsync(request with { JobId = oversizedId, Configuration = new ConfigurationContract("test-oversized-result") },
        new MemoryStream(bytes), CancellationToken.None);
    await store.CreateAsync(request with { JobId = timeoutId, Configuration = new ConfigurationContract("test-timeout") },
        new MemoryStream(bytes), CancellationToken.None);
    await store.CreateAsync(request with { JobId = stderrId, Configuration = new ConfigurationContract("test-large-stderr") },
        new MemoryStream(bytes), CancellationToken.None);
    await store.CreateAsync(request with { JobId = diagnosticsId, Configuration = new ConfigurationContract("test-diagnostics") },
        new MemoryStream(bytes), CancellationToken.None);
    await store.CreateAsync(request with { JobId = diagnosticsOverflowId, Configuration = new ConfigurationContract("test-diagnostics-overflow") },
        new MemoryStream(bytes), CancellationToken.None);
    var queue = new JobQueue();
    var cancellations = new JobCancellationRegistry();
    var processor = new JobProcessor(queue, store, cancellations, configuration, metrics,
        NullLogger<JobProcessor>.Instance);
    await processor.StartAsync(CancellationToken.None);
    // This is a serial queue of valid jobs, malformed adapters and intentional timeouts.
    // Budget for every queued native timeout; stopping the host early only requeues untested jobs.
    var deadline = DateTimeOffset.UtcNow.AddSeconds(30 + 3 * store.List().Count(item => item.State == JobState.Queued));
    while (DateTimeOffset.UtcNow < deadline &&
           (store.Get(successId)?.State is not (JobState.ReadyToPublish or JobState.Partial or JobState.Failed) ||
            store.Get(partialId)?.State is not (JobState.ReadyToPublish or JobState.Partial or JobState.Failed) ||
            store.Get(invalidPreferredId)?.State is not (JobState.ReadyToPublish or JobState.Partial or JobState.Failed) ||
            store.Get(incompleteMetadataId)?.State is not (JobState.ReadyToPublish or JobState.Partial or JobState.Failed) ||
            store.Get(missingPreferredId)?.State is not (JobState.ReadyToPublish or JobState.Partial or JobState.Failed) ||
            store.Get(missingRequiredId)?.State is not (JobState.ReadyToPublish or JobState.Partial or JobState.Failed) ||
            store.Get(packageId)?.State is not (JobState.ReadyToPublish or JobState.Partial or JobState.Failed) ||
            store.Get(badSourceId)?.State is not (JobState.ReadyToPublish or JobState.Partial or JobState.Failed) ||
            store.Get(longId)?.State is not (JobState.ReadyToPublish or JobState.Partial or JobState.Failed) ||
            store.Get(oversizedId)?.State is not (JobState.ReadyToPublish or JobState.Partial or JobState.Failed) ||
            store.Get(timeoutId)?.State is not (JobState.ReadyToPublish or JobState.Partial or JobState.Failed) ||
            store.Get(stderrId)?.State is not (JobState.ReadyToPublish or JobState.Partial or JobState.Failed) ||
            store.Get(diagnosticsId)?.State is not (JobState.ReadyToPublish or JobState.Partial or JobState.Failed) ||
            store.Get(diagnosticsOverflowId)?.State is not (JobState.ReadyToPublish or JobState.Partial or JobState.Failed) ||
            invalidJobs.Any(invalidId => store.Get(invalidId)?.State is not (JobState.ReadyToPublish or JobState.Partial or JobState.Failed))))
        await Task.Delay(50);
    await processor.StopAsync(CancellationToken.None);
    var completed = store.Get(successId)!;
    Assert(store.Get(badSourceId)?.Error?.Code == "NX_SOURCE_INVALID" &&
           store.Get(badSourceId)?.Error?.Stage == "verifying_source", "source digest mismatch has a source-specific failure");
    Assert(completed.State == JobState.ReadyToPublish, $"fake adapter job ready, actual {completed.State}: {completed.Error?.Message}");
    Assert(store.Get(diagnosticsId)?.State == JobState.ReadyToPublish &&
           await File.ReadAllTextAsync(Path.Combine(store.DirectoryFor(diagnosticsId), "workspace", "adapter", "diagnostics", "adapter.log")) == "workspace-contained diagnostic",
        "adapter diagnostics and working directory are isolated to the job workspace");
    Assert(store.Get(diagnosticsOverflowId)?.Error?.Code == "NX_ADAPTER_DIAGNOSTICS_EXCEEDED",
        "oversized native diagnostics fail with a bounded, non-retryable error");
    foreach (var corrupt in new Func<CadJobResult, CadJobResult>[]
    {
        result => result with { JobId = Guid.NewGuid() },
        result => result with { SourceSha256 = new string('0', 64) },
        result => result with { Outputs = result.Outputs.Concat([result.Outputs[0]]).ToArray() },
        result => result with { Outputs = result.Outputs.Select((output, index) => index == 0 ? output with { MediaType = "text/html" } : output).ToArray() },
        result => result with { Outputs = [] },
        result => result with { Status = "partial" },
        result => result with { Warnings = ["contradicts complete status"] }
    })
    {
        var invalidId = Guid.NewGuid();
        invalidJournalIds.Add(invalidId);
        Directory.CreateDirectory(store.DirectoryFor(invalidId));
        var result = completed.Result! with { JobId = invalidId,
            Outputs = completed.Result!.Outputs.Select(output => output with {
                DownloadUrl = $"/api/v1/jobs/{invalidId}/outputs/{Uri.EscapeDataString(output.Role)}" }).ToArray() };
        var invalid = completed with { Id = invalidId, Request = completed.Request with { JobId = invalidId }, Result = corrupt(result) };
        await File.WriteAllTextAsync(Path.Combine(store.DirectoryFor(invalidId), "job.json"),
            JsonSerializer.Serialize(invalid, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    }
    foreach (var corrupt in new Func<JobRecord, JobRecord>[]
    {
        job => job with { Progress = 99 },
        job => job with { CancellationRequested = true },
        job => job with { Error = new JobError("TEST", "bad", false, "test") }
    })
    {
        var invalidId = Guid.NewGuid();
        invalidJournalIds.Add(invalidId);
        Directory.CreateDirectory(store.DirectoryFor(invalidId));
        var result = completed.Result! with { JobId = invalidId,
            Outputs = completed.Result!.Outputs.Select(output => output with {
                DownloadUrl = $"/api/v1/jobs/{invalidId}/outputs/{Uri.EscapeDataString(output.Role)}" }).ToArray() };
        var invalid = corrupt(completed with { Id = invalidId, Request = completed.Request with { JobId = invalidId }, Result = result });
        await File.WriteAllTextAsync(Path.Combine(store.DirectoryFor(invalidId), "job.json"),
            JsonSerializer.Serialize(invalid, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    }
    var partialWithoutWarningsId = Guid.NewGuid();
    invalidJournalIds.Add(partialWithoutWarningsId);
    Directory.CreateDirectory(store.DirectoryFor(partialWithoutWarningsId));
    var partialJob = store.Get(partialId)!;
    var partialResult = partialJob.Result! with { JobId = partialWithoutWarningsId, Warnings = [],
        Outputs = partialJob.Result!.Outputs.Select(output => output with {
            DownloadUrl = $"/api/v1/jobs/{partialWithoutWarningsId}/outputs/{Uri.EscapeDataString(output.Role)}" }).ToArray() };
    var corruptPartial = partialJob with { Id = partialWithoutWarningsId,
        Request = partialJob.Request with { JobId = partialWithoutWarningsId }, Result = partialResult };
    await File.WriteAllTextAsync(Path.Combine(store.DirectoryFor(partialWithoutWarningsId), "job.json"),
        JsonSerializer.Serialize(corruptPartial, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    var resultRecovery = new JobStore(configuration);
    resultRecovery.Load();
    Assert(resultRecovery.Get(successId)?.Result is not null && resultRecovery.Get(partialId)?.Result is not null &&
        invalidJournalIds.All(invalidId => resultRecovery.Get(invalidId) is null),
        "recovery retains valid terminal results and rejects corrupt result journals");
    Assert(completed.Result?.Outputs.Select(item => item.Role).ToHashSet(StringComparer.OrdinalIgnoreCase)
        .IsSupersetOf(["native-snapshot", "part-metadata", "model-preview", "step"]) == true, "terminal output roles");
    Assert(File.Exists(Path.Combine(store.DirectoryFor(successId), "output", "result-manifest.json")), "terminal manifest persisted");
    Assert(completed.Result!.Outputs.All(item => item.Sha256.Length == 64 && item.Size > 0), "terminal output hashes and sizes");
    Assert(completed.Result.Outputs.Single(item => item.Role == "native-snapshot").Provenance?["source_role"] ==
           "authoritative-native-evidence", "native evidence provenance");
    Assert(completed.Result.Outputs.Single(item => item.Role == "part-metadata").Provenance?["generator"] ==
           "modelryx-nx-core", "normalized metadata provenance");
    Assert(completed.Result.Outputs.Single(item => item.Role == "step").Provenance?["generator"] ==
           "test-only-fake-nx-step", "derived STEP provenance");
    Assert(store.Get(partialId)?.State == JobState.Partial &&
           store.Get(partialId)?.Result?.Status == "partial", "adapter partial status is preserved without warnings");
    var invalidPreferred = store.Get(invalidPreferredId)!;
    Assert(store.Get(incompleteMetadataId)?.State == JobState.Partial &&
           store.Get(incompleteMetadataId)?.Result?.Warnings.Any(warning => warning.Contains("geometry quality is unavailable")) == true,
        "incomplete normalized metadata produces a partial job");
    Assert(invalidPreferred.State == JobState.Partial &&
           invalidPreferred.Result?.Outputs.Any(item => item.Role == "native-snapshot") == true &&
           invalidPreferred.Result.Outputs.All(item => item.Role != "step") &&
           invalidPreferred.Result.Warnings.Count(warning => warning.Contains("Preferred output", StringComparison.OrdinalIgnoreCase) &&
               warning.Contains("step", StringComparison.OrdinalIgnoreCase)) == 1 &&
           invalidPreferred.Result.Warnings.Any(warning => warning.Contains("rejected")),
        "invalid preferred representation preserves native evidence as partial");
    Assert(store.Get(missingPreferredId)?.State == JobState.Partial &&
           store.Get(missingPreferredId)?.Result?.Outputs.Any(item => item.Role == "native-snapshot") == true,
        "missing preferred representation retains native evidence");
    Assert(store.Get(missingRequiredId)?.State == JobState.Failed && store.Get(missingRequiredId)?.Error?.Code == "NX_OUTPUT_INVALID",
        "missing required representation fails job");
    Assert(store.Get(missingRequiredId)?.Error?.Message.Contains("STEP-to-GLB fallback is not configured") == true,
        "missing required GLB explains that no configured fallback can produce it");
    Assert(invalidJobs.All(invalidId => store.Get(invalidId)?.State == JobState.Failed &&
        store.Get(invalidId)?.Error?.Code == "NX_OUTPUT_INVALID"),
        "invalid adapter output and native snapshot declarations are rejected");
    Assert(store.Get(longId)?.State == JobState.Partial && store.Get(longId)?.Result?.Warnings.Single().Length == 6000,
        "large valid adapter JSON is parsed in full");
    Assert(store.Get(oversizedId)?.State == JobState.Failed && store.Get(oversizedId)?.Error?.Code == "NX_OUTPUT_INVALID",
        "oversized adapter JSON is rejected");
    Assert(store.Get(timeoutId)?.State == JobState.Failed && store.Get(timeoutId)?.Error?.Code == "NX_ADAPTER_TIMEOUT" &&
           store.Get(timeoutId)?.Error?.Retryable == true, "adapter timeout receives retryable timeout classification");
    Assert(store.Get(stderrId)?.State == JobState.ReadyToPublish,
        "native stdout progress and large stderr do not corrupt the filed adapter result");
    var packageJob = store.Get(packageId)!;
    Assert(packageJob.State == JobState.ReadyToPublish, $"package job ready: {packageJob.Error?.Message}");
    var packageSource = Path.Combine(store.DirectoryFor(packageId), "workspace", "source");
    Assert(await File.ReadAllTextAsync(Path.Combine(packageSource, "root.prt")) == "native root" &&
           await File.ReadAllTextAsync(Path.Combine(packageSource, "adapter-request.json")) == "source request evidence" &&
           await File.ReadAllTextAsync(Path.Combine(packageSource, "adapter", "nx.snapshot.json")) == "source snapshot evidence" &&
           await File.ReadAllTextAsync(Path.Combine(packageSource, "adapter", "output", "model.step")) == "source representation evidence",
        "source package files resembling adapter outputs are preserved");

    var apiExecutable = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "src",
        "Modelryx.NX.Api", "bin", buildConfiguration, "net8.0", "Modelryx.NX.Api.exe"));
    var start = new ProcessStartInfo(apiExecutable)
    {
        UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true
    };
    start.ArgumentList.Add("--urls"); start.ArgumentList.Add("http://127.0.0.1:0");
    start.Environment["Worker__DataDirectory"] = Path.Combine(root, "http-data");
    start.Environment["Worker__ApiKey"] = "test-worker-key";
    start.Environment["Worker__AdapterExecutable"] = fakeAdapter;
    start.Environment["Worker__ProcessingEnabled"] = "true";
    start.Environment["Worker__AllowUnqualifiedAdapter"] = "true";
    start.Environment["Worker__NativeProcessingQualified"] = "false";
    start.Environment["Worker__MaxUploadBytes"] = WorkerBoundaryChecks.UploadLimit.ToString(System.Globalization.CultureInfo.InvariantCulture);
    using var apiProcess = Process.Start(start) ?? throw new Exception("Unable to start test API.");
    var stderrTask = apiProcess.StandardError.ReadToEndAsync();
    Task<string>? stdoutTask = null;
    try
    {
        string? address = null;
        using var startupTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (await apiProcess.StandardOutput.ReadLineAsync(startupTimeout.Token) is { } line)
        {
            var marker = "Now listening on: ";
            var index = line.IndexOf(marker, StringComparison.Ordinal);
            if (index >= 0) { address = line[(index + marker.Length)..].Trim(); break; }
        }
        Assert(address is not null, "test API started on loopback");
        stdoutTask = apiProcess.StandardOutput.ReadToEndAsync();
        using var client = new HttpClient { BaseAddress = new Uri(address!) };
        using var anonymousReadiness = await client.GetAsync("/ready");
        Assert(anonymousReadiness.StatusCode == HttpStatusCode.ServiceUnavailable,
            "anonymous readiness preserves qualification checks without requiring a worker key");
        using var anonymousCapabilities = await client.GetAsync("/api/v1/capabilities");
        Assert(anonymousCapabilities.StatusCode == HttpStatusCode.Unauthorized,
            "capabilities still require a worker key");
        client.DefaultRequestHeaders.Add("X-Modelryx-Worker-Key", "test-worker-key");
        using var capabilities = await client.GetAsync("/api/v1/capabilities");
        var capabilitiesJson = JsonNode.Parse(await capabilities.Content.ReadAsStringAsync());
        Assert(capabilitiesJson?["cadVersion"] is null, "no CAD version is reported before NX has run");
        Assert(capabilitiesJson?["contractVersion"]?.GetValue<string>() == "1.0" &&
               capabilitiesJson?["workerName"]?.GetValue<string>() == "Siemens NX" &&
               !string.IsNullOrWhiteSpace(capabilitiesJson?["workerVersion"]?.GetValue<string>()) &&
               capabilitiesJson?["dependencyAnalysis"]?.GetValue<bool>() == false &&
               capabilitiesJson?["outputRoles"]?.AsArray().Count == 0,
            "HTTP capabilities expose the server contract without advertising unqualified outputs");
        Assert(capabilities.StatusCode == HttpStatusCode.OK &&
               capabilitiesJson?["capabilities"]?.AsArray().Count == 0 &&
               capabilitiesJson?["documentKinds"]?.AsArray().Count == 0 &&
               capabilitiesJson?["development"]?["enabled"]?.GetValue<bool>() == true &&
               capabilitiesJson?["development"]?["documentKinds"]?.AsArray().Select(node => node!.GetValue<string>()).SequenceEqual(["part", "assembly"]) == true &&
               capabilitiesJson?["development"]?["capabilities"]?.AsArray().Select(node => node!.GetValue<string>()).SequenceEqual(
                   ["metadata-v1", "model-preview-v1", "assembly-occurrences-v1", "dependency-discovery-v1"]) == true,
            "HTTP unqualified host keeps production capabilities empty while disclosing development-only assembly evidence");
        using var readiness = await client.GetAsync("/ready");
        var readinessJson = JsonNode.Parse(await readiness.Content.ReadAsStringAsync());
        Assert(readiness.StatusCode == HttpStatusCode.ServiceUnavailable &&
               readinessJson?["status"]?.GetValue<string>() == "not_ready" &&
               readinessJson?["reasonCode"]?.GetValue<string>() == "NX_NATIVE_PROCESSING_UNQUALIFIED",
            "HTTP unqualified host exposes a machine-readable readiness reason");
        Assert(readiness.Headers.RetryAfter?.Delta == TimeSpan.FromSeconds(60),
            "an unqualified host asks Modelryx to look again in a minute");
        var probeScript = Path.Combine(Directory.GetCurrentDirectory(), "scripts",
            "Test-NxWorkerEndpoint.ps1");
        Assert(File.Exists(probeScript), "NX endpoint probe script is included in the repository");
        var probeStart = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            CreateNoWindow = true
        };
        probeStart.ArgumentList.Add("-NoProfile");
        probeStart.ArgumentList.Add("-ExecutionPolicy");
        probeStart.ArgumentList.Add("Bypass");
        probeStart.ArgumentList.Add("-File");
        probeStart.ArgumentList.Add(probeScript);
        probeStart.ArgumentList.Add("-WorkerUrl");
        probeStart.ArgumentList.Add(address!);
        probeStart.ArgumentList.Add("-WorkerKey");
        probeStart.ArgumentList.Add("test-worker-key");
        using var probe = Process.Start(probeStart) ?? throw new Exception("Unable to start NX endpoint probe.");
        var probeOutputTask = probe.StandardOutput.ReadToEndAsync();
        var probeErrorTask = probe.StandardError.ReadToEndAsync();
        await probe.WaitForExitAsync();
        var probeOutput = await probeOutputTask;
        var probeError = await probeErrorTask;
        Assert(probe.ExitCode == 0 && probeOutput.Contains("NOT_READY", StringComparison.Ordinal) &&
               probeOutput.Contains("NX_NATIVE_PROCESSING_UNQUALIFIED", StringComparison.Ordinal),
            $"NX endpoint probe reports the unqualified host without submitting jobs: {probeError}");
        foreach (var field in new[] { "cadSystem", "source", "sha256", "rootPath" })
        {
            var json = JsonSerializer.SerializeToNode(request, new JsonSerializerOptions(JsonSerializerDefaults.Web))!.AsObject();
            if (field is "sha256" or "rootPath") json["source"]![field] = null;
            else json[field] = null;
            using var form = new MultipartFormDataContent();
            form.Add(new StringContent(json.ToJsonString()), "request", "request.json");
            form.Add(new ByteArrayContent(bytes), "source", "root.prt");
            using var response = await client.PostAsync("/api/v1/jobs", form);
            Assert(response.StatusCode == HttpStatusCode.BadRequest, $"HTTP rejects missing {field}: {response.StatusCode}");
        }
        using (var duplicateForm = new MultipartFormDataContent())
        {
            duplicateForm.Add(new StringContent("{}"), "request", "request.json");
            duplicateForm.Add(new StringContent("{}"), "request", "request2.json");
            duplicateForm.Add(new ByteArrayContent(bytes), "source", "root.prt");
            using var response = await client.PostAsync("/api/v1/jobs", duplicateForm);
            Assert(response.StatusCode == HttpStatusCode.BadRequest, "HTTP rejects duplicate request files");
        }
        using (var largeForm = new MultipartFormDataContent())
        {
            largeForm.Add(new StringContent(new string('x', 65537)), "request", "request.json");
            largeForm.Add(new ByteArrayContent(bytes), "source", "root.prt");
            using var response = await client.PostAsync("/api/v1/jobs", largeForm);
            Assert(response.StatusCode == HttpStatusCode.BadRequest, "HTTP rejects oversized request JSON");
        }
        using var validForm = new MultipartFormDataContent();
        validForm.Add(new StringContent(JsonSerializer.Serialize(request with { JobId = Guid.NewGuid() },
            new JsonSerializerOptions(JsonSerializerDefaults.Web))), "request", "request.json");
        validForm.Add(new ByteArrayContent(bytes), "source", "root.prt");
        using var accepted = await client.PostAsync("/api/v1/jobs", validForm);
        Assert(accepted.StatusCode == HttpStatusCode.Accepted, $"HTTP accepts valid multipart job: {accepted.StatusCode}");
        var httpCancellationId = Guid.NewGuid();
        using var cancelForm = new MultipartFormDataContent();
        cancelForm.Add(new StringContent(JsonSerializer.Serialize(request with { JobId = httpCancellationId,
            Configuration = new ConfigurationContract("test-timeout") },
            new JsonSerializerOptions(JsonSerializerDefaults.Web))), "request", "request.json");
        cancelForm.Add(new ByteArrayContent(bytes), "source", "root.prt");
        using var cancelSubmission = await client.PostAsync("/api/v1/jobs", cancelForm);
        Assert(cancelSubmission.StatusCode == HttpStatusCode.Accepted, "HTTP accepts cancellable job");
        var cancelDeadline = DateTimeOffset.UtcNow.AddSeconds(15);
        string? stage = null;
        while (DateTimeOffset.UtcNow < cancelDeadline)
        {
            var status = JsonNode.Parse(await client.GetStringAsync($"/api/v1/jobs/{httpCancellationId}"));
            stage = status?["stage"]?.GetValue<string>();
            if (stage == "starting_nx_adapter") break;
            await Task.Delay(50);
        }
        Assert(stage == "starting_nx_adapter", "cancellable job reaches adapter stage");
        using var cancellation = await client.PostAsync($"/api/v1/jobs/{httpCancellationId}/cancel", null);
        Assert(cancellation.StatusCode == HttpStatusCode.Accepted, "HTTP accepts active cancellation");
        string? finalState = null;
        while (DateTimeOffset.UtcNow < cancelDeadline)
        {
            var status = JsonNode.Parse(await client.GetStringAsync($"/api/v1/jobs/{httpCancellationId}"));
            finalState = status?["state"]?.GetValue<string>();
            if (finalState == "Cancelled") break;
            await Task.Delay(50);
        }
        Assert(finalState == "Cancelled", $"active job reaches cancelled state: {finalState}");
        using var repeatedCancellation = await client.PostAsync($"/api/v1/jobs/{httpCancellationId}/cancel", null);
        Assert(repeatedCancellation.StatusCode == HttpStatusCode.Accepted, "HTTP terminal cancellation is idempotent");
        var repeatedStatus = JsonNode.Parse(await client.GetStringAsync($"/api/v1/jobs/{httpCancellationId}"));
        Assert(repeatedStatus?["state"]?.GetValue<string>() == "Cancelled", "terminal cancellation preserves state");

        await WorkerBoundaryChecks.CheckLargeUploadsAsync(client, root, request);
    }
    finally
    {
        if (!apiProcess.HasExited) apiProcess.Kill(true);
        await apiProcess.WaitForExitAsync();
        if (stdoutTask is not null) _ = await stdoutTask;
        _ = await stderrTask;
    }
    start.Environment["Worker__ApiKey"] = "";
    start.Environment["MODELRYX_INTERNAL_WORKER_KEY"] = "test-worker-key";
    start.Environment["Worker__NativeProcessingQualified"] = "true";
    start.Environment["Worker__AllowUnqualifiedAdapter"] = "false";
    start.Environment["Worker__DataDirectory"] = Path.Combine(root, "qualified-http-data");
    start.Environment["Worker__NativeLicenseFeatures"] = "nx_test_feature";
    start.Environment["MODELRYX_FAKE_PROBE_DELAY_MS"] = "3000";
    using var qualifiedApi = Process.Start(start) ?? throw new Exception("Unable to start qualified test API.");
    var qualifiedError = qualifiedApi.StandardError.ReadToEndAsync();
    Task<string>? qualifiedOutput = null;
    try
    {
        string? address = null;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (await qualifiedApi.StandardOutput.ReadLineAsync(timeout.Token) is { } line)
        {
            const string marker = "Now listening on: ";
            var index = line.IndexOf(marker, StringComparison.Ordinal);
            if (index >= 0) { address = line[(index + marker.Length)..].Trim(); break; }
        }
        Assert(address is not null, "qualified test API started");
        qualifiedOutput = qualifiedApi.StandardOutput.ReadToEndAsync();
        using var client = new HttpClient { BaseAddress = new Uri(address!) };
        using var ready = await client.GetAsync("/ready");
        var readyJson = JsonNode.Parse(await ready.Content.ReadAsStringAsync());
        Assert(ready.StatusCode == HttpStatusCode.ServiceUnavailable,
            "qualification alone cannot make a host ready without current required-license evidence");
        // IV-06: while the first license check runs, /ready says starting and asks Modelryx to look again soon.
        Assert(readyJson?["status"]?.GetValue<string>() == "starting" && ready.Headers.RetryAfter?.Delta == TimeSpan.FromSeconds(15),
            $"a starting worker sends status starting with Retry-After 15: {readyJson}");
        var readyDeadline = DateTimeOffset.UtcNow.AddSeconds(20);
        HttpStatusCode probed;
        do
        {
            await Task.Delay(200);
            using var again = await client.GetAsync("/ready");
            probed = again.StatusCode;
        }
        while (probed != HttpStatusCode.OK && DateTimeOffset.UtcNow < readyDeadline);
        Assert(probed == HttpStatusCode.OK, "the finished license probe makes the qualified host ready");
        client.DefaultRequestHeaders.Add("X-Modelryx-Worker-Key", "test-worker-key");
        var capabilities = JsonNode.Parse(await client.GetStringAsync("/api/v1/capabilities"))!;
        Assert(capabilities["cadVersion"]?.GetValue<string>() == "Siemens NX 2406.3000",
            "capabilities report the NX release the license probe observed");
        Assert(capabilities["contractVersion"]!.GetValue<string>() == "1.0" &&
               capabilities["cadSystem"]!.GetValue<string>() == "siemens_nx" &&
               capabilities["documentKinds"]!.AsArray().Select(node => node!.GetValue<string>()).SequenceEqual(["part"]) &&
               capabilities["sourceExtensions"]!.AsArray().Select(node => node!.GetValue<string>()).SequenceEqual([".prt"]) &&
               capabilities["outputRoles"]!.AsArray().Select(node => node!.GetValue<string>()).SequenceEqual(
                   ["native-snapshot", "part-metadata", "model-preview"]),
            "qualified HTTP capabilities satisfy the server registration publication profile");
    }
    finally
    {
        if (!qualifiedApi.HasExited) qualifiedApi.Kill(true);
        await qualifiedApi.WaitForExitAsync();
        if (qualifiedOutput is not null) _ = await qualifiedOutput;
        _ = await qualifiedError;
    }
}
finally
{
    if (Directory.Exists(root)) Directory.Delete(root, true);
}
Console.WriteLine("All NX API SDK-free tests passed.");

internal sealed class FailingUploadStream : Stream
{
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override int Read(byte[] buffer, int offset, int count) => throw new IOException("Simulated upload failure.");
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
        ValueTask.FromException<int>(new IOException("Simulated upload failure."));
    public override void Flush() => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

internal sealed class GatedUploadStream(byte[] content) : MemoryStream(content)
{
    public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public override async Task CopyToAsync(Stream destination, int bufferSize, CancellationToken cancellationToken)
    {
        Started.TrySetResult();
        await Release.Task.WaitAsync(cancellationToken);
        await base.CopyToAsync(destination, bufferSize, cancellationToken);
    }
}

internal sealed class StepWorkerHandler(byte[] glb, byte[]? conflictingGlb = null, string? validJobMarker = null,
    bool supportsComponents = true, byte[]? stepGlb = null, bool failComponents = false, TimeSpan? componentDelay = null,
    bool hold = false) : HttpMessageHandler
{
    private byte[]? _activeGlb;
    public List<string> Requests { get; } = [];
    public List<string> Keys { get; } = [];
    public bool UsedWorkerKey { get; private set; }
    public bool UsedIdempotencyKey { get; private set; }
    public bool UsedComponentUpload { get; private set; }
    public TaskCompletionSource ComponentStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.PathAndQuery.TrimStart('/');
        Requests.Add($"{request.Method} {path}");
        UsedWorkerKey |= request.Headers.TryGetValues("X-Modelryx-Worker-Key", out var key) && key.Single() == "step-worker-key";
        UsedIdempotencyKey |= request.Headers.TryGetValues("Idempotency-Key", out var idempotency) &&
            (idempotency.Single().StartsWith("nx-step:", StringComparison.Ordinal) || idempotency.Single().StartsWith("nx-components:", StringComparison.Ordinal));
        if (idempotency is not null) Keys.Add(idempotency.Single());
        if (request.Method == HttpMethod.Get && path == "capabilities")
            return Json(supportsComponents ? "{\"capabilities\":{\"component_bundle_to_glb\":true,\"component_bundle_input_units\":[\"millimeter\"]}}" : "{\"capabilities\":{\"component_bundle_to_glb\":true}}");
        if (request.Method == HttpMethod.Post && path == "api/v1/jobs")
        {
            var submittedSource = await request.Content!.ReadAsStringAsync(cancellationToken);
            UsedComponentUpload |= submittedSource.Contains("components.zip");
            var component = submittedSource.Contains("components.zip");
            if (component) ComponentStarted.TrySetResult();
            if (component && componentDelay is { } delay) await Task.Delay(delay, cancellationToken);
            if (component && failComponents) return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            _activeGlb = !component && stepGlb is not null ? stepGlb :
                validJobMarker is null || submittedSource.Contains(validJobMarker) ? glb : conflictingGlb ?? glb;
            return Json(hold ? "{\"id\":\"step-job\",\"state\":\"QUEUED\",\"error\":null}" : "{\"id\":\"step-job\",\"state\":\"READY\",\"error\":null}");
        }
        if (hold && path is "api/v1/jobs/step-job" or "api/v1/jobs/step-job/cancel")
            return Json("{\"id\":\"step-job\",\"state\":\"PROCESSING\",\"error\":null}");
        if (request.Method == HttpMethod.Get && path == "api/v1/jobs/step-job/glb")
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(_activeGlb ?? glb) };
        return new HttpResponseMessage(HttpStatusCode.NotFound);
    }

    private static HttpResponseMessage Json(string content) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(content, System.Text.Encoding.UTF8, "application/json")
    };
}


