using System.Text.Json.Nodes;
using Modelryx.NX.Core;
using Modelryx.NX.Automation;

internal static class AssemblySemanticsChecks
{
    public static void Run(NxSnapshot source)
    {
        void Check(bool condition, string message) { if (!condition) throw new Exception("Assembly semantics: " + message); }
        var identity = new double[] { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1 };
        var physical = new NxPhysical(1000, 600, 2, 2_000_000, "Steel",
            new Bounds3(new Point3(0, 0, 0), new Point3(10, 10, 10)), new Point3(5, 5, 5));
        NxOccurrence Part(string id, string? parent = null, double count = 1) => new(id, id, "bolt", parent,
            "bolt.prt", identity, false, true, "loaded", Physical: physical, HasOwnGeometry: true,
            Bom: new("Integer", count), DocumentKind: "part");
        var bolt = Part("a");
        var shifted = identity.ToArray(); shifted[3] = 100;
        var snapshot = source with { HasOwnGeometry = false, Occurrences = [bolt, Part("b") with { Transform = shifted }] };
        var mass = NxAssemblyPhysicalProperties.Aggregate(snapshot, null);
        Check(mass?.MassKg == 4 && mass.Bounds?.Max.XMm == 110 && mass.CenterOfMass?.XMm == 55,
            "ordinary loaded placements need no custom policy attributes and retain transformed totals");
        mass = NxAssemblyPhysicalProperties.Aggregate(snapshot with { Occurrences = [bolt,
            Part("b") with { IncludedInReferenceSet = false, LoadState = "missing" }] }, null);
        Check(mass?.MassKg == 2, "filtered reference-set placements do not block or contribute to mass");
        Check(NxAssemblyPhysicalProperties.Aggregate(snapshot with { Occurrences = [bolt, Part("missing") with { LoadState = "missing" }] }, null) is null,
            "participating missing geometry still prevents a complete total");
        Check(NxAssemblyPhysicalProperties.Aggregate(snapshot with { Occurrences = [bolt,
            Part("reference") with { ReferenceOnly = true }, Part("nongeometric") with { Bom = new("Integer", 1, NonGeometric: true) }] }, null)?.MassKg == 2,
            "explicit reference and native non-geometric placements do not contribute physical geometry");
        Check(NxAssemblyPhysicalProperties.Aggregate(snapshot with { Occurrences = [bolt with { Bom = new("Integer", 20) }] }, null)?.MassKg == 2,
            "BOM quantity overrides never multiply the physical placement mass");
        Check(NxAssemblyPhysicalProperties.Aggregate(snapshot with { Occurrences = [bolt,
            Part("reference-bom") with { Bom = new("Integer", 1, Structure: "REFERENCE") }] }, null)?.MassKg == 2,
            "explicit reference BOM structure excludes geometry without requiring another custom flag");

        var sub = Part("sub", count: 3) with { PrototypeId = "sub", DocumentKind = "subassembly", HasOwnGeometry = false, Physical = null };
        var phantom = Part("phantom", count: 2) with { PrototypeId = "phantom", DocumentKind = "subassembly", Bom = new("Integer", 2, Structure: "PHANTOM") };
        var purchased = Part("purchase", count: 4) with { PrototypeId = "purchase", DocumentKind = "subassembly", Bom = new("Integer", 4, Structure: "PURCHASED") };
        var bom = NxBomBuilder.Build([sub, Part("nested", "sub", 2), bolt, phantom, Part("promoted", "phantom", 5), purchased,
            Part("purchase-child", "purchase"), Part("reference") with { ReferenceOnly = true },
            Part("suppressed") with { Suppressed = true }, Part("excluded") with { Bom = new("Integer", 1, Excluded: true) },
            Part("filtered") with { IncludedInReferenceSet = false }]);
        var rows = bom[1]!["rows"]!.AsArray();
        var bolts = rows.Single(row => row!["prototype_id"]!.GetValue<string>() == "bolt")!;
        Check(bolts["quantity"]!.GetValue<double>() == 17 && bolts["merged"]!.GetValue<bool>() &&
            bolts["promoted"]!.GetValue<bool>() && bolts["rolled_up"]!.GetValue<bool>() && bolts["occurrence_ids"]!.AsArray().Count == 3,
            "parts-only totals multiply parent counts, merge repeated prototypes and promote phantom children");
        Check(rows.Count == 2 && rows.Any(row => row!["prototype_id"]!.GetValue<string>() == "purchase"),
            "purchased subassemblies remain a single purchasable row and excluded branches vanish");
        Check(bom[0]!["rows"]!.AsArray().All(row => row!["occurrence_id"]!.GetValue<string>() != "phantom") &&
            bom[0]!["rows"]!.AsArray().Any(row => row!["occurrence_id"]!.GetValue<string>() == "promoted"),
            "structured views promote phantom children while retaining the raw occurrence graph separately");
        var components = new MetadataNormalizer().Normalize(snapshot with { Occurrences = [bolt,
            Part("excluded") with { Bom = new("Integer", 1, Excluded: true) }, Part("filtered") with { IncludedInReferenceSet = false }] })
            ["assembly"]!["components"]!.AsArray();
        Check(components.Select(item => item!["is_bom_occurrence"]?.GetValue<bool>()).SequenceEqual([null, false, false]) &&
            components.All(item => !item!.AsObject().ContainsKey("excluded")),
            "components left out of the BOM use the flag of the metadata contract");
        var quantityBom = NxBomBuilder.Build([bolt with { Bom = new("Real", .5, "m") },
            Part("meters") with { Bom = new("Real", .75, "m") }, Part("inches") with { Bom = new("Real", 2, "in") },
            Part("as-required") with { Bom = new("AsRequired", AsRequired: "AR") }]);
        var quantities = quantityBom[1]!["rows"]!.AsArray();
        Check(quantities.Count == 3 && quantities[0]!["quantity"]!.GetValue<double>() == 1.25 &&
            quantities[1]!["quantity"]!.GetValue<double>() == 2 && quantities[2]!["quantity"] is null &&
            quantities[2]!["as_required"]!.GetValue<string>() == "AR", "real units never mix and as-required remains nonnumeric");
        Check(NxBomBuilder.Build([sub with { Bom = new("Real", 2, "m") }, Part("child", "sub")])[1]!["rows"]![0]!["total_quantity"] is null,
            "dimensional parent quantities never become guessed child counts");
        Check(NxBomBuilder.Build([sub with { LoadState = "missing" }])[1]!["rows"]!.AsArray().Count == 1,
            "unresolved subassemblies remain visible in BOM evidence");
        var left = NxOccurrenceIdentity.Create(null, "Left/bolt", "prototype");
        var right = NxOccurrenceIdentity.Create(null, "Right", "prototype");
        Check(left != right && left == NxOccurrenceIdentity.Create(null, "Left/bolt", "prototype") && !left.EndsWith("/bolt"),
            "repeated prototype identity is independent of sibling order and path delimiters are escaped");
    }
}
