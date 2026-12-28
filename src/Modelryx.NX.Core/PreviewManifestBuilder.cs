using System.Text.Json.Nodes;

namespace Modelryx.NX.Core;

public static class PreviewManifestBuilder
{
    public static JsonObject Build(NxSnapshot snapshot)
    {
        if (string.IsNullOrWhiteSpace(snapshot.DisplayName))
            throw new InvalidDataException("NX preview root display name is required.");
        NxAssemblyGraph.Validate(snapshot.Occurrences);
        var ids = snapshot.Occurrences.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
        var rootId = "nx-root";
        while (ids.Contains(rootId)) rootId += "-root";
        var byId = snapshot.Occurrences.ToDictionary(item => item.Id, StringComparer.Ordinal);
        var parents = snapshot.Occurrences.Where(item => item.ParentId is not null)
            .Select(item => item.ParentId!).ToHashSet(StringComparer.Ordinal);
        var visibility = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var occurrence in snapshot.Occurrences)
        {
            var path = new Stack<NxOccurrence>();
            var current = occurrence;
            while (!visibility.ContainsKey(current.Id))
            {
                path.Push(current);
                if (current.ParentId is null) break;
                current = byId[current.ParentId];
            }
            var inherited = visibility.GetValueOrDefault(current.Id, true);
            while (path.TryPop(out var item))
            {
                inherited = inherited && item.Visible && item.IncludedInReferenceSet && !item.Suppressed;
                visibility[item.Id] = inherited;
            }
        }
        return new JsonObject
        {
        ["schemaVersion"] = 1,
        ["rootOccurrenceId"] = rootId,
        ["items"] = new JsonArray(new[]
        {
            new JsonObject
            {
                ["occurrenceId"] = rootId,
                ["partId"] = rootId,
                ["name"] = snapshot.DisplayName,
                ["parentOccurrenceId"] = null,
                ["nodeType"] = snapshot.DocumentType == "assembly" ? "assembly" : "part",
                ["source"] = "siemens_nx"
            },
        }.Concat(snapshot.Occurrences.Select(item => new JsonObject
        {
            ["occurrenceId"] = item.Id,
            // Viewer-local prototype key, never a managed modelryx Item or revision ID.
            ["partId"] = item.PrototypeId,
            ["name"] = item.Name,
            ["parentOccurrenceId"] = item.ParentId ?? rootId,
            // Unloaded occurrences remain navigation items; the viewer filters reference nodes.
            ["nodeType"] = item.DocumentKind == "subassembly" || parents.Contains(item.Id) ? "assembly" : "part",
            ["source"] = "siemens_nx",
            ["properties"] = new JsonObject
            {
                ["load_state"] = item.LoadState,
                ["load_diagnostic"] = item.LoadDiagnostic,
                ["prototype_path"] = item.PrototypePath,
                ["reference_set"] = item.ReferenceSet,
                ["arrangement"] = item.Arrangement
            },
            ["display"] = new JsonObject { ["visible"] = visibility[item.Id] }
        })).ToArray())
        };
    }
}


