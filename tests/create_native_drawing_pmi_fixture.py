"""Create synthetic modern title-block, drawing and semantic PMI qualification evidence."""

import json
import os
import sys
from pathlib import Path

import NXOpen
import NXOpen.Annotations
import NXOpen.Drawings
import NXOpen.UF

directory = Path(os.environ["PARTFORGE_NX_DRAWING_FIXTURE_DIRECTORY"]).resolve()
artifacts = (Path(__file__).resolve().parents[1] / "artifacts").resolve()
if artifacts not in directory.parents or directory.exists():
    raise RuntimeError("Use a new fixture directory below nx_worker/artifacts")
directory.mkdir(parents=True)
session = NXOpen.Session.GetSession()
uf = NXOpen.UF.UFSession.GetUFSession()
advanced = os.environ.get("PARTFORGE_NX_ADVANCED_DRAWING_FIXTURE") == "true"
if advanced:
    sys.path.insert(0, str(Path(__file__).resolve().parent))
    from native_drawing_advanced_fixture import add_advanced_pmi


def bind_to_sheet(annotation, sheet):
    dependent, name = uf.View.AskViewDependentStatus(annotation.Tag)
    if not dependent or name not in {
        sheet.View.Name,
        sheet.View.Name + "@0",
        sheet.Name + "@0",
    }:
        raise RuntimeError(
            "Drafting annotation was not associated to sheet " + sheet.View.Name
        )
    print(
        "Native sheet association: "
        + str(uf.View.AskViewDependentStatus(annotation.Tag)),
        flush=True,
    )


expected = {
    "provenance": "Generated drawing/PMI qualification geometry; no user CAD inputs",
    "documents": [],
}
for suffix, units, length in (
    ("metric", NXOpen.Part.Units.Millimeters, 25.4),
    ("inch", NXOpen.Part.Units.Inches, 1.0),
):
    filename = "drawing-pmi-" + suffix + ".prt"
    part = session.Parts.NewDisplay(str(directory / filename), units)
    session.ApplicationSwitchImmediate("UG_APP_MODELING")
    scale = 1.0 if suffix == "metric" else 1.0 / 25.4
    note_builder = part.Annotations.CreatePmiNoteBuilder(None)
    try:
        note_builder.Origin.Plane.PlaneMethod = (
            NXOpen.Annotations.PlaneBuilder.PlaneMethodType.XyPlane
        )
        note_builder.Origin.OriginPoint = NXOpen.Point3d(0.0, length, 0.0)
        note_builder.Text.TextBlock.SetText(
            ["NX PMI QA " + suffix, "NATIVE MODEL NOTE"]
        )
        note_builder.Commit()
    finally:
        note_builder.Destroy()
    dimension_builder = part.Dimensions.CreatePmiRapidDimensionBuilder(None)
    try:
        dimension_builder.Origin.Plane.PlaneMethod = (
            NXOpen.Annotations.PlaneBuilder.PlaneMethodType.XyPlane
        )
        dimension_builder.Origin.OriginPoint = NXOpen.Point3d(
            length / 2, length / 2, 0.0
        )
        dimension_builder.Measurement.Method = (
            NXOpen.Annotations.DimensionMeasurementBuilder.MeasurementMethod.Horizontal
        )
        for selection, x in (
            (dimension_builder.FirstAssociativity, 0.0),
            (dimension_builder.SecondAssociativity, length),
        ):
            point = part.Points.CreatePoint(NXOpen.Point3d(x, 0.0, 0.0))
            selection.SetValue(
                NXOpen.InferSnapType.SnapType.Exist,
                point,
                part.ModelingViews.WorkView,
                point.Coordinates,
                None,
                None,
                NXOpen.Point3d(0.0, 0.0, 0.0),
            )
        dimension = dimension_builder.Commit()
        dimension.SetName("PMI_QA_LENGTH")
    finally:
        dimension_builder.Destroy()
    fcf_builder = part.Annotations.CreatePmiFeatureControlFrameBuilder(None)
    try:
        fcf_builder.Origin.Plane.PlaneMethod = (
            NXOpen.Annotations.PlaneBuilder.PlaneMethodType.XyPlane
        )
        fcf_builder.Origin.OriginPoint = NXOpen.Point3d(0.0, length * 1.5, 0.0)
        fcf_builder.Characteristic = (
            NXOpen.Annotations.FeatureControlFrameBuilder.FcfCharacteristic.Flatness
        )
        fcf_builder.FrameStyle = (
            NXOpen.Annotations.FeatureControlFrameBuilder.FcfFrameStyle.SingleFrame
        )
        frames = fcf_builder.FeatureControlFrameDataList.GetContents()
        frame = (
            frames[0]
            if frames
            else part.Annotations.CreateFeatureControlFrameDataBuilder(None)
        )
        frame.ToleranceValue = "0.02"
        if not frames:
            fcf_builder.FeatureControlFrameDataList.Append(frame)
        fcf_builder.Commit()
    finally:
        fcf_builder.Destroy()
    if advanced:
        add_advanced_pmi(part, length)
        part.SetUserAttribute("QA_LINKED_REVISION", -1, "A", NXOpen.Update.Option.Now)
    document = {
        "filename": filename,
        "part_units": suffix,
        "native_pmi_length": length,
        "pmi_count": 6 if advanced else 3,
        "sheets": [],
    }
    if advanced:
        document["advanced_pmi"] = {
            "angle_degrees": 60.0,
            "datum": "A",
            "composite_tolerances": ["0.1", "0.05"],
        }
        document["linked_revision"] = {
            "attribute": "QA_LINKED_REVISION",
            "initial": "A",
            "evaluated": "B",
        }
    tables = []
    for page, sheet_units, width, height in (
        (1, NXOpen.Drawings.DrawingSheet.Unit.Millimeters, 420.0, 297.0),
        (2, NXOpen.Drawings.DrawingSheet.Unit.Inches, 11.0, 8.5),
    ):
        sheet = part.DrawingSheets.InsertSheet(
            "QA_SHEET_" + str(page),
            sheet_units,
            height,
            width,
            1.0,
            1.0,
            NXOpen.Drawings.DrawingSheet.ProjectionAngleType.ThirdAngle,
        )
        sheet.Open()
        session.ApplicationSwitchImmediate("UG_APP_DRAFTING")
        lettering = part.Annotations.Preferences.GetLetteringPreferences()
        symbols = part.Annotations.NewUserSymbolPreferences(
            NXOpen.Annotations.UserSymbolPreferences.SizeType.ScaleAspectRatio, 1.0, 1.0
        )
        text = "QA DRAWING NOTE " + suffix + " PAGE " + str(page)
        try:
            note = part.Annotations.CreateNote(
                [text],
                NXOpen.Point3d(100.0 * scale, 150.0 * scale, 0.0),
                NXOpen.AxisOrientation.Horizontal,
                lettering,
                symbols,
            )
            bind_to_sheet(note, sheet)
        finally:
            lettering.Dispose()
            symbols.Dispose()
        drafting_dimension = part.Dimensions.CreateRapidDimensionBuilder(None)
        try:
            drafting_dimension.Origin.Plane.PlaneMethod = (
                NXOpen.Annotations.PlaneBuilder.PlaneMethodType.XyPlane
            )
            drafting_dimension.Origin.OriginPoint = NXOpen.Point3d(
                90.0 * scale, 100.0 * scale, 0.0
            )
            drafting_dimension.Measurement.Method = NXOpen.Annotations.DimensionMeasurementBuilder.MeasurementMethod.Horizontal
            for selection, x in (
                (drafting_dimension.FirstAssociativity, 70.0),
                (drafting_dimension.SecondAssociativity, 110.0),
            ):
                point = part.Points.CreatePoint(
                    NXOpen.Point3d(x * scale, 80.0 * scale, 0.0)
                )
                selection.SetValue(
                    NXOpen.InferSnapType.SnapType.Exist,
                    point,
                    sheet.View,
                    point.Coordinates,
                    None,
                    None,
                    NXOpen.Point3d(0.0, 0.0, 0.0),
                )
            sheet_dimension = drafting_dimension.Commit()
            bind_to_sheet(sheet_dimension, sheet)
        finally:
            drafting_dimension.Destroy()
        drawing_fcf = part.Annotations.CreateDraftingFeatureControlFrameBuilder(
            NXOpen.Annotations.Gdt.Null
        )
        try:
            drawing_fcf.Origin.Plane.PlaneMethod = (
                NXOpen.Annotations.PlaneBuilder.PlaneMethodType.XyPlane
            )
            drawing_fcf.Origin.OriginPoint = NXOpen.Point3d(
                120.0 * scale, 50.0 * scale, 0.0
            )
            drawing_fcf.Characteristic = (
                NXOpen.Annotations.FeatureControlFrameBuilder.FcfCharacteristic.Flatness
            )
            frames = drawing_fcf.FeatureControlFrameDataList.GetContents()
            frame = (
                frames[0]
                if frames
                else part.Annotations.CreateFeatureControlFrameDataBuilder(None)
            )
            frame.ToleranceValue = "0.02"
            if not frames:
                drawing_fcf.FeatureControlFrameDataList.Append(frame)
            gdt = drawing_fcf.Commit()
            bind_to_sheet(gdt, sheet)
        finally:
            drawing_fcf.Destroy()
        table_builder = part.Annotations.TableSections.CreateTableSectionBuilder(None)
        try:
            table_builder.NumberOfRows = 2
            table_builder.NumberOfColumns = 2
            table_builder.RowHeight = 8.0 * scale
            table_builder.ColumnWidth = 30.0 * scale
            table_builder.Origin.OriginPoint = NXOpen.Point3d(
                30.0 * scale, 30.0 * scale, 0.0
            )
            table = table_builder.Commit()
        finally:
            table_builder.Destroy()
        table_tag = uf.Tabnot.AskTabularNoteOfSection(table.Tag)
        tables.append(table_tag)
        values = (
            ("DRAWING_NUMBER", "NX-QA-" + suffix.upper() + "-" + str(page)),
            ("REVISION", "<W@QA_LINKED_REVISION>" if advanced else "A"),
        )
        cells = []
        for row_index, row_values in enumerate(values):
            row = uf.Tabnot.AskNthRow(table_tag, row_index)
            for col_index, value in enumerate(row_values):
                col = uf.Tabnot.AskNthColumn(table_tag, col_index)
                cell = uf.Tabnot.AskCellAtRowCol(row, col)
                uf.Tabnot.SetCellText(cell, value)
                cells.append(
                    (cell, row_values[0] if col_index else "LABEL_" + str(row_index))
                )
        title_builder = part.DraftingManager.TitleBlocks.CreateDefineTitleBlockBuilder(
            NXOpen.Annotations.TitleBlock.Null
        )
        try:
            title_builder.Components.Add(table)
            title_builder.UpdateCells()
            existing = title_builder.Cells.GetContents()
            if existing:
                labels = dict(cells)
                for cell_builder in existing:
                    cell_builder.Label = labels[cell_builder.Cell.Tag]
            else:
                for cell, label in cells:
                    native_cell = NXOpen.TaggedObjectManager.GetTaggedObject(cell)
                    cell_builder = part.DraftingManager.TitleBlocks.CreateCellBuilder(
                        native_cell, False, label
                    )
                    title_builder.Cells.Append(cell_builder)
            block = title_builder.Commit()
        finally:
            title_builder.Destroy()
        document["sheets"].append(
            {"name": sheet.Name, "note": text, "title_value": values[0][1]}
        )
        print("Created " + filename + " sheet " + str(page), flush=True)
    if advanced:
        part.SetUserAttribute("QA_LINKED_REVISION", -1, "B", NXOpen.Update.Option.Now)
        for truth, table_tag in zip(document["sheets"], tables):
            uf.Tabnot.Update(table_tag)
            row = uf.Tabnot.AskNthRow(table_tag, 1)
            col = uf.Tabnot.AskNthColumn(table_tag, 1)
            cell = uf.Tabnot.AskCellAtRowCol(row, col)
            truth["linked_revision_expression"] = uf.Tabnot.AskCellText(cell)
            if uf.Tabnot.AskEvaluatedCellText(cell) != "B":
                raise RuntimeError(
                    "Linked title-block revision did not update from A to B"
                )
    status = part.Save(
        NXOpen.BasePart.SaveComponents.FalseValue,
        NXOpen.BasePart.CloseAfterSave.FalseValue,
    )
    if status:
        status.Dispose()
    part.Close(
        NXOpen.BasePart.CloseWholeTree.TrueValue,
        NXOpen.BasePart.CloseModified.CloseModified,
        None,
    )
    expected["documents"].append(document)
(directory / "expected.json").write_text(
    json.dumps(expected, indent=2), encoding="utf-8"
)
print("Created drawing/PMI fixtures: " + str(directory), flush=True)
