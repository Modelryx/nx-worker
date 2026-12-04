#if MODELRYX_NXOPEN
using NXOpen;
using NXOpen.UF;
using Modelryx.NX.Core;
using Modelryx.NX.Automation;

namespace Modelryx.NX.Adapter;

internal sealed partial class NxOpenSimplePartBackend
{
    private static void ExportReferenceGeometry(Part part, string path, string? referenceSet, CancellationToken token)
    {
        var selected = SelectedReferenceSetMembers(part, referenceSet);
        var geometry = selected ?? part.Curves.ToArray().Cast<NXObject>().Concat(part.Points.ToArray())
            .Concat(part.Sketches.ToArray()).ToArray();
        geometry = geometry.SelectMany(item => item is Sketch sketch ? sketch.GetAllGeometry() : new[] { item })
            .DistinctBy(item => item.Tag).ToArray();
        if (geometry.Length > 10000) throw new InvalidDataException("Reference preview exceeds the native object limit.");
        var units = part.PartUnits == BasePart.Units.Inches ? "inch" : "millimeter";
        var curves = new List<IReadOnlyList<Point3>>(); var points = new List<Point3>();
        var uf = UFSession.GetUFSession();
        foreach (var item in geometry)
        {
            token.ThrowIfCancellationRequested();
            if (item is DisplayableObject display && display.IsBlanked) continue;
            if (item is Point point)
                points.Add(NxLengthConverter.PointToMillimeters(point.Coordinates.X, point.Coordinates.Y, point.Coordinates.Z, units));
            if (item is not Curve curve) continue;
            var limits = new double[2]; uf.Curve.AskParameterization(curve.Tag, limits, out _);
            var samples = curve is Line ? 2 : 129;
            var pathPoints = new List<Point3>();
            for (var index = 0; index < samples; index++)
            {
                var coordinates = new double[3];
                uf.Curve.EvaluateCurve(curve.Tag, limits[0] + (limits[1] - limits[0]) * index / (samples - 1), 0, coordinates);
                pathPoints.Add(NxLengthConverter.PointToMillimeters(coordinates[0], coordinates[1], coordinates[2], units));
            }
            curves.Add(pathPoints);
        }
        ReferenceGeometryGlbWriter.Write(path, curves, points);
    }
}
#endif
