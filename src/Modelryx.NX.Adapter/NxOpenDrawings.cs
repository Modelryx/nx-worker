#if MODELRYX_NXOPEN
using NXOpen;
using NXOpen.Annotations;
using NXOpen.UF;
using System.Text.Json.Nodes;
using Modelryx.NX.Core;
using Modelryx.NX.Automation;

namespace Modelryx.NX.Adapter;

internal sealed partial class NxOpenSimplePartBackend
{
    private static bool NativeDrawingEnabled() => string.Equals(
        Environment.GetEnvironmentVariable("modelryx_NX_DRAWING_ENABLED"), "true", StringComparison.OrdinalIgnoreCase);

    private static NxSnapshot ExtractDrawingSnapshot(Part part, NxAdapterPaths paths, string units,
        string? version, string? nxOpenVersion, NxLicenseEvidence license, List<string> warnings, CancellationToken token)
    {
        var sheets = part.DrawingSheets.ToArray();
        var entities = new List<NxDrawingEntity>();
        var unassigned = new List<NxUnassignedDrawingEntity>();
        var sheetEvidence = new List<NxDrawingSheet>();
        var pmi = CapturePmi(part, warnings);
        var pmiInstances = pmi.SelectMany(item => (item.Properties?["display_instances"] as JsonArray ?? new JsonArray()).OfType<JsonObject>())
            .Select(item => item["id"]?.GetValue<string>()).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var pages = sheets.Select((sheet, index) => (sheet.Tag, Page: index + 1)).ToDictionary(pair => pair.Tag, pair => pair.Page);
        var viewPages = new Dictionary<Tag, int>();
        var namedViews = new Dictionary<string, HashSet<int>>(StringComparer.Ordinal);
        var associations = new Dictionary<Tag, int?>();
        void AddView(View view, int page)
        {
            viewPages[view.Tag] = page;
            if (string.IsNullOrWhiteSpace(view.Name)) return;
            if (!namedViews.TryGetValue(view.Name, out var matches)) namedViews[view.Name] = matches = [];
            matches.Add(page);
            // UF_VIEW reports drafting view names with the documented @0 suffix.
            if (!namedViews.TryGetValue(view.Name + "@0", out var qualified)) namedViews[view.Name + "@0"] = qualified = [];
            qualified.Add(page);
        }
        for (var index = 0; index < sheets.Length; index++)
        {
            AddView(sheets[index].View, index + 1);
            foreach (var view in sheets[index].GetDraftingViews()) AddView(view, index + 1);
        }
        int? PageFor(Annotation annotation)
        {
            if (associations.TryGetValue(annotation.Tag, out var cached)) return cached;
            var candidates = new HashSet<int>();
            void AddTag(Tag tag)
            {
                if (viewPages.TryGetValue(tag, out var mappedPage)) candidates.Add(mappedPage);
                try
                {
                    UFSession.GetUFSession().Draw.AskDrawingOfView(tag, out var drawing);
                    if (pages.TryGetValue(drawing, out var page)) candidates.Add(page);
                }
                catch (NXException) { /* Model-only views do not establish a drawing sheet. */ }
            }
            var dependency = NxEvidenceCapture.Optional("annotation view dependency", () =>
            {
                UFSession.GetUFSession().View.AskViewDependentStatus(annotation.Tag, out var dependent, out var name);
                return (Dependent: dependent, Name: name);
            }, (Dependent: 0, Name: ""), warnings);
            if (dependency.Dependent == 1 && namedViews.TryGetValue(dependency.Name, out var named) && named.Count == 1)
                candidates.UnionWith(named);
            if (candidates.Count == 0)
            {
                // GetViews is a model-PMI API; NX rejects it on ordinary drafting annotations.
                try { foreach (var view in annotation.GetViews()) AddTag(view.Tag); }
                catch (NXException) { /* Use native drafting dependency/member evidence instead. */ }
                if (annotation is Note)
                {
                    var tag = NxEvidenceCapture.Optional("drawing member view for note", () =>
                    {
                        UFSession.GetUFSession().Draw.AskViewOfNote(annotation.Tag, out var view);
                        return view;
                    }, Tag.Null, warnings);
                    if (tag != Tag.Null) AddTag(tag);
                }
            }
            // Conflicting native associations must never be resolved by collection order.
            int? resolved = candidates.Count == 1 ? candidates.Single() : null;
            associations[annotation.Tag] = resolved;
            return resolved;
        }
        int? PageForCell(DisplayableObject cell) => NxEvidenceCapture.Optional<int?>("title-block cell sheet", () =>
        {
            if (cell is Annotation annotation && PageFor(annotation) is { } direct) return direct;
            var uf = UFSession.GetUFSession();
            uf.Tabnot.AskRowOfCell(cell.Tag, out var row);
            uf.Tabnot.AskSectionOfRow(row, out var section);
            return NXOpen.Utilities.NXObjectManager.Get(section) is Annotation table ? PageFor(table) : null;
        }, null, warnings);
        var titleBlocks = NxEvidenceCapture.Optional("drawing title blocks", () => part.DraftingManager.TitleBlocks.ToArray(), [], warnings)
            .Select(block =>
            {
                var cells = ReadTitleBlockCells(part, block, warnings);
                var assigned = cells.Select(cell => PageForCell(cell.Cell)).Distinct().ToArray();
                int? page = assigned.Length == 1 ? assigned[0] : null;
                return (Block: block, Cells: cells, Page: page);
            }).ToArray();
        for (var index = 0; index < sheets.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var sheet = sheets[index];
            var page = index + 1;
            var sheetUnits = sheet.Units == NXOpen.Drawings.DrawingSheet.Unit.Inches ? "inch" : "millimeter";
            var scale = sheetUnits == "inch" ? 25.4 : 1.0;
            var title = new Dictionary<string, JsonNode?>();
            foreach (var block in titleBlocks)
            {
                if (block.Page != page) continue;
                foreach (var cell in block.Cells)
                {
                    var key = string.IsNullOrWhiteSpace(cell.Label) ? cell.Id : cell.Label;
                    // Duplicate labels remain separate native entities, never overwrite a title-block value.
                    if (!title.ContainsKey(key)) title[key] = JsonValue.Create(cell.EvaluatedText);
                    entities.Add(new NxDrawingEntity(cell.Id, "title_block_cell", page,
                        cell.Text, Properties: new JsonObject { ["label"] = cell.Label,
                            ["native_expression_text"] = cell.Expression, ["native_evaluated_text"] = cell.EvaluatedText,
                            ["native_display_text"] = cell.DisplayText }));
                }
            }
            var views = sheet.GetDraftingViews();
            foreach (var view in views)
            {
                var properties = new JsonObject { ["native_type"] = view.GetType().Name };
                NxEvidenceCapture.Optional($"drawing view '{view.JournalIdentifier}' properties", () =>
                {
                    var scaleValue = NxNativeValues.Member(view, "Scale") ?? NxNativeValues.Call(view, "GetScale");
                    if (scaleValue is null)
                    {
                        object?[] scaleArguments = [view.Tag, null, null];
                        NxNativeValues.Call(UFSession.GetUFSession().Draw, "AskViewScale", scaleArguments);
                        scaleValue = scaleArguments[2];
                    }
                    if (scaleValue is double ratio && double.IsFinite(ratio) && ratio > 0) properties["normalized_scale"] = ratio;
                    object?[] angleArguments = [view.Tag, null];
                    // UF_DRAW_ask_view_angle explicitly returns degrees (uf_draw.h).
                    NxNativeValues.Call(UFSession.GetUFSession().Draw, "AskViewAngle", angleArguments);
                    if (angleArguments[1] is double angle && double.IsFinite(angle)) properties["normalized_rotation_deg"] = angle;
                    var orientation = NxNativeValues.Member(view, "Matrix") ?? NxNativeValues.Call(view, "GetOrientation");
                    if (orientation is Matrix3x3 axes)
                        properties["normalized_projection_direction"] = new JsonArray(axes.Zx, axes.Zy, axes.Zz);
                    var kind = view.GetType().Name;
                    if (kind.Contains("Section", StringComparison.OrdinalIgnoreCase)) properties["normalized_view_kind"] = "section";
                    else if (kind.Contains("Detail", StringComparison.OrdinalIgnoreCase)) properties["normalized_view_kind"] = "detail";
                    else if (kind.Contains("Base", StringComparison.OrdinalIgnoreCase) || kind.Contains("Projected", StringComparison.OrdinalIgnoreCase))
                        properties["normalized_view_kind"] = "projection";
                    return true;
                }, false, warnings);
                entities.Add(new NxDrawingEntity(view.JournalIdentifier, "view", page, view.Name, View: view.Name, Properties: properties));
            }
            sheetEvidence.Add(new NxDrawingSheet(sheet.JournalIdentifier, sheet.Name, page,
                sheet.Length * scale, sheet.Height * scale, views.Length, title));
        }
        foreach (var block in titleBlocks)
        {
            if (block.Page is not null) continue;
            warnings.Add($"Drawing title block '{block.Block.JournalIdentifier}' has no unambiguous sheet association.");
            foreach (var cell in block.Cells)
                unassigned.Add(new NxUnassignedDrawingEntity(cell.Id, "title_block_cell", cell.Text,
                    new JsonObject { ["label"] = cell.Label,
                        ["native_expression_text"] = cell.Expression, ["native_evaluated_text"] = cell.EvaluatedText,
                        ["native_display_text"] = cell.DisplayText }));
        }
        foreach (var note in NxEvidenceCapture.Optional("drawing notes", () => part.Notes.ToArray(), [], warnings))
        {
            var text = string.Join("\n", NxEvidenceCapture.Optional($"text for '{note.JournalIdentifier}'",
                () => note.GetText() ?? [], [], warnings));
            var page = NxEvidenceCapture.Optional<int?>("note sheet", () => PageFor(note), null, warnings);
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
            var page = NxEvidenceCapture.Optional<int?>("dimension sheet", () => PageFor(dimension), null, warnings);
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
            var page = NxEvidenceCapture.Optional<int?>("GD&T sheet", () => PageFor(gdt), null, warnings);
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

    private static (string Id, string Label, string Text, DisplayableObject Cell, string? Expression, string EvaluatedText, string DisplayText)[] ReadTitleBlockCells(Part part, TitleBlock block, List<string> warnings) =>
        NxEvidenceCapture.Optional($"cells for title block '{block.JournalIdentifier}'", () =>
        {
            var builder = part.DraftingManager.TitleBlocks.CreateEditTitleBlockBuilder([block]);
            try
            {
                return builder.Cells.GetContents().Select(cell =>
                {
                    var evaluated = cell.Text;
                    string? expression = null;
                    NxEvidenceCapture.Optional($"value for title-block cell '{cell.Cell.JournalIdentifier}'", () =>
                    {
                        UFSession.GetUFSession().Tabnot.AskCellText(cell.Cell.Tag, out expression);
                        UFSession.GetUFSession().Tabnot.AskEvaluatedCellText(cell.Cell.Tag, out evaluated);
                        return true;
                    }, false, warnings);
                    // Preserve native field source text exactly; evaluated/display text may include automatic wraps.
                    return ($"{block.JournalIdentifier}:{cell.Cell.JournalIdentifier}", cell.Label, expression ?? evaluated,
                        cell.Cell, expression, evaluated, cell.Text);
                }).ToArray();
            }
            finally { builder.Destroy(); }
        }, [], warnings);

    private static (string Text, JsonObject Properties) CaptureDimension(Dimension dimension, string units, List<string> warnings)
    {
        var text = NxEvidenceCapture.Optional($"text for dimension '{dimension.JournalIdentifier}'", () =>
        {
            dimension.GetDimensionText(out var main, out var dual);
            return (Main: main ?? [], Dual: dual ?? []);
        }, (Main: Array.Empty<string>(), Dual: Array.Empty<string>()), warnings);
        var properties = new JsonObject
        {
            ["native_type"] = dimension.GetType().Name,
            ["native_part_units"] = units,
            ["dual_text"] = new JsonArray(text.Dual.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray())
        };
        NxEvidenceCapture.Optional($"numeric evidence for dimension '{dimension.JournalIdentifier}'", () =>
        {
            if (double.IsFinite(dimension.ComputedSize)) properties["native_computed_size"] = dimension.ComputedSize;
            properties["native_tolerance_type"] = dimension.ToleranceType.ToString();
            if (double.IsFinite(dimension.UpperToleranceValue)) properties["native_upper_tolerance"] = dimension.UpperToleranceValue;
            if (double.IsFinite(dimension.LowerToleranceValue)) properties["native_lower_tolerance"] = dimension.LowerToleranceValue;
            return true;
        }, false, warnings);
        return (string.Join("\n", text.Main), properties);
    }

    private static IReadOnlyList<NxPmiEntity> CapturePmi(Part part, List<string> warnings)
    {
        var result = new List<NxPmiEntity>();
        var units = part.PartUnits == BasePart.Units.Inches ? "inch" : "millimeter";
        foreach (var item in NxEvidenceCapture.Optional("PMI inventory", () => part.PmiManager.Pmis.ToArray(), [], warnings))
        {
            var properties = new JsonObject();
            var text = new List<string>();
            NxEvidenceCapture.Optional($"PMI '{item.JournalIdentifier}' display evidence", () =>
            {
                var displays = new JsonArray();
                foreach (var display in item.GetDisplayInstances())
                {
                    var evidence = new JsonObject { ["id"] = display.JournalIdentifier, ["native_type"] = display.GetType().Name };
                    if (display is Dimension dimension)
                    {
                        var captured = CaptureDimension(dimension, units, warnings);
                        evidence["dimension"] = captured.Properties;
                        text.Add(captured.Text);
                    }
                    else if (display is Note note) text.Add(string.Join("\n", note.GetText()));
                    else if (display is Fcf fcf) text.Add(string.Join("\n", fcf.GetText()));
                    displays.Add(evidence);
                }
                properties["display_instances"] = displays;
                return true;
            }, false, warnings);
            NxEvidenceCapture.Optional($"PMI '{item.JournalIdentifier}' semantic evidence", () =>
            {
                properties["native_part_units"] = units;
                if (item.Type == Pmi.PmiType.Note)
                {
                    using var data = item.GetNoteData();
                    data.GetText(out var nativeText);
                    if (nativeText is { Length: > 0 }) text.Add(string.Join("\n", nativeText));
                }
                else if (item.Type == Pmi.PmiType.Dimension)
                {
                    using var data = item.GetDimensionData();
                    properties["dimension_type"] = data.Type.ToString();
                    // NX semantic linear values use part units; angular values use degrees.
                    // Keep this native evidence separate from the generic PMI value/unit fields.
                    if (data.Type == PmiDimensionData.DimensionType.Angular)
                        properties["native_dimension_value_unit"] = "degree";
                    else if (data.Type == PmiDimensionData.DimensionType.Linear)
                        properties["native_dimension_value_unit"] = units;
                    if (double.IsFinite(data.DimensionValue)) properties["native_dimension_value"] = data.DimensionValue;
                    if (double.IsFinite(data.UpperDelta)) properties["native_upper_delta"] = data.UpperDelta;
                    if (double.IsFinite(data.LowerDelta)) properties["native_lower_delta"] = data.LowerDelta;
                    properties["reference"] = data.Reference;
                    properties["manual"] = data.Manual;
                    properties["basic"] = data.Basic;
                }
                else if (item.Type == Pmi.PmiType.FeatureControlFrame)
                {
                    using var data = item.GetFcfData();
                    properties["characteristic"] = data.Characteristic.ToString();
                    var frames = new JsonArray();
                    for (var index = 0; index < data.FrameCount; index++)
                    {
                        data.GetPrimaryDatumReference(index, out var primary);
                        data.GetSecondaryDatumReference(index, out var secondary);
                        data.GetTertiaryDatumReference(index, out var tertiary);
                        frames.Add(new JsonObject
                        {
                            ["native_frame_index"] = index,
                            ["tolerance_text"] = data.GetToleranceValue(index),
                            ["primary_datum_references"] = CaptureDatumReferences(primary),
                            ["secondary_datum_references"] = CaptureDatumReferences(secondary),
                            ["tertiary_datum_references"] = CaptureDatumReferences(tertiary)
                        });
                    }
                    properties["frames"] = frames;
                }
                else if (item.Type == Pmi.PmiType.Datum)
                {
                    using var data = item.GetDatumData();
                    properties["datum_label"] = data.Label;
                    properties["all_around"] = data.AllAround;
                    properties["individually_applied"] = data.IndividuallyApplied;
                }
                return true;
            }, false, warnings);
            result.Add(new NxPmiEntity(item.JournalIdentifier, item.Type.ToString(),
                string.Join("\n", text.Where(value => !string.IsNullOrWhiteSpace(value)).Distinct()), Properties: properties));
        }
        return result;
    }

    private static JsonArray CaptureDatumReferences(PmiFcfDatumData[]? references)
    {
        var result = new JsonArray();
        foreach (var reference in references ?? [])
        {
            using (reference)
                result.Add(new JsonObject
                {
                    ["label"] = reference.Label,
                    ["material_modifier"] = reference.MaterialModifier.ToString(),
                    ["free_state"] = reference.FreeState,
                    ["projected"] = reference.Projected
                });
        }
        return result;
    }

    private static string ExportDrawingPdf(NxAdapterPaths paths, CancellationToken token)
    {
        if (!NativeDrawingEnabled() || !string.Equals(Environment.GetEnvironmentVariable("modelryx_NX_DRAWING_PDF_ENABLED"),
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


