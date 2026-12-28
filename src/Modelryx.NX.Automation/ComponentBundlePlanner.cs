using System.Text.Json.Serialization;
using Modelryx.NX.Core;

namespace Modelryx.NX.Automation;

public sealed record NxComponentGeometry(
    string File, string OccurrenceId, string PartId, string NodeType, string? ParentId,
    IReadOnlyList<double> Transform, string TransformUnits,
    [property: JsonIgnore] string PrototypePath,
    [property: JsonIgnore] string? ReferenceSet,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<double>? Color = null);

public static class NxComponentBundlePlanner
{
    public static IReadOnlyList<NxComponentGeometry> Build(NxSnapshot snapshot)
    {
        if (snapshot.DocumentType != "assembly")
            throw new InvalidDataException("Component geometry bundles require an assembly snapshot.");
        var ordered = NxAssemblyGraph.Build(snapshot.Occurrences.Select((item, index) =>
            new NxOccurrenceEvidence(item, item.SiblingOrder ?? index)));
        var parents = ordered.Where(item => item.ParentId is not null).Select(item => item.ParentId!).ToHashSet(StringComparer.Ordinal);
        var world = new Dictionary<string, IReadOnlyList<double>>(StringComparer.Ordinal);
        var visible = new Dictionary<string, bool>(StringComparer.Ordinal);
        var prototypes = new Dictionary<string, (string Path, string? Number, string? Revision)>(StringComparer.Ordinal);
        var variants = new Dictionary<(string PrototypeId, string? ReferenceSet), string>();
        var result = new List<NxComponentGeometry>();
        if (snapshot.HasOwnGeometry)
        {
            var rootId = PreviewManifestBuilder.Build(snapshot)["rootOccurrenceId"]!.GetValue<string>();
            var path = NxRelativePath.Normalize(snapshot.WorkPart ?? throw new InvalidDataException(
                "Assembly-owned geometry requires the root's package-relative native source path.")).Replace('\\', '/');
            result.Add(new NxComponentGeometry("geometry/root.step", rootId, rootId, "assembly", null,
                [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1], "millimeter", path, snapshot.ActiveReferenceSet));
        }
        foreach (var item in ordered)
        {
            world[item.Id] = item.ParentId is null ? item.Transform : NxTransformConverter.Compose(world[item.ParentId], item.Transform);
            visible[item.Id] = item.Visible && item.IncludedInReferenceSet && !item.Suppressed && (item.ParentId is null || visible[item.ParentId]);
            if (!visible[item.Id]) continue;
            if (item.LoadState is not ("loaded" or "resolved") || item.PrototypePath is null)
                throw new InvalidDataException($"Visible NX occurrence '{item.Id}' has an unresolved prototype.");
            var assembly = parents.Contains(item.Id) || item.DocumentKind == "subassembly";
            if (assembly && !item.HasOwnGeometry) continue;
            var path = NxRelativePath.Normalize(item.PrototypePath).Replace('\\', '/');
            if (!prototypes.TryGetValue(item.PrototypeId, out var prototype))
            {
                prototype = (path, item.PartNumber, item.Revision);
                prototypes.Add(item.PrototypeId, prototype);
            }
            else if (!prototype.Path.Equals(path, StringComparison.OrdinalIgnoreCase) ||
                     prototype.Number != item.PartNumber || prototype.Revision != item.Revision)
                throw new InvalidDataException("NX prototype identity has conflicting source or revision evidence.");
            var key = (item.PrototypeId, item.ReferenceSet);
            if (!variants.TryGetValue(key, out var file))
            {
                file = $"geometry/component-{variants.Count + 1:D4}.step";
                variants.Add(key, file);
            }
            result.Add(new NxComponentGeometry(file, item.Id, item.PrototypeId, assembly ? "assembly" : "part", item.ParentId,
                world[item.Id], "millimeter", path, item.ReferenceSet, item.Color));
        }
        if (result.Count == 0) throw new InvalidDataException("NX assembly has no visible, resolved geometry to export.");
        return result;
    }
}

