
#if MODELRYX_NXOPEN
using NXOpen.Assemblies;
using Modelryx.NX.Core;

namespace Modelryx.NX.Adapter;

internal sealed partial class NxOpenSimplePartBackend
{
    private static NxBomEvidence CaptureBom(
        Component component,
        IReadOnlyList<NxAttribute> attributes)
    {
        ArgumentNullException.ThrowIfNull(component);
        ArgumentNullException.ThrowIfNull(attributes);

        var (type, quantity, unit) = CaptureQuantity(component);

        var (template, criteria) = CapturePartFamily(component);

        return new NxBomEvidence(
            type.ToString(),
            quantity,
            unit,
            type == ComponentQuantity.AsRequired
                ? component.GetAsRequiredQuantity()
                : null,
            component.GetNonGeometricState(),
            NxPropertyResolver.Text(
                attributes,
                "item_number",
                "find_number"),
            NxPropertyResolver.Text(
                attributes,
                "bom_structure"),
            NxPropertyResolver.Boolean(
                attributes,
                "bom_excluded",
                "excluded"),
            template,
            criteria);
    }

    private static (
        ComponentQuantity Type,
        double? Quantity,
        string? Unit)
        CaptureQuantity(Component component)
    {
        var type = component.GetComponentQuantityType();

        string? unit = null;

        double? quantity = type switch
        {
            ComponentQuantity.Integer =>
                component.GetIntegerQuantity(),

            ComponentQuantity.Real =>
                component.GetRealQuantity(out unit),

            _ => null
        };

        if (quantity is { } value &&
            (!double.IsFinite(value) || value < 0))
        {
            throw new InvalidDataException(
                "NX component BOM quantity is invalid.");
        }

        return (type, quantity, unit);
    }

    private static (
        string? Template,
        string[]? Criteria)
        CapturePartFamily(Component component)
    {
        var family =
            component.GetPartFamilyInstanceSelectionCriteria();

        if (family is null ||
            !family.IsValidPartFamilyInstanceSelectionCriteria())
        {
            return (null, null);
        }

        var template = family.Family?.TemplateName;

        family.GetCriteriaStrings(out var criteria);

        return (template, criteria);
    }
}
#endif
