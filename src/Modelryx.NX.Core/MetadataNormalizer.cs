using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;

namespace Modelryx.NX.Core;

/// <summary>
/// Writes PartMetadata 2.0. What NX did not say is left out, never sent as zero or null.
/// Lengths are in mm, angles in degrees and mass in kg.
/// </summary>
public sealed class MetadataNormalizer
{
    public const string SchemaVersion = "2.0";
    private const int MaxAnnotations = 5000;
    private const int MaxNativeBytes = 256 * 1024;

    public JsonObject Normalize(NxSnapshot snapshot)
    {
        snapshot = NxPropertyResolver.ResolveIdentity(snapshot);
        Validate(snapshot);
        var assembly = snapshot.DocumentType == "assembly";
        var drawing = snapshot.DocumentType == "drawing";
        var physical = snapshot.Physical;
        var bounds = physical?.Bounds;
        var unassigned = snapshot.UnassignedDrawingEntities?.Count ?? 0;
        var unresolved = snapshot.Occurrences.Count(item => !AssemblyMetadata.IsResolved(item.LoadState));
        var unknownModes = assembly ? snapshot.Occurrences.Count(item => item.ReferenceOnly is null || item.Substitute is null) : 0;
        var measured = bounds is not null && physical!.VolumeMm3 is not null && physical.SurfaceAreaMm2 is not null;
        var attributes = NxAttributeProperties.Promote(snapshot.Attributes, snapshot.TypedAttributes);
        var native = Native(snapshot, attributes);

        var texts = new List<string>(snapshot.Warnings ?? []);
        if (unassigned > 0)
            texts.Add($"{unassigned} drawing annotation(s) lack a verified sheet association and remain native-only evidence.");
        if (unresolved > 0) texts.Add($"{unresolved} NX occurrence(s) have an unresolved or unloaded prototype.");
        if (unknownModes > 0) texts.Add($"Reference-only or substitute mode was unavailable for {unknownModes} NX occurrence(s).");
        if (!drawing && physical is null) texts.Add("NX physical properties were unavailable.");
        else if (!drawing && !measured) texts.Add("The size, volume or surface area of the NX geometry is missing.");
        if (snapshot.Pmi?.Count > MaxAnnotations)
            texts.Add($"The PMI list was limited to {MaxAnnotations} entries. The native snapshot has all records.");
        texts.AddRange(attributes.Warnings);
        if (Encoding.UTF8.GetByteCount(native.ToJsonString()) > MaxNativeBytes)
        {
            texts.Add("The diagnostic data was too large and left out. The native snapshot still has it.");
            native = new JsonObject { ["document_type"] = snapshot.DocumentType };
        }
        var warnings = texts.Select(MetadataJson.Warning).ToArray();
        bool Warned(string section) => warnings.Any(item => item["section"]?.GetValue<string>() == section);

        var sections = new JsonObject
        {
            ["geometry"] = Status(drawing ? "not_applicable" : physical is null ? "unavailable" : measured ? "complete" : "partial"),
            ["physical"] = Status(drawing ? "not_applicable" : physical?.MassKg is null || physical.DensityKgM3 is null ? "partial" : "complete"),
            ["features"] = Status(drawing ? "not_applicable" : Warned("features") ? "partial" : "complete"),
            ["assembly"] = Status(!assembly ? "not_applicable" : unresolved > 0 || unknownModes > 0 ? "partial" : "complete"),
            ["properties"] = Status(attributes.RootOnly.Count > 0 || attributes.TypedOnly.Count > 0 ? "partial" : "complete")
        };
        // The worker does not read every kind of annotation, so it only says when something is missing.
        if (unassigned > 0 || snapshot.DrawingSheets.Count > 0 && Warned("drawings")) sections["drawings"] = Status("partial");
        if (Warned("pmi")) sections["pmi"] = Status("partial");

        return MetadataJson.Filled(new JsonObject
        {
            ["schema"] = "modelryx.part-metadata",
            ["schema_version"] = SchemaVersion,
            ["source"] = new JsonObject
            {
                ["system"] = "siemens_nx",
                ["system_version"] = MetadataJson.Cut(snapshot.SystemVersion),
                ["worker"] = "modelryx-nx-worker",
                ["worker_version"] = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "0.1.0",
                ["extracted_at"] = DateTimeOffset.UtcNow.ToString("O"),
                ["native_units"] = MetadataJson.Cut(snapshot.Units, 40)
            },
            ["identity"] = new JsonObject
            {
                ["name"] = MetadataJson.Cut(snapshot.DisplayName, 2000),
                ["display_name"] = MetadataJson.Cut(snapshot.DisplayName, 4000),
                ["description"] = MetadataJson.Cut(snapshot.Description, 4000),
                ["kind"] = snapshot.DocumentType,
                ["part_number"] = MetadataJson.Cut(snapshot.PartNumber),
                ["revision"] = MetadataJson.Cut(snapshot.Revision)
            },
            ["configurations"] = new JsonArray(Configuration("arrangement", snapshot.ActiveArrangement),
                Configuration("reference_set", snapshot.ActiveReferenceSet)),
            ["geometry"] = drawing || bounds is null ? null : new JsonObject
            {
                ["bounding_box"] = Point(new Point3(bounds.Size.XMm, bounds.Size.YMm, bounds.Size.ZMm)),
                ["center"] = Point(bounds.Center),
                ["volume_mm3"] = physical!.VolumeMm3,
                ["surface_area_mm2"] = physical.SurfaceAreaMm2,
                ["topology"] = snapshot.Topology is { } topology ? Topology(topology) : null
            },
            ["physical"] = drawing || physical is null ? null : new JsonObject
            {
                ["material"] = new JsonObject { ["name"] = MetadataJson.Cut(physical.Material) },
                ["mass_kg"] = physical.MassKg,
                ["density_kg_m3"] = physical.DensityKgM3,
                ["center_of_mass"] = physical.CenterOfMass is { } center ? Point(center) : null
            },
            ["features"] = snapshot.Features.Count == 0 ? null : new JsonObject
            {
                ["source"] = "history", ["items"] = MetadataJson.Array(snapshot.Features, Feature)
            },
            ["parameters"] = MetadataJson.Array(snapshot.Expressions, Expression),
            ["pmi"] = MetadataJson.Array((snapshot.Pmi ?? []).Take(MaxAnnotations), AnnotationMetadata.Pmi),
            ["drawings"] = snapshot.DrawingSheets.Count == 0 ? null : new JsonArray(Drawing(snapshot)),
            ["assembly"] = snapshot.Occurrences.Count == 0 ? null : AssemblyMetadata.Build(snapshot.Occurrences),
            ["properties"] = attributes.Properties,
            ["native"] = native
        }, new JsonObject
        {
            // Always there, also when it is empty.
            ["quality"] = new JsonObject { ["sections"] = sections, ["warnings"] = new JsonArray(warnings) }
        });
    }

    private static JsonObject Status(string value) => new() { ["status"] = value };

    private static JsonObject? Configuration(string kind, string? active) => string.IsNullOrWhiteSpace(active) ? null
        : new JsonObject { ["kind"] = kind, ["active"] = MetadataJson.Cut(active) };

    private static JsonObject Feature(NxFeature value) => new()
    {
        ["id"] = MetadataJson.Cut(value.Id, 2000),
        ["name"] = MetadataJson.Cut(value.Name),
        ["type"] = FeatureType(value.Type),
        ["operation"] = FeatureKey(value.Type) is "hole" or "pocket" || value.Type.Contains("slot", StringComparison.OrdinalIgnoreCase) ? "cut"
            : value.Type.Contains("boss", StringComparison.OrdinalIgnoreCase) ? "add" : null,
        ["suppressed"] = value.Suppressed,
        ["native_type"] = MetadataJson.Cut(value.Type),
        ["properties"] = MetadataJson.Properties(NxFeatureProperties.Normalize(value))
    };

    private static JsonObject Expression(NxExpression value)
    {
        var result = new JsonObject
        {
            ["name"] = MetadataJson.Cut(value.Name, 2000),
            ["text"] = MetadataJson.Cut(value.TextValue ?? value.BooleanValue switch { true => "true", false => "false", null => null }, 4000),
            ["expression"] = MetadataJson.Cut(value.Formula, 4000),
            ["role"] = value.IsUserExpression ? "user" : "model"
        };
        MetadataJson.Measure(result, value.Value, value.Unit);
        return result;
    }

    private static JsonObject Drawing(NxSnapshot snapshot)
    {
        var title = new JsonObject();
        // A field that differs between sheets has no value for the whole drawing. The cells are entities of their own sheet.
        foreach (var field in snapshot.DrawingSheets.SelectMany(sheet => sheet.TitleBlockAttributes ?? new Dictionary<string, JsonNode?>())
                     .Where(pair => !string.IsNullOrWhiteSpace(pair.Value?.ToString())).GroupBy(pair => pair.Key, pair => pair.Value!.ToString()))
            if (field.Distinct(StringComparer.Ordinal).Count() == 1) title[field.Key] = MetadataJson.Cut(field.First(), 4000);
        return new JsonObject
        {
            ["id"] = "nx-drawing",
            ["filename"] = MetadataJson.Cut(snapshot.SourceFilename),
            ["page_count"] = snapshot.DrawingSheets.Count,
            ["sheets"] = MetadataJson.Array(snapshot.DrawingSheets, sheet => new JsonObject
            {
                ["id"] = MetadataJson.Cut(sheet.Id, 2000), ["name"] = MetadataJson.Cut(sheet.Name), ["page"] = sheet.Page,
                ["width_mm"] = sheet.WidthMm, ["height_mm"] = sheet.HeightMm, ["view_count"] = sheet.ViewCount
            }),
            ["title_block"] = title,
            ["entities"] = MetadataJson.Array(snapshot.DrawingEntities ?? [], AnnotationMetadata.DrawingEntity),
            ["tolerances_complete"] = AnnotationMetadata.TolerancesComplete(snapshot)
        };
    }

    /// <summary>For diagnosis only. The server does not read it, and the native snapshot has every record.</summary>
    private static JsonObject Native(NxSnapshot snapshot, NxAttributePromotion attributes)
    {
        var rootCount = snapshot.Attributes?.Count ?? 0;
        return new JsonObject
        {
            ["document_type"] = snapshot.DocumentType,
            ["nxopen_version"] = snapshot.NxOpenVersion,
            ["work_part"] = snapshot.WorkPart,
            ["display_part"] = snapshot.DisplayPart,
            ["license"] = snapshot.License is { } license ? License(license) : null,
            ["has_own_geometry"] = snapshot.HasOwnGeometry ? true : null,
            ["bom_policy"] = snapshot.Occurrences.Any(item => item.Bom is not null) ? NxBomBuilder.Policy : null,
            ["bodies"] = MetadataJson.Array(snapshot.Bodies ?? [], Body),
            // The contract has no unit for a custom property, so the types and units are here.
            ["promoted_attribute_properties"] = MetadataJson.Array(attributes.Promoted, PromotedAttribute),
            ["unpromoted_attribute_properties"] = MetadataJson.Array(attributes.RootOnly.Concat(attributes.TypedOnly), NativeOnlyAttributeJson),
            ["attribute_property_coverage"] = new JsonObject
            {
                ["native_attribute_count"] = rootCount,
                ["native_attribute_property_count"] = rootCount - attributes.RootOnly.Count,
                ["native_attribute_native_only_count"] = attributes.RootOnly.Count,
                ["typed_attribute_count"] = snapshot.TypedAttributes?.Count ?? 0,
                ["typed_attribute_property_count"] = attributes.Promoted.Count,
                ["typed_attribute_native_only_count"] = attributes.TypedOnly.Count
            },
            ["unassigned_drawing_entities"] = MetadataJson.Array(snapshot.UnassignedDrawingEntities ?? [], item => new JsonObject
            {
                ["id"] = item.Id, ["type"] = item.Type, ["text"] = item.Text, ["properties"] = item.Properties?.DeepClone()
            })
        };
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

    private static JsonObject Point(Point3 p) => new() { ["x_mm"] = p.XMm, ["y_mm"] = p.YMm, ["z_mm"] = p.ZMm };
    private static JsonObject Topology(NxTopology x) => new() { ["solid_count"] = x.SolidCount, ["sheet_body_count"] = x.SheetBodyCount, ["face_count"] = x.FaceCount, ["edge_count"] = x.EdgeCount, ["vertex_count"] = x.VertexCount };
    private static string? FeatureKey(string value) => value.ToLowerInvariant() switch
    {
        var x when x.Contains("hole") => "hole", var x when x.Contains("fillet") || x.Contains("blend") => "fillet",
        var x when x.Contains("chamfer") => "chamfer", var x when x.Contains("extrude") => "extrusion", var x when x.Contains("revolve") => "revolution",
        var x when x.Contains("pattern") || x.Contains("instance") => "pattern", var x when x.Contains("thread") => "thread", var x when x.Contains("pocket") => "pocket",
        _ => null
    };
    private static string FeatureType(string value) => FeatureKey(value) switch
    {
        "hole" => "HOLE", "fillet" => "FILLET", "chamfer" => "CHAMFER", "extrusion" => "EXTRUSION",
        "revolution" => "REVOLUTION", "pattern" => "PATTERN", "thread" => "THREAD", "pocket" => "EXTRUSION",
        _ => value.ToLowerInvariant() switch
        {
            var x when x.Contains("sketch") => "SKETCH", var x when x.Contains("shell") => "SHELL",
            var x when x.Contains("loft") || x.Contains("thru_curves") => "LOFT", var x when x.Contains("sweep") || x.Contains("swept") => "SWEEP",
            var x when x.Contains("draft") || x.Contains("taper") => "DRAFT", var x when x.Contains("boolean") || x.Contains("unite") || x.Contains("subtract") || x.Contains("intersect") => "BOOLEAN",
            var x when x.Contains("boss") => "BOSS", var x when x.Contains("slot") => "SLOT", _ => "OTHER"
        }
    };
    private static JsonObject PromotedAttribute(PromotedNxAttribute x) => new() { ["property"] = x.Property, ["value_type"] = x.ValueType, ["unit"] = x.Unit, ["category"] = x.Category };
    private static JsonObject NativeOnlyAttributeJson(NativeOnlyAttribute x) => new() { ["source"] = x.Source, ["title"] = x.Title, ["value_type"] = x.ValueType, ["reason"] = x.Reason, ["unit"] = x.Unit, ["category"] = x.Category };
    private static JsonObject NativePhysical(NxPhysical x) => new() { ["volume_mm3"] = x.VolumeMm3, ["surface_area_mm2"] = x.SurfaceAreaMm2, ["mass_kg"] = x.MassKg, ["density_kg_m3"] = x.DensityKgM3, ["material"] = x.Material, ["bounds"] = x.Bounds is null ? null : new JsonObject { ["min"] = Point(x.Bounds.Min), ["max"] = Point(x.Bounds.Max) }, ["center_of_mass"] = x.CenterOfMass is null ? null : Point(x.CenterOfMass) };
    private static JsonObject Body(NxBody x) => new() { ["id"] = x.Id, ["name"] = x.Name, ["kind"] = x.Kind, ["visible"] = x.Visible, ["layer_visible"] = x.LayerVisible, ["physical"] = x.Physical is null ? null : NativePhysical(x.Physical) };
}
