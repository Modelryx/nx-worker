#if MODELRYX_NXOPEN
using NXOpen;
using System.Text.Json.Nodes;
using Modelryx.NX.Core;
using Modelryx.NX.Automation;

namespace Modelryx.NX.Adapter;

internal sealed partial class NxOpenSimplePartBackend
{
    private static bool NativeDrawingEnabled() => string.Equals(
        Environment.GetEnvironmentVariable("MODELRYX_NX_DRAWING_ENABLED"), "true", StringComparison.OrdinalIgnoreCase);

    private static NxSnapshot ExtractDrawingSnapshot(Part part, NxAdapterPaths paths, string units,
        string? version, string? nxOpenVersion, NxLicenseEvidence license, List<string> warnings, CancellationToken token)
    {
        var sheets = part.DrawingSheets.ToArray();
        var entities = new List<NxDrawingEntity>();
        var unassigned = new List<NxUnassignedDrawingEntity>();
        var pmi = CapturePmi(part, warnings);
        var pmiInstances = pmi.SelectMany(item => (item.Properties?["display_instances"] as JsonArray ?? new JsonArray()).OfType<JsonObject>())
            .Select(item => item["id"]?.GetValue<string>()).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var sheetResolver = new DrawingSheetResolver(sheets, warnings);
        var sheetEvidence = CaptureDrawingSheets(part, sheets, sheetResolver, entities, unassigned, warnings, token);

        foreach (var note in NxEvidenceCapture.Optional("drawing notes", () => part.Notes.ToArray(), [], warnings))
        {
            var text = string.Join("\n", NxEvidenceCapture.Optional($"text for '{note.JournalIdentifier}'",
                () => note.GetText() ?? [], [], warnings));
            var page = NxEvidenceCapture.Optional<int?>("note sheet", () => sheetResolver.PageFor(note), null, warnings);
            if (page is null)
            {
                if (pmiInstances.Contains(note.JournalIdentifier)) continue;
                warnings.Add($"Drawing note '{note.JournalIdentifier}' has no unambiguous sheet association.");
                unassigned.Add(new NxUnassignedDrawingEntity(note.JournalIdentifier, "note", text));
                continue;
            }
            entities.Add(new NxDrawingEntity(note.JournalIdentifier, "note", page.Value,
                text));
        }
        foreach (var dimension in NxEvidenceCapture.Optional("drawing dimensions", () => part.Dimensions.ToArray(), [], warnings))
        {
            var page = NxEvidenceCapture.Optional<int?>("dimension sheet", () => sheetResolver.PageFor(dimension), null, warnings);
            var dimensionEvidence = CaptureDimension(dimension, units, warnings);
            if (page is null)
            {
                if (pmiInstances.Contains(dimension.JournalIdentifier)) continue;
                warnings.Add($"Drawing dimension '{dimension.JournalIdentifier}' has no unambiguous sheet association.");
                unassigned.Add(new NxUnassignedDrawingEntity(dimension.JournalIdentifier, "dimension",
                    dimensionEvidence.Text, dimensionEvidence.Properties));
                continue;
            }
            entities.Add(new NxDrawingEntity(dimension.JournalIdentifier, "dimension", page.Value,
                dimensionEvidence.Text, Properties: dimensionEvidence.Properties));
        }
        foreach (var gdt in NxEvidenceCapture.Optional("drawing GD&T", () => part.Gdts.ToArray(), [], warnings))
        {
            var page = NxEvidenceCapture.Optional<int?>("GD&T sheet", () => sheetResolver.PageFor(gdt), null, warnings);
            var text = string.Join("\n", NxEvidenceCapture.Optional($"text for GD&T '{gdt.JournalIdentifier}'", () => gdt.GetText(), [], warnings));
            var properties = new JsonObject { ["native_type"] = gdt.GetType().Name };
            if (page is null)
            {
                if (pmiInstances.Contains(gdt.JournalIdentifier)) continue;
                warnings.Add($"Drawing GD&T '{gdt.JournalIdentifier}' has no unambiguous sheet association.");
                unassigned.Add(new NxUnassignedDrawingEntity(gdt.JournalIdentifier, "gdt", text, properties));
            }
            else entities.Add(new NxDrawingEntity(gdt.JournalIdentifier, "gdt", page.Value, text, Properties: properties));
        }
        return new NxSnapshot(Path.GetFileName(paths.Root), version, "drawing", part.Name,
            null, null, null, units, null, [], [], [], sheetEvidence, Warnings: warnings,
            TypedAttributes: NxEvidenceCapture.Optional("drawing attributes", () => ExtractAttributes(part), [], warnings),
            DrawingEntities: entities, Pmi: pmi,
            NxOpenVersion: nxOpenVersion, License: license, UnassignedDrawingEntities: unassigned);
    }
}
#endif
