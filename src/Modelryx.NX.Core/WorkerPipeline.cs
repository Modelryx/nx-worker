using System.Text.Json;

namespace Modelryx.NX.Core;

public sealed class WorkerPipeline
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true, PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower, WriteIndented = true };

    public async Task<WorkerOutputs> RunOfflineAsync(string snapshotPath, string? derivedArtifactPath, string outputDirectory,
        CancellationToken cancellationToken = default, string? expectedRootPath = null)
    {
        var snapshotJson = await File.ReadAllTextAsync(snapshotPath, cancellationToken);
        var snapshot = JsonSerializer.Deserialize<NxSnapshot>(snapshotJson, JsonOptions) ?? throw new InvalidDataException("NX snapshot is empty.");
        if (expectedRootPath is not null) NxSnapshotIdentity.ValidateSourceFilename(snapshot, expectedRootPath);
        var output = Path.GetFullPath(outputDirectory);
        var rawPath = Path.Combine(output, "nx.snapshot.json");
        var metadataPath = Path.Combine(output, "part-metadata.json");
        var previewPath = Path.Combine(output, "model-preview.json");
        var generatedPaths = new[] { rawPath, metadataPath, previewPath };
        if (generatedPaths.Contains(Path.GetFullPath(snapshotPath), StringComparer.OrdinalIgnoreCase) ||
            (!string.IsNullOrWhiteSpace(derivedArtifactPath) &&
             generatedPaths.Contains(Path.GetFullPath(derivedArtifactPath), StringComparer.OrdinalIgnoreCase)))
            throw new InvalidDataException("NX offline output paths cannot overwrite input evidence.");
        Directory.CreateDirectory(output);
        foreach (var generatedPath in generatedPaths) WorkspacePathGuard.RejectLinks(output, generatedPath);
        await WriteEvidenceAsync(rawPath, snapshotJson, cancellationToken);
        await WriteEvidenceAsync(metadataPath, new MetadataNormalizer().Normalize(snapshot).ToJsonString(JsonOptions), cancellationToken);
        await WriteEvidenceAsync(previewPath, PreviewManifestBuilder.Build(snapshot).ToJsonString(JsonOptions), cancellationToken);

        if (string.IsNullOrWhiteSpace(derivedArtifactPath)) return new(rawPath, metadataPath, previewPath, null, null);
        if (!File.Exists(derivedArtifactPath)) throw new FileNotFoundException("Derived NX artifact was not found.", derivedArtifactPath);
        if (new FileInfo(derivedArtifactPath).Length == 0) throw new InvalidDataException("Derived NX artifact is empty.");
        var extension = Path.GetExtension(derivedArtifactPath).ToLowerInvariant();
        var (kind, name) = extension switch { ".step" or ".stp" => ("STEP", "model.step"), ".x_t" or ".x_b" => ("PARASOLID", "model" + extension), ".glb" => ("GLB", "model.glb"), ".pdf" => ("PDF", "drawing.pdf"), _ => throw new InvalidDataException("Derived NX artifact must be STEP, Parasolid, GLB, or PDF.") };
        var staged = Path.Combine(output, name);
        WorkspacePathGuard.RejectLinks(output, staged);
        if (string.Equals(Path.GetFullPath(derivedArtifactPath), staged, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(Path.GetFullPath(snapshotPath), staged, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("NX offline derived output cannot overwrite input evidence.");
        ValidateDerived(kind, derivedArtifactPath);
        var temporary = staged + "." + Guid.NewGuid().ToString("N") + ".tmp" + Path.GetExtension(staged);
        try
        {
            await using (var input = new FileStream(derivedArtifactPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true))
            await using (var destination = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
                await input.CopyToAsync(destination, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            ValidateDerived(kind, temporary);
            var boundPreview = kind == "GLB"
                ? NxPreviewBindings.Bind(PreviewManifestBuilder.Build(snapshot), temporary) : null;
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, staged, true);
            if (boundPreview is not null)
                await WriteEvidenceAsync(previewPath, boundPreview.ToJsonString(JsonOptions), cancellationToken);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
        return new(rawPath, metadataPath, previewPath, staged, kind);
    }

    private static void ValidateDerived(string kind, string path)
    {
        if (new FileInfo(path).Length == 0) throw new InvalidDataException("Derived NX artifact is empty.");
        if (kind == "STEP") NxDerivedArtifactValidator.ValidateStep(path);
        if (kind == "GLB") NxDerivedArtifactValidator.ValidateGlb(path);
        if (kind == "PDF") NxDerivedArtifactValidator.ValidatePdf(path);
    }

    internal static async Task WriteEvidenceAsync(string path, string content, CancellationToken cancellationToken)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
            await using (var writer = new StreamWriter(stream))
                await writer.WriteAsync(content.AsMemory(), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}

