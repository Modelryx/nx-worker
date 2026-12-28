
#if MODELRYX_NXOPEN
using NXOpen;
using NXOpen.Assemblies;

namespace Modelryx.NX.Adapter;

internal sealed partial class NxOpenSimplePartBackend
{
    private const string EntirePartReferenceSet = "Entire Part";
    private const string EmptyReferenceSet = "Empty";

    private static void ApplyArrangement(Part part, string? name)
    {
        ArgumentNullException.ThrowIfNull(part);

        if (string.IsNullOrEmpty(name))
            return;

        var assembly = part.ComponentAssembly;

        if (assembly.RootComponent is null)
        {
            throw new NotSupportedException(
                "A named arrangement requires an NX assembly document.");
        }

        var arrangement = assembly.Arrangements
            .ToArray()
            .SingleOrDefault(item =>
                item.Name.Equals(name, StringComparison.Ordinal));

        if (arrangement is null)
        {
            throw new NotSupportedException(
                $"Requested NX arrangement '{name}' does not exist.");
        }

        assembly.ActiveArrangement = arrangement;

        if (assembly.ActiveArrangement?.Tag != arrangement.Tag)
        {
            throw new InvalidDataException(
                "NX did not activate the requested arrangement.");
        }

        // The caller closes this disposable document without saving.
        // Selection never changes CAD sources.
    }

    private static NXObject[]? SelectedReferenceSetMembers(
        Part part,
        string? name)
    {
        ArgumentNullException.ThrowIfNull(part);

        if (IsEntirePart(name))
            return null;

        if (IsEmpty(name))
            return [];

        var referenceSet = FindReferenceSet(part, name!);

        var members = referenceSet.AskAllDirectMembers();

        ValidateReferenceSetMembers(part, members);

        return members;
    }

    private static string? CanonicalReferenceSetName(
        Part part,
        string? name)
    {
        ArgumentNullException.ThrowIfNull(part);

        if (string.IsNullOrEmpty(name))
            return null;

        if (IsEntirePart(name))
            return EntirePartReferenceSet;

        if (IsEmpty(name))
            return EmptyReferenceSet;

        return FindReferenceSet(part, name).Name;
    }

    private static bool IsEntirePart(string? name) =>
        string.IsNullOrEmpty(name) ||
        name.Equals(
            EntirePartReferenceSet,
            StringComparison.OrdinalIgnoreCase);

    private static void ApplyDisplayReferenceSet(Part part, string? name)
    {
        var members = SelectedReferenceSetMembers(part, name);
        if (members is null) return;
        var selected = members.Select(item => item.Tag).ToHashSet();
        var displayable = part.Bodies.ToArray().Cast<DisplayableObject>()
            .Concat(part.Curves.ToArray()).Concat(part.Points.ToArray())
            .Concat(part.ComponentAssembly.RootComponent?.GetChildren() ?? []);
        foreach (var item in displayable)
            if (!selected.Contains(item.Tag)) item.Blank();
    }

    private static bool IsEmpty(string? name) =>
        name?.Equals(
            EmptyReferenceSet,
            StringComparison.OrdinalIgnoreCase) == true;

    private static ReferenceSet FindReferenceSet(
        Part part,
        string name)
    {
        return part.GetAllReferenceSets()
            .SingleOrDefault(item =>
                item.Name.Equals(
                    name,
                    StringComparison.OrdinalIgnoreCase))
            ?? throw new NotSupportedException(
                $"Requested NX reference set '{name}' does not exist.");
    }

    private static void ValidateReferenceSetMembers(
        Part part,
        NXObject[] members)
    {
        var root = part.ComponentAssembly.RootComponent;

        if (root is null)
            return;

        foreach (var component in members.OfType<Component>())
        {
            if (component.Parent?.Tag != root.Tag)
            {
                throw new NotSupportedException(
                    "Reference sets containing non-root component " +
                    "occurrences are unqualified.");
            }
        }
    }
}
#endif
