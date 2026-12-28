using Modelryx.NX.Core;

namespace Modelryx.NX.Automation;

/// <summary>Bounded reverse discovery in the selected model's immediate folder.</summary>
public sealed class NxRelatedDrawingAnalyzer(INxDependencyAnalyzer analyzer) : INxDependencyAnalyzer
{
    public async Task<NxDependencyAnalysis> AnalyzeAsync(string rootPath, IReadOnlyList<string> declaredDependencies,
        CancellationToken cancellationToken = default)
    {
        var root = await analyzer.AnalyzeAsync(rootPath, declaredDependencies, cancellationToken);
        if (root.DocumentType == "DRAWING") return root;
        var models = root.Files.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var references = NativeReferences(root).ToList();
        var warnings = root.Warnings.ToList();
        var complete = root.DiscoveryComplete;
        var types = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (root.DocumentType is { } rootType) types[root.RootPath] = rootType;
        var candidates = Directory.EnumerateFiles(Path.GetDirectoryName(Path.GetFullPath(rootPath))!, "*", SearchOption.TopDirectoryOnly)
            .Where(path => Path.GetExtension(path).Equals(".prt", StringComparison.OrdinalIgnoreCase) && !models.Contains(path))
            .Order(StringComparer.OrdinalIgnoreCase).Take(501).ToArray();
        if (candidates.Length > 500) throw new InvalidDataException("Related drawing discovery exceeds the 500-file folder limit.");
        foreach (var candidate in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Do not follow filesystem links outside the explicitly selected folder.
            WorkspacePathGuard.RejectLinks(Path.GetDirectoryName(root.RootPath)!, candidate);
            NxDependencyAnalysis drawing;
            try { drawing = await analyzer.AnalyzeAsync(candidate, [], cancellationToken); }
            catch (OperationCanceledException) { throw; }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                warnings.Add($"Optional sibling drawing inspection failed for '{Path.GetFileName(candidate)}': {error.Message}");
                continue;
            }
            if (drawing.DocumentType != "DRAWING" || !drawing.Files.Any(models.Contains)) continue;
            references.AddRange(NativeReferences(drawing));
            types[drawing.RootPath] = "DRAWING";
            warnings.AddRange(drawing.Warnings);
            complete &= drawing.DiscoveryComplete;
        }
        return NxDependencyAnalysisBuilder.FromNativeReferences(root.RootPath, references, warnings, complete)
            with { DocumentType = root.DocumentType, DocumentTypes = types };
    }

    private static IEnumerable<NxNativeReference> NativeReferences(NxDependencyAnalysis analysis)
    {
        var paths = NxPackageLayout.Create(analysis.RootPath, analysis.Files).LogicalPaths
            .ToDictionary(pair => pair.Value, pair => pair.Key, StringComparer.OrdinalIgnoreCase);
        foreach (var edge in analysis.References)
            yield return new NxNativeReference(paths[edge.ParentLogicalPath], paths[edge.ChildLogicalPath],
                paths[edge.ChildLogicalPath], edge.InstanceName);
        foreach (var missing in analysis.MissingReferences)
            yield return new NxNativeReference(paths[missing.ReferencedBy], null, missing.Reference);
    }
}
