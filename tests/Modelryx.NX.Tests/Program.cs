using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using Modelryx.NX.Automation;
using Modelryx.NX.Core;

MetadataSamples.Write();

static void Assert(bool condition, string message) { if (!condition) throw new Exception($"Assertion failed: {message}"); }
static void AssertInvalid(Action action, string message)
{
    try { action(); }
    catch (InvalidDataException) { return; }
    throw new Exception($"Assertion failed: {message}");
}
await NxLocalPackageValidationChecks.RunAsync();
await RelatedDrawingChecks.RunAsync();
var originalContext = SynchronizationContext.Current;
var nativeThread = Environment.CurrentManagedThreadId;
var threadResult = Modelryx.NX.Adapter.NxMainThreadContext.Run(async () =>
{
    Assert(Environment.CurrentManagedThreadId == nativeThread, "native workflow begins on initial thread");
    await Task.Yield();
    Assert(Environment.CurrentManagedThreadId == nativeThread, "native continuation remains on initial thread");
    var context = SynchronizationContext.Current!;
    await Task.Run(() => context.Send(_ =>
        Assert(Environment.CurrentManagedThreadId == nativeThread, "cross-thread Send returns to initial thread"), null));
    await Task.Delay(1);
    Assert(Environment.CurrentManagedThreadId == nativeThread, "delayed native continuation remains on initial thread");
    return 42;
});
Assert(threadResult == 42 && SynchronizationContext.Current == originalContext,
    "native thread pump returns result and restores previous context");
AssertInvalid(() => Modelryx.NX.Adapter.NxMainThreadContext.Run<int>(async () =>
{
    await Task.Yield();
    throw new InvalidDataException("Expected asynchronous failure.");
}), "native thread pump propagates asynchronous failure");
Assert(SynchronizationContext.Current == originalContext, "native thread pump restores context after failure");

var identity = new[] { 1d, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1 };
var snapshot = new NxSnapshot("gearbox.prt", "NX 2412", "assembly", "Gearbox", "ASM-100", "A", "Test assembly", "millimeter",
    new NxPhysical(12000, 8000, .2, 2700, "Aluminum", new Bounds3(new Point3(-10, 0, 0), new Point3(90, 80, 60))),
    [new NxExpression("width", "100", 100, "mm", true)],
    [new NxFeature("feature:1", "Extrude", "EXTRUDE", false), new NxFeature("feature:2", "Hole", "HOLE", false)],
    [new NxOccurrence("occ:1", "Gear 1", "prototype:gear", null, "components/gear.prt", identity, false, true, "loaded", "MODEL", "Default", "GEAR-1", "B"),
     new NxOccurrence("occ:2", "Missing bearing", "prototype:bearing", null, "components/bearing.prt", identity, false, false, "missing")],
    [], null, null, "MODEL", "Default", "gearbox.prt", "gearbox.prt");

var metadata = new MetadataNormalizer().Normalize(snapshot);
PropertyCoverageChecks.Run(snapshot);
ParityChecks.Run(snapshot);
Assert(metadata["source"]?["system"]?.GetValue<string>() == "siemens_nx", "source system");
var licenseMetadata = new MetadataNormalizer().Normalize(snapshot with
{
    License = new NxLicenseEvidence("REQUIRED_FEATURES_PRESENT",
        [new NxLicenseFeatureState("UG GATEWAY", true, true, true)], ["UG GATEWAY"])
});
Assert(licenseMetadata["native"]?["license"]?["status"]?.GetValue<string>() == "REQUIRED_FEATURES_PRESENT" &&
       licenseMetadata["native"]?["license"]?["features"]?[0]?["reserved_in_adapter"]?.GetValue<bool>() == true,
    "native license evidence records configured feature state without inferring a production qualification");
AssertInvalid(() => new MetadataNormalizer().Normalize(snapshot with
{
    License = new NxLicenseEvidence("OBSERVED",
        [new NxLicenseFeatureState("duplicate", true, false, false), new NxLicenseFeatureState("DUPLICATE", true, false, false)], [])
}), "duplicate native license feature evidence rejected");
Assert(metadata["identity"]?["kind"]?.GetValue<string>() == "assembly", "assembly kind");
Assert(metadata["geometry"]?["center"]?["x_mm"]?.GetValue<double>() == 40, "negative-coordinate bounds center");
Assert(metadata["schema_version"]?.GetValue<string>() == "2.0" && metadata["source"]?["native_units"]?.GetValue<string>() == "millimeter",
    "version 2 names the unit of the file");
Assert(metadata["features"]?["items"]?[1]?["type"]?.GetValue<string>() == "HOLE" &&
       metadata["features"]?["items"]?[1]?["operation"]?.GetValue<string>() == "cut" &&
       metadata["features"]?["items"]?[0]?["operation"] is null, "a hole cuts, and what NX does not say is left out");
Assert(metadata["configurations"]?[0]?["kind"]?.GetValue<string>() == "arrangement" &&
       metadata["configurations"]?[1]?["active"]?.GetValue<string>() == "MODEL" && metadata["properties"] is null,
    "arrangement and reference set are configurations and no custom properties");
Assert(metadata["assembly"]?["definitions"]?.AsArray().Count == 2, "prototype identities stay distinct");
Assert(metadata["assembly"]?["definitions"]?[1]?["status"]?.GetValue<string>() == "missing" &&
       metadata["assembly"]?["definitions"]?[1]?["kind"] is null, "missing prototype visible, without a guess that it is a part");
Assert(metadata["assembly"]?["components"]?[0]?["definition_id"]?.GetValue<string>() == "prototype:gear" &&
       metadata["assembly"]?["components"]?[0]?["reference_set"]?.GetValue<string>() == "MODEL" &&
       metadata["assembly"]?["components"]?[0]?["visible"]?.GetValue<bool>() == true,
    "normalized component retains native prototype and display context without inferring revision identity");
Assert(metadata["assembly"]?["components"]?[0]?["reference"] is null &&
       metadata["assembly"]?["components"]?[0]?["substitute"] is null &&
       metadata["assembly"]?["components"]?[0]?["bom"]?["structure"] is null,
    "unavailable reference and substitute modes are left out rather than being inferred as false");
var knownReferenceMetadata = new MetadataNormalizer().Normalize(snapshot with
{
    Occurrences = [snapshot.Occurrences[0] with { ReferenceOnly = true, Substitute = false }]
});
Assert(knownReferenceMetadata["assembly"]?["components"]?[0]?["reference"]?.GetValue<bool>() == true &&
       knownReferenceMetadata["assembly"]?["components"]?[0]?["substitute"]?.GetValue<bool>() == false &&
       knownReferenceMetadata["assembly"]?["components"]?[0]?["bom"]?["structure"]?.GetValue<string>() == "REFERENCE",
    "explicit reference-mode evidence remains normalized");
var fullyLoadedKnownModes = snapshot with
{
    Occurrences = snapshot.Occurrences.Select(item => item with
    {
        LoadState = "loaded", ReferenceOnly = false, Substitute = false
    }).ToArray()
};
Assert(new MetadataNormalizer().Normalize(fullyLoadedKnownModes)["quality"]?["sections"]?["assembly"]?["status"]?.GetValue<string>() == "complete",
    "loaded assembly with explicit component modes is complete");
var unavailableModeMetadata = new MetadataNormalizer().Normalize(fullyLoadedKnownModes with
{
    Occurrences = [fullyLoadedKnownModes.Occurrences[0] with { ReferenceOnly = null, Substitute = null }, fullyLoadedKnownModes.Occurrences[1]]
});
Assert(unavailableModeMetadata["quality"]?["sections"]?["assembly"]?["status"]?.GetValue<string>() == "partial" &&
       unavailableModeMetadata["quality"]?["warnings"]?.AsArray().Any(item => item?["text"]?.GetValue<string>().Contains("Reference-only or substitute mode was unavailable") == true) == true,
    "unavailable component modes make assembly evidence partial");
Assert(metadata["quality"]?["sections"]?["assembly"]?["status"]?.GetValue<string>() == "partial", "missing prototype makes assembly partial");
Assert(metadata["quality"]?["sections"]?["properties"]?["status"]?.GetValue<string>() == "complete",
    "metadata without root attribute conflicts is complete");
Assert(metadata["native"]?["attribute_property_coverage"]?["native_attribute_count"]?.GetValue<int>() == 0 &&
       metadata["native"]?["attribute_property_coverage"]?["typed_attribute_count"]?.GetValue<int>() == 0,
    "metadata coverage reports an empty root attribute collection");
Assert(metadata["assembly"]?["components"]?[0]?["transform"]?.AsArray().Count == 16, "transform retained");
var reservedAttributeMetadata = new MetadataNormalizer().Normalize(snapshot with
{
    Attributes = new Dictionary<string, JsonNode?> { ["NATIVE_UNITS"] = JsonValue.Create("own value") }
});
Assert(reservedAttributeMetadata["properties"]?["NATIVE_UNITS"]?.GetValue<string>() == "own value" &&
       reservedAttributeMetadata["source"]?["native_units"]?.GetValue<string>() == "millimeter" &&
       reservedAttributeMetadata["quality"]?["sections"]?["properties"]?["status"]?.GetValue<string>() == "complete",
    "the worker writes nothing of its own among the properties, so an attribute cannot collide with it");
var ambiguousRootAttributeMetadata = new MetadataNormalizer().Normalize(snapshot with
{
    Attributes = new Dictionary<string, JsonNode?>
    {
        ["CUSTOM_CODE"] = JsonValue.Create("first"),
        ["custom_code"] = JsonValue.Create("second"),
        [" PADDED"] = JsonValue.Create("third"),
        [" "] = JsonValue.Create("blank")
    }
});
var ambiguousRootProperties = ambiguousRootAttributeMetadata["properties"]?.AsObject() ?? [];
Assert(!ambiguousRootProperties.ContainsKey("CUSTOM_CODE") &&
       !ambiguousRootProperties.ContainsKey("custom_code") &&
       !ambiguousRootProperties.ContainsKey(" PADDED") &&
       !ambiguousRootProperties.ContainsKey(" ") &&
       ambiguousRootAttributeMetadata["quality"]?["sections"]?["properties"]?["status"]?.GetValue<string>() == "partial" &&
       ambiguousRootAttributeMetadata["native"]?["attribute_property_coverage"]?["native_attribute_property_count"]?.GetValue<int>() == 0 &&
       ambiguousRootAttributeMetadata["native"]?["attribute_property_coverage"]?["native_attribute_native_only_count"]?.GetValue<int>() == 4 &&
       ambiguousRootAttributeMetadata["native"]?["unpromoted_attribute_properties"]?.AsArray().Count == 4 &&
       ambiguousRootAttributeMetadata["native"]?["unpromoted_attribute_properties"]?[0]?["reason"]?.GetValue<string>() == "duplicate_title" &&
       ambiguousRootAttributeMetadata["native"]?["unpromoted_attribute_properties"]?[2]?["reason"]?.GetValue<string>() == "noncanonical_title" &&
       ambiguousRootAttributeMetadata["native"]?["unpromoted_attribute_properties"]?[3]?["reason"]?.GetValue<string>() == "invalid_title",
    "ambiguous or noncanonical root titles remain native-only rather than selecting an arbitrary property value");
var typedAttributeMetadata = new MetadataNormalizer().Normalize(snapshot with
{
    Attributes = new Dictionary<string, JsonNode?> { ["TAKEN"] = JsonValue.Create("root") },
    TypedAttributes =
    [
        new NxAttribute("DB_PART_NO", "string", StringValue: "BRACKET-42"),
        new NxAttribute("TARGET_MASS", "real", NumberValue: 1.25, Unit: "Kilogram"),
        new NxAttribute("INSPECTION_COUNT", "integer", IntegerValue: 3),
        new NxAttribute("RELEASED", "boolean", BooleanValue: true),
        new NxAttribute("DUPLICATE", "string", StringValue: "first"),
        new NxAttribute("duplicate", "string", StringValue: "second"),
        new NxAttribute("taken", "string", StringValue: "typed"),
        new NxAttribute("UNSUPPORTED", "blob"),
        new NxAttribute(" PADDED_TYPED ", "string", StringValue: "native-only")
    ]
});
var typedProperties = typedAttributeMetadata["properties"]!.AsObject();
Assert(typedProperties["DB_PART_NO"]?.GetValue<string>() == "BRACKET-42" &&
       typedProperties["TARGET_MASS"]?.GetValue<double>() == 1.25 &&
       typedProperties["INSPECTION_COUNT"]?.GetValue<int>() == 3 &&
       typedProperties["RELEASED"]?.GetValue<bool>() == true,
    "unambiguous scalar NX root attributes are promoted to generic metadata properties");
Assert(!typedProperties.ContainsKey("DUPLICATE") &&
       typedProperties["TAKEN"]?.GetValue<string>() == "root" && !typedProperties.ContainsKey("taken") &&
       !typedProperties.ContainsKey("UNSUPPORTED") &&
       !typedProperties.ContainsKey(" PADDED_TYPED ") &&
       typedAttributeMetadata["quality"]?["sections"]?["properties"]?["status"]?.GetValue<string>() == "partial" &&
       typedAttributeMetadata["quality"]?["warnings"]?.AsArray().Count(item =>
           item?["text"]?.GetValue<string>().Contains("Typed NX attribute") == true) == 4,
    "ambiguous, repeated, unsupported, and noncanonical typed attributes remain native-only evidence and make metadata partial");
Assert(typedAttributeMetadata["native"]?["promoted_attribute_properties"]?[0]?["property"]?.GetValue<string>() == "DB_PART_NO" &&
       typedAttributeMetadata["native"]?["promoted_attribute_properties"]?[1]?["unit"]?.GetValue<string>() == "Kilogram" &&
       typedAttributeMetadata["native"]?["promoted_attribute_properties"]?.AsArray().Count == 4 &&
       typedAttributeMetadata["native"]?["attribute_property_coverage"]?["typed_attribute_count"]?.GetValue<int>() == 9 &&
       typedAttributeMetadata["native"]?["attribute_property_coverage"]?["typed_attribute_property_count"]?.GetValue<int>() == 4 &&
       typedAttributeMetadata["native"]?["attribute_property_coverage"]?["typed_attribute_native_only_count"]?.GetValue<int>() == 5 &&
       typedAttributeMetadata["native"]?["unpromoted_attribute_properties"]?.AsArray().Count == 5 &&
       typedAttributeMetadata["native"]?["unpromoted_attribute_properties"]?[0]?["reason"]?.GetValue<string>() == "duplicate_title" &&
       typedAttributeMetadata["native"]?["unpromoted_attribute_properties"]?[2]?["reason"]?.GetValue<string>() == "property_name_collision" &&
       typedAttributeMetadata["native"]?["unpromoted_attribute_properties"]?[3]?["reason"]?.GetValue<string>() == "unsupported_scalar_value" &&
       typedAttributeMetadata["native"]?["unpromoted_attribute_properties"]?[4]?["reason"]?.GetValue<string>() == "noncanonical_title",
    "promoted metadata properties retain provenance and attribute coverage counts");
AssertInvalid(() => new MetadataNormalizer().Normalize(snapshot with { Physical = snapshot.Physical! with { MassKg = -1 } }),
    "negative recorded part mass rejected");
AssertInvalid(() => new MetadataNormalizer().Normalize(snapshot with
{
    Occurrences = [snapshot.Occurrences[0] with { Physical = snapshot.Physical! with { DensityKgM3 = double.PositiveInfinity } }]
}), "non-finite component physical evidence rejected");
AssertInvalid(() => new MetadataNormalizer().Normalize(snapshot with
{
    Bodies = [new NxBody("body", "Body", "solid", true, true, snapshot.Physical! with { VolumeMm3 = -1 })]
}), "negative body physical evidence rejected");
AssertInvalid(() => new MetadataNormalizer().Normalize(snapshot with
{
    Physical = snapshot.Physical! with { Bounds = new Bounds3(new Point3(2, 0, 0), new Point3(1, 1, 1)) }
}), "inverted recorded bounds rejected");
AssertInvalid(() => new MetadataNormalizer().Normalize(snapshot with
{
    Physical = snapshot.Physical! with { Bounds = new Bounds3(new Point3(-double.MaxValue, 0, 0), new Point3(double.MaxValue, 1, 1)) }
}), "overflowing recorded bounds rejected");
AssertInvalid(() => new MetadataNormalizer().Normalize(snapshot with
{
    Expressions = [new NxExpression("bad", null, double.NaN, null, true)]
}), "non-finite expression rejected");
AssertInvalid(() => new MetadataNormalizer().Normalize(snapshot with
{
    TypedAttributes = [new NxAttribute("bad", "number", NumberValue: double.NaN)]
}), "non-finite attribute rejected");
AssertInvalid(() => new MetadataNormalizer().Normalize(snapshot with
{
    Pmi = [new NxPmiEntity("bad", "GDT", null, double.NaN)]
}), "non-finite PMI rejected");
AssertInvalid(() => new MetadataNormalizer().Normalize(snapshot with
{
    DrawingEntities = [new NxDrawingEntity("bad", "DIMENSION", 1, Value: double.PositiveInfinity)]
}), "non-finite drawing entity rejected");
AssertInvalid(() => new MetadataNormalizer().Normalize(snapshot with
{
    DrawingSheets = [new NxDrawingSheet("sheet", "Sheet", 1, -1, 1, 0)]
}), "invalid drawing sheet size rejected");
AssertInvalid(() => new MetadataNormalizer().Normalize(snapshot with { Expressions = null! }),
    "missing required snapshot collections rejected");
AssertInvalid(() => new MetadataNormalizer().Normalize(snapshot with { Units = "" }), "missing native units rejected");
AssertInvalid(() => new MetadataNormalizer().Normalize(snapshot with { SourceFilename = "folder/part.prt" }), "snapshot source path rejected");
AssertInvalid(() => new MetadataNormalizer().Normalize(snapshot with { SourceFilename = "part.txt" }), "snapshot non-NX source rejected");
AssertInvalid(() => new MetadataNormalizer().Normalize(snapshot with { Warnings = [""] }), "blank snapshot warning rejected");
AssertInvalid(() => new MetadataNormalizer().Normalize(snapshot with {
    DrawingSheets = [new NxDrawingSheet("s", "Sheet", 1, 1, 1, 0)],
    DrawingEntities = [new NxDrawingEntity("d", "VIEW", 2)] }), "drawing entity must refer to a recorded page");
AssertInvalid(() => new MetadataNormalizer().Normalize(snapshot with { Features = [new NxFeature("", "feature", "HOLE", false)] }),
    "missing feature identity rejected");
AssertInvalid(() => new MetadataNormalizer().Normalize(snapshot with { Features = [snapshot.Features[0], snapshot.Features[0]] }),
    "duplicate feature identity rejected");
AssertInvalid(() => new MetadataNormalizer().Normalize(snapshot with { Pmi = [new NxPmiEntity("p", "GDT", null), new NxPmiEntity("p", "GDT", null)] }),
    "duplicate PMI identity rejected");
AssertInvalid(() => new MetadataNormalizer().Normalize(snapshot with { DrawingEntities = [new NxDrawingEntity("d", "VIEW", 1), new NxDrawingEntity("d", "VIEW", 2)] }),
    "duplicate drawing entity identity rejected");
AssertInvalid(() => new MetadataNormalizer().Normalize(snapshot with { TypedAttributes = [new NxAttribute("a", " ")] }),
    "missing typed attribute value type rejected");
AssertInvalid(() => new MetadataNormalizer().Normalize(snapshot with { Bodies = [
    new NxBody("body", "A", "solid", true, true), new NxBody("body", "B", "solid", true, true)] }),
    "duplicate body identity rejected");
AssertInvalid(() => new MetadataNormalizer().Normalize(snapshot with { Pmi = [new NxPmiEntity("", "GDT", null)] }),
    "missing PMI identity rejected");
AssertInvalid(() => new MetadataNormalizer().Normalize(snapshot with { DrawingEntities = [new NxDrawingEntity("id", "DIMENSION", 0)] }),
    "invalid drawing entity page rejected");
AssertInvalid(() => new MetadataNormalizer().Normalize(snapshot with { DrawingSheets = [
    new NxDrawingSheet("sheet", "A", 1, 1, 1, 0), new NxDrawingSheet("sheet", "B", 2, 1, 1, 0)] }),
    "duplicate drawing sheet identity rejected");
Assert(new MetadataNormalizer().Normalize(snapshot with { Physical = snapshot.Physical! with { Bounds = null } })
    ["quality"]?["sections"]?["geometry"]?["status"]?.GetValue<string>() == "partial", "missing bounds do not claim complete geometry");
Assert(new MetadataNormalizer().Normalize(snapshot with { Physical = snapshot.Physical! with { VolumeMm3 = null } })
    ["quality"]?["sections"]?["geometry"]?["status"]?.GetValue<string>() == "partial", "missing volume does not claim complete geometry");
Assert(new MetadataNormalizer().Normalize(snapshot with { Physical = snapshot.Physical! with { SurfaceAreaMm2 = null } })
    ["quality"]?["sections"]?["geometry"]?["status"]?.GetValue<string>() == "partial", "missing area does not claim complete geometry");
Assert(new MetadataNormalizer().Normalize(snapshot with { Physical = snapshot.Physical! with { DensityKgM3 = null } })
    ["quality"]?["sections"]?["physical"]?["status"]?.GetValue<string>() == "partial", "missing density does not claim complete physical evidence");
Assert(new MetadataNormalizer().Normalize(snapshot with { Features = [],
    Warnings = ["features extraction was unavailable: fixture failure"] })
    ["quality"]?["sections"]?["features"]?["status"]?.GetValue<string>() == "partial", "failed feature collection does not claim complete quality");
var largeCenter = new Bounds3(new Point3(double.MaxValue / 2, 0, 0), new Point3(double.MaxValue, 1, 1)).Center;
Assert(double.IsFinite(largeCenter.XMm), "bounds center avoids addition overflow");
var preview = PreviewManifestBuilder.Build(snapshot with
{
    Occurrences = [snapshot.Occurrences[0] with { Id = "nx-root" },
        snapshot.Occurrences[1] with { ParentId = "nx-root" }]
});
Assert(preview["rootOccurrenceId"]?.GetValue<string>() == "nx-root-root", "preview root avoids occurrence collision");
Assert(preview["items"]?[1]?["parentOccurrenceId"]?.GetValue<string>() == "nx-root-root" &&
       preview["items"]?[2]?["parentOccurrenceId"]?.GetValue<string>() == "nx-root",
    "preview retains occurrence hierarchy");
Assert(preview["items"]?[1]?["renderOccurrenceIds"] is null,
    "preview does not claim an unverified geometry binding");
Assert(preview["items"]!.AsArray().All(item =>
    !string.IsNullOrWhiteSpace(item?["partId"]?.GetValue<string>()) &&
    !string.IsNullOrWhiteSpace(item?["occurrenceId"]?.GetValue<string>()) &&
    !string.IsNullOrWhiteSpace(item?["name"]?.GetValue<string>())),
    "every NX preview item satisfies the viewer's navigation identity contract");
Assert(preview["items"]?[0]?["nodeType"]?.GetValue<string>() == "assembly" &&
       preview["items"]?[1]?["nodeType"]?.GetValue<string>() == "assembly" &&
       preview["items"]?[2]?["nodeType"]?.GetValue<string>() == "part" &&
       preview["items"]?[2]?["properties"]?["load_state"]?.GetValue<string>() == "missing",
    "preview classifies nested assemblies and retains missing placements as part navigation evidence");
var repeatedPreview = PreviewManifestBuilder.Build(snapshot with
{
    Occurrences = [snapshot.Occurrences[0], snapshot.Occurrences[0] with { Id = "repeat-placement" }]
});
Assert(repeatedPreview["items"]?[1]?["partId"]?.GetValue<string>() ==
       repeatedPreview["items"]?[2]?["partId"]?.GetValue<string>() &&
       repeatedPreview["items"]?[1]?["occurrenceId"]?.GetValue<string>() !=
       repeatedPreview["items"]?[2]?["occurrenceId"]?.GetValue<string>(),
    "preview placements share a local prototype key while retaining distinct occurrence IDs");
Assert(repeatedPreview["items"]!.AsArray().All(item => item?["renderOccurrenceId"] is null && item?["renderOccurrenceIds"] is null),
    "navigation-only preview never invents render-node bindings");
var hiddenPreview = PreviewManifestBuilder.Build(snapshot with
{
    Occurrences = [snapshot.Occurrences[1] with { ParentId = "occ:1", Visible = true },
        snapshot.Occurrences[0] with { Visible = false }]
});
Assert(hiddenPreview["items"]?[1]?["display"]?["visible"]?.GetValue<bool>() == false,
    "preview inherits hidden ancestor visibility even when children precede parents");
var unmeasured = new MetadataNormalizer().Normalize(snapshot with { Physical = null });
Assert(unmeasured["geometry"] is null && unmeasured["physical"] is null &&
       unmeasured["quality"]?["sections"]?["geometry"]?["status"]?.GetValue<string>() == "unavailable",
    "geometry that nobody measured is left out, not sent as zero");
Assert(new MetadataNormalizer().Normalize(snapshot with { Physical = snapshot.Physical! with { VolumeMm3 = null } })
    ["geometry"]?.AsObject().ContainsKey("volume_mm3") == false, "a missing volume is left out");
AssertInvalid(() => PreviewManifestBuilder.Build(snapshot with
{
    Occurrences = [snapshot.Occurrences[0] with { ParentId = "missing" }]
}), "preview rejects invalid hierarchy");
AssertInvalid(() => PreviewManifestBuilder.Build(snapshot with { DisplayName = " " }), "preview requires a root display name");

var repeatedOne = snapshot.Occurrences[0] with
{
    Id = "occ:repeat-1", Name = "Gear placement 1", ParentId = null,
    ReferenceSet = "MODEL", Arrangement = "Service"
};
var unassignedDrawing = new MetadataNormalizer().Normalize(snapshot with
{
    DocumentType = "drawing", Occurrences = [], Physical = null,
    DrawingSheets = [new NxDrawingSheet("sheet", "Sheet 1", 1, 210, 297, 0)],
    UnassignedDrawingEntities = [new NxUnassignedDrawingEntity("unplaced-note", "note", "Native note text")]
});
Assert(unassignedDrawing["native"]?["unassigned_drawing_entities"]?[0]?["text"]?.GetValue<string>() == "Native note text" &&
       unassignedDrawing["drawings"]?[0]?["entities"] is null &&
       unassignedDrawing["identity"]?["kind"]?.GetValue<string>() == "drawing" &&
       unassignedDrawing["quality"]?["sections"]?["drawings"]?["status"]?.GetValue<string>() == "partial",
    "native unassigned annotation text is retained without inventing a normalized sheet association");
var bundleParent = snapshot.Occurrences[0] with
{
    Id = "sub", PrototypeId = "prototype:sub", PrototypePath = "sub.prt", DocumentKind = "subassembly",
    Transform = NxTransformConverter.FromRotationTranslation([0, -1, 0, 1, 0, 0, 0, 0, 1], [10, 0, 0], "millimeter")
};
var bundleLeaf = snapshot.Occurrences[0] with
{
    Id = "leaf-1", ParentId = "sub", Transform = NxTransformConverter.FromRotationTranslation(
        [1, 0, 0, 0, 1, 0, 0, 0, 1], [5, 0, 0], "millimeter")
};
var bundleRepeat = bundleLeaf with { Id = "leaf-2", ParentId = null, Transform = identity };
var bundleSnapshot = snapshot with { Occurrences = [bundleLeaf, bundleRepeat, bundleParent] };
var componentPlan = NxComponentBundlePlanner.Build(bundleSnapshot);
var ownedPlan = NxComponentBundlePlanner.Build(bundleSnapshot with
{
    WorkPart = "root.prt", HasOwnGeometry = true,
    Occurrences = [bundleParent with { HasOwnGeometry = true }, bundleLeaf, bundleRepeat]
});
Assert(ownedPlan.Count == 4 && ownedPlan[0].OccurrenceId == "nx-root" &&
       ownedPlan[0].NodeType == "assembly" && ownedPlan.Single(item => item.OccurrenceId == "sub").NodeType == "assembly",
    "assembly-owned root and subassembly bodies coexist with component geometry without collapsing occurrences");
AssertInvalid(() => NxComponentBundlePlanner.Build(bundleSnapshot with { HasOwnGeometry = true, WorkPart = null }),
    "root-owned geometry requires explicit native source evidence");
Assert(componentPlan.Count == 2 && componentPlan[0].File == componentPlan[1].File &&
       componentPlan[0].OccurrenceId != componentPlan[1].OccurrenceId,
    "component plan deduplicates geometry without collapsing repeated placements");
var referenceSetPlan = NxComponentBundlePlanner.Build(bundleSnapshot with
{
    Occurrences = [bundleRepeat with { ReferenceSet = "MODEL" },
        bundleRepeat with { Id = "different-set", ReferenceSet = "DETAIL" }]
});
Assert(referenceSetPlan.Count == 2 && referenceSetPlan[0].File != referenceSetPlan[1].File &&
       referenceSetPlan[0].PartId == referenceSetPlan[1].PartId,
    "component plan exports separate geometry for distinct reference sets of the same prototype");
var nestedComponent = componentPlan.Single(item => item.OccurrenceId == "leaf-1");
Assert(nestedComponent.Transform[3] == 10 && nestedComponent.Transform[7] == 5 &&
       nestedComponent.TransformUnits == "millimeter" && nestedComponent.PartId == bundleLeaf.PrototypeId,
    "component plan composes parent-local rotations and translations into world millimeters");
AssertInvalid(() => NxComponentBundlePlanner.Build(bundleSnapshot with
{
    Occurrences = [bundleRepeat, bundleRepeat with { Id = "different-revision", Revision = "different" }]
}), "component plan rejects conflicting revisions sharing a prototype identity");
AssertInvalid(() => NxComponentBundlePlanner.Build(bundleSnapshot with
{
    Occurrences = [bundleRepeat with { LoadState = "missing", PrototypePath = null }]
}), "component plan cannot silently omit visible unresolved geometry");
var hiddenBundle = NxComponentBundlePlanner.Build(bundleSnapshot with
{
    Occurrences = [bundleParent with { Suppressed = true }, bundleLeaf with { LoadState = "missing", PrototypePath = null }, bundleRepeat]
});
Assert(hiddenBundle.Count == 1 && hiddenBundle[0].OccurrenceId == "leaf-2",
    "suppressed ancestors exclude descendant geometry before resolving its missing prototype");
AssertInvalid(() => NxComponentBundlePlanner.Build(bundleSnapshot with { Occurrences = [bundleRepeat with { Visible = false }] }),
    "component plan rejects an empty visible geometry result");
var bundleJson = JsonSerializer.Serialize(componentPlan, new JsonSerializerOptions(JsonSerializerDefaults.Web));
Assert(!bundleJson.Contains("prototypePath") && !bundleJson.Contains("referenceSet") && bundleJson.Contains("occurrenceId"),
    "converter manifest carries explicit identities without leaking planner-only source fields");
var repeatedTwo = repeatedOne with { Id = "occ:repeat-2", Name = "Gear placement 2" };
var nestedMissing = snapshot.Occurrences[1] with
{
    Id = "occ:nested-missing", ParentId = repeatedOne.Id, Arrangement = "Service",
    LoadDiagnostic = "Prototype was not readable in the reconstructed package workspace."
};
var orderedOccurrences = NxAssemblyGraph.Build([
    new NxOccurrenceEvidence(nestedMissing, 0),
    new NxOccurrenceEvidence(repeatedOne, 1),
    new NxOccurrenceEvidence(repeatedTwo, 0)
]);
Assert(orderedOccurrences.Select(item => item.Id).SequenceEqual([
    "occ:repeat-2", "occ:repeat-1", "occ:nested-missing"
]), "assembly graph preserves sibling order and emits parents before children");
Assert(orderedOccurrences[0].SiblingOrder == 0 && orderedOccurrences[1].SiblingOrder == 1 &&
       orderedOccurrences[2].SiblingOrder == 0,
    "assembly graph preserves native sibling order as explicit occurrence evidence");
var orderedMetadata = new MetadataNormalizer().Normalize(snapshot with { Occurrences = orderedOccurrences });
Assert(orderedMetadata["assembly"]?["components"]?[0]?["order"]?.GetValue<int>() == 0 &&
       orderedMetadata["assembly"]?["components"]?[1]?["order"]?.GetValue<int>() == 1 &&
       orderedMetadata["assembly"]?["components"]?[2]?["order"]?.GetValue<int>() == 0,
    "normalized metadata retains explicit occurrence sibling order");
Assert(orderedMetadata["assembly"]?["components"]?[2]?["load_diagnostic"]?.GetValue<string>() ==
       "Prototype was not readable in the reconstructed package workspace.",
    "missing occurrence load diagnostics stay with their placement");
Assert(orderedOccurrences[0].PrototypeId == orderedOccurrences[1].PrototypeId &&
       orderedOccurrences[0].Id != orderedOccurrences[1].Id,
    "repeated prototype placements retain distinct occurrence identities");
var groupedMetadata = new MetadataNormalizer().Normalize(snapshot with { Occurrences = [repeatedOne, repeatedTwo] });
Assert(groupedMetadata["assembly"]?["components"]?.AsArray().Count == 2 &&
       groupedMetadata["assembly"]?["definitions"]?.AsArray().Count == 1 &&
       groupedMetadata["assembly"]?["components"]?[0]?["definition_id"]?.GetValue<string>() ==
       groupedMetadata["assembly"]?["components"]?[1]?["definition_id"]?.GetValue<string>(),
    "repeated placements share one definition without flattening occurrences");
var revisionSeparatedMetadata = new MetadataNormalizer().Normalize(snapshot with
{
    Occurrences =
    [
        repeatedOne with { PartNumber = "GEAR", Revision = "A" },
        repeatedTwo with { PartNumber = "GEAR", Revision = "B" }
    ]
});
Assert(revisionSeparatedMetadata["assembly"]?["definitions"]?.AsArray().Count == 2 &&
       revisionSeparatedMetadata["assembly"]?["definitions"]?[0]?["revision"]?.GetValue<string>() == "A" &&
       revisionSeparatedMetadata["assembly"]?["definitions"]?[1]?["revision"]?.GetValue<string>() == "B" &&
       revisionSeparatedMetadata["assembly"]?["definitions"]?[1]?["part_number"]?.GetValue<string>() == "GEAR" &&
       revisionSeparatedMetadata["assembly"]?["components"]?[1]?["definition_id"]?.GetValue<string>() ==
       revisionSeparatedMetadata["assembly"]?["definitions"]?[1]?["id"]?.GetValue<string>(),
    "placements with different explicit revisions never share a definition");
Assert(orderedOccurrences[2].LoadState == "missing" &&
       orderedOccurrences[2].Arrangement == "Service" &&
       orderedOccurrences[1].ReferenceSet == "MODEL",
    "nested missing component and configuration evidence remain visible");
var subassemblyMetadata = new MetadataNormalizer().Normalize(snapshot with
{
    Occurrences = [
        repeatedOne with { DocumentKind = "subassembly" },
        repeatedTwo with { ParentId = repeatedOne.Id, DocumentKind = "part" },
        nestedMissing with { Id = "occ:suppressed-subassembly", DocumentKind = "subassembly", Suppressed = true }
    ]
});
Assert(subassemblyMetadata["assembly"]?["definitions"]?.AsArray()
           .Count(item => item?["kind"]?.GetValue<string>() == "assembly") == 2 &&
       subassemblyMetadata["assembly"]?["components"]?[1]?["parent_id"]?.GetValue<string>() == repeatedOne.Id,
    "subassemblies use the explicit kind, and nested parts keep their parent");
AssertInvalid(() => NxAssemblyGraph.Build([new NxOccurrenceEvidence(repeatedOne, -1)]),
    "negative native sibling order rejected");
AssertInvalid(() => NxAssemblyGraph.Validate([repeatedOne with { SiblingOrder = -1 }]),
    "negative occurrence sibling order rejected");
AssertInvalid(() => NxAssemblyGraph.Validate([repeatedOne with { LoadDiagnostic = " " }]),
    "blank occurrence load diagnostic rejected");
AssertInvalid(() => NxAssemblyGraph.Build([null!]), "null occurrence evidence rejected");
AssertInvalid(() => NxAssemblyGraph.Validate([repeatedOne with { Transform = null! }]), "missing occurrence transform rejected");
foreach (var unsafeRelative in new[] { "../part.prt", "components//part.prt", "CON.prt", "part?.prt", "folder./part.prt", "\\root.prt" })
{
    AssertInvalid(() => NxRelativePath.Normalize(unsafeRelative), "non-portable relative path rejected");
    AssertInvalid(() => NxAssemblyGraph.Validate([repeatedOne with { PrototypePath = unsafeRelative }]), "non-portable prototype path rejected");
}
Assert(NxRelativePath.Normalize("components/child.prt") == Path.Combine("components", "child.prt"),
    "portable relative path normalized");
AssertInvalid(() => NxAssemblyGraph.Validate([repeatedOne with { Transform = [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 1, 0, 0, 1] }]),
    "non-affine occurrence transform rejected");
AssertInvalid(() => NxAssemblyGraph.Validate([repeatedOne with { RepresentationMode = "Approximate" }]),
    "unsupported representation mode rejected");
AssertInvalid(() => NxAssemblyGraph.Validate([repeatedOne with { LoadState = "cached" }]),
    "unsupported occurrence load state rejected");
AssertInvalid(() => NxAssemblyGraph.Validate([repeatedOne with { DocumentKind = "drawing" }]),
    "unsupported occurrence document kind rejected");
AssertInvalid(() => NxAssemblyGraph.Validate([repeatedOne with { PositionStatus = "OverConstrained" }]),
    "unsupported occurrence position status rejected");
var deepOccurrences = Enumerable.Range(0, 12000).Select(index => new NxOccurrenceEvidence(
    repeatedOne with { Id = $"deep:{index}", ParentId = index == 0 ? null : $"deep:{index - 1}" }, 0)).ToArray();
var deepGraph = NxAssemblyGraph.Build(deepOccurrences.AsEnumerable().Reverse());
Assert(deepGraph.Count == 12000 && deepGraph[0].Id == "deep:0" && deepGraph[^1].Id == "deep:11999",
    "deep assembly traversal preserves parent order without recursive stack use");
var inchTransform = NxTransformConverter.FromRotationTranslation(
    [0, -1, 0, 1, 0, 0, 0, 0, 1], [-2, 3, 4], "inch");
Assert(Math.Abs(inchTransform[3] - -50.8) < 1e-9 && Math.Abs(inchTransform[7] - 76.2) < 1e-9 &&
       Math.Abs(inchTransform[11] - 101.6) < 1e-9,
    "occurrence translation normalizes to millimeters without losing negative coordinates");
var nxPlateTransform = NxTransformConverter.FromNxOrientation(
    [0, -1, 0, 1, 0, 0, 0, 0, 1], [12.199450209974, 82.379450209974, 17.4], "millimeter");
// Native NX measured this plate's occurrence bounds as X=12.199..132.199 and
// Y=11.219..82.379 for a local 71.16 by 120 mm body.
var plateX = nxPlateTransform[1] * 120 + nxPlateTransform[3];
var plateY = nxPlateTransform[4] * 71.16 + nxPlateTransform[7];
Assert(Math.Abs(plateX - 132.199450209974) < 1e-8 && Math.Abs(plateY - 11.219450209974) < 1e-8,
    "NX orientation axes map plate geometry to measured occurrence bounds");
var childTransform = NxTransformConverter.FromRotationTranslation(
    [1, 0, 0, 0, 1, 0, 0, 0, 1], [1, 0, 0], "millimeter");
var worldTransform = NxTransformConverter.Compose(inchTransform, childTransform);
Assert(Math.Abs(worldTransform[3] - -50.8) < 1e-9 && Math.Abs(worldTransform[7] - 77.2) < 1e-9,
    "nested occurrence transform composes in deterministic row-major convention");
AssertInvalid(() => NxTransformConverter.FromRotationTranslation([1, 0], [0, 0, 0], "millimeter"),
    "incomplete native orientation rejected");
AssertInvalid(() => NxTransformConverter.Compose(identity, identity[..15]),
    "incomplete nested transform rejected");

var optionalWarnings = new List<string>();
var optionalFallback = NxEvidenceCapture.Optional<int>("features",
    () => throw new InvalidOperationException("fixture failure"), 0, optionalWarnings);
Assert(optionalFallback == 0 && optionalWarnings.Single().Contains("features extraction"),
    "optional native evidence failure is field scoped");
try
{
    NxEvidenceCapture.Optional<int>("features", () => throw new OperationCanceledException(), 0, optionalWarnings);
    throw new Exception("Assertion failed: optional evidence cancellation propagated");
}
catch (OperationCanceledException) { }
var inchBounds = NxLengthConverter.BoundsToMillimeters([-1, 0, 1, 2, 3, 4], "inch");
Assert(inchBounds.Min.XMm == -25.4 && inchBounds.Max.ZMm == 101.6,
    "imperial native bounds normalize to millimeters");
var enclosedBounds = NxLengthConverter.Enclose([
    inchBounds,
    new Bounds3(new Point3(-30, -1, -1), new Point3(10, 10, 10))
]);
Assert(enclosedBounds.Min.XMm == -30 && enclosedBounds.Max.XMm == 50.8,
    "multi-body bounds enclose all bodies");
AssertInvalid(() => NxLengthConverter.Enclose([new Bounds3(new Point3(double.NaN, 0, 0), new Point3(1, 1, 1))]),
    "non-finite body bounds rejected");
AssertInvalid(() => NxLengthConverter.Enclose([new Bounds3(new Point3(2, 0, 0), new Point3(1, 1, 1))]),
    "inverted body bounds rejected");
AssertInvalid(() => NxLengthConverter.Enclose([new Bounds3(new Point3(-double.MaxValue, 0, 0),
    new Point3(double.MaxValue, 1, 1))]), "overflowing enclosing extents rejected");
AssertInvalid(() => NxLengthConverter.BoundsToMillimeters([1, 0, 0, -1, 1, 1], "millimeter"),
    "inverted native bounds rejected");
var measuredOne = NxPhysicalNormalizer.FromMetric(1_000_000, 60_000, 2,
    new Point3(0, 0, 0), inchBounds);
var measuredTwo = NxPhysicalNormalizer.FromMetric(2_000_000, 100_000, 6,
    new Point3(20, 0, 0), enclosedBounds);
Assert(measuredOne.DensityKgM3 == 2000, "body density derives from explicit metric evidence");
var aggregatePhysical = NxPhysicalNormalizer.Aggregate([measuredOne, measuredTwo], 2, enclosedBounds);
Assert(aggregatePhysical.VolumeMm3 == 3_000_000 && aggregatePhysical.MassKg == 8,
    "multi-body physical evidence sums");
Assert(aggregatePhysical.CenterOfMass?.XMm == 15,
    "multi-body center of mass is mass weighted");
var partialPhysical = NxPhysicalNormalizer.Aggregate([measuredOne], 2, enclosedBounds);
Assert(partialPhysical.VolumeMm3 is null && partialPhysical.Bounds == enclosedBounds,
    "partial body measurement preserves bounds without claiming totals");
Assert(NxPhysicalNormalizer.Aggregate([], 0, enclosedBounds).SurfaceAreaMm2 is null,
    "sheet-only geometry does not claim solid physical totals");
AssertInvalid(() => NxPhysicalNormalizer.Aggregate([measuredOne], 0, enclosedBounds),
    "unexpected body measurements rejected");
AssertInvalid(() => NxPhysicalNormalizer.FromMetric(double.NaN, 1, 1,
    new Point3(0, 0, 0), null), "non-finite physical evidence rejected");
AssertInvalid(() => NxLengthConverter.ToMillimeters(double.MaxValue, "inch"), "length conversion overflow rejected");
AssertInvalid(() => NxPhysicalNormalizer.FromMetric(double.Epsilon, 1, double.MaxValue,
    new Point3(0, 0, 0), null), "density overflow rejected");
AssertInvalid(() => NxPhysicalNormalizer.Aggregate([measuredOne with { MassKg = -1 }], 1, null),
    "negative aggregate body mass rejected");
AssertInvalid(() => NxPhysicalNormalizer.Aggregate([measuredOne with { MassKg = null, VolumeMm3 = -1 }], 2, null),
    "incomplete aggregate cannot mask invalid observed values");
AssertInvalid(() => NxPhysicalNormalizer.Aggregate([null!], 1, null), "null body measurement rejected");
AssertInvalid(() => NxPhysicalNormalizer.FromMetric(1, 1, 1, null!, null), "null center of mass rejected");
AssertInvalid(() => NxPhysicalNormalizer.Aggregate([measuredOne with { VolumeMm3 = double.MaxValue },
    measuredTwo with { VolumeMm3 = double.MaxValue }], 2, null), "aggregate overflow rejected");
var uniformMaterial = NxMaterialResolver.Resolve([" Steel ", "steel"], 2);
Assert(uniformMaterial.Complete && uniformMaterial.Material == "Steel" && !uniformMaterial.Conflict,
    "uniform explicit body material resolves at part level");
var mixedMaterial = NxMaterialResolver.Resolve(["Steel", "Aluminum"], 2);
Assert(!mixedMaterial.Complete && mixedMaterial.Material is null && mixedMaterial.Conflict,
    "conflicting body materials do not collapse to part material");
var incompleteMaterial = NxMaterialResolver.Resolve(["Steel", null], 2);
Assert(!incompleteMaterial.Complete && incompleteMaterial.Material is null && !incompleteMaterial.Conflict,
    "incomplete body material assignment stays body scoped");
AssertInvalid(() => NxMaterialResolver.Resolve(["Steel", "Steel"], 1),
    "excess body material assignments rejected");

var richSnapshot = snapshot with
{
    TypedAttributes = [new NxAttribute("DB_PART_NO", "string", StringValue: "ASM-100", Category: "identity")],
    Topology = new NxTopology(2, 1, 24, 48, 32),
    Bodies = [new NxBody("body:1", "Main body", "solid", true, true, snapshot.Physical)],
    Pmi = [new NxPmiEntity("pmi:1", "GDT", "FLATNESS 0.1", .1, "mm")],
    Occurrences =
    [
        snapshot.Occurrences[0] with
        {
            TypedAttributes = [new NxAttribute("COMPONENT_REV", "string", StringValue: "B")],
            Physical = new NxPhysical(1000, 600, .08, 7800, "Steel", null),
            DocumentKind = "part",
            RepresentationMode = "Exact",
            PositionStatus = "FullyConstrained"
        },
        snapshot.Occurrences[1]
    ]
};
var richMetadata = new MetadataNormalizer().Normalize(richSnapshot);
Assert(richMetadata["geometry"]?["topology"]?["solid_count"]?.GetValue<int>() == 2, "topology retained");
Assert(richMetadata["geometry"]?["topology"]?["sheet_body_count"]?.GetValue<int>() == 1 &&
       richMetadata["geometry"]?["topology"]?["shell_count"] is null, "sheet bodies are not counted as shells");
Assert(richMetadata["properties"]?["DB_PART_NO"]?.GetValue<string>() == "ASM-100", "typed attribute retained");
Assert(richMetadata["native"]?["bodies"]?[0]?["physical"]?["material"]?.GetValue<string>() == "Aluminum", "body evidence retained");
Assert(richMetadata["pmi"]?[0]?["type"]?.GetValue<string>() == "GDT" && richMetadata["pmi"]?[0]?["value"]?.GetValue<double>() == .1 &&
       richMetadata["native"]?["pmi"] is null, "PMI is in its section only");
Assert(richMetadata["assembly"]?["definitions"]?[0]?["mass_kg"]?.GetValue<double>() == .08 &&
       richMetadata["assembly"]?["definitions"]?[0]?["material"]?.GetValue<string>() == "Steel" &&
       richMetadata["assembly"]?["definitions"]?[0]?["kind"]?.GetValue<string>() == "part", "component physical evidence normalized");
Assert(richMetadata["assembly"]?["definitions"]?[0]?["properties"] is null && richMetadata["native"]?["occurrences"] is null,
    "attributes of a placement do not become attributes of the part");
Assert(richMetadata["assembly"]?["components"]?[0]?["representation"]?.GetValue<string>() == "Exact" &&
       richMetadata["assembly"]?["components"]?[0]?["position_status"]?.GetValue<string>() == "FullyConstrained",
    "component representation and position status remain occurrence evidence");

AssertInvalid(() => new MetadataNormalizer().Normalize(snapshot with
{
    Occurrences = [snapshot.Occurrences[0] with { ParentId = "missing-parent" }]
}), "missing occurrence parent rejected");
AssertInvalid(() => new MetadataNormalizer().Normalize(snapshot with
{
    Occurrences =
    [
        snapshot.Occurrences[0] with { ParentId = "occ:2" },
        snapshot.Occurrences[1] with { ParentId = "occ:1" }
    ]
}), "occurrence hierarchy cycle rejected");
AssertInvalid(() => new MetadataNormalizer().Normalize(snapshot with
{
    Occurrences = [snapshot.Occurrences[0] with { PrototypePath = "../outside.prt" }]
}), "unsafe prototype path rejected");

static string CanonicalMetadata(JsonObject metadata)
{
    metadata["source"]?.AsObject().Remove("extracted_at");
    return metadata.ToJsonString();
}

var fixtureOptions = new JsonSerializerOptions
{
    PropertyNameCaseInsensitive = true,
    PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower
};
var fixtureRoot = Path.Combine(Directory.GetCurrentDirectory(), "fixtures");
foreach (var fixtureName in new[] { "simple-assembly", "simple-part", "drawing" })
{
    var input = await File.ReadAllTextAsync(Path.Combine(fixtureRoot, "sdk-free", fixtureName + ".snapshot.json"));
    var fixture = JsonSerializer.Deserialize<NxSnapshot>(input, fixtureOptions)
        ?? throw new Exception($"Fixture {fixtureName} did not deserialize.");
    var actual = new MetadataNormalizer().Normalize(fixture);
    var expected = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(fixtureRoot, "golden", fixtureName + ".part-metadata.json")))!.AsObject();
    Assert(CanonicalMetadata(actual) == CanonicalMetadata(expected), $"{fixtureName} deterministic metadata golden");
}

var root = Path.Combine(Path.GetTempPath(), $"modelryx-nx-test-{Guid.NewGuid():N}");
Directory.CreateDirectory(root);
try
{
    var snapshotPath = Path.Combine(root, "snapshot.json");
    await File.WriteAllTextAsync(snapshotPath, JsonSerializer.Serialize(snapshot, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower }));
    var outputs = await new WorkerPipeline().RunOfflineAsync(snapshotPath, null, Path.Combine(root, "output"));
    Assert(File.Exists(outputs.RawSnapshotPath) && File.Exists(outputs.PartMetadataPath), "offline outputs staged");
    var atomicEvidence = Path.Combine(root, "atomic-evidence.json");
    await File.WriteAllTextAsync(atomicEvidence, "previous");
    using (var cancelledWrite = new CancellationTokenSource())
    {
        cancelledWrite.Cancel();
        try
        {
            await WorkerPipeline.WriteEvidenceAsync(atomicEvidence, "replacement", cancelledWrite.Token);
            throw new Exception("Assertion failed: cancelled evidence write must fail");
        }
        catch (OperationCanceledException) { }
    }
    Assert(await File.ReadAllTextAsync(atomicEvidence) == "previous" &&
           !Directory.EnumerateFiles(root, "atomic-evidence.json.*.tmp").Any(),
        "cancelled evidence write preserves existing file and removes temporary file");
    await WorkerPipeline.WriteEvidenceAsync(atomicEvidence, "replacement", CancellationToken.None);
    Assert(await File.ReadAllTextAsync(atomicEvidence) == "replacement", "completed evidence write promotes replacement");
    var collisionDir = Path.Combine(root, "offline-collision");
    Directory.CreateDirectory(collisionDir);
    var collisionSnapshot = Path.Combine(collisionDir, "part-metadata.json");
    await File.WriteAllTextAsync(collisionSnapshot, await File.ReadAllTextAsync(snapshotPath));
    try
    {
        await new WorkerPipeline().RunOfflineAsync(collisionSnapshot, null, collisionDir);
        throw new Exception("Assertion failed: offline input collision rejected");
    }
    catch (InvalidDataException) { }
    Assert(await File.ReadAllTextAsync(collisionSnapshot) == await File.ReadAllTextAsync(snapshotPath),
        "offline collision leaves source snapshot unchanged");
    var invalidOfflineStep = Path.Combine(root, "invalid-offline.step");
    var emptyOfflineParasolid = Path.Combine(root, "empty.x_t");
    await File.WriteAllTextAsync(emptyOfflineParasolid, "");
    try
    {
        await new WorkerPipeline().RunOfflineAsync(snapshotPath, emptyOfflineParasolid, Path.Combine(root, "empty-offline"));
        throw new Exception("Assertion failed: empty offline derived artifact rejected");
    }
    catch (InvalidDataException) { }
    await File.WriteAllTextAsync(invalidOfflineStep, "invalid");
    try
    {
        await new WorkerPipeline().RunOfflineAsync(snapshotPath, invalidOfflineStep, Path.Combine(root, "invalid-offline-output"));
        throw new Exception("Assertion failed: invalid offline STEP rejected");
    }
    catch (InvalidDataException) { }
    Assert(File.Exists(Path.Combine(root, "invalid-offline-output", "nx.snapshot.json")),
        "failed offline optional export retains native snapshot");

    var archivePath = Path.Combine(root, "source.zip");
    using (var archive = ZipFile.Open(archivePath, ZipArchiveMode.Create))
    {
        using var rootWriter = new StreamWriter(archive.CreateEntry("assembly/root.prt").Open());
        rootWriter.Write("root fixture");
    }
    Assert(File.Exists(PackageExtractor.Reconstruct(archivePath, Path.Combine(root, "package"), "assembly/root.prt")), "safe package reconstructed");

    var sourceDirectory = Path.Combine(root, "sources");
    Directory.CreateDirectory(Path.Combine(sourceDirectory, "components"));
    var packageRoot = Path.Combine(sourceDirectory, "root.prt");
    var packageDependency = Path.Combine(sourceDirectory, "components", "child.prt");
    await File.WriteAllTextAsync(packageRoot, "nx root fixture");
    await File.WriteAllTextAsync(packageDependency, "nx dependency fixture");
    var emptyPart = Path.Combine(sourceDirectory, "empty.prt");
    await File.WriteAllTextAsync(emptyPart, "");
    AssertInvalid(() => PackageBuilder.CreateExplicit(emptyPart, Path.Combine(root, "empty-root.zip"), []),
        "empty source root rejected");
    AssertInvalid(() => PackageBuilder.CreateExplicit(packageRoot, Path.Combine(root, "empty-child.zip"), [emptyPart]),
        "empty dependency rejected");
    var emptyArchive = Path.Combine(root, "empty-archive.zip");
    using (var archive = ZipFile.Open(emptyArchive, ZipArchiveMode.Create)) archive.CreateEntry("root.prt");
    AssertInvalid(() => PackageExtractor.Reconstruct(emptyArchive, Path.Combine(root, "empty-root-output"), "root.prt"),
        "empty archived root rejected");
    AssertInvalid(() => PackageBuilder.CreateExplicit(packageRoot, packageRoot, [packageDependency]),
        "package output cannot overwrite root");
    AssertInvalid(() => PackageBuilder.CreateExplicit(packageRoot, packageDependency, [packageDependency]),
        "package output cannot overwrite dependency");
    Assert(await File.ReadAllTextAsync(packageRoot) == "nx root fixture" &&
           await File.ReadAllTextAsync(packageDependency) == "nx dependency fixture",
        "package output collision leaves source files intact");

    var adapterRequest = new NxAdapterRequest("1.0", Guid.NewGuid(), sourceDirectory, "root.prt",
        "adapter/nx.snapshot.json", "adapter/recording-output", ["native-snapshot", "step"]);
    var adapterPaths = AdapterRequestValidator.Validate(adapterRequest);
    Assert(AdapterRequestValidator.Validate(adapterRequest with { ResultPath = "adapter/result.json" }).Result is not null,
        "native adapter can return a workspace-contained JSON result independent of console diagnostics");
    AssertInvalid(() => AdapterRequestValidator.Validate(adapterRequest with { ResultPath = "../result.json" }),
        "result channel cannot escape its workspace");
    AssertInvalid(() => AdapterRequestValidator.Validate(adapterRequest with { ResultPath = adapterRequest.SnapshotPath }),
        "result channel cannot overwrite native evidence");
    AssertInvalid(() => AdapterRequestValidator.Validate(adapterRequest with { ResultPath = adapterRequest.OutputDirectory + "/result.json" }),
        "result channel cannot be mixed with native output files");
    Assert(adapterPaths.Root == Path.GetFullPath(packageRoot), "adapter root stays in workspace");
    Assert(adapterPaths.Snapshot.StartsWith(Path.GetFullPath(sourceDirectory), StringComparison.OrdinalIgnoreCase), "adapter snapshot stays in workspace");
    AssertInvalid(() => AdapterRequestValidator.Validate(adapterRequest with { RootPath = "../outside.prt" }), "adapter traversal rejected");
    AssertInvalid(() => AdapterRequestValidator.Validate(adapterRequest with { SnapshotPath = Path.GetFullPath(Path.Combine(root, "outside.json")) }), "adapter absolute output rejected");
    AssertInvalid(() => AdapterRequestValidator.Validate(adapterRequest with { ReadOnly = false }), "writable adapter request rejected");
    AssertInvalid(() => AdapterRequestValidator.Validate(adapterRequest with { RequestedOutputs = ["unknown-output"] }), "unknown adapter output rejected");
    AssertInvalid(() => AdapterRequestValidator.Validate(adapterRequest with { RequestedOutputs = null! }), "missing output list rejected");
    AssertInvalid(() => AdapterRequestValidator.Validate(adapterRequest with { WorkspacePath = null! }), "missing workspace rejected");
    AssertInvalid(() => AdapterRequestValidator.Validate(adapterRequest with { RootPath = "empty.prt" }), "empty adapter root rejected");
    AssertInvalid(() => AdapterRequestValidator.Validate(adapterRequest with { OutputDirectory = "adapter/nx.snapshot.json/child" }),
        "adapter output cannot be nested under snapshot file");
    AssertInvalid(() => AdapterRequestValidator.Validate(adapterRequest with { OutputDirectory = "components" }),
        "adapter output cannot overwrite existing dependency directory");
    AssertInvalid(() => AdapterRequestValidator.Validate(adapterRequest with { OutputDirectory = "adapter" }),
        "adapter output cannot contain snapshot");
    await File.WriteAllTextAsync(Path.Combine(sourceDirectory, "existing.json"), "preserve");
    AssertInvalid(() => AdapterRequestValidator.Validate(adapterRequest with { SnapshotPath = "existing.json" }),
        "adapter cannot overwrite existing snapshot path");
    WorkspacePathGuard.RejectLinks(sourceDirectory, packageRoot);
    AssertInvalid(() => WorkspacePathGuard.RejectLinks(sourceDirectory, Path.Combine(root, "outside.prt")),
        "workspace guard rejects outside path");
    var linkPath = Path.Combine(sourceDirectory, "linked.prt");
    try
    {
        File.CreateSymbolicLink(linkPath, packageRoot);
        AssertInvalid(() => WorkspacePathGuard.RejectLinks(sourceDirectory, linkPath),
            "workspace guard rejects linked file");
        var linkedDirectory = Path.Combine(sourceDirectory, "linked-components");
        Directory.CreateSymbolicLink(linkedDirectory, Path.Combine(sourceDirectory, "components"));
        AssertInvalid(() => WorkspacePathGuard.RejectLinks(sourceDirectory, Path.Combine(linkedDirectory, "child.prt")),
            "workspace guard rejects linked ancestor directory");
    }
    catch (Exception error) when (error is UnauthorizedAccessException ||
        error is IOException && (error.HResult & 0xffff) == 1314)
    {
        Console.WriteLine("Symbolic-link test skipped: Windows link creation is not permitted.");
    }

    var builtPackage = PackageBuilder.CreateExplicit(packageRoot, Path.Combine(root, "built.zip"), [packageDependency], 3, 1024);
    var rebuiltPackage = PackageBuilder.CreateExplicit(packageRoot, Path.Combine(root, "rebuilt.zip"), [packageDependency], 3, 1024);
    var builtBytes = await File.ReadAllBytesAsync(builtPackage.PackagePath);
    var rebuiltBytes = await File.ReadAllBytesAsync(rebuiltPackage.PackagePath);
    Assert(builtBytes.SequenceEqual(rebuiltBytes),
        "identical ordered inputs produce byte-identical packages");
    var replacementPath = Path.Combine(root, "replacement.zip");
    await File.WriteAllTextAsync(replacementPath, "previous package");
    AssertInvalid(() => PackageBuilder.CreateExplicit(packageRoot, replacementPath, [packageDependency], 3, 1),
        "failed package creation rejects oversized input");
    Assert(await File.ReadAllTextAsync(replacementPath) == "previous package", "failed build preserves existing output");
    PackageBuilder.CreateExplicit(packageRoot, replacementPath, [packageDependency], 3, 1024);
    Assert(PackageBuilder.ReadManifest(replacementPath).Files.Count == 2, "completed package replaces existing output");
    var packageManifest = PackageBuilder.ReadManifest(builtPackage.PackagePath);
    Assert(packageManifest.Schema == "modelryx.nx-package" && packageManifest.SchemaVersion == "1.0", "package manifest contract");
    Assert(packageManifest.Warnings.Any(w => w.Contains("supplied explicitly")), "explicit discovery warning retained");
    Assert(packageManifest.RootLogicalPath == "root.prt", "package manifest root");
    Assert(packageManifest.Files.Count == 2 && packageManifest.Files.Count(item => item.Role == "root") == 1, "package file roles");
    Assert(packageManifest.Files.All(item => item.Sha256.Length == 64 && item.Size > 0), "package hashes and sizes");
    Assert(!packageManifest.DependencyDiscoveryComplete && packageManifest.DependencyDiscovery == "explicit", "explicit discovery remains incomplete");
    using (var packageCancellation = new CancellationTokenSource())
    {
        IEnumerable<string> DependenciesUntilCancelled()
        {
            yield return packageDependency;
            packageCancellation.Cancel();
            yield return packageRoot;
        }
        var cancelledPackage = Path.Combine(root, "cancelled-package.zip");
        try
        {
            PackageBuilder.CreateExplicit(packageRoot, cancelledPackage, DependenciesUntilCancelled(), 3, 1024,
                cancellationToken: packageCancellation.Token);
            throw new Exception("Assertion failed: package cancellation propagated");
        }
        catch (OperationCanceledException) { }
        Assert(!File.Exists(cancelledPackage), "cancelled package is not published");
        var cancelledDestination = Path.Combine(root, "cancelled-reconstruction");
        try
        {
            PackageExtractor.Reconstruct(builtPackage.PackagePath, cancelledDestination, "root.prt",
                cancellationToken: packageCancellation.Token);
            throw new Exception("Assertion failed: reconstruction cancellation propagated");
        }
        catch (OperationCanceledException) { }
        Assert(!Directory.Exists(cancelledDestination), "pre-cancelled reconstruction creates no workspace");
    }
    var discovered = PackageBuilder.CreateExplicit(packageRoot, Path.Combine(root, "discovered.zip"), [packageDependency],
        dependencyDiscovery: "nxopen", dependencyDiscoveryComplete: true,
        references: [new NxPackageReference("root.prt", "components/child.prt", "child")],
        missingReferences: [new NxMissingReference("missing.prt", "root.prt")]);
    Assert(discovered.Manifest.DependencyDiscoveryComplete && discovered.Manifest.MissingReferences.Count == 1,
        "complete discovery retains unresolved reference evidence");
    Assert(discovered.Manifest.Warnings.Count == 0, "native discovery does not claim dependencies were supplied explicitly");
    var separatorPackage = PackageBuilder.CreateExplicit(packageRoot, Path.Combine(root, "separator.zip"), [packageDependency],
        dependencyDiscovery: "nxopen", references: [new NxPackageReference("components\\child.prt", "root.prt")],
        missingReferences: [new NxMissingReference("native\\unresolved.prt", "components\\child.prt")]);
    Assert(separatorPackage.Manifest.References[0].ParentLogicalPath == "components/child.prt" &&
           separatorPackage.Manifest.MissingReferences[0].ReferencedBy == "components/child.prt" &&
           separatorPackage.Manifest.MissingReferences[0].Reference == "native\\unresolved.prt",
        "reference endpoints are portable while unresolved native reference text is retained");
    using (var evidenceCancellation = new CancellationTokenSource())
    {
        var cancelledEvidencePackage = Path.Combine(root, "cancelled-evidence.zip");
        try
        {
            PackageBuilder.CreateExplicit(packageRoot, cancelledEvidencePackage, [packageDependency],
                references: new CancellingEvidenceList<NxPackageReference>(
                    new NxPackageReference("root.prt", "components/child.prt"), evidenceCancellation),
                cancellationToken: evidenceCancellation.Token);
            throw new Exception("Assertion failed: cancelled reference validation must stop");
        }
        catch (OperationCanceledException) { }
        Assert(!File.Exists(cancelledEvidencePackage), "cancelled reference validation publishes no package");
    }
    Assert(File.Exists(PackageExtractor.Reconstruct(separatorPackage.PackagePath, Path.Combine(root, "separator-output"), "root.prt")),
        "normalized analyzer references reconstruct successfully");
    AssertInvalid(() => PackageBuilder.CreateExplicit(packageRoot, Path.Combine(root, "invalid-edge.zip"), [packageDependency],
        references: [new NxPackageReference("root.prt", "missing.prt")]), "unpackaged resolved reference rejected");
    AssertInvalid(() => PackageBuilder.CreateExplicit(packageRoot, Path.Combine(root, "null-edge.zip"), [packageDependency],
        references: [null!]), "null resolved reference rejected");
    AssertInvalid(() => PackageBuilder.CreateExplicit(packageRoot, Path.Combine(root, "null-missing.zip"), [packageDependency],
        missingReferences: [null!]), "null missing reference rejected");
    AssertInvalid(() => PackageBuilder.CreateExplicit(packageRoot, Path.Combine(root, "invalid-missing.zip"), [packageDependency],
        missingReferences: [new NxMissingReference("missing.prt", "outside.prt")]), "unpackaged referring file rejected");
    AssertInvalid(() => PackageBuilder.CreateExplicit(packageRoot, Path.Combine(root, "invalid-complete.zip"), [],
        dependencyDiscoveryComplete: true), "explicit discovery cannot claim completeness");
    AssertInvalid(() => PackageBuilder.CreateExplicit(packageRoot, Path.Combine(root, "blank-warning.zip"), [],
        warnings: [" "]), "blank package warning rejected");
    AssertInvalid(() => PackageBuilder.CreateExplicit(packageRoot, Path.Combine(root, "large-manifest.zip"), [],
        warnings: [new string('x', PackageBuilder.MaxManifestBytes)]), "oversized generated manifest rejected");
    var hugeManifest = Path.Combine(root, "huge-manifest.zip");
    using (var archive = ZipFile.Open(hugeManifest, ZipArchiveMode.Create))
    using (var writer = new StreamWriter(archive.CreateEntry(PackageBuilder.ManifestPath).Open()))
        writer.Write(new string('x', PackageBuilder.MaxManifestBytes + 1));
    AssertInvalid(() => PackageBuilder.ReadManifest(hugeManifest), "oversized manifest rejected before deserialization");
    Assert(File.Exists(PackageExtractor.Reconstruct(builtPackage.PackagePath, Path.Combine(root, "built-output"), packageManifest.RootLogicalPath)), "manifest package reconstructs");
    var rollbackOutput = Path.Combine(root, "rollback-output");
    var injected = false;
    try
    {
        PackageExtractor.ReconstructCore(builtPackage.PackagePath, rollbackOutput, "root.prt", 100, 1024 * 1024,
            CancellationToken.None, path =>
            {
                if (Path.GetFileName(path) != "child.prt") return;
                injected = true;
                throw new IOException("injected publication failure");
            });
        throw new Exception("Assertion failed: publication failure propagated");
    }
    catch (IOException) { }
    Assert(injected && !Directory.EnumerateFileSystemEntries(rollbackOutput).Any(),
        "publication failure rolls back files, nested directories and staging");
    using (var copyCancellation = new CancellationTokenSource())
    {
        var cancelledCopy = Path.Combine(root, "cancelled-copy-output");
        try
        {
            PackageExtractor.ReconstructCore(builtPackage.PackagePath, cancelledCopy, "root.prt", 100, 1024 * 1024,
                copyCancellation.Token, path => { if (Path.GetFileName(path) == "child.prt") copyCancellation.Cancel(); });
            throw new Exception("Assertion failed: publication cancellation propagated");
        }
        catch (OperationCanceledException) { }
        Assert(!Directory.EnumerateFileSystemEntries(cancelledCopy).Any(),
            "publication cancellation rolls back files, nested directories and staging");
    }
    var emptyDependencyPackage = Path.Combine(root, "manifest-empty-dependency.zip");
    File.Copy(builtPackage.PackagePath, emptyDependencyPackage);
    using (var archive = ZipFile.Open(emptyDependencyPackage, ZipArchiveMode.Update))
    {
        var entry = archive.GetEntry(PackageBuilder.ManifestPath)!;
        JsonNode manifestNode;
        using (var reader = new StreamReader(entry.Open())) manifestNode = JsonNode.Parse(reader.ReadToEnd())!;
        entry.Delete();
        var child = manifestNode["files"]!.AsArray().Single(item => item?["logicalPath"]?.GetValue<string>() == "components/child.prt")!;
        child["size"] = 0;
        child["sha256"] = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData([])).ToLowerInvariant();
        using (var writer = new StreamWriter(archive.CreateEntry(PackageBuilder.ManifestPath).Open())) writer.Write(manifestNode.ToJsonString());
        archive.GetEntry("components/child.prt")!.Delete();
        archive.CreateEntry("components/child.prt");
    }
    AssertInvalid(() => PackageExtractor.Reconstruct(emptyDependencyPackage, Path.Combine(root, "manifest-empty-output"), "root.prt"),
        "manifest with correctly hashed empty dependency rejected");
    var missingWarningsPackage = Path.Combine(root, "manifest-missing-warnings.zip");
    File.Copy(builtPackage.PackagePath, missingWarningsPackage);
    using (var archive = ZipFile.Open(missingWarningsPackage, ZipArchiveMode.Update))
    {
        var entry = archive.GetEntry(PackageBuilder.ManifestPath)!;
        JsonNode manifestNode;
        using (var reader = new StreamReader(entry.Open())) manifestNode = JsonNode.Parse(reader.ReadToEnd())!;
        entry.Delete();
        manifestNode.AsObject().Remove("warnings");
        using var writer = new StreamWriter(archive.CreateEntry(PackageBuilder.ManifestPath).Open());
        writer.Write(manifestNode.ToJsonString());
    }
    AssertInvalid(() => PackageExtractor.Reconstruct(missingWarningsPackage, Path.Combine(root, "manifest-missing-warnings-output"), "root.prt"),
        "manifest without warnings collection rejected");
    var blankWarningsPackage = Path.Combine(root, "manifest-blank-warning.zip");
    File.Copy(builtPackage.PackagePath, blankWarningsPackage);
    using (var archive = ZipFile.Open(blankWarningsPackage, ZipArchiveMode.Update))
    {
        var entry = archive.GetEntry(PackageBuilder.ManifestPath)!;
        JsonNode manifestNode;
        using (var reader = new StreamReader(entry.Open())) manifestNode = JsonNode.Parse(reader.ReadToEnd())!;
        entry.Delete();
        manifestNode["warnings"] = new JsonArray("");
        using var writer = new StreamWriter(archive.CreateEntry(PackageBuilder.ManifestPath).Open());
        writer.Write(manifestNode.ToJsonString());
    }
    AssertInvalid(() => PackageExtractor.Reconstruct(blankWarningsPackage, Path.Combine(root, "manifest-blank-warning-output"), "root.prt"),
        "manifest blank warning rejected");
    var wrongExtensionPackage = Path.Combine(root, "manifest-wrong-extension.zip");
    File.Copy(builtPackage.PackagePath, wrongExtensionPackage);
    using (var archive = ZipFile.Open(wrongExtensionPackage, ZipArchiveMode.Update))
    {
        var entry = archive.GetEntry(PackageBuilder.ManifestPath)!;
        JsonNode manifestNode;
        using (var reader = new StreamReader(entry.Open())) manifestNode = JsonNode.Parse(reader.ReadToEnd())!;
        entry.Delete();
        var child = manifestNode["files"]!.AsArray().Single(item => item?["role"]?.GetValue<string>() == "supporting")!;
        child["logicalPath"] = "components/child.txt";
        using (var writer = new StreamWriter(archive.CreateEntry(PackageBuilder.ManifestPath).Open())) writer.Write(manifestNode.ToJsonString());
        archive.GetEntry("components/child.prt")!.Delete();
        using var childWriter = new StreamWriter(archive.CreateEntry("components/child.txt").Open());
        childWriter.Write("nx dependency fixture");
    }
    AssertInvalid(() => PackageExtractor.Reconstruct(wrongExtensionPackage, Path.Combine(root, "manifest-wrong-extension-output"), "root.prt"),
        "manifest cannot declare non-NX supporting file");
    var tamperedPackage = Path.Combine(root, "tampered.zip");
    File.Copy(builtPackage.PackagePath, tamperedPackage);
    using (var archive = ZipFile.Open(tamperedPackage, ZipArchiveMode.Update))
    {
        archive.GetEntry("components/child.prt")!.Delete();
        using var writer = new StreamWriter(archive.CreateEntry("components/child.prt").Open());
        writer.Write("modified dependency");
    }
    AssertInvalid(() => PackageExtractor.Reconstruct(tamperedPackage, Path.Combine(root, "tampered-output"), "root.prt"),
        "tampered packaged dependency rejected");
    Assert(!Directory.EnumerateFileSystemEntries(Path.Combine(root, "tampered-output")).Any(),
        "invalid package leaves no staged files in destination");
    var occupied = Path.Combine(root, "occupied-output");
    Directory.CreateDirectory(occupied);
    await File.WriteAllTextAsync(Path.Combine(occupied, "root.prt"), "existing data");
    AssertInvalid(() => PackageExtractor.Reconstruct(builtPackage.PackagePath, occupied, "root.prt"),
        "nonempty extraction destination rejected");
    Assert(await File.ReadAllTextAsync(Path.Combine(occupied, "root.prt")) == "existing data",
        "existing destination content preserved");
    AssertInvalid(() => PackageExtractor.Reconstruct(builtPackage.PackagePath, Path.Combine(root, "wrong-package-root"), "components/child.prt"),
        "manifest root mismatch rejected");

    var automatedPackage = await new NxPreprocessingService(new ExplicitDependencyAnalyzer())
        .CreatePackageAsync(packageRoot, Path.Combine(root, "automated.zip"), [packageDependency], 3, 1024);
    var automatedManifest = PackageBuilder.ReadManifest(automatedPackage.PackagePath);
    Assert(automatedManifest.DependencyDiscovery == "explicit" && !automatedManifest.DependencyDiscoveryComplete,
        "shared preprocessor preserves analyzer evidence");
    var nativeAnalysis = NxDependencyAnalysisBuilder.FromNativeReferences(packageRoot,
    [
        new NxNativeReference(packageRoot, packageDependency, "components/child.prt", "child:1"),
        new NxNativeReference(packageDependency, null, "missing/nut.prt", "nut:1")
    ]);
    Assert(nativeAnalysis.DiscoveryMethod == "nxopen" && nativeAnalysis.DiscoveryComplete &&
           nativeAnalysis.Files.Count == 2 && nativeAnalysis.References.Single().ParentLogicalPath == "root.prt" &&
           nativeAnalysis.References.Single().ChildLogicalPath == "components/child.prt" &&
           nativeAnalysis.MissingReferences.Single().ReferencedBy == "components/child.prt",
        "native reference analysis preserves resolved and missing edges without inventing a dependency");
    var incompleteNativeAnalysis = NxDependencyAnalysisBuilder.FromNativeReferences(packageRoot,
        [new NxNativeReference(packageRoot, packageDependency, "components/child.prt")],
        ["NX could not load one component."], discoveryComplete: false);
    Assert(!incompleteNativeAnalysis.DiscoveryComplete && incompleteNativeAnalysis.Warnings.Single() ==
           "NX could not load one component.",
        "native reference analysis retains loaded closure while truthfully marking incomplete discovery");
    var nativePackage = await new NxPreprocessingService(new RecordedNativeAnalyzer(nativeAnalysis))
        .CreatePackageAsync(packageRoot, Path.Combine(root, "native-analysis.zip"), [], 3, 1024);
    Assert(nativePackage.Manifest.DependencyDiscoveryComplete && nativePackage.Manifest.References.Single().InstanceName == "child:1" &&
           nativePackage.Manifest.MissingReferences.Single().Reference == "missing/nut.prt",
        "native reference analysis drives the same package manifest contract");
    try
    {
        await new NxPreprocessingService(new WrongRootAnalyzer(packageDependency))
            .CreatePackageAsync(packageRoot, Path.Combine(root, "wrong-root.zip"), [], 3, 1024);
        throw new Exception("Assertion failed: analyzer root substitution rejected");
    }
    catch (InvalidDataException) { }

    try
    {
        await new NxPreprocessingService(new InvalidAnalysisAnalyzer())
            .CreatePackageAsync(packageRoot, Path.Combine(root, "invalid-analysis.zip"), [], 3, 1024);
        throw new Exception("Assertion failed: incomplete analyzer evidence rejected");
    }
    catch (InvalidDataException) { }

    var extractionWorkspace = Path.Combine(root, "extraction");
    Directory.CreateDirectory(extractionWorkspace);
    await File.WriteAllTextAsync(Path.Combine(extractionWorkspace, "root.prt"), "nx extraction fixture");
    var extractionRequest = new NxAdapterRequest("1.0", Guid.NewGuid(), extractionWorkspace, "root.prt",
        "adapter/nx.snapshot.json", "adapter/output", ["native-snapshot", "step"]);
    AssertInvalid(() => AdapterRequestValidator.Validate(extractionRequest with { SnapshotPath = "adapter/CON.json" }),
        "adapter rejects non-portable output path");
    var extractionSnapshot = snapshot with { SourceFilename = "root.prt" };
    var extractionBackend = new RecordingExtractionBackend(extractionSnapshot);
    using (var preCancelled = new CancellationTokenSource())
    {
        preCancelled.Cancel();
        try
        {
            await new NxExtractionService(extractionBackend, "test").ExecuteAsync(extractionRequest, preCancelled.Token);
            throw new Exception("Assertion failed: pre-cancelled extraction must stop");
        }
        catch (OperationCanceledException) { }
        Assert(!File.Exists(Path.Combine(extractionWorkspace, extractionRequest.SnapshotPath)),
            "pre-cancelled extraction writes no snapshot");
    }
    var extractionResult = await new NxExtractionService(extractionBackend, "test").ExecuteAsync(extractionRequest);
    Assert(extractionResult.Status == NxAdapterStatus.Succeeded, "shared extraction succeeds");
    Assert(extractionResult.NxVersion == extractionSnapshot.SystemVersion,
        "published NX release comes from actual snapshot evidence rather than a configured probe label");
    Assert(extractionBackend.SnapshotExistedBeforeExport, "raw snapshot is persisted before export");
    Assert(extractionResult.Outputs.Any(item => item.Role == "native-snapshot") &&
           extractionResult.Outputs.Any(item => item.Role == "step"), "shared extraction reports requested outputs");
    var partialRequest = extractionRequest with
    {
        JobId = Guid.NewGuid(),
        SnapshotPath = "adapter/partial.snapshot.json",
        OutputDirectory = "adapter/partial-output",
        RequestedOutputs = ["native-snapshot", "step"]
    };
    var partialResult = await new NxExtractionService(new FailingExportBackend(extractionSnapshot), "test")
        .ExecuteAsync(partialRequest);
    Assert(partialResult.Status == NxAdapterStatus.Partial &&
           partialResult.Outputs.Single().Role == "native-snapshot" &&
           partialResult.Outputs.Single().Provenance?["source_role"] == "authoritative-native-evidence" &&
           partialResult.Error?.Code == "NX_STEP_EXPORT_FAILED",
        "optional export failure preserves native snapshot as partial");
    var mixedResult = await new NxExtractionService(new MixedExportBackend(extractionSnapshot), "test")
        .ExecuteAsync(partialRequest with { JobId = Guid.NewGuid(), SnapshotPath = "adapter/mixed.snapshot.json",
            OutputDirectory = "adapter/mixed-output",
            RequestedOutputs = ["native-snapshot", "glb", "step"] });
    Assert(mixedResult.Status == NxAdapterStatus.Partial &&
           mixedResult.Outputs.Any(item => item.Role == "step") &&
           mixedResult.Warnings.Any(warning => warning.Contains("glb")),
        "unavailable export does not prevent a later supported export");
    using (var cancellation = new CancellationTokenSource())
    {
        var cancelledBackend = new CancellingExportBackend(extractionSnapshot, cancellation);
        try
        {
            await new NxExtractionService(cancelledBackend, "test").ExecuteAsync(partialRequest with
            {
                JobId = Guid.NewGuid(), SnapshotPath = "adapter/cancelled.snapshot.json",
                OutputDirectory = "adapter/cancelled-output", RequestedOutputs = ["step", "glb"]
            }, cancellation.Token);
            throw new Exception("Assertion failed: cancellation must propagate");
        }
        catch (OperationCanceledException) { }
        Assert(cancelledBackend.Calls == 1 && File.Exists(Path.Combine(extractionWorkspace, "adapter", "cancelled.snapshot.json")),
            "cancellation preserves captured snapshot and stops subsequent exports");
    }
    foreach (var invalidMode in new[] { "empty", "wrong", "duplicate", "missing", "outside", "empty-file", "traversal", "media", "provenance" })
    {
        var invalidResult = await new NxExtractionService(new InvalidExportBackend(extractionSnapshot, invalidMode), "test")
            .ExecuteAsync(partialRequest with { JobId = Guid.NewGuid(), SnapshotPath = $"adapter/{invalidMode}.snapshot.json",
                OutputDirectory = $"adapter/{invalidMode}-output" });
        Assert(invalidResult.Status == NxAdapterStatus.Partial &&
               invalidResult.Error?.Code == "NX_EXPORT_INVALID_RESULT" &&
               invalidResult.Outputs.Single().Role == "native-snapshot",
            $"{invalidMode} export result does not claim success");
    }
    var mismatch = await new NxExtractionService(new RecordingExtractionBackend(snapshot), "test")
        .ExecuteAsync(partialRequest with { JobId = Guid.NewGuid(), SnapshotPath = "adapter/mismatch.snapshot.json",
            OutputDirectory = "adapter/mismatch-output" });
    Assert(mismatch.Status == NxAdapterStatus.Failed && mismatch.Error?.Code == "NX_EXTRACTION_FAILED",
        "adapter rejects snapshot identity from another root");

    var validStep = Path.Combine(root, "valid.step");
    await File.WriteAllTextAsync(validStep,
        "ISO-10303-21;\nHEADER;\nENDSEC;\nDATA;\nENDSEC;\nEND-ISO-10303-21;\n");
    NxDerivedArtifactValidator.ValidateStep(validStep);
    foreach (var role in new[] { "step", "parasolid", "glb", "drawing-pdf" })
        AssertInvalid(() => NxDerivedArtifactValidator.ValidateExtension(role, "wrong.txt"), $"{role} rejects wrong extension");
    NxDerivedArtifactValidator.ValidateExtension("parasolid", "binary.x_b");
    AssertInvalid(() => NxDerivedArtifactValidator.ValidateExtension("parasolid", "binary.x_b", allowBinaryParasolid: false),
        "binary Parasolid cannot be relabeled as text Parasolid");
    var validPdf = Path.Combine(root, "drawing.pdf");
    await File.WriteAllTextAsync(validPdf, "%PDF-1.7\nfixture\n%%EOF\n");
    NxDerivedArtifactValidator.ValidatePdf(validPdf);
    var truncatedPdf = Path.Combine(root, "truncated.pdf");
    await File.WriteAllTextAsync(truncatedPdf, "%PDF-1.7\nfixture\n");
    AssertInvalid(() => NxDerivedArtifactValidator.ValidatePdf(truncatedPdf), "truncated PDF rejected");
    var badPdfVersion = Path.Combine(root, "bad-version.pdf");
    await File.WriteAllTextAsync(badPdfVersion, "%PDF-bad\n%%EOF\n");
    AssertInvalid(() => NxDerivedArtifactValidator.ValidatePdf(badPdfVersion), "invalid PDF version header rejected");
    var badPdfTail = Path.Combine(root, "bad-tail.pdf");
    await File.WriteAllTextAsync(badPdfTail, "%PDF-1.7\n%%EOF\nnot a trailer");
    AssertInvalid(() => NxDerivedArtifactValidator.ValidatePdf(badPdfTail), "embedded PDF EOF marker does not claim completion");
    var glbJson = System.Text.Encoding.UTF8.GetBytes("{\"asset\":{\"version\":\"2.0\"}} ");
    Assert(glbJson.Length % 4 == 0, "GLB fixture JSON aligned");
    var validGlb = Path.Combine(root, "valid.glb");
    using (var stream = File.Create(validGlb))
    using (var writer = new BinaryWriter(stream))
    {
        writer.Write(0x46546C67u); writer.Write(2u); writer.Write((uint)(20 + glbJson.Length));
        writer.Write((uint)glbJson.Length); writer.Write(0x4E4F534Au); writer.Write(glbJson);
    }
    NxDerivedArtifactValidator.ValidateGlb(validGlb);
    var componentZip = Path.Combine(root, "component-validation.zip");
    void WriteComponentFixture(Action<JsonObject>? change = null, bool extra = false, bool invalidStep = false)
    {
        var manifest = JsonSerializer.SerializeToNode(new { geometryUnits = "millimeter", components = componentPlan },
            new JsonSerializerOptions(JsonSerializerDefaults.Web))!.AsObject();
        change?.Invoke(manifest);
        using var file = File.Create(componentZip);
        using var archive = new ZipArchive(file, ZipArchiveMode.Create);
        using (var writer = new StreamWriter(archive.CreateEntry("manifest.json").Open())) writer.Write(manifest.ToJsonString());
        foreach (var name in componentPlan.Select(item => item.File).Distinct())
        {
            using var writer = new StreamWriter(archive.CreateEntry(name).Open());
            writer.Write(invalidStep ? "ISO-10303-21;\nHEADER;\nDATA;\n" : "ISO-10303-21;\nHEADER;\nENDSEC;\nDATA;\nENDSEC;\nEND-ISO-10303-21;");
        }
        if (extra)
        {
            using var writer = new StreamWriter(archive.CreateEntry("unused.step").Open()); writer.Write("unused");
        }
    }
    WriteComponentFixture();
    Assert(NxComponentBundleValidator.Validate(componentZip).Count == 2,
        "component archive validator accepts shared geometry with distinct world placements");
    var publicComponentZip = Path.Combine(root, "public-components.zip");
    NxComponentBundlePublisher.Write(componentZip, publicComponentZip);
    using (var archive = ZipFile.OpenRead(publicComponentZip))
    {
        Assert(archive.Entries.All(entry => !entry.FullName.Contains('/')),
            "public component geometry has the flat inventory required by the server");
        using var manifest = archive.GetEntry("manifest.json")!.Open();
        var components = JsonNode.Parse(manifest)!["components"]!.AsArray();
        Assert(components.Count == 2 && components[0]!["file"]!.GetValue<string>() == components[1]!["file"]!.GetValue<string>(),
            "public flattening preserves repeated placements and shares prototype geometry");
    }
    AssertInvalid(() => { WriteComponentFixture(invalidStep: true); NxComponentBundleValidator.Validate(componentZip); },
        "public component bundles reject truncated STEP geometry");
    AssertInvalid(() => { WriteComponentFixture(item => item["geometryUnits"] = "meter"); NxComponentBundleValidator.Validate(componentZip); },
        "component archive requires explicit millimeter geometry");
    AssertInvalid(() => { WriteComponentFixture(item => item["components"]![1]!["occurrenceId"] = item["components"]![0]!["occurrenceId"]!.GetValue<string>()); NxComponentBundleValidator.Validate(componentZip); },
        "duplicate component placement identity rejected");
    AssertInvalid(() => { WriteComponentFixture(item => item["components"]![0]!["transform"]![3] = "invalid"); NxComponentBundleValidator.Validate(componentZip); },
        "nonnumeric component placement rejected");
    AssertInvalid(() => { WriteComponentFixture(item => item["components"]![0]!["transform"]![15] = 0); NxComponentBundleValidator.Validate(componentZip); },
        "non-affine component placement rejected");
    AssertInvalid(() => { WriteComponentFixture(item => item["components"]![0]!["file"] = "../outside.step"); NxComponentBundleValidator.Validate(componentZip); },
        "component geometry path cannot escape the archive");
    AssertInvalid(() => { WriteComponentFixture(extra: true); NxComponentBundleValidator.Validate(componentZip); },
        "unreferenced component geometry rejected");
    var bindingGlb = Path.Combine(root, "bindings.glb");
    var bindingNavigation = PreviewManifestBuilder.Build(snapshot with
    {
        Occurrences = [snapshot.Occurrences[0], snapshot.Occurrences[0] with { Id = "occ:repeat" }, snapshot.Occurrences[1]]
    });
    var bindingDocument = JsonNode.Parse("""
        {"asset":{"version":"2.0"},"scene":0,"scenes":[{"nodes":[0,2,3]}],
         "nodes":[
           {"children":[1],"extras":{"modelryx":{"partId":"prototype:gear","occurrenceId":"occ:1"}}},
           {"mesh":0},
           {"mesh":0,"extras":{"modelryx":{"partId":"prototype:gear","occurrenceId":"occ:repeat"}}},
           {"mesh":0,"name":"Missing bearing"}],
         "meshes":[{"primitives":[{"attributes":{"POSITION":0}}]}],
         "accessors":[{"bufferView":0,"componentType":5126,"count":3,"type":"VEC3","min":[0,0,0],"max":[1,1,0]}],
         "bufferViews":[{"buffer":0,"byteLength":36}],"buffers":[{"byteLength":36}]}
        """)!.AsObject();
    bindingDocument["buffers"]![0]!["uri"] = "data:application/octet-stream;base64," + Convert.ToBase64String(
        new float[] { 0, 0, 0, 1, 0, 0, 0, 1, 0 }.SelectMany(BitConverter.GetBytes).ToArray());
    AssemblyStepBindingChecks.Run(bindingNavigation, bindingDocument, root);
    JsonObject BindFixture(Action<JsonObject>? change = null)
    {
        var document = (JsonObject)bindingDocument.DeepClone();
        change?.Invoke(document);
        var json = document.ToJsonString();
        var bytes = System.Text.Encoding.UTF8.GetBytes(json.PadRight((System.Text.Encoding.UTF8.GetByteCount(json) + 3) / 4 * 4));
        using (var stream = File.Create(bindingGlb))
        using (var writer = new BinaryWriter(stream))
        {
            writer.Write(0x46546C67u); writer.Write(2u); writer.Write((uint)(20 + bytes.Length));
            writer.Write((uint)bytes.Length); writer.Write(0x4E4F534Au); writer.Write(bytes);
        }
        return NxPreviewBindings.Bind(bindingNavigation, bindingGlb);
    }
    var boundPreview = BindFixture();
    Assert(boundPreview["items"]?[1]?["renderOccurrenceIds"]?[0]?.GetValue<string>() == "occ:1" &&
           boundPreview["items"]?[2]?["renderOccurrenceIds"]?[0]?.GetValue<string>() == "occ:repeat" &&
           boundPreview["items"]?[3]?["renderOccurrenceIds"] is null,
        "explicit exporter IDs bind repeated placements independently and inherit through child meshes");
    Assert(bindingNavigation["items"]!.AsArray().All(item => item?["renderOccurrenceIds"] is null),
        "binding validation leaves the original navigation evidence unchanged");
    Assert(NxPreviewBindings.Bind(boundPreview, validGlb)["items"]!.AsArray()
        .All(item => item?["renderOccurrenceIds"] is null), "replacement geometry cannot inherit stale bindings");
    var nameOnly = BindFixture(document =>
    {
        document["nodes"]![0]!.AsObject().Remove("extras");
        document["nodes"]![2]!.AsObject().Remove("extras");
    });
    Assert(nameOnly["items"]!.AsArray().All(item => item?["renderOccurrenceIds"] is null),
        "matching display names cannot establish an occurrence binding");
    AssertInvalid(() => BindFixture(document => document["nodes"]![2]!["extras"]!["modelryx"]!["partId"] = "wrong"),
        "conflicting prototype IDs reject the entire binding result");
    var unknownBinding = BindFixture(document => document["nodes"]![2]!["extras"]!["modelryx"]!["occurrenceId"] = "foreign");
    Assert(unknownBinding["items"]?[2]?["renderOccurrenceIds"] is null,
        "foreign render IDs are not matched to native occurrences by prototype alone");
    var inactiveBinding = BindFixture(document => document["scenes"]![0]!["nodes"] = new JsonArray(0, 3));
    Assert(inactiveBinding["items"]?[2]?["renderOccurrenceIds"] is null,
        "nodes outside the active scene cannot claim geometry bindings");
    var overriddenBinding = BindFixture(document => document["nodes"]![1]!["extras"] = JsonNode.Parse("""{"modelryx":{"partId":"other"}}"""));
    Assert(overriddenBinding["items"]?[1]?["renderOccurrenceIds"] is null,
        "descendant metadata without an occurrence ID overrides inherited identity like the viewer");
    AssertInvalid(() => BindFixture(document => document["nodes"]![1]!["children"] = new JsonArray(0)), "cyclic render graph rejected");
    AssertInvalid(() => BindFixture(document => document["scenes"]![0]!["nodes"] = new JsonArray(0, 1)), "ambiguous multiple-parent render graph rejected");
    AssertInvalid(() => BindFixture(document => document["nodes"]![1]!["mesh"] = 99), "invalid render mesh index rejected");
    AssertInvalid(() => BindFixture(document => document["nodes"]![3]!["extras"] = JsonNode.Parse(
        """{"modelryx":{"partId":"prototype:bearing","occurrenceId":"occ:2"}}""")), "unresolved native occurrence cannot be bound");
    _ = BindFixture();
    var boundOffline = await new WorkerPipeline().RunOfflineAsync(snapshotPath, bindingGlb, Path.Combine(root, "bound-offline-output"));
    var offlinePreview = JsonNode.Parse(await File.ReadAllTextAsync(boundOffline.PreviewManifestPath))!;
    Assert(offlinePreview["items"]?[1]?["renderOccurrenceIds"]?[0]?.GetValue<string>() == "occ:1",
        "offline GLB processing publishes the same explicit native occurrence bindings as the API");
    var stagedGlb = await new WorkerPipeline().RunOfflineAsync(snapshotPath, validGlb, Path.Combine(root, "glb-offline-output"));
    Assert(stagedGlb.DerivedArtifactKind == "GLB" && File.Exists(stagedGlb.DerivedArtifactPath), "valid GLB copied and revalidated");
    var stagedPdf = await new WorkerPipeline().RunOfflineAsync(snapshotPath, validPdf, Path.Combine(root, "pdf-offline-output"));
    Assert(stagedPdf.DerivedArtifactKind == "PDF" && File.Exists(stagedPdf.DerivedArtifactPath), "valid PDF copied and revalidated");
    var parasolidFile = Path.Combine(root, "part.x_b");
    await File.WriteAllTextAsync(parasolidFile, "binary fixture");
    var stagedParasolid = await new WorkerPipeline().RunOfflineAsync(snapshotPath, parasolidFile, Path.Combine(root, "parasolid-offline-output"));
    Assert(stagedParasolid.DerivedArtifactKind == "PARASOLID" && Path.GetExtension(stagedParasolid.DerivedArtifactPath) == ".x_b",
        "offline Parasolid retains its extension and nonempty bytes");
    var invalidGlb = Path.Combine(root, "invalid.glb");
    var glbBytes = await File.ReadAllBytesAsync(validGlb);
    glbBytes[12] = 3;
    await File.WriteAllBytesAsync(invalidGlb, glbBytes);
    AssertInvalid(() => NxDerivedArtifactValidator.ValidateGlb(invalidGlb), "unaligned GLB chunk rejected");
    var stagedStep = await new WorkerPipeline().RunOfflineAsync(snapshotPath, validStep, Path.Combine(root, "valid-offline-output"));
    Assert(stagedStep.DerivedArtifactKind == "STEP" && File.Exists(stagedStep.DerivedArtifactPath) &&
           await File.ReadAllTextAsync(stagedStep.DerivedArtifactPath!) == await File.ReadAllTextAsync(validStep),
        "offline STEP is staged with matching content");
    var truncatedStep = Path.Combine(root, "truncated.step");
    await File.WriteAllTextAsync(truncatedStep, "ISO-10303-21;\nHEADER;\nDATA;\n");
    AssertInvalid(() => NxDerivedArtifactValidator.ValidateStep(truncatedStep), "truncated STEP envelope rejected");
    var oversizedHeader = Path.Combine(root, "oversized-header.step");
    await File.WriteAllTextAsync(oversizedHeader, new string('x', 100000));
    AssertInvalid(() => NxDerivedArtifactValidator.ValidateStep(oversizedHeader), "oversized STEP header rejected");
    AssertInvalid(() => NxDerivedArtifactValidator.ValidateDerivedProvenance("step", null),
        "derived output without provenance rejected");
    AssertInvalid(() => NxDerivedArtifactValidator.ValidateDerivedProvenance("step", new Dictionary<string, string>
    {
        ["source_role"] = "native", ["SOURCE_ROLE"] = "other", ["generator"] = "test"
    }), "case-ambiguous provenance keys rejected");
    NxDerivedArtifactValidator.ValidateDerivedProvenance("step", new Dictionary<string, string>
    {
        ["source_role"] = "authoritative-native",
        ["generator"] = "test"
    });

    AssertInvalid(() => PackageBuilder.CreateExplicit(packageRoot, Path.Combine(root, "too-many.zip"), [packageDependency], 1, 1024), "package file-count limit");
    var enumerated = 0;
    IEnumerable<string> TooManyDependencies()
    {
        while (true) { enumerated++; yield return packageDependency; }
    }
    AssertInvalid(() => PackageBuilder.CreateExplicit(packageRoot, Path.Combine(root, "bounded-enumeration.zip"),
        TooManyDependencies(), 2, 1024), "dependency enumeration is bounded");
    Assert(enumerated == 2, "package file limit stops dependency enumeration promptly");
    AssertInvalid(() => PackageBuilder.CreateExplicit(packageRoot, Path.Combine(root, "too-large.zip"), [packageDependency], 3, 1), "package byte limit");

    var externalOne = Path.Combine(root, "external-one");
    var externalTwo = Path.Combine(root, "external-two");
    Directory.CreateDirectory(externalOne); Directory.CreateDirectory(externalTwo);
    var collisionOne = Path.Combine(externalOne, "same.prt"); var collisionTwo = Path.Combine(externalTwo, "same.prt");
    await File.WriteAllTextAsync(collisionOne, "one"); await File.WriteAllTextAsync(collisionTwo, "two");
    var externalPackage = PackageBuilder.CreateExplicit(packageRoot, Path.Combine(root, "external-layout.zip"), [collisionOne, collisionTwo]);
    Assert(externalPackage.Manifest.Files.Any(file => file.LogicalPath == "external1/same.prt") &&
           externalPackage.Manifest.Files.Any(file => file.LogicalPath == "external2/same.prt"),
        "external dependencies receive deterministic collision-free virtual folders");

    var unsafePath = Path.Combine(root, "unsafe.zip");
    using (var archive = ZipFile.Open(unsafePath, ZipArchiveMode.Create)) archive.CreateEntry("../escape.prt");
    var rejected = false;
    try { PackageExtractor.Reconstruct(unsafePath, Path.Combine(root, "unsafe"), "escape.prt"); } catch (InvalidDataException) { rejected = true; }
    Assert(rejected, "package traversal rejected");

    var drivePath = Path.Combine(root, "drive-qualified.zip");
    using (var archive = ZipFile.Open(drivePath, ZipArchiveMode.Create)) archive.CreateEntry("C:/escape.prt");
    AssertInvalid(() => PackageExtractor.Reconstruct(drivePath, Path.Combine(root, "drive-output"), "escape.prt"), "drive-qualified archive path rejected");

    var oversizedPath = Path.Combine(root, "oversized.zip");
    using (var archive = ZipFile.Open(oversizedPath, ZipArchiveMode.Create))
    {
        var entry = archive.CreateEntry("root.prt");
        using var writer = new StreamWriter(entry.Open()); writer.Write("1234567890");
    }
    AssertInvalid(() => PackageExtractor.Reconstruct(oversizedPath, Path.Combine(root, "oversized-output"), "root.prt", 2, 5), "expanded-size limit");
    try
    {
        PackageExtractor.Reconstruct(oversizedPath, Path.Combine(root, "invalid-limit-output"), "root.prt", 2, 0);
        throw new Exception("Assertion failed: invalid expanded-size limit rejected");
    }
    catch (ArgumentOutOfRangeException) { }

    var malformedPath = Path.Combine(root, "malformed.zip");
    await File.WriteAllTextAsync(malformedPath, "not a zip archive");
    AssertInvalid(() => PackageExtractor.Reconstruct(malformedPath, Path.Combine(root, "malformed-output"), "root.prt"), "malformed archive rejected");
}
finally { Directory.Delete(root, true); }

Console.WriteLine("All NX SDK-free core tests passed.");

internal sealed class RecordingExtractionBackend(NxSnapshot snapshot) : INxExtractionBackend
{
    public bool SnapshotExistedBeforeExport { get; private set; }
    public NxBackendProbe Probe() => new("TEST", true, "TEST", true, "SDK-free recording backend.");
    public Task<NxSnapshot> ExtractSnapshotAsync(NxAdapterRequest request, NxAdapterPaths paths,
        CancellationToken cancellationToken = default) => Task.FromResult(snapshot);
    public Task<IReadOnlyList<NxAdapterOutput>> ExportAsync(NxAdapterRequest request, NxAdapterPaths paths,
        NxSnapshot extractedSnapshot, CancellationToken cancellationToken = default)
    {
        SnapshotExistedBeforeExport = File.Exists(paths.Snapshot);
        Directory.CreateDirectory(paths.OutputDirectory);
        var file = Path.Combine(paths.OutputDirectory, "model.step");
        File.WriteAllText(file, "fixture");
        return Task.FromResult<IReadOnlyList<NxAdapterOutput>>([new("step", Path.GetRelativePath(paths.Workspace, file), "model/step",
            new Dictionary<string, string> { ["source_role"] = "authoritative-native", ["generator"] = "test" })]);
    }
}

internal sealed class WrongRootAnalyzer(string otherRoot) : INxDependencyAnalyzer
{
    public Task<NxDependencyAnalysis> AnalyzeAsync(string rootPath, IReadOnlyList<string> declaredDependencies,
        CancellationToken cancellationToken = default) => Task.FromResult(
        new NxDependencyAnalysis(otherRoot, [otherRoot], [], [], "test", false, []));
}

internal sealed class RecordedNativeAnalyzer(NxDependencyAnalysis analysis) : INxDependencyAnalyzer
{
    public Task<NxDependencyAnalysis> AnalyzeAsync(string rootPath, IReadOnlyList<string> declaredDependencies,
        CancellationToken cancellationToken = default) => Task.FromResult(analysis);
}

internal sealed class CancellingEvidenceList<T>(T item, CancellationTokenSource cancellation) : IReadOnlyList<T>
{
    public int Count => 1;
    public T this[int index] => index == 0 ? item : throw new IndexOutOfRangeException();
    public IEnumerator<T> GetEnumerator() { cancellation.Cancel(); yield return item; }
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}

internal sealed class InvalidAnalysisAnalyzer : INxDependencyAnalyzer
{
    public Task<NxDependencyAnalysis> AnalyzeAsync(string rootPath, IReadOnlyList<string> declaredDependencies,
        CancellationToken cancellationToken = default) => Task.FromResult(new NxDependencyAnalysis(rootPath,
            [rootPath], null!, [], "test", false, []));
}

internal sealed class InvalidExportBackend(NxSnapshot snapshot, string mode) : INxExtractionBackend
{
    public NxBackendProbe Probe() => new("TEST", true, "TEST", true, "SDK-free invalid exporter.");
    public Task<NxSnapshot> ExtractSnapshotAsync(NxAdapterRequest request, NxAdapterPaths paths,
        CancellationToken cancellationToken = default) => Task.FromResult(snapshot);
    public Task<IReadOnlyList<NxAdapterOutput>> ExportAsync(NxAdapterRequest request, NxAdapterPaths paths,
        NxSnapshot extractedSnapshot, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(paths.OutputDirectory);
        var file = Path.Combine(paths.OutputDirectory, "model.step");
        if (mode == "empty-file") File.WriteAllText(file, "");
        if (mode is "media" or "provenance") File.WriteAllText(file, "fixture");
        var relative = mode switch
        {
            "outside" => request.RootPath,
            "traversal" => "../outside.step",
            _ => Path.GetRelativePath(paths.Workspace, file)
        };
        var output = new NxAdapterOutput(mode == "wrong" ? "glb" : "step", relative,
            mode == "media" ? "text/plain" : "model/step", mode == "provenance" ? null :
            new Dictionary<string, string> { ["source_role"] = "authoritative-native", ["generator"] = "test" });
        return Task.FromResult<IReadOnlyList<NxAdapterOutput>>(mode switch
        {
            "empty" => [], "duplicate" => [output, output], _ => [output]
        });
    }
}

internal sealed class CancellingExportBackend(NxSnapshot snapshot, CancellationTokenSource cancellation) : INxExtractionBackend
{
    public int Calls { get; private set; }
    public NxBackendProbe Probe() => new("TEST", true, "TEST", true, "SDK-free cancelling exporter.");
    public Task<NxSnapshot> ExtractSnapshotAsync(NxAdapterRequest request, NxAdapterPaths paths,
        CancellationToken cancellationToken = default) => Task.FromResult(snapshot);
    public Task<IReadOnlyList<NxAdapterOutput>> ExportAsync(NxAdapterRequest request, NxAdapterPaths paths,
        NxSnapshot extractedSnapshot, CancellationToken cancellationToken = default)
    {
        Calls++;
        cancellation.Cancel();
        return Task.FromResult<IReadOnlyList<NxAdapterOutput>>([]);
    }
}

internal sealed class MixedExportBackend(NxSnapshot snapshot) : INxExtractionBackend
{
    public NxBackendProbe Probe() => new("TEST", true, "TEST", true, "SDK-free mixed exporter.");
    public Task<NxSnapshot> ExtractSnapshotAsync(NxAdapterRequest request, NxAdapterPaths paths,
        CancellationToken cancellationToken = default) => Task.FromResult(snapshot);
    public Task<IReadOnlyList<NxAdapterOutput>> ExportAsync(NxAdapterRequest request, NxAdapterPaths paths,
        NxSnapshot extractedSnapshot, CancellationToken cancellationToken = default)
    {
        if (request.RequestedOutputs.Single() == "glb")
            throw new NxExportException("NX_EXPORT_UNAVAILABLE", "GLB unavailable.");
        Directory.CreateDirectory(paths.OutputDirectory);
        var file = Path.Combine(paths.OutputDirectory, "model.step");
        File.WriteAllText(file, "fixture");
        return Task.FromResult<IReadOnlyList<NxAdapterOutput>>([new("step", Path.GetRelativePath(paths.Workspace, file), "model/step",
            new Dictionary<string, string> { ["source_role"] = "authoritative-native", ["generator"] = "test" })]);
    }
}

internal sealed class FailingExportBackend(NxSnapshot snapshot) : INxExtractionBackend
{
    public NxBackendProbe Probe() => new("TEST", true, "TEST", true, "SDK-free failing exporter.");
    public Task<NxSnapshot> ExtractSnapshotAsync(NxAdapterRequest request, NxAdapterPaths paths,
        CancellationToken cancellationToken = default) => Task.FromResult(snapshot);
    public Task<IReadOnlyList<NxAdapterOutput>> ExportAsync(NxAdapterRequest request, NxAdapterPaths paths,
        NxSnapshot extractedSnapshot, CancellationToken cancellationToken = default) =>
        throw new NxExportException("NX_STEP_EXPORT_FAILED", "Fixture STEP export failed.");
}


