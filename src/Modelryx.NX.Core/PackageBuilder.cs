using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace Modelryx.NX.Core;

public sealed record NxPackageFile(string LogicalPath, string Role, string Sha256, long Size)
{
    public string? DocumentType { get; init; }
}
public sealed record NxPackageReference(string ParentLogicalPath, string ChildLogicalPath, string? InstanceName = null);
public sealed record NxMissingReference(string Reference, string ReferencedBy);
public sealed record NxPackageManifest(
    string Schema, string SchemaVersion, string CadSystem, string RootLogicalPath,
    string DependencyDiscovery, bool DependencyDiscoveryComplete,
    IReadOnlyList<NxPackageFile> Files, IReadOnlyList<NxPackageReference> References,
    IReadOnlyList<NxMissingReference> MissingReferences, IReadOnlyList<string> Warnings);
public sealed record PackageBuildResult(string PackagePath, NxPackageManifest Manifest);

public static class PackageBuilder
{
    public const string ManifestPath = "modelryx-nx-package.json";
    public const int MaxManifestBytes = 4 * 1024 * 1024;
    private static readonly DateTimeOffset PortableTimestamp = new(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static PackageBuildResult CreateExplicit(string rootPath, string outputPath,
        IEnumerable<string> dependencyPaths, int maxFiles = 500, long maxBytes = 2L * 1024 * 1024 * 1024,
        string dependencyDiscovery = "explicit", bool dependencyDiscoveryComplete = false,
        IReadOnlyList<NxPackageReference>? references = null,
        IReadOnlyList<NxMissingReference>? missingReferences = null,
        IReadOnlyList<string>? warnings = null,
        CancellationToken cancellationToken = default, IReadOnlyDictionary<string, string>? documentTypes = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (maxFiles < 1) throw new ArgumentOutOfRangeException(nameof(maxFiles));
        if (maxBytes < 1) throw new ArgumentOutOfRangeException(nameof(maxBytes));
        var root = ValidateSource(rootPath, "root");
        var sourceList = new List<string> { root };
        foreach (var dependency in dependencyPaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (sourceList.Count >= maxFiles) throw new InvalidDataException($"NX package exceeds the {maxFiles}-file limit.");
            sourceList.Add(ValidateSource(dependency, "dependency"));
        }
        var sources = sourceList.ToArray();
        var output = Path.GetFullPath(outputPath);
        if (sources.Contains(output, StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException("NX package output cannot overwrite a source file.");
        if (sources.Length > maxFiles) throw new InvalidDataException($"NX package exceeds the {maxFiles}-file limit.");
        if (sources.Distinct(StringComparer.OrdinalIgnoreCase).Count() != sources.Length)
            throw new InvalidDataException("The root and dependency list contains a duplicate file.");
        var total = sources.Aggregate(0L, (value, path) => checked(value + new FileInfo(path).Length));
        if (total > maxBytes) throw new InvalidDataException($"NX package exceeds the {maxBytes}-byte source limit.");

        var logicalBySource = NxPackageLayout.Create(root, sources).LogicalPaths;

        var packagedPaths = logicalBySource.Values.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(dependencyDiscovery))
            throw new InvalidDataException("NX dependency discovery method is required.");
        if (dependencyDiscovery.Equals("explicit", StringComparison.OrdinalIgnoreCase) && dependencyDiscoveryComplete)
            throw new InvalidDataException("Explicit dependency lists cannot establish complete native discovery.");
        if (warnings is not null && warnings.Any(string.IsNullOrWhiteSpace))
            throw new InvalidDataException("NX package warnings cannot be blank.");
        var normalizedReferences = new List<NxPackageReference>();
        foreach (var reference in references ?? [])
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (reference is null || string.IsNullOrWhiteSpace(reference.ParentLogicalPath) || string.IsNullOrWhiteSpace(reference.ChildLogicalPath))
                throw new InvalidDataException("NX resolved reference must connect packaged logical paths.");
            var parent = NxRelativePath.Normalize(reference.ParentLogicalPath).Replace('\\', '/');
            var child = NxRelativePath.Normalize(reference.ChildLogicalPath).Replace('\\', '/');
            if (!packagedPaths.Contains(parent) || !packagedPaths.Contains(child))
                throw new InvalidDataException("NX resolved reference must connect packaged logical paths.");
            normalizedReferences.Add(reference with { ParentLogicalPath = parent, ChildLogicalPath = child });
        }
        var normalizedMissing = new List<NxMissingReference>();
        foreach (var missing in missingReferences ?? [])
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (missing is null || string.IsNullOrWhiteSpace(missing.Reference) || string.IsNullOrWhiteSpace(missing.ReferencedBy))
                throw new InvalidDataException("NX missing reference must identify its packaged referring file.");
            var referring = NxRelativePath.Normalize(missing.ReferencedBy).Replace('\\', '/');
            if (!packagedPaths.Contains(referring))
                throw new InvalidDataException("NX missing reference must identify its packaged referring file.");
            normalizedMissing.Add(missing with { ReferencedBy = referring });
        }
        NxPackageManifest manifest;
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        var temporary = output + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var archive = ZipFile.Open(temporary, ZipArchiveMode.Create))
            {
                var files = new List<NxPackageFile>();
                long actualTotal = 0;
                var buffer = new byte[81920];
                foreach (var source in sources)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var entry = archive.CreateEntry(logicalBySource[source], CompressionLevel.Optimal);
                    entry.LastWriteTime = PortableTimestamp;
                    using var input = File.OpenRead(source);
                    using var outputStream = entry.Open();
                    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    long size = 0;
                    int count;
                    while ((count = input.Read(buffer, 0, buffer.Length)) != 0)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        size = checked(size + count);
                        actualTotal = checked(actualTotal + count);
                        if (actualTotal > maxBytes)
                            throw new InvalidDataException($"NX package exceeds the {maxBytes}-byte source limit.");
                        hash.AppendData(buffer, 0, count);
                        outputStream.Write(buffer, 0, count);
                    }
                    if (size == 0) throw new InvalidDataException("NX package source became empty while being archived.");
                    files.Add(new NxPackageFile(logicalBySource[source],
                        source.Equals(root, StringComparison.OrdinalIgnoreCase) ? "root" : "supporting",
                        Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant(), size)
                    {
                        DocumentType = documentTypes is not null && documentTypes.TryGetValue(source, out var documentType) ? documentType : null
                    });
                }
                manifest = new NxPackageManifest("modelryx.nx-package", "1.0", "siemens_nx",
                    logicalBySource[root], dependencyDiscovery, dependencyDiscoveryComplete, files,
                    normalizedReferences, normalizedMissing, warnings ??
                    (dependencyDiscovery.Equals("explicit", StringComparison.OrdinalIgnoreCase)
                        ? ["Dependencies were supplied explicitly; NXOpen reference discovery has not been performed."] : []));
                var manifestEntry = archive.CreateEntry(ManifestPath, CompressionLevel.Optimal);
                manifestEntry.LastWriteTime = PortableTimestamp;
                var manifestJson = JsonSerializer.Serialize(manifest, JsonOptions);
                if (System.Text.Encoding.UTF8.GetByteCount(manifestJson) > MaxManifestBytes)
                    throw new InvalidDataException("NX package manifest exceeds its size limit.");
                using var writer = new StreamWriter(manifestEntry.Open());
                writer.Write(manifestJson);
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, output, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
        return new PackageBuildResult(output, manifest);
    }

    public static NxPackageManifest ReadManifest(string packagePath)
    {
        using var archive = ZipFile.OpenRead(packagePath);
        var entries = archive.Entries.Where(item => item.FullName.Equals(ManifestPath, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (entries.Length != 1) throw new InvalidDataException("NX package must contain exactly one package manifest.");
        if (entries[0].Length > MaxManifestBytes) throw new InvalidDataException("NX package manifest exceeds its size limit.");
        using var stream = entries[0].Open();
        NxPackageManifest manifest;
        try { manifest = JsonSerializer.Deserialize<NxPackageManifest>(stream, JsonOptions) ?? throw new InvalidDataException("NX package manifest is empty."); }
        catch (JsonException error) { throw new InvalidDataException("NX package manifest is invalid JSON.", error); }
        if (manifest.Schema != "modelryx.nx-package" || manifest.SchemaVersion != "1.0" || manifest.CadSystem != "siemens_nx")
            throw new InvalidDataException("NX package manifest contract is unsupported.");
        return manifest;
    }

    private static string ValidateSource(string path, string role)
    {
        var full = Path.GetFullPath(path);
        if (!File.Exists(full)) throw new FileNotFoundException($"NX {role} file was not found.", full);
        if (!Path.GetExtension(full).Equals(".prt", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException($"NX {role} must use the .prt extension.");
        if (new FileInfo(full).Length == 0) throw new InvalidDataException($"NX {role} file cannot be empty.");
        return full;
    }

}


