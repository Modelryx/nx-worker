using Modelryx.NX.Core;

namespace Modelryx.NX.Api;

public static class JobRequestValidator
{
    private static readonly HashSet<string> AllowedOutputs = new(StringComparer.OrdinalIgnoreCase)
        { "native-snapshot", "part-metadata", "model-preview", "step", "parasolid", "glb", "drawing-pdf", "component-geometry", "drawing-representations", "presentation-representations" };

    public static string? Validate(CadJobRequest? request, long sourceSize, DateTimeOffset now)
    {
        if (request is null || request.ContractVersion != "1.0" ||
            !string.Equals(request.CadSystem, "siemens_nx", StringComparison.OrdinalIgnoreCase))
            return "Only Siemens NX contract version 1.0 is supported.";
        if (request.Source is null || request.JobId == Guid.Empty || request.Attempt < 1 ||
            sourceSize <= 0 || request.Source.Size != sourceSize ||
            !Guid.TryParseExact(request.Source.SnapshotId, "D", out var snapshotId) || snapshotId == Guid.Empty || request.ExpiresAt <= now)
            return "The job identity, attempt, source size, or expiration is invalid.";
        if (request.DocumentKind is null || !new[] { "part", "assembly", "drawing", "model" }
                .Contains(request.DocumentKind, StringComparer.OrdinalIgnoreCase))
            return "The requested document kind is invalid.";
        var hash = request.Source.Sha256;
        var path = request.Source.RootPath;
        if (hash is null || hash.Length != 64 || !hash.All(Uri.IsHexDigit) || !IsSafeRelativePath(path) ||
            !string.Equals(Path.GetExtension(path), ".prt", StringComparison.OrdinalIgnoreCase))
            return "The source hash or NX root path is invalid.";
        if (request.RequiredOutputs is null || request.RequiredOutputs.Count == 0 ||
            request.RequiredOutputs.Concat(request.PreferredOutputs ?? []).Any(role => !AllowedOutputs.Contains(role)))
            return "The requested output roles are invalid.";
        if (request.RequiredOutputs.Distinct(StringComparer.OrdinalIgnoreCase).Count() != request.RequiredOutputs.Count ||
            (request.PreferredOutputs is { } preferred && preferred.Distinct(StringComparer.OrdinalIgnoreCase).Count() != preferred.Count))
            return "Output roles must be unique within each list.";
        return null;
    }

    private static bool IsSafeRelativePath(string? value)
    {
        if (value is null || value.Length > 260) return false;
        try { NxRelativePath.Normalize(value); return true; }
        catch (InvalidDataException) { return false; }
    }
}

