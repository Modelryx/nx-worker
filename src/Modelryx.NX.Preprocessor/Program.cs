using System.Text.Json;
using Modelryx.NX.Automation;
using Modelryx.NX.Preprocessor;

if (args.Length < 2)
{
    PrintUsage();
    return 2;
}

try
{
    if (args[0] == "--validate-package")
    {
        if (args.Length != 3) throw new ArgumentException("Usage: --validate-package <package.zip> <empty-reopen-directory>");
        return NxMainThreadContext.Run(async () =>
        {
            var package = Path.GetFullPath(args[1]);
            var directory = Path.GetFullPath(args[2]);
            var validated = await NxLocalPackageValidator.ValidateAsync(package, directory,
                NxOpenDependencyAnalyzerFactory.Create(directory));
            var manifest = validated.Manifest;
            var assemblies = manifest.References.Select(reference => reference.ParentLogicalPath)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                contract_version = "1.0", analyzer_version = "modelryx-nx-dependencies-1",
                document_type = validated.DocumentType, root_file = Path.GetFileName(manifest.RootLogicalPath),
                root_logical_path = manifest.RootLogicalPath, package,
                files = manifest.Files.Select(file => new { logical_path = file.LogicalPath,
                    is_root = file.Role == "root", document_type = file.Role == "root" ? validated.DocumentType :
                        assemblies.Contains(file.LogicalPath) ? "ASSEMBLY" : "PART" }),
                references = manifest.References.Select(reference => new { parent_logical_path = reference.ParentLogicalPath,
                    child_logical_path = reference.ChildLogicalPath, instance_name = reference.InstanceName }),
                missing_references = Array.Empty<object>(), isolated_reopen_validated = true
            }));
            return 0;
        });
    }
    var positional = new List<string>();
    var maxFiles = 500;
    var maxBytes = 2L * 1024 * 1024 * 1024;
    var discoverReferences = false;
    for (var index = 0; index < args.Length; index++)
    {
        if (args[index] is "--max-files" or "--max-bytes")
        {
            var option = args[index];
            if (++index >= args.Length) throw new ArgumentException($"A value is required after {option}.");
            if (option == "--max-files")
            {
                if (!int.TryParse(args[index], out maxFiles) || maxFiles < 1)
                    throw new ArgumentException("--max-files must be a positive integer.");
            }
            else if (!long.TryParse(args[index], out maxBytes) || maxBytes < 1)
                throw new ArgumentException("--max-bytes must be a positive integer.");
            continue;
        }
        if (args[index] == "--discover-references")
        {
            discoverReferences = true;
            continue;
        }
        if (args[index].StartsWith("--", StringComparison.Ordinal))
            throw new ArgumentException($"Unknown option: {args[index]}.");
        positional.Add(args[index]);
    }
    if (positional.Count < 2) { PrintUsage(); return 2; }

    return NxMainThreadContext.Run(async () =>
    {
        var service = new NxPreprocessingService(discoverReferences
            ? NxOpenDependencyAnalyzerFactory.Create()
            : new ExplicitDependencyAnalyzer());
        var result = await service.CreatePackageAsync(positional[0], positional[1], positional.Skip(2).ToArray(),
            maxFiles, maxBytes);
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            cad_system = result.Manifest.CadSystem,
            root_logical_path = result.Manifest.RootLogicalPath,
            package = result.PackagePath,
            dependency_discovery = result.Manifest.DependencyDiscovery,
            dependency_discovery_complete = result.Manifest.DependencyDiscoveryComplete,
            files = result.Manifest.Files,
            references = result.Manifest.References,
            missing_references = result.Manifest.MissingReferences,
            warnings = result.Manifest.Warnings
        }, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }));
        return 0;
    });
}
catch (Exception exception)
{
    Console.Error.WriteLine($"NX preprocessing failed: {exception.Message}");
    return 1;
}

static void PrintUsage()
{
    Console.Error.WriteLine("Usage: Modelryx.NX.Preprocessor <root.prt> <output.zip> [dependency.prt ...] [--discover-references] [--max-files N] [--max-bytes N]");
    Console.Error.WriteLine("Use --discover-references only with a licensed NXOpen build; otherwise list dependencies explicitly.");
    Console.Error.WriteLine("Local agent validation: --validate-package <package.zip> <empty-reopen-directory> (fresh NXOpen process).");
}


