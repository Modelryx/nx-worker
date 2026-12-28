using Modelryx.NX.Automation;

internal static class RelatedDrawingChecks
{
    public static async Task RunAsync()
    {
        var directory = Path.Combine(Path.GetTempPath(), "nx-related-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var root = Path.Combine(directory, "root.prt");
            var child = Path.Combine(directory, "child.prt");
            var drawing = Path.Combine(directory, "drawing.prt");
            var unrelated = Path.Combine(directory, "unrelated.prt");
            var broken = Path.Combine(directory, "broken.prt");
            foreach (var path in new[] { root, child, drawing, unrelated, broken }) await File.WriteAllTextAsync(path, "fixture");
            var analyzer = new Analyzer(path =>
            {
                if (path == broken) throw new IOException("unrelated unreadable source");
                var references = path == root ? new[] { new NxNativeReference(root, child, child, "child") }
                    : path == drawing ? [new NxNativeReference(drawing, root, root, "drawing-view:front")]
                    : Array.Empty<NxNativeReference>();
                return NxDependencyAnalysisBuilder.FromNativeReferences(path, references) with
                    { DocumentType = path == drawing || path == unrelated ? "DRAWING" : "ASSEMBLY" };
            });
            var discovery = new NxRelatedDrawingAnalyzer(analyzer);
            var result = await discovery.AnalyzeAsync(root, []);
            if (!result.Files.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals([root, child, drawing]) ||
                result.References.Count != 2 || !result.DiscoveryComplete || result.Warnings.Count != 1)
                throw new Exception("Related discovery must include only drawings referencing the selected model graph and retain optional failures.");
            var package = NxPreprocessingService.CreatePackage(root, Path.Combine(directory, "package.zip"), result, 500, 1_000_000);
            if (package.Manifest.Files.Count != 3 || package.Manifest.References.Count != 2 ||
                package.Manifest.Files.Single(file => file.LogicalPath == "drawing.prt").DocumentType != "DRAWING")
                throw new Exception("Reverse drawing edges and bytes must survive package construction.");
            var drawingRoot = await discovery.AnalyzeAsync(drawing, []);
            if (drawingRoot.DocumentType != "DRAWING" || drawingRoot.Files.Count != 2)
                throw new Exception("A drawing root must use forward discovery without scanning siblings.");
            using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
            try
            {
                await discovery.AnalyzeAsync(root, [], cancelled.Token);
                throw new Exception("Related discovery swallowed cancellation.");
            }
            catch (OperationCanceledException) { }
        }
        finally { Directory.Delete(directory, true); }
    }

    private sealed class Analyzer(Func<string, NxDependencyAnalysis> analyze) : INxDependencyAnalyzer
    {
        public Task<NxDependencyAnalysis> AnalyzeAsync(string rootPath, IReadOnlyList<string> dependencies, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            return Task.FromResult(analyze(Path.GetFullPath(rootPath)));
        }
    }
}
