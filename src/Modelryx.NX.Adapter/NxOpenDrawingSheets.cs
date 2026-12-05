#if MODELRYX_NXOPEN
using NXOpen;
using NXOpen.Annotations;
using NXOpen.UF;
using System.Text.Json.Nodes;
using Modelryx.NX.Core;
using Modelryx.NX.Automation;
using DrawingSheet = NXOpen.Drawings.DrawingSheet;

namespace Modelryx.NX.Adapter;

internal sealed partial class NxOpenSimplePartBackend
{
    private static List<NxDrawingSheet> CaptureDrawingSheets(Part part, DrawingSheet[] sheets,
        DrawingSheetResolver sheetResolver, List<NxDrawingEntity> entities, List<NxUnassignedDrawingEntity> unassigned,
        List<string> warnings, CancellationToken token)
    {
        var sheetEvidence = new List<NxDrawingSheet>();
        var titleBlocks = NxEvidenceCapture.Optional("drawing title blocks", () => part.DraftingManager.TitleBlocks.ToArray(), [], warnings)
            .Select(block =>
            {
                var cells = ReadTitleBlockCells(part, block, warnings);
                var assigned = cells.Select(cell => sheetResolver.PageForCell(cell.Cell)).Distinct().ToArray();
                int? page = assigned.Length == 1 ? assigned[0] : null;
                return (Block: block, Cells: cells, Page: page);
            }).ToArray();
        for (var index = 0; index < sheets.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var sheet = sheets[index];
            var page = index + 1;
            var sheetUnits = sheet.Units == DrawingSheet.Unit.Inches ? "inch" : "millimeter";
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
        return sheetEvidence;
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
}
#endif
