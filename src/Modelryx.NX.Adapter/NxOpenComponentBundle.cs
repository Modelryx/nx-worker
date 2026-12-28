#if MODELRYX_NXOPEN
using NXOpen;
using Modelryx.NX.Automation;
using Modelryx.NX.Core;
using System.IO.Compression;
using System.Text.Json;

namespace Modelryx.NX.Adapter;

internal sealed partial class NxOpenSimplePartBackend
{
    private static string ExportComponentBundle(NxSnapshot snapshot, NxAdapterPaths paths, CancellationToken token)
    {
        var components = NxComponentBundlePlanner.Build(snapshot);
        ValidateAssemblyGeometry(paths, snapshot.ActiveArrangement);
        Directory.CreateDirectory(paths.OutputDirectory);
        var output = Path.Combine(paths.OutputDirectory, "component-geometry.zip");
        var temporary = output + $".{Guid.NewGuid():N}.tmp";
        try
        {
            using (var archive = ZipFile.Open(temporary, ZipArchiveMode.Create))
            {
                foreach (var group in components.GroupBy(component => component.File, StringComparer.Ordinal))
                {
                    token.ThrowIfCancellationRequested();
                    var component = group.First();
                    if (string.IsNullOrWhiteSpace(component.ReferenceSet))
                        throw new NotSupportedException($"Component reference set is unavailable for '{Path.GetFileName(component.PrototypePath)}'.");
                    var source = Path.GetFullPath(Path.Combine(paths.Workspace, component.PrototypePath));
                    WorkspacePathGuard.RejectLinks(paths.Workspace, source);
                    var prototypeOutput = Path.Combine(paths.OutputDirectory, "component-step", Path.GetFileNameWithoutExtension(component.File));
                    var step = ExportStep(paths with { Root = source, OutputDirectory = prototypeOutput }, token,
                        component.ReferenceSet, allowAssemblyBodies: true);
                    archive.CreateEntryFromFile(step, component.File, CompressionLevel.Optimal);
                }
                var manifest = archive.CreateEntry("manifest.json");
                using var stream = manifest.Open();
                JsonSerializer.Serialize(stream, new { geometryUnits = "millimeter", components }, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true });
            }
            token.ThrowIfCancellationRequested();
            File.Move(temporary, output, false);
            return output;
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static void ValidateAssemblyGeometry(NxAdapterPaths paths, string? arrangement)
    {
        var session = Session.GetSession();
        var previous = session.Parts.LoadOptions.ComponentsToLoad;
        BasePart? opened = null;
        PartLoadStatus? status = null;
        try
        {
            using var packageLoad = new NxPackageLoadScope(session, paths.Workspace);
            session.Parts.LoadOptions.ComponentsToLoad = LoadOptions.LoadComponents.All;
            opened = session.Parts.OpenBaseDisplay(paths.Root, out status);
            if (opened is Part rootPart) ApplyArrangement(rootPart, arrangement);
            if (status.NumberUnloadedParts > 0)
                throw new NotSupportedException("Component export requires a fully loaded reconstructed assembly.");
            foreach (var part in session.Parts.ToArray().OfType<Part>())
            {
                _ = ToWorkspaceRelative(paths.Workspace, part.FullPath);
                if (part.Features.ToArray().Any(feature => feature is NXOpen.Features.Promotion))
                    throw new NotSupportedException("Promoted geometry requires occurrence-specific qualification before component export.");
            }
        }
        finally
        {
            try { status?.Dispose(); opened?.Close(BasePart.CloseWholeTree.True, BasePart.CloseModified.CloseModified, null!); }
            finally { session.Parts.LoadOptions.ComponentsToLoad = previous; }
        }
    }
}
#endif
