#if MODELRYX_NXOPEN
using NXOpen;
using Modelryx.NX.Core;

namespace Modelryx.NX.Adapter;

internal sealed partial class NxOpenSimplePartBackend
{
    private static string ExportDrawingPdf(NxAdapterPaths paths, CancellationToken token)
    {
        if (!NativeDrawingEnabled() || !string.Equals(Environment.GetEnvironmentVariable("MODELRYX_NX_DRAWING_PDF_ENABLED"),
                "true", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException("Drawing PDF requires explicit licensed-host development enablement.");
        var session = Session.GetSession();
        BasePart? opened = null;
        PartLoadStatus? status = null;
        PrintPDFBuilder? builder = null;
        Directory.CreateDirectory(paths.OutputDirectory);
        var output = Path.Combine(paths.OutputDirectory, "drawing.pdf");
        var temporary = Path.Combine(paths.OutputDirectory, $"drawing.{Guid.NewGuid():N}.pdf");
        try
        {
            using var packageLoad = new NxPackageLoadScope(session, paths.Workspace);
            token.ThrowIfCancellationRequested();
            opened = session.Parts.OpenBaseDisplay(paths.Root, out status);
            if (opened is not Part part || part.DrawingSheets.ToArray().Length == 0)
                throw new NotSupportedException("Drawing PDF requires native drawing sheets.");
            builder = part.PlotManager.CreatePrintPdfbuilder();
            builder.Action = PrintPDFBuilder.ActionOption.Native;
            builder.Filename = temporary;
            builder.Size = PrintPDFBuilder.SizeOption.FullScale;
            builder.Units = PrintPDFBuilder.UnitsOption.Metric;
            builder.SourceBuilder.SetSheets(part.DrawingSheets.ToArray().Cast<NXObject>().ToArray());
            builder.Commit();
            token.ThrowIfCancellationRequested();
            NxDerivedArtifactValidator.ValidatePdf(temporary);
            File.Move(temporary, output, false);
            return output;
        }
        finally
        {
            try { builder?.Destroy(); }
            finally
            {
                status?.Dispose();
                opened?.Close(BasePart.CloseWholeTree.True, BasePart.CloseModified.CloseModified, null!);
                if (File.Exists(temporary)) File.Delete(temporary);
            }
        }
    }
}
#endif
