using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Modelryx.NX.Core;

/// <summary>Annotations of the model (PMI) and of the drawing as PartMetadata 2.0 records.</summary>
internal static class AnnotationMetadata
{
    public static JsonObject Pmi(NxPmiEntity source)
    {
        var native = source.Properties;
        var type = PmiType(source.Type);
        var result = new JsonObject
        {
            ["id"] = MetadataJson.Cut(source.Id, 2000), ["type"] = type,
            ["text"] = MetadataJson.Cut(string.IsNullOrWhiteSpace(source.Text) && type == "DATUM" ? Text(native, "datum_label") : source.Text, 4000)
        };
        MetadataJson.Measure(result, source.Value, source.Unit);
        if (type == "DATUM" && source.Type.Contains("Target", StringComparison.OrdinalIgnoreCase)) result["subtype"] = "target";
        if (type == "GDT") GeometricTolerance(result, native);
        if (type != "DIMENSION" || native is null) return result;

        // The dimension that shows the annotation knows its kind and how it writes the tolerance.
        var display = (native["display_instances"] as JsonArray ?? []).OfType<JsonObject>()
            .Select(item => item["dimension"]).OfType<JsonObject>().FirstOrDefault();
        var kind = DimensionKind(Text(display, "native_type")) ?? DimensionKind(Text(native, "dimension_type"));
        result["subtype"] = kind switch { "angular" => "angle", "radial" => "radius", _ => kind };
        var unit = Text(native, "native_dimension_value_unit");
        if (unit is not null && Number(native, "native_dimension_value") is { } value) MetadataJson.Measure(result, value, unit);
        if (Flag(native, "basic")) result["basic"] = true;
        if (Flag(native, "reference")) result["reference"] = true;
        Tolerance(result, Text(display, "native_tolerance_type"), Number(native, "native_upper_delta"),
            Number(native, "native_lower_delta"), unit);
        return result;
    }

    public static JsonObject DrawingEntity(NxDrawingEntity source)
    {
        var native = source.Properties;
        var type = EntityType(source);
        var kind = type == "DIMENSION" ? DimensionKind(Text(native, "native_type")) : null;
        var properties = native?.DeepClone().AsObject() ?? [];
        var result = new JsonObject
        {
            ["id"] = MetadataJson.Cut(source.Id, 2000), ["type"] = type, ["page"] = source.Page,
            ["subtype"] = kind ?? Text(native, "normalized_view_kind") ??
                (source.Type.Equals("title_block_cell", StringComparison.OrdinalIgnoreCase) ? "title_block_cell" : null),
            ["text"] = MetadataJson.Cut(source.Text, 4000),
            ["view"] = MetadataJson.Cut(source.View),
            ["scale"] = MetadataJson.Positive(Number(native, "normalized_scale"))
        };
        MetadataJson.Measure(result, source.Value, source.Unit);
        if (type == "DIMENSION")
        {
            var tolerance = Text(native, "native_tolerance_type");
            var unit = Text(native, "native_part_units");
            // The unit of an angle is not certain here, so the number stays in the properties.
            if (kind is not null and not "angular" && Number(native, "native_computed_size") is { } size &&
                NxNativeValues.LengthMillimeters(size, unit) is not null)
            {
                MetadataJson.Measure(result, size, unit);
                Tolerance(result, tolerance, Number(native, "native_upper_tolerance"), Number(native, "native_lower_tolerance"), unit);
                foreach (var used in new[] { "native_computed_size", "native_part_units", "native_tolerance_type",
                             "native_upper_tolerance", "native_lower_tolerance" }) properties.Remove(used);
            }
            else Tolerance(result, tolerance, null, null, null);
        }
        foreach (var name in new[] { "rotation_deg", "projection_direction" })
            if (native?[$"normalized_{name}"] is { } value) properties[name] = value.DeepClone();
        foreach (var name in properties.Select(pair => pair.Key).Where(key => key.StartsWith("normalized_", StringComparison.Ordinal)).ToArray())
            properties.Remove(name);
        foreach (var name in properties.Where(pair => pair.Value is JsonArray { Count: 0 }).Select(pair => pair.Key).ToArray())
            properties.Remove(name);
        result["properties"] = MetadataJson.Properties(properties);
        return result;
    }

    /// <summary>
    /// False when a dimension or a tolerance symbol is not fully known. Null when nothing is known to be
    /// missing: the worker does not read every kind of annotation, so it never says that all are there.
    /// </summary>
    public static bool? TolerancesComplete(NxSnapshot snapshot)
    {
        var lost = (snapshot.UnassignedDrawingEntities ?? []).Any(item =>
            item.Type.Equals("dimension", StringComparison.OrdinalIgnoreCase) || item.Type.Equals("gdt", StringComparison.OrdinalIgnoreCase));
        var unclear = (snapshot.DrawingEntities ?? []).Any(item => EntityType(item) switch
        {
            "DIMENSION" => item.Properties is not null && Text(item.Properties, "native_tolerance_type") is null,
            "OTHER" => item.Type.Equals("gdt", StringComparison.OrdinalIgnoreCase),
            _ => false
        });
        return lost || unclear ? false : null;
    }

    private static string PmiType(string value) => value.ToLowerInvariant() switch
    {
        var x when x.Contains("dimension") => "DIMENSION",
        var x when x.Contains("featurecontrol") || x.Contains("feature_control") || x.Contains("fcf") || x.Contains("gdt") => "GDT",
        var x when x.Contains("datum") => "DATUM",
        var x when x.Contains("weld") => "WELD",
        var x when x.Contains("finish") => "FINISH",
        var x when x.Contains("balloon") => "BALLOON",
        var x when x.Contains("note") => "NOTE",
        _ => "OTHER"
    };

    private static string EntityType(NxDrawingEntity value) => value.Type.Trim().ToUpperInvariant() switch
    {
        // NX has datum symbols in the same list. Only the native type tells them apart.
        "GDT" or "TOLERANCE" => Text(value.Properties, "native_type") is not { } native ? "GDT" :
            PmiType(native) is var kind and ("DATUM" or "FINISH" or "WELD") ? kind :
            native.Contains("Fcf", StringComparison.OrdinalIgnoreCase) || native.Contains("Gdt", StringComparison.OrdinalIgnoreCase) ||
            native.Contains("FeatureControlFrame", StringComparison.OrdinalIgnoreCase) ? "GDT" : "OTHER",
        "ANNOTATION" or "NOTE" or "TITLE_BLOCK_CELL" => "NOTE",
        var x and ("DIMENSION" or "VIEW" or "DATUM" or "WELD" or "FINISH" or "BALLOON" or "CENTERLINE" or "CENTER_MARK" or "COSMETIC") => x,
        _ => "OTHER"
    };

    private static string? DimensionKind(string? type) => type switch
    {
        null => null,
        var x when x.Contains("Angular", StringComparison.OrdinalIgnoreCase) => "angular",
        var x when x.Contains("Diamet", StringComparison.OrdinalIgnoreCase) => "diameter",
        var x when x.Contains("Radi", StringComparison.OrdinalIgnoreCase) => "radial",
        var x when x.Contains("Ordinate", StringComparison.OrdinalIgnoreCase) => "ordinate",
        var x when x.Contains("ArcLength", StringComparison.OrdinalIgnoreCase) => "arc",
        var x when x.Contains("Linear", StringComparison.OrdinalIgnoreCase) || x.Contains("Horizontal", StringComparison.OrdinalIgnoreCase) ||
                   x.Contains("Vertical", StringComparison.OrdinalIgnoreCase) || x.Contains("Parallel", StringComparison.OrdinalIgnoreCase) => "linear",
        _ => null
    };

    /// <summary>
    /// NX keeps numbers for a tolerance also when the dimension shows none, so its type decides.
    /// Without a type, only numbers that are not zero count.
    /// </summary>
    private static void Tolerance(JsonObject target, string? type, double? upper, double? lower, string? unit)
    {
        var name = type?.Trim() ?? "";
        if (name.Equals("None", StringComparison.OrdinalIgnoreCase)) return;
        if (name.Equals("Basic", StringComparison.OrdinalIgnoreCase)) { target["basic"] = true; return; }
        if (name.Equals("Reference", StringComparison.OrdinalIgnoreCase)) { target["reference"] = true; return; }
        if (name.Length == 0 && upper is null or 0 && lower is null or 0) return;
        if (name.StartsWith("UnilateralAbove", StringComparison.OrdinalIgnoreCase)) lower = 0;
        else if (name.StartsWith("UnilateralBelow", StringComparison.OrdinalIgnoreCase)) upper = 0;
        // On one line, NX writes ± with the upper number.
        else if (name.StartsWith("BilateralOneLine", StringComparison.OrdinalIgnoreCase) && upper is { } both)
            (upper, lower) = (Math.Abs(both), -Math.Abs(both));
        var high = Measured(upper, unit);
        var low = Measured(lower, unit);
        if (high is not null && low is not null && low <= high && !name.Contains("Fit", StringComparison.OrdinalIgnoreCase))
        {
            target["lower"] = low;
            target["upper"] = high;
        }
        // The dimension has a tolerance, but nobody knows its size.
        else target["tolerance_text"] = MetadataJson.Cut(name.Length > 0 ? name : "with a tolerance");
    }

    private static double? Measured(double? value, string? unit)
    {
        if (value is not { } number || !double.IsFinite(number)) return null;
        var length = NxNativeValues.LengthMillimeters(number, unit) ?? NxNativeValues.AngleDegrees(number, unit);
        return length is { } converted ? converted == number ? number : Math.Round(converted, 9) : null;
    }

    private static void GeometricTolerance(JsonObject target, JsonObject? native)
    {
        if (Text(native, "characteristic") is { } characteristic) target["subtype"] = characteristic switch
        {
            "ProfileOfALine" or "LineProfile" => "line_profile",
            "ProfileOfASurface" or "SurfaceProfile" => "surface_profile",
            _ => Words(characteristic)
        };
        // Another frame is a second tolerance on the same feature. The text has them all.
        if ((native?["frames"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault() is not { } frame) return;
        var text = Text(frame, "tolerance_text");
        if (!target.ContainsKey("value") && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var size))
            MetadataJson.Measure(target, size, Text(native, "native_part_units"));
        else if (!target.ContainsKey("value")) target["tolerance_text"] = MetadataJson.Cut(text);
        target["datums"] = new JsonArray(new[] { "primary", "secondary", "tertiary" }
            .SelectMany(order => (frame[$"{order}_datum_references"] as JsonArray ?? []).OfType<JsonObject>())
            .Where(datum => Text(datum, "label") is not null).Select(datum => (JsonNode?)new JsonObject
            {
                ["label"] = MetadataJson.Cut(Text(datum, "label")),
                // Regardless of feature size is what a frame means without a symbol.
                ["modifiers"] = Text(datum, "material_modifier") is { } modifier and not ("None" or "RegardlessOfFeatureSize")
                    ? new JsonArray(Words(modifier)) : null
            }).ToArray());
    }

    /// <summary>MaximumMaterialCondition becomes maximum_material_condition.</summary>
    private static string Words(string name) => MetadataJson.Cut(string.Concat(name.Select((letter, index) =>
        char.IsUpper(letter) && index > 0 ? "_" + char.ToLowerInvariant(letter) : char.ToLowerInvariant(letter).ToString())))!;

    private static string? Text(JsonObject? source, string name) =>
        source?[name] is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text) ? text : null;
    private static double? Number(JsonObject? source, string name) =>
        source?[name] is JsonValue value && value.GetValueKind() == JsonValueKind.Number &&
        double.TryParse(value.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number) ? number : null;
    private static bool Flag(JsonObject? source, string name) =>
        source?[name] is JsonValue value && value.TryGetValue<bool>(out var flag) && flag;
}
