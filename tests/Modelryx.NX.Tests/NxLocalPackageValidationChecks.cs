using Modelryx.NX.Automation;
using Modelryx.NX.Core;

internal static class NxLocalPackageValidationChecks
{
    public static async Task RunAsync()
    {
        var directory = Path.Combine(Path.GetTempPath(), "nx-local-validation-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var root = Path.Combine(directory, "root.prt"); var child = Path.Combine(directory, "child.prt");
            File.WriteAllText(root, "root fixture"); File.WriteAllText(child, "child fixture");
            var edges = new[] { new NxPackageReference("root.prt", "child.prt", "child:1"), new NxPackageReference("root.prt", "child.prt", "child:2") };
            var package = PackageBuilder.CreateExplicit(root, Path.Combine(directory, "native.zip"), [child],
                dependencyDiscovery: "nxopen", dependencyDiscoveryComplete: true, references: edges);
            NxDependencyAnalysis Reopen(string stagedRoot) => NxDependencyAnalysisBuilder.FromNativeReferences(stagedRoot,
                [new NxNativeReference(stagedRoot, Path.Combine(Path.GetDirectoryName(stagedRoot)!, "child.prt"), "child.prt", "child:1"),
                 new NxNativeReference(stagedRoot, Path.Combine(Path.GetDirectoryName(stagedRoot)!, "child.prt"), "child.prt", "child:2")])
                with { DocumentType = "ASSEMBLY" };
            var valid = await NxLocalPackageValidator.ValidateAsync(package.PackagePath, Path.Combine(directory, "valid"), new ReopenAnalyzer(Reopen));
            if (valid.DocumentType != "ASSEMBLY" || valid.Manifest.References.Count != 2) throw new Exception("Repeated native placements lost.");
            foreach (var mode in new[] { "external", "incomplete", "inventory", "edges", "root" })
            {
                var analyzer = new ReopenAnalyzer(stagedRoot =>
                {
                    var analysis = Reopen(stagedRoot);
                    return mode switch
                    {
                        "external" => analysis with { Files = [stagedRoot, child] },
                        "incomplete" => analysis with { DiscoveryComplete = false },
                        "inventory" => analysis with { Files = [stagedRoot] },
                        "edges" => analysis with { References = [analysis.References[0]] },
                        _ => analysis with { RootPath = child }
                    };
                });
                try
                {
                    await NxLocalPackageValidator.ValidateAsync(package.PackagePath, Path.Combine(directory, mode), analyzer);
                    throw new Exception($"Invalid isolated package passed: {mode}");
                }
                catch (InvalidDataException) { }
            }
            var explicitPackage = PackageBuilder.CreateExplicit(root, Path.Combine(directory, "explicit.zip"), []);
            try
            {
                await NxLocalPackageValidator.ValidateAsync(explicitPackage.PackagePath, Path.Combine(directory, "explicit"), new ReopenAnalyzer(Reopen));
                throw new Exception("Explicit lists cannot certify native discovery.");
            }
            catch (InvalidDataException) { }
            try
            {
                await NxLocalPackageValidator.ValidateAsync(package.PackagePath, Path.Combine(directory, "drawing"),
                    new ReopenAnalyzer(stagedRoot => Reopen(stagedRoot) with { DocumentType = "DRAWING" }));
                throw new Exception("Unqualified drawing references passed.");
            }
            catch (NotSupportedException) { }
        }
        finally { Directory.Delete(directory, true); }
    }

    private sealed class ReopenAnalyzer(Func<string, NxDependencyAnalysis> analyze) : INxDependencyAnalyzer
    {
        public Task<NxDependencyAnalysis> AnalyzeAsync(string rootPath, IReadOnlyList<string> declaredDependencies,
            CancellationToken cancellationToken = default) => Task.FromResult(analyze(rootPath));
    }
}

