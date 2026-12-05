#if MODELRYX_NXOPEN
using NXOpen;
using Modelryx.NX.Automation;
using Modelryx.NX.Core;

namespace Modelryx.NX.Adapter;

internal sealed partial class NxOpenSimplePartBackend
{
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

    private sealed record PrototypeEvidence(IReadOnlyList<NxAttribute> Attributes, NxPhysical? Physical);
}
#endif
