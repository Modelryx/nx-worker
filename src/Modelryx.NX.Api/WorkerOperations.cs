using System.Globalization;
using System.Text;

namespace Modelryx.NX.Api;

public sealed class WorkerMetrics
{
    private long _submitted;
    private long _duplicates;
    private long _retries;
    private long _cleaned;
    public void Submitted(bool duplicate) { Interlocked.Increment(ref _submitted); if (duplicate) Interlocked.Increment(ref _duplicates); }
    public void Retried() => Interlocked.Increment(ref _retries);
    public void Cleaned() => Interlocked.Increment(ref _cleaned);

    public string Render(JobStore store)
    {
        var jobs = store.List().ToArray();
        var queued = jobs.Where(job => job.State == JobState.Queued).ToArray();
        var oldest = queued.Length == 0 ? 0 : Math.Max(0, (DateTimeOffset.UtcNow - queued.Min(job => job.CreatedAt)).TotalSeconds);
        var output = new StringBuilder();
        Metric(output, "modelryx_nx_jobs_submitted_total", Volatile.Read(ref _submitted));
        Metric(output, "modelryx_nx_jobs_duplicate_total", Volatile.Read(ref _duplicates));
        Metric(output, "modelryx_nx_job_retries_total", Volatile.Read(ref _retries));
        Metric(output, "modelryx_nx_jobs_cleaned_total", Volatile.Read(ref _cleaned));
        Metric(output, "modelryx_nx_queue_depth", queued.Length);
        Metric(output, "modelryx_nx_active_jobs", jobs.Count(job => job.State is JobState.Reconstructing or JobState.Extracting or JobState.Validating));
        Metric(output, "modelryx_nx_jobs_retained_unconfirmed_termination", jobs.Count(job => job.State == JobState.Failed &&
            job.Error?.Code is "NX_ADAPTER_TERMINATION_FAILED" or "NX_ADAPTER_TERMINATION_UNCONFIRMED"));
        output.Append("modelryx_nx_oldest_queued_seconds ").Append(oldest.ToString("0.###", CultureInfo.InvariantCulture)).Append('\n');
        foreach (var group in jobs.GroupBy(job => job.State))
            Metric(output, $"modelryx_nx_jobs{{state=\"{group.Key.ToString().ToLowerInvariant()}\"}}", group.Count());
        foreach (var group in jobs.Where(job => job.State == JobState.Failed && job.Error is not null).GroupBy(job => job.Error!.Code))
            Metric(output, $"modelryx_nx_failures{{code=\"{Escape(group.Key)}\"}}", group.Count());
        return output.ToString();
    }
    private static void Metric(StringBuilder output, string name, long value) => output.Append(name).Append(' ').Append(value).Append('\n');
    private static string Escape(string value) => value.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n");
}

public sealed class JobMaintenanceService(JobStore store, WorkerMetrics metrics,
    IConfiguration configuration, ILogger<JobMaintenanceService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await CleanupAsync(stoppingToken); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { logger.LogWarning(error, "NX worker retention cleanup failed."); }
            var minutes = Math.Max(1, configuration.GetValue("Worker:CleanupIntervalMinutes", 15));
            await Task.Delay(TimeSpan.FromMinutes(minutes), stoppingToken);
        }
    }

    internal async Task CleanupAsync(CancellationToken token)
    {
        var hours = Math.Max(1, configuration.GetValue("Worker:RetentionHours", 168));
        var cutoff = DateTimeOffset.UtcNow.AddHours(-hours);
        foreach (var job in store.List().Where(IsTerminal).Where(job => job.UpdatedAt < cutoff).ToArray())
            if (await store.RemoveTerminalAsync(job.Id, token)) metrics.Cleaned();
    }

    private static bool IsTerminal(JobRecord job) => job.State is JobState.ReadyToPublish or JobState.Partial
        or JobState.Failed or JobState.Cancelled or JobState.Expired;
}


