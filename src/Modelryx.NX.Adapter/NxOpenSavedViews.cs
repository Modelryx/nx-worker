#if MODELRYX_NXOPEN
using NXOpen;
using NXOpen.Gateway;
using System.IO.Compression;
using System.Text.Json;
using Modelryx.NX.Core;
using Modelryx.NX.Automation;

namespace Modelryx.NX.Adapter;

internal sealed partial class NxOpenSimplePartBackend
{
    private static string ExportSavedViews(NxAdapterRequest request, NxAdapterPaths paths, CancellationToken token)
    {
        if (!string.Equals(Environment.GetEnvironmentVariable("MODELRYX_NX_SAVED_VIEWS_ENABLED"), "true", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException("Saved-view export is disabled.");
        if (Session.GetSession().IsBatch)
            throw new NxExportException("NX_GRAPHICS_SESSION_REQUIRED",
                "Saved-view images require a graphical NX session. NX is installed, but this standalone adapter runs in batch mode.");
        Directory.CreateDirectory(paths.OutputDirectory);
        var staging = Path.Combine(paths.OutputDirectory, "saved-views"); Directory.CreateDirectory(staging);
        var views = new List<object>(); var failures = new List<object>();
        BasePart? opened = null; PartLoadStatus? status = null;
        var session = Session.GetSession();
        var previousLoad = session.Parts.LoadOptions.ComponentsToLoad;
        try
        {
            using var packageLoad = new NxPackageLoadScope(session, paths.Workspace);
            session.Parts.LoadOptions.ComponentsToLoad = LoadOptions.LoadComponents.All;
            opened = Session.GetSession().Parts.OpenBaseDisplay(paths.Root, out status);
            ValidateLoadedParts(Session.GetSession(), paths.Workspace);
            if (opened is not Part part) throw new NotSupportedException("Saved views require a modeling part.");
            ApplyArrangement(part, request.Arrangement);
            ApplyDisplayReferenceSet(part, request.ReferenceSet);
            Session.GetSession().ApplicationSwitchImmediate("UG_APP_MODELING");
            var work = part.ModelingViews.WorkView;
            var saved = part.ModelingViews.ToArray().Where(view => view.Tag != work.Tag).OrderBy(view => view.Name, StringComparer.Ordinal).ToArray();
            var explosions = part.ComponentAssembly.Explosions.ToArray().OrderBy(item => item.Name, StringComparer.Ordinal).ToArray();
            if (saved.Length + explosions.Length > 100) throw new InvalidDataException("Saved view count exceeds the limit.");
            foreach (var explosion in explosions) explosion.Hide(work);
            var originalMatrix = work.Matrix; var originalOrigin = work.Origin; var originalScale = work.Scale;
            foreach (var view in saved)
                Capture(view.Name, "saved", () => work.SetRotationTranslationScale(view.Matrix, view.Origin, view.Scale));
            work.SetRotationTranslationScale(originalMatrix, originalOrigin, originalScale);
            foreach (var explosion in explosions)
            {
                try { Capture(explosion.Name, "exploded", () => { explosion.Show(work); work.Fit(); }); }
                finally { explosion.Hide(work); work.SetRotationTranslationScale(originalMatrix, originalOrigin, originalScale); }
            }
            void Capture(string name, string kind, Action activate)
            {
                token.ThrowIfCancellationRequested();
                ImageExportBuilder? builder = null;
                var file = $"view-{views.Count + 1:D4}.png";
                var image = Path.Combine(staging, file);
                var stage = "activate-view";
                try
                {
                    activate();
                    stage = "create-image-exporter";
                    try
                    {
                        builder = part.Views.CreateImageExportBuilder();
                        builder.FileFormat = ImageExportBuilder.FileFormats.Png;
                        builder.FileName = image; builder.RegionMode = false;
                        builder.BackgroundOption = ImageExportBuilder.BackgroundOptions.Original;
                        builder.EnhanceEdges = false;
                        stage = "export-image";
                        builder.Commit();
                    }
                    catch (NXException) when (stage == "create-image-exporter")
                    {
                        // Older graphical sessions may support UF image capture without the newer builder.
                        stage = "uf-image-export";
                        var display = NXOpen.UF.UFSession.GetUFSession().Disp;
                        display.RegenerateView(work.Tag);
                        display.CreateImage(image, NXOpen.UF.UFDisp.ImageFormat.Png, NXOpen.UF.UFDisp.BackgroundColor.Original);
                    }
                    if (!File.Exists(image)) throw new InvalidDataException("NX did not produce a saved-view image.");
                    var matrix = work.Matrix; var origin = work.Origin;
                    views.Add(new { file, source = Path.GetRelativePath(paths.Workspace, paths.Root).Replace('\\', '/'),
                        viewName = name, viewType = kind, scale = work.Scale,
                        arrangement = request.Arrangement, referenceSet = request.ReferenceSet,
                        orientation = new[] { matrix.Xx, matrix.Xy, matrix.Xz, matrix.Yx, matrix.Yy, matrix.Yz, matrix.Zx, matrix.Zy, matrix.Zz },
                        origin = new[] { origin.X, origin.Y, origin.Z }, nativeUnits = part.PartUnits.ToString() });
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception error)
                {
                    if (File.Exists(image)) File.Delete(image);
                    failures.Add(new { viewName = name, viewType = kind, stage, error = error.Message });
                }
                finally { builder?.Destroy(); }
            }
            File.WriteAllText(Path.Combine(staging, "manifest.json"), JsonSerializer.Serialize(new { views, failures, discoveryComplete = true }));
            var output = Path.Combine(paths.OutputDirectory, "presentation-representations.zip");
            ZipFile.CreateFromDirectory(staging, output);
            RepresentationBundleValidator.Validate(output, "presentation-representations");
            return output;
        }
        finally
        {
            try { status?.Dispose(); opened?.Close(BasePart.CloseWholeTree.True, BasePart.CloseModified.CloseModified, null!); }
            finally
            {
                session.Parts.LoadOptions.ComponentsToLoad = previousLoad;
                Directory.Delete(staging, true);
            }
        }
    }
}
#endif
