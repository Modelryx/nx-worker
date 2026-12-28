using System.Text.Json;
using Modelryx.NX.Automation;
using Modelryx.NX.Core;

namespace Modelryx.NX.Adapter;

public static class NxLocalMetadata
{
    // Called only after the package has been reopened and certified in a fresh process.
    // Extraction reads the isolated copies, never the client's authoritative source documents.
    public static async Task WriteAsync(string workspace, string root, string outputPath, CancellationToken token = default)
    {
        var request = new NxAdapterRequest("1.0", Guid.NewGuid(), workspace,
            Path.GetRelativePath(workspace, root), "local-snapshot.json", "local-output", ["native-snapshot"]);
        var paths = AdapterRequestValidator.Validate(request);
        var backend = NxOpenBackendFactory.Create(new NxBackendProbe("LOCAL", true, "UNVERIFIED", true, "Local package metadata"));
        var snapshot = await backend.ExtractSnapshotAsync(request, paths, token);
        var metadata = new MetadataNormalizer().Normalize(snapshot);
        // BOM nodes can contain customized JsonValues. Copy the default resolver as well as
        // the formatting options so ToJsonString can serialize those values on .NET 8.
        await File.WriteAllTextAsync(outputPath, metadata.ToJsonString(new JsonSerializerOptions(JsonSerializerOptions.Default)
            { WriteIndented = true }), token);
    }
}
