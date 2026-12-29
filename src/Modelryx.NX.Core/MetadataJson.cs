using System.Text.Json;
using System.Text.Json.Nodes;

namespace Modelryx.NX.Core;

/// <summary>What all parts of a PartMetadata 2.0 document have in common.</summary>
public static class MetadataJson
{
    private static readonly (string Words, string Code, string Section)[] Known =
    [
        ("NX attribute", "PROPERTIES_INCOMPLETE", "properties"),
        ("Native attribute", "PROPERTIES_INCOMPLETE", "properties"),
        ("NX array", "PROPERTIES_INCOMPLETE", "properties"),
        ("PMI", "PMI_INCOMPLETE", "pmi"),
        ("BOM", "BOM_INCOMPLETE", "assembly"),
        ("occurrence", "ASSEMBLY_INCOMPLETE", "assembly"),
        ("prototype", "ASSEMBLY_INCOMPLETE", "assembly"),
        ("Assembly", "ASSEMBLY_INCOMPLETE", "assembly"),
        ("feature '", "FEATURES_INCOMPLETE", "features"),
        ("features extraction", "FEATURES_INCOMPLETE", "features"),
        ("Feature detail", "FEATURES_INCOMPLETE", "features"),
        ("drawing", "DRAWING_INCOMPLETE", "drawings"),
        ("dimension '", "DRAWING_INCOMPLETE", "drawings"),
        ("GD&T", "DRAWING_INCOMPLETE", "drawings"),
        ("title block", "DRAWING_INCOMPLETE", "drawings"),
        ("title-block", "DRAWING_INCOMPLETE", "drawings"),
        ("material", "PHYSICAL_INCOMPLETE", "physical"),
        ("physical", "PHYSICAL_INCOMPLETE", "physical"),
        ("mass properties", "PHYSICAL_INCOMPLETE", "physical"),
        ("geometry", "GEOMETRY_INCOMPLETE", "geometry")
    ];

    /// <summary>A warning with a code. The text stays as the extractor wrote it.</summary>
    public static JsonObject Warning(string text)
    {
        var trimmed = string.IsNullOrWhiteSpace(text) ? "Unknown warning" : text.Trim();
        if (trimmed.Length > 4000) trimmed = trimmed[..4000];
        foreach (var (words, code, section) in Known)
            if (trimmed.Contains(words, StringComparison.OrdinalIgnoreCase))
                return new JsonObject { ["code"] = code, ["section"] = section, ["text"] = trimmed };
        return new JsonObject { ["code"] = "WORKER_WARNING", ["text"] = trimmed };
    }

    public static JsonArray Array<T>(IEnumerable<T> values, Func<T, JsonObject> convert) =>
        new(values.Select(value => (JsonNode?)convert(value)).ToArray());

    /// <summary>Text that fits in the field.</summary>
    public static string? Cut(string? text, int limit = 255)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length <= limit) return text;
        return text[..(char.IsHighSurrogate(text[limit - 1]) ? limit - 1 : limit)];
    }

    public static double? Positive(double? value) =>
        value is { } number && double.IsFinite(number) && number >= 0 ? number : null;

    /// <summary>
    /// Adds <c>value</c> and <c>unit</c> in the units of the contract. A converted number keeps its
    /// original. A number in an unknown unit is only written as the original, so nobody takes it for a
    /// plain number.
    /// </summary>
    public static void Measure(JsonObject target, double? value, string? unit)
    {
        if (value is not { } number || !double.IsFinite(number)) return;
        var spelling = unit?.Trim();
        if (string.IsNullOrEmpty(spelling)) { target["value"] = number; return; }
        var (converted, name) = Convert(number, spelling);
        if (name is not null) { target["value"] = converted; target["unit"] = name; }
        if (name is not null && converted == number) return;
        target["source_value"] = number;
        target["source_unit"] = Cut(spelling, 40);
    }

    private static (double Value, string? Unit) Convert(double value, string unit)
    {
        // 9 decimals remove what the multiplication adds, such as 7.619999999999999.
        if (NxNativeValues.LengthMillimeters(value, unit) is { } length && double.IsFinite(length)) return (Clean(length), "mm");
        if (NxNativeValues.AngleDegrees(value, unit) is { } angle && double.IsFinite(angle)) return (Clean(angle), "deg");
        return (value, unit.ToLowerInvariant() switch
        {
            "kg" or "kilogram" or "kilograms" => "kg",
            "s" or "second" or "seconds" => "s",
            "k" or "kelvin" => "K",
            "n" or "newton" or "newtons" => "N",
            "mm2" or "mm^2" or "squaremillimeter" => "mm2",
            "mm3" or "mm^3" or "cubicmillimeter" => "mm3",
            "kg/m3" or "kg/m^3" or "kilogrampercubicmeter" => "kg/m3",
            "mpa" or "megapascal" => "MPa",
            "1" => "1",
            _ => null
        });
        double Clean(double converted) => converted == value ? value : Math.Round(converted, 9);
    }

    /// <summary>Custom properties: text, numbers, booleans and lists of one kind. Others become text.</summary>
    public static JsonObject Properties(IEnumerable<KeyValuePair<string, JsonNode?>>? values)
    {
        var result = new JsonObject();
        foreach (var (key, value) in values ?? [])
            if (value is not null) result[key] = Property(value);
        return result;
    }

    private static JsonNode Property(JsonNode value)
    {
        if (value is JsonValue) return value.DeepClone();
        if (value is JsonArray { Count: > 0 } array)
        {
            var kinds = array.Select(item => item?.GetValueKind() ?? JsonValueKind.Null).Distinct().ToArray();
            if (kinds is [JsonValueKind.String] or [JsonValueKind.Number]) return array.DeepClone();
        }
        return JsonValue.Create(value.ToJsonString());
    }

    /// <summary>
    /// The object without what is empty: null, blank text, and objects and lists with nothing
    /// in them. Custom properties and what is about the BOM stay as they are. <paramref name="kept"/> is added as it is.
    /// </summary>
    public static JsonObject Filled(JsonObject value, JsonObject? kept = null)
    {
        var result = (JsonObject?)Clean(value) ?? [];
        foreach (var (key, node) in kept ?? []) result[key] = node?.DeepClone();
        return result;
    }

    private static JsonNode? Clean(JsonNode? value)
    {
        switch (value)
        {
            case JsonObject source:
                var target = new JsonObject();
                foreach (var (key, node) in source)
                {
                    // Blank custom properties are the user's, a BOM row has all its fields, and a BOM parent
                    // that is null means the top level.
                    var cleaned = key is "properties" or "rows" or "bom"
                        ? node is JsonObject { Count: > 0 } or JsonArray { Count: > 0 } ? node.DeepClone() : null : Clean(node);
                    if (cleaned is not null) target[key] = cleaned;
                }
                return target.Count > 0 ? target : null;
            case JsonArray list:
                var items = list.Select(Clean).Where(node => node is not null).ToArray();
                return items.Length > 0 ? new JsonArray(items) : null;
            case JsonValue text when text.TryGetValue<string>(out var words):
                return string.IsNullOrWhiteSpace(words) ? null : JsonValue.Create(words);
            default:
                return value?.DeepClone();
        }
    }
}
