using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Modelryx.NX.Api;
using Modelryx.NX.Core;

internal static class WorkerBoundaryChecks
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new Exception($"Assertion failed: {message}");
    }

    public static async Task CheckNativeConfigurationAsync(string root, string buildConfiguration)
    {
        var workspace = Path.Combine(root, "configuration-selection");
        Directory.CreateDirectory(workspace);
        await File.WriteAllTextAsync(Path.Combine(workspace, "root.prt"), "synthetic native source");
        var adapter = Path.GetFullPath(Path.Combine("nx_worker", "src", "Modelryx.NX.Adapter", "bin",
            buildConfiguration, "net8.0", "Modelryx.NX.Adapter.exe"));
        foreach (var selection in new[] { "arrangement", "reference-set", "saved-state" })
        {
            var request = new NxAdapterRequest("1.0", Guid.NewGuid(), workspace, "root.prt",
                "adapter/nx.snapshot.json", "adapter/output", ["native-snapshot"],
                Arrangement: selection == "arrangement" ? "Service" : null,
                ReferenceSet: selection == "reference-set" ? "MODEL" : null);
            var requestPath = Path.Combine(workspace, "request.json");
            await File.WriteAllTextAsync(requestPath, JsonSerializer.Serialize(request, JsonOptions));
            var start = new ProcessStartInfo(adapter)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            start.ArgumentList.Add("--request");
            start.ArgumentList.Add(requestPath);
            // Exercise the real entry point without starting or requiring a licensed NX session.
            start.Environment["modelryx_NX_NATIVE_ENABLED"] = "false";
            start.Environment["MODELRYX_NXOPEN_DIR"] = "";
            using var process = Process.Start(start)!;
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            try
            {
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));
                var result = JsonSerializer.Deserialize<NxAdapterResult>(await stdout, JsonOptions)!;
                Assert(result.Status == NxAdapterStatus.Failed && result.Outputs.Count == 0,
                    "unavailable native processing never publishes evidence");
                Assert(result.Error?.Code == "NX_NOT_INSTALLED",
                    $"{selection} selection never bypasses native availability checks");
                Assert(!File.Exists(Path.Combine(workspace, request.SnapshotPath)),
                    "unsupported configuration does not write a native snapshot");
            }
            finally
            {
                if (!process.HasExited) process.Kill(true);
                await process.WaitForExitAsync();
                _ = await stderr;
            }
        }
    }

    public static async Task CheckConverterCancellationAsync(string root, IConfiguration configuration,
        CadJobRequest request, byte[] source)
    {
        foreach (var mode in new[] { "preferred-timeout", "required-timeout", "job-cancellation" })
        {
            var settings = new ConfigurationBuilder().AddConfiguration(configuration)
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Worker:DataDirectory"] = Path.Combine(root, mode),
                    ["Worker:NativeTimeoutSeconds"] = "15",
                    ["StepWorker:ServiceUrl"] = "https://step-worker.test/",
                    ["StepWorker:ApiKey"] = "test-only",
                    ["StepWorker:TimeoutSeconds"] = mode == "job-cancellation" ? "30" : "1"
                }).Build();
            var store = new JobStore(settings);
            store.Load();
            var id = Guid.NewGuid();
            await store.CreateAsync(request with
            {
                JobId = id,
                RequiredOutputs = mode == "required-timeout" ? ["native-snapshot", "part-metadata", "glb"]
                    : ["native-snapshot", "part-metadata"],
                PreferredOutputs = mode == "required-timeout" ? [] : ["glb"]
            }, new MemoryStream(source), CancellationToken.None);
            var handler = new WaitingConverterHandler();
            using var http = new HttpClient(handler);
            var cancellations = new JobCancellationRegistry();
            using var processor = new JobProcessor(new JobQueue(), store, cancellations,
                new StepWorkerClient(http, settings), settings, new WorkerMetrics(), NullLogger<JobProcessor>.Instance);
            await processor.StartAsync(CancellationToken.None);
            try
            {
                await handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(20));
                if (mode == "job-cancellation")
                    await store.RequestCancellationAsync(id, () => cancellations.Cancel(id));
                var deadline = DateTimeOffset.UtcNow.AddSeconds(20);
                while (DateTimeOffset.UtcNow < deadline && store.Get(id)!.State is not
                       (JobState.Partial or JobState.ReadyToPublish or JobState.Failed or JobState.Cancelled))
                    await Task.Delay(25);
                var job = store.Get(id)!;
                if (mode == "preferred-timeout")
                    Assert(job.State == JobState.Partial && job.Result is { } result &&
                           new[] { "native-snapshot", "part-metadata" }
                               .All(role => result.Outputs.Any(output => output.Role == role)) &&
                           result.Outputs.All(output => output.Role is not ("glb" or "step")) &&
                           result.Warnings.Any(warning => warning.Contains("Preferred GLB STEP fallback failed")),
                        "optional converter timeout publishes only requested native evidence and metadata with a warning");
                else if (mode == "required-timeout")
                    Assert(job.State == JobState.Failed && job.Result is null,
                        "required converter timeout does not publish an incomplete result");
                else
                    Assert(job.State == JobState.Cancelled && job.Result is null && job.CancellationRequested,
                        "job cancellation during optional conversion remains cancellation");
            }
            finally { await processor.StopAsync(CancellationToken.None); }
        }
    }

    public const long UploadLimit = 129L * 1024 * 1024;

    public static async Task CheckLargeUploadsAsync(HttpClient client, string root, CadJobRequest request)
    {
        var path = Path.Combine(root, "large-upload.prt");
        foreach (var size in new[] { UploadLimit, UploadLimit + 1 })
        {
            await using (var file = File.Create(path)) file.SetLength(size);
            await using var source = File.OpenRead(path);
            var hash = Convert.ToHexString(await SHA256.HashDataAsync(source)).ToLowerInvariant();
            source.Position = 0;
            using var form = new MultipartFormDataContent();
            var id = Guid.NewGuid();
            form.Add(new StringContent(JsonSerializer.Serialize(request with
            {
                JobId = id,
                Source = request.Source with { Size = size, Sha256 = hash }
            }, JsonOptions)), "request", "request.json");
            form.Add(new StreamContent(source), "source", "root.prt");
            using var response = await client.PostAsync("/api/v1/jobs", form);
            Assert(response.StatusCode == (size == UploadLimit ? HttpStatusCode.Accepted : HttpStatusCode.RequestEntityTooLarge),
                $"HTTP upload of {size} bytes respects the configured source limit: {response.StatusCode}");
            if (size == UploadLimit)
            {
                // The size check needs no native processing of this disposable 129 MiB fixture.
                using var cancellation = await client.PostAsync($"/api/v1/jobs/{id}/cancel", null);
            }
        }
    }

    private sealed class WaitingConverterHandler : HttpMessageHandler
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }
}


