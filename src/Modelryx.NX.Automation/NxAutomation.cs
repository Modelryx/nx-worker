using System.Text.Json;
using Modelryx.NX.Core;

namespace Modelryx.NX.Automation;

public sealed record NxDependencyAnalysis(
    string RootPath,
    IReadOnlyList<string> Files,
    IReadOnlyList<NxPackageReference> References,
    IReadOnlyList<NxMissingReference> MissingReferences,
    string DiscoveryMethod,
    bool DiscoveryComplete,
    IReadOnlyList<string> Warnings,
    string? DocumentType = null)
{
    public IReadOnlyDictionary<string, string>? DocumentTypes { get; init; }
}

/// <summary>
/// Native reference evidence is deliberately separate from occurrence metadata. A resolved source
/// document is packaged once, while every occurrence remains available to the extraction backend.
/// </summary>
public sealed record NxNativeReference(
    string ParentPath,
    string? ResolvedPath,
    string NativeReference,
    string? InstanceName = null);

public static class NxDependencyAnalysisBuilder
{
    public static NxDependencyAnalysis FromNativeReferences(string rootPath,
        IEnumerable<NxNativeReference> references, IReadOnlyList<string>? warnings = null,
        bool discoveryComplete = true)
    {
        if (references is null) throw new ArgumentNullException(nameof(references));
        var root = RequireNativeFile(rootPath, "root");
        var evidence = references.Select(reference => reference ?? throw new InvalidDataException("NX reference evidence cannot be null."))
            .ToArray();
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { root };
        foreach (var reference in evidence)
        {
            var parent = RequireNativeFile(reference.ParentPath, "reference parent");
            files.Add(parent);
            if (!string.IsNullOrWhiteSpace(reference.ResolvedPath) && File.Exists(Path.GetFullPath(reference.ResolvedPath)))
                files.Add(RequireNativeFile(reference.ResolvedPath, "resolved reference"));
        }
        var orderedFiles = files.Where(path => !path.Equals(root, StringComparison.OrdinalIgnoreCase))
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase).Prepend(root).ToArray();
        var layout = NxPackageLayout.Create(root, orderedFiles);
        var resolved = new List<NxPackageReference>();
        var missing = new List<NxMissingReference>();
        foreach (var reference in evidence)
        {
            var parent = RequireNativeFile(reference.ParentPath, "reference parent");
            var native = string.IsNullOrWhiteSpace(reference.NativeReference) ? reference.ResolvedPath : reference.NativeReference;
            if (string.IsNullOrWhiteSpace(native))
                throw new InvalidDataException("NX reference evidence must retain a native reference name.");
            if (string.IsNullOrWhiteSpace(reference.ResolvedPath) || !File.Exists(Path.GetFullPath(reference.ResolvedPath)))
                missing.Add(new NxMissingReference(native, layout.LogicalPathFor(parent)));
            else
                resolved.Add(new NxPackageReference(layout.LogicalPathFor(parent),
                    layout.LogicalPathFor(RequireNativeFile(reference.ResolvedPath, "resolved reference")), reference.InstanceName));
        }
        return new NxDependencyAnalysis(root, orderedFiles, resolved, missing, "nxopen", discoveryComplete, warnings ?? []);
    }

    private static string RequireNativeFile(string path, string role)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new InvalidDataException($"NX {role} path is required.");
        var full = Path.GetFullPath(path);
        if (!File.Exists(full)) throw new InvalidDataException($"NX {role} is unreadable: {full}.");
        if (!Path.GetExtension(full).Equals(".prt", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"NX {role} must use the .prt extension.");
        if (new FileInfo(full).Length == 0) throw new InvalidDataException($"NX {role} cannot be empty.");
        return full;
    }
}

public interface INxDependencyAnalyzer
{
    Task<NxDependencyAnalysis> AnalyzeAsync(string rootPath, IReadOnlyList<string> declaredDependencies,
        CancellationToken cancellationToken = default);
}

public sealed class ExplicitDependencyAnalyzer : INxDependencyAnalyzer
{
    public Task<NxDependencyAnalysis> AnalyzeAsync(string rootPath, IReadOnlyList<string> declaredDependencies,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var root = Path.GetFullPath(rootPath);
        var files = new List<string> { root };
        foreach (var dependency in declaredDependencies)
        {
            cancellationToken.ThrowIfCancellationRequested();
            files.Add(Path.GetFullPath(dependency));
        }
        return Task.FromResult(new NxDependencyAnalysis(root, files, [], [], "explicit", false,
            ["Dependencies were supplied explicitly; NXOpen reference discovery has not been performed."]));
    }
}

public sealed class NxPreprocessingService(INxDependencyAnalyzer analyzer)
{
    public async Task<PackageBuildResult> CreatePackageAsync(string rootPath, string outputPath,
        IReadOnlyList<string> declaredDependencies, int maxFiles, long maxBytes,
        CancellationToken cancellationToken = default)
    {
        var analysis = await analyzer.AnalyzeAsync(rootPath, declaredDependencies, cancellationToken);
        return CreatePackage(rootPath, outputPath, analysis, maxFiles, maxBytes, cancellationToken);
    }

    public static PackageBuildResult CreatePackage(string rootPath, string outputPath, NxDependencyAnalysis analysis,
        int maxFiles, long maxBytes, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (analysis is null || string.IsNullOrWhiteSpace(analysis.RootPath) || analysis.Files is null ||
            analysis.References is null || analysis.MissingReferences is null || analysis.Warnings is null ||
            string.IsNullOrWhiteSpace(analysis.DiscoveryMethod) || analysis.Files.Any(string.IsNullOrWhiteSpace))
            throw new InvalidDataException("NX dependency analyzer returned incomplete evidence.");
        if (analysis.Files.Count > maxFiles)
            throw new InvalidDataException($"NX package exceeds the {maxFiles}-file limit.");
        if (!Path.GetFullPath(rootPath).Equals(Path.GetFullPath(analysis.RootPath), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("NX dependency analysis cannot change the requested root.");
        if (analysis.Files.Count == 0 || !Path.GetFullPath(analysis.Files[0]).Equals(
                Path.GetFullPath(analysis.RootPath), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("NX dependency analysis must place the declared root first.");
        return PackageBuilder.CreateExplicit(analysis.RootPath, outputPath, analysis.Files.Skip(1),
            maxFiles, maxBytes, analysis.DiscoveryMethod, analysis.DiscoveryComplete,
            analysis.References, analysis.MissingReferences, analysis.Warnings, cancellationToken, analysis.DocumentTypes);
    }
}

public sealed record NxBackendProbe(
    string Status,
    bool AssembliesAvailable,
    string LicenseStatus,
    bool NativeProcessingAvailable,
    string Detail,
    string? NxVersion = null);

public interface INxExtractionBackend
{
    NxBackendProbe Probe();
    Task<NxSnapshot> ExtractSnapshotAsync(NxAdapterRequest request, NxAdapterPaths paths,
        CancellationToken cancellationToken = default);
    Task<IReadOnlyList<NxAdapterOutput>> ExportAsync(NxAdapterRequest request, NxAdapterPaths paths,
        NxSnapshot snapshot, CancellationToken cancellationToken = default);
}

public sealed class NxExportException(string code, string message, Exception? innerException = null)
    : Exception(message, innerException)
{
    public string Code { get; } = code;
}

public static class NxEvidenceCapture
{
    public static T Optional<T>(string scope, Func<T> capture, T fallback, ICollection<string> warnings)
    {
        try { return capture(); }
        catch (OperationCanceledException) { throw; }
        catch (Exception error)
        {
            warnings.Add($"{scope} extraction was unavailable: {error.Message}");
            return fallback;
        }
    }
}

public static class NxLengthConverter
{
    public static double ToMillimeters(double value, string sourceUnits)
    {
        var converted = sourceUnits switch
        {
            "millimeter" => value,
            "inch" => value * 25.4,
            _ => throw new InvalidDataException($"Unsupported NX length unit: {sourceUnits}.")
        };
        if (!double.IsFinite(value) || !double.IsFinite(converted))
            throw new InvalidDataException("NX length evidence must remain finite after conversion.");
        return converted;
    }

    public static Point3 PointToMillimeters(double x, double y, double z, string sourceUnits) =>
        new(ToMillimeters(x, sourceUnits), ToMillimeters(y, sourceUnits), ToMillimeters(z, sourceUnits));

    public static Bounds3 BoundsToMillimeters(IReadOnlyList<double> values, string sourceUnits)
    {
        if (values.Count != 6 || values.Any(value => !double.IsFinite(value)))
            throw new InvalidDataException("NX bounding-box evidence must contain six finite coordinates.");
        var bounds = new Bounds3(
            PointToMillimeters(values[0], values[1], values[2], sourceUnits),
            PointToMillimeters(values[3], values[4], values[5], sourceUnits));
        if (bounds.Min.XMm > bounds.Max.XMm || bounds.Min.YMm > bounds.Max.YMm || bounds.Min.ZMm > bounds.Max.ZMm)
            throw new InvalidDataException("NX bounding-box minimum exceeds its maximum.");
        return bounds;
    }

    public static Bounds3 Enclose(IEnumerable<Bounds3> source)
    {
        var bounds = source.ToArray();
        if (bounds.Length == 0) throw new InvalidDataException("At least one NX body bound is required.");
        foreach (var item in bounds)
        {
            if (item is null || item.Min is null || item.Max is null ||
                new[] { item.Min.XMm, item.Min.YMm, item.Min.ZMm, item.Max.XMm, item.Max.YMm, item.Max.ZMm }
                    .Any(value => !double.IsFinite(value)) ||
                item.Min.XMm > item.Max.XMm || item.Min.YMm > item.Max.YMm || item.Min.ZMm > item.Max.ZMm)
                throw new InvalidDataException("NX body bounds must be finite and ordered.");
        }
        var enclosure = new Bounds3(
            new Point3(bounds.Min(item => item.Min.XMm), bounds.Min(item => item.Min.YMm), bounds.Min(item => item.Min.ZMm)),
            new Point3(bounds.Max(item => item.Max.XMm), bounds.Max(item => item.Max.YMm), bounds.Max(item => item.Max.ZMm)));
        if (!double.IsFinite(enclosure.Size.XMm) || !double.IsFinite(enclosure.Size.YMm) || !double.IsFinite(enclosure.Size.ZMm))
            throw new InvalidDataException("NX enclosing bounds have non-finite extents.");
        return enclosure;
    }
}

public static class NxTransformConverter
{
    // NX Matrix3x3 stores the component axes in rows; affine matrices used by the
    // preview multiply column vectors, so those axes must become columns.
    public static IReadOnlyList<double> FromNxOrientation(IReadOnlyList<double> axes,
        IReadOnlyList<double> translation, string sourceUnits)
    {
        if (axes.Count != 9)
            throw new InvalidDataException("NX orientation must contain nine axis coordinates.");
        return FromRotationTranslation(
            [axes[0], axes[3], axes[6], axes[1], axes[4], axes[7], axes[2], axes[5], axes[8]],
            translation, sourceUnits);
    }

    public static IReadOnlyList<double> FromRotationTranslation(IReadOnlyList<double> rotationRowMajor,
        IReadOnlyList<double> translation, string sourceUnits)
    {
        if (rotationRowMajor.Count != 9 || translation.Count != 3 ||
            rotationRowMajor.Any(value => !double.IsFinite(value)) ||
            translation.Any(value => !double.IsFinite(value)))
            throw new InvalidDataException("NX transform evidence must contain a finite 3x3 rotation and 3-value translation.");
        var point = NxLengthConverter.PointToMillimeters(translation[0], translation[1], translation[2], sourceUnits);
        return
        [
            rotationRowMajor[0], rotationRowMajor[1], rotationRowMajor[2], point.XMm,
            rotationRowMajor[3], rotationRowMajor[4], rotationRowMajor[5], point.YMm,
            rotationRowMajor[6], rotationRowMajor[7], rotationRowMajor[8], point.ZMm,
            0, 0, 0, 1
        ];
    }

    public static IReadOnlyList<double> Compose(IReadOnlyList<double> parent, IReadOnlyList<double> local)
    {
        Validate(parent, "parent");
        Validate(local, "local");
        var result = new double[16];
        for (var row = 0; row < 4; row++)
        for (var column = 0; column < 4; column++)
            for (var index = 0; index < 4; index++)
                result[row * 4 + column] += parent[row * 4 + index] * local[index * 4 + column];
        if (result.Any(value => !double.IsFinite(value)))
            throw new InvalidDataException("Composed NX transform is not finite.");
        return result;
    }

    private static void Validate(IReadOnlyList<double> matrix, string label)
    {
        if (matrix.Count != 16 || matrix.Any(value => !double.IsFinite(value)))
            throw new InvalidDataException($"NX {label} transform must contain 16 finite values.");
        if (matrix[12] != 0 || matrix[13] != 0 || matrix[14] != 0 || matrix[15] != 1)
            throw new InvalidDataException($"NX {label} transform must use a homogeneous affine last row.");
    }
}

public static class NxPhysicalNormalizer
{
    public static NxPhysical FromMetric(double volumeMm3, double areaMm2, double massKg,
        Point3 centerOfMass, Bounds3? bounds)
    {
        RequireNonNegativeFinite(volumeMm3, nameof(volumeMm3));
        RequireNonNegativeFinite(areaMm2, nameof(areaMm2));
        RequireNonNegativeFinite(massKg, nameof(massKg));
        if (centerOfMass is null || !double.IsFinite(centerOfMass.XMm) || !double.IsFinite(centerOfMass.YMm) || !double.IsFinite(centerOfMass.ZMm))
            throw new InvalidDataException("NX center-of-mass coordinates must be finite.");
        double? density = volumeMm3 > 0 ? massKg / volumeMm3 * 1_000_000_000d : null;
        if (density is not null) RequireNonNegativeFinite(density.Value, "density");
        return new NxPhysical(volumeMm3, areaMm2, massKg, density, null, bounds, centerOfMass);
    }

    public static NxPhysical Aggregate(IReadOnlyList<NxPhysical> measuredBodies, int expectedSolidBodies,
        Bounds3? bounds)
    {
        if (expectedSolidBodies < 0) throw new ArgumentOutOfRangeException(nameof(expectedSolidBodies));
        if (measuredBodies.Count > expectedSolidBodies)
            throw new InvalidDataException("NX measurements cannot exceed the expected solid-body count.");
        foreach (var item in measuredBodies)
        {
            if (item is null) throw new InvalidDataException("NX body measurement cannot be null.");
            if (item.VolumeMm3 is { } volumeValue) RequireNonNegativeFinite(volumeValue, "volume");
            if (item.SurfaceAreaMm2 is { } areaValue) RequireNonNegativeFinite(areaValue, "area");
            if (item.MassKg is { } massValue) RequireNonNegativeFinite(massValue, "mass");
            if (item.CenterOfMass is { } point &&
                (!double.IsFinite(point.XMm) || !double.IsFinite(point.YMm) || !double.IsFinite(point.ZMm)))
                throw new InvalidDataException("NX center-of-mass coordinates must be finite.");
        }
        if (expectedSolidBodies == 0 || measuredBodies.Count != expectedSolidBodies || measuredBodies.Any(item =>
                item.VolumeMm3 is null || item.SurfaceAreaMm2 is null || item.MassKg is null))
            return new NxPhysical(null, null, null, null, null, bounds);

        var volume = measuredBodies.Sum(item => item.VolumeMm3!.Value);
        var area = measuredBodies.Sum(item => item.SurfaceAreaMm2!.Value);
        var mass = measuredBodies.Sum(item => item.MassKg!.Value);
        RequireNonNegativeFinite(volume, "aggregate volume");
        RequireNonNegativeFinite(area, "aggregate area");
        RequireNonNegativeFinite(mass, "aggregate mass");
        Point3? center = null;
        if (mass > 0 && measuredBodies.All(item => item.CenterOfMass is not null))
            center = new Point3(
                measuredBodies.Sum(item => item.CenterOfMass!.XMm * item.MassKg!.Value) / mass,
                measuredBodies.Sum(item => item.CenterOfMass!.YMm * item.MassKg!.Value) / mass,
                measuredBodies.Sum(item => item.CenterOfMass!.ZMm * item.MassKg!.Value) / mass);
        double? density = volume > 0 ? mass / volume * 1_000_000_000d : null;
        if (density is not null) RequireNonNegativeFinite(density.Value, "aggregate density");
        if (center is not null && (!double.IsFinite(center.XMm) || !double.IsFinite(center.YMm) || !double.IsFinite(center.ZMm)))
            throw new InvalidDataException("NX aggregate center of mass must be finite.");
        return new NxPhysical(volume, area, mass, density, null, bounds, center);
    }

    private static void RequireNonNegativeFinite(double value, string name)
    {
        if (!double.IsFinite(value) || value < 0)
            throw new InvalidDataException($"NX {name} must be finite and non-negative.");
    }
}

public sealed record NxMaterialResolution(string? Material, bool Complete, bool Conflict);

public static class NxMaterialResolver
{
    public static NxMaterialResolution Resolve(IReadOnlyList<string?> assignments, int expectedBodies)
    {
        if (expectedBodies < 0) throw new ArgumentOutOfRangeException(nameof(expectedBodies));
        if (assignments.Count > expectedBodies)
            throw new InvalidDataException("NX material assignments cannot exceed the expected body count.");
        var normalized = assignments
            .Select(value => string.IsNullOrWhiteSpace(value) ? null : value.Trim())
            .ToArray();
        var distinct = normalized.Where(value => value is not null)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var conflict = distinct.Length > 1;
        var complete = expectedBodies > 0 && normalized.Length == expectedBodies &&
            normalized.All(value => value is not null) && !conflict;
        return new NxMaterialResolution(complete ? distinct[0] : null, complete, conflict);
    }
}

public sealed class NxExtractionService(INxExtractionBackend backend, string adapterVersion)
{
    private static readonly JsonSerializerOptions SnapshotJson = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true
    };

    public NxBackendProbe Probe() => backend.Probe();

    public async Task<NxAdapterResult> ExecuteAsync(NxAdapterRequest request,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var paths = AdapterRequestValidator.Validate(request);
        var probe = backend.Probe();
        cancellationToken.ThrowIfCancellationRequested();
        if (!probe.NativeProcessingAvailable)
            return Failure(request, probe.AssembliesAvailable ? "NX_ADAPTER_NOT_IMPLEMENTED" : "NX_NOT_INSTALLED",
                probe.Detail, false, "initializing", probe.NxVersion);
        try
        {
            var snapshot = await backend.ExtractSnapshotAsync(request, paths, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            NxSnapshotIdentity.ValidateSourceFilename(snapshot, paths.Root);
            Directory.CreateDirectory(Path.GetDirectoryName(paths.Snapshot)!);
            await File.WriteAllTextAsync(paths.Snapshot,
                JsonSerializer.Serialize(snapshot, SnapshotJson), cancellationToken);
            // Raw evidence is deliberately durable before normalization or any optional translator.
            _ = new MetadataNormalizer().Normalize(snapshot);
            var outputs = new List<NxAdapterOutput>
            {
                new("native-snapshot", request.SnapshotPath.Replace('\\', '/'), "application/json",
                    new Dictionary<string, string>
                    {
                        ["source_role"] = "authoritative-native-evidence",
                        ["generator"] = "modelryx-nx-extraction-service"
                    })
            };
            var warnings = (snapshot.Warnings ?? []).ToList();
            NxAdapterError? firstExportError = null;
            foreach (var role in request.RequestedOutputs.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (role.Equals("native-snapshot", StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    var exported = await backend.ExportAsync(request with { RequestedOutputs = [role] },
                        paths, snapshot, cancellationToken);
                    cancellationToken.ThrowIfCancellationRequested();
                    if (exported is null || exported.Count != 1 || exported[0] is null ||
                        !string.Equals(exported[0].Role, role, StringComparison.OrdinalIgnoreCase))
                        throw new NxExportException("NX_EXPORT_INVALID_RESULT",
                            $"Exporter must return exactly one output for '{role}'.");
                    ValidateExportPath(exported[0], paths);
                    ValidateExportMetadata(exported[0], role);
                    outputs.Add(exported[0]);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception exportError)
                {
                    var code = exportError is NxExportException known ? known.Code : "NX_EXPORT_FAILED";
                    warnings.Add($"{role}: {code}: {exportError.Message}");
                    firstExportError ??= new NxAdapterError(code, exportError.Message,
                        exportError is IOException or TimeoutException, "optional_export");
                }
            }
            cancellationToken.ThrowIfCancellationRequested();
            return new NxAdapterResult("1.0", request.JobId,
                firstExportError is null ? NxAdapterStatus.Succeeded : NxAdapterStatus.Partial,
                snapshot.SystemVersion ?? probe.NxVersion, adapterVersion, outputs, warnings, firstExportError);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception error)
        {
            if (string.Equals(Environment.GetEnvironmentVariable("MODELRYX_NX_TRACE_ERRORS"), "true",
                    StringComparison.OrdinalIgnoreCase)) Console.Error.WriteLine(error);
            return Failure(request, "NX_EXTRACTION_FAILED", error.Message,
                error is IOException or TimeoutException, "native_extraction", probe.NxVersion);
        }
    }

    private NxAdapterResult Failure(NxAdapterRequest request, string code, string message,
        bool retryable, string stage, string? nxVersion) => new("1.0", request.JobId,
        NxAdapterStatus.Failed, nxVersion, adapterVersion, [], [],
        new NxAdapterError(code, message, retryable, stage));

    private static void ValidateExportPath(NxAdapterOutput output, NxAdapterPaths paths)
    {
        string full;
        try { full = Path.GetFullPath(Path.Combine(paths.Workspace, NxRelativePath.Normalize(output.RelativePath))); }
        catch (InvalidDataException error) { throw new NxExportException("NX_EXPORT_INVALID_RESULT", error.Message, error); }
        var prefix = paths.OutputDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new NxExportException("NX_EXPORT_INVALID_RESULT", "Export must be inside the designated output directory.");
        try { WorkspacePathGuard.RejectLinks(paths.Workspace, full); }
        catch (InvalidDataException error) { throw new NxExportException("NX_EXPORT_INVALID_RESULT", error.Message, error); }
        if (!File.Exists(full) || new FileInfo(full).Length == 0)
            throw new NxExportException("NX_EXPORT_INVALID_RESULT", "Export file is missing or empty.");
    }

    private static void ValidateExportMetadata(NxAdapterOutput output, string role)
    {
        var mediaType = role.ToLowerInvariant() switch
        {
            "step" => "model/step", "parasolid" => "application/x-parasolid",
            "glb" => "model/gltf-binary", "drawing-pdf" => "application/pdf",
            "component-bundle" or "drawing-representations" or "presentation-representations" => "application/zip", _ => null
        };
        if (!string.Equals(output.MediaType, mediaType, StringComparison.OrdinalIgnoreCase))
            throw new NxExportException("NX_EXPORT_INVALID_RESULT", $"Export '{role}' has an invalid media type.");
        try { NxDerivedArtifactValidator.ValidateDerivedProvenance(role, output.Provenance); }
        catch (InvalidDataException error) { throw new NxExportException("NX_EXPORT_INVALID_RESULT", error.Message, error); }
        try { NxDerivedArtifactValidator.ValidateExtension(role, output.RelativePath); }
        catch (InvalidDataException error) { throw new NxExportException("NX_EXPORT_INVALID_RESULT", error.Message, error); }
    }
}

public sealed class UnavailableNxExtractionBackend(NxBackendProbe probe) : INxExtractionBackend
{
    public NxBackendProbe Probe() => probe;
    public Task<NxSnapshot> ExtractSnapshotAsync(NxAdapterRequest request, NxAdapterPaths paths,
        CancellationToken cancellationToken = default) => throw new NotSupportedException(probe.Detail);
    public Task<IReadOnlyList<NxAdapterOutput>> ExportAsync(NxAdapterRequest request, NxAdapterPaths paths,
        NxSnapshot snapshot, CancellationToken cancellationToken = default) => throw new NotSupportedException(probe.Detail);
}


