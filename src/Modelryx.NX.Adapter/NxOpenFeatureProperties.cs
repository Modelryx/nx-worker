#if MODELRYX_NXOPEN
using NXOpen;
using NXOpen.Features;
using Modelryx.NX.Core;
using Modelryx.NX.Automation;
using System.Text.Json.Nodes;

namespace Modelryx.NX.Adapter;

internal sealed partial class NxOpenSimplePartBackend
{
    private static JsonObject CaptureFeatureProperties(Part part, Feature feature, ICollection<string> warnings)
    {
        var properties = new JsonObject();
        var expressions = NxEvidenceCapture.Optional($"expressions for feature '{feature.JournalIdentifier}'",
            () => feature.GetExpressions(), [], warnings);
        var native = new JsonArray();
        foreach (var expression in expressions)
            NxEvidenceCapture.Optional($"feature expression '{expression.Name}'", () =>
            {
                var item = new JsonObject { 
                    ["name"] = expression.Name,
                    ["formula"] = expression.RightHandSide,
                    ["unit"] = expression.Units?.Name,
                    ["description"] = NxNativeValues.Member(expression, "Description") as string };
                if (expression.Type.Equals("Number", StringComparison.OrdinalIgnoreCase))
                   item["value"] = expression.Value;
                else if (expression.Type.Equals("Integer", StringComparison.OrdinalIgnoreCase))
                   item["value"] = expression.IntegerValue;
                native.Add(item);
                return true;
            }, false, warnings);
        
        // The public properties schema allows scalar values; retain structured expression evidence as JSON.
        properties["native_expressions_json"] = native.ToJsonString();
        var factory = feature.GetType().Name switch
        {
            "HolePackage" => "CreateHolePackageBuilder",
            "Hole" => "CreateHoleBuilder",
            "Extrude" => "CreateExtrudeBuilder",
            "Revolve" => "CreateRevolveBuilder",
            "EdgeBlend" => "CreateEdgeBlendBuilder",
            "Chamfer" => "CreateChamferBuilder",
            "Thread" => "CreateThreadBuilder",
            "PatternFeature" => "CreatePatternFeatureBuilder",
            "Shell" => "CreateShellBuilder",
            _ => null
        };
        
        if (factory is null) return properties;
        object? builder = null;
        try
        {
            builder = NxNativeValues.Call(part.Features, factory, feature);
            if (builder is null) return properties;
            if (factory == "CreateEdgeBlendBuilder")
            {
                var radii = new List<double>();
                if (NxNativeValues.Call(builder, "GetNumberOfValidChainsets") is int count && count is >= 0 and <= 10000)
                    for (var index = 0; index < count; index++)
                        NxEvidenceCapture.Optional($"blend chain {index} for '{feature.JournalIdentifier}'", () =>
                        {
                            object?[] arguments = [index, null, null];
                            NxNativeValues.Call(builder, "GetChainset", arguments);
                            if (arguments[2] is Expression radius &&
                                NxNativeValues.LengthMillimeters(radius.Value, radius.Units?.Name) is { } length && double.IsFinite(length))
                                radii.Add(length);
                            return true;
                        }, false, warnings);
                if (radii.Count > 0)
                {
                    properties["blend_chain_radii_mm"] = new JsonArray(radii.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray());
                    if (radii.Distinct().Count() == 1) properties["radius_mm"] = radii[0];
                }
            }
            foreach (var path in FeaturePropertyPaths)
            {
                NxEvidenceCapture.Optional($"feature '{feature.JournalIdentifier}' property '{path}'", () =>
                {
                    object? value = builder;
                    foreach (var member in path.Split('.')) value = NxNativeValues.Member(value, member);
                    if (value is Expression expression)
                    {
                        properties[$"native_{path}_formula"] = expression.RightHandSide;
                        properties[$"native_{path}_unit"] = expression.Units?.Name;
                        if (expression.Type.Equals("Number", StringComparison.OrdinalIgnoreCase))
                        {
                            var number = expression.Value;
                            if (double.IsFinite(number))
                            {
                                properties[$"native_{path}"] = number;
                                if (NxNativeValues.LengthMillimeters(number, expression.Units?.Name) is { } length)
                                    properties[$"{path.Replace('.', '_')}_mm"] = length;
                                if (NxNativeValues.AngleDegrees(number, expression.Units?.Name) is { } angle)
                                    properties[$"{path.Replace('.', '_')}_deg"] = angle;
                            }
                        }
                        else if (expression.Type.Equals("Integer", StringComparison.OrdinalIgnoreCase))
                            properties[$"native_{path}"] = expression.IntegerValue;
                    }
                    else if (NxNativeValues.Scalar(value) is { } scalar) properties[$"native_{path}"] = scalar;
                    return true;
                }, false, warnings);
            }
        }
        catch (Exception error)
        {
            warnings.Add($"Feature detail extraction was unavailable for '{feature.JournalIdentifier}': {error.GetBaseException().Message}");
        }
        finally
        {
            if (builder is not null) NxEvidenceCapture.Optional($"feature builder cleanup for '{feature.JournalIdentifier}'", () =>
            { NxNativeValues.Call(builder, "Destroy"); return true; }, false, warnings);
        }
        return properties;
    }

    // Getter-only whitelist: inspect existing features, destroy the builder, never commit or save.
    private static readonly string[] FeaturePropertyPaths =
    [
        "GeneralSimpleHoleDiameter",
        "GeneralSimpleHoleDepth",
        "GeneralCounterboreDiameter",
        "GeneralCounterboreDepth",
        "GeneralCountersinkDiameter",
        "GeneralCountersinkAngle",
        "DrillSizeDiameter",
        "ThreadDepth",
        "ThreadSize",
        "ThreadStandard",
        "ThreadType",
        "ThreadClass",
        "ThreadPitch",
        "TapDrillDiameter",
        "TapDrillDepth",
        "HoleDiameter",
        "HoleDepth",
        "Diameter",
        "Depth",
        "DepthOption",
        "TypeOfHole",
        "SizeOfHole",
        "Pitch",
        "Length",
        "Radius",
        "FirstOffset",
        "SecondOffset",
        "Angle",
        "SymmetricOffset",
        "Limits.StartExtend.Value",
        "Limits.EndExtend.Value",
        "Limits.StartExtend.TrimType",
        "Limits.EndExtend.TrimType",
        "Thickness",
        "PatternService.PatternType",
        "PatternService.RectangularDefinition.XSpacing.NCopies",
        "PatternService.RectangularDefinition.XSpacing.PitchDistance",
        "PatternService.RectangularDefinition.YSpacing.NCopies",
        "PatternService.RectangularDefinition.YSpacing.PitchDistance",
        "PatternService.CircularDefinition.AngularSpacing.NCopies",
        "PatternService.CircularDefinition.AngularSpacing.PitchAngle"
    ];
}
#endif
