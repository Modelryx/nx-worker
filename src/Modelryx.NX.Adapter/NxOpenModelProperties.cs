#if MODELRYX_NXOPEN
using NXOpen;
using Modelryx.NX.Core;

namespace Modelryx.NX.Adapter;

internal sealed partial class NxOpenSimplePartBackend
{
    private static IReadOnlyList<NxAttribute> ExtractAttributes(NXObject nativeObject) => nativeObject.GetUserAttributes()
        .Where(attribute => !attribute.Unset)
        .Select(attribute =>
        {
            var type = attribute.Type.ToString().ToLowerInvariant();
            return new NxAttribute(
                attribute.Title,
                type,
                StringValue: type is "string" or "reference" or "time"
                    ? type == "reference" ? attribute.ReferenceValue
                    : type == "time" ? attribute.TimeValue
                    : attribute.StringValue
                    : null,
                NumberValue: type == "real" ? attribute.RealValue : null,
                IntegerValue: type == "integer" ? attribute.IntegerValue : null,
                BooleanValue: type == "boolean" ? attribute.BooleanValue : null,
                Unit: attribute.Unit?.Name,
                Category: NxNativeValues.Member(attribute, "Category") as string,
                ArrayIndex: NxNativeValues.Member(attribute, "Array") is true
                    ? NxNativeValues.Member(attribute, "ArrayElementIndex") as int? ?? NxNativeValues.Member(attribute, "Index") as int? : null,
                IsArray: NxNativeValues.Member(attribute, "Array") is true);
        })
        .ToArray();

    private static IReadOnlyList<NxExpression> ExtractExpressions(Part part) => part.Expressions.ToArray()
        .Select(expression =>
        {
            var type = expression.Type;
            double? value = type.Equals("Number", StringComparison.OrdinalIgnoreCase)
                ? expression.Value
                : type.Equals("Integer", StringComparison.OrdinalIgnoreCase)
                    ? expression.IntegerValue
                    : null;
            return new NxExpression(expression.Name, expression.RightHandSide, value,
                expression.Units?.Name, expression.IsUserSpecified, type,
                TextValue: type.Equals("String", StringComparison.OrdinalIgnoreCase)
                    ? NxNativeValues.Member(expression, "StringValue") as string : null,
                BooleanValue: type.Equals("Boolean", StringComparison.OrdinalIgnoreCase)
                    ? NxNativeValues.Member(expression, "BooleanValue") as bool? : null,
                Description: NxNativeValues.Member(expression, "Description") as string);
        })
        .ToArray();

    private static IReadOnlyList<NxFeature> ExtractFeatures(Part part, ICollection<string> warnings) => part.Features.ToArray()
        .Select(feature => new NxFeature(feature.JournalIdentifier, feature.GetFeatureName(),
            feature.FeatureType, feature.Suppressed, CaptureFeatureProperties(part, feature, warnings)))
        .ToArray();
}
#endif
