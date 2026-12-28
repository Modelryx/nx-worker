using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Modelryx.NX.Api;
using Modelryx.NX.Core;

internal static class GraphicalPublicationChecks
{
    public static async Task RunAsync(string evidenceDirectory)
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true };
        var workspace = Path.GetFullPath(evidenceDirectory);
        var native = JsonSerializer.Deserialize<NxAdapterRequest>(await File.ReadAllTextAsync(Path.Combine(workspace, "request.json")), options)!;
        if (Path.GetFullPath(native.WorkspacePath) != workspace) throw new InvalidDataException("Native evidence workspace differs.");
        var adapter = JsonSerializer.Deserialize<NxAdapterResult>(await File.ReadAllTextAsync(
            Path.Combine(workspace, NxRelativePath.Normalize(native.ResultPath!))), options)!;
        var source = Path.Combine(workspace, NxRelativePath.Normalize(native.RootPath));
        var hash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(source))).ToLowerInvariant();
        var snapshot = JsonSerializer.Deserialize<NxSnapshot>(await File.ReadAllTextAsync(
            Path.Combine(workspace, NxRelativePath.Normalize(native.SnapshotPath))),
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower, PropertyNameCaseInsensitive = true })!;
        if (snapshot.DocumentType is not ("part" or "assembly"))
            throw new InvalidDataException("Graphical evidence must retain its native document kind.");
        var request = new CadJobRequest("1.0", native.JobId, 1, "siemens_nx", snapshot.DocumentType,
            new SourceContract(Guid.NewGuid().ToString(), hash, new FileInfo(source).Length, native.RootPath),
            native.Arrangement is null && native.ReferenceSet is null ? null : new ConfigurationContract(native.Arrangement, native.ReferenceSet),
            ["native-snapshot", "part-metadata", "model-preview", "presentation-representations"], [], DateTimeOffset.UtcNow.AddMinutes(10));
        var directory = Path.Combine(workspace, "publication-" + Guid.NewGuid().ToString("N"));
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            { ["Worker:DataDirectory"] = directory }).Build();
        var store = new JobStore(configuration); store.Load();
        using var processor = new JobProcessor(new JobQueue(), store, new JobCancellationRegistry(), configuration,
            new WorkerMetrics(), NullLogger<JobProcessor>.Instance);
        var job = new JobRecord(request.JobId, request, JobState.Validating, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        var method = typeof(JobProcessor).GetMethod("BuildResultAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var result = await (Task<CadJobResult>)method.Invoke(processor, [job, native, adapter, directory, CancellationToken.None])!;
        if (result.Outputs.Count != 4) throw new Exception("Native graphical publication omitted required roles.");
        if (result.Configuration != request.Configuration)
            throw new Exception("Native graphical publication lost the requested configuration.");
        var output = result.Outputs.Single(item => item.Role == "presentation-representations");
        var published = Path.Combine(directory, "output", "presentation-representations.zip");
        if (output.Size != new FileInfo(published).Length || output.Sha256 !=
            Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(published))).ToLowerInvariant())
            throw new Exception("Native graphical publication changed artifact bytes or hashes.");
        if (RepresentationBundleValidator.Validate(published, "presentation-representations") != 0)
            throw new Exception("Native graphical publication contains failed views.");
        await File.WriteAllTextAsync(Path.Combine(directory, "verified.json"), JsonSerializer.Serialize(result, options));
        Console.WriteLine("PASS: real graphical artifacts passed API normalization, required roles, provenance and digest validation. Evidence: " + directory);
    }
}
