#if MODELRYX_NXOPEN
using NXOpen.Assemblies;
using Modelryx.NX.Core;

namespace Modelryx.NX.Adapter;

internal sealed partial class NxOpenSimplePartBackend
{
    private static NxBomEvidence CaptureBom(Component component, IReadOnlyList<NxAttribute> attributes)
    {
        var type = component.GetComponentQuantityType();
        string? unit = null;
        double? quantity = type switch
        {
            ComponentQuantity.Integer => component.GetIntegerQuantity(),
            ComponentQuantity.Real => component.GetRealQuantity(out unit),
            _ => null
        };
        if (quantity is { } value && (!double.IsFinite(value) || value < 0))
            throw new InvalidDataException("NX component BOM quantity is invalid.");
        string? template = null;
        string[]? criteria = null;
        var family = component.GetPartFamilyInstanceSelectionCriteria();
        if (family is not null && family.IsValidPartFamilyInstanceSelectionCriteria())
        {
            template = family.Family?.TemplateName;
            family.GetCriteriaStrings(out criteria);
        }
        return new NxBomEvidence(type.ToString(), quantity, unit,
            type == ComponentQuantity.AsRequired ? component.GetAsRequiredQuantity() : null,
            component.GetNonGeometricState(), NxPropertyResolver.Text(attributes, "item_number", "find_number"),
            NxPropertyResolver.Text(attributes, "bom_structure"),
            NxPropertyResolver.Boolean(attributes, "bom_excluded", "excluded"), template, criteria);
    }
}
#endif
