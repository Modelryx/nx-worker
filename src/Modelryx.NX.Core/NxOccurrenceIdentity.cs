namespace Modelryx.NX.Core;

public static class NxOccurrenceIdentity
{
    // Instance names distinguish placements sharing a prototype/journal identifier. Never use
    // traversal order: inserting a sibling must not rename the remaining occurrence tree.
    public static string Create(string? parentId, string? instanceName, string? journalIdentifier)
    {
        var instance = string.IsNullOrWhiteSpace(instanceName) ? journalIdentifier : instanceName;
        if (string.IsNullOrWhiteSpace(instance))
            throw new InvalidDataException("NX occurrence has no stable instance identity.");
        return (parentId ?? "nx-root") + "/" + Uri.EscapeDataString(instance);
    }
}
