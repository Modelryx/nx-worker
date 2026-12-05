
using System.Globalization;
using System.Reflection;
using System.Text.Json.Nodes;

namespace Modelryx.NX.Core;

/// <summary>
/// Read-only access to version-dependent NX evidence.
/// Never invokes setters or commits.
/// Reflection failures return null.
/// </summary>
public static class NxNativeValues
{
    private const BindingFlags InstanceFlags =
        BindingFlags.Public | BindingFlags.Instance;

    /// <summary>
    /// Reads a public property or field.
    /// Returns null if the member does not exist or cannot be read.
    /// </summary>
    public static object? Member(object? instance, string name)
    {
        if (instance is null || string.IsNullOrWhiteSpace(name))
            return null;

        try
        {
            var type = instance.GetType();
            var property = type.GetProperty(name, InstanceFlags);

            if (property is not null &&
                property.GetIndexParameters().Length == 0 &&
                property.GetMethod is { IsPublic: true, IsStatic: false })
            {
                return property.GetValue(instance);
            }

            var field = type.GetField(name, InstanceFlags);
            return field?.GetValue(instance);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Invokes a matching public instance method.
    /// Selects the best compatible overload and copies ref and out values back to the arguments.
    /// Returns null if lookup, conversion, or invocation fails.
    /// </summary>
    public static object? Call(
        object? instance,
        string name,
        params object?[]? arguments)
    {
        if (instance is null || string.IsNullOrWhiteSpace(name))
            return null;

        arguments ??= [];

        try
        {
            var methods = instance.GetType()
                .GetMethods(InstanceFlags)
                .Where(method =>
                    method.Name == name &&
                    !method.ContainsGenericParameters &&
                    !method.IsGenericMethodDefinition &&
                    method.GetParameters().Length == arguments.Length)
                .Select(method => new
                {
                    Method = method,
                    Parameters = method.GetParameters(),
                    Score = MatchScore(method.GetParameters(), arguments)
                })
                .Where(candidate => candidate.Score >= 0)
                .OrderBy(candidate => candidate.Score)
                .ToList();

            if (methods.Count == 0)
                return null;

            // Avoid selecting an arbitrary overload when equally good matches exist.
            if (methods.Count > 1 &&
                methods[0].Score == methods[1].Score)
                return null;

            var selected = methods[0];

            var convertedArguments = selected.Parameters
                .Select((parameter, index) =>
                    ConvertArgument(arguments[index], GetArgumentType(parameter.ParameterType)))
                .ToArray();

            var result = selected.Method.Invoke(instance, convertedArguments);
            for (var i = 0; i < selected.Parameters.Length; i++)
            {
                var parameter = selected.Parameters[i];
                if (parameter.ParameterType.IsByRef && (!parameter.IsIn || parameter.IsOut))
                    arguments[i] = convertedArguments[i];
            }

            return result;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Scores argument compatibility.
    /// Lower scores represent better matches.
    /// -1 means incompatible.
    /// </summary>
    private static int MatchScore(
        ParameterInfo[] parameters,
        object?[] arguments)
    {
        var score = 0;

        for (var i = 0; i < parameters.Length; i++)
        {
            var parameterType = parameters[i].ParameterType;
            var argument = arguments[i];

            if (argument is null)
            {
                if (parameterType.IsValueType &&
                    Nullable.GetUnderlyingType(parameterType) is null)
                    return -1;

                score += 2;
                continue;
            }

            parameterType = GetArgumentType(parameterType);
            var argumentType = argument.GetType();

            if (parameterType == argumentType)
                continue;

            if (parameterType.IsAssignableFrom(argumentType))
            {
                score += 1;
                continue;
            }

            if (CanConvert(argument, parameterType))
            {
                score += 3;
                continue;
            }

            return -1;
        }

        return score;
    }

    private static Type GetArgumentType(Type parameterType) =>
        parameterType.IsByRef ? parameterType.GetElementType()! : parameterType;

    /// <summary>
    /// Checks whether an argument can be converted to the target type.
    /// </summary>
    private static bool CanConvert(object argument, Type targetType)
    {
        try
        {
            var type = Nullable.GetUnderlyingType(targetType) ?? targetType;

            if (type.IsInstanceOfType(argument))
                return true;

            if (type.IsEnum)
            {
                if (argument is string text)
                    return Enum.TryParse(type, text, true, out _);

                return IsNumeric(argument.GetType());
            }

            return IsNumeric(type) && IsNumeric(argument.GetType());
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Converts an argument to the expected parameter type.
    /// </summary>
    private static object? ConvertArgument(object? argument, Type targetType)
    {
        if (argument is null)
            return null;

        if (targetType.IsInstanceOfType(argument))
            return argument;

        var type = Nullable.GetUnderlyingType(targetType) ?? targetType;

        if (type.IsEnum)
        {
            return argument is string text
                ? Enum.Parse(type, text, true)
                : Enum.ToObject(type, argument);
        }

        return Convert.ChangeType(argument, type, CultureInfo.InvariantCulture);
    }

    private static bool IsNumeric(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;

        return Type.GetTypeCode(type) is
            TypeCode.Byte or
            TypeCode.SByte or
            TypeCode.Int16 or
            TypeCode.UInt16 or
            TypeCode.Int32 or
            TypeCode.UInt32 or
            TypeCode.Int64 or
            TypeCode.UInt64 or
            TypeCode.Single or
            TypeCode.Double or
            TypeCode.Decimal;
    }

    /// <summary>
    /// Converts supported scalar values to JSON.
    /// Unsupported values return null.
    /// </summary>
    public static JsonNode? Scalar(object? value) => value switch
    {
        null => null,

        string text => JsonValue.Create(text),
        bool flag => JsonValue.Create(flag),

        byte number => JsonValue.Create(number),
        sbyte number => JsonValue.Create(number),
        short number => JsonValue.Create(number),
        ushort number => JsonValue.Create(number),
        int number => JsonValue.Create(number),
        uint number => JsonValue.Create(number),
        long number => JsonValue.Create(number),
        ulong number => JsonValue.Create(number),

        decimal number => JsonValue.Create(number),

        double number when double.IsFinite(number) =>
            JsonValue.Create(number),

        float number when float.IsFinite(number) =>
            JsonValue.Create(number),

        Enum enumeration =>
            JsonValue.Create(enumeration.ToString()),

        _ => null
    };

    /// <summary>
    /// Converts supported length units to millimeters.
    /// </summary>
    public static double? LengthMillimeters(double? value, string? unit)
    {
        if (value is null || !double.IsFinite(value.Value))
            return null;

        return NormalizeUnit(unit) switch
        {
            "mm" or "millimeter" or "millimeters" or
            "millimetre" or "millimetres" => value,

            "in" or "inch" or "inches" => value * 25.4,

            "cm" or "centimeter" or "centimeters" or
            "centimetre" or "centimetres" => value * 10,

            "m" or "meter" or "meters" or
            "metre" or "metres" => value * 1000,

            "um" or "micrometer" or "micrometers" or
            "micrometre" or "micrometres" or "micron" or "microns" =>
                value / 1000,

            _ => null
        };
    }

    /// <summary>
    /// Converts supported angle units to degrees.
    /// </summary>
    public static double? AngleDegrees(double value, string? unit)
    {
        if (!double.IsFinite(value))
            return null;

        return NormalizeUnit(unit) switch
        {
            "degree" or "degrees" or "deg" => value,

            "radian" or "radians" or "rad" =>
                value * (180.0 / Math.PI),

            _ => null
        };
    }

    private static string NormalizeUnit(string? unit) =>
        unit?.Trim().ToLowerInvariant() ?? string.Empty;
}
