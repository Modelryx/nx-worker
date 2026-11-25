using System.Reflection;
using System.Text.Json.Nodes;

namespace Modelryx.NX.Core;

/// <summary>Read-only access to version-dependent NX evidence; never invokes setters or commits.</summary>
public static class NxNativeValues
{
    public static object? Member(object? instance, string name)
    {
        if (instance is null) return null;
        var type = instance.GetType();
        var property = type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
        return property is not null && property.GetIndexParameters().Length == 0 ? property.GetValue(instance)
            : type.GetField(name, BindingFlags.Public | BindingFlags.Instance)?.GetValue(instance);
    }

    public static object? Call(object instance, string name, params object?[] arguments)
    {
        var method = instance.GetType().GetMethods().FirstOrDefault(method => method.Name == name &&
            method.GetParameters().Length == arguments.Length && method.GetParameters().Select((parameter, index) =>
                arguments[index] is null || parameter.ParameterType.IsInstanceOfType(arguments[index])).All(value => value));
        return method?.Invoke(instance, arguments);
    }

    public static JsonNode? Scalar(object? value) => value switch
    {
        null => null, string text => JsonValue.Create(text), bool flag => JsonValue.Create(flag),
        int number => JsonValue.Create(number), long number => JsonValue.Create(number),
        double number when double.IsFinite(number) => JsonValue.Create(number),
        float number when float.IsFinite(number) => JsonValue.Create(number),
        Enum enumeration => JsonValue.Create(enumeration.ToString()), _ => null
    };

    public static double? LengthMillimeters(double? value, string? unit) => unit?.ToLowerInvariant() switch
    {
        "mm" or "millimeter" or "millimetre" => value,
        "in" or "inch" or "inches" => value * 25.4,
        "cm" or "centimeter" => value * 10,
        "m" or "meter" => value * 1000,
        "um" or "micrometer" or "micron" => value / 1000,
        _ => null
    };

    public static double? AngleDegrees(double value, string? unit) => unit?.ToLowerInvariant() switch
    {
        "degree" or "degrees" or "deg" => value,
        "radian" or "radians" or "rad" => value * 180 / Math.PI,
        _ => null
    };
}
