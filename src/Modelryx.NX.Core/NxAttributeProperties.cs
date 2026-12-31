using System.Text.Json.Nodes;

namespace Modelryx.NX.Core;

/// <summary>
/// NX attributes as custom properties. A title with more than one value, or a value without a plain type,
/// is not guessed: it stays in the native snapshot, with a warning.
/// </summary>
internal static class NxAttributeProperties
{
    public static NxAttributePromotion Promote(IReadOnlyDictionary<string, JsonNode?>? root, IReadOnlyList<NxAttribute>? typed)
    {
        var properties = new JsonObject();
        var warnings = new List<string>();
        var rootOnly = PromoteRoot(root, properties, warnings);
        var (promoted, typedOnly) = PromoteTyped(typed, properties, warnings);
        return new(properties, warnings, promoted, rootOnly, typedOnly);
    }

    private static IReadOnlyList<NativeOnlyAttribute> PromoteRoot(IReadOnlyDictionary<string, JsonNode?>? attributes,
        JsonObject properties, List<string> warnings)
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
            if (Copy(pair.Value) is { } value) properties[pair.Key] = value;
        }
        return nativeOnly;
    }

    private static TypedPromotion PromoteTyped(IReadOnlyList<NxAttribute>? attributes, JsonObject properties,
        List<string> warnings)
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
                warnings.Add($"Typed NX attribute '{attribute.Title}' conflicts with another attribute and remains native evidence.");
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

    /// <summary>A plain value, or a list of one kind. Others become text.</summary>
    private static JsonNode? Copy(JsonNode? value) => value is null ? null
        : MetadataJson.Properties([KeyValuePair.Create("value", (JsonNode?)value)])["value"]!.DeepClone();

    private sealed record TypedPromotion(IReadOnlyList<PromotedNxAttribute> Promoted, IReadOnlyList<NativeOnlyAttribute> NativeOnly);
}

internal sealed record PromotedNxAttribute(string Property, string ValueType, string? Unit, string? Category);
internal sealed record NativeOnlyAttribute(string Source, string Title, string? ValueType, string Reason, string? Unit, string? Category);
internal sealed record NxAttributePromotion(JsonObject Properties, IReadOnlyList<string> Warnings,
    IReadOnlyList<PromotedNxAttribute> Promoted, IReadOnlyList<NativeOnlyAttribute> RootOnly,
    IReadOnlyList<NativeOnlyAttribute> TypedOnly);
