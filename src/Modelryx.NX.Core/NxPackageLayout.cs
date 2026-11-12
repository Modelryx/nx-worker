namespace Modelryx.NX.Core;

/// <summary>
/// Maps a root document and its resolved source files to portable package paths.  The mapping is
/// shared by native reference discovery and package creation so manifest edges always describe the
/// bytes that are actually staged.
/// </summary>
public sealed class NxPackageLayout
{
    private NxPackageLayout(string rootPath, IReadOnlyDictionary<string, string> logicalPaths)
    {
        RootPath = rootPath;
        LogicalPaths = logicalPaths;
    }

    public string RootPath { get; }
    public IReadOnlyDictionary<string, string> LogicalPaths { get; }

    public string LogicalPathFor(string sourcePath)
    {
        var source = Path.GetFullPath(sourcePath);
        return LogicalPaths.TryGetValue(source, out var logical)
            ? logical
            : throw new InvalidDataException("NX dependency is not part of the package layout.");
    }

    public static NxPackageLayout Create(string rootPath, IEnumerable<string> sourcePaths)
    {
        if (sourcePaths is null) throw new ArgumentNullException(nameof(sourcePaths));
        var root = Path.GetFullPath(rootPath);
        var sources = sourcePaths.Select(Path.GetFullPath).ToArray();
        if (sources.Length == 0 || !sources[0].Equals(root, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("NX package layout must place the requested root first.");
        if (sources.Distinct(StringComparer.OrdinalIgnoreCase).Count() != sources.Length)
            throw new InvalidDataException("NX package layout cannot contain duplicate source files.");

        var rootDirectory = Path.GetDirectoryName(root) ?? throw new InvalidDataException("NX root directory is required.");
        var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (Directory.Exists(rootDirectory))
            foreach (var directory in Directory.EnumerateDirectories(rootDirectory))
            {
                var name = Path.GetFileName(directory);
                if (name.StartsWith("external", StringComparison.OrdinalIgnoreCase) &&
                    int.TryParse(name[8..], out var value) && value > 0)
                    reserved.Add(name);
            }

        var externalDirectories = sources.Skip(1)
            .Where(path => !IsInside(rootDirectory, path))
            .Select(path => Path.GetDirectoryName(path) ?? throw new InvalidDataException("NX dependency directory is required."))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var externalFolders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var externalIndex = 1;
        foreach (var directory in externalDirectories)
        {
            string folder;
            do { folder = $"external{externalIndex++}"; }
            while (!reserved.Add(folder));
            externalFolders[directory] = folder;
        }

        var paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { PackageBuilder.ManifestPath };
        foreach (var source in sources)
        {
            var logical = IsInside(rootDirectory, source)
                ? Path.GetRelativePath(rootDirectory, source)
                : Path.Combine(externalFolders[Path.GetDirectoryName(source)!], Path.GetFileName(source));
            logical = NxRelativePath.Normalize(logical).Replace('\\', '/');
            if (!used.Add(logical))
                throw new InvalidDataException($"Two files map to the same logical package path: {logical}.");
            paths[source] = logical;
        }
        return new NxPackageLayout(root, paths);
    }

    private static bool IsInside(string rootDirectory, string path)
    {
        var relative = Path.GetRelativePath(rootDirectory, path);
        return relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) &&
            !Path.IsPathRooted(relative);
    }
}

