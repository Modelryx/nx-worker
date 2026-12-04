using System.Text.Json;

namespace Modelryx.NX.Core;

public static class ReferenceGeometryGlbWriter
{
    /// <summary>Coordinates are millimeters. Curves are explicit sampled paths; unrelated points are never joined.</summary>
    public static void Write(string path, IReadOnlyList<IReadOnlyList<Point3>> curves, IReadOnlyList<Point3> points)
    {
        var paths = curves.Where(curve => curve.Count >= 2).Select(curve => (Points: curve, Mode: 3)).ToList();
        if (points.Count > 0) paths.Add((points, 0));
        if (paths.Count == 0 || paths.Count > 10000 || paths.Sum(item => (long)item.Points.Count) > 2000000)
            throw new InvalidDataException("Reference geometry is empty or exceeds preview limits.");
        using var binary = new MemoryStream();
        using var values = new BinaryWriter(binary);
        var views = new List<object>(); var accessors = new List<object>(); var primitives = new List<object>();
        foreach (var item in paths)
        {
            var vertices = item.Points.Select(point => new[] { point.XMm / 1000, point.YMm / 1000, point.ZMm / 1000 }).ToArray();
            if (vertices.SelectMany(vertex => vertex).Any(value => !double.IsFinite(value) || Math.Abs(value) > float.MaxValue))
                throw new InvalidDataException("Reference geometry coordinates must be finite.");
            var offset = (int)binary.Position;
            foreach (var vertex in vertices) foreach (var coordinate in vertex) values.Write((float)coordinate);
            var index = views.Count;
            views.Add(new { buffer = 0, byteOffset = offset, byteLength = vertices.Length * 12, target = 34962 });
            accessors.Add(new { bufferView = index, componentType = 5126, count = vertices.Length, type = "VEC3",
                min = Enumerable.Range(0, 3).Select(axis => vertices.Min(vertex => (float)vertex[axis])).ToArray(),
                max = Enumerable.Range(0, 3).Select(axis => vertices.Max(vertex => (float)vertex[axis])).ToArray() });
            primitives.Add(new { attributes = new { POSITION = index }, mode = item.Mode, material = 0 });
        }
        var document = new { asset = new { version = "2.0", generator = "Modelryx NX reference geometry" }, scene = 0,
            scenes = new[] { new { nodes = new[] { 0 } } }, nodes = new[] { new { mesh = 0, name = "NX reference geometry" } },
            meshes = new[] { new { primitives } }, accessors, bufferViews = views,
            materials = new[] { new { pbrMetallicRoughness = new { baseColorFactor = new[] { .2, .6, .9, 1 }, metallicFactor = 0, roughnessFactor = 1 } } },
            buffers = new[] { new { byteLength = binary.Length } } };
        var json = JsonSerializer.SerializeToUtf8Bytes(document);
        var paddedJson = (json.Length + 3) / 4 * 4;
        using var output = new BinaryWriter(File.Create(path));
        output.Write(0x46546C67u); output.Write(2u); output.Write((uint)(12 + 8 + paddedJson + 8 + binary.Length));
        output.Write((uint)paddedJson); output.Write(0x4E4F534Au); output.Write(json);
        for (var index = json.Length; index < paddedJson; index++) output.Write((byte)' ');
        output.Write((uint)binary.Length); output.Write(0x004E4942u); output.Write(binary.ToArray());
    }
}
