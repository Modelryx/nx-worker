using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Channels;
using Modelryx.NX.Core;

namespace Modelryx.NX.Api;

public sealed class JobQueue
{
    private readonly Channel<Guid> _channel = Channel.CreateBounded<Guid>(new BoundedChannelOptions(32)
        { FullMode = BoundedChannelFullMode.Wait, SingleReader = true, SingleWriter = false });
    private readonly HashSet<Guid> _pending = [];
    private readonly object _gate = new();
    public async ValueTask EnqueueAsync(Guid id, CancellationToken token)
    {
        lock (_gate) if (!_pending.Add(id)) return;
        try { await _channel.Writer.WriteAsync(id, token); }
        catch { lock (_gate) _pending.Remove(id); throw; }
    }
    public async IAsyncEnumerable<Guid> ReadAllAsync([EnumeratorCancellation] CancellationToken token)
    {
        await foreach (var id in _channel.Reader.ReadAllAsync(token))
        {
            lock (_gate) _pending.Remove(id);
            yield return id;
        }
    }
}

public sealed class JobCancellationRegistry
{
    private readonly Dictionary<Guid, CancellationTokenSource> _sources = new();
    private readonly object _gate = new();
    public CancellationTokenSource Register(Guid id, CancellationToken host)
    { lock (_gate) { var source = CancellationTokenSource.CreateLinkedTokenSource(host); _sources[id] = source; return source; } }
    public void Cancel(Guid id) { lock (_gate) if (_sources.TryGetValue(id, out var source)) source.Cancel(); }
    public void Complete(Guid id) { lock (_gate) if (_sources.Remove(id, out var source)) source.Dispose(); }
}

public sealed class JobProcessor(JobQueue queue, JobStore store, JobCancellationRegistry cancellations, StepWorkerClient stepWorker,
    IConfiguration configuration, WorkerMetrics metrics, ILogger<JobProcessor> logger, NxLicenseMonitor? licenseMonitor = null,
    NxNativeExecutionGate? nativeGate = null) : BackgroundService
{
    private readonly NxLicenseMonitor licenses = licenseMonitor ?? new NxLicenseMonitor(configuration);
    private readonly NxNativeExecutionGate executionGate = nativeGate ?? new NxNativeExecutionGate();
    public JobProcessor(JobQueue queue, JobStore store, JobCancellationRegistry cancellations,
        IConfiguration configuration, WorkerMetrics metrics, ILogger<JobProcessor> logger)
        : this(queue, store, cancellations, new StepWorkerClient(new HttpClient(), configuration), configuration, metrics, logger) { }

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private bool AssemblyStepFallbackAvailable => NativeCapabilities.AssemblyStepGlbAvailable(
        configuration.GetValue("Worker:NativeProcessingQualified", false),
        configuration.GetValue("Worker:AssemblyProcessingQualified", false),
        configuration.GetValue("Worker:AssemblyStepGlbEnabled", false),
        configuration.GetValue("Worker:AssemblyStepExportQualified", false),
        configuration.GetValue("Worker:AssemblyStepGlbQualified", false),
        configuration.GetValue("Worker:AllowUnqualifiedAdapter", false));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Enqueue recovery concurrently with reading so a full bounded queue cannot stall startup.
        var recovery = EnqueueRecoveredAsync(stoppingToken);
        try { await foreach (var id in queue.ReadAllAsync(stoppingToken)) await ProcessAsync(id, stoppingToken); }
        finally { await recovery; }
    }

    private async Task EnqueueRecoveredAsync(CancellationToken token)
    {
        foreach (var job in store.List().Where(item => item.State == JobState.Queued).ToArray())
            await queue.EnqueueAsync(job.Id, token);
    }

    private async Task ProcessAsync(Guid id, CancellationToken hostToken)
    {
        do
        {
            await ProcessAttemptAsync(id, hostToken);
        }
        while (!hostToken.IsCancellationRequested && store.Get(id) is { State: JobState.Queued, Stage: "retry_scheduled" });
    }

    private async Task ProcessAttemptAsync(Guid id, CancellationToken hostToken)
    {
        var job = store.Get(id);
        if (job is null || job.State != JobState.Queued) return;
        using var linked = cancellations.Register(id, hostToken);
        try
        {
            job = store.Get(id);
            if (job is null || job.State != JobState.Queued) return;
            if (job.CancellationRequested) linked.Cancel();
            linked.Token.ThrowIfCancellationRequested();
            if (job.Request.ExpiresAt <= DateTimeOffset.UtcNow)
            { await store.UpdateAsync(id, JobState.Expired, 100, "expired", token: linked.Token); return; }
            if (job.ProcessingAttempts >= Math.Max(1, configuration.GetValue("Worker:MaxAttempts", 3)))
            {
                await store.UpdateAsync(id, JobState.Failed, 100, "retry_limit",
                    new JobError("NX_RETRY_LIMIT_EXCEEDED", "The configured processing attempt limit has been reached.", false, "retry_limit"),
                    token: linked.Token);
                return;
            }
            job = await store.UpdateAsync(id, JobState.Queued, 5, "verifying_source",
                processingAttempts: job.ProcessingAttempts + 1, token: linked.Token);
            var directory = store.DirectoryFor(id);
            var upload = Path.Combine(directory, "source.upload");
            try { await VerifySourceAsync(upload, job.Request.Source, linked.Token); }
            catch (InvalidDataException error)
            { throw new AdapterFailureException("NX_SOURCE_INVALID", error.Message, false, "verifying_source"); }
            await store.UpdateAsync(id, JobState.Reconstructing, 20, "reconstructing_package", token: linked.Token);
            var workspace = Path.Combine(directory, "workspace");
            PrepareEmptyDirectory(workspace);
            var sourceWorkspace = Path.Combine(workspace, "source");
            Directory.CreateDirectory(sourceWorkspace);
            var root = await StageSourceAsync(upload, sourceWorkspace, job.Request.Source.RootPath, job.SourceIsPackage, linked.Token);
            var outputRelative = "adapter/output";
            var snapshotRelative = "adapter/nx.snapshot.json";
            Directory.CreateDirectory(Path.Combine(workspace, "adapter"));
            var wantsGlb = job.Request.RequiredOutputs.Concat(job.Request.PreferredOutputs ?? [])
                .Contains("glb", StringComparer.OrdinalIgnoreCase);
            var wantsComponentGeometry = job.Request.RequiredOutputs.Concat(job.Request.PreferredOutputs ?? [])
                .Contains("component-geometry", StringComparer.OrdinalIgnoreCase);
            var directGlbEnabled = job.Request.DocumentKind.Equals("part", StringComparison.OrdinalIgnoreCase) &&
                (configuration.GetValue("Worker:NativeGlbQualified", false) ||
                 configuration.GetValue("Worker:ReferenceGeometryEnabled", false) &&
                 (configuration.GetValue("Worker:ReferenceGeometryQualified", false) ||
                  !configuration.GetValue("Worker:NativeProcessingQualified", false) &&
                  configuration.GetValue("Worker:AllowUnqualifiedAdapter", false)));
            var useComponentBundle = (wantsGlb || wantsComponentGeometry) && job.Request.DocumentKind.Equals("assembly", StringComparison.OrdinalIgnoreCase) &&
                NativeCapabilities.AssemblyGlbAvailable(
                    configuration.GetValue("Worker:NativeProcessingQualified", false),
                    configuration.GetValue("Worker:AssemblyProcessingQualified", false),
                    configuration.GetValue("Worker:AssemblyGlbEnabled", false),
                    configuration.GetValue("Worker:AssemblyGlbQualified", false),
                    configuration.GetValue("Worker:AllowUnqualifiedAdapter", false));
            var useStepGlbFallback = wantsGlb && (!directGlbEnabled || useComponentBundle);
            var useAssemblyStepFallback = wantsGlb && job.Request.DocumentKind.Equals("assembly", StringComparison.OrdinalIgnoreCase) &&
                AssemblyStepFallbackAvailable;
            var adapterRoles = job.Request.RequiredOutputs.Concat(job.Request.PreferredOutputs ?? [])
                .Where(role => new[] { "native-snapshot", "step", "parasolid", "glb", "drawing-pdf", "drawing-representations", "presentation-representations" }
                    .Contains(role, StringComparer.OrdinalIgnoreCase) && (!useStepGlbFallback ||
                        !role.Equals("glb", StringComparison.OrdinalIgnoreCase)))
                // Keep STEP available for a converter fallback if a qualified direct GLB attempt
                // fails at runtime (for example, an nx_xr license cannot be acquired).
                .Append(useComponentBundle ? "component-bundle" : wantsGlb &&
                    job.Request.DocumentKind.Equals("part", StringComparison.OrdinalIgnoreCase) ? "step" : "native-snapshot")
                .Append(useAssemblyStepFallback ? "step" : "native-snapshot")
                .Append("native-snapshot").Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var request = new NxAdapterRequest("1.0", id, workspace,
                Path.GetRelativePath(workspace, root), snapshotRelative, outputRelative,
                adapterRoles,
                true, job.Request.Configuration?.Name, job.Request.Configuration?.ReferenceSet, "adapter/result.json");
            AdapterRequestValidator.Validate(request);
            var requestPath = Path.Combine(workspace, "adapter-request.json");
            await File.WriteAllTextAsync(requestPath, JsonSerializer.Serialize(request, JsonOptions), linked.Token);
            await store.UpdateAsync(id, JobState.Extracting, 40, "starting_nx_adapter", token: linked.Token);
            var adapterResult = await RunAdapterAsync(requestPath, id, linked.Token, job.Request.ExpiresAt);
            await store.UpdateAsync(id, JobState.Validating, 80, "validating_outputs", token: linked.Token);
            var result = await BuildResultAsync(job, request, adapterResult, directory, linked.Token);
            var finalState = result.Warnings.Count == 0 ? JobState.ReadyToPublish : JobState.Partial;
            await store.UpdateAsync(id, finalState, 100,
                finalState == JobState.Partial ? "partial" : "ready_to_publish", result: result, token: linked.Token);
        }
        catch (AdapterFailureException error)
        {
            if (error.Stage == "native_extraction") licenses.ObserveFailure(error.Message);
            // A native timeout is retryable, but Modelryx owns that retry (IV-05).
            await RetryOrFailAsync(id, error.Code, error.Message, error.Retryable, error.Stage, linked.Token,
                retryHere: error.Retryable && (error.Code != TimeoutCode || RetryTimeouts));
        }
        catch (OperationCanceledException) when (linked.IsCancellationRequested && !hostToken.IsCancellationRequested)
        {
            await store.UpdateAsync(id, JobState.Cancelled, 100, "cancelled",
                new JobError("JOB_CANCELLED", "The job was cancelled.", false, "cancelled"), true);
        }
        catch (OperationCanceledException) when (hostToken.IsCancellationRequested)
        {
            try
            {
                await store.UpdateAsync(id, JobState.Queued, 0, "recovered_after_shutdown",
                    new JobError("WORKER_STOPPED", "The worker stopped during processing.", true, "processing"));
            }
            catch (OperationCanceledException) when (store.Get(id)?.CancellationRequested == true)
            {
                await store.UpdateAsync(id, JobState.Cancelled, 100, "cancelled",
                    new JobError("JOB_CANCELLED", "The job was cancelled.", false, "cancelled"), true);
            }
        }
        catch (Exception error)
        {
            logger.LogError(error, "NX job {JobId} failed", id);
            var stage = store.Get(id)?.Stage ?? "processing";
            await RetryOrFailAsync(id, error switch
                {
                    InvalidDataException => "NX_OUTPUT_INVALID",
                    TimeoutException => TimeoutCode,
                    _ => "NX_PROCESSING_FAILED"
                }, error.Message, error is IOException or TimeoutException, stage, linked.Token,
                retryHere: error is IOException || error is TimeoutException && RetryTimeouts);
        }
        finally { cancellations.Complete(id); }
    }

    /// <summary>NX_ADAPTER_TIMEOUT: the adapter ran for the whole native timeout, or until the job expired.</summary>
    private const string TimeoutCode = "NX_ADAPTER_TIMEOUT";

    /// <summary>Worker retries of native timeouts are off by default: Modelryx owns them (IV-05).</summary>
    private bool RetryTimeouts => configuration.GetValue("Worker:RetryTimeouts", false);

    // One retry owner per failure kind (IV-05). retryable is what Modelryx sees; retryHere is whether
    // this worker retries first. A native timeout is retryable but not retried here: a file that hung
    // for the whole timeout usually hangs again, so the job fails and Modelryx decides.
    private async Task RetryOrFailAsync(Guid id, string code, string message, bool retryable, string stage, CancellationToken attemptToken,
        bool? retryHere = null)
    {
        try
        {
        var current = store.Get(id)!;
        var maxAttempts = Math.Max(1, configuration.GetValue("Worker:MaxAttempts", 3));
        var delay = Math.Max(0, configuration.GetValue("Worker:RetryDelayMilliseconds", 2000));
        var expiresSoon = current.Request.ExpiresAt - DateTimeOffset.UtcNow < TimeSpan.FromMilliseconds(delay) + TimeSpan.FromSeconds(30);
        if ((retryHere ?? retryable) && current.ProcessingAttempts < maxAttempts && !expiresSoon)
        {
            await store.UpdateAsync(id, JobState.Queued, 0, "retry_scheduled", new JobError(code, message, true, stage));
            metrics.Retried();
            try { await Task.Delay(delay, attemptToken); }
            catch (OperationCanceledException) when (attemptToken.IsCancellationRequested) { }
            return;
        }
        await store.UpdateAsync(id, JobState.Failed, 100, stage, new JobError(code, message, retryable, stage));
        }
        catch (OperationCanceledException) when (store.Get(id)?.CancellationRequested == true)
        {
            await store.UpdateAsync(id, JobState.Cancelled, 100, "cancelled",
                new JobError("JOB_CANCELLED", "The job was cancelled.", false, "cancelled"), true);
        }
    }

    private async Task<string> StageSourceAsync(string upload, string workspace, string rootPath, bool sourceIsPackage, CancellationToken token)
    {
        if (sourceIsPackage) return PackageExtractor.Reconstruct(upload, workspace, rootPath,
            configuration.GetValue("Worker:MaxPackageEntries", 500), configuration.GetValue("Worker:MaxExpandedBytes", 2_147_483_648L), token);
        var relative = rootPath.Replace('/', Path.DirectorySeparatorChar);
        var target = Path.GetFullPath(Path.Combine(workspace, relative));
        var prefix = Path.GetFullPath(workspace).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!target.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("NX root path escapes the workspace.");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        await using var input = new FileStream(upload, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true);
        await using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
        await input.CopyToAsync(output, token);
        return target;
    }

    private async Task<NxAdapterResult> RunAdapterAsync(string requestPath, Guid expectedJobId, CancellationToken token,
        DateTimeOffset? notAfter = null)
    {
        var executable = configuration["Worker:AdapterExecutable"];
        if (string.IsNullOrWhiteSpace(executable) || !File.Exists(executable)) throw new AdapterFailureException("NX_NOT_INSTALLED", "NX adapter executable is not configured.", false, "initializing");
        var workspace = Path.GetDirectoryName(Path.GetFullPath(requestPath))
            ?? throw new InvalidDataException("NX adapter request must be inside a workspace.");
        WorkspacePathGuard.RejectLinks(workspace, requestPath);
        var diagnostics = Path.Combine(workspace, "adapter", "diagnostics");
        WorkspacePathGuard.RejectLinks(workspace, diagnostics);
        Directory.CreateDirectory(diagnostics);
        var graphical = configuration.GetValue("Worker:GraphicalProcessingEnabled", false) &&
            (!configuration.GetValue("Worker:NativeProcessingQualified", false) ||
             configuration.GetValue("Worker:GraphicalProcessingQualified", false));
        var graphicalExecutable = configuration["Worker:GraphicalExecutable"];
        if (graphical && (!File.Exists(graphicalExecutable) || !File.Exists(Path.ChangeExtension(executable, ".dll"))))
            throw new AdapterFailureException("NX_GRAPHICAL_HOST_NOT_CONFIGURED", "Configure the graphical NX executable and native adapter DLL.", false, "initializing");
        var start = new ProcessStartInfo(graphical ? graphicalExecutable! : executable)
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            CreateNoWindow = true, WorkingDirectory = workspace
        };
        // NX uses UGII_TMP_DIR for temporary diagnostic artifacts.  Keep it and the normal
        // Windows temp variables inside the disposable job workspace rather than a shared host
        // temp directory.  The child receives an absolute path, so its working directory cannot
        // redirect these files.
        start.Environment["UGII_TMP_DIR"] = diagnostics;
        start.Environment["TEMP"] = diagnostics;
        start.Environment["TMP"] = diagnostics;
        start.Environment["MODELRYX_NX_DIAGNOSTICS_DIR"] = diagnostics;
        start.Environment["MODELRYX_NX_REQUIRED_LICENSES"] = configuration["Worker:NativeLicenseFeatures"] ?? string.Empty;
        start.Environment["MODELRYX_NX_PRODUCTION_QUALIFIED"] = configuration.GetValue("Worker:NativeProcessingQualified", false).ToString();
        start.Environment["MODELRYX_NX_REFERENCE_GEOMETRY_ENABLED"] =
            (configuration.GetValue("Worker:ReferenceGeometryEnabled", false) &&
             (!configuration.GetValue("Worker:NativeProcessingQualified", false) ||
              configuration.GetValue("Worker:ReferenceGeometryQualified", false))).ToString();
        start.Environment["MODELRYX_NX_DRAWING_ENABLED"] = configuration.GetValue("Worker:DrawingProcessingEnabled", false).ToString();
        start.Environment["MODELRYX_NX_DRAWING_PDF_ENABLED"] = configuration.GetValue("Worker:DrawingPdfEnabled", false).ToString();
        start.Environment["MODELRYX_NX_RELATED_DRAWINGS_ENABLED"] =
            (configuration.GetValue("Worker:RelatedDrawingsEnabled", false) &&
             (!configuration.GetValue("Worker:NativeProcessingQualified", false) ||
              configuration.GetValue("Worker:RelatedDrawingsQualified", false))).ToString();
        start.Environment["MODELRYX_NX_SAVED_VIEWS_ENABLED"] =
            (configuration.GetValue("Worker:SavedViewsEnabled", false) &&
             (!configuration.GetValue("Worker:NativeProcessingQualified", false) ||
              configuration.GetValue("Worker:SavedViewsQualified", false))).ToString();
        if (graphical)
        {
            // NX supplies its own bindings in-process and rejects copied NXOpen DLLs beside an extension.
            var hostDirectory = Path.Combine(workspace, "graphics-host");
            Directory.CreateDirectory(hostDirectory);
            foreach (var file in Directory.EnumerateFiles(Path.GetDirectoryName(Path.GetFullPath(executable))!, "Modelryx.NX.*"))
                if (Path.GetExtension(file) == ".dll" || file.EndsWith(".deps.json", StringComparison.OrdinalIgnoreCase) ||
                    file.EndsWith(".runtimeconfig.json", StringComparison.OrdinalIgnoreCase))
                    File.Copy(file, Path.Combine(hostDirectory, Path.GetFileName(file)), false);
            start.ArgumentList.Add("-nx");
            start.Environment["USER_STARTUP"] = Path.Combine(hostDirectory, Path.GetFileName(Path.ChangeExtension(executable, ".dll")));
            start.Environment["MODELRYX_NX_GRAPHICAL_REQUEST"] = Path.GetFullPath(requestPath);
            start.WindowStyle = ProcessWindowStyle.Hidden;
        }
        else { start.ArgumentList.Add("--request"); start.ArgumentList.Add(requestPath); }
        using var executionLease = await executionGate.EnterAsync(token);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start the NX adapter.");
        var stdoutTask = BoundedStreamReader.ReadAsync(process.StandardOutput, 1024 * 1024);
        var stderrTask = BoundedStreamReader.ReadAsync(process.StandardError, 4000);
        var timeout = TimeSpan.FromSeconds(Math.Max(1, configuration.GetValue("Worker:NativeTimeoutSeconds", 900)));
        // Never run past the job's expiry: Modelryx has stopped waiting for it by then (IV-05).
        var expiryBound = false;
        if (notAfter is { } expires && expires - DateTimeOffset.UtcNow < timeout)
        {
            timeout = TimeSpan.FromSeconds(Math.Max(1, (expires - DateTimeOffset.UtcNow).TotalSeconds));
            expiryBound = true;
        }
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token); deadline.CancelAfter(timeout);
        try
        {
            if (graphical)
            {
                var nativeRequest = JsonSerializer.Deserialize<NxAdapterRequest>(await File.ReadAllTextAsync(requestPath, deadline.Token), JsonOptions)!;
                var graphicalResultPath = ResolveOutput(workspace, nativeRequest.ResultPath
                    ?? throw new InvalidDataException("Graphical NX requires an atomic result path."));
                while (!process.HasExited && !File.Exists(graphicalResultPath)) await Task.Delay(200, deadline.Token);
                // Startup publishes atomically after all native operations and document closes finish.
                if (!await StopProcessAsync(process))
                    throw new AdapterFailureException("NX_ADAPTER_TERMINATION_FAILED", "Graphical NX termination could not be confirmed.", false, "native_extraction");
            }
            else await process.WaitForExitAsync(deadline.Token);
        }
        catch (OperationCanceledException)
        {
            if (!await StopProcessAsync(process))
                throw new AdapterFailureException("NX_ADAPTER_TERMINATION_FAILED",
                    "NX adapter termination could not be confirmed; automatic retry is disabled.", false, "native_extraction");
            if (!token.IsCancellationRequested) throw new AdapterFailureException(TimeoutCode, expiryBound
                ? $"NX adapter stopped after {timeout.TotalSeconds:0} seconds, when the job expired."
                : $"NX adapter timed out after {timeout.TotalSeconds:0} seconds.", true, "native_extraction");
            throw;
        }
        try { await Task.WhenAll(stdoutTask, stderrTask).WaitAsync(deadline.Token); }
        catch (OperationCanceledException)
        {
            // A descendant may still hold an inherited pipe even though the adapter exited.
            throw new AdapterFailureException("NX_ADAPTER_TERMINATION_UNCONFIRMED",
                "Adapter output streams did not close before the deadline; descendant termination is unconfirmed.",
                false, "native_extraction");
        }
        var stdout = await stdoutTask; var stderr = Bound((await stderrTask).Text);
        ValidateDiagnosticFiles(workspace, diagnostics);
        var resultPath = Path.Combine(workspace, "adapter", "result.json");
        WorkspacePathGuard.RejectLinks(workspace, resultPath);
        var resultText = stdout.Text;
        if (File.Exists(resultPath))
        {
            if (new FileInfo(resultPath).Length > 1024 * 1024)
                throw new InvalidDataException("NX adapter result exceeds the 1048576-byte limit.");
            resultText = await File.ReadAllTextAsync(resultPath, token);
        }
        else if (stdout.Truncated)
            throw new InvalidDataException("NX adapter result exceeds the 1048576-character limit.");
        NxAdapterResult? result = null;
        try { result = JsonSerializer.Deserialize<NxAdapterResult>(resultText, JsonOptions); } catch (JsonException) { }
        if (result is not null && (result.ContractVersion != "1.0" || result.JobId != expectedJobId ||
            !Enum.IsDefined(result.Status) || string.IsNullOrWhiteSpace(result.AdapterVersion) ||
            result.Warnings is null || result.Warnings.Any(string.IsNullOrWhiteSpace) ||
            (result.Status == NxAdapterStatus.Succeeded && result.Error is not null) ||
            (result.Status == NxAdapterStatus.Failed && result.Error is null) ||
            (result.Error is { } detail && (string.IsNullOrWhiteSpace(detail.Code) ||
                string.IsNullOrWhiteSpace(detail.Message) || string.IsNullOrWhiteSpace(detail.Stage)))))
            throw new InvalidDataException("NX adapter returned an invalid status, version, warning, or error contract.");
        if ((!graphical && process.ExitCode != 0) || result is null || result.Status == NxAdapterStatus.Failed)
        {
            var error = result?.Error;
            throw new AdapterFailureException(error?.Code ?? "NX_ADAPTER_FAILED", error?.Message ?? (string.IsNullOrWhiteSpace(stderr) ? "NX adapter failed without a diagnostic." : stderr), error?.Retryable ?? false, error?.Stage ?? "native_extraction");
        }
        return result ?? throw new InvalidDataException("NX adapter returned success without a valid result contract.");
    }

    private async Task<CadJobResult> BuildResultAsync(JobRecord job, NxAdapterRequest request,
        NxAdapterResult adapter, string jobDirectory, CancellationToken token)
    {
        if (adapter.ContractVersion != "1.0" || adapter.JobId != job.Id)
            throw new InvalidDataException("NX adapter result identity or contract version is invalid.");
        if (adapter.Outputs is null || adapter.Warnings is null)
            throw new InvalidDataException("NX adapter result is missing outputs or warnings.");
        var workspace = Path.GetFullPath(request.WorkspacePath);
        var snapshot = ResolveOutput(workspace, request.SnapshotPath);
        var nativeOutputs = adapter.Outputs.Where(item => item is not null &&
            string.Equals(item.Role, "native-snapshot", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (nativeOutputs.Length != 1 ||
            !string.Equals(nativeOutputs[0].MediaType, "application/json", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(ResolveOutput(workspace, nativeOutputs[0].RelativePath), snapshot, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("NX adapter must declare the requested native snapshot with its correct path and media type.");
        NxDerivedArtifactValidator.ValidateDerivedProvenance("native-snapshot", nativeOutputs[0].Provenance);
        WorkspacePathGuard.RejectLinks(workspace, snapshot);
        if (!File.Exists(snapshot)) throw new InvalidDataException("NX adapter did not produce nx.snapshot.json.");
        var maxSnapshotBytes = configuration.GetValue("Worker:MaxSnapshotBytes", 16L * 1024 * 1024);
        if (maxSnapshotBytes < 1 || new FileInfo(snapshot).Length > maxSnapshotBytes)
            throw new InvalidDataException("NX adapter snapshot exceeds the configured size limit.");
        var output = Path.Combine(jobDirectory, "output");
        PrepareEmptyDirectory(output);
        await new WorkerPipeline().RunOfflineAsync(snapshot, null, output, token, request.RootPath);
        var nativeSnapshot = JsonSerializer.Deserialize<NxSnapshot>(await File.ReadAllTextAsync(snapshot, token),
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower, PropertyNameCaseInsensitive = true })!;
        licenses.Observe(nativeSnapshot.License);
        var metadataWarnings = new List<string>();
        using (var metadata = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(output, "part-metadata.json"), token)))
        {
            if (metadata.RootElement.TryGetProperty("quality", out var quality) && quality.ValueKind == JsonValueKind.Object)
            {
                foreach (var name in new[] { "geometry", "physical", "features", "assembly" })
                    if (quality.TryGetProperty("sections", out var sections) && sections.ValueKind == JsonValueKind.Object &&
                        sections.TryGetProperty(name, out var section) && section.ValueKind == JsonValueKind.Object &&
                        section.TryGetProperty("status", out var value) && value.ValueKind == JsonValueKind.String &&
                        value.GetString() is "partial" or "unavailable")
                        metadataWarnings.Add($"Normalized metadata {name} quality is {value.GetString()}.");
                if (quality.TryGetProperty("warnings", out var messages) && messages.ValueKind == JsonValueKind.Array)
                    foreach (var message in messages.EnumerateArray())
                        if (message.ValueKind == JsonValueKind.Object && message.TryGetProperty("text", out var text) &&
                            text.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(text.GetString()))
                            metadataWarnings.Add(text.GetString()!);
            }
        }

        var roleDefinitions = new Dictionary<string, (string Filename, string MediaType)>(StringComparer.OrdinalIgnoreCase)
        {
            ["step"] = ("model.step", "model/step"), ["parasolid"] = ("model.x_t", "application/x-parasolid"),
            ["glb"] = ("model.glb", "model/gltf-binary"), ["drawing-pdf"] = ("drawing.pdf", "application/pdf"),
            ["component-bundle"] = ("component-geometry.zip", "application/zip"),
            ["drawing-representations"] = ("drawing-representations.zip", "application/zip"),
            ["presentation-representations"] = ("presentation-representations.zip", "application/zip")
        };
        var returnedRoles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var requestedRoles = request.RequestedOutputs.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var requiredRoles = job.Request.RequiredOutputs.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var outputWarnings = new List<string>();
        var rejectedRoles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var outputDirectory = ResolveOutput(workspace, request.OutputDirectory);
        var outputPrefix = outputDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        foreach (var item in adapter.Outputs)
        {
            if (item is null || string.IsNullOrWhiteSpace(item.Role) || !returnedRoles.Add(item.Role) || !requestedRoles.Contains(item.Role))
                throw new InvalidDataException("NX adapter returned a duplicate, invalid, or unrequested output role.");
            if (!roleDefinitions.TryGetValue(item.Role, out var definition))
            {
                if (item.Role.Equals("native-snapshot", StringComparison.OrdinalIgnoreCase)) continue;
                throw new InvalidDataException($"NX adapter returned unsupported output role '{item.Role}'.");
            }
            var source = ResolveOutput(workspace, item.RelativePath);
            if (!source.StartsWith(outputPrefix, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"NX output '{item.Role}' must be inside the adapter output directory.");
            WorkspacePathGuard.RejectLinks(workspace, source);
            try
            {
            if (!string.Equals(item.MediaType, definition.MediaType, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"NX output '{item.Role}' has unexpected media type '{item.MediaType}'.");
            NxDerivedArtifactValidator.ValidateExtension(item.Role, source, allowBinaryParasolid: false);
            if (item.Role.Equals("step", StringComparison.OrdinalIgnoreCase) ||
                item.Role.Equals("parasolid", StringComparison.OrdinalIgnoreCase) ||
                item.Role.Equals("glb", StringComparison.OrdinalIgnoreCase) ||
                item.Role.Equals("drawing-pdf", StringComparison.OrdinalIgnoreCase) ||
                item.Role.Equals("component-bundle", StringComparison.OrdinalIgnoreCase) ||
                item.Role.Equals("drawing-representations", StringComparison.OrdinalIgnoreCase) ||
                item.Role.Equals("presentation-representations", StringComparison.OrdinalIgnoreCase))
                NxDerivedArtifactValidator.ValidateDerivedProvenance(item.Role, item.Provenance);
            ValidateNativeOutput(item.Role.ToLowerInvariant(), source);
            if (item.Role.ToLowerInvariant() is "drawing-representations" or "presentation-representations")
            {
                var failures = RepresentationBundleValidator.Validate(source, item.Role.ToLowerInvariant());
                if (failures > 0) outputWarnings.Add($"Output '{item.Role}' contains {failures} failed representation exports; see its manifest.");
            }
            }
            catch (InvalidDataException error) when (!requiredRoles.Contains(item.Role) ||
                (item.Role.Equals("glb", StringComparison.OrdinalIgnoreCase) && requestedRoles.Contains("step")))
            {
                outputWarnings.Add($"Preferred output '{item.Role}' was rejected: {error.Message}");
                rejectedRoles.Add(item.Role);
                continue;
            }
            await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true);
            await using var destination = new FileStream(Path.Combine(output, definition.Filename), FileMode.CreateNew,
                FileAccess.Write, FileShare.None, 81920, true);
            await input.CopyToAsync(destination, token);
        }

        var directPath = Path.Combine(output, "model.glb");
        if (File.Exists(directPath) && job.Request.DocumentKind.Equals("part", StringComparison.OrdinalIgnoreCase) &&
            adapter.Outputs.Any(item => item.Role.Equals("glb", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                var preview = System.Text.Json.Nodes.JsonNode.Parse(
                    await File.ReadAllTextAsync(Path.Combine(output, "model-preview.json"), token))!.AsObject();
                NxPreviewBindings.BindSinglePartStepGeometry(preview, directPath);
                NxPreviewBindings.Bind(preview, directPath);
            }
            catch (InvalidDataException error)
            {
                File.Delete(directPath);
                rejectedRoles.Add("glb");
                outputWarnings.Add($"Direct GLB occurrence bindings were rejected; trying STEP fallback: {error.Message}");
            }
        }

        var fallbackGlb = job.Request.RequiredOutputs.Concat(job.Request.PreferredOutputs ?? [])
            .Contains("glb", StringComparer.OrdinalIgnoreCase) &&
            !File.Exists(directPath);
        var fallbackProvenance = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        var bundlePath = Path.Combine(output, "component-geometry.zip");
        var hasBundle = File.Exists(bundlePath);
        var assemblyStepFallback = job.Request.DocumentKind.Equals("assembly", StringComparison.OrdinalIgnoreCase) &&
            AssemblyStepFallbackAvailable;
        var stepPath = Path.Combine(output, "model.step");
        var hasStep = File.Exists(stepPath) && (assemblyStepFallback ||
            job.Request.DocumentKind.Equals("part", StringComparison.OrdinalIgnoreCase));
        System.Text.Json.Nodes.JsonObject? convertedPreview = null;

        async Task<System.Text.Json.Nodes.JsonObject> BindPreviewAsync(bool componentBundle, bool assemblyStep)
        {
            var navigation = System.Text.Json.Nodes.JsonNode.Parse(
                await File.ReadAllTextAsync(Path.Combine(output, "model-preview.json"), token))!.AsObject();
            if (assemblyStep)
                NxPreviewBindings.BindAssemblyStepGeometry(navigation, directPath);
            else if (!componentBundle && job.Request.DocumentKind.Equals("part", StringComparison.OrdinalIgnoreCase))
                NxPreviewBindings.BindSinglePartStepGeometry(navigation, directPath);
            var bound = NxPreviewBindings.Bind(navigation, directPath);
            if (componentBundle)
            {
                var expected = NxComponentBundleValidator.Validate(bundlePath);
                var boundIds = bound["items"]!.AsArray().Where(item => item?["renderOccurrenceIds"] is not null)
                    .Select(item => item!["occurrenceId"]!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
                if (!expected.IsSubsetOf(boundIds))
                    throw new InvalidDataException("Converted assembly GLB omitted explicit component bindings.");
            }
            return bound;
        }

        if (fallbackGlb && (hasBundle || hasStep))
        {
            // Prefer explicitly bound components. A whole-model STEP may recover the shape,
            // but cannot recover per-component identities and is qualified separately.
            foreach (var componentBundle in (hasBundle ? new[] { true } : []).Concat(hasStep ? [false] : []))
            {
                using var conversion = CancellationTokenSource.CreateLinkedTokenSource(token);
                conversion.CancelAfter(TimeSpan.FromMilliseconds(Math.Clamp(
                    (job.Request.ExpiresAt - DateTimeOffset.UtcNow).TotalMilliseconds, 0, uint.MaxValue - 1d)));
                var validatingBindings = false;
                try
                {
                    token.ThrowIfCancellationRequested();
                    if (DateTimeOffset.UtcNow >= job.Request.ExpiresAt)
                        throw new TimeoutException("STEP-to-GLB conversion stopped when the job expired.");
                    var converted = componentBundle
                        ? await stepWorker.ConvertComponentBundleToGlbAsync(bundlePath, directPath, conversion.Token)
                        : await stepWorker.ConvertStepToGlbAsync(stepPath, directPath, conversion.Token);
                    conversion.Token.ThrowIfCancellationRequested();
                    if (!converted) throw new InvalidDataException(componentBundle
                        ? "Assembly component-bundle conversion is not configured."
                        : "Direct NX GLB is unavailable and STEP-to-GLB fallback is not configured.");
                    validatingBindings = true;
                    try { convertedPreview = await BindPreviewAsync(componentBundle, !componentBundle && assemblyStepFallback); }
                    catch (InvalidDataException error) when (requiredRoles.Contains("glb"))
                    { throw new InvalidDataException($"Required GLB occurrence bindings are invalid: {error.Message}", error); }
                    conversion.Token.ThrowIfCancellationRequested();
                    var provenance = new Dictionary<string, string>
                    {
                        ["source_role"] = componentBundle ? "component-bundle" : "step",
                        ["generator"] = "modelryx-step-worker",
                        ["conversion"] = componentBundle ? "component-step-to-glb" : assemblyStepFallback
                            ? "assembly-step-to-glb-fallback" : "step-to-glb-fallback"
                    };
                    if (!componentBundle && assemblyStepFallback)
                    {
                        provenance["binding_scope"] = "assembly-root";
                        outputWarnings.Add("Assembly preview uses whole-assembly STEP geometry; per-component selection is unavailable.");
                    }
                    fallbackProvenance["glb"] = provenance;
                    break;
                }
                catch (Exception error)
                {
                    if (File.Exists(directPath)) File.Delete(directPath);
                    if (error is OperationCanceledException && token.IsCancellationRequested) throw;
                    // The timer can fire a few milliseconds before ExpiresAt, so the clock alone is not enough.
                    if (conversion.IsCancellationRequested || DateTimeOffset.UtcNow >= job.Request.ExpiresAt)
                        throw new TimeoutException("STEP-to-GLB conversion stopped when the job expired.", error);
                    if (componentBundle && hasStep)
                        outputWarnings.Add($"Assembly component preview failed; trying whole-assembly STEP fallback: {error.Message}");
                    else if (requiredRoles.Contains("glb")) throw;
                    else outputWarnings.Add(validatingBindings
                        ? $"Preferred GLB occurrence bindings were rejected; navigation remains unbound: {error.Message}"
                        : $"Preferred GLB STEP fallback failed: {error.Message}");
                }
            }
        }
        else if (fallbackGlb && requiredRoles.Contains("glb"))
            throw new InvalidDataException("Direct NX GLB is unavailable and no validated STEP fallback was produced.");

        var publishedGlb = Path.Combine(output, "model.glb");
        if (File.Exists(publishedGlb))
        {
            var previewPath = Path.Combine(output, "model-preview.json");
            try
            {
                var bound = convertedPreview ?? await BindPreviewAsync(false, false);
                await File.WriteAllTextAsync(previewPath, bound.ToJsonString(JsonOptions), token);
            }
            catch (InvalidDataException error)
            {
                if (requiredRoles.Contains("glb"))
                    throw new InvalidDataException($"Required GLB occurrence bindings are invalid: {error.Message}", error);
                // The viewer can fall back to matching occurrence IDs even without explicit bindings.
                // Never publish a conflicting GLB alongside an otherwise unbound native manifest.
                File.Delete(publishedGlb);
                rejectedRoles.Add("glb");
                outputWarnings.Add($"Preferred GLB occurrence bindings were rejected; navigation remains unbound: {error.Message}");
            }
        }

        var definitions = new Dictionary<string, (string Filename, string MediaType)>(StringComparer.OrdinalIgnoreCase)
        {
            ["component-geometry"] = ("component-meshes.zip", "application/zip"),
            ["native-snapshot"] = ("nx.snapshot.json", "application/json"),
            ["part-metadata"] = ("part-metadata.json", "application/json"),
            ["model-preview"] = ("model-preview.json", "application/json"),
            ["step"] = ("model.step", "model/step"), ["parasolid"] = ("model.x_t", "application/x-parasolid"),
            ["glb"] = ("model.glb", "model/gltf-binary"), ["drawing-pdf"] = ("drawing.pdf", "application/pdf"),
            ["drawing-representations"] = ("drawing-representations.zip", "application/zip"),
            ["presentation-representations"] = ("presentation-representations.zip", "application/zip")
        };
        var outputs = new List<OutputManifest>();
        var publicRoles = job.Request.RequiredOutputs.Concat(job.Request.PreferredOutputs ?? [])
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (hasBundle && publicRoles.Contains("component-geometry"))
            NxComponentBundlePublisher.Write(bundlePath, Path.Combine(output, "component-meshes.zip"));
        var adapterProvenance = adapter.Outputs
            .GroupBy(item => item.Role, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First().Provenance, StringComparer.OrdinalIgnoreCase);
        foreach (var pair in definitions)
        {
            // Intermediate exports support conversion but are not part of the caller's contract.
            if (!publicRoles.Contains(pair.Key)) continue;
            var path = Path.Combine(output, pair.Value.Filename);
            if (!File.Exists(path)) continue;
            ValidateNativeOutput(pair.Key, path);
            var provenance = fallbackProvenance.GetValueOrDefault(pair.Key) ?? adapterProvenance.GetValueOrDefault(pair.Key) ??
                (pair.Key == "component-geometry" ? adapterProvenance.GetValueOrDefault("component-bundle") : null) ?? (pair.Key switch
            {
                "part-metadata" or "model-preview" => new Dictionary<string, string>
                {
                    ["source_role"] = "native-snapshot",
                    ["generator"] = "modelryx-nx-core"
                },
                _ => null
            });
            outputs.Add(new OutputManifest(pair.Key, pair.Value.MediaType, await HashAsync(path, token),
                new FileInfo(path).Length, $"/api/v1/jobs/{job.Id}/outputs/{Uri.EscapeDataString(pair.Key)}",
                provenance));
        }
        var roles = outputs.Select(item => item.Role).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var missing = job.Request.RequiredOutputs.Where(role => !roles.Contains(role)).ToArray();
        if (missing.Length > 0)
        {
            var exportDetail = adapter.Error is { } error ? $" Adapter {error.Code}: {error.Message}" : "";
            throw new InvalidDataException($"Required outputs are missing: {string.Join(", ", missing)}.{exportDetail}");
        }
        var warnings = adapter.Warnings.Concat(metadataWarnings).Concat(outputWarnings).Concat((job.Request.PreferredOutputs ?? [])
                .Where(role => !roles.Contains(role) && !rejectedRoles.Contains(role)).Select(role => $"Preferred output '{role}' was not produced."))
            .Distinct(StringComparer.Ordinal).ToArray();
        if (adapter.Status == NxAdapterStatus.Partial && warnings.Length == 0)
            warnings = ["NX adapter reported a partial result without further details."];
        licenses.RecordNxVersion(adapter.NxVersion);
        var result = new CadJobResult("1.0", job.Id, job.Request.Attempt,
            warnings.Length == 0 ? "complete" : "partial", "siemens_nx", adapter.NxVersion,
            adapter.AdapterVersion, job.Request.Source.Sha256, job.Request.Configuration, outputs, warnings,
            new { stage = "ready_to_publish", adapterStatus = adapter.Status.ToString() });
        await File.WriteAllTextAsync(Path.Combine(output, "result-manifest.json"), JsonSerializer.Serialize(result, JsonOptions), token);
        return result;
    }

    private static string ResolveOutput(string workspace, string relative)
    {
        var full = Path.GetFullPath(Path.Combine(workspace, NxRelativePath.Normalize(relative)));
        var prefix = workspace.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("NX adapter output escapes the workspace.");
        return full;
    }

    private static void ValidateNativeOutput(string role, string path)
    {
        if (!File.Exists(path) || new FileInfo(path).Length == 0) throw new InvalidDataException($"NX output '{role}' is missing or empty.");
        switch (role)
        {
            case "native-snapshot": case "part-metadata": case "model-preview":
                try { _ = JsonDocument.Parse(File.ReadAllText(path)); } catch (JsonException error) { throw new InvalidDataException($"NX output '{role}' is invalid JSON.", error); }
                break;
            case "step":
                NxDerivedArtifactValidator.ValidateStep(path);
                break;
            case "component-geometry": case "component-bundle":
                NxComponentBundleValidator.Validate(path);
                break;
            case "glb":
                NxDerivedArtifactValidator.ValidateGlb(path);
                break;
            case "drawing-pdf":
                NxDerivedArtifactValidator.ValidatePdf(path);
                break;
            case "parasolid": break;
            case "drawing-representations": case "presentation-representations":
                RepresentationBundleValidator.Validate(path, role);
                break;
        }
    }

    private static async Task<string> HashAsync(string path, CancellationToken token)
    {
        await using var stream = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, token)).ToLowerInvariant();
    }

    private static async Task VerifySourceAsync(string path, SourceContract source, CancellationToken token)
    {
        if (!File.Exists(path) || new FileInfo(path).Length != source.Size) throw new InvalidDataException("Uploaded source size does not match the request.");
        await using var stream = File.OpenRead(path);
        var hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, token)).ToLowerInvariant();
        if (!hash.Equals(source.Sha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Uploaded source SHA-256 does not match the request.");
    }
    private static void PrepareEmptyDirectory(string path) { if (Directory.Exists(path)) Directory.Delete(path, true); Directory.CreateDirectory(path); }
    private static async Task<bool> StopProcessAsync(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(true);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await process.WaitForExitAsync(timeout.Token);
            return process.HasExited;
        }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception or NotSupportedException or OperationCanceledException)
        {
            return false;
        }
    }
    private void ValidateDiagnosticFiles(string workspace, string diagnostics)
    {
        var maxBytes = configuration.GetValue("Worker:MaxNativeDiagnosticsBytes", 4L * 1024 * 1024);
        if (maxBytes < 1)
            throw new InvalidOperationException("Worker:MaxNativeDiagnosticsBytes must be positive.");
        long total = 0;
        var pending = new Stack<string>();
        pending.Push(diagnostics);
        while (pending.Count > 0)
        {
            var directory = pending.Pop();
            WorkspacePathGuard.RejectLinks(workspace, directory);
            foreach (var file in Directory.EnumerateFiles(directory))
            {
                WorkspacePathGuard.RejectLinks(workspace, file);
                total = checked(total + new FileInfo(file).Length);
                if (total > maxBytes)
                    throw new AdapterFailureException("NX_ADAPTER_DIAGNOSTICS_EXCEEDED",
                        $"NX adapter diagnostics exceed the configured {maxBytes}-byte limit.", false,
                        "native_extraction");
            }
            foreach (var child in Directory.EnumerateDirectories(directory))
            {
                WorkspacePathGuard.RejectLinks(workspace, child);
                pending.Push(child);
            }
        }
    }
    private static string Bound(string value) { var text = value.ReplaceLineEndings(" ").Trim(); return text.Length <= 4000 ? text : text[..4000]; }
}

public sealed class AdapterFailureException(string code, string message, bool retryable, string stage) : Exception(message)
{
    public string Code { get; } = code;
    public bool Retryable { get; } = retryable;
    public string Stage { get; } = stage;
}


