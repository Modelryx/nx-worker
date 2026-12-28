using System.Text.Json.Nodes;

namespace Modelryx.NX.Core;

public sealed record Point3(double XMm, double YMm, double ZMm);

public sealed record Bounds3(Point3 Min, Point3 Max)
{
    public Point3 Size => new(Max.XMm - Min.XMm, Max.YMm - Min.YMm, Max.ZMm - Min.ZMm);
    public Point3 Center => new(Min.XMm / 2 + Max.XMm / 2, Min.YMm / 2 + Max.YMm / 2, Min.ZMm / 2 + Max.ZMm / 2);
}

public sealed record NxPhysical(
    double? VolumeMm3,
    double? SurfaceAreaMm2,
    double? MassKg,
    double? DensityKgM3,
    string? Material,
    Bounds3? Bounds,
    Point3? CenterOfMass = null);

public sealed record NxExpression(
    string Name,
    string? Formula,
    double? Value,
    string? Unit,
    bool IsUserExpression,
    string? ValueType = null,
    string? TextValue = null,
    bool? BooleanValue = null,
    string? Description = null);

public sealed record NxFeature(
    string Id,
    string Name,
    string Type,
    bool Suppressed,
    JsonObject? Properties = null);

public sealed record NxAttribute(
    string Title,
    string ValueType,
    string? StringValue = null,
    double? NumberValue = null,
    int? IntegerValue = null,
    bool? BooleanValue = null,
    string? Unit = null,
    string? Category = null,
    int? ArrayIndex = null,
    bool IsArray = false);

public sealed record NxTopology(
    int SolidCount,
    int SheetBodyCount,
    int FaceCount,
    int EdgeCount,
    int VertexCount);

public sealed record NxBody(
    string Id,
    string Name,
    string Kind,
    bool Visible,
    bool LayerVisible,
    NxPhysical? Physical = null);

public sealed record NxPmiEntity(
    string Id,
    string Type,
    string? Text,
    double? Value = null,
    string? Unit = null,
    JsonObject? Properties = null);

public sealed record NxDrawingEntity(
    string Id,
    string Type,
    int Page,
    string? Text = null,
    double? Value = null,
    string? Unit = null,
    string? View = null,
    JsonObject? Properties = null);

public sealed record NxUnassignedDrawingEntity(string Id, string Type, string? Text, JsonObject? Properties = null);

public sealed record NxBomEvidence(string QuantityType, double? Quantity = null, string? Unit = null,
    string? AsRequired = null, bool? NonGeometric = null, string? ItemNumber = null,
    string? Structure = null, bool? Excluded = null, string? FamilyTemplate = null,
    IReadOnlyList<string>? FamilyCriteria = null);

public sealed record NxOccurrence(
    string Id,
    string Name,
    string PrototypeId,
    string? ParentId,
    string? PrototypePath,
    IReadOnlyList<double> Transform,
    bool Suppressed,
    bool Visible,
    string LoadState,
    string? ReferenceSet = null,
    string? Arrangement = null,
    string? PartNumber = null,
    string? Revision = null,
    string? Description = null,
    bool? ReferenceOnly = null,
    bool? Substitute = null,
    IReadOnlyDictionary<string, JsonNode?>? Attributes = null,
    IReadOnlyList<NxAttribute>? TypedAttributes = null,
    NxPhysical? Physical = null,
    string? DocumentKind = null,
    string? RepresentationMode = null,
    string? PositionStatus = null,
    int? SiblingOrder = null,
    string? LoadDiagnostic = null,
    bool HasOwnGeometry = false,
    IReadOnlyList<NxAttribute>? PrototypeAttributes = null,
    NxPhysical? OwnPhysical = null,
    NxBomEvidence? Bom = null,
    IReadOnlyList<double>? Color = null,
    bool IncludedInReferenceSet = true);

public sealed record NxDrawingSheet(
    string Id,
    string Name,
    int Page,
    double? WidthMm,
    double? HeightMm,
    int ViewCount,
    IReadOnlyDictionary<string, JsonNode?>? TitleBlockAttributes = null);

public sealed record NxLicenseFeatureState(
    string Name,
    bool Present,
    bool CheckedOut,
    bool ReservedInAdapter);

public sealed record NxLicenseEvidence(
    string Status,
    IReadOnlyList<NxLicenseFeatureState> Features,
    IReadOnlyList<string> ReservedFeatures,
    string? NxVersion = null);

public sealed record NxSnapshot(
    string SourceFilename,
    string? SystemVersion,
    string DocumentType,
    string DisplayName,
    string? PartNumber,
    string? Revision,
    string? Description,
    string Units,
    NxPhysical? Physical,
    IReadOnlyList<NxExpression> Expressions,
    IReadOnlyList<NxFeature> Features,
    IReadOnlyList<NxOccurrence> Occurrences,
    IReadOnlyList<NxDrawingSheet> DrawingSheets,
    IReadOnlyDictionary<string, JsonNode?>? Attributes = null,
    IReadOnlyList<string>? Warnings = null,
    string? ActiveReferenceSet = null,
    string? ActiveArrangement = null,
    string? WorkPart = null,
    string? DisplayPart = null,
    IReadOnlyList<NxAttribute>? TypedAttributes = null,
    NxTopology? Topology = null,
    IReadOnlyList<NxBody>? Bodies = null,
    IReadOnlyList<NxPmiEntity>? Pmi = null,
    IReadOnlyList<NxDrawingEntity>? DrawingEntities = null,
    string? NxOpenVersion = null,
    NxLicenseEvidence? License = null,
    bool HasOwnGeometry = false,
    IReadOnlyList<NxUnassignedDrawingEntity>? UnassignedDrawingEntities = null);

public sealed record WorkerOutputs(
    string RawSnapshotPath,
    string PartMetadataPath,
    string PreviewManifestPath,
    string? DerivedArtifactPath,
    string? DerivedArtifactKind);

