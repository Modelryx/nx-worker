#if MODELRYX_NXOPEN
using NXOpen;
using System.IO.Compression;
using System.Text.Json;
using Modelryx.NX.Core;

namespace Modelryx.NX.Adapter;

internal sealed partial class NxOpenSimplePartBackend
{
    private static string ExportRelatedDrawings(NxAdapterPaths paths, CancellationToken token)
    {
        if (!string.Equals(Environment.GetEnvironmentVariable("MODELRYX_NX_RELATED_DRAWINGS_ENABLED"), "true", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException("Related drawing export is disabled.");
        var candidates = Directory.EnumerateFiles(paths.Workspace, "*.prt", SearchOption.AllDirectories)
            .Where(path => !path.Equals(paths.Root, StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal).Take(501).ToArray();
        if (candidates.Length > 500) throw new InvalidDataException("Related drawing search exceeds the package limit.");
        Directory.CreateDirectory(paths.OutputDirectory);
        var staging = Path.Combine(paths.OutputDirectory, "related-drawings"); Directory.CreateDirectory(staging);
        var drawings = new List<object>(); var failures = new List<object>();
        var session = Session.GetSession();
        try
        {
            using var packageLoad = new NxPackageLoadScope(session, paths.Workspace);
            foreach (var source in candidates)
            {
                token.ThrowIfCancellationRequested();
                WorkspacePathGuard.RejectLinks(paths.Workspace, source);
                var relative = Path.GetRelativePath(paths.Workspace, source).Replace('\\', '/');
                try
                {
                    BasePart? opened = null; PartLoadStatus? status = null;
                    NxDrawingSheet[] sheets;
                    try
                    {
                        opened = session.Parts.OpenBaseDisplay(source, out status);
                        ValidateLoadedParts(session, paths.Workspace);
                        if (opened is not Part part) continue;
                        sheets = part.DrawingSheets.ToArray().Select((sheet, index) => new NxDrawingSheet(
                            sheet.JournalIdentifier, sheet.Name, index + 1, sheet.Length, sheet.Height, sheet.GetDraftingViews().Length)).ToArray();
                    }
                    finally { status?.Dispose(); opened?.Close(BasePart.CloseWholeTree.True, BasePart.CloseModified.CloseModified, null!); }
                    if (sheets.Length == 0) continue;
                    var local = Path.Combine(staging, "export-" + drawings.Count); Directory.CreateDirectory(local);
                    var pdf = ExportDrawingPdf(paths with { Root = source, OutputDirectory = local }, token);
                    var file = $"drawing-{drawings.Count + 1:D4}.pdf";
                    File.Move(pdf, Path.Combine(staging, file)); Directory.Delete(local);
                    drawings.Add(new { file, source = relative, displayName = Path.GetFileNameWithoutExtension(source), sheetCount = sheets.Length,
                        sheets = sheets.Select(sheet => new { id = sheet.Id, name = sheet.Name, page = sheet.Page, view_count = sheet.ViewCount }) });
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception error)
                {
                    failures.Add(new { source = relative, error = error.Message });
                    if (failures.Count >= 100) throw new InvalidDataException("Related drawing failures exceed the limit.");
                }
            }
            // Remove unsuccessful export scratch directories before constructing the flat public bundle.
            foreach (var directory in Directory.EnumerateDirectories(staging)) Directory.Delete(directory, true);
            File.WriteAllText(Path.Combine(staging, "manifest.json"), JsonSerializer.Serialize(new
                { drawings, failures, discoveryComplete = true, searchScope = "provided-package" }));
            var output = Path.Combine(paths.OutputDirectory, "drawing-representations.zip");
            ZipFile.CreateFromDirectory(staging, output);
            RepresentationBundleValidator.Validate(output, "drawing-representations");
            return output;
        }
        finally { Directory.Delete(staging, true); }
    }
}
#endif
