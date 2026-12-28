#if MODELRYX_NXOPEN
using Modelryx.NX.Automation;
using Modelryx.NX.Core;

namespace Modelryx.NX.Adapter;

internal sealed partial class NxOpenSimplePartBackend
{
    public Task<IReadOnlyList<NxAdapterOutput>> ExportAsync(NxAdapterRequest request, NxAdapterPaths paths,
        NxSnapshot snapshot, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (request.RequestedOutputs.SequenceEqual(["drawing-pdf"], StringComparer.OrdinalIgnoreCase))
        {
            var pdf = ExportDrawingPdf(paths, cancellationToken);
            return Task.FromResult<IReadOnlyList<NxAdapterOutput>>
            ([new("drawing-pdf", Path.GetRelativePath(paths.Workspace, pdf).Replace('\\', '/'), "application/pdf",
                new Dictionary<string, string> { ["source_role"] = "authoritative-native",
                    ["generator"] = "siemens-nxopen-print-pdf" })]);
        }
        if (request.RequestedOutputs.Count == 1 && request.RequestedOutputs[0] is "drawing-representations" or "presentation-representations")
        {
            var role = request.RequestedOutputs[0];
            var file = role == "drawing-representations" ? ExportRelatedDrawings(paths, cancellationToken) : ExportSavedViews(request, paths, cancellationToken);
            return Task.FromResult<IReadOnlyList<NxAdapterOutput>>([new(role,
                Path.GetRelativePath(paths.Workspace, file).Replace('\\', '/'), "application/zip",
                new Dictionary<string, string> { ["source_role"] = "authoritative-native", ["generator"] = "siemens-nxopen-representations" })]);
        }
        if (request.RequestedOutputs.SequenceEqual(["component-bundle"], StringComparer.OrdinalIgnoreCase))
        {
            var bundle = ExportComponentBundle(snapshot, paths, cancellationToken);
            return Task.FromResult<IReadOnlyList<NxAdapterOutput>>
            ([new("component-bundle", Path.GetRelativePath(paths.Workspace, bundle).Replace('\\', '/'), "application/zip",
                new Dictionary<string, string>
                {
                    ["source_role"] = "authoritative-native",
                    ["generator"] = "siemens-nxopen-component-step",
                    ["transform_space"] = "world",
                    ["transform_units"] = "millimeter"
                })]);
        }
        var unsupported = request.RequestedOutputs.Where(role =>
            !role.Equals("native-snapshot", StringComparison.OrdinalIgnoreCase) &&
            !role.Equals("step", StringComparison.OrdinalIgnoreCase) &&
            !role.Equals("glb", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (unsupported.Length > 0)
            throw new NxExportException("NX_EXPORT_UNAVAILABLE",
                $"The initial native backend cannot export: {string.Join(", ", unsupported)}.");
        if (request.RequestedOutputs.Contains("glb", StringComparer.OrdinalIgnoreCase))
        {
            var glb = ExportGlb(paths, cancellationToken, request.ReferenceSet);
            var referenceGeometry = snapshot.Bodies is { Count: 0 } && string.Equals(
                Environment.GetEnvironmentVariable("MODELRYX_NX_REFERENCE_GEOMETRY_ENABLED"), "true", StringComparison.OrdinalIgnoreCase);
            return Task.FromResult<IReadOnlyList<NxAdapterOutput>>
            ([new NxAdapterOutput("glb", Path.GetRelativePath(paths.Workspace, glb).Replace('\\', '/'),
                "model/gltf-binary", new Dictionary<string, string>
                {
                    ["source_role"] = "authoritative-native",
                    ["generator"] = referenceGeometry ? "modelryx-nx-reference-geometry" : "siemens-nxopen-extended-reality",
                    ["format"] = "glb",
                    ["license_feature"] = referenceGeometry ? "native-session" : "nx_xr"
                })]);
        }
        if (!request.RequestedOutputs.Contains("step", StringComparer.OrdinalIgnoreCase))
            return Task.FromResult<IReadOnlyList<NxAdapterOutput>>([]);

        var step = ExportStep(paths, cancellationToken, request.ReferenceSet,
            exportAssembly: snapshot.DocumentType == "assembly", arrangement: request.Arrangement);
        return Task.FromResult<IReadOnlyList<NxAdapterOutput>>
        ([new NxAdapterOutput("step", Path.GetRelativePath(paths.Workspace, step).Replace('\\', '/'),
            "model/step", new Dictionary<string, string>
            {
                ["source_role"] = "authoritative-native",
                ["generator"] = "siemens-nxopen-step-creator",
                ["schema"] = "AP242",
                ["geometry"] = "precise",
                ["external_references"] = "disabled"
            })]);
    }
}
#endif
