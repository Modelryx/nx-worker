using System.Text.Json.Nodes;

namespace Modelryx.NX.Core;

public static class NxFeatureProperties
{
    public static JsonObject Normalize(NxFeature feature)
    {
        var result = feature.Properties?.DeepClone().AsObject() ?? new JsonObject();
        result["suppressed"] = feature.Suppressed;
        result["native_type"] = feature.Type;
        foreach (var (target, candidates) in LengthAliases)
            foreach (var candidate in candidates)
                if (result[candidate] is JsonValue scalar && scalar.TryGetValue<double>(out var value) && double.IsFinite(value))
                {
                    result[target] = value;
                    break;
                }
        foreach (var (target, candidate) in new[] { ("thread_designation", "native_ThreadSize"),
                     ("thread_standard", "native_ThreadStandard"), ("thread_class", "native_ThreadClass"),
                     ("hole_kind", "native_TypeOfHole"), ("pattern_type", "native_PatternService.PatternType") })
            if (result[candidate] is { } value) result[target] = value.DeepClone();
        foreach (var (target, candidate) in new[] { ("angle_deg", "Angle_deg"), ("countersink_angle_deg", "GeneralCountersinkAngle_deg"),
                     ("x_count", "native_PatternService.RectangularDefinition.XSpacing.NCopies"),
                     ("y_count", "native_PatternService.RectangularDefinition.YSpacing.NCopies"),
                     ("angular_count", "native_PatternService.CircularDefinition.AngularSpacing.NCopies") })
            if (result[candidate] is { } value) result[target] = value.DeepClone();
        if (result["native_DepthOption"] is JsonValue depth && depth.TryGetValue<string>(out var option))
        {
            if (option is "ThroughBody" or "ThroughAll") result["through"] = true;
            else if (option is "Value" or "Blind") result["through"] = false;
        }
        return result;
    }

    private static readonly (string, string[])[] LengthAliases =
    [
        ("diameter_mm", ["GeneralSimpleHoleDiameter_mm", "HoleDiameter_mm", "Diameter_mm"]),
        ("depth_mm", ["GeneralSimpleHoleDepth_mm", "HoleDepth_mm", "Depth_mm"]),
        ("radius_mm", ["Radius_mm"]), ("length_mm", ["Length_mm"]),
        ("counterbore_diameter_mm", ["GeneralCounterboreDiameter_mm"]),
        ("counterbore_depth_mm", ["GeneralCounterboreDepth_mm"]),
        ("countersink_diameter_mm", ["GeneralCountersinkDiameter_mm"]),
        ("thread_pitch_mm", ["ThreadPitch_mm", "Pitch_mm"]), ("tapped_depth_mm", ["ThreadDepth_mm"]),
        ("first_offset_mm", ["FirstOffset_mm"]), ("second_offset_mm", ["SecondOffset_mm"]),
        ("thickness_mm", ["Thickness_mm"]), ("start_offset_mm", ["Limits_StartExtend_Value_mm"]),
        ("end_offset_mm", ["Limits_EndExtend_Value_mm"]),
        ("x_pitch_mm", ["PatternService_RectangularDefinition_XSpacing_PitchDistance_mm"]),
        ("y_pitch_mm", ["PatternService_RectangularDefinition_YSpacing_PitchDistance_mm"])
    ];
}
