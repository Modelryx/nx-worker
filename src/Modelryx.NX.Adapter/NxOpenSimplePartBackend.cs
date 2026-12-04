#if MODELRYX_NXOPEN
using NXOpen;
using NXOpen.UF;
using Modelryx.NX.Automation;
using Modelryx.NX.Core;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Modelryx.NX.Adapter;

/// <summary>
/// Licensed-host reader for workspace-contained simple parts and package-contained assembly
/// occurrence evidence. Model exports remain simple-part-only; the internal development component
/// bundle exports validated full-body leaf prototypes with explicit placement evidence.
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
            var license = NxEvidenceCapture.Optional("NX license state", () => CaptureLicenseEvidence(session),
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

    private static NxSnapshot ExtractAssemblySnapshot(Part part, NXOpen.Assemblies.Component rootComponent,
        NxAdapterPaths paths, Session session, string sourceUnits, string? systemVersion, string? nxOpenVersion,
        NxLicenseEvidence license, List<string> warnings,
        CancellationToken cancellationToken, string? referenceSet = null, ISet<Tag>? selectedComponents = null,
        bool hasOwnGeometry = false)
    {
        var occurrences = new List<NxOccurrenceEvidence>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var attributes = NxEvidenceCapture.Optional("assembly root attributes",
            () => ExtractAttributes(part), [], warnings);
        var expressions = NxEvidenceCapture.Optional("assembly root expressions", () => ExtractExpressions(part), [], warnings);
        var features = NxEvidenceCapture.Optional("features", () => ExtractFeatures(part, warnings), [], warnings);
        AddChildren(rootComponent, null, 0, paths.Workspace, sourceUnits, occurrences, visited, warnings,
            cancellationToken, selectedComponents, new Dictionary<string, PrototypeEvidence>(StringComparer.OrdinalIgnoreCase));
        var ordered = NxAssemblyGraph.Build(occurrences);
        var activeArrangement = part.ComponentAssembly.ActiveArrangement?.Name;
        var activeReferenceSet = referenceSet ?? (string.IsNullOrWhiteSpace(rootComponent.ReferenceSet) ? null : rootComponent.ReferenceSet);
        warnings.Add("Assembly physical evidence remains development-only; production qualification is unchanged.");
        var snapshot = new NxSnapshot(
            Path.GetFileName(paths.Root), systemVersion, "assembly", Path.GetFileNameWithoutExtension(paths.Root),
            null, null, null, sourceUnits, null, expressions, features, ordered, [], Warnings: warnings,
            ActiveReferenceSet: activeReferenceSet, ActiveArrangement: activeArrangement,
            WorkPart: ToWorkspaceRelativeOrNull(paths.Workspace, session.Parts.BaseWork?.FullPath),
            DisplayPart: ToWorkspaceRelativeOrNull(paths.Workspace, session.Parts.BaseDisplay?.FullPath), TypedAttributes: attributes,
            Pmi: CapturePmi(part, warnings),
            NxOpenVersion: nxOpenVersion,
            License: license, HasOwnGeometry: hasOwnGeometry);
        snapshot = NxAssemblyPhysicalProperties.PopulateComponentTotals(snapshot);
        var rootPhysical = hasOwnGeometry ? NxEvidenceCapture.Optional<NxPhysical?>("assembly-owned physical evidence",
            () => ExtractBodies(part, sourceUnits, warnings,
                SelectedReferenceSetMembers(part, activeReferenceSet)?.OfType<Body>().ToArray()).Physical, null, warnings) : null;
        // A filtered root reference set needs separate participation evidence from display visibility.
        var aggregate = selectedComponents is null ? NxAssemblyPhysicalProperties.Aggregate(snapshot, rootPhysical) : null;
        if (aggregate is null)
            warnings.Add("Assembly totals were omitted because geometry, load state, or reference/substitute evidence was incomplete.");
        return snapshot with { Physical = aggregate };
    }

    private static void AddChildren(NXOpen.Assemblies.Component parent, string? parentId, int siblingStart,
        string workspace, string sourceUnits, ICollection<NxOccurrenceEvidence> evidence, ISet<string> visited,
        ICollection<string> warnings, CancellationToken cancellationToken, ISet<Tag>? selectedComponents = null,
        Dictionary<string, PrototypeEvidence>? prototypes = null)
    {
        var children = parent.GetChildren();
        for (var index = 0; index < children.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var child = children[index];
            // A prototype's journal identifier can repeat across separate placements. Occurrence
            // identity is the parent placement plus the native sibling index, not the prototype.
            var nativeId = string.IsNullOrWhiteSpace(child.JournalIdentifier) ? child.Name : child.JournalIdentifier;
            var id = $"{parentId ?? "nx-root"}/{index}:{nativeId}";
            if (!visited.Add(id))
                throw new InvalidDataException($"NX assembly traversal encountered duplicate occurrence identity '{id}'.");
            // A broken or unloaded component can reject Prototype access. Preserve its placement
            // as missing evidence instead of failing the whole assembly extraction.
            var prototype = NxEvidenceCapture.Optional<BasePart?>(
                $"prototype for occurrence '{child.Name}'", () => child.Prototype as BasePart, null, warnings);
            var prototypePath = prototype?.FullPath;
            var loaded = !string.IsNullOrWhiteSpace(prototypePath) && File.Exists(prototypePath);
            string? portablePath = null;
            if (loaded)
            {
                portablePath = ToWorkspaceRelative(workspace, prototypePath!);
                if (prototype is Part partialPart && !partialPart.IsFullyLoaded)
                {
                    var fullyLoaded = NxEvidenceCapture.Optional($"full load for occurrence '{child.Name}'", () =>
                    {
                        using var fullLoad = partialPart.LoadThisPartFully();
                        return partialPart.IsFullyLoaded;
                    }, false, warnings);
                    if (!fullyLoaded)
                    {
                        loaded = false;
                        portablePath = null;
                        warnings.Add($"NX occurrence '{child.Name}' could not fully load its package-contained prototype.");
                    }
                }
            }
            else
                warnings.Add($"NX occurrence '{child.Name}' has no readable loaded prototype; it remains visible as missing evidence.");
            child.GetPosition(out var position, out var orientation);
            var grandchildren = loaded ? child.GetChildren() : [];
            // Keep native prototype identity separate from the package-relative artifact path.
            // Repeated placements must share the former but retain distinct occurrence identities.
            var prototypeId = string.IsNullOrWhiteSpace(prototype?.JournalIdentifier)
                ? loaded ? portablePath! : $"unresolved:{id}"
                : prototype.JournalIdentifier;
            var typedAttributes = NxEvidenceCapture.Optional($"attributes for occurrence '{child.Name}'",
                () => ExtractAttributes(child), [], warnings);
            PrototypeEvidence? prototypeEvidence = null;
            if (loaded && prototype is Part loadedPart)
            {
                var cacheKey = portablePath + "|" + child.ReferenceSet;
                if (prototypes is null || !prototypes.TryGetValue(cacheKey, out prototypeEvidence))
                {
                    var prototypeAttributes = NxEvidenceCapture.Optional($"prototype attributes for '{child.Name}'",
                        () => ExtractAttributes(loadedPart), [], warnings);
                    var prototypeUnits = loadedPart.PartUnits == BasePart.Units.Inches ? "inch" : "millimeter";
                    var physical = NxEvidenceCapture.Optional<NxPhysical?>($"prototype physical properties for '{child.Name}'",
                        () => ExtractBodies(loadedPart, prototypeUnits, warnings,
                            SelectedReferenceSetMembers(loadedPart, child.ReferenceSet)?.OfType<Body>().ToArray()).Physical,
                        null, warnings);
                    prototypeEvidence = new PrototypeEvidence(prototypeAttributes, physical);
                    if (prototypes is not null) prototypes[cacheKey] = prototypeEvidence;
                }
            }
            var representationMode = NxEvidenceCapture.Optional<string?>(
                $"representation mode for occurrence '{child.Name}'",
                () => child.GetComponentRepresentationMode().ToString(), null, warnings);
            var positionStatus = NxEvidenceCapture.Optional<string?>(
                $"position status for occurrence '{child.Name}'",
                () => child.GetPositionStatus().ToString(), null, warnings);
            var occurrence = new NxOccurrence(
                id, string.IsNullOrWhiteSpace(child.Name) ? child.DisplayName : child.Name,
                prototypeId, parentId, portablePath,
                NxTransformConverter.FromNxOrientation(
                    [orientation.Xx, orientation.Xy, orientation.Xz, orientation.Yx, orientation.Yy, orientation.Yz,
                     orientation.Zx, orientation.Zy, orientation.Zz], [position.X, position.Y, position.Z], sourceUnits),
                child.IsSuppressed || child.IsComponentOrAncestorSuppressed,
                !child.IsBlanked && (selectedComponents is null || selectedComponents.Contains(child.Tag)),
                loaded ? "loaded" : "missing", child.ReferenceSet, child.UsedArrangement?.Name,
                PartNumber: NxPropertyResolver.PartNumber(typedAttributes, prototypeEvidence?.Attributes),
                Revision: NxPropertyResolver.Revision(typedAttributes, prototypeEvidence?.Attributes),
                Description: NxPropertyResolver.Description(typedAttributes, prototypeEvidence?.Attributes),
                ReferenceOnly: NxPropertyResolver.Boolean(typedAttributes, "reference_only", "referenceonly"),
                Substitute: NxPropertyResolver.Boolean(typedAttributes, "substitute", "is_substitute"),
                TypedAttributes: typedAttributes,
                Bom: NxEvidenceCapture.Optional<NxBomEvidence?>($"BOM for occurrence '{child.Name}'",
                    () => CaptureBom(child, typedAttributes), null, warnings),
                Color: NxEvidenceCapture.Optional<double[]?>($"color for occurrence '{child.Name}'", () =>
                {
                    var rgb = child.OwningPart.Colors.Find(child.Color).GetRgb();
                    return [rgb.R, rgb.G, rgb.B, 1];
                }, null, warnings),
                Physical: prototypeEvidence?.Physical,
                DocumentKind: loaded && prototype is Part prototypePart && prototypePart.ComponentAssembly.RootComponent is not null
                    ? "subassembly" : "part",
                RepresentationMode: representationMode,
                PositionStatus: positionStatus,
                HasOwnGeometry: loaded && !child.IsSuppressed && !child.IsComponentOrAncestorSuppressed && prototype is Part ownPart &&
                    (SelectedReferenceSetMembers(ownPart, child.ReferenceSet)?.OfType<Body>().ToArray()
                        ?? ownPart.Bodies.ToArray()).Length > 0,
                LoadDiagnostic: loaded ? null : "Prototype was not readable in the reconstructed package workspace.",
                PrototypeAttributes: prototypeEvidence?.Attributes,
                OwnPhysical: prototypeEvidence?.Physical);
            evidence.Add(new NxOccurrenceEvidence(occurrence, siblingStart + index));
            if (loaded && grandchildren.Length > 0)
                AddChildren(child, id, 0, workspace, sourceUnits, evidence, visited, warnings, cancellationToken, prototypes: prototypes);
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

    internal static NxLicenseEvidence CaptureLicenseEvidence(Session session)
    {
        var manager = session.LicenseManager;
        var reserved = (manager.GetReservedLicenses(null) ?? [])
            .Where(name => !string.IsNullOrWhiteSpace(name)).Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToArray();
        var required = (Environment.GetEnvironmentVariable("MODELRYX_NX_REQUIRED_LICENSES") ?? string.Empty)
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToArray();
        var reservedSet = reserved.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var features = required.Select(name =>
        {
            var present = manager.CheckPresence(name);
            return new NxLicenseFeatureState(name, present, present && manager.IsCheckedOut(name), reservedSet.Contains(name));
        }).ToArray();
        var status = features.Length == 0
            ? reserved.Length == 0 ? "NO_REQUIRED_FEATURES_CONFIGURED" : "SESSION_LICENSES_OBSERVED"
            : features.All(feature => feature.Present) ? "REQUIRED_FEATURES_PRESENT" : "REQUIRED_FEATURES_MISSING";
        return new NxLicenseEvidence(status, features, reserved);
    }

    private static string? ToWorkspaceRelativeOrNull(string workspace, string? path) =>
        string.IsNullOrWhiteSpace(path) ? null : ToWorkspaceRelative(workspace, path);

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
            var file = role == "drawing-representations" ? ExportRelatedDrawings(paths, cancellationToken) : ExportSavedViews(paths, cancellationToken);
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

    private static string ExportComponentBundle(NxSnapshot snapshot, NxAdapterPaths paths, CancellationToken token)
    {
        var components = NxComponentBundlePlanner.Build(snapshot);
        ValidateAssemblyGeometry(paths, snapshot.ActiveArrangement);
        Directory.CreateDirectory(paths.OutputDirectory);
        var output = Path.Combine(paths.OutputDirectory, "component-geometry.zip");
        var temporary = output + $".{Guid.NewGuid():N}.tmp";
        try
        {
            using (var archive = ZipFile.Open(temporary, ZipArchiveMode.Create))
            {
                foreach (var group in components.GroupBy(component => component.File, StringComparer.Ordinal))
                {
                    token.ThrowIfCancellationRequested();
                    var component = group.First();
                    if (string.IsNullOrWhiteSpace(component.ReferenceSet))
                        throw new NotSupportedException($"Component reference set is unavailable for '{Path.GetFileName(component.PrototypePath)}'.");
                    var source = Path.GetFullPath(Path.Combine(paths.Workspace, component.PrototypePath));
                    WorkspacePathGuard.RejectLinks(paths.Workspace, source);
                    var prototypeOutput = Path.Combine(paths.OutputDirectory, "component-step", Path.GetFileNameWithoutExtension(component.File));
                    var step = ExportStep(paths with { Root = source, OutputDirectory = prototypeOutput }, token,
                        component.ReferenceSet, allowAssemblyBodies: true);
                    archive.CreateEntryFromFile(step, component.File, CompressionLevel.Optimal);
                }
                var manifest = archive.CreateEntry("manifest.json");
                using var stream = manifest.Open();
                JsonSerializer.Serialize(stream, new { geometryUnits = "millimeter", components }, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true });
            }
            token.ThrowIfCancellationRequested();
            File.Move(temporary, output, false);
            return output;
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static void ValidateAssemblyGeometry(NxAdapterPaths paths, string? arrangement)
    {
        var session = Session.GetSession();
        var previous = session.Parts.LoadOptions.ComponentsToLoad;
        BasePart? opened = null;
        PartLoadStatus? status = null;
        try
        {
            session.Parts.LoadOptions.ComponentsToLoad = LoadOptions.LoadComponents.All;
            opened = session.Parts.OpenBaseDisplay(paths.Root, out status);
            if (opened is Part rootPart) ApplyArrangement(rootPart, arrangement);
            if (status.NumberUnloadedParts > 0)
                throw new NotSupportedException("Component export requires a fully loaded reconstructed assembly.");
            foreach (var part in session.Parts.ToArray().OfType<Part>())
            {
                _ = ToWorkspaceRelative(paths.Workspace, part.FullPath);
                if (part.Features.ToArray().Any(feature => feature is NXOpen.Features.Promotion))
                    throw new NotSupportedException("Promoted geometry requires occurrence-specific qualification before component export.");
            }
        }
        finally
        {
            try { status?.Dispose(); opened?.Close(BasePart.CloseWholeTree.True, BasePart.CloseModified.CloseModified, null!); }
            finally { session.Parts.LoadOptions.ComponentsToLoad = previous; }
        }
    }

    private static string ExportStep(NxAdapterPaths paths, CancellationToken cancellationToken,
        string? referenceSetName = null, bool allowAssemblyBodies = false, bool exportAssembly = false, string? arrangement = null)
    {
        Directory.CreateDirectory(paths.OutputDirectory);
        var output = Path.Combine(paths.OutputDirectory, "model.step");
        var temporary = Path.Combine(paths.OutputDirectory, $"model.{Guid.NewGuid():N}.tmp.step");
        Session? session = null;
        BasePart? openedPart = null;
        PartLoadStatus? loadStatus = null;
        LoadOptions.LoadComponents? previousComponentsToLoad = null;
        StepCreator? creator = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            session = Session.GetSession();
            previousComponentsToLoad = session.Parts.LoadOptions.ComponentsToLoad;
            session.Parts.LoadOptions.ComponentsToLoad = exportAssembly ? LoadOptions.LoadComponents.All : LoadOptions.LoadComponents.None;
            openedPart = session.Parts.OpenBaseDisplay(paths.Root, out loadStatus);
            if (openedPart is not Part part || (!exportAssembly && !allowAssemblyBodies && part.ComponentAssembly.RootComponent is not null))
                throw new NotSupportedException("STEP export is currently qualified for simple parts only.");
            ValidateLoadedParts(session, paths.Workspace);
            if (exportAssembly) ApplyArrangement(part, arrangement);
            if (!exportAssembly && part.Bodies.ToArray().Length == 0)
                throw new NotSupportedException("STEP export requires at least one solid or sheet body; the native part contains no body geometry.");
            NXObject[]? selectedBodies = allowAssemblyBodies ? part.Bodies.ToArray() : null;
            if (referenceSetName is not null && !string.Equals(referenceSetName, "Entire Part", StringComparison.OrdinalIgnoreCase))
            {
                var referenceSet = part.GetAllReferenceSets().SingleOrDefault(set => set.Name.Equals(referenceSetName, StringComparison.OrdinalIgnoreCase))
                    ?? throw new NotSupportedException($"Component reference set '{referenceSetName}' was not found in '{Path.GetFileName(paths.Root)}'.");
                selectedBodies = referenceSet.AskAllDirectMembers().Where(item => item is Body ||
                    exportAssembly && item is NXOpen.Assemblies.Component).ToArray();
                if (selectedBodies.Length == 0)
                    throw new NotSupportedException($"Component reference set '{referenceSetName}' has no directly selected bodies in '{Path.GetFileName(paths.Root)}'.");
            }

            creator = session.DexManager.CreateStepCreator();
            creator.ExportAs = StepCreator.ExportAsOption.Ap242;
            creator.ExportFrom = StepCreator.ExportFromOption.DisplayPart;
            creator.ExportSolidsAndSurfacesAs = StepCreator.ExportSolidsAndSurfacesAsOption.Precise;
            creator.ExportExtRef = false;
            creator.ColorAndLayers = true;
            creator.UserDefinedAttributes = true;
            creator.ValidationProperties = true;
            creator.GeometricValidationProperties = true;
            creator.FileSaveFlag = false;
            creator.ProcessHoldFlag = true;
            creator.LayerMask = "1-256";
            creator.InputFile = paths.Root;
            creator.OutputFile = temporary;
            creator.ObjectTypes.Solids = true;
            creator.ObjectTypes.Surfaces = true;
            creator.ObjectTypes.Structures = exportAssembly;
            creator.ObjectTypes.Curves = false;
            creator.ObjectTypes.Csys = false;
            if (selectedBodies is not null)
            {
                creator.ExportSelectionBlock.SelectionScope = ObjectSelector.Scope.SelectedObjects;
                creator.ExportSelectionBlock.SelectionComp.Add(selectedBodies.Cast<NXObject>().ToArray());
            }
            creator.Commit();
            cancellationToken.ThrowIfCancellationRequested();

            NxDerivedArtifactValidator.ValidateStep(temporary);
            File.Move(temporary, output, true);
            return output;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception error)
        {
            throw new NxExportException("NX_STEP_EXPORT_FAILED", error.Message, error);
        }
        finally
        {
            try
            {
                creator?.Destroy();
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
                    if (File.Exists(temporary)) File.Delete(temporary);
                }
            }
        }
    }

    private static string ExportGlb(NxAdapterPaths paths, CancellationToken cancellationToken, string? referenceSet = null)
    {
        Directory.CreateDirectory(paths.OutputDirectory);
        var output = Path.Combine(paths.OutputDirectory, "model.glb");
        var temporary = Path.Combine(paths.OutputDirectory, $"model.{Guid.NewGuid():N}.tmp.glb");
        Session? session = null;
        BasePart? openedPart = null;
        PartLoadStatus? loadStatus = null;
        ExtendedRealityFileCreator? creator = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            session = Session.GetSession();
            openedPart = session.Parts.OpenBaseDisplay(paths.Root, out loadStatus);
            if (openedPart is not Part part || part.ComponentAssembly.RootComponent is not null)
                throw new NotSupportedException("Direct GLB export is currently qualified for simple parts only.");
            if (part.Bodies.ToArray().Length == 0 && string.Equals(
                    Environment.GetEnvironmentVariable("MODELRYX_NX_REFERENCE_GEOMETRY_ENABLED"), "true", StringComparison.OrdinalIgnoreCase))
            {
                ExportReferenceGeometry(part, temporary, referenceSet, cancellationToken);
                NxDerivedArtifactValidator.ValidateGlb(temporary);
                File.Move(temporary, output, true);
                return output;
            }
            if (!session.LicenseManager.CheckPresence("nx_xr"))
                throw new NotSupportedException("The NX Extended Reality license feature nx_xr is unavailable.");
            if (!string.IsNullOrEmpty(referenceSet))
                throw new NotSupportedException("Direct GLB for selected reference sets is unqualified; use STEP conversion.");
            creator = session.DexManager.CreateExtendedRealityFileCreator();
            creator.Format = ExtendedRealityFileCreator.OutputFormat.Glb;
            creator.ExportEntity = ExtendedRealityFileCreator.ObjectToExport.EntirePart;
            creator.ExportPositionType = ExtendedRealityFileCreator.ExportedPositionCSYS.Absolute;
            creator.FileLocation = temporary;
            creator.Commit();
            cancellationToken.ThrowIfCancellationRequested();
            NxDerivedArtifactValidator.ValidateGlb(temporary);
            File.Move(temporary, output, true);
            return output;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception error)
        {
            throw new NxExportException("NX_GLB_EXPORT_FAILED", error.Message, error);
        }
        finally
        {
            try { creator?.Destroy(); }
            finally
            {
                loadStatus?.Dispose();
                if (openedPart is not null)
                    openedPart.Close(BasePart.CloseWholeTree.True, BasePart.CloseModified.CloseModified, null);
                if (File.Exists(temporary)) File.Delete(temporary);
            }
        }
    }

    private static IReadOnlyList<NxAttribute> ExtractAttributes(NXObject nativeObject) => nativeObject.GetUserAttributes()
        .Where(attribute => !attribute.Unset)
        .Select(attribute =>
        {
            var type = attribute.Type.ToString().ToLowerInvariant();
            return new NxAttribute(
                attribute.Title,
                type,
                StringValue: type is "string" or "reference" or "time"
                    ? type == "reference" ? attribute.ReferenceValue
                    : type == "time" ? attribute.TimeValue
                    : attribute.StringValue
                    : null,
                NumberValue: type == "real" ? attribute.RealValue : null,
                IntegerValue: type == "integer" ? attribute.IntegerValue : null,
                BooleanValue: type == "boolean" ? attribute.BooleanValue : null,
                Unit: attribute.Unit?.Name,
                Category: NxNativeValues.Member(attribute, "Category") as string,
                ArrayIndex: NxNativeValues.Member(attribute, "Array") is true
                    ? NxNativeValues.Member(attribute, "ArrayElementIndex") as int? ?? NxNativeValues.Member(attribute, "Index") as int? : null,
                IsArray: NxNativeValues.Member(attribute, "Array") is true);
        })
        .ToArray();

    private static IReadOnlyList<NxExpression> ExtractExpressions(Part part) => part.Expressions.ToArray()
        .Select(expression =>
        {
            var type = expression.Type;
            double? value = type.Equals("Number", StringComparison.OrdinalIgnoreCase)
                ? expression.Value
                : type.Equals("Integer", StringComparison.OrdinalIgnoreCase)
                    ? expression.IntegerValue
                    : null;
            return new NxExpression(expression.Name, expression.RightHandSide, value,
                expression.Units?.Name, expression.IsUserSpecified, type,
                TextValue: type.Equals("String", StringComparison.OrdinalIgnoreCase)
                    ? NxNativeValues.Member(expression, "StringValue") as string : null,
                BooleanValue: type.Equals("Boolean", StringComparison.OrdinalIgnoreCase)
                    ? NxNativeValues.Member(expression, "BooleanValue") as bool? : null,
                Description: NxNativeValues.Member(expression, "Description") as string);
        })
        .ToArray();

    private static IReadOnlyList<NxFeature> ExtractFeatures(Part part, ICollection<string> warnings) => part.Features.ToArray()
        .Select(feature => new NxFeature(feature.JournalIdentifier, feature.GetFeatureName(),
            feature.FeatureType, feature.Suppressed, CaptureFeatureProperties(part, feature, warnings)))
        .ToArray();

    private static BodyEvidence ExtractBodies(Part part, string sourceUnits, ICollection<string> warnings,
        Body[]? selectedBodies = null)
    {
        var uf = UFSession.GetUFSession();
        var nativeBodies = selectedBodies ?? part.Bodies.ToArray();
        var bodies = new List<NxBody>();
        var bodyBounds = new List<Bounds3>();
        var faces = new HashSet<Tag>();
        var edges = new Dictionary<Tag, Edge>();
        var measuredBodies = new List<NxPhysical>();
        var materialAssignments = new List<string?>();
        var solidCount = 0;
        foreach (var body in nativeBodies)
        {
            if (body.IsSolidBody) solidCount++;
            foreach (var face in body.GetFaces()) faces.Add(face.Tag);
            foreach (var edge in body.GetEdges()) edges[edge.Tag] = edge;

            var bounds = ExtractExactBounds(uf, body, sourceUnits);
            bodyBounds.Add(bounds);
            var layerVisible = part.Layers.GetState(body.Layer) != NXOpen.Layer.State.Hidden;
            var material = NxEvidenceCapture.Optional<string?>(
                $"material for body '{body.JournalIdentifier}'",
                () => ExtractMaterial(part, body, warnings), null, warnings);
            materialAssignments.Add(material);
            NxPhysical? measured = null;
            if (body.IsSolidBody)
            {
                measured = NxEvidenceCapture.Optional<NxPhysical?>(
                    $"mass properties for body '{body.JournalIdentifier}'",
                    () => MeasureBody(part, body, bounds) with { Material = material }, null, warnings);
                if (measured is not null) measuredBodies.Add(measured);
            }
            bodies.Add(new NxBody(body.JournalIdentifier, body.Name,
                body.IsSolidBody ? "solid" : "sheet", !body.IsBlanked, layerVisible,
                measured ?? new NxPhysical(null, null, null, null, material, bounds)));
        }

        var vertices = new HashSet<(double X, double Y, double Z)>();
        foreach (var edge in edges.Values)
        {
            edge.GetVertices(out var first, out var second);
            vertices.Add((first.X, first.Y, first.Z));
            vertices.Add((second.X, second.Y, second.Z));
        }
        var topology = new NxTopology(solidCount, nativeBodies.Length - solidCount,
            faces.Count, edges.Count, vertices.Count);
        var aggregateBounds = bodyBounds.Count == 0 ? null : NxLengthConverter.Enclose(bodyBounds);
        var materialResolution = NxMaterialResolver.Resolve(materialAssignments, nativeBodies.Length);
        if (materialResolution.Conflict)
            warnings.Add("Part-level material was omitted because bodies have conflicting explicit NX material assignments.");
        else if (materialAssignments.Any(value => value is not null) && !materialResolution.Complete)
            warnings.Add("Part-level material was omitted because not every body has the same explicit NX material assignment.");
        var physical = bodyBounds.Count == 0 ? null
            : NxPhysicalNormalizer.Aggregate(measuredBodies, solidCount, aggregateBounds);
        if (physical is not null) physical = physical with { Material = materialResolution.Material };
        return new BodyEvidence(bodies, topology, physical);
    }

    private static Bounds3 ExtractExactBounds(UFSession uf, Body body, string sourceUnits)
    {
        // NULL_TAG would align to the user's WCS. Use an explicit absolute CSYS instead.
        // These temporary native objects live only in this disposable, never-saved session.
        uf.Csys.CreateMatrix([1, 0, 0, 0, 1, 0, 0, 0, 1], out var matrix);
        uf.Csys.CreateTempCsys([0, 0, 0], matrix, out var absolute);
        var corner = new double[3];
        var directions = new double[3, 3];
        var distances = new double[3];
        uf.Modl.AskBoundingBoxExact(body.Tag, absolute, corner, directions, distances);
        var rawBounds = new[] { corner[0], corner[1], corner[2], corner[0], corner[1], corner[2] };
        for (var vertex = 0; vertex < 8; vertex++)
            for (var axis = 0; axis < 3; axis++)
            {
                var value = corner[axis];
                for (var direction = 0; direction < 3; direction++)
                    if ((vertex & (1 << direction)) != 0)
                        value += directions[direction, axis] * distances[direction];
                rawBounds[axis] = Math.Min(rawBounds[axis], value);
                rawBounds[axis + 3] = Math.Max(rawBounds[axis + 3], value);
            }
        return NxLengthConverter.BoundsToMillimeters(rawBounds, sourceUnits);
    }

    private static string? ExtractMaterial(Part part, Body body, ICollection<string> warnings)
    {
        var assignedName = NxEvidenceCapture.Optional<string?>($"physical material assignment for '{body.JournalIdentifier}'", () =>
        {
            var materials = NxNativeValues.Member(NxNativeValues.Member(part, "MaterialManager"), "PhysicalMaterials");
            if (materials is null) return null;
            var assigned = NxNativeValues.Call(materials, "AskMaterialOfObject", body);
            if (NxNativeValues.Member(assigned, "Name") is string name && !string.IsNullOrWhiteSpace(name)) return name;
            if (NxNativeValues.Call(materials, "GetUsedMaterials") is System.Collections.IEnumerable used)
                foreach (var material in used.Cast<object>())
                {
                    object?[] arguments = [null];
                    NxNativeValues.Call(material, "GetUsage", arguments);
                    if (arguments[0] is System.Collections.IEnumerable usage &&
                        usage.Cast<object>().OfType<Body>().Any(candidate => candidate.Tag == body.Tag))
                        return NxNativeValues.Member(material, "Name") as string;
                }
            return null;
        }, null, warnings);
        if (!string.IsNullOrWhiteSpace(assignedName)) return assignedName.Trim();
        return NxPropertyResolver.Text(ExtractAttributes(body), "Material", "PhysicalMaterial", "NX_MATERIAL")
            ?? NxPropertyResolver.Text(ExtractAttributes(part), "Material", "PhysicalMaterial", "NX_MATERIAL");
    }

    private static NxPhysical MeasureBody(Part part, Body body, Bounds3 bounds)
    {
        var units = new[]
        {
            part.UnitCollection.FindObject("SquareMilliMeter"),
            part.UnitCollection.FindObject("CubicMilliMeter"),
            part.UnitCollection.FindObject("Kilogram"),
            part.UnitCollection.FindObject("MilliMeter"),
            part.UnitCollection.FindObject("Newton")
        };
        using var measurement = part.MeasureManager.NewMassProperties(units, 0.99, new IBody[] { body });
        // NX2506 still defaults the returned evidence to the part's analysis units even
        // when custom metric units were supplied to NewMassProperties.
        measurement.InformationUnit = MeasureBodies.AnalysisUnit.KilogramMillimeter;
        // NX returns the centroid relative to the current WCS even with metric result units.
        // Its origin is in part units; the measured coordinates are already millimeters.
        var centroid = measurement.Centroid;
        var wcs = part.WCS;
        var nativeOrigin = wcs.Origin;
        var origin = NxLengthConverter.PointToMillimeters(nativeOrigin.X, nativeOrigin.Y, nativeOrigin.Z,
            part.PartUnits == BasePart.Units.Inches ? "inch" : "millimeter");
        var axes = wcs.CoordinateSystem.Orientation.Element;
        var absoluteCentroid = new Point3(
            origin.XMm + centroid.X * axes.Xx + centroid.Y * axes.Yx + centroid.Z * axes.Zx,
            origin.YMm + centroid.X * axes.Xy + centroid.Y * axes.Yy + centroid.Z * axes.Zy,
            origin.ZMm + centroid.X * axes.Xz + centroid.Y * axes.Yz + centroid.Z * axes.Zz);
        return NxPhysicalNormalizer.FromMetric(measurement.Volume, measurement.Area, measurement.Mass,
            absoluteCentroid, bounds);
    }

    private sealed record BodyEvidence(IReadOnlyList<NxBody> Bodies, NxTopology? Topology, NxPhysical? Physical);
    private sealed record PrototypeEvidence(IReadOnlyList<NxAttribute> Attributes, NxPhysical? Physical);
}
#endif


