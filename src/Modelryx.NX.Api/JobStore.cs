using System.Collections.Concurrent;
using System.Text.Json;

namespace Modelryx.NX.Api;

public enum CancellationOutcome { NotFound, AlreadyTerminal, Accepted }

public sealed class JobStore(IConfiguration configuration)
{
    private static readonly Dictionary<string, string> ResultMediaTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["native-snapshot"] = "application/json", ["part-metadata"] = "application/json",
        ["model-preview"] = "application/json", ["step"] = "model/step",
        ["parasolid"] = "application/x-parasolid", ["glb"] = "model/gltf-binary",
        ["drawing-pdf"] = "application/pdf", ["drawing-representations"] = "application/zip",
        ["presentation-representations"] = "application/zip"
    };
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly ConcurrentDictionary<Guid, JobRecord> _jobs = new();
    private readonly SemaphoreSlim[] _jobLocks = Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1, 1)).ToArray();
    private readonly SemaphoreSlim _createLock = new(1, 1);
    public string Root { get; } = Path.GetFullPath(configuration["Worker:DataDirectory"] ?? "worker-data");
    public string DirectoryFor(Guid id) => Path.Combine(Root, id.ToString("N"));
    public JobRecord? Get(Guid id) => _jobs.GetValueOrDefault(id);
    public IEnumerable<JobRecord> List() => _jobs.Values.OrderByDescending(item => item.CreatedAt);

    public void Load()
    {
        Directory.CreateDirectory(Root);
        foreach (var directory in Directory.EnumerateDirectories(Root))
            try
            {
                if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0 ||
                    !Guid.TryParseExact(Path.GetFileName(directory), "N", out var id)) continue;
                var path = Path.Combine(directory, "job.json");
                if (!File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) continue;
                if (JsonSerializer.Deserialize<JobRecord>(File.ReadAllText(path), JsonOptions) is not { } job) continue;
                if (job.Id != id || job.Request is null || job.Request.JobId != id) continue;
                if (job.Request.Source is null || JobRequestValidator.Validate(job.Request, job.Request.Source.Size, DateTimeOffset.MinValue) is not null) continue;
                if (!Enum.IsDefined(job.State) || job.ProcessingAttempts < 0 || job.Progress is < 0 or > 100 || string.IsNullOrWhiteSpace(job.Stage)) continue;
                if (job.State is JobState.ReadyToPublish or JobState.Partial && !ValidRecoveredResult(job)) continue;
                if (!IsTerminal(job.State) && (job.CancellationRequested || job.State == JobState.Extracting))
                {
                    var terminationUnknown = job.State == JobState.Extracting;
                    job = job with
                    {
                        State = terminationUnknown ? JobState.Failed : JobState.Cancelled,
                        Progress = 100,
                        Stage = terminationUnknown ? "native_extraction" : "cancelled",
                        Error = terminationUnknown
                            ? new JobError("NX_ADAPTER_TERMINATION_UNCONFIRMED", "The worker restarted during adapter execution and cannot confirm adapter termination.", false, "native_extraction")
                            : new JobError("JOB_CANCELLED", "The job was cancelled.", false, "cancelled"),
                        UpdatedAt = DateTimeOffset.UtcNow
                    };
                    var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    try
                    {
                        File.WriteAllText(temporary, JsonSerializer.Serialize(job, JsonOptions));
                        RetryAtomicMoveAsync(() => File.Move(temporary, path, true), CancellationToken.None).GetAwaiter().GetResult();
                    }
                    finally { if (File.Exists(temporary)) File.Delete(temporary); }
                }
                else if (job.State is JobState.Reconstructing or JobState.Extracting or JobState.Validating)
                {
                    job = job with { State = JobState.Queued, Stage = "recovered", UpdatedAt = DateTimeOffset.UtcNow };
                    var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    try
                    {
                        File.WriteAllText(temporary, JsonSerializer.Serialize(job, JsonOptions));
                        RetryAtomicMoveAsync(() => File.Move(temporary, path, true), CancellationToken.None).GetAwaiter().GetResult();
                    }
                    finally { if (File.Exists(temporary)) File.Delete(temporary); }
                }
                _jobs[job.Id] = job;
            }
            catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
            { /* A corrupt or inaccessible local journal is ignored, never published. */ }
    }

    public async Task<(JobRecord Job, bool Created)> CreateAsync(CadJobRequest request, Stream source, CancellationToken token, bool sourceIsPackage = false)
    {
        await _createLock.WaitAsync(token);
        try
        {
            var jobLock = LockFor(request.JobId);
            await jobLock.WaitAsync(token);
            try
            {
            if (_jobs.TryGetValue(request.JobId, out var existing))
            {
                if (!SameRequest(existing.Request, request) || existing.SourceIsPackage != sourceIsPackage)
                    throw new InvalidOperationException("A different request already uses this job ID.");
                return (existing, false);
            }
            var directory = DirectoryFor(request.JobId);
            Directory.CreateDirectory(Root);
            var temporary = Path.Combine(Root, ".creating-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temporary);
            try
            {
                await using (var output = new FileStream(Path.Combine(temporary, "source.upload"), FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
                    await source.CopyToAsync(output, token);
                var now = DateTimeOffset.UtcNow;
                var job = new JobRecord(request.JobId, request, JobState.Queued, now, now, SourceIsPackage: sourceIsPackage);
                await File.WriteAllTextAsync(Path.Combine(temporary, "job.json"), JsonSerializer.Serialize(job, JsonOptions), token);
                token.ThrowIfCancellationRequested();
                await PublishDirectoryAsync(temporary, directory, token);
                _jobs[job.Id] = job;
                return (job, true);
            }
            finally { if (Directory.Exists(temporary)) Directory.Delete(temporary, true); }
            }
            finally { jobLock.Release(); }
        }
        finally { _createLock.Release(); }
    }

    private static Task PublishDirectoryAsync(string source, string destination, CancellationToken token,
        Action<string, string>? moveDirectory = null)
    {
        moveDirectory ??= Directory.Move;
        return RetryAtomicMoveAsync(() => moveDirectory(source, destination), token);
    }

    private static async Task RetryAtomicMoveAsync(Action move, CancellationToken token)
    {
        for (var attempt = 0; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            try { move(); return; }
            catch (Exception error) when (attempt < 4 && (error is IOException or UnauthorizedAccessException) &&
                ((error.HResult & 0xffff) is 5 or 32 or 33))
            {
                // Windows can briefly deny atomic renames while files/directories are held
                // open. Keep publication atomic and retries short/cancellable.
                await Task.Delay(TimeSpan.FromMilliseconds(50 * (attempt + 1)), token);
            }
        }
    }

    private static bool SameRequest(CadJobRequest first, CadJobRequest second) =>
        first.JobId == second.JobId && first.Attempt == second.Attempt &&
        first.ContractVersion == second.ContractVersion &&
        string.Equals(first.CadSystem, second.CadSystem, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(first.DocumentKind, second.DocumentKind, StringComparison.OrdinalIgnoreCase) &&
        first.Source.SnapshotId == second.Source.SnapshotId &&
        string.Equals(first.Source.Sha256, second.Source.Sha256, StringComparison.OrdinalIgnoreCase) &&
        first.Source.Size == second.Source.Size && first.Source.RootPath == second.Source.RootPath &&
        first.Configuration == second.Configuration && first.ExpiresAt == second.ExpiresAt &&
        first.RequiredOutputs.SequenceEqual(second.RequiredOutputs, StringComparer.OrdinalIgnoreCase) &&
        (first.PreferredOutputs ?? []).SequenceEqual(second.PreferredOutputs ?? [], StringComparer.OrdinalIgnoreCase);

    private static bool ValidRecoveredResult(JobRecord job)
    {
        var result = job.Result;
        if (job.Progress != 100 || job.CancellationRequested || job.Error is not null ||
            result is null || result.ContractVersion != "1.0" || result.JobId != job.Id ||
            result.Attempt != job.Request.Attempt || result.Configuration != job.Request.Configuration ||
            !string.Equals(result.CadSystem, job.Request.CadSystem, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(result.SourceSha256, job.Request.Source.Sha256, StringComparison.OrdinalIgnoreCase) ||
            result.Status != (job.State == JobState.Partial ? "partial" : "complete") || result.Outputs is null || result.Warnings is null ||
            result.Warnings.Any(string.IsNullOrWhiteSpace) ||
            (job.State == JobState.Partial) != (result.Warnings.Count > 0)) return false;
        var roles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var output in result.Outputs)
            if (output is null || string.IsNullOrWhiteSpace(output.Role) || !ResultMediaTypes.TryGetValue(output.Role, out var expectedMediaType) ||
                !roles.Add(output.Role) || !string.Equals(output.MediaType, expectedMediaType, StringComparison.OrdinalIgnoreCase) ||
                output.Size <= 0 || output.Sha256 is null ||
                output.Sha256.Length != 64 || !output.Sha256.All(Uri.IsHexDigit) ||
                output.DownloadUrl != $"/api/v1/jobs/{job.Id}/outputs/{Uri.EscapeDataString(output.Role)}") return false;
        return job.Request.RequiredOutputs.All(roles.Contains);
    }

    public async Task<JobRecord> UpdateAsync(Guid id, JobState state, int progress, string stage,
        JobError? error = null, bool? cancellationRequested = null, int? processingAttempts = null,
        CadJobResult? result = null,
        CancellationToken token = default)
    {
        var jobLock = LockFor(id);
        await jobLock.WaitAsync(token);
        try
        {
            var current = _jobs[id];
            if (IsTerminal(current.State)) return current;
            if (current.CancellationRequested && state != JobState.Cancelled &&
                !(state == JobState.Failed && error?.Code is "NX_ADAPTER_TERMINATION_FAILED" or "NX_ADAPTER_TERMINATION_UNCONFIRMED"))
                throw new OperationCanceledException("Job cancellation has been requested.", token);
            var updated = current with
            {
                State = state,
                Progress = Math.Clamp(progress, 0, 100),
                Stage = stage,
                Error = error,
                CancellationRequested = cancellationRequested ?? current.CancellationRequested,
                ProcessingAttempts = processingAttempts ?? current.ProcessingAttempts,
                Result = result ?? current.Result,
                UpdatedAt = DateTimeOffset.UtcNow
            };
            await PersistAsync(updated, token);
            return updated;
        }
        finally { jobLock.Release(); }
    }

    public async Task<CancellationOutcome> RequestCancellationAsync(Guid id, Action signal, CancellationToken token = default)
    {
        var jobLock = LockFor(id);
        await jobLock.WaitAsync(token);
        try
        {
            if (!_jobs.TryGetValue(id, out var current)) return CancellationOutcome.NotFound;
            if (IsTerminal(current.State)) return CancellationOutcome.AlreadyTerminal;
            var queued = current.State == JobState.Queued;
            var updated = current with
            {
                State = queued ? JobState.Cancelled : current.State,
                Progress = queued ? 100 : current.Progress,
                Stage = queued ? "cancelled" : "cancelling",
                Error = queued ? new JobError("JOB_CANCELLED", "The job was cancelled.", false, "cancelled") : current.Error,
                CancellationRequested = true,
                UpdatedAt = DateTimeOffset.UtcNow
            };
            await PersistAsync(updated, token);
            signal();
            return CancellationOutcome.Accepted;
        }
        finally { jobLock.Release(); }
    }

    private async Task PersistAsync(JobRecord updated, CancellationToken token)
    {
        var path = Path.Combine(DirectoryFor(updated.Id), "job.json");
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(updated, JsonOptions), token);
            token.ThrowIfCancellationRequested();
            await RetryAtomicMoveAsync(() => File.Move(temporary, path, true), token);
            _jobs[updated.Id] = updated;
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static bool IsTerminal(JobState state) => state is JobState.ReadyToPublish or JobState.Partial or
        JobState.Failed or JobState.Cancelled or JobState.Expired;

    private SemaphoreSlim LockFor(Guid id) => _jobLocks[(int)((uint)id.GetHashCode() % (uint)_jobLocks.Length)];

    public async Task<bool> RemoveTerminalAsync(Guid id, CancellationToken token = default)
    {
        var jobLock = LockFor(id);
        await jobLock.WaitAsync(token);
        try
        {
            if (!_jobs.TryGetValue(id, out var job) || job.State is not (JobState.ReadyToPublish or JobState.Partial or JobState.Failed or JobState.Cancelled or JobState.Expired)) return false;
            if (job.Error?.Code is "NX_ADAPTER_TERMINATION_UNCONFIRMED" or "NX_ADAPTER_TERMINATION_FAILED")
                return false;
            var root = Path.GetFullPath(Root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var directory = Path.GetFullPath(DirectoryFor(id));
            if (!directory.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(directory).Equals(id.ToString("N"), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Refusing to clean a job directory outside the worker data root.");
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
            _jobs.TryRemove(id, out _);
            return true;
        }
        finally
        {
            jobLock.Release();
        }
    }
}

