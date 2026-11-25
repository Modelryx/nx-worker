using System.Text.Json.Nodes;

namespace Modelryx.NX.Core;

/// <summary>Resolves explicit scalar evidence without guessing from filenames or array order.</summary>
public static class NxPropertyResolver
{
    private static string Key(string title) => new(title.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    public static string? Text(IEnumerable<NxAttribute>? attributes, params string[] aliases)
    {
        var names = aliases.Select(Key).ToHashSet();
        var values = (attributes ?? []).Where(item => !item.IsArray && item.ArrayIndex is null or < 0 &&
                names.Contains(Key(item.Title)) && !string.IsNullOrWhiteSpace(item.StringValue))
            .Select(item => item.StringValue!.Trim()).Distinct(StringComparer.Ordinal).ToArray();
        return values.Length == 1 ? values[0] : null;
    }

    private static string? ScopedText(IEnumerable<NxAttribute>? attributes, IEnumerable<NxAttribute>? fallback, params string[] aliases)
    {
        var names = aliases.Select(Key).ToHashSet();
        var evidence = (attributes ?? []).ToArray();
        return Text(evidence.Any(item => names.Contains(Key(item.Title))) ? evidence : fallback, aliases);
    }

    public static string? PartNumber(IEnumerable<NxAttribute>? attributes, IEnumerable<NxAttribute>? fallback = null) => ScopedText(attributes, fallback,
        "part_number", "partnumber", "part_no", "partno", "DB_PART_NO", "DB_PART_NUMBER", "item_id");
    public static string? Revision(IEnumerable<NxAttribute>? attributes, IEnumerable<NxAttribute>? fallback = null) => ScopedText(attributes, fallback,
        "revision", "rev", "DB_PART_REV", "item_revision_id");
    public static string? Description(IEnumerable<NxAttribute>? attributes, IEnumerable<NxAttribute>? fallback = null) => ScopedText(attributes, fallback,
        "description", "part_description", "DB_PART_DESC", "DB_PART_NAME", "object_name");

    public static bool? Boolean(IEnumerable<NxAttribute>? attributes, params string[] aliases)
    {
        var names = aliases.Select(Key).ToHashSet();
        var values = (attributes ?? []).Where(item => !item.IsArray && item.ArrayIndex is null or < 0 && names.Contains(Key(item.Title)))
            .Select(item => item.BooleanValue ?? (bool.TryParse(item.StringValue, out var parsed) ? parsed : (bool?)null))
            .ToArray();
        return values.Length > 0 && values.All(value => value.HasValue) && values.Distinct().Count() == 1 ? values[0] : null;
    }

    public static NxSnapshot ResolveIdentity(NxSnapshot snapshot) => snapshot with
    {
        PartNumber = snapshot.PartNumber ?? PartNumber(snapshot.TypedAttributes, TitleAttributes(snapshot)),
        Revision = snapshot.Revision ?? Revision(snapshot.TypedAttributes, TitleAttributes(snapshot)),
        Description = snapshot.Description ?? Description(snapshot.TypedAttributes, TitleAttributes(snapshot))
    };

    private static IEnumerable<NxAttribute> TitleAttributes(NxSnapshot snapshot) => snapshot.DrawingSheets
        .SelectMany(sheet => sheet.TitleBlockAttributes ?? new Dictionary<string, JsonNode?>())
        .Where(pair => pair.Value is JsonValue value && value.TryGetValue<string>(out _))
        .Select(pair => new NxAttribute(pair.Key, "string", StringValue: pair.Value!.GetValue<string>()));

    public static NxSnapshot MergeDrawingEvidence(NxSnapshot model, NxSnapshot drawing) => model with
    {
        DrawingSheets = drawing.DrawingSheets,
        DrawingEntities = drawing.DrawingEntities,
        UnassignedDrawingEntities = drawing.UnassignedDrawingEntities,
        Warnings = (model.Warnings ?? []).Concat(drawing.Warnings ?? []).Distinct().ToArray()
    };

    public static JsonObject FeatureProperties(NxFeature feature)
    {
        return NxFeatureProperties.Normalize(feature);
    }
}
