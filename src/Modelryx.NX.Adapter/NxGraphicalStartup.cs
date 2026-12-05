
using System.Reflection;
using System.Text.Json;
using Modelryx.NX.Automation;
using Modelryx.NX.Core;

namespace Modelryx.NX.Adapter;

/// <summary>
/// NX USER_STARTUP entry point for a new, job-owned graphical process.
/// </summary>
public static class NxGraphicalStartup
{
    private const string RequestEnvironmentVariable =
        "MODELRYX_NX_GRAPHICAL_REQUEST";

    private const int SuccessExitCode = 0;
    private const int FailureExitCode = 3;

    private const string AdapterVersionFallback = "0.1.0";

    // Make JsonOptions only initialized once and reused
    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web)
        {
            WriteIndented = true
        };

    public static int Startup()
    {
        var requestPath = Environment.GetEnvironmentVariable(
            RequestEnvironmentVariable);

        if (string.IsNullOrWhiteSpace(requestPath))
            return SuccessExitCode;

        return NxMainThreadContext.Run(
            () => ExecuteAsync(requestPath));
    }

    private static async Task<int> ExecuteAsync(string requestPath)
    {
        var request = await ReadRequestAsync(requestPath);

        var paths = AdapterRequestValidator.Validate(request);

        ValidateRequestPaths(requestPath, paths);

        ValidateGraphicalSession();

        var result = await ExecuteExtractionAsync(request);

        var json = JsonSerializer.Serialize(result, JsonOptions);
        await NxAdapterResultFile.WriteAsync(paths.Result!, json);

        return result.Status == NxAdapterStatus.Failed
            ? FailureExitCode
            : SuccessExitCode;
    }

    private static async Task<NxAdapterRequest> ReadRequestAsync(
        string requestPath)
    {
        var content = await File.ReadAllTextAsync(requestPath);

        return JsonSerializer.Deserialize<NxAdapterRequest>(
                   content,
                   JsonOptions)
               ?? throw new InvalidDataException(
                   "Graphical NX request is empty.");
    }

    private static void ValidateRequestPaths(
        string requestPath,
        NxAdapterPaths paths)
    {
        var fullRequestPath = Path.GetFullPath(requestPath);
        var workspace = Path.GetFullPath(paths.Workspace);

        WorkspacePathGuard.RejectLinks(
            workspace,
            fullRequestPath);

        if (paths.Result is null ||
            !IsContainedPath(workspace, fullRequestPath) ||
            !IsContainedPath(workspace, Path.GetFullPath(paths.Result)))
        {
            throw new InvalidDataException(
                "Graphical NX requests require workspace-contained " +
                "request and result files.");
        }
    }

    private static bool IsContainedPath(
        string workspace,
        string path)
    {
        var relativePath = Path.GetRelativePath(workspace, path);

        return !Path.IsPathRooted(relativePath) &&
               relativePath != ".." &&
               !relativePath.StartsWith(
                   ".." + Path.DirectorySeparatorChar,
                   StringComparison.Ordinal);
    }

    private static void ValidateGraphicalSession()
    {
#if MODELRYX_NXOPEN
        var session = NXOpen.Session.GetSession();

        if (session.IsBatch || session.Parts.ToArray().Length != 0)
        {
            throw new InvalidOperationException(
                "Graphical NX requires a new session with no open documents.");
        }
#endif
    }

    private static async Task<NxAdapterResult> ExecuteExtractionAsync(
        NxAdapterRequest request)
    {
        var probe = new NxBackendProbe(
            "GRAPHICAL_JOB",
            true,
            "UNVERIFIED",
            true,
            "Job-owned graphical NX session.");

        var version = Assembly.GetExecutingAssembly()
            .GetName()
            .Version?
            .ToString() ?? AdapterVersionFallback;

        var service = new NxExtractionService(
            NxOpenBackendFactory.Create(probe),
            version);

        return await service.ExecuteAsync(request);
    }
}
