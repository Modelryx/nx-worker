using System.Text.Json.Serialization;

namespace Modelryx.NX.Core;

public sealed record NxAdapterRequest(
    string ContractVersion,
    Guid JobId,
    string WorkspacePath,
    string RootPath,
    string SnapshotPath,
    string OutputDirectory,
    IReadOnlyList<string> RequestedOutputs,
    bool ReadOnly = true,
    string? Arrangement = null,
    string? ReferenceSet = null,
    string? ResultPath = null);

[JsonConverter(typeof(JsonStringEnumConverter<NxAdapterStatus>))]
public enum NxAdapterStatus { Succeeded, Partial, Failed }

public sealed record NxAdapterError(string Code, string Message, bool Retryable, string Stage);
public sealed record NxAdapterOutput(string Role, string RelativePath, string MediaType,
    IReadOnlyDictionary<string, string>? Provenance = null);
public sealed record NxAdapterResult(
    string ContractVersion,
    Guid JobId,
    NxAdapterStatus Status,
    string? NxVersion,
    string AdapterVersion,
    IReadOnlyList<NxAdapterOutput> Outputs,
    IReadOnlyList<string> Warnings,
    NxAdapterError? Error = null);

public sealed record NxAdapterPaths(string Workspace, string Root, string Snapshot, string OutputDirectory, string? Result = null);

public static class AdapterRequestValidator
{
    private static readonly HashSet<string> OutputRoles = new(StringComparer.OrdinalIgnoreCase)
        { "native-snapshot", "step", "parasolid", "glb", "drawing-pdf", "component-bundle", "drawing-representations", "presentation-representations" };

    public static NxAdapterPaths Validate(NxAdapterRequest request)
    {
        if (request.ContractVersion != "1.0") throw new InvalidDataException("Unsupported NX adapter contract version.");
        if (request.JobId == Guid.Empty) throw new InvalidDataException("NX adapter job id is required.");
        if (!request.ReadOnly) throw new InvalidDataException("NX adapter requests must be read-only.");
        if (request.RequestedOutputs is null || request.RequestedOutputs.Count == 0 || request.RequestedOutputs.Any(role => !OutputRoles.Contains(role)))
            throw new InvalidDataException("NX adapter request contains an unsupported output role.");
        if (string.IsNullOrWhiteSpace(request.WorkspacePath)) throw new InvalidDataException("NX adapter workspace is required.");
        var workspace = Path.GetFullPath(request.WorkspacePath);
        if (!Directory.Exists(workspace)) throw new InvalidDataException("NX adapter workspace does not exist.");
        var root = ResolveWithin(workspace, request.RootPath, "root");
        WorkspacePathGuard.RejectLinks(workspace, root);
        if (!File.Exists(root) || !Path.GetExtension(root).Equals(".prt", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("NX adapter root must be an existing .prt inside the workspace.");
        if (new FileInfo(root).Length == 0) throw new InvalidDataException("NX adapter root cannot be empty.");
        var snapshot = ResolveWithin(workspace, request.SnapshotPath, "snapshot");
        WorkspacePathGuard.RejectLinks(workspace, snapshot);
        if (!Path.GetExtension(snapshot).Equals(".json", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("NX adapter snapshot output must be JSON.");
        if (File.Exists(snapshot) || Directory.Exists(snapshot))
            throw new InvalidDataException("NX adapter snapshot output already exists.");
        var output = ResolveWithin(workspace, request.OutputDirectory, "output directory");
        WorkspacePathGuard.RejectLinks(workspace, output);
        if (File.Exists(output)) throw new InvalidDataException("NX adapter output directory cannot be a file.");
        if (Directory.Exists(output) && Directory.EnumerateFileSystemEntries(output).Any())
            throw new InvalidDataException("NX adapter output directory must be empty.");
        var outputPrefix = output.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (root.StartsWith(outputPrefix, StringComparison.OrdinalIgnoreCase) ||
            snapshot.StartsWith(outputPrefix, StringComparison.OrdinalIgnoreCase) ||
            output.StartsWith(snapshot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("NX adapter output directory cannot contain the root or snapshot.");
        string? result = null;
        if (request.ResultPath is not null)
        {
            result = ResolveWithin(workspace, request.ResultPath, "result");
            WorkspacePathGuard.RejectLinks(workspace, result);
            if (!Path.GetExtension(result).Equals(".json", StringComparison.OrdinalIgnoreCase) ||
                result.Equals(snapshot, StringComparison.OrdinalIgnoreCase) ||
                result.Equals(output, StringComparison.OrdinalIgnoreCase) ||
                result.StartsWith(outputPrefix, StringComparison.OrdinalIgnoreCase) ||
                output.StartsWith(result + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                File.Exists(result) || Directory.Exists(result))
                throw new InvalidDataException("NX adapter result must be a new JSON file outside native outputs and distinct from the snapshot.");
        }
        return new NxAdapterPaths(workspace, root, snapshot, output, result);
    }

    private static string ResolveWithin(string workspace, string relative, string label)
    {
        var full = Path.GetFullPath(Path.Combine(workspace, NxRelativePath.Normalize(relative)));
        var prefix = workspace.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"NX adapter {label} path escapes the workspace.");
        return full;
    }
}

