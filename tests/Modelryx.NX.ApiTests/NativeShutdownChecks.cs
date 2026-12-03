using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Modelryx.NX.Api;

// Explicit opt-in: exercises the actual BackgroundService shutdown boundary with a licensed NX adapter.
internal static class NativeShutdownChecks
{
    public static async Task RunAsync(string repositoryDirectory, string nxDirectory)
    {
        var repo = Path.GetFullPath(repositoryDirectory);
        var workerRoot = Directory.Exists(Path.Combine(repo, "src", "Modelryx.NX.Adapter"))
            ? repo : Path.Combine(repo, "nx_worker");
        var nx = Path.GetFullPath(nxDirectory);
        var build = typeof(NativeShutdownChecks).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyConfigurationAttribute), false)
            .Cast<System.Reflection.AssemblyConfigurationAttribute>().Single().Configuration;
        var adapter = Path.GetFullPath(Path.Combine(workerRoot, $"src/Modelryx.NX.Adapter/bin/{build}/net8.0/Modelryx.NX.Adapter.exe"));
        var source = Path.Combine(nx, "UGOPEN/SampleNXOpenApplications/Java/Selection_UIStyler/Block.prt");
        Assert(File.Exists(adapter) && File.Exists(source), "Release adapter and Siemens sample exist");
        var run = Path.Combine(workerRoot, "artifacts/native-shutdown-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(run);
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true };
        var bytes = await File.ReadAllBytesAsync(source);
        var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Worker:DataDirectory"] = Path.Combine(run, "jobs"),
            ["Worker:AdapterExecutable"] = adapter,
            ["Worker:NativeTimeoutSeconds"] = "240",
            ["Worker:MaxAttempts"] = "2",
            ["Worker:RetryDelayMilliseconds"] = "0"
        }).Build();
        var environment = new Dictionary<string, string?>
        {
            ["MODELRYX_NXOPEN_DIR"] = Path.Combine(nx, "NXBIN/managed_core"),
            ["MODELRYX_NX_NATIVE_ENABLED"] = "true",
            ["UGII_BASE_DIR"] = nx,
            ["PATH"] = Path.Combine(nx, "NXBIN") + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH")
        };
        var previousEnvironment = environment.ToDictionary(pair => pair.Key, pair => Environment.GetEnvironmentVariable(pair.Key));
        foreach (var pair in environment) Environment.SetEnvironmentVariable(pair.Key, pair.Value);
        JobProcessor? processor = null;
        Process? native = null;
        try
        {
            var store = new JobStore(configuration);
            store.Load();
            var id = Guid.NewGuid();
            var request = new CadJobRequest("1.0", id, 1, "siemens_nx", "part",
                new SourceContract(id.ToString(), hash, bytes.Length, "block.prt"), null,
                ["native-snapshot", "part-metadata", "model-preview", "step"], [], DateTimeOffset.UtcNow.AddMinutes(15));
            await store.CreateAsync(request, new MemoryStream(bytes), CancellationToken.None);
            var baseline = Process.GetProcessesByName("Modelryx.NX.Adapter");
            var baselineIds = baseline.Select(process => process.Id).ToHashSet();
            foreach (var process in baseline) process.Dispose();
            processor = CreateProcessor(store, configuration);
            await processor.StartAsync(CancellationToken.None);
            var snapshot = Path.Combine(store.DirectoryFor(id), "workspace/adapter/nx.snapshot.json");
            await WaitAsync(() => File.Exists(snapshot) || IsTerminal(store.Get(id)), 180);
            Assert(File.Exists(snapshot) && store.Get(id)?.State == JobState.Extracting,
                "native snapshot captured while extraction remains active");
            foreach (var process in Process.GetProcessesByName("Modelryx.NX.Adapter"))
            {
                if (!baselineIds.Contains(process.Id) && string.Equals(process.MainModule?.FileName, adapter, StringComparison.OrdinalIgnoreCase))
                {
                    Assert(native is null, "one new test adapter exists");
                    native = process;
                }
                else process.Dispose();
            }
            Assert(native is not null && !native.HasExited, "actual NX adapter active before graceful stop");
            await StopAsync(processor);
            processor.Dispose();
            processor = null;
            Assert(native!.HasExited, "graceful stop terminated native adapter");
            var stopped = store.Get(id)!;
            await File.WriteAllTextAsync(Path.Combine(run, "stopped-job.json"), JsonSerializer.Serialize(stopped, json));
            Assert(stopped.State == JobState.Queued && stopped.Stage == "recovered_after_shutdown" &&
                stopped.Error?.Code == "WORKER_STOPPED" && stopped.Error.Retryable && stopped.ProcessingAttempts == 1,
                "confirmed graceful shutdown queues one recoverable attempt");
            Console.WriteLine("Graceful native shutdown verified; restarting processor.");

            var recoveredStore = new JobStore(configuration);
            recoveredStore.Load();
            Assert(recoveredStore.Get(id)?.State == JobState.Queued, "queued job recovered from disk");
            processor = CreateProcessor(recoveredStore, configuration);
            await processor.StartAsync(CancellationToken.None);
            await WaitAsync(() => IsTerminal(recoveredStore.Get(id)), 300);
            var completed = recoveredStore.Get(id)!;
            await File.WriteAllTextAsync(Path.Combine(run, "restarted-job.json"), JsonSerializer.Serialize(completed, json));
            Assert(completed.State is JobState.ReadyToPublish or JobState.Partial,
                $"restarted native job completed: {completed.Error}");
            Assert(completed.ProcessingAttempts == 2 && completed.Result?.Attempt == 1,
                "one additional processing attempt preserves request attempt identity");
            var filenames = new Dictionary<string, string>
            {
                ["native-snapshot"] = "nx.snapshot.json", ["part-metadata"] = "part-metadata.json",
                ["model-preview"] = "model-preview.json", ["step"] = "model.step"
            };
            foreach (var role in request.RequiredOutputs)
            {
                var manifest = completed.Result!.Outputs.Single(output => output.Role == role);
                var path = Path.Combine(recoveredStore.DirectoryFor(id), "output", filenames[role]);
                Assert(new FileInfo(path).Length == manifest.Size &&
                    Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(path))).ToLowerInvariant() == manifest.Sha256,
                    $"restarted {role} output matches manifest");
            }
            Assert(SHA256.HashData(await File.ReadAllBytesAsync(source)).SequenceEqual(SHA256.HashData(bytes)),
                "installed source unchanged");
            await StopAsync(processor);
            processor.Dispose();
            processor = null;
            await File.WriteAllTextAsync(Path.Combine(run, "checks.json"), JsonSerializer.Serialize(new[]
            {
                "Real NX snapshot captured before graceful BackgroundService.StopAsync",
                "Native adapter terminated; job queued with WORKER_STOPPED and one processing attempt",
                "New processor recovered job and completed exactly one additional processing attempt",
                "Request attempt identity preserved; all four output sizes and hashes verified; source unchanged"
            }, json));
            Console.WriteLine("PASS: Native graceful shutdown/restart. Evidence: " + run);
        }
        finally
        {
            if (processor is not null)
            {
                try { await StopAsync(processor); }
                finally { processor.Dispose(); }
            }
            native?.Dispose();
            foreach (var pair in previousEnvironment) Environment.SetEnvironmentVariable(pair.Key, pair.Value);
        }
    }

    private static JobProcessor CreateProcessor(JobStore store, IConfiguration configuration) =>
        new(new JobQueue(), store, new JobCancellationRegistry(), configuration,
            new WorkerMetrics(), NullLogger<JobProcessor>.Instance);
    private static async Task StopAsync(JobProcessor processor)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await processor.StopAsync(deadline.Token);
    }
    private static bool IsTerminal(JobRecord? job) => job?.State is JobState.ReadyToPublish or JobState.Partial
        or JobState.Failed or JobState.Cancelled or JobState.Expired;
    private static async Task WaitAsync(Func<bool> completed, int seconds)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(seconds);
        while (!completed() && DateTimeOffset.UtcNow < deadline) await Task.Delay(50);
        Assert(completed(), "native lifecycle check completed before deadline");
    }
    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("Assertion failed: " + message);
    }
}


