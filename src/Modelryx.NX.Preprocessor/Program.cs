using System.Diagnostics;
using System.Text.Json;
using Modelryx.NX.Automation;
using Modelryx.NX.Core;
using Modelryx.NX.Preprocessor;
using Modelryx.NX.Adapter;

if (args.Length < 2)
{
    PrintUsage();
    return 2;
}

try
{
    if (args[0] == "--prepare-local-package")
    {
        if (args.Length != 3) throw new ArgumentException("Expected the NX source and package paths.");
        return PrepareLocalPackage(args[1], args[2]);
    }
    if (args[0] == "--validate-package")
    {
        if (args.Length != 3) throw new ArgumentException("Usage: --validate-package <package.zip> <empty-reopen-directory>");
#if MODELRYX_NXOPEN
        ConfigureLocalNxRuntime();
#endif
        return NxMainThreadContext.Run(async () =>
        {
            var package = Path.GetFullPath(args[1]);
            var directory = Path.GetFullPath(args[2]);
            var outputDirectory = Path.GetDirectoryName(package)!;
            WriteAnalysisStatus(outputDirectory, "validating_package", "Reopening the isolated NX dependency package...");
            var validated = await NxLocalPackageValidator.ValidateAsync(package, directory,
                new NxRelatedDrawingAnalyzer(NxOpenDependencyAnalyzerFactory.Create(directory)));
            WriteAnalysisStatus(outputDirectory, "extracting_metadata", "Extracting local engineering metadata...");
            await NxLocalMetadata.WriteAsync(directory, Path.Combine(directory, validated.Manifest.RootLogicalPath),
                Path.Combine(outputDirectory, "part-metadata.json"));
            WriteAnalysisStatus(outputDirectory, "complete", "NX dependency package and metadata are ready.");
            WriteLocalReport(validated.Manifest, validated.DocumentType, package, isolatedReopenValidated: true);
            return 0;
        });
    }
    // The Local CAD Agent creates the workspace before invoking the registered executable.
    if (args.Length == 2 && Directory.Exists(args[1]))
        return RunLocalPreprocessor(args[0], args[1]);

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

static int RunLocalPreprocessor(string source, string outputDirectory)
{
    var root = Path.GetFullPath(source);
    var workspace = Path.GetFullPath(outputDirectory);
    if ((File.GetAttributes(workspace) & FileAttributes.ReparsePoint) != 0)
        throw new InvalidDataException("The NX preprocessor workspace must not be linked.");
    var package = Path.Combine(workspace, "cad-package.zip");
    WriteAnalysisStatus(workspace, "discovering_references", "Discovering NX model dependencies and related drawings...");
    var preparation = RunPreprocessorChild("--prepare-local-package", root, package);
    if (preparation != 0) return preparation;
    if (PackageBuilder.ReadManifest(package).MissingReferences.Count != 0) return 0;

    // Finish discovery before starting a fresh NX session, so it cannot reuse original parts or
    // compete with the discovery process for a license.
    var reopenDirectory = Path.Combine(workspace, ".nx-reopen-" + Guid.NewGuid().ToString("N"));
    try
    {
        return RunPreprocessorChild("--validate-package", package, reopenDirectory);
    }
    finally
    {
        if (Directory.Exists(reopenDirectory)) Directory.Delete(reopenDirectory, recursive: true);
    }
}

static int RunPreprocessorChild(string operation, string input, string output)
{
    var executable = Environment.ProcessPath ?? throw new InvalidOperationException("Cannot identify the NX preprocessor executable.");
    var start = new ProcessStartInfo(executable)
    {
        UseShellExecute = false,
        CreateNoWindow = true,
        RedirectStandardOutput = true,
        RedirectStandardError = true
    };
    if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        start.ArgumentList.Add(typeof(Program).Assembly.Location);
    start.ArgumentList.Add(operation);
    start.ArgumentList.Add(input);
    start.ArgumentList.Add(output);
    using var process = Process.Start(start) ?? throw new InvalidOperationException("Cannot start a fresh NX preprocessor process.");
    var stdout = process.StandardOutput.BaseStream.CopyToAsync(Console.OpenStandardOutput());
    var stderr = process.StandardError.BaseStream.CopyToAsync(Console.OpenStandardError());
    process.WaitForExit();
    Task.WhenAll(stdout, stderr).GetAwaiter().GetResult();
    return process.ExitCode;
}

static int PrepareLocalPackage(string root, string packagePath)
{
#if MODELRYX_NXOPEN
    ConfigureLocalNxRuntime();
#endif
    var analysis = NxMainThreadContext.Run(() => new NxRelatedDrawingAnalyzer(NxOpenDependencyAnalyzerFactory.Create()).AnalyzeAsync(root, []));
    if (analysis.DocumentType is not ("PART" or "ASSEMBLY" or "DRAWING"))
        throw new NotSupportedException("Local NX preprocessing supports parts, assemblies and drawings.");
    if (analysis.MissingReferences.Count == 0 && !analysis.DiscoveryComplete)
        throw new InvalidDataException("NX could not complete reference discovery. " + string.Join(" ", analysis.Warnings));

    var package = NxPreprocessingService.CreatePackage(root, packagePath, analysis, 500, 2L * 1024 * 1024 * 1024);
    if (analysis.MissingReferences.Count != 0)
        WriteLocalReport(package.Manifest, analysis.DocumentType, package.PackagePath, isolatedReopenValidated: false);
    return 0;
}

#if MODELRYX_NXOPEN
static void ConfigureLocalNxRuntime()
{
    var nx = Environment.GetEnvironmentVariable("UGII_BASE_DIR");
    if (string.IsNullOrWhiteSpace(nx))
        nx = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Siemens", "NX");
    var nxBin = Path.Combine(nx, "NXBIN");
    if (!File.Exists(Path.Combine(nxBin, "libufun.dll")))
        throw new InvalidOperationException("Set UGII_BASE_DIR to the installed Siemens NX directory.");
    Environment.SetEnvironmentVariable("UGII_BASE_DIR", nx);
    Environment.SetEnvironmentVariable("MODELRYX_NX_DRAWING_ENABLED", "true");
    Environment.SetEnvironmentVariable("PATH", nxBin + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH"));
}
#endif

static void WriteLocalReport(NxPackageManifest manifest, string documentType, string package, bool isolatedReopenValidated)
{
    var assemblies = manifest.References.Select(reference => reference.ParentLogicalPath)
        .ToHashSet(StringComparer.OrdinalIgnoreCase);
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        contract_version = "1.0",
        analyzer_version = "modelryx-nx-dependencies-1",
        document_type = documentType,
        root_file = Path.GetFileName(manifest.RootLogicalPath),
        root_logical_path = manifest.RootLogicalPath,
        package,
        files = manifest.Files.Select(file => new
        {
            logical_path = file.LogicalPath,
            is_root = file.Role == "root",
            document_type = file.Role == "root" ? documentType : file.DocumentType ?? (assemblies.Contains(file.LogicalPath) ? "ASSEMBLY" : "PART")
        }),
        references = manifest.References.Select(reference => new
        {
            parent_logical_path = reference.ParentLogicalPath,
            child_logical_path = reference.ChildLogicalPath,
            instance_name = reference.InstanceName
        }),
        missing_references = manifest.MissingReferences.Select(reference => new
        {
            reference = reference.Reference,
            referenced_by = reference.ReferencedBy,
            kind = "document-reference"
        }),
        isolated_reopen_validated = isolatedReopenValidated
    }));
}

static void PrintUsage()
{
    Console.Error.WriteLine("Usage: Modelryx.NX.Preprocessor <root.prt> <output.zip> [dependency.prt ...] [--discover-references] [--max-files N] [--max-bytes N]");
    Console.Error.WriteLine("Use --discover-references only with a licensed NXOpen build; otherwise list dependencies explicitly.");
    Console.Error.WriteLine("Local agent mode: <root.prt> <existing-output-directory>");
    Console.Error.WriteLine("Local agent validation: --validate-package <package.zip> <empty-reopen-directory> (fresh NXOpen process).");
}

static void WriteAnalysisStatus(string directory, string stage, string message)
{
    var path = Path.Combine(directory, "analysis-status.json");
    WorkspacePathGuard.RejectLinks(directory, path);
    var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
    File.WriteAllText(temporary, JsonSerializer.Serialize(new { stage, message, updated_at = DateTimeOffset.UtcNow }));
    File.Move(temporary, path, true);
}


