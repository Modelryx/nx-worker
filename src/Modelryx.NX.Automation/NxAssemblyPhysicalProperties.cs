using Modelryx.NX.Core;

namespace Modelryx.NX.Automation;

public static class NxAssemblyPhysicalProperties
{
    public static NxSnapshot PopulateComponentTotals(NxSnapshot snapshot)
    {
        var items = snapshot.Occurrences.ToArray();
        for (var index = items.Length - 1; index >= 0; index--)
        {
            var item = items[index];
            if (item.DocumentKind != "subassembly") continue;
            var descendants = new HashSet<string>(StringComparer.Ordinal) { item.Id };
            var children = new List<NxOccurrence>();
            foreach (var child in NxAssemblyGraph.Build(snapshot.Occurrences.Select((value, order) =>
                         new NxOccurrenceEvidence(value, value.SiblingOrder ?? order))))
                if (child.ParentId is not null && descendants.Contains(child.ParentId))
                {
                    descendants.Add(child.Id);
                    children.Add(child.ParentId == item.Id ? child with { ParentId = null } : child);
                }
            var own = item.HasOwnGeometry ? item.OwnPhysical ?? item.Physical : null;
            items[index] = item with { OwnPhysical = own, Physical = Aggregate(snapshot with
                { Occurrences = children, HasOwnGeometry = item.HasOwnGeometry }, own) };
        }
        return snapshot with { Occurrences = items };
    }

    public static NxPhysical? Aggregate(NxSnapshot snapshot, NxPhysical? rootPhysical)
    {
        var measurements = new List<NxPhysical>();
        if (snapshot.HasOwnGeometry)
        {
            if (rootPhysical is null) return null;
            measurements.Add(rootPhysical);
        }
        var world = new Dictionary<string, IReadOnlyList<double>>(StringComparer.Ordinal);
        var excluded = new HashSet<string>(StringComparer.Ordinal);
        var ordered = NxAssemblyGraph.Build(snapshot.Occurrences.Select((item, index) =>
            new NxOccurrenceEvidence(item, item.SiblingOrder ?? index)));
        foreach (var item in ordered)
        {
            if (item.Suppressed || !item.IncludedInReferenceSet || item.ReferenceOnly == true || item.Bom?.NonGeometric == true ||
                string.Equals(item.Bom?.Structure, "REFERENCE", StringComparison.OrdinalIgnoreCase) ||
                item.ParentId is not null && excluded.Contains(item.ParentId))
            { excluded.Add(item.Id); continue; }
            // NX's active prototype is the geometry being measured. Optional policy attributes
            // are not native load evidence and must not be prerequisites for measuring it.
            if (item.LoadState is not ("loaded" or "resolved")) return null;
            var matrix = item.ParentId is null ? item.Transform : NxTransformConverter.Compose(world[item.ParentId], item.Transform);
            for (var row = 0; row < 3; row++)
                for (var other = row; other < 3; other++)
                {
                    var dot = Enumerable.Range(0, 3).Sum(column => matrix[row * 4 + column] * matrix[other * 4 + column]);
                    if (Math.Abs(dot - (row == other ? 1 : 0)) > 1e-6) return null;
                }
            world[item.Id] = matrix;
            if (!item.HasOwnGeometry) continue;
            if ((item.OwnPhysical ?? item.Physical) is not { Bounds: { } bounds } physical) return null;
            var points = Enumerable.Range(0, 8).Select(index => Transform(new Point3(
                (index & 1) == 0 ? bounds.Min.XMm : bounds.Max.XMm,
                (index & 2) == 0 ? bounds.Min.YMm : bounds.Max.YMm,
                (index & 4) == 0 ? bounds.Min.ZMm : bounds.Max.ZMm), matrix)).ToArray();
            measurements.Add(physical with
            {
                Bounds = new Bounds3(new Point3(points.Min(p => p.XMm), points.Min(p => p.YMm), points.Min(p => p.ZMm)),
                    new Point3(points.Max(p => p.XMm), points.Max(p => p.YMm), points.Max(p => p.ZMm))),
                CenterOfMass = physical.CenterOfMass is { } center ? Transform(center, matrix) : null
            });
        }
        if (measurements.Count == 0 || measurements.Any(item => item.Bounds is null)) return null;
        var aggregate = NxPhysicalNormalizer.Aggregate(measurements, measurements.Count,
            NxLengthConverter.Enclose(measurements.Select(item => item.Bounds!).ToArray()));
        var material = NxMaterialResolver.Resolve(measurements.Select(item => item.Material).ToArray(), measurements.Count);
        return aggregate with { Material = material.Material };
    }

    private static Point3 Transform(Point3 point, IReadOnlyList<double> matrix) => new(
        matrix[0] * point.XMm + matrix[1] * point.YMm + matrix[2] * point.ZMm + matrix[3],
        matrix[4] * point.XMm + matrix[5] * point.YMm + matrix[6] * point.ZMm + matrix[7],
        matrix[8] * point.XMm + matrix[9] * point.YMm + matrix[10] * point.ZMm + matrix[11]);
}
