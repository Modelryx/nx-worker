using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using Modelryx.NX.Core;
using Modelryx.NX.Automation;

internal static class ParityChecks
{
    public static void Run(NxSnapshot source)
    {
        AssemblySemanticsChecks.Run(source);
        void Assert(bool condition, string message) { if (!condition) throw new Exception("Worker parity: " + message); }
        void Invalid(Action action) { try { action(); } catch (InvalidDataException) { return; } throw new Exception("Invalid parity input accepted."); }
        var occurrence = source.Occurrences[0] with { Bom = new("Integer", 3, ItemNumber: "42", Structure: "PURCHASED"), Color = [1, 0, 0, 1] };
        var second = occurrence with { Id = "repeat", Bom = new("Real", .75, "m"), Color = [0, 0, 1, 1] };
        var snapshot = source with { Occurrences = [occurrence, second] };
        var metadata = new MetadataNormalizer().Normalize(snapshot);
        Assert(metadata["assembly"]!["components"]![0]!["quantity"]!.GetValue<int>() == 3 &&
            metadata["assembly"]!["components"]![1]!["quantity"]!.GetValue<int>() == 1,
            "native integer BOM quantities promote; real quantities remain native evidence");
        Assert(metadata["native"]!["bom_views"]![0]!["rows"]![1]!["quantity"]!.GetValue<double>() == .75,
            "native real quantities and units are preserved");
        var excluded = NxBomBuilder.Build([occurrence with { ReferenceOnly = true }, second]);
        Assert(excluded[1]!["rows"]!.AsArray().Count == 1, "reference-only components are excluded from parts-only evidence");
        var geometry = NxComponentBundlePlanner.Build(snapshot);
        Assert(geometry[0].File == geometry[1].File && geometry[0].Color![0] == 1 && geometry[1].Color![2] == 1,
            "repeated prototypes share geometry while preserving independent colors");
        Invalid(() => NxAssemblyGraph.Validate([occurrence with { Color = [double.NaN, 0, 1] }]));
        Invalid(() => NxAssemblyGraph.Validate([occurrence with { Bom = new("Integer", 1.5) }]));
        var directory = Path.Combine(Path.GetTempPath(), "nx-parity-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var glb = Path.Combine(directory, "reference.glb");
            ReferenceGeometryGlbWriter.Write(glb, [new[] { new Point3(0, 0, 0), new Point3(1000, 0, 0) }], [new Point3(0, 1000, 0)]);
            NxDerivedArtifactValidator.ValidateGlb(glb);
            var bytes = File.ReadAllBytes(glb); using var document = JsonDocument.Parse(bytes.AsMemory(20, (int)BitConverter.ToUInt32(bytes, 12)));
            Assert(document.RootElement.GetProperty("accessors")[0].GetProperty("max")[0].GetSingle() == 1,
                "reference geometry converts millimeters to GLB meters");
            Assert(document.RootElement.GetProperty("meshes")[0].GetProperty("primitives")[0].GetProperty("mode").GetInt32() == 3 &&
                document.RootElement.GetProperty("meshes")[0].GetProperty("primitives")[1].GetProperty("mode").GetInt32() == 0,
                "curves and unrelated points remain separate primitive types");
            Invalid(() => ReferenceGeometryGlbWriter.Write(glb, [], []));
            Invalid(() => ReferenceGeometryGlbWriter.Write(glb, [], [new Point3(double.PositiveInfinity, 0, 0)]));
            var zip = Path.Combine(directory, "drawings.zip");
            using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
            {
                using (var writer = new StreamWriter(archive.CreateEntry("manifest.json").Open()))
                    writer.Write("""{"drawings":[{"file":"drawing.pdf","sheetCount":2}],"failures":[],"discoveryComplete":true}""");
                using var pdf = new StreamWriter(archive.CreateEntry("drawing.pdf").Open()); pdf.Write("%PDF-1.4\nfixture\n%%EOF");
            }
            RepresentationBundleValidator.Validate(zip, "drawing-representations");
            using (var archive = ZipFile.Open(zip, ZipArchiveMode.Update))
            { using var extra = new StreamWriter(archive.CreateEntry("undeclared.pdf").Open()); extra.Write("%PDF-1.4\n%%EOF"); }
            Invalid(() => RepresentationBundleValidator.Validate(zip, "drawing-representations"));
        }
        finally { Directory.Delete(directory, true); }
    }
}
