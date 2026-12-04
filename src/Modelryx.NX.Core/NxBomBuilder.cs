using System.Text.Json.Nodes;

namespace Modelryx.NX.Core;

/// <summary>Occurrence-derived views retain native quantities; these are not managed BOM revisions.</summary>
public static class NxBomBuilder
{
    public static JsonArray Build(IReadOnlyList<NxOccurrence> occurrences)
    {
        NxAssemblyGraph.Validate(occurrences);
        var children = occurrences.ToLookup(item => item.ParentId ?? "", StringComparer.Ordinal);
        JsonObject Row(NxOccurrence item, bool recurse) => new()
        {
            ["occurrence_id"] = item.Id, ["prototype_id"] = item.PrototypeId,
            ["item_number"] = item.Bom?.ItemNumber, ["part_number"] = item.PartNumber,
            ["revision"] = item.Revision, ["source_path"] = item.PrototypePath,
            ["quantity_type"] = item.Bom?.QuantityType, ["quantity"] = item.Bom?.Quantity,
            ["unit"] = item.Bom?.Unit, ["as_required"] = item.Bom?.AsRequired,
            ["bom_structure"] = item.Bom?.Structure, ["excluded"] = item.Bom?.Excluded,
            ["non_geometric"] = item.Bom?.NonGeometric,
            ["reference_only"] = item.ReferenceOnly, ["substitute"] = item.Substitute,
            ["suppressed"] = item.Suppressed, ["configuration"] = item.Arrangement,
            ["children"] = recurse ? new JsonArray(children[item.Id].Select(child => (JsonNode)Row(child, true)).ToArray()) : new JsonArray()
        };
        var excluded = new HashSet<string>(StringComparer.Ordinal);
        var leaves = new List<NxOccurrence>();
        foreach (var item in NxAssemblyGraph.Build(occurrences.Select((item, index) => new NxOccurrenceEvidence(item, index))))
        {
            if (item.Suppressed || item.ReferenceOnly == true || item.Bom?.Excluded == true ||
                item.ParentId is not null && excluded.Contains(item.ParentId)) { excluded.Add(item.Id); continue; }
            if (!children[item.Id].Any() && item.DocumentKind != "subassembly") leaves.Add(item);
        }
        return new JsonArray(
            new JsonObject { ["name"] = "STRUCTURED", ["source"] = "native-occurrences",
                ["rows"] = new JsonArray(children[""].Select(item => (JsonNode)Row(item, true)).ToArray()) },
            new JsonObject { ["name"] = "PARTS_ONLY", ["source"] = "native-occurrences",
                ["aggregation"] = "individual-occurrences", ["rows"] = new JsonArray(leaves.Select(item => (JsonNode)Row(item, false)).ToArray()) });
    }
}
