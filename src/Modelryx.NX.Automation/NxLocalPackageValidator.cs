using Modelryx.NX.Core;

namespace Modelryx.NX.Automation;

public sealed record NxLocalPackageValidation(NxPackageManifest Manifest, string DocumentType);

/// <summary>Run with a fresh native session so source parts cannot satisfy a staged dependency.</summary>
public static class NxLocalPackageValidator
{
    public static async Task<NxLocalPackageValidation> ValidateAsync(string packagePath, string directory,
        INxDependencyAnalyzer analyzer, CancellationToken token = default)
    {
        var manifest = PackageBuilder.ReadManifest(packagePath);
        if (manifest.DependencyDiscovery != "nxopen" || !manifest.DependencyDiscoveryComplete || manifest.MissingReferences.Count != 0)
            throw new InvalidDataException("NX dependency discovery is incomplete. Resolve missing native references before local packaging.");
        var root = PackageExtractor.Reconstruct(packagePath, directory, manifest.RootLogicalPath, 501,
            2L * 1024 * 1024 * 1024, token);
        var analysis = await analyzer.AnalyzeAsync(root, [], token);
        if (!Path.GetFullPath(analysis.RootPath).Equals(Path.GetFullPath(root), StringComparison.OrdinalIgnoreCase) ||
            !analysis.DiscoveryComplete || analysis.MissingReferences.Count != 0)
            throw new InvalidDataException("The packaged NX document did not reopen with complete native dependencies.");
        if (analysis.DocumentType is not ("PART" or "ASSEMBLY"))
            throw new NotSupportedException("Local NX preprocessing currently supports modeling parts and assemblies; drawing references are not qualified.");
        var prefix = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var actual = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in analysis.Files)
        {
            var path = Path.GetFullPath(file);
            if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("NX resolved a dependency outside the isolated package. Correct the source references and retry.");
            actual.Add(Path.GetRelativePath(directory, path).Replace('\\', '/'));
        }
        var declared = manifest.Files.Select(file => file.LogicalPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!actual.SetEquals(declared))
            throw new InvalidDataException("Reopened NX dependencies differ from the declared package inventory.");
        // Native discovery creates logical paths relative to its root. Resolve that layout back to
        // staged paths before comparing edges, including repeated placement names.
        var layout = NxPackageLayout.Create(root, analysis.Files).LogicalPaths;
        var stagedByLogical = layout.ToDictionary(pair => pair.Value,
            pair => Path.GetRelativePath(directory, pair.Key).Replace('\\', '/'), StringComparer.OrdinalIgnoreCase);
        string Edge(string parent, string child, string? instance) => parent.ToUpperInvariant() + "\0" + child.ToUpperInvariant() + "\0" + instance;
        var expectedEdges = manifest.References.Select(edge => Edge(edge.ParentLogicalPath, edge.ChildLogicalPath, edge.InstanceName))
            .OrderBy(value => value, StringComparer.Ordinal).ToArray();
        var actualEdges = analysis.References.Select(edge => Edge(stagedByLogical[edge.ParentLogicalPath],
                stagedByLogical[edge.ChildLogicalPath], edge.InstanceName))
            .OrderBy(value => value, StringComparer.Ordinal).ToArray();
        if (!expectedEdges.SequenceEqual(actualEdges, StringComparer.Ordinal))
            throw new InvalidDataException("Reopened NX occurrence references differ from the source dependency graph.");
        return new NxLocalPackageValidation(manifest, analysis.DocumentType);
    }
}

