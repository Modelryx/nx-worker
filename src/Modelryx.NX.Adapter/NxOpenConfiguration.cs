#if MODELRYX_NXOPEN
using NXOpen;

namespace Modelryx.NX.Adapter;

internal sealed partial class NxOpenSimplePartBackend
{
    private static void ApplyArrangement(Part part, string? name)
    {
        if (string.IsNullOrEmpty(name)) return;
        if (part.ComponentAssembly.RootComponent is null)
            throw new NotSupportedException("A named arrangement requires an NX assembly document.");
        var arrangement = part.ComponentAssembly.Arrangements.ToArray()
            .SingleOrDefault(item => item.Name.Equals(name, StringComparison.Ordinal));
        if (arrangement is null)
            throw new NotSupportedException($"Requested NX arrangement '{name}' does not exist.");
        part.ComponentAssembly.ActiveArrangement = arrangement;
        if (part.ComponentAssembly.ActiveArrangement?.Tag != arrangement.Tag)
            throw new InvalidDataException("NX did not activate the requested arrangement.");
        // The caller closes this disposable document without saving; selection never changes CAD sources.
    }

    private static NXObject[]? SelectedReferenceSetMembers(Part part, string? name)
    {
        if (string.IsNullOrEmpty(name) || name.Equals("Entire Part", StringComparison.OrdinalIgnoreCase))
            return null;
        if (name.Equals("Empty", StringComparison.OrdinalIgnoreCase)) return [];
        var selected = part.GetAllReferenceSets().SingleOrDefault(item => item.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            ?? throw new NotSupportedException($"Requested NX reference set '{name}' does not exist.");
        var members = selected.AskAllDirectMembers();
        // Only direct root components define this selection. Nested instance sets need separate qualification.
        if (members.OfType<NXOpen.Assemblies.Component>().Any(item =>
                item.Parent?.Tag != part.ComponentAssembly.RootComponent?.Tag))
            throw new NotSupportedException("Reference sets containing non-root component occurrences are unqualified.");
        return members;
    }

    private static string? CanonicalReferenceSetName(Part part, string? name) => string.IsNullOrEmpty(name) ? null
        : name.Equals("Entire Part", StringComparison.OrdinalIgnoreCase) ? "Entire Part"
        : name.Equals("Empty", StringComparison.OrdinalIgnoreCase) ? "Empty"
        : part.GetAllReferenceSets().SingleOrDefault(item => item.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.Name
            ?? throw new NotSupportedException($"Requested NX reference set '{name}' does not exist.");
}
#endif

