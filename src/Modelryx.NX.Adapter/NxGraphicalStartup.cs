using System.Reflection;
using System.Text.Json;
using Modelryx.NX.Automation;
using Modelryx.NX.Core;

namespace Modelryx.NX.Adapter;

/// <summary>NX USER_STARTUP entry point for a new, job-owned graphical process.</summary>
public static class NxGraphicalStartup
{
    public static int Startup()
    {
        var requestPath = Environment.GetEnvironmentVariable("MODELRYX_NX_GRAPHICAL_REQUEST");
        if (string.IsNullOrWhiteSpace(requestPath)) return 0;
        return NxMainThreadContext.Run(async () =>
        {
            var json = new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true };
            var request = JsonSerializer.Deserialize<NxAdapterRequest>(await File.ReadAllTextAsync(requestPath), json)
                ?? throw new InvalidDataException("Graphical NX request is empty.");
            var paths = AdapterRequestValidator.Validate(request);
            WorkspacePathGuard.RejectLinks(paths.Workspace, Path.GetFullPath(requestPath));
            if (!Path.GetFullPath(requestPath).StartsWith(paths.Workspace.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase) || paths.Result is null)
                throw new InvalidDataException("Graphical NX requests require workspace-contained request and result files.");
#if MODELRYX_NXOPEN
            if (NXOpen.Session.GetSession().IsBatch || NXOpen.Session.GetSession().Parts.ToArray().Length != 0)
                throw new InvalidOperationException("Graphical NX requires a new session with no open documents.");
#endif
            var probe = new NxBackendProbe("GRAPHICAL_JOB", true, "UNVERIFIED", true, "Job-owned graphical NX session.");
            var service = new NxExtractionService(NxOpenBackendFactory.Create(probe),
                Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "0.1.0");
            var result = await service.ExecuteAsync(request);
            Directory.CreateDirectory(Path.GetDirectoryName(paths.Result)!);
            var temporary = paths.Result + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(result, json));
                File.Move(temporary, paths.Result, false);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
            return result.Status == NxAdapterStatus.Failed ? 3 : 0;
        });
    }
}
