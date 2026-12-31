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
        Assert(componentMetadata["assembly"]!["definitions"]![0]!["description"]!.GetValue<string>() == "Prototype description" &&
               componentMetadata["assembly"]!["definitions"]![0]!["properties"]!["supplier"]!.GetValue<string>() == "Prototype vendor" &&
               componentMetadata["assembly"]!["definitions"]![0]!["properties"]!["placement"] is null &&
               componentMetadata["assembly"]!["components"]![1]!["transform"]![3]!.GetValue<double>() == translated[3],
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
               Math.Abs(metadata["drawings"]![0]!["entities"]![0]!["upper"]!.GetValue<double>() - .254) < 1e-10 &&
               metadata["drawings"]![0]!["entities"]![0]!["lower"]!.GetValue<double>() == -.127 &&
               metadata["drawings"]![0]!["entities"]![0]!["subtype"]!.GetValue<string>() == "linear" &&
               metadata["drawings"]![0]!["entities"]![0]!["source_unit"]!.GetValue<string>() == "inch" &&
               metadata["drawings"]![0]!["entities"]![0]!["properties"]!["native_upper_tolerance"] is null &&
               metadata["drawings"]![0]!["title_block"]!["part_number"]!.GetValue<string>() == "TITLE-42",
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
        Assert(attributeMetadata["native"]!["promoted_attribute_properties"]![0]!["category"]!.GetValue<string>() == "Design", "attribute context survives normalization");

        var features = normalizer.Normalize(source with { Features =
        [new("f1", "Thread", "THREAD", false, new JsonObject { ["pitch_mm"] = 1.5 }),
         new("f2", "Suppressed blend", "EDGE_BLEND", true), new("f3", "Sketch", "SKETCH", false),
         new("f4", "Sweep", "SWEPT", false)] });
        Assert(features["features"]!["items"]![0]!["type"]!.GetValue<string>() == "THREAD" &&
               features["features"]!["items"]![0]!["properties"]!["pitch_mm"]!.GetValue<double>() == 1.5 &&
               features["features"]!["items"]![1]!["suppressed"]!.GetValue<bool>() &&
               features["features"]!["items"]![1]!["native_type"]!.GetValue<string>() == "EDGE_BLEND" &&
               features["features"]!["counts"] is null, "feature details and suppression are retained, and the server counts the items");
        var hole = NxFeatureProperties.Normalize(new NxFeature("h1", "Hole", "HOLE", false, new JsonObject
            { ["GeneralSimpleHoleDiameter_mm"] = 8.0, ["GeneralSimpleHoleDepth_mm"] = 20.0, ["native_DepthOption"] = "Value" }));
        Assert(hole["diameter_mm"]!.GetValue<double>() == 8 && hole["depth_mm"]!.GetValue<double>() == 20 &&
               !hole["through"]!.GetValue<bool>(), "explicit hole builder dimensions map to normalized feature properties");

        var expressions = normalizer.Normalize(source with { Expressions =
            [new("label", "\"Housing\"", null, null, true, "String", "Housing"),
             new("enabled", "true", null, null, true, "Boolean", BooleanValue: true)] });
        Assert(expressions["parameters"]![0]!["text"]!.GetValue<string>() == "Housing" &&
               expressions["parameters"]![1]!["text"]!.GetValue<string>() == "true" &&
               expressions["parameters"]![1]!["value"] is null, "nonnumeric expressions remain typed evidence");
        Assert(metadata["configurations"]![0]!["active"]!.GetValue<string>() == source.ActiveArrangement,
            "NX arrangement maps to cross-CAD configuration");

        var units = normalizer.Normalize(source with { Expressions =
            [new("a", "1", 1, "Inch", true), new("b", "2", 2, "Degrees", false), new("c", "3", 3, "Furlong", false), new("d", "4", 4, null, false)] })["parameters"]!;
        Assert(units[0]!["value"]!.GetValue<double>() == 25.4 && units[0]!["unit"]!.GetValue<string>() == "mm" &&
               units[0]!["source_value"]!.GetValue<double>() == 1 && units[1]!["unit"]!.GetValue<string>() == "deg" &&
               units[2]!["value"] is null && units[2]!["source_unit"]!.GetValue<string>() == "Furlong" &&
               units[3]!["value"]!.GetValue<double>() == 4 && units[3]!["unit"] is null,
            "expressions use mm and degrees, and an unknown unit never looks like a plain number");

        JsonObject Dimension(string type, double upper, double lower) => new()
        {
            ["native_type"] = "RadialDimension", ["native_part_units"] = "millimeter", ["native_computed_size"] = 8.0,
            ["native_upper_tolerance"] = upper, ["native_lower_tolerance"] = lower, ["native_tolerance_type"] = type
        };
        var shown = normalizer.Normalize(drawing with { DrawingEntities =
        [
            new("none", "dimension", 1, Properties: Dimension("None", .1, -.1)),
            new("line", "dimension", 1, Properties: Dimension("BilateralOneLine", .1, 0)),
            new("above", "dimension", 1, Properties: Dimension("UnilateralAbove", .1, -.2)),
            new("basic", "dimension", 1, Properties: Dimension("Basic", .1, -.1)),
            new("fit", "dimension", 1, Properties: Dimension("LimitsAndFits", .1, -.1)),
            new("frame", "gdt", 1, "0.02", Properties: new JsonObject { ["native_type"] = "DraftingFcf" }),
            new("letter", "gdt", 1, "A", Properties: new JsonObject { ["native_type"] = "DraftingDatum" }),
            new("symbol", "gdt", 1, "?", Properties: new JsonObject { ["native_type"] = "SomethingElse" })
        ] })["drawings"]![0]!;
        var rows = shown["entities"]!.AsArray().ToDictionary(item => item!["id"]!.GetValue<string>(), item => item!.AsObject());
        Assert(!rows["none"].ContainsKey("upper") && !rows["none"].ContainsKey("tolerance_text") &&
               rows["line"]["lower"]!.GetValue<double>() == -.1 && rows["above"]["lower"]!.GetValue<double>() == 0 &&
               rows["basic"]["basic"]!.GetValue<bool>() && !rows["basic"].ContainsKey("upper") &&
               rows["fit"]["tolerance_text"]!.GetValue<string>() == "LimitsAndFits",
            "numbers that NX keeps for a tolerance count only when the dimension shows it");
        Assert(rows["frame"]["type"]!.GetValue<string>() == "GDT" && rows["letter"]["type"]!.GetValue<string>() == "DATUM" &&
               rows["symbol"]["type"]!.GetValue<string>() == "OTHER" && !shown["tolerances_complete"]!.GetValue<bool>(),
            "a symbol that nobody can name may be a tolerance");

        var pmi = normalizer.Normalize(source with { Pmi =
        [
            new("size", "Dimension", "1", Properties: new JsonObject
            {
                ["dimension_type"] = "Linear", ["native_dimension_value"] = 1.0, ["native_dimension_value_unit"] = "inch",
                ["native_upper_delta"] = .01, ["native_lower_delta"] = -.01, ["reference"] = false, ["basic"] = false,
                ["display_instances"] = new JsonArray(new JsonObject { ["dimension"] = new JsonObject
                    { ["native_type"] = "PmiDiameterDimension", ["native_tolerance_type"] = "BilateralOneLine" } })
            }),
            new("place", "FeatureControlFrame", "x", Properties: new JsonObject
            {
                ["native_part_units"] = "millimeter", ["characteristic"] = "ProfileOfASurface",
                ["frames"] = new JsonArray(new JsonObject
                {
                    ["tolerance_text"] = "0.2",
                    ["primary_datum_references"] = new JsonArray(new JsonObject { ["label"] = "A", ["material_modifier"] = "None" }),
                    ["secondary_datum_references"] = new JsonArray(new JsonObject { ["label"] = "B", ["material_modifier"] = "MaximumMaterialCondition" })
                })
            }),
            new("datum", "Datum", "", Properties: new JsonObject { ["datum_label"] = "A" })
        ] });
        var annotations = pmi["pmi"]!;
        Assert(annotations[0]!["value"]!.GetValue<double>() == 25.4 && annotations[0]!["upper"]!.GetValue<double>() == .254 &&
               annotations[0]!["subtype"]!.GetValue<string>() == "diameter" && annotations[0]!["reference"] is null,
            "a model dimension has its value and tolerance in mm");
        Assert(annotations[1]!["type"]!.GetValue<string>() == "GDT" && annotations[1]!["subtype"]!.GetValue<string>() == "surface_profile" &&
               annotations[1]!["value"]!.GetValue<double>() == .2 && annotations[1]!["datums"]![0]!["modifiers"] is null &&
               annotations[1]!["datums"]![1]!["modifiers"]![0]!.GetValue<string>() == "maximum_material_condition",
            "a feature control frame has its size and datums");
        Assert(annotations[2]!["type"]!.GetValue<string>() == "DATUM" && annotations[2]!["text"]!.GetValue<string>() == "A", "a datum shows its letter");

        var raw = NxFeatureProperties.Normalize(new NxFeature("h2", "Hole", "HOLE", false, new JsonObject
            { ["native_HoleDepth"] = 1.0, ["native_HoleDepth_unit"] = "Inch", ["HoleDepth_mm"] = 25.4, ["native_ThreadType"] = "Cut" }));
        Assert(raw.Count == 2 && raw["depth_mm"]!.GetValue<double>() == 25.4 && raw["native_ThreadType"] is not null,
            "a setting is there once, in mm");

        var outputDirectory = Environment.GetEnvironmentVariable("MODELRYX_NX_PROPERTY_EVIDENCE");
        if (!string.IsNullOrWhiteSpace(outputDirectory))
        {
            Directory.CreateDirectory(outputDirectory);
            foreach (var pair in new[] { ("identity", identity), ("mixed", metadata), ("attributes", attributeMetadata), ("components", componentMetadata),
                         ("features", features), ("expressions", expressions), ("pmi", pmi) })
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
