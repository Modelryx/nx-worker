using System.Text.Json.Nodes;
using Modelryx.NX.Core;
using Modelryx.NX.Automation;

internal static class PropertyCoverageChecks
{
    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new Exception("Property coverage: " + message);
    }

    public static void Run(NxSnapshot source)
    {
        var normalizer = new MetadataNormalizer();
        Assert(NxNativeValues.LengthMillimeters(1, "inch") == 25.4 && NxNativeValues.LengthMillimeters(1, "unknown") is null,
            "unknown feature units are not guessed");
        var native = new NativeFixture();
        object?[] usage = [null];
        NxNativeValues.Call(native, "GetUsage", usage);
        Assert(usage[0] is string[] { Length: 1 } bodies && bodies[0] == "body1" &&
               NxNativeValues.Member(native, "Category") as string == "Design",
            "version-dependent member and out-array access preserves native material usage");

        object?[] scaleArguments = [3, null];
        var scaleRead = NxNativeValues.Call(native, "GetScale", scaleArguments);
        Assert(scaleRead is true && scaleArguments[0] is int and 3 && scaleArguments[1] is double and 1.5,
            "reflection copies scalar out values back and keeps the original input argument");

        object?[] position = [4];
        NxNativeValues.Call(native, "Advance", position);
        Assert(position[0] is double and 4.5, "reflection converts and updates ref arguments");
        position[0] = null;
        NxNativeValues.Call(native, "Advance", position);
        Assert(position[0] is double and 0.5, "a null ref placeholder retains reflection's default value");

        var identity = normalizer.Normalize(source with
        {
            PartNumber = null, Revision = null, Description = null,
            TypedAttributes = [new("DB_PART_NO", "string", StringValue: "NX-42"),
                new("DB_PART_REV", "string", StringValue: "B"), new("Description", "string", StringValue: "Housing")]
        });
        Assert(identity["identity"]!["part_number"]!.GetValue<string>() == "NX-42" &&
               identity["identity"]!["revision"]!.GetValue<string>() == "B" &&
               identity["identity"]!["description"]!.GetValue<string>() == "Housing", "explicit aliases populate canonical identity");
        Assert(NxPropertyResolver.PartNumber([new("PartNumber", "string", StringValue: "A"),
            new("DB_PART_NO", "string", StringValue: "B")]) is null, "conflicting identity aliases are not guessed");
        Assert(NxPropertyResolver.PartNumber([new("PartNumber", "string", StringValue: "A"),
            new("DB_PART_NO", "string", StringValue: "B")], [new("PartNumber", "string", StringValue: "Prototype")]) is null,
            "ambiguous placement identity cannot silently fall back to prototype identity");
        Assert(NxPropertyResolver.Boolean([new("ReferenceOnly", "boolean", BooleanValue: false)], "reference_only") == false &&
               NxPropertyResolver.Boolean([], "reference_only") is null, "false and unavailable BOM modes remain distinct");

        var first = source.Occurrences[0] with
        {
            PartNumber = "PROTO-42", Description = "Prototype description", ReferenceOnly = false, Substitute = false,
            HasOwnGeometry = true, Physical = new NxPhysical(1000, 600, 1, 1_000_000, "Steel",
                new Bounds3(new Point3(0, 0, 0), new Point3(10, 10, 10)), new Point3(5, 5, 5)),
            TypedAttributes = [new("placement", "string", StringValue: "left")],
            PrototypeAttributes = [new("supplier", "string", StringValue: "Prototype vendor")]
        };
        var unitPhysical = new NxPhysical(1000, 600, .001, 1000, "Steel",
            new Bounds3(new Point3(0, 0, 0), new Point3(10, 10, 10)), new Point3(5, 5, 5));
        var shifted = first.Transform.ToArray();
        shifted[3] = 100;
        var massSnapshot = source with { HasOwnGeometry = false, Occurrences =
            [first with { Physical = unitPhysical }, first with { Id = "second", Physical = unitPhysical, Transform = shifted }] };
        var mass = NxAssemblyPhysicalProperties.Aggregate(massSnapshot, null);
        Assert(mass?.MassKg == .002 && mass.CenterOfMass?.XMm == 55 && mass.Bounds?.Max.XMm == 110,
            "assembly totals count repeated placements and transform bounds and centers");
        Assert(NxAssemblyPhysicalProperties.Aggregate(massSnapshot with { Occurrences =
            [massSnapshot.Occurrences[0], massSnapshot.Occurrences[1] with { ReferenceOnly = true }] }, null)?.MassKg == .001,
            "reference placements are excluded from physical aggregation");
        Assert(NxAssemblyPhysicalProperties.Aggregate(massSnapshot with { Occurrences =
            [massSnapshot.Occurrences[0] with { ReferenceOnly = null }] }, null)?.MassKg == .001,
            "optional policy attributes are not required to measure native loaded geometry");
        var nested = NxAssemblyPhysicalProperties.PopulateComponentTotals(massSnapshot with { Occurrences =
            [massSnapshot.Occurrences[0] with { Id = "sub", DocumentKind = "subassembly", OwnPhysical = unitPhysical },
             massSnapshot.Occurrences[1] with { ParentId = "sub" }] });
        Assert(nested.Occurrences[0].Physical?.MassKg == .002 &&
               NxAssemblyPhysicalProperties.Aggregate(nested, null)?.MassKg == .002,
            "subassembly rows include their children while root totals never double-count them");
        var translated = first.Transform.ToArray();
        translated[3] += 100;
        var assembly = source with { Occurrences = [first, first with { Id = "second-placement", Transform = translated }], HasOwnGeometry = false };
        var total = NxAssemblyPhysicalProperties.Aggregate(assembly, null);
        Assert(total?.MassKg == 2 && total.VolumeMm3 == 2000 && total.Bounds!.Size.XMm == 110 && total.CenterOfMass?.XMm == 55,
            "repeated prototype placements contribute separate mass and transformed geometry");
        Assert(NxAssemblyPhysicalProperties.Aggregate(assembly with { Occurrences = [first with { ReferenceOnly = null }] }, null)?.MassKg == 1,
            "unknown policy attributes do not erase measured physical geometry");
        var componentMetadata = normalizer.Normalize(assembly);
        Assert(componentMetadata["assembly"]!["components"]![0]!["description"]!.GetValue<string>() == "Prototype description" &&
               componentMetadata["native"]!["occurrences"]![0]!["prototype_attributes"]![0]!["title"]!.GetValue<string>() == "supplier" &&
               componentMetadata["native"]!["occurrences"]![0]!["typed_attributes"]![0]!["title"]!.GetValue<string>() == "placement",
            "prototype identity and physical evidence retain separate attribute scope");

        var drawing = source with { DocumentType = "drawing", Physical = null, Expressions = [], Features = [], Occurrences = [],
            DrawingSheets = [new("s1", "Sheet 1", 1, 200, 100, 1,
                new Dictionary<string, JsonNode?> { ["part_number"] = JsonValue.Create("TITLE-42") })],
            DrawingEntities = [new("dim1", "dimension", 1, "1.0", Properties: new JsonObject
            {
                ["native_type"] = "LinearDimension", ["native_part_units"] = "inch", ["native_computed_size"] = 1.0,
                ["native_upper_tolerance"] = .01, ["native_lower_tolerance"] = -.005, ["native_tolerance_type"] = "Bilateral"
            })] };
        var mixed = NxPropertyResolver.MergeDrawingEvidence(source, drawing);
        var metadata = normalizer.Normalize(mixed);
        Assert(mixed.DocumentType == source.DocumentType && mixed.Physical == source.Physical && mixed.Features == source.Features &&
               mixed.Occurrences == source.Occurrences && mixed.Expressions == source.Expressions,
            "embedded sheets retain all model and assembly evidence");
        Assert(metadata["drawings"]![0]!["entities"]![0]!["value"]!.GetValue<double>() == 25.4 &&
               Math.Abs(metadata["drawings"]![0]!["entities"]![0]!["tolerance"]!["upper"]!.GetValue<double>() - .254) < 1e-10,
            "drawing dimensions and signed tolerances use millimeters");
        var titleIdentity = normalizer.Normalize(drawing with { PartNumber = null });
        Assert(titleIdentity["identity"]!["part_number"]!.GetValue<string>() == "TITLE-42", "title-block identity fallback");

        var attributeMetadata = normalizer.Normalize(source with { TypedAttributes =
        [
            new("Codes", "string", StringValue: "B", Category: "Design", ArrayIndex: 1, IsArray: true),
            new("Codes", "string", StringValue: "A", Category: "Design", ArrayIndex: 0, IsArray: true),
            new("Ambiguous", "string", StringValue: "A", ArrayIndex: 0, IsArray: true),
            new("Ambiguous", "string", StringValue: "B", ArrayIndex: 0, IsArray: true),
            new("Flags", "boolean", BooleanValue: true, ArrayIndex: 0, IsArray: true)
        ] });
        Assert(attributeMetadata["properties"]!["Codes"]!.AsArray().Select(item => item!.GetValue<string>()).SequenceEqual(["A", "B"]) &&
               attributeMetadata["properties"]!["Ambiguous"] is null && attributeMetadata["properties"]!["Flags"] is null,
            "indexed arrays preserve ordering and reject ambiguous or schema-incompatible arrays");
        Assert(attributeMetadata["native"]!["attributes"]![0]!["array_index"]!.GetValue<int>() == 1 &&
               attributeMetadata["native"]!["attributes"]![0]!["category"]!.GetValue<string>() == "Design", "attribute context survives normalization");

        var features = normalizer.Normalize(source with { Features =
        [new("f1", "Thread", "THREAD", false, new JsonObject { ["pitch_mm"] = 1.5 }),
         new("f2", "Suppressed blend", "EDGE_BLEND", true), new("f3", "Sketch", "SKETCH", false),
         new("f4", "Sweep", "SWEPT", false)] });
        Assert(features["features"]!["items"]![0]!["type"]!.GetValue<string>() == "THREAD" &&
               features["features"]!["items"]![0]!["properties"]!["pitch_mm"]!.GetValue<double>() == 1.5 &&
               features["features"]!["items"]![1]!["properties"]!["suppressed"]!.GetValue<bool>() &&
               features["features"]!["items"]![1]!["properties"]!["native_type"]!.GetValue<string>() == "EDGE_BLEND" &&
               features["features"]!["summary"]!["fillet_count"] is null, "feature details and suppression are retained without counting suppressed features");
        var hole = NxFeatureProperties.Normalize(new NxFeature("h1", "Hole", "HOLE", false, new JsonObject
            { ["GeneralSimpleHoleDiameter_mm"] = 8.0, ["GeneralSimpleHoleDepth_mm"] = 20.0, ["native_DepthOption"] = "Value" }));
        Assert(hole["diameter_mm"]!.GetValue<double>() == 8 && hole["depth_mm"]!.GetValue<double>() == 20 &&
               !hole["through"]!.GetValue<bool>(), "explicit hole builder dimensions map to normalized feature properties");

        var expressions = normalizer.Normalize(source with { Expressions =
            [new("label", "\"Housing\"", null, null, true, "String", "Housing"),
             new("enabled", "true", null, null, true, "Boolean", BooleanValue: true)] });
        Assert(expressions["native"]!["expressions"]![0]!["text_value"]!.GetValue<string>() == "Housing" &&
               expressions["native"]!["expressions"]![1]!["boolean_value"]!.GetValue<bool>(), "nonnumeric expressions remain typed evidence");
        Assert(metadata["properties"]!["configuration"]!.GetValue<string>() == source.ActiveArrangement,
            "NX arrangement maps to cross-CAD configuration");

        var outputDirectory = Environment.GetEnvironmentVariable("MODELRYX_NX_PROPERTY_EVIDENCE");
        if (!string.IsNullOrWhiteSpace(outputDirectory))
        {
            Directory.CreateDirectory(outputDirectory);
            foreach (var pair in new[] { ("identity", identity), ("mixed", metadata), ("attributes", attributeMetadata), ("components", componentMetadata),
                         ("features", features), ("expressions", expressions) })
                File.WriteAllText(Path.Combine(outputDirectory, pair.Item1 + ".json"), pair.Item2.ToJsonString());
        }
    }

    private sealed class NativeFixture
    {
        public string Category => "Design";
        public void GetUsage(out string[] objects) => objects = ["body1"];

        public bool GetScale(double value, out double scale)
        {
            scale = value / 2;
            return true;
        }

        public void Advance(ref double value) => value += 0.5;
    }
}
