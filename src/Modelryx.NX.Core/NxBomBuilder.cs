using System.Text.Json;
using System.Text.Json.Nodes;

namespace Modelryx.NX.Core;

/// <summary>Policy-derived BOMs; the snapshot remains the unmodified native occurrence evidence.</summary>
public static class NxBomBuilder
{
    /// <summary>The rules that made the rows. Parts only merges equal parts with the same configuration and quantity type.</summary>
    public const string Policy = "nx-bom-v2";

    public static JsonArray Build(IReadOnlyList<NxOccurrence> occurrences)
    {
        NxAssemblyGraph.Validate(occurrences);
        var children = occurrences.ToLookup(item => item.ParentId ?? "", StringComparer.Ordinal);
        var leaves = new List<Entry>();
        bool Included(NxOccurrence item) => !item.Suppressed && item.IncludedInReferenceSet &&
            item.ReferenceOnly != true && item.Bom?.Excluded != true && Structure(item) != "REFERENCE";

        IEnumerable<JsonNode> Structured(string parent, double? multiplier, bool promoted)
        {
            foreach (var item in children[parent].Where(Included))
            {
                var entry = new Entry(item, Total(item, multiplier), promoted, parent.Length > 0);
                var nested = Structure(item) is "PURCHASED" or "INSEPARABLE" ? [] :
                    Structured(item.Id, ChildMultiplier(item, multiplier), promoted || Structure(item) == "PHANTOM").ToArray();
                if (Structure(item) == "PHANTOM")
                {
                    foreach (var row in nested) yield return row;
                    continue;
                }
                var result = Row(entry);
                result["children"] = new JsonArray(nested);
                yield return result;
            }
        }

        void PartsOnly(string parent, double? multiplier, bool promoted, bool rolledUp)
        {
            foreach (var item in children[parent].Where(Included))
            {
                var structure = Structure(item);
                if (structure is "PURCHASED" or "INSEPARABLE" || !children[item.Id].Any())
                {
                    // Retain unresolved subassemblies and native non-geometric BOM rows.
                    if (item.DocumentKind != "subassembly" || item.LoadState is not ("loaded" or "resolved") ||
                        structure is "PURCHASED" or "INSEPARABLE" || item.Bom?.NonGeometric == true)
                        leaves.Add(new Entry(item, Total(item, multiplier), promoted, rolledUp));
                }
                else PartsOnly(item.Id, ChildMultiplier(item, multiplier), promoted || structure == "PHANTOM", true);
            }
        }
        PartsOnly("", 1, false, false);
        var parts = leaves.GroupBy(entry => MergeKey(entry.Item), StringComparer.Ordinal).Select(group =>
        {
            var entries = group.ToArray();
            var result = Row(entries[0]);
            var total = entries.All(entry => entry.Total is not null) ? Sum(entries.Select(entry => entry.Total!.Value)) : (double?)null;
            result["quantity"] = total;
            result["total_quantity"] = total;
            result["item_quantity"] = entries.Length;
            result["merged"] = entries.Length > 1;
            result["promoted"] = entries.Any(entry => entry.Promoted);
            result["rolled_up"] = entries.Any(entry => entry.RolledUp);
            result["occurrence_ids"] = new JsonArray(entries.Select(entry => (JsonNode?)JsonValue.Create(entry.Item.Id)).ToArray());
            return (JsonNode)result;
        }).ToArray();
        return new JsonArray(
            new JsonObject { ["name"] = "STRUCTURED", ["type"] = "STRUCTURED",
                ["rows"] = new JsonArray(Structured("", 1, false).ToArray()) },
            new JsonObject { ["name"] = "PARTS_ONLY", ["type"] = "PARTS_ONLY",
                ["rows"] = new JsonArray(parts) });
    }

    private static string? Structure(NxOccurrence item) => item.Bom?.Structure?.Trim().ToUpperInvariant();
    private static double? Total(NxOccurrence item, double? multiplier) => item.Bom?.QuantityType switch
    {
        "AsRequired" => null,
        "Integer" or "Real" => Product(multiplier, item.Bom.Quantity),
        _ => multiplier
    };
    // Only dimensionless parent counts multiply child quantities.
    private static double? ChildMultiplier(NxOccurrence item, double? multiplier) => item.Bom?.QuantityType switch
    {
        "AsRequired" or "Real" => null,
        _ => Total(item, multiplier)
    };
    private static double? Product(double? left, double? right) => left is null || right is null ? null : Finite(left.Value * right.Value);
    private static double Sum(IEnumerable<double> values) => Finite(values.Sum());
    private static double Finite(double value) => double.IsFinite(value) ? value : throw new InvalidDataException("NX BOM quantity overflowed.");
    private static string MergeKey(NxOccurrence item) => JsonSerializer.Serialize(new
    {
        item.PrototypeId, item.PrototypePath, item.PartNumber, item.Revision, item.ReferenceSet, item.Arrangement,
        item.LoadState, item.Substitute, item.DocumentKind, item.Bom?.QuantityType, item.Bom?.Unit,
        item.Bom?.AsRequired, Structure = Structure(item), item.Bom?.NonGeometric,
        item.Bom?.FamilyTemplate, item.Bom?.FamilyCriteria
    });
    private static JsonObject Row(Entry entry)
    {
        var item = entry.Item;
        return new JsonObject
        {
            ["occurrence_id"] = item.Id, ["prototype_id"] = item.PrototypeId,
            ["occurrence_ids"] = new JsonArray(item.Id), ["item_quantity"] = 1,
            ["item_number"] = item.Bom?.ItemNumber, ["part_number"] = item.PartNumber,
            ["revision"] = item.Revision, ["source_path"] = item.PrototypePath,
            ["quantity_type"] = item.Bom?.QuantityType, ["quantity"] = item.Bom?.Quantity,
            ["total_quantity"] = entry.Total, ["unit"] = item.Bom?.Unit, ["as_required"] = item.Bom?.AsRequired,
            ["bom_structure"] = item.Bom?.Structure, ["excluded"] = item.Bom?.Excluded,
            ["non_geometric"] = item.Bom?.NonGeometric,
            ["reference_only"] = item.ReferenceOnly, ["substitute"] = item.Substitute,
            ["suppressed"] = item.Suppressed, ["configuration"] = item.Arrangement,
            ["load_state"] = item.LoadState, ["merged"] = false, ["promoted"] = entry.Promoted,
            ["rolled_up"] = entry.RolledUp, ["children"] = new JsonArray()
        };
    }
    private sealed record Entry(NxOccurrence Item, double? Total, bool Promoted, bool RolledUp);
}
