namespace Modelryx.NX.Core;

public sealed record NxOccurrenceEvidence(NxOccurrence Occurrence, int SiblingOrder);

public static class NxAssemblyGraph
{
    public static IReadOnlyList<NxOccurrence> Build(IEnumerable<NxOccurrenceEvidence> evidence)
    {
        var entries = evidence.Select((item, index) => item is null
            ? throw new InvalidDataException("NX occurrence evidence cannot be null.")
            : new Entry(item.Occurrence, item.SiblingOrder, index)).ToArray();
        if (entries.Any(item => item.Order < 0))
            throw new InvalidDataException("NX occurrence sibling order cannot be negative.");
        Validate(entries.Select(item => item.Occurrence).ToArray());

        var roots = Ordered(entries.Where(item => item.Occurrence.ParentId is null));
        var children = entries.Where(item => item.Occurrence.ParentId is not null)
            .GroupBy(item => item.Occurrence.ParentId!, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, Ordered, StringComparer.Ordinal);
        var result = new List<NxOccurrence>(entries.Length);
        var pending = new Stack<Entry>(roots.AsEnumerable().Reverse());
        while (pending.TryPop(out var current))
        {
            result.Add(current.Occurrence with { SiblingOrder = current.Order });
            if (children.TryGetValue(current.Occurrence.Id, out var descendants))
                for (var index = descendants.Length - 1; index >= 0; index--) pending.Push(descendants[index]);
        }
        if (result.Count != entries.Length)
            throw new InvalidDataException("NX occurrence hierarchy cannot be traversed from its roots.");
        return result;
    }

    public static void Validate(IReadOnlyList<NxOccurrence> occurrences)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var occurrence in occurrences)
        {
            if (occurrence is null) throw new InvalidDataException("NX occurrence cannot be null.");
            if (string.IsNullOrWhiteSpace(occurrence.Id))
                throw new InvalidDataException("NX occurrence id is required.");
            if (!ids.Add(occurrence.Id)) throw new InvalidDataException($"Duplicate occurrence id: {occurrence.Id}.");
            if (string.IsNullOrWhiteSpace(occurrence.Name))
                throw new InvalidDataException($"Occurrence {occurrence.Id} must retain an instance name.");
            if (occurrence.Transform is null || occurrence.Transform.Count != 16 || occurrence.Transform.Any(value => !double.IsFinite(value)))
                throw new InvalidDataException($"Occurrence {occurrence.Id} must contain a 16-value finite transform.");
            if (occurrence.Transform[12] != 0 || occurrence.Transform[13] != 0 || occurrence.Transform[14] != 0 || occurrence.Transform[15] != 1)
                throw new InvalidDataException($"Occurrence {occurrence.Id} must contain an affine transform.");
            if (string.IsNullOrWhiteSpace(occurrence.PrototypeId))
                throw new InvalidDataException($"Occurrence {occurrence.Id} must retain a prototype id.");
            if (string.IsNullOrWhiteSpace(occurrence.LoadState))
                throw new InvalidDataException($"Occurrence {occurrence.Id} must retain a load state.");
            if (occurrence.LoadState is not ("loaded" or "resolved" or "missing" or "unresolved"))
                throw new InvalidDataException($"Occurrence {occurrence.Id} has an unsupported load state.");
            if (occurrence.LoadDiagnostic is not null && string.IsNullOrWhiteSpace(occurrence.LoadDiagnostic))
                throw new InvalidDataException($"Occurrence {occurrence.Id} load diagnostic cannot be blank.");
            if (occurrence.SiblingOrder is < 0)
                throw new InvalidDataException($"Occurrence {occurrence.Id} sibling order cannot be negative.");
            if (occurrence.Color is { } color && (color.Count is not (3 or 4) || color.Any(value => !double.IsFinite(value) || value < 0 || value > 1)))
                throw new InvalidDataException($"Occurrence {occurrence.Id} color must contain normalized finite RGB or RGBA values.");
            if (occurrence.Bom is { } bom && (bom.QuantityType is not ("None" or "Integer" or "Real" or "AsRequired") ||
                bom.Quantity is { } quantity && (!double.IsFinite(quantity) || quantity < 0 ||
                    bom.QuantityType == "Integer" && (quantity != Math.Truncate(quantity) || quantity > int.MaxValue))))
                throw new InvalidDataException($"Occurrence {occurrence.Id} native BOM quantity is invalid.");
            if (occurrence.RepresentationMode is { } mode && mode is not ("Exact" or "Lightweight" or "Partial" or "None"))
                throw new InvalidDataException($"Occurrence {occurrence.Id} has an unsupported NX representation mode.");
            if (occurrence.DocumentKind is { } kind && kind is not ("part" or "subassembly"))
                throw new InvalidDataException($"Occurrence {occurrence.Id} has an unsupported document kind.");
            if (occurrence.PositionStatus is { } position && position is not ("Unknown" or "Unloaded" or "FullyConstrained" or "PartialConstrained" or "Unconstrained" or "InconsistentConstrained" or "DeferredConstraints" or "Suppressed" or "Ignored" or "Fixed"))
                throw new InvalidDataException($"Occurrence {occurrence.Id} has an unsupported NX position status.");
            if (occurrence.ParentId is not null && occurrence.ParentId.Equals(occurrence.Id, StringComparison.Ordinal))
                throw new InvalidDataException($"Occurrence {occurrence.Id} cannot be its own parent.");
            if (occurrence.PrototypePath is not null && !IsSafeRelativePath(occurrence.PrototypePath))
                throw new InvalidDataException($"Occurrence {occurrence.Id} prototype path must be package-relative.");
        }

        foreach (var occurrence in occurrences)
            if (occurrence.ParentId is not null && !ids.Contains(occurrence.ParentId))
                throw new InvalidDataException($"Occurrence {occurrence.Id} references missing parent {occurrence.ParentId}.");
        RejectCycles(occurrences);
    }

    private static Entry[] Ordered(IEnumerable<Entry> entries) => entries
        .OrderBy(item => item.Order).ThenBy(item => item.InputIndex).ToArray();

    private static void RejectCycles(IReadOnlyList<NxOccurrence> occurrences)
    {
        var byId = occurrences.ToDictionary(item => item.Id, StringComparer.Ordinal);
        var completed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var start in occurrences)
        {
            var visited = new HashSet<string>(StringComparer.Ordinal);
            NxOccurrence? current = start;
            while (current is not null && !completed.Contains(current.Id))
            {
                if (!visited.Add(current.Id))
                    throw new InvalidDataException($"Occurrence hierarchy contains a cycle involving {current.Id}.");
                current = current.ParentId is { } parent ? byId[parent] : null;
            }
            completed.UnionWith(visited);
        }
    }

    private static bool IsSafeRelativePath(string value)
    {
        try { NxRelativePath.Normalize(value); return true; }
        catch (InvalidDataException) { return false; }
    }

    private sealed record Entry(NxOccurrence Occurrence, int Order, int InputIndex);
}

