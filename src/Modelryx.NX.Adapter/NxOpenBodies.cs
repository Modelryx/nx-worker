#if MODELRYX_NXOPEN
using NXOpen;
using NXOpen.UF;
using Modelryx.NX.Automation;
using Modelryx.NX.Core;

namespace Modelryx.NX.Adapter;

internal sealed partial class NxOpenSimplePartBackend
{
    private static BodyEvidence ExtractPrototypeBodies(Part part, string units, ICollection<string> warnings, Body[]? bodies)
    {
        var session = Session.GetSession();
        var previousDisplay = session.Parts.BaseDisplay;
        var previousWork = session.Parts.BaseWork;
        try
        {
            if (previousDisplay?.Tag != part.Tag)
            {
                session.Parts.SetDisplay(part, false, false, out var status);
                status?.Dispose();
            }
            return ExtractBodies(part, units, warnings, bodies);
        }
        finally
        {
            if (previousDisplay is not null && session.Parts.BaseDisplay?.Tag != previousDisplay.Tag)
            {
                session.Parts.SetDisplay(previousDisplay, false, false, out var status);
                status?.Dispose();
            }
            if (previousWork is Part work && session.Parts.BaseWork?.Tag != work.Tag)
                session.Parts.SetWork(work);
        }
    }

    private static BodyEvidence ExtractBodies(Part part, string sourceUnits, ICollection<string> warnings,
        Body[]? selectedBodies = null)
    {
        var uf = UFSession.GetUFSession();
        var nativeBodies = selectedBodies ?? part.Bodies.ToArray();
        var bodies = new List<NxBody>();
        var bodyBounds = new List<Bounds3>();
        var faces = new HashSet<Tag>();
        var edges = new Dictionary<Tag, Edge>();
        var measuredBodies = new List<NxPhysical>();
        var materialAssignments = new List<string?>();
        var solidCount = 0;
        foreach (var body in nativeBodies)
        {
            if (body.IsSolidBody) solidCount++;
            foreach (var face in body.GetFaces()) faces.Add(face.Tag);
            foreach (var edge in body.GetEdges()) edges[edge.Tag] = edge;

            var bounds = ExtractExactBounds(uf, body, sourceUnits);
            bodyBounds.Add(bounds);
            var layerVisible = part.Layers.GetState(body.Layer) != NXOpen.Layer.State.Hidden;
            var material = NxEvidenceCapture.Optional<string?>(
                $"material for body '{body.JournalIdentifier}'",
                () => ExtractMaterial(part, body, warnings), null, warnings);
            materialAssignments.Add(material);
            NxPhysical? measured = null;
            if (body.IsSolidBody)
            {
                measured = NxEvidenceCapture.Optional<NxPhysical?>(
                    $"mass properties for body '{body.JournalIdentifier}'",
                    () => MeasureBody(part, body, bounds) with { Material = material }, null, warnings);
                if (measured is not null) measuredBodies.Add(measured);
            }
            bodies.Add(new NxBody(body.JournalIdentifier, body.Name,
                body.IsSolidBody ? "solid" : "sheet", !body.IsBlanked, layerVisible,
                measured ?? new NxPhysical(null, null, null, null, material, bounds)));
        }

        var vertices = new HashSet<(double X, double Y, double Z)>();
        foreach (var edge in edges.Values)
        {
            edge.GetVertices(out var first, out var second);
            vertices.Add((first.X, first.Y, first.Z));
            vertices.Add((second.X, second.Y, second.Z));
        }
        var topology = new NxTopology(solidCount, nativeBodies.Length - solidCount,
            faces.Count, edges.Count, vertices.Count);
        var aggregateBounds = bodyBounds.Count == 0 ? null : NxLengthConverter.Enclose(bodyBounds);
        var materialResolution = NxMaterialResolver.Resolve(materialAssignments, nativeBodies.Length);
        if (materialResolution.Conflict)
            warnings.Add("Part-level material was omitted because bodies have conflicting explicit NX material assignments.");
        else if (materialAssignments.Any(value => value is not null) && !materialResolution.Complete)
            warnings.Add("Part-level material was omitted because not every body has the same explicit NX material assignment.");
        var physical = bodyBounds.Count == 0 ? null
            : NxPhysicalNormalizer.Aggregate(measuredBodies, solidCount, aggregateBounds);
        if (physical is not null) physical = physical with { Material = materialResolution.Material };
        return new BodyEvidence(bodies, topology, physical);
    }

    private static Bounds3 ExtractExactBounds(UFSession uf, Body body, string sourceUnits)
    {
        // NULL_TAG would align to the user's WCS. Use an explicit absolute CSYS instead.
        // These temporary native objects live only in this disposable, never-saved session.
        uf.Csys.CreateMatrix([1, 0, 0, 0, 1, 0, 0, 0, 1], out var matrix);
        uf.Csys.CreateTempCsys([0, 0, 0], matrix, out var absolute);
        var corner = new double[3];
        var directions = new double[3, 3];
        var distances = new double[3];
        uf.Modl.AskBoundingBoxExact(body.Tag, absolute, corner, directions, distances);
        var rawBounds = new[] { corner[0], corner[1], corner[2], corner[0], corner[1], corner[2] };
        for (var vertex = 0; vertex < 8; vertex++)
            for (var axis = 0; axis < 3; axis++)
            {
                var value = corner[axis];
                for (var direction = 0; direction < 3; direction++)
                    if ((vertex & (1 << direction)) != 0)
                        value += directions[direction, axis] * distances[direction];
                rawBounds[axis] = Math.Min(rawBounds[axis], value);
                rawBounds[axis + 3] = Math.Max(rawBounds[axis + 3], value);
            }
        return NxLengthConverter.BoundsToMillimeters(rawBounds, sourceUnits);
    }

    private static string? ExtractMaterial(Part part, Body body, ICollection<string> warnings)
    {
        var assignedName = NxEvidenceCapture.Optional<string?>($"physical material assignment for '{body.JournalIdentifier}'", () =>
        {
            var materials = NxNativeValues.Member(NxNativeValues.Member(part, "MaterialManager"), "PhysicalMaterials");
            if (materials is null) return null;
            var assigned = NxNativeValues.Call(materials, "AskMaterialOfObject", body);
            if (NxNativeValues.Member(assigned, "Name") is string name && !string.IsNullOrWhiteSpace(name)) return name;
            if (NxNativeValues.Call(materials, "GetUsedMaterials") is System.Collections.IEnumerable used)
                foreach (var material in used.Cast<object>())
                {
                    object?[] arguments = [null];
                    NxNativeValues.Call(material, "GetUsage", arguments);
                    if (arguments[0] is System.Collections.IEnumerable usage &&
                        usage.Cast<object>().OfType<Body>().Any(candidate => candidate.Tag == body.Tag))
                        return NxNativeValues.Member(material, "Name") as string;
                }
            return null;
        }, null, warnings);
        if (!string.IsNullOrWhiteSpace(assignedName)) return assignedName.Trim();
        return NxPropertyResolver.Text(ExtractAttributes(body), "Material", "PhysicalMaterial", "NX_MATERIAL")
            ?? NxPropertyResolver.Text(ExtractAttributes(part), "Material", "PhysicalMaterial", "NX_MATERIAL");
    }

    private static NxPhysical MeasureBody(Part part, Body body, Bounds3 bounds)
    {
        var units = new[]
        {
            part.UnitCollection.FindObject("SquareMilliMeter"),
            part.UnitCollection.FindObject("CubicMilliMeter"),
            part.UnitCollection.FindObject("Kilogram"),
            part.UnitCollection.FindObject("MilliMeter"),
            part.UnitCollection.FindObject("Newton")
        };
        using var measurement = part.MeasureManager.NewMassProperties(units, 0.99, new IBody[] { body });
        // NX still defaults the returned evidence to the part's analysis units even
        // when custom metric units were supplied to NewMassProperties.
        measurement.InformationUnit = MeasureBodies.AnalysisUnit.KilogramMillimeter;
        // NX returns the centroid relative to the current WCS even with metric result units.
        // Its origin is in part units; the measured coordinates are already millimeters.
        var centroid = measurement.Centroid;
        var wcs = part.WCS;
        var nativeOrigin = wcs.Origin;
        var origin = NxLengthConverter.PointToMillimeters(nativeOrigin.X, nativeOrigin.Y, nativeOrigin.Z,
            part.PartUnits == BasePart.Units.Inches ? "inch" : "millimeter");
        var axes = wcs.CoordinateSystem.Orientation.Element;
        var absoluteCentroid = new Point3(
            origin.XMm + centroid.X * axes.Xx + centroid.Y * axes.Yx + centroid.Z * axes.Zx,
            origin.YMm + centroid.X * axes.Xy + centroid.Y * axes.Yy + centroid.Z * axes.Zy,
            origin.ZMm + centroid.X * axes.Xz + centroid.Y * axes.Yz + centroid.Z * axes.Zz);
        return NxPhysicalNormalizer.FromMetric(measurement.Volume, measurement.Area, measurement.Mass,
            absoluteCentroid, bounds);
    }

    private sealed record BodyEvidence(IReadOnlyList<NxBody> Bodies, NxTopology? Topology, NxPhysical? Physical);
}
#endif
