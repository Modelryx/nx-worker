using System.Net.Http.Json;
using System.Text.Json.Serialization;
using System.Text.Json;
using Modelryx.NX.Core;

namespace Modelryx.NX.Api;

internal sealed record StepConversionJob([property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("state")] string State, [property: JsonPropertyName("error")] string? Error);

public sealed class StepWorkerClient(HttpClient http, IConfiguration configuration, ILogger<StepWorkerClient>? logger = null)
{
    private int stepKeyWarningLogged;

    /// <summary>
    /// The key this host presents to the STEP worker: StepWorker:ApiKey, then the legacy shared
    /// MODELRYX_INTERNAL_WORKER_KEY, then Worker:ApiKey so single-key installs keep working.
    /// </summary>
    public static string? StepWorkerKey(IConfiguration configuration) => new[]
    {
        configuration["StepWorker:ApiKey"],
        Environment.GetEnvironmentVariable("MODELRYX_INTERNAL_WORKER_KEY"),
        configuration["Worker:ApiKey"]
    }.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));

    public Task<bool> ConvertStepToGlbAsync(string stepPath, string outputPath, CancellationToken cancellationToken) =>
        ConvertAsync(stepPath, outputPath, "model.step", "nx-step:", false, cancellationToken);

    public Task<bool> ConvertComponentBundleToGlbAsync(string bundlePath, string outputPath, CancellationToken cancellationToken) =>
        ConvertAsync(bundlePath, outputPath, "components.zip", "nx-components:", true, cancellationToken);

    private async Task<bool> ConvertAsync(string sourcePath, string outputPath, string filename, string idempotencyPrefix,
        bool componentBundle, CancellationToken cancellationToken)
    {
        var serviceUrl = configuration["StepWorker:ServiceUrl"];
        if (string.IsNullOrWhiteSpace(serviceUrl)) return false;
        var apiKey = StepWorkerKey(configuration);
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException("StepWorker:ApiKey (or the legacy MODELRYX_INTERNAL_WORKER_KEY) is required when STEP fallback is enabled.");
        if (apiKey == configuration["Worker:ApiKey"] && Interlocked.Exchange(ref stepKeyWarningLogged, 1) == 0)
            logger?.LogWarning(
                "StepWorker:ApiKey is the same key Modelryx uses to call this worker. Give the STEP " +
                "worker its own key so this host's credentials cannot be reused against it.");

        var baseUri = new Uri(serviceUrl.TrimEnd('/') + "/");
        HttpRequestMessage CreateRequest(HttpMethod method, string path)
        {
            var message = new HttpRequestMessage(method, new Uri(baseUri, path));
            message.Headers.Add("X-Modelryx-Worker-Key", apiKey);
            return message;
        }
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, configuration.GetValue("StepWorker:TimeoutSeconds", 660))));
        var poll = TimeSpan.FromMilliseconds(Math.Max(10, configuration.GetValue("StepWorker:PollMilliseconds", 1000)));
        if (componentBundle)
        {
            using var capabilityRequest = CreateRequest(HttpMethod.Get, "capabilities");
            using var capabilityResponse = await http.SendAsync(capabilityRequest, deadline.Token);
            capabilityResponse.EnsureSuccessStatusCode();
            using var payload = JsonDocument.Parse(await capabilityResponse.Content.ReadAsStringAsync(deadline.Token));
            if (!payload.RootElement.TryGetProperty("capabilities", out var capabilities) ||
                !capabilities.TryGetProperty("component_bundle_to_glb", out var supported) || supported.ValueKind != JsonValueKind.True ||
                !capabilities.TryGetProperty("component_bundle_input_units", out var units) || units.ValueKind != JsonValueKind.Array ||
                !units.EnumerateArray().Any(unit => unit.ValueKind == JsonValueKind.String && unit.GetString() == "millimeter"))
                throw new InvalidOperationException("STEP worker does not advertise millimeter component-bundle conversion.");
        }
        await using var input = File.OpenRead(sourcePath);
        using var content = new MultipartFormDataContent();
        content.Add(new StreamContent(input), "source", filename);
        using var submission = CreateRequest(HttpMethod.Post, "api/v1/jobs");
        submission.Content = content;
        // Each conversion has its own key. With the hash of the file as key, the STEP server returned an old
        // failure for the same file, and cancelling could stop the conversion of another job.
        submission.Headers.Add("Idempotency-Key", $"{idempotencyPrefix}{Guid.NewGuid():N}");
        using var submitted = await http.SendAsync(submission, deadline.Token);
        submitted.EnsureSuccessStatusCode();
        var job = await submitted.Content.ReadFromJsonAsync<StepConversionJob>(cancellationToken: deadline.Token)
            ?? throw new InvalidDataException("STEP converter returned an empty response.");
        var jobPath = $"api/v1/jobs/{Uri.EscapeDataString(job.Id)}";
        try
        {
            while (job.State is "QUEUED" or "PROCESSING")
            {
                await Task.Delay(poll, deadline.Token);
                using var statusRequest = CreateRequest(HttpMethod.Get, jobPath);
                using var statusResponse = await http.SendAsync(statusRequest, deadline.Token);
                statusResponse.EnsureSuccessStatusCode();
                job = await statusResponse.Content.ReadFromJsonAsync<StepConversionJob>(cancellationToken: deadline.Token)
                    ?? throw new InvalidDataException("STEP converter returned an empty status.");
            }
        }
        catch
        {
            // Nobody waits for the conversion any more. The STEP server would go on until its own limit.
            await CancelAsync();
            throw;
        }
        async Task CancelAsync()
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            try
            {
                using var cancel = CreateRequest(HttpMethod.Post, jobPath + "/cancel");
                using var response = await http.SendAsync(cancel, limit.Token);
                response.EnsureSuccessStatusCode();
            }
            catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException)
            {
                logger?.LogWarning("{Path} could not be cancelled: {Reason}", jobPath, error.Message);
            }
        }
        if (job.State != "READY") throw new InvalidOperationException($"STEP conversion {job.Id} failed: {job.Error}");
        var completed = false;
        try
        {
            using var downloadRequest = CreateRequest(HttpMethod.Get, $"api/v1/jobs/{Uri.EscapeDataString(job.Id)}/glb");
            using var downloaded = await http.SendAsync(downloadRequest, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            downloaded.EnsureSuccessStatusCode();
            await using var source = await downloaded.Content.ReadAsStreamAsync(deadline.Token);
            await using (var destination = new FileStream(outputPath, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 81920, true))
                await source.CopyToAsync(destination, deadline.Token);
            NxDerivedArtifactValidator.ValidateGlb(outputPath);
            completed = true;
            return true;
        }
        finally
        {
            if (!completed && File.Exists(outputPath))
            {
                try { File.Delete(outputPath); }
                catch { /* Preserve the original conversion exception. */ }
            }
        }
    }
}


