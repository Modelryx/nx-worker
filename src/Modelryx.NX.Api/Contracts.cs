using System.Text.Json.Serialization;

namespace Modelryx.NX.Api;

public sealed record SourceContract(string SnapshotId, string Sha256, long Size, string RootPath);
public sealed record ConfigurationContract(string? Name, string? ReferenceSet = null);
public sealed record CadJobRequest(string ContractVersion, Guid JobId, int Attempt, string CadSystem,
    string DocumentKind, SourceContract Source, ConfigurationContract? Configuration,
    IReadOnlyList<string> RequiredOutputs, IReadOnlyList<string>? PreferredOutputs, DateTimeOffset ExpiresAt);

[JsonConverter(typeof(JsonStringEnumConverter<JobState>))]
public enum JobState { Queued, Reconstructing, Extracting, Validating, ReadyToPublish, Partial, Failed, Cancelled, Expired }
public sealed record JobError(string Code, string Message, bool Retryable, string Stage);
public sealed record OutputManifest(string Role, string MediaType, string Sha256, long Size, string DownloadUrl,
    IReadOnlyDictionary<string, string>? Provenance = null);
public sealed record CadJobResult(string ContractVersion, Guid JobId, int Attempt, string Status,
    string CadSystem, string? CadVersion, string AdapterVersion, string SourceSha256,
    ConfigurationContract? Configuration, IReadOnlyList<OutputManifest> Outputs,
    IReadOnlyList<string> Warnings, object Diagnostics);
public sealed record JobRecord(Guid Id, CadJobRequest Request, JobState State, DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt, int Progress = 0, string Stage = "queued", JobError? Error = null,
    bool CancellationRequested = false, int ProcessingAttempts = 0, CadJobResult? Result = null, bool SourceIsPackage = false);

