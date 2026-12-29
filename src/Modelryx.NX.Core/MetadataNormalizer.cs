using System.Reflection;
using System.Text.Json.Nodes;

namespace Modelryx.NX.Core;

public sealed class MetadataNormalizer
{
    public JsonObject Normalize(NxSnapshot snapshot)
    {
        snapshot = NxPropertyResolver.ResolveIdentity(snapshot);
        Validate(snapshot);
        var assembly = snapshot.DocumentType.Equals("assembly", StringComparison.OrdinalIgnoreCase);
        var drawing = snapshot.DocumentType.Equals("drawing", StringComparison.OrdinalIgnoreCase);
        var warnings = new JsonArray((snapshot.Warnings ?? []).Select(value => (JsonNode?)JsonValue.Create(value)).ToArray());
        if (snapshot.UnassignedDrawingEntities is { Count: > 0 } unassignedEntities)
            warnings.Add($"{unassignedEntities.Count} drawing annotation(s) lack a verified sheet association and remain native-only evidence.");
        var unresolved = snapshot.Occurrences.Count(item => !IsResolved(item.LoadState));
        var unavailableReferenceModes = assembly
            ? snapshot.Occurrences.Count(item => item.ReferenceOnly is null || item.Substitute is null)
            : 0;
        if (unresolved > 0)
            warnings.Add($"{unresolved} NX occurrence(s) have an unresolved or unloaded prototype.");
        if (unavailableReferenceModes > 0)
            warnings.Add($"Reference-only or substitute mode was unavailable for {unavailableReferenceModes} NX occurrence(s).");
        if (!drawing && snapshot.Physical is null)
            warnings.Add("NX physical properties were unavailable.");
        if (!drawing && (snapshot.Physical?.Bounds is null || snapshot.Physical.VolumeMm3 is null || snapshot.Physical.SurfaceAreaMm2 is null))
            warnings.Add("Missing geometry values are represented by schema-required zero placeholders; consult geometry quality.");

        var bounds = snapshot.Physical?.Bounds;
        var featureSummary = new JsonObject();
        foreach (var group in snapshot.Features.Where(item => !item.Suppressed)
                     .Select(item => FeatureKey(item.Type)).Where(item => item is not null).GroupBy(item => item!))
            featureSummary[$"{group.Key}_count"] = group.Count();

        var properties = new JsonObject
        {
            ["document_type"] = snapshot.DocumentType,
            ["native_units"] = snapshot.Units,
            ["active_reference_set"] = snapshot.ActiveReferenceSet,
            ["active_arrangement"] = snapshot.ActiveArrangement
        };
        if (!string.IsNullOrWhiteSpace(snapshot.ActiveArrangement)) properties["configuration"] = snapshot.ActiveArrangement;
        var nativeAttributeCount = snapshot.Attributes?.Count ?? 0;
        var reservedPropertyNames = properties.Select(property => property.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var nativeOnlyAttributes = PromoteRootAttributes(snapshot.Attributes, properties, reservedPropertyNames, warnings);
        var typedAttributePromotion = PromoteTypedAttributes(snapshot.TypedAttributes, properties, warnings);

        var result = new JsonObject
        {
            ["schema"] = "modelryx.part-metadata",
            ["schema_version"] = "1.0",
            ["source"] = new JsonObject
            {
                ["system"] = "siemens_nx",
                ["system_version"] = snapshot.SystemVersion,
                ["worker"] = "modelryx-nx-worker",
                ["worker_version"] = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "0.1.0",
                ["extracted_at"] = DateTimeOffset.UtcNow.ToString("O")
            },
            ["identity"] = new JsonObject
            {
                ["name"] = snapshot.DisplayName,
                ["display_name"] = snapshot.DisplayName,
                ["description"] = snapshot.Description,
                ["kind"] = assembly ? "assembly" : drawing ? "unknown" : "part",
                ["part_number"] = snapshot.PartNumber,
                ["revision"] = snapshot.Revision
            },
            ["geometry"] = new JsonObject
            {
                ["bounding_box"] = Box(bounds),
                ["center"] = Point(bounds?.Center ?? new Point3(0, 0, 0)),
                ["shape"] = new JsonObject
                {
                    ["volume_mm3"] = Math.Max(0, snapshot.Physical?.VolumeMm3 ?? 0),
                    ["surface_area_mm2"] = Math.Max(0, snapshot.Physical?.SurfaceAreaMm2 ?? 0)
                }
            },
            ["features"] = new JsonObject
            {
                ["source"] = "history",
                ["summary"] = featureSummary,
                ["items"] = new JsonArray(snapshot.Features.Select(Feature).ToArray())
            },
            ["parameters"] = new JsonArray(snapshot.Expressions.Select(Expression).ToArray()),
            ["assembly"] = new JsonObject
            {
                ["is_assembly"] = assembly,
                ["instance_count"] = snapshot.Occurrences.Count(item => !item.Suppressed),
                ["unique_component_count"] = snapshot.Occurrences.Where(item => !item.Suppressed)
                    .Select(item => item.PrototypeId).Distinct(StringComparer.Ordinal).Count(),
                ["subassembly_count"] = snapshot.Occurrences.Count(item => !item.Suppressed &&
                    string.Equals(item.DocumentKind, "subassembly", StringComparison.OrdinalIgnoreCase)),
                ["components"] = new JsonArray(snapshot.Occurrences.Select(Component).ToArray()),
                ["component_groups"] = ComponentGroups(snapshot.Occurrences)
            },
            ["properties"] = properties,
            ["quality"] = new JsonObject
            {
                ["geometry"] = drawing ? "not_applicable" : snapshot.Physical is null ? "unavailable" :
                    bounds is null || snapshot.Physical.VolumeMm3 is null || snapshot.Physical.SurfaceAreaMm2 is null ? "partial" : "complete",
                ["physical"] = drawing ? "not_applicable" : snapshot.Physical?.MassKg is null || snapshot.Physical.DensityKgM3 is null ? "partial" : "complete",
                ["features"] = drawing ? "not_applicable" : (snapshot.Warnings ?? []).Any(warning =>
                    warning?.StartsWith("features extraction was unavailable:", StringComparison.OrdinalIgnoreCase) == true ||
                    warning?.StartsWith("Feature detail extraction was unavailable", StringComparison.OrdinalIgnoreCase) == true ||
                    warning?.StartsWith("feature '", StringComparison.OrdinalIgnoreCase) == true ||
                    warning?.StartsWith("expressions for feature '", StringComparison.OrdinalIgnoreCase) == true)
                    ? "partial" : "complete",
                ["assembly"] = assembly ? unresolved > 0 || unavailableReferenceModes > 0 ? "partial" : "complete" : "not_applicable",
                ["metadata"] = nativeOnlyAttributes.Count > 0 || typedAttributePromotion.NativeOnly.Count > 0 ||
                    snapshot.UnassignedDrawingEntities is { Count: > 0 } ? "partial" : "complete",
                ["warnings"] = warnings
            },
            ["native"] = new JsonObject
            {
                ["document_type"] = snapshot.DocumentType,
                ["nxopen_version"] = snapshot.NxOpenVersion,
                ["active_reference_set"] = snapshot.ActiveReferenceSet,
                ["active_arrangement"] = snapshot.ActiveArrangement,
                ["work_part"] = snapshot.WorkPart,
                ["display_part"] = snapshot.DisplayPart,
                ["root_attributes"] = RootAttributes(snapshot.Attributes),
                ["attributes"] = new JsonArray((snapshot.TypedAttributes ?? []).Select(Attribute).ToArray()),
                ["promoted_attribute_properties"] = new JsonArray(typedAttributePromotion.Promoted.Select(PromotedAttribute).ToArray()),
                ["unpromoted_attribute_properties"] = new JsonArray(nativeOnlyAttributes.Concat(typedAttributePromotion.NativeOnly)
                    .Select(NativeOnlyAttributeJson).ToArray()),
                ["attribute_property_coverage"] = new JsonObject
                {
                    ["native_attribute_count"] = nativeAttributeCount,
                    ["native_attribute_property_count"] = nativeAttributeCount - nativeOnlyAttributes.Count,
                    ["native_attribute_native_only_count"] = nativeOnlyAttributes.Count,
                    ["typed_attribute_count"] = snapshot.TypedAttributes?.Count ?? 0,
                    ["typed_attribute_property_count"] = typedAttributePromotion.Promoted.Count,
                    ["typed_attribute_native_only_count"] = typedAttributePromotion.NativeOnly.Count
                },
                ["bodies"] = new JsonArray((snapshot.Bodies ?? []).Select(Body).ToArray()),
                ["expressions"] = new JsonArray(snapshot.Expressions.Select(NativeExpression).ToArray()),
                ["pmi"] = new JsonArray((snapshot.Pmi ?? []).Select(Pmi).ToArray()),
                ["occurrences"] = new JsonArray(snapshot.Occurrences.Select(Occurrence).ToArray()),
                ["drawing_sheets"] = new JsonArray(snapshot.DrawingSheets.Select(Sheet).ToArray())
            }
        };

        if (snapshot.Occurrences.Any(item => item.Bom is not null))
            result["native"]!["bom_views"] = NxBomBuilder.Build(snapshot.Occurrences);
        if (snapshot.Topology is not null)
            result["geometry"]!["topology"] = Topology(snapshot.Topology);
        if (snapshot.License is not null)
            result["native"]!["license"] = License(snapshot.License);

        if (!assembly)
            result["assembly"]!.AsObject().Remove("component_groups");

        if (snapshot.Physical is not null)
        {
            var physical = new JsonObject();
            if (!string.IsNullOrWhiteSpace(snapshot.Physical.Material))
                physical["material"] = new JsonObject { ["name"] = snapshot.Physical.Material, ["normalized_name"] = snapshot.Physical.Material };
            if (snapshot.Physical.MassKg is not null) physical["mass_kg"] = snapshot.Physical.MassKg;
            if (snapshot.Physical.DensityKgM3 is not null) physical["density_kg_m3"] = snapshot.Physical.DensityKgM3;
            if (snapshot.Physical.CenterOfMass is not null) physical["center_of_mass"] = Point(snapshot.Physical.CenterOfMass);
            result["physical"] = physical;
        }

        if (drawing || snapshot.DrawingSheets.Count > 0)
            result["native"]!["drawing_entities"] = new JsonArray((snapshot.DrawingEntities ?? []).Select(DrawingEntity).ToArray());
        if (snapshot.HasOwnGeometry) result["native"]!["has_own_geometry"] = true;
        if (snapshot.UnassignedDrawingEntities is { Count: > 0 } unassigned)
            result["native"]!["unassigned_drawing_entities"] = new JsonArray(unassigned.Select(item => (JsonNode?)new JsonObject
            {
                ["stable_id"] = item.Id, ["type"] = item.Type, ["text"] = item.Text,
                ["properties"] = item.Properties?.DeepClone() ?? new JsonObject()
            }).ToArray());
        if (snapshot.DrawingSheets.Count > 0)
            result["drawings"] = new JsonArray(new JsonObject
            {
                ["stable_id"] = "nx-drawing",
                ["filename"] = snapshot.SourceFilename,
                ["mime_type"] = null,
                ["page_count"] = snapshot.DrawingSheets.Count,
                ["worker_contract_version"] = "nx-drawing-v1",
                ["sections"] = new JsonArray(),
                ["entities"] = new JsonArray((snapshot.DrawingEntities ?? []).Select(DrawingEntity).ToArray())
            });
        return result;
    }

    private static void Validate(NxSnapshot snapshot)
    {
        if (string.IsNullOrWhiteSpace(snapshot.SourceFilename)) throw new InvalidDataException("Source filename is required.");
        var source = NxRelativePath.Normalize(snapshot.SourceFilename);
        if (!string.Equals(source, Path.GetFileName(source), StringComparison.Ordinal) ||
            !Path.GetExtension(source).Equals(".prt", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("NX snapshot source filename must be a portable .prt basename.");
        if (string.IsNullOrWhiteSpace(snapshot.DisplayName)) throw new InvalidDataException("Display name is required.");
        if (string.IsNullOrWhiteSpace(snapshot.Units)) throw new InvalidDataException("Native units are required.");
        if (snapshot.DocumentType is not ("part" or "assembly" or "drawing"))
            throw new InvalidDataException("Document type must be part, assembly, or drawing.");
        if (snapshot.Expressions is null || snapshot.Features is null || snapshot.Occurrences is null || snapshot.DrawingSheets is null)
            throw new InvalidDataException("Required NX snapshot collections cannot be null.");
        if (snapshot.Warnings is not null && snapshot.Warnings.Any(string.IsNullOrWhiteSpace))
            throw new InvalidDataException("NX snapshot warnings cannot be blank.");
        NxAssemblyGraph.Validate(snapshot.Occurrences);
        ValidatePhysical(snapshot.Physical);
        var bodyIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var body in snapshot.Bodies ?? [])
        {
            if (body is null || string.IsNullOrWhiteSpace(body.Id) || !bodyIds.Add(body.Id) || string.IsNullOrWhiteSpace(body.Kind))
                throw new InvalidDataException("NX bodies must have unique identities and a kind.");
            ValidatePhysical(body.Physical);
        }
        foreach (var occurrence in snapshot.Occurrences) ValidatePhysical(occurrence.Physical);
        var featureIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var feature in snapshot.Features)
            if (feature is null || string.IsNullOrWhiteSpace(feature.Id) || !featureIds.Add(feature.Id) || string.IsNullOrWhiteSpace(feature.Type))
                throw new InvalidDataException("NX feature must have an identity and type.");
        foreach (var expression in snapshot.Expressions)
            if (expression is null || string.IsNullOrWhiteSpace(expression.Name) ||
                (expression.Value is { } value && !double.IsFinite(value)))
                throw new InvalidDataException("NX expression must have a name and finite numeric value.");
        foreach (var attribute in (snapshot.TypedAttributes ?? []).Concat(snapshot.Occurrences.SelectMany(item =>
                     (item.TypedAttributes ?? []).Concat(item.PrototypeAttributes ?? []))))
            if (attribute is null || string.IsNullOrWhiteSpace(attribute.Title) || string.IsNullOrWhiteSpace(attribute.ValueType) ||
                (attribute.NumberValue is { } value && !double.IsFinite(value)) || attribute.ArrayIndex is < -1)
                throw new InvalidDataException("NX attribute must have a title and finite numeric value.");
        var pmiIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var pmi in snapshot.Pmi ?? [])
            if (pmi is null || string.IsNullOrWhiteSpace(pmi.Id) || !pmiIds.Add(pmi.Id) || string.IsNullOrWhiteSpace(pmi.Type) ||
                (pmi.Value is { } value && !double.IsFinite(value)))
                throw new InvalidDataException("NX PMI numeric evidence must be finite.");
        var drawingEntityIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entity in snapshot.UnassignedDrawingEntities ?? [])
            if (entity is null || string.IsNullOrWhiteSpace(entity.Id) || !drawingEntityIds.Add(entity.Id) ||
                string.IsNullOrWhiteSpace(entity.Type))
                throw new InvalidDataException("Unassigned drawing evidence requires a unique native identity and type.");
        foreach (var entity in snapshot.DrawingEntities ?? [])
            if (entity is null || string.IsNullOrWhiteSpace(entity.Id) || !drawingEntityIds.Add(entity.Id) || string.IsNullOrWhiteSpace(entity.Type) || entity.Page < 1 ||
                (entity.Value is { } value && !double.IsFinite(value)))
                throw new InvalidDataException("NX drawing numeric evidence must be finite.");
        if (snapshot.Topology is { } topology && new[] { topology.SolidCount, topology.SheetBodyCount, topology.FaceCount, topology.EdgeCount, topology.VertexCount }.Any(value => value < 0))
            throw new InvalidDataException("Topology counts cannot be negative.");
        var pages = new HashSet<int>();
        var sheetIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var sheet in snapshot.DrawingSheets)
            if (sheet is null || string.IsNullOrWhiteSpace(sheet.Id) || !sheetIds.Add(sheet.Id) ||
                string.IsNullOrWhiteSpace(sheet.Name) || sheet.Page < 1 || !pages.Add(sheet.Page) || sheet.ViewCount < 0 ||
                (sheet.WidthMm is { } width && (!double.IsFinite(width) || width <= 0)) ||
                (sheet.HeightMm is { } height && (!double.IsFinite(height) || height <= 0)))
                throw new InvalidDataException("Drawing sheet pages must be unique positive integers.");
        if (pages.Count > 0 && (snapshot.DrawingEntities ?? []).Any(entity => !pages.Contains(entity.Page)))
            throw new InvalidDataException("NX drawing entity references a page without a recorded sheet.");
        if (snapshot.License is { } license)
        {
            if (string.IsNullOrWhiteSpace(license.Status) || license.Features is null || license.ReservedFeatures is null ||
                license.Features.Any(feature => feature is null || string.IsNullOrWhiteSpace(feature.Name)) ||
                license.ReservedFeatures.Any(string.IsNullOrWhiteSpace) ||
                license.Features.Select(feature => feature.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != license.Features.Count ||
                license.ReservedFeatures.Distinct(StringComparer.OrdinalIgnoreCase).Count() != license.ReservedFeatures.Count)
                throw new InvalidDataException("NX license evidence contains invalid or duplicate feature names.");
        }
    }

    private static void ValidatePhysical(NxPhysical? physical)
    {
        if (physical is null) return;
        foreach (var value in new[] { physical.VolumeMm3, physical.SurfaceAreaMm2, physical.MassKg, physical.DensityKgM3 })
            if (value is { } number && (!double.IsFinite(number) || number < 0))
                throw new InvalidDataException("NX physical evidence must be finite and non-negative.");
        if (physical.CenterOfMass is { } center && !Finite(center))
            throw new InvalidDataException("NX center of mass must be finite.");
        if (physical.Bounds is { } bounds && (bounds.Min is null || bounds.Max is null ||
            !Finite(bounds.Min) || !Finite(bounds.Max) || bounds.Min.XMm > bounds.Max.XMm ||
            bounds.Min.YMm > bounds.Max.YMm || bounds.Min.ZMm > bounds.Max.ZMm || !Finite(bounds.Size) || !Finite(bounds.Center)))
            throw new InvalidDataException("NX bounds must be finite and ordered.");
    }

    private static bool Finite(Point3 point) => double.IsFinite(point.XMm) && double.IsFinite(point.YMm) && double.IsFinite(point.ZMm);

    private static JsonObject License(NxLicenseEvidence license)
    {
        return new JsonObject
        {
            ["status"] = license.Status,
            ["features"] = new JsonArray(license.Features.Select(feature => (JsonNode?)new JsonObject
            {
                ["name"] = feature.Name,
                ["present"] = feature.Present,
                ["checked_out"] = feature.CheckedOut,
                ["reserved_in_adapter"] = feature.ReservedInAdapter
            }).ToArray()),
            ["reserved_features"] = new JsonArray(license.ReservedFeatures
                .Select(feature => (JsonNode?)JsonValue.Create(feature)).ToArray())
        };
    }

    private static IReadOnlyList<NativeOnlyAttribute> PromoteRootAttributes(IReadOnlyDictionary<string, JsonNode?>? attributes,
        JsonObject properties, IReadOnlySet<string> reservedPropertyNames, JsonArray warnings)
    {
        if (attributes is null) return [];
        var nativeOnly = new List<NativeOnlyAttribute>();
        foreach (var group in attributes.GroupBy(pair => pair.Key.Trim(), StringComparer.OrdinalIgnoreCase))
        {
            var pair = group.First();
            if (group.Skip(1).Any())
            {
                nativeOnly.AddRange(group.Select(item => new NativeOnlyAttribute("root", item.Key, null,
                    "duplicate_title", null, null)));
                warnings.Add($"Native attribute '{pair.Key}' has multiple case-insensitive or whitespace-normalized names and remains native evidence.");
                continue;
            }
            if (string.IsNullOrWhiteSpace(pair.Key))
            {
                nativeOnly.Add(new NativeOnlyAttribute("root", pair.Key, null, "invalid_title", null, null));
                warnings.Add("Native attribute has a blank title and remains native evidence.");
                continue;
            }
            if (!string.Equals(pair.Key, pair.Key.Trim(), StringComparison.Ordinal))
            {
                nativeOnly.Add(new NativeOnlyAttribute("root", pair.Key, null, "noncanonical_title", null, null));
                warnings.Add($"Native attribute '{pair.Key}' has leading or trailing whitespace and remains native evidence.");
                continue;
            }
            if (properties.Any(property => property.Key.Equals(pair.Key, StringComparison.OrdinalIgnoreCase)))
            {
                var reason = reservedPropertyNames.Contains(pair.Key) ? "reserved_property_collision" : "property_name_collision";
                nativeOnly.Add(new NativeOnlyAttribute("root", pair.Key, null, reason, null, null));
                warnings.Add($"Native attribute '{pair.Key}' conflicts with a normalized metadata property; raw snapshot retains it.");
                continue;
            }
            properties[pair.Key] = CopyScalar(pair.Value);
        }
        return nativeOnly;
    }

    private static TypedAttributePromotion PromoteTypedAttributes(IReadOnlyList<NxAttribute>? attributes, JsonObject properties,
        JsonArray warnings)
    {
        if (attributes is null) return new([], []);
        var promoted = new List<PromotedNxAttribute>();
        var nativeOnly = new List<NativeOnlyAttribute>();
        foreach (var group in attributes.GroupBy(attribute => attribute.Title.Trim(), StringComparer.OrdinalIgnoreCase))
        {
            var attribute = group.First();
            if (group.Any(item => item.IsArray || item.ArrayIndex is >= 0))
            {
                var entries = group.OrderBy(item => item.ArrayIndex).ToArray();
                var values = entries.Select(TypedAttributeValue).ToArray();
                if (entries.Select((item, index) => item.ArrayIndex == index).All(value => value) &&
                    (values.All(value => value is JsonValue scalar && scalar.TryGetValue<string>(out _)) ||
                     values.All(value => value is JsonValue scalar && (scalar.TryGetValue<double>(out _) || scalar.TryGetValue<int>(out _)))) &&
                    entries.All(item => item.Category == attribute.Category && item.Unit == attribute.Unit) &&
                    string.Equals(attribute.Title, attribute.Title.Trim(), StringComparison.Ordinal) &&
                    !properties.Any(pair => pair.Key.Equals(attribute.Title, StringComparison.OrdinalIgnoreCase)))
                {
                    properties[attribute.Title] = new JsonArray(values);
                    promoted.AddRange(entries.Select(item => new PromotedNxAttribute(item.Title, item.ValueType, item.Unit, item.Category)));
                }
                else
                {
                    nativeOnly.AddRange(entries.Select(item => new NativeOnlyAttribute("typed", item.Title, item.ValueType,
                        "ambiguous_array", item.Unit, item.Category)));
                    warnings.Add($"Typed NX array '{attribute.Title}' has ambiguous indices or values and remains native evidence.");
                }
                continue;
            }
            if (group.Skip(1).Any())
            {
                nativeOnly.AddRange(group.Select(item => new NativeOnlyAttribute("typed", item.Title, item.ValueType,
                    "duplicate_title", item.Unit, item.Category)));
                warnings.Add($"Typed NX attribute '{attribute.Title}' has multiple values and remains native evidence.");
                continue;
            }
            if (!string.Equals(attribute.Title, attribute.Title.Trim(), StringComparison.Ordinal))
            {
                nativeOnly.Add(new NativeOnlyAttribute("typed", attribute.Title, attribute.ValueType,
                    "noncanonical_title", attribute.Unit, attribute.Category));
                warnings.Add($"Typed NX attribute '{attribute.Title}' has leading or trailing whitespace and remains native evidence.");
                continue;
            }
            if (properties.Any(pair => pair.Key.Equals(attribute.Title, StringComparison.OrdinalIgnoreCase)))
            {
                nativeOnly.Add(new NativeOnlyAttribute("typed", attribute.Title, attribute.ValueType,
                    "property_name_collision", attribute.Unit, attribute.Category));
                warnings.Add($"Typed NX attribute '{attribute.Title}' conflicts with a normalized property and remains native evidence.");
                continue;
            }
            var value = TypedAttributeValue(attribute);
            if (value is null)
            {
                nativeOnly.Add(new NativeOnlyAttribute("typed", attribute.Title, attribute.ValueType,
                    "unsupported_scalar_value", attribute.Unit, attribute.Category));
                warnings.Add($"Typed NX attribute '{attribute.Title}' has no supported scalar value and remains native evidence.");
                continue;
            }
            properties[attribute.Title] = value;
            promoted.Add(new PromotedNxAttribute(attribute.Title, attribute.ValueType, attribute.Unit, attribute.Category));
        }
        return new(promoted, nativeOnly);
    }

    private static JsonNode? TypedAttributeValue(NxAttribute attribute) =>
        attribute.ValueType.Trim().ToLowerInvariant() switch
        {
            "string" or "reference" or "time" when attribute.StringValue is not null =>
                JsonValue.Create(attribute.StringValue),
            "real" or "number" when attribute.NumberValue is not null =>
                JsonValue.Create(attribute.NumberValue.Value),
            "integer" when attribute.IntegerValue is not null => JsonValue.Create(attribute.IntegerValue.Value),
            "boolean" when attribute.BooleanValue is not null => JsonValue.Create(attribute.BooleanValue.Value),
            _ => null
        };

    private sealed record PromotedNxAttribute(string Property, string ValueType, string? Unit, string? Category);
    private sealed record NativeOnlyAttribute(string Source, string Title, string? ValueType, string Reason, string? Unit, string? Category);
    private sealed record TypedAttributePromotion(IReadOnlyList<PromotedNxAttribute> Promoted, IReadOnlyList<NativeOnlyAttribute> NativeOnly);

    private static bool IsResolved(string state) => state.Equals("loaded", StringComparison.OrdinalIgnoreCase) || state.Equals("resolved", StringComparison.OrdinalIgnoreCase);
    private static JsonObject Point(Point3 p) => new() { ["x_mm"] = p.XMm, ["y_mm"] = p.YMm, ["z_mm"] = p.ZMm };
    private static JsonObject Box(Bounds3? b) => new() { ["x_mm"] = Math.Max(0, b?.Size.XMm ?? 0), ["y_mm"] = Math.Max(0, b?.Size.YMm ?? 0), ["z_mm"] = Math.Max(0, b?.Size.ZMm ?? 0) };
    private static JsonObject Topology(NxTopology x) => new() { ["solid_count"] = x.SolidCount, ["shell_count"] = x.SheetBodyCount, ["face_count"] = x.FaceCount, ["edge_count"] = x.EdgeCount, ["vertex_count"] = x.VertexCount };
    private static string? FeatureKey(string value) => value.ToLowerInvariant() switch { var x when x.Contains("hole") => "hole", var x when x.Contains("fillet") || x.Contains("blend") => "fillet", var x when x.Contains("chamfer") => "chamfer", var x when x.Contains("extrude") => "extrusion", var x when x.Contains("revolve") => "revolution", var x when x.Contains("pattern") || x.Contains("instance") => "pattern", var x when x.Contains("thread") => "thread", var x when x.Contains("pocket") => "pocket", _ => null };
    private static string FeatureType(string value) => FeatureKey(value) switch
    {
        "hole" => "HOLE", "fillet" => "FILLET", "chamfer" => "CHAMFER", "extrusion" => "EXTRUSION",
        "revolution" => "REVOLVE", "pattern" => "PATTERN", "thread" => "THREAD", "pocket" => "POCKET",
        _ => value.ToLowerInvariant() switch
        {
            var x when x.Contains("sketch") => "SKETCH", var x when x.Contains("shell") => "SHELL",
            var x when x.Contains("loft") || x.Contains("thru_curves") => "LOFT", var x when x.Contains("sweep") || x.Contains("swept") => "SWEEP",
            var x when x.Contains("draft") || x.Contains("taper") => "DRAFT", var x when x.Contains("boolean") || x.Contains("unite") || x.Contains("subtract") || x.Contains("intersect") => "BOOLEAN",
            var x when x.Contains("boss") => "BOSS", var x when x.Contains("slot") => "SLOT", _ => "UNKNOWN_FEATURE"
        }
    };
    private static JsonObject Feature(NxFeature x) => new() { ["persistent_id"] = x.Id, ["name"] = x.Name, ["type"] = FeatureType(x.Type), ["properties"] = NxPropertyResolver.FeatureProperties(x) };
    private static JsonObject Expression(NxExpression x) => new() { ["name"] = x.Name, ["display_name"] = x.Name, ["value"] = x.Value, ["unit"] = x.Unit, ["expression"] = x.Formula, ["is_key"] = false, ["is_user"] = x.IsUserExpression, ["native_name"] = x.Name };
    private static JsonObject NativeExpression(NxExpression x) => new() { ["name"] = x.Name, ["formula"] = x.Formula, ["value"] = x.Value, ["unit"] = x.Unit, ["value_type"] = x.ValueType, ["text_value"] = x.TextValue, ["boolean_value"] = x.BooleanValue, ["description"] = x.Description };
    private static string DependencyStatus(string state) => state.ToLowerInvariant() switch { "loaded" or "resolved" => "resolved", "missing" => "missing", _ => "unresolved" };
    private static JsonArray ComponentGroups(IReadOnlyList<NxOccurrence> occurrences) => new(occurrences
        .GroupBy(item => new ComponentGroupKey(item.ParentId, item.PrototypeId, item.PrototypePath, item.PartNumber, item.Revision,
            item.ReferenceSet, item.Arrangement, item.LoadState, item.Suppressed, item.Visible,
            item.ReferenceOnly, item.Substitute, item.DocumentKind, item.RepresentationMode, item.PositionStatus))
        .Select(group => new JsonObject
        {
            ["parent_occurrence_id"] = group.Key.ParentId,
            ["native_prototype_id"] = group.Key.PrototypeId,
            ["prototype_path"] = group.Key.PrototypePath,
            ["part_number"] = group.Key.PartNumber,
            ["revision"] = group.Key.Revision,
            ["reference_set"] = group.Key.ReferenceSet,
            ["configuration"] = group.Key.Arrangement,
            ["load_state"] = group.Key.LoadState,
            ["suppressed"] = group.Key.Suppressed,
            ["visible"] = group.Key.Visible,
            ["reference"] = group.Key.ReferenceOnly,
            ["substitute"] = group.Key.Substitute,
            ["document_kind"] = group.Key.DocumentKind,
            ["representation_mode"] = group.Key.RepresentationMode,
            ["position_status"] = group.Key.PositionStatus,
            ["quantity"] = group.Count(),
            ["occurrence_ids"] = new JsonArray(group.Select(item => (JsonNode?)JsonValue.Create(item.Id)).ToArray())
        }).ToArray());
    private static JsonObject Component(NxOccurrence x)
    {
        var result = new JsonObject { ["occurrence_id"] = x.Id, ["parent_occurrence_id"] = x.ParentId, ["name"] = x.Name, ["part_number"] = x.PartNumber, ["revision"] = x.Revision, ["quantity"] = 1, ["bom_structure"] = x.ReferenceOnly is null ? null : x.ReferenceOnly == true ? "REFERENCE" : "NORMAL", ["suppressed"] = x.Suppressed, ["visible"] = x.Visible, ["reference"] = x.ReferenceOnly, ["substitute"] = x.Substitute, ["configuration"] = x.Arrangement, ["reference_set"] = x.ReferenceSet, ["native_prototype_id"] = x.PrototypeId, ["dependency_status"] = DependencyStatus(x.LoadState), ["dependency_document"] = x.PrototypePath, ["dependency_external"] = false, ["material"] = x.Physical?.Material, ["mass_kg"] = x.Physical?.MassKg };
        result["description"] = x.Description;
        if (x.Bom is { } bom)
        {
            if (bom.QuantityType == "Integer" && bom.Quantity is >= 0 and <= int.MaxValue && bom.Quantity == Math.Truncate(bom.Quantity.Value))
                result["quantity"] = (int)bom.Quantity.Value;
            if (bom.Structure is not null) result["bom_structure"] = bom.Structure;
            if (bom.Excluded == true) result["is_bom_occurrence"] = false;
        }
        if (!x.IncludedInReferenceSet) result["is_bom_occurrence"] = false;
        if (!string.IsNullOrWhiteSpace(x.LoadDiagnostic)) result["load_diagnostic"] = x.LoadDiagnostic;
        if (x.SiblingOrder is not null) result["occurrence_order"] = x.SiblingOrder;
        if (!string.IsNullOrWhiteSpace(x.RepresentationMode)) result["representation_mode"] = x.RepresentationMode;
        if (!string.IsNullOrWhiteSpace(x.PositionStatus)) result["position_status"] = x.PositionStatus;
        return result;
    }
    private static JsonObject Occurrence(NxOccurrence x)
    {
        var result = new JsonObject { ["id"] = x.Id, ["name"] = x.Name, ["prototype_id"] = x.PrototypeId, ["parent_id"] = x.ParentId, ["prototype_path"] = x.PrototypePath, ["document_kind"] = x.DocumentKind, ["transform"] = new JsonArray(x.Transform.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray()), ["suppressed"] = x.Suppressed, ["visible"] = x.Visible, ["load_state"] = x.LoadState, ["reference_set"] = x.ReferenceSet, ["arrangement"] = x.Arrangement, ["attributes"] = x.Attributes is null ? new JsonObject() : new JsonObject(x.Attributes.Select(p => KeyValuePair.Create(p.Key, CopyScalar(p.Value)))), ["typed_attributes"] = new JsonArray((x.TypedAttributes ?? []).Select(Attribute).ToArray()), ["physical"] = x.Physical is null ? null : NativePhysical(x.Physical) };
        result["part_number"] = x.PartNumber;
        result["revision"] = x.Revision;
        result["description"] = x.Description;
        result["reference_only"] = x.ReferenceOnly;
        if (!x.IncludedInReferenceSet) result["included_in_reference_set"] = false;
        result["substitute"] = x.Substitute;
        result["prototype_attributes"] = new JsonArray((x.PrototypeAttributes ?? []).Select(Attribute).ToArray());
        if (x.OwnPhysical is not null) result["own_physical"] = NativePhysical(x.OwnPhysical);
        if (x.Bom is not null) result["bom"] = System.Text.Json.JsonSerializer.SerializeToNode(x.Bom,
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        if (x.Color is not null) result["color"] = new JsonArray(x.Color.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray());
        if (x.HasOwnGeometry) result["has_own_geometry"] = true;
        if (x.SiblingOrder is not null) result["sibling_order"] = x.SiblingOrder;
        if (!string.IsNullOrWhiteSpace(x.LoadDiagnostic)) result["load_diagnostic"] = x.LoadDiagnostic;
        if (!string.IsNullOrWhiteSpace(x.RepresentationMode)) result["representation_mode"] = x.RepresentationMode;
        if (!string.IsNullOrWhiteSpace(x.PositionStatus)) result["position_status"] = x.PositionStatus;
        return result;
    }
    private static JsonObject RootAttributes(IReadOnlyDictionary<string, JsonNode?>? attributes) => attributes is null
        ? new JsonObject()
        : new JsonObject(attributes.Select(pair => KeyValuePair.Create(pair.Key, pair.Value?.DeepClone())));
    private static JsonObject Sheet(NxDrawingSheet x) => new() { ["id"] = x.Id, ["name"] = x.Name, ["page"] = x.Page, ["width_mm"] = x.WidthMm, ["height_mm"] = x.HeightMm, ["view_count"] = x.ViewCount, ["title_block_attributes"] = x.TitleBlockAttributes is null ? new JsonObject() : new JsonObject(x.TitleBlockAttributes.Select(p => KeyValuePair.Create(p.Key, CopyScalar(p.Value)))) };
    private static JsonObject Attribute(NxAttribute x) => new() { ["title"] = x.Title, ["value_type"] = x.ValueType, ["string_value"] = x.StringValue, ["number_value"] = x.NumberValue, ["integer_value"] = x.IntegerValue, ["boolean_value"] = x.BooleanValue, ["unit"] = x.Unit, ["category"] = x.Category, ["array_index"] = x.ArrayIndex, ["is_array"] = x.IsArray };
    private static JsonObject PromotedAttribute(PromotedNxAttribute x) => new() { ["property"] = x.Property, ["value_type"] = x.ValueType, ["unit"] = x.Unit, ["category"] = x.Category };
    private static JsonObject NativeOnlyAttributeJson(NativeOnlyAttribute x) => new() { ["source"] = x.Source, ["title"] = x.Title, ["value_type"] = x.ValueType, ["reason"] = x.Reason, ["unit"] = x.Unit, ["category"] = x.Category };
    private static JsonObject NativePhysical(NxPhysical x) => new() { ["volume_mm3"] = x.VolumeMm3, ["surface_area_mm2"] = x.SurfaceAreaMm2, ["mass_kg"] = x.MassKg, ["density_kg_m3"] = x.DensityKgM3, ["material"] = x.Material, ["bounds"] = x.Bounds is null ? null : new JsonObject { ["min"] = Point(x.Bounds.Min), ["max"] = Point(x.Bounds.Max) }, ["center_of_mass"] = x.CenterOfMass is null ? null : Point(x.CenterOfMass) };
    private static JsonObject Body(NxBody x) => new() { ["id"] = x.Id, ["name"] = x.Name, ["kind"] = x.Kind, ["visible"] = x.Visible, ["layer_visible"] = x.LayerVisible, ["physical"] = x.Physical is null ? null : NativePhysical(x.Physical) };
    private static JsonObject Pmi(NxPmiEntity x) => new() { ["id"] = x.Id, ["type"] = x.Type, ["text"] = x.Text, ["value"] = x.Value, ["unit"] = x.Unit, ["properties"] = x.Properties?.DeepClone() ?? new JsonObject() };
    private static JsonObject DrawingEntity(NxDrawingEntity x)
    {
        var result = NxDrawingProperties.Normalize(x);
        result["type"] = NormalizedDrawingType(x.Type);
        return result;
    }
    private static string NormalizedDrawingType(string value) => value.Trim().ToUpperInvariant() switch
    {
        "DIMENSION" => "DIMENSION", "TOLERANCE" => "TOLERANCE",
        "ANNOTATION" or "NOTE" or "TITLE_BLOCK_CELL" => "ANNOTATION",
        "VIEW" => "VIEW", "GDT" => "GDT", "WELD" => "WELD", "FINISH" => "FINISH",
        "BALLOON" => "BALLOON", "CENTERLINE" => "CENTERLINE", "CENTER_MARK" => "CENTER_MARK",
        "COSMETIC" => "COSMETIC", _ => "UNKNOWN_ENTITY"
    };
    private sealed record ComponentGroupKey(string? ParentId, string PrototypeId, string? PrototypePath, string? PartNumber, string? Revision,
        string? ReferenceSet, string? Arrangement, string LoadState, bool Suppressed, bool Visible,
        bool? ReferenceOnly, bool? Substitute, string? DocumentKind, string? RepresentationMode, string? PositionStatus);
    private static JsonNode? CopyScalar(JsonNode? value) => value is JsonValue ? value.DeepClone() : value is JsonArray a && a.All(x => x is JsonValue) ? a.DeepClone() : JsonValue.Create(value?.ToJsonString());
}


