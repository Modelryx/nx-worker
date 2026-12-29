using System.Text.Json.Nodes;
using Modelryx.NX.Core;

/// <summary>
/// Writes one normalized document per CAD document kind for tests/check-metadata-spec.py, which
/// compares them with the metadata contract of the Modelryx server.
/// </summary>
static class MetadataSamples
{
    public static void Write()
    {
        var directory = Environment.GetEnvironmentVariable("MODELRYX_METADATA_SAMPLES");
        if (string.IsNullOrWhiteSpace(directory)) return;
        Directory.CreateDirectory(directory);
        foreach (var (name, metadata) in Build())
            File.WriteAllText(Path.Combine(directory, name + ".json"), metadata.ToJsonString());
    }

    private static IEnumerable<(string Name, JsonObject Metadata)> Build()
    {
        var physical = new NxPhysical(1000, 600, 0.0027, 2700, "Aluminum_6061", new(new(0, 0, 0), new(10, 10, 10)));
        double[] identity = [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1];
        NxOccurrence Bolt(string id) => new(id, "bolt", "parts/bolt.prt", null, "parts/bolt.prt", identity, false, true, "loaded",
            PartNumber: "B-1", Physical: physical, ReferenceOnly: false, Substitute: false, DocumentKind: "part");
        foreach (var kind in new[] { "part", "assembly", "drawing" })
            yield return (kind, new MetadataNormalizer().Normalize(new NxSnapshot(
                "a.prt", "2506", kind, "A", "P-1", "A", "Sample", "mm", kind == "drawing" ? null : physical,
                [new("p0", "10", 10, "mm", true)],
                kind == "part" ? [new("f1", "EXTRUDE(1)", "EXTRUDE", false), new("f2", "BLEND(2)", "EDGE_BLEND", false)] : [],
                kind == "assembly" ? [Bolt("1"), Bolt("2") with { Bom = new("Integer", 1, Excluded: true) },
                    Bolt("3") with { IncludedInReferenceSet = false }] : [],
                kind == "drawing" ? [new("s1", "SHT1", 1, 420, 297, 1)] : [],
                Pmi: kind == "part" ? [new("pmi1", "PmiDimension", "10", 10, "mm")] : null,
                DrawingEntities: kind == "drawing" ? [new("e1", "DIMENSION", 1, "10", 10, "mm")] : null)));
    }
}
