using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Net.Http.Headers;
using Modelryx.NX.Api;
using Modelryx.NX.Core;

var builder = WebApplication.CreateBuilder(args);
var maxUploadBytes = builder.Configuration.GetValue("Worker:MaxUploadBytes", 536_870_912L);
// Bound the complete multipart request while allowing the 64 KiB request JSON and headers.
const long multipartOverheadBytes = 128 * 1024;
if (maxUploadBytes <= 0 || maxUploadBytes > long.MaxValue - multipartOverheadBytes)
    throw new InvalidOperationException("Worker:MaxUploadBytes must be positive and leave room for multipart overhead.");
var maxRequestBytes = maxUploadBytes + multipartOverheadBytes;
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = maxRequestBytes);
builder.Services.Configure<FormOptions>(options => options.MultipartBodyLengthLimit = maxRequestBytes);
builder.Services.AddSingleton<JobStore>();
builder.Services.AddSingleton<JobQueue>();
builder.Services.AddSingleton<JobCancellationRegistry>();
builder.Services.AddSingleton<WorkerMetrics>();
builder.Services.AddSingleton<NxLicenseMonitor>();
builder.Services.AddSingleton<NxNativeExecutionGate>();
builder.Services.AddHttpClient<StepWorkerClient>();
builder.Services.AddHostedService<JobMaintenanceService>();
if (builder.Configuration.GetValue("Worker:ProcessingEnabled", false))
{
    builder.Services.AddHostedService<JobProcessor>();
    builder.Services.AddHostedService<NxLicenseProbeService>();
}
var app = builder.Build();
if (string.IsNullOrWhiteSpace(builder.Configuration["Worker:ApiKey"]) &&
    !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("MODELRYX_INTERNAL_WORKER_KEY")))
    app.Logger.LogWarning("Authenticating Modelryx with the legacy shared MODELRYX_INTERNAL_WORKER_KEY. " +
        "Set Worker:ApiKey to this worker's key from the server's MODELRYX_CAD_WORKER_KEYS.");
var store = app.Services.GetRequiredService<JobStore>();
var licenses = app.Services.GetRequiredService<NxLicenseMonitor>();
store.Load();

bool AdapterAvailable() => File.Exists(builder.Configuration["Worker:AdapterExecutable"]);
bool ProcessingEnabled() => builder.Configuration.GetValue("Worker:ProcessingEnabled", false);
bool NativeQualified() => builder.Configuration.GetValue("Worker:NativeProcessingQualified", false);
bool AllowUnqualifiedAdapter() => builder.Configuration.GetValue("Worker:AllowUnqualifiedAdapter", false);
bool CapabilitiesAvailable() => NativeCapabilities.Available(AdapterAvailable(), ProcessingEnabled(), NativeQualified());
bool DevelopmentCapabilitiesAvailable() => NativeCapabilities.DevelopmentAvailable(
    AdapterAvailable(), ProcessingEnabled(), AllowUnqualifiedAdapter(), NativeQualified());
bool AcceptingJobs() => AdapterAvailable() && ProcessingEnabled() &&
    (NativeQualified() || AllowUnqualifiedAdapter());
string? WorkerKey() => new[]
{
    builder.Configuration["Worker:ApiKey"], Environment.GetEnvironmentVariable("MODELRYX_INTERNAL_WORKER_KEY")
}.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
(string Code, string Detail) ReadinessFailure() => WorkerKey() is null
    ? ("WORKER_KEY_NOT_CONFIGURED", "Configure Worker:ApiKey (or the legacy MODELRYX_INTERNAL_WORKER_KEY).")
    : !AdapterAvailable()
    ? ("NX_ADAPTER_NOT_CONFIGURED", "NXOpen adapter is not configured.")
    : !ProcessingEnabled()
        ? ("NX_PROCESSING_DISABLED", "NX job processing is disabled.")
        : !NativeQualified()
        ? ("NX_NATIVE_PROCESSING_UNQUALIFIED", "NX native processing has not been qualified on this host.")
        : ("NX_LICENSE_" + licenses.Snapshot.Status, licenses.Snapshot.Detail);

app.Use(async (context, next) =>
{
    if (context.Request.Path == "/health" || context.Request.Path == "/ready") { await next(); return; }
    var configured = WorkerKey();
    if (configured is null || !SecureEquals(configured, context.Request.Headers["X-Modelryx-Worker-Key"].FirstOrDefault()))
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        await context.Response.WriteAsJsonAsync(new { error = "A valid worker key is required." });
        return;
    }
    await next();
});

app.MapGet("/health", () => Results.Ok(new { status = "ok", cadSystem = "siemens_nx" }));
app.MapGet("/ready", (HttpResponse response) =>
{
    if (CapabilitiesAvailable() && WorkerKey() is not null && licenses.Snapshot.Status == "VERIFIED")
        return Results.Ok(new { status = "ready", license = licenses.Snapshot });
    var failure = ReadinessFailure();
    // Tell Modelryx when to look again, so it waits for a starting worker instead of failing the job
    // (IV-06). "starting" means the worker is configured and the first license check since start is
    // still running.
    var starting = failure.Code.StartsWith("NX_LICENSE_", StringComparison.Ordinal) && !licenses.StartupCheckDone;
    response.Headers.RetryAfter = (starting ? 15 : 60).ToString(System.Globalization.CultureInfo.InvariantCulture);
    return Results.Json(
        new { status = starting ? "starting" : "not_ready", reasonCode = failure.Code, reason = failure.Detail, license = licenses.Snapshot },
        statusCode: 503
    );
});
app.MapGet("/api/v1/capabilities", () =>
{
    var qualified = CapabilitiesAvailable();
    var preferred = NativeCapabilities.PreferredOutputs(qualified,
        builder.Configuration.GetValue("Worker:AssemblyProcessingQualified", false),
        builder.Configuration.GetValue("Worker:DrawingProcessingQualified", false) &&
            builder.Configuration.GetValue("Worker:DrawingProcessingEnabled", false),
        builder.Configuration.GetValue("Worker:NativeGlbQualified", false) ||
            builder.Configuration.GetValue("Worker:ReferenceGeometryEnabled", false) &&
            builder.Configuration.GetValue("Worker:ReferenceGeometryQualified", false),
        builder.Configuration.GetValue("Worker:DrawingPdfEnabled", false),
        builder.Configuration.GetValue("Worker:AssemblyGlbEnabled", false) &&
            builder.Configuration.GetValue("Worker:AssemblyGlbQualified", false),
        builder.Configuration.GetValue("Worker:StepExportQualified", false),
        builder.Configuration.GetValue("Worker:AssemblyStepExportQualified", false),
        builder.Configuration.GetValue("Worker:RelatedDrawingsEnabled", false) &&
            builder.Configuration.GetValue("Worker:RelatedDrawingsQualified", false) &&
            builder.Configuration.GetValue("Worker:DrawingPdfEnabled", false),
        builder.Configuration.GetValue("Worker:SavedViewsEnabled", false) && builder.Configuration.GetValue("Worker:SavedViewsQualified", false) &&
            builder.Configuration.GetValue("Worker:GraphicalProcessingEnabled", false) &&
            builder.Configuration.GetValue("Worker:GraphicalProcessingQualified", false) &&
            File.Exists(builder.Configuration["Worker:GraphicalExecutable"]),
        builder.Configuration.GetValue("Worker:AssemblyStepGlbEnabled", false) &&
            builder.Configuration.GetValue("Worker:AssemblyStepGlbQualified", false) &&
            builder.Configuration.GetValue("Worker:AssemblyStepExportQualified", false));
    var roles = NativeCapabilities.OutputRoles(qualified, preferred.Values.SelectMany(roles => roles).Distinct());
    var outputContracts = new Dictionary<string, string>();
    if (roles.Contains("component-geometry")) outputContracts["component-geometry"] = "component-geometry-step-v1";
    if (roles.Contains("drawing-representations")) outputContracts["drawing-representations"] = "related-drawing-v1";
    if (roles.Contains("presentation-representations")) outputContracts["presentation-representations"] = "saved-views-v1";
    return Results.Ok(new
    {
        cadSystem = "siemens_nx",
        workerName = "Siemens NX",
        workerVersion = typeof(Program).Assembly.GetName().Version?.ToString() ?? "0.1.0",
        // NX release from the last native run, shown by Modelryx in CAD server availability.
        cadVersion = NxLicenseMonitor.DisplayVersion(licenses.NxVersion),
        contractVersion = "1.0",
        adapterVersion = typeof(Program).Assembly.GetName().Version?.ToString() ?? "0.1.0",
        contractVersions = new[] { "1.0" },
        documentKinds = preferred.Keys.ToArray(),
        sourceExtensions = new[] { ".prt" },
        outputRoles = roles,
        processingProfile = new { preferredOutputs = preferred, outputContracts,
            includeRelatedDrawings = outputContracts.ContainsKey("drawing-representations") },
        dependencyAnalysis = false,
        capabilities = NativeCapabilities.Features(CapabilitiesAvailable()),
        maxConcurrentJobs = 1,
        license = licenses.Snapshot,
        nativeAdapterAvailable = AdapterAvailable(),
        jobProcessingAvailable = ProcessingEnabled(),
        nativeProcessingQualified = NativeQualified(),
        development = new
        {
            enabled = DevelopmentCapabilitiesAvailable(),
            documentKinds = NativeCapabilities.DevelopmentDocumentKinds(DevelopmentCapabilitiesAvailable(),
                builder.Configuration.GetValue("Worker:DrawingProcessingEnabled", false)),
            capabilities = NativeCapabilities.DevelopmentFeatures(DevelopmentCapabilitiesAvailable(),
                builder.Configuration.GetValue("Worker:DrawingProcessingEnabled", false)),
            detail = DevelopmentCapabilitiesAvailable()
                ? "Development-only NX extraction; /ready remains unavailable and production routing is disabled."
                : "Development-only capabilities require an enabled adapter, job processor, and AllowUnqualifiedAdapter with production qualification disabled."
        },
        nativeGlb = new
        {
            status = builder.Configuration.GetValue("Worker:NativeGlbQualified", false) ? "QUALIFIED" : "UNVERIFIED",
            detail = builder.Configuration.GetValue("Worker:NativeGlbQualified", false)
                ? "Qualified NX Extended Reality GLB export is enabled for parts; STEP conversion remains the fallback."
                : "Direct GLB is unqualified or unavailable; requested previews use STEP conversion when configured."
        }
    });
});
app.MapGet("/api/v1/jobs", (JobStore jobs) => Results.Ok(jobs.List()));
app.MapGet("/metrics", (JobStore jobs, WorkerMetrics metrics) => Results.Text(metrics.Render(jobs), "text/plain; version=0.0.4"));
app.MapGet("/api/v1/jobs/{id:guid}", (Guid id, JobStore jobs) => jobs.Get(id) is { } job ? Results.Ok(job) : Results.NotFound());
app.MapGet("/api/v1/jobs/{id:guid}/outputs/{role}", (Guid id, string role, JobStore jobs) =>
{
    var job = jobs.Get(id);
    if (job?.State is not (JobState.ReadyToPublish or JobState.Partial)) return Results.NotFound();
    var manifest = job?.Result?.Outputs.FirstOrDefault(item => item.Role.Equals(role, StringComparison.OrdinalIgnoreCase));
    if (manifest is null) return Results.NotFound();
    var filename = role.ToLowerInvariant() switch
    {
        "native-snapshot" => "nx.snapshot.json", "part-metadata" => "part-metadata.json",
        "model-preview" => "model-preview.json", "step" => "model.step", "parasolid" => "model.x_t",
        "glb" => "model.glb", "drawing-pdf" => "drawing.pdf", "component-geometry" => "component-meshes.zip",
        "drawing-representations" => "drawing-representations.zip", "presentation-representations" => "presentation-representations.zip", _ => null
    };
    if (filename is null) return Results.NotFound();
    var path = Path.Combine(jobs.DirectoryFor(id), "output", filename);
    try { WorkspacePathGuard.RejectLinks(jobs.DirectoryFor(id), path); }
    catch (InvalidDataException) { return Results.NotFound(); }
    return File.Exists(path)
        ? Results.File(path, manifest.MediaType, filename, enableRangeProcessing: true)
        : Results.NotFound();
});

app.MapPost("/api/v1/jobs", async (HttpRequest http, JobStore jobs, WorkerMetrics metrics, CancellationToken token) =>
{
    if (!AcceptingJobs()) return Results.Json(new { error = "NX_PROCESSING_UNAVAILABLE", detail = "Configure and qualify the NXOpen adapter, or explicitly enable the unqualified adapter for development." }, statusCode: 503);
    if (!http.HasFormContentType) return Results.BadRequest(new { error = "multipart/form-data is required." });
    var form = await http.ReadFormAsync(token);
    var requestFile = form.Files.GetFile("request"); var source = form.Files.GetFile("source");
    if (requestFile is null || source is null) return Results.BadRequest(new { error = "Files named request and source are required." });
    if (form.Files.Count(file => file.Name == "request") != 1 || form.Files.Count(file => file.Name == "source") != 1)
        return Results.BadRequest(new { error = "Exactly one request and source file are required." });
    if (requestFile.Length <= 0 || requestFile.Length > 65536)
        return Results.BadRequest(new { error = "The request JSON must be between 1 and 65536 bytes." });
    if (source.Length <= 0 || source.Length > maxUploadBytes) return Results.StatusCode(413);
    CadJobRequest? request;
    try { request = await JsonSerializer.DeserializeAsync<CadJobRequest>(requestFile.OpenReadStream(), new JsonSerializerOptions(JsonSerializerDefaults.Web), token); }
    catch (JsonException error) { return Results.BadRequest(new { error = $"Invalid request JSON: {error.Message}" }); }
    var validationError = JobRequestValidator.Validate(request, source.Length, DateTimeOffset.UtcNow);
    if (validationError is not null) return Results.BadRequest(new { error = validationError });
    try
    {
        await using var stream = source.OpenReadStream();
        var isPackage = MediaTypeHeaderValue.TryParse(source.ContentType, out var contentType) &&
            string.Equals(contentType.MediaType.Value, "application/zip", StringComparison.OrdinalIgnoreCase);
        var (job, created) = await jobs.CreateAsync(request!, stream, token, isPackage);
        if (job.State == JobState.Queued)
            await app.Services.GetRequiredService<JobQueue>().EnqueueAsync(job.Id, app.Lifetime.ApplicationStopping);
        metrics.Submitted(!created);
        return Results.Accepted($"/api/v1/jobs/{job.Id}", job);
    }
    catch (InvalidOperationException error) { return Results.Conflict(new { error = error.Message }); }
}).DisableAntiforgery();

app.MapPost("/api/v1/jobs/{id:guid}/cancel", async (Guid id, JobStore jobs, JobCancellationRegistry cancellations) =>
{
    var outcome = await jobs.RequestCancellationAsync(id, () => cancellations.Cancel(id));
    if (outcome == CancellationOutcome.NotFound) return Results.NotFound();
    return Results.Accepted($"/api/v1/jobs/{id}");
});

app.Run();

static bool SecureEquals(string expected, string? supplied)
{
    if (supplied is null) return false;
    var left = Encoding.UTF8.GetBytes(expected); var right = Encoding.UTF8.GetBytes(supplied);
    return left.Length == right.Length && CryptographicOperations.FixedTimeEquals(left, right);
}
public partial class Program;


