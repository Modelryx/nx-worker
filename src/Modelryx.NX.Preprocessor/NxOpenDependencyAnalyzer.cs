#if MODELRYX_NXOPEN
using NXOpen;
#endif
using Modelryx.NX.Automation;

namespace Modelryx.NX.Preprocessor;

internal static class NxOpenDependencyAnalyzerFactory
{
    public static INxDependencyAnalyzer Create(string? packageDirectory = null) => new NxOpenDependencyAnalyzer(packageDirectory);
}

#if MODELRYX_NXOPEN
internal sealed class NxOpenDependencyAnalyzer(string? packageDirectory = null) : INxDependencyAnalyzer
{
    public Task<NxDependencyAnalysis> AnalyzeAsync(string rootPath, IReadOnlyList<string> declaredDependencies,
        CancellationToken cancellationToken = default)
    {
        if (declaredDependencies.Count != 0)
            throw new InvalidDataException("--discover-references cannot be combined with explicit dependencies.");
        cancellationToken.ThrowIfCancellationRequested();
        var root = Path.GetFullPath(rootPath);
        Session? session = null;
        BasePart? opened = null;
        PartLoadStatus? status = null;
        LoadOptions.LoadComponents? previous = null;
        LoadOptions.LoadMethod? previousMethod = null;
        string[]? previousDirectories = null;
        bool[]? previousSubdirectories = null;
        try
        {
            session = Session.GetSession();
            previous = session.Parts.LoadOptions.ComponentsToLoad;
            session.Parts.LoadOptions.ComponentsToLoad = LoadOptions.LoadComponents.All;
            if (packageDirectory is not null)
            {
                previousMethod = session.Parts.LoadOptions.ComponentLoadMethod;
                session.Parts.LoadOptions.GetSearchDirectories(out previousDirectories, out previousSubdirectories);
                var directories = Directory.EnumerateDirectories(packageDirectory, "*", SearchOption.AllDirectories)
                    .Prepend(Path.GetFullPath(packageDirectory)).ToArray();
                session.Parts.LoadOptions.SetSearchDirectories(directories, new bool[directories.Length]);
                session.Parts.LoadOptions.ComponentLoadMethod = LoadOptions.LoadMethod.SearchDirectories;
            }
            opened = session.Parts.OpenBaseDisplay(root, out status);
            if (opened is not Part part) throw new NotSupportedException("NX did not open a modeling document.");
            var warnings = new List<string>();
            var discoveryComplete = true;
            for (var index = 0; index < status.NumberUnloadedParts; index++)
            {
                warnings.Add($"NX could not load '{status.GetPartName(index)}': {status.GetStatusDescription(index)}");
                discoveryComplete = false;
            }
            var evidence = new List<NxNativeReference>();
            var visited = new HashSet<string>(StringComparer.Ordinal);
            if (part.ComponentAssembly.RootComponent is { } rootComponent)
                discoveryComplete &= Visit(rootComponent, root, evidence, visited, warnings, cancellationToken);
            var documentType = part.DrawingSheets.ToArray().Length > 0 ? "DRAWING" :
                evidence.Count > 0 ? "ASSEMBLY" : "PART";
            return Task.FromResult(NxDependencyAnalysisBuilder.FromNativeReferences(root, evidence, warnings,
                discoveryComplete) with { DocumentType = documentType });
        }
        finally
        {
            try
            {
                status?.Dispose();
                opened?.Close(BasePart.CloseWholeTree.True, BasePart.CloseModified.CloseModified, null!);
            }
            finally
            {
                if (session is not null && previous.HasValue)
                    session.Parts.LoadOptions.ComponentsToLoad = previous.Value;
                if (session is not null && previousMethod.HasValue)
                {
                    session.Parts.LoadOptions.SetSearchDirectories(previousDirectories!, previousSubdirectories!);
                    session.Parts.LoadOptions.ComponentLoadMethod = previousMethod.Value;
                }
            }
        }
    }

    private static bool Visit(NXOpen.Assemblies.Component parent, string parentPath,
        ICollection<NxNativeReference> evidence, ISet<string> visited, ICollection<string> warnings,
        CancellationToken token)
    {
        var complete = true;
        token.ThrowIfCancellationRequested();
        NXOpen.Assemblies.Component[] children;
        try { children = parent.GetChildren(); }
        catch (OperationCanceledException) { throw; }
        catch (Exception error)
        {
            warnings.Add($"NX could not enumerate children of '{parentPath}': {error.Message}");
            return false;
        }
        foreach (var child in children)
        {
            token.ThrowIfCancellationRequested();
            BasePart? prototype;
            string? childPath;
            string occurrenceName;
            string key;
            try
            {
                prototype = child.Prototype as BasePart;
                childPath = prototype?.FullPath;
                occurrenceName = child.Name;
                key = string.IsNullOrWhiteSpace(child.JournalIdentifier) ? child.DisplayName : child.JournalIdentifier;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception error)
            {
                warnings.Add($"NX could not inspect a component under '{parentPath}': {error.Message}");
                evidence.Add(new NxNativeReference(parentPath, null, "unavailable-component"));
                complete = false;
                continue;
            }
            var nativeReference = string.IsNullOrWhiteSpace(childPath) ? child.DisplayName : childPath;
            evidence.Add(new NxNativeReference(parentPath,
                string.IsNullOrWhiteSpace(childPath) ? null : childPath, nativeReference, occurrenceName));
            if (!visited.Add(key)) continue;
            if (!string.IsNullOrWhiteSpace(childPath) && File.Exists(childPath))
                complete &= Visit(child, childPath, evidence, visited, warnings, token);
        }
        return complete;
    }
}
#else
internal sealed class NxOpenDependencyAnalyzer(string? packageDirectory = null) : INxDependencyAnalyzer
{
    public Task<NxDependencyAnalysis> AnalyzeAsync(string rootPath, IReadOnlyList<string> declaredDependencies,
        CancellationToken cancellationToken = default)
    {
        _ = packageDirectory;
        throw new NotSupportedException(
            "NXOpen dependency discovery is unavailable. Rebuild Modelryx.NX.Preprocessor with NxOpenDirectory pointing to NXBIN\\managed_core.");
    }
}
#endif

