#if MODELRYX_NXOPEN
using NXOpen;
using Modelryx.NX.Automation;
using Modelryx.NX.Core;

namespace Modelryx.NX.Adapter;

/// <summary>
/// Native NX backend for extracting part, assembly, and drawing evidence
/// and exporting artifacts within the job workspace.
/// </summary>
internal sealed partial class NxOpenSimplePartBackend(NxBackendProbe configuredProbe) : INxExtractionBackend
{
    public NxBackendProbe Probe() => configuredProbe;

    public Task<NxSnapshot> ExtractSnapshotAsync(NxAdapterRequest request, NxAdapterPaths paths,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Session? session = null;
        BasePart? openedPart = null;
        PartLoadStatus? loadStatus = null;
        LoadOptions.LoadComponents? previousComponentsToLoad = null;
        try
        {
            session = Session.GetSession();
            using var packageLoad = new NxPackageLoadScope(session, paths.Workspace);
            previousComponentsToLoad = session.Parts.LoadOptions.ComponentsToLoad;
            session.Parts.LoadOptions.ComponentsToLoad = LoadOptions.LoadComponents.All;
            openedPart = session.Parts.OpenBaseDisplay(paths.Root, out loadStatus);
            if (openedPart is null) throw new InvalidOperationException("NX did not return an opened part.");
            ValidateLoadedParts(session, paths.Workspace);

            var warnings = new List<string>();
            for (var index = 0; index < loadStatus.NumberUnloadedParts; index++)
                warnings.Add($"NX could not load '{loadStatus.GetPartName(index)}': {loadStatus.GetStatusDescription(index)}");
            if (!string.Equals(Environment.GetEnvironmentVariable("MODELRYX_NX_PRODUCTION_QUALIFIED"), "true", StringComparison.OrdinalIgnoreCase))
                warnings.Add("Native extraction is development-qualified only; production readiness remains disabled.");
            var nxVersion = NxEvidenceCapture.Optional<string?>("NX release", () => session.ReleaseNumber,
                configuredProbe.NxVersion, warnings);
            var nxOpenVersion = NxEvidenceCapture.Optional<string?>("NXOpen assembly version",
                () => typeof(Session).Assembly.GetName().Version?.ToString(), null, warnings);
            var license = NxEvidenceCapture.Optional("NX license state", () => NxOpenLicenseProbe.CaptureLicenseEvidence(session),
                new NxLicenseEvidence("LICENSE_STATE_UNAVAILABLE", [], []), warnings);
            if (license.Status == "REQUIRED_FEATURES_MISSING")
                warnings.Add("Configured NX license feature requirements are not all present; native evidence remains development-only.");

            var units = openedPart.PartUnits == BasePart.Units.Inches ? "inch" : "millimeter";
            if (openedPart is not Part nativePart)
                throw new NotSupportedException("The opened NX document is not a modeling part.");
            var hasSheets = nativePart.DrawingSheets.ToArray().Length > 0;
            var hasModel = nativePart.Bodies.ToArray().Length > 0 || nativePart.ComponentAssembly.RootComponent is not null;
            if (hasSheets && !hasModel)
            {
                if (!NativeDrawingEnabled())
                    throw new NotSupportedException("Documents containing drawing sheets require explicit development drawing processing.");
                if (!string.IsNullOrEmpty(request.Arrangement) || !string.IsNullOrEmpty(request.ReferenceSet))
                    throw new NotSupportedException("Drawing configuration selection is not qualified.");
                return Task.FromResult(NxPropertyResolver.ResolveIdentity(ExtractDrawingSnapshot(nativePart, paths, units, nxVersion,
                    nxOpenVersion, license, warnings, cancellationToken)));
            }
            NxSnapshot Finish(NxSnapshot model)
            {
                if (hasSheets && NativeDrawingEnabled())
                {
                    var drawing = NxEvidenceCapture.Optional<NxSnapshot?>("embedded drawing evidence", () =>
                        ExtractDrawingSnapshot(nativePart, paths, units, nxVersion, nxOpenVersion, license, warnings, cancellationToken), null, warnings);
                    if (drawing is not null) model = NxPropertyResolver.MergeDrawingEvidence(model, drawing);
                }
                else if (hasSheets)
                    warnings.Add("Drawing annotations were not extracted because drawing processing is disabled; 3D model evidence is retained.");
                return NxPropertyResolver.ResolveIdentity(model);
            }
            ApplyArrangement(nativePart, request.Arrangement);
            var selectedReferenceSet = CanonicalReferenceSetName(nativePart, request.ReferenceSet);
            var selectedMembers = SelectedReferenceSetMembers(nativePart, selectedReferenceSet);

            if (nativePart.ComponentAssembly.RootComponent is { } rootComponent)
            {
                var assemblySnapshot = ExtractAssemblySnapshot(nativePart, rootComponent, paths, session, units,
                    nxVersion, nxOpenVersion, license, warnings, cancellationToken, selectedReferenceSet,
                    selectedMembers?.OfType<NXOpen.Assemblies.Component>().Select(item => item.Tag).ToHashSet(),
                    (selectedMembers?.OfType<Body>().ToArray() ?? nativePart.Bodies.ToArray()).Length > 0);
                ValidateLoadedParts(session, paths.Workspace);
                return Task.FromResult(Finish(assemblySnapshot));
            }

            var attributes = NxEvidenceCapture.Optional("part attributes",
                () => ExtractAttributes(nativePart), [], warnings);
            var expressions = NxEvidenceCapture.Optional("expressions",
                () => ExtractExpressions(nativePart), [], warnings);
            var features = NxEvidenceCapture.Optional("features",
                () => ExtractFeatures(nativePart, warnings), [], warnings);
            var bodyEvidence = NxEvidenceCapture.Optional("bodies and topology",
                () => ExtractBodies(nativePart, units, warnings, selectedMembers?.OfType<Body>().ToArray()),
                new BodyEvidence([], null, null), warnings);
            var snapshot = new NxSnapshot(
                Path.GetFileName(paths.Root),
                nxVersion,
                "part",
                Path.GetFileNameWithoutExtension(paths.Root),
                null,
                null,
                null,
                units,
                bodyEvidence.Physical,
                expressions,
                features,
                [],
                [],
                Warnings: warnings,
                WorkPart: ToWorkspaceRelativeOrNull(paths.Workspace, session.Parts.BaseWork?.FullPath),
                DisplayPart: ToWorkspaceRelativeOrNull(paths.Workspace, session.Parts.BaseDisplay?.FullPath),
                TypedAttributes: attributes,
                Topology: bodyEvidence.Topology,
                Bodies: bodyEvidence.Bodies,
                ActiveReferenceSet: selectedReferenceSet,
                Pmi: CapturePmi(nativePart, warnings),
                NxOpenVersion: nxOpenVersion,
                License: license);
            return Task.FromResult(Finish(snapshot));
        }
        finally
        {
            try
            {
                loadStatus?.Dispose();
                if (openedPart is not null)
                    openedPart.Close(BasePart.CloseWholeTree.True, BasePart.CloseModified.CloseModified, null);
            }
            finally
            {
                if (session is not null && previousComponentsToLoad.HasValue)
                    session.Parts.LoadOptions.ComponentsToLoad = previousComponentsToLoad.Value;
            }
        }
    }

    private static string ToWorkspaceRelative(string workspace, string path)
    {
        var root = Path.GetFullPath(workspace).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(path);
        if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("NX resolved an assembly prototype outside the reconstructed job workspace.");
        return NxRelativePath.Normalize(Path.GetRelativePath(workspace, full)).Replace('\\', '/');
    }

    private static void ValidateLoadedParts(Session session, string workspace)
    {
        foreach (var part in session.Parts.ToArray())
            if (!string.IsNullOrWhiteSpace(part.FullPath)) _ = ToWorkspaceRelative(workspace, part.FullPath);
    }

    private static string? ToWorkspaceRelativeOrNull(string workspace, string? path) =>
        string.IsNullOrWhiteSpace(path) ? null : ToWorkspaceRelative(workspace, path);
}
#endif
