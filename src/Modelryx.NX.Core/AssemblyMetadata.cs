using System.Text.Json.Nodes;

namespace Modelryx.NX.Core;

/// <summary>The section <c>assembly</c> of PartMetadata 2.0: parts once, placements, and the BOM views.</summary>
internal static class AssemblyMetadata
{
    public static JsonObject Build(IReadOnlyList<NxOccurrence> occurrences)
    {
        var parents = occurrences.Select(item => item.ParentId).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var definitions = new Definitions();
        var components = MetadataJson.Array(occurrences, item => new JsonObject
        {
            ["id"] = item.Id,
            ["parent_id"] = item.ParentId,
            ["definition_id"] = definitions.IdOf(item.PrototypeId, Definition(item, parents.Contains(item.Id))),
            ["name"] = MetadataJson.Cut(item.Name, 2000),
            // NX gives the position in the parent. The adapter converted it to mm.
            ["transform"] = new JsonArray(item.Transform.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray()),
            ["suppressed"] = item.Suppressed,
            ["visible"] = item.Visible,
            ["reference"] = item.ReferenceOnly,
            ["substitute"] = item.Substitute,
            ["order"] = item.SiblingOrder,
            ["reference_set"] = MetadataJson.Cut(item.ReferenceSet),
            ["representation"] = MetadataJson.Cut(item.RepresentationMode),
            ["position_status"] = MetadataJson.Cut(item.PositionStatus),
            ["load_diagnostic"] = MetadataJson.Cut(item.LoadDiagnostic, 4000),
            ["bom"] = Bom(item)
        });
        return new JsonObject
        {
            ["definitions"] = definitions.Rows,
            ["components"] = components,
            ["bom_views"] = occurrences.Any(item => item.Bom is not null) ? NxBomBuilder.Build(occurrences) : null
        };
    }

    public static bool IsResolved(string state) =>
        state.Equals("loaded", StringComparison.OrdinalIgnoreCase) || state.Equals("resolved", StringComparison.OrdinalIgnoreCase);

    private static JsonObject Bom(NxOccurrence item)
    {
        var result = new JsonObject();
        if (item.Bom?.Excluded == true || !item.IncludedInReferenceSet) result["included"] = false;
        var structure = item.Bom?.Structure ??
            (item.ReferenceOnly switch { true => "REFERENCE", false => "NORMAL", null => null });
        if (!string.IsNullOrWhiteSpace(structure)) result["structure"] = MetadataJson.Cut(structure);
        // A length such as 0.75 m or "as required" is no number of pieces. The BOM views have it.
        if (item.Bom?.QuantityType is "Real" or "AsRequired") { }
        else if (item.Bom is { QuantityType: "Integer", Quantity: { } quantity })
        {
            if (quantity is >= 0 and <= int.MaxValue && quantity == Math.Truncate(quantity)) result["quantity"] = (int)quantity;
        }
        else result["quantity"] = 1;
        if (!string.IsNullOrWhiteSpace(item.Bom?.ItemNumber)) result["item_number"] = MetadataJson.Cut(item.Bom.ItemNumber);
        return result;
    }

    private static JsonObject Definition(NxOccurrence item, bool hasChildren)
    {
        var resolved = IsResolved(item.LoadState);
        return new JsonObject
        {
            // Of a file that NX could not open, nobody knows that it is a part.
            ["kind"] = hasChildren || string.Equals(item.DocumentKind, "subassembly", StringComparison.OrdinalIgnoreCase) ? "assembly"
                : resolved && string.Equals(item.DocumentKind, "part", StringComparison.OrdinalIgnoreCase) ? "part" : null,
            ["part_number"] = MetadataJson.Cut(item.PartNumber),
            ["revision"] = MetadataJson.Cut(item.Revision),
            ["description"] = MetadataJson.Cut(item.Description, 4000),
            ["configuration"] = MetadataJson.Cut(item.Arrangement),
            ["material"] = MetadataJson.Cut(item.Physical?.Material),
            ["mass_kg"] = MetadataJson.Positive(item.Physical?.MassKg),
            ["document"] = MetadataJson.Cut(item.PrototypePath, 4000),
            ["external"] = false,
            ["status"] = resolved ? "resolved" : item.LoadState.Equals("missing", StringComparison.OrdinalIgnoreCase) ? "missing" : "unresolved",
            // The attributes of the part file. Those of the placement are in the native snapshot.
            ["properties"] = NxAttributeProperties.Promote(null, item.PrototypeAttributes).Properties
        };
    }

    /// <summary>Placements share a definition only when every fact about the part is the same.</summary>
    private sealed class Definitions
    {
        private readonly Dictionary<string, string> _ids = new(StringComparer.Ordinal);
        private readonly HashSet<string> _used = new(StringComparer.Ordinal);

        public JsonArray Rows { get; } = [];

        public string IdOf(string source, JsonObject facts)
        {
            var key = source + "\n" + facts.ToJsonString();
            if (_ids.TryGetValue(key, out var known)) return known;
            var id = source;
            for (var number = 2; !_used.Add(id); number++) id = $"{source}#{number}";
            _ids[key] = id;
            facts["id"] = id;
            Rows.Add(facts);
            return id;
        }
    }
}
