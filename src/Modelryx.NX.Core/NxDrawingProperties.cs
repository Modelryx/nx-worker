using System.Text.Json.Nodes;

namespace Modelryx.NX.Core;

public static class NxDrawingProperties
{
    public static JsonObject Normalize(NxDrawingEntity entity)
    {
        var result = new JsonObject { ["stable_id"] = entity.Id, ["page"] = entity.Page, ["text"] = entity.Text,
            ["value"] = entity.Value, ["unit"] = entity.Unit, ["view"] = entity.View,
            ["properties"] = entity.Properties?.DeepClone() ?? new JsonObject() };
        var native = entity.Properties;
        if (native is null) return result;
        var type = native["native_type"]?.GetValue<string>() ?? "";
        var kind = type.Contains("Angular", StringComparison.OrdinalIgnoreCase) ? "angular"
            : type.Contains("Diameter", StringComparison.OrdinalIgnoreCase) ? "diameter"
            : type.Contains("Radial", StringComparison.OrdinalIgnoreCase) ? "radial"
            : type.Contains("Ordinate", StringComparison.OrdinalIgnoreCase) ? "ordinate"
            : type.Contains("ArcLength", StringComparison.OrdinalIgnoreCase) ? "arc"
            : type.Contains("Linear", StringComparison.OrdinalIgnoreCase) || type.Contains("Horizontal", StringComparison.OrdinalIgnoreCase) ||
              type.Contains("Vertical", StringComparison.OrdinalIgnoreCase) || type.Contains("Parallel", StringComparison.OrdinalIgnoreCase) ? "linear" : null;
        if (kind is not null) result["dimension_kind"] = kind;
        // Angular evidence is retained in native properties until its analysis unit is explicitly known.
        if (kind is not null and not "angular" && native["native_computed_size"] is JsonValue raw &&
            raw.TryGetValue<double>(out var value) &&
            NxNativeValues.LengthMillimeters(value, native["native_part_units"]?.GetValue<string>()) is { } millimeters)
        {
            result["value"] = millimeters;
            result["unit"] = "mm";
            var tolerance = new JsonObject { ["format"] = native["native_tolerance_type"]?.DeepClone() };
            foreach (var side in new[] { "upper", "lower" })
                if (native[$"native_{side}_tolerance"] is JsonValue rawTolerance && rawTolerance.TryGetValue<double>(out var number))
                    tolerance[side] = NxNativeValues.LengthMillimeters(number, native["native_part_units"]?.GetValue<string>());
            if (tolerance.ContainsKey("upper") || tolerance.ContainsKey("lower")) result["tolerance"] = tolerance;
        }
        foreach (var field in new[] { "scale", "rotation_deg", "projection_direction", "view_kind" })
            if (native[$"normalized_{field}"] is { } fieldValue) result[field] = fieldValue.DeepClone();
        return result;
    }
}
