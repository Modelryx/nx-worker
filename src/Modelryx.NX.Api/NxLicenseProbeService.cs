using System.Diagnostics;
using System.Text.Json;
using Modelryx.NX.Core;

namespace Modelryx.NX.Api;

/// <summary>Observe the actual NX session in a disposable process without opening or saving CAD files.</summary>
public sealed class NxLicenseProbeService(IConfiguration configuration, NxLicenseMonitor licenses,
    NxNativeExecutionGate executionGate, ILogger<NxLicenseProbeService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            if (configuration.GetValue("Worker:LicenseProbeEnabled", true) &&
                !string.IsNullOrWhiteSpace(configuration["Worker:NativeLicenseFeatures"]))
            {
                try { await ProbeAsync(stoppingToken); }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
                catch (Exception error)
                {
                    logger.LogWarning(error, "NX license verification failed");
                    try { licenses.ObserveFailure("NX license probe failed: " + error.Message); }
                    catch (Exception storageError) when (storageError is IOException or UnauthorizedAccessException)
                    { logger.LogWarning(storageError, "Could not persist NX license failure"); }
                }
            }
            licenses.StartupCheckFinished();
            await Task.Delay(TimeSpan.FromSeconds(Math.Max(60, configuration.GetValue("Worker:LicenseProbeSeconds", 900))), stoppingToken);
        }
    }

    private async Task ProbeAsync(CancellationToken token)
    {
        var executable = configuration["Worker:AdapterExecutable"];
        if (!File.Exists(executable)) throw new InvalidOperationException("NX adapter is unavailable.");
        var workspace = Path.Combine(Path.GetFullPath(configuration["Worker:DataDirectory"] ?? "worker-data"), "license-probes", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        var confirmed = true;
        try
        {
            var result = Path.Combine(workspace, "license.json");
            var start = new ProcessStartInfo(executable!)
            {
                WorkingDirectory = workspace, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            start.ArgumentList.Add("--license-probe"); start.ArgumentList.Add(result);
            foreach (var name in new[] { "TEMP", "TMP", "UGII_TMP_DIR" }) start.Environment[name] = workspace;
            start.Environment["MODELRYX_NX_REQUIRED_LICENSES"] = configuration["Worker:NativeLicenseFeatures"]!;
            using var executionLease = await executionGate.EnterAsync(token);
            using var process = Process.Start(start) ?? throw new IOException("NX license probe could not start.");
            confirmed = false;
            var stdout = BoundedStreamReader.ReadAsync(process.StandardOutput, 65536);
            var stderr = BoundedStreamReader.ReadAsync(process.StandardError, 4000);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, configuration.GetValue("Worker:LicenseProbeTimeoutSeconds", 90))));
            try { await process.WaitForExitAsync(deadline.Token); confirmed = true; }
            catch (OperationCanceledException)
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)); confirmed = true; }
                catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception or TimeoutException)
                { throw new IOException("NX license probe termination could not be confirmed; diagnostics retained.", error); }
                if (token.IsCancellationRequested) throw;
                throw new TimeoutException("NX license probe timed out.");
            }
            await stdout; var diagnostics = await stderr;
            if (process.ExitCode != 0) throw new IOException("NX licensing process failed: " + diagnostics.Text);
            WorkspacePathGuard.RejectLinks(workspace, result);
            if (!File.Exists(result) || new FileInfo(result).Length > 65536) throw new InvalidDataException("NX license probe returned no bounded evidence.");
            var evidence = JsonSerializer.Deserialize<NxLicenseEvidence>(await File.ReadAllTextAsync(result, token), new JsonSerializerOptions(JsonSerializerDefaults.Web));
            licenses.Observe(evidence);
            licenses.RecordNxVersion(evidence?.NxVersion);
        }
        finally { if (confirmed) Directory.Delete(workspace, true); }
    }
}
