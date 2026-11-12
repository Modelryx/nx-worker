"""Additional native-only fixture cases, imported by the drawing fixture journal."""

import math

import NXOpen
import NXOpen.Annotations
import NXOpen.Features


def add_advanced_pmi(part, length):
    angular = part.Dimensions.CreatePmiAngularDimensionBuilder(None)
    try:
        angular.Origin.Plane.PlaneMethod = (
            NXOpen.Annotations.PlaneBuilder.PlaneMethodType.XyPlane
        )
        angular.Origin.OriginPoint = NXOpen.Point3d(length * 0.6, length * 0.3, 0.0)
        angular.MeasurementType = NXOpen.Annotations.Dimension.MeasurementTypes.General
        for selection, angle in (
            (angular.FirstAssociativity, 0.0),
            (angular.SecondAssociativity, math.pi / 3.0),
        ):
            end = NXOpen.Point3d(
                length * math.cos(angle), length * math.sin(angle), 0.0
            )
            line = part.Curves.CreateLine(NXOpen.Point3d(0.0, 0.0, 0.0), end)
            selection.SetValue(
                NXOpen.InferSnapType.SnapType.Curve,
                line,
                part.ModelingViews.WorkView,
                NXOpen.Point3d(end.X / 2, end.Y / 2, 0.0),
                None,
                None,
                NXOpen.Point3d(0.0, 0.0, 0.0),
            )
        dimension = angular.Commit()
        dimension.SetName("PMI_QA_ANGLE")
        print(
            "Native angular computed size: " + str(dimension.ComputedSize), flush=True
        )
    finally:
        angular.Destroy()

    block_builder = part.Features.CreateBlockFeatureBuilder(None)
    try:
        block_builder.SetOriginAndLengths(
            NXOpen.Point3d(0.0, 0.0, -length / 4),
            str(length),
            str(length / 2),
            str(length / 4),
        )
        block = block_builder.CommitFeature()
    finally:
        block_builder.Destroy()
    face = block.GetBodies()[0].GetFaces()[0]
    datum = part.Annotations.Datums.CreatePmiDatumFeatureSymbolBuilder(
        NXOpen.Annotations.Datum.Null
    )
    try:
        datum.Origin.Plane.PlaneMethod = (
            NXOpen.Annotations.PlaneBuilder.PlaneMethodType.XyPlane
        )
        datum.Origin.OriginPoint = NXOpen.Point3d(length * 1.5, length, 0.0)
        datum.Letter = "A"
        datum.AssociatedObjects.Nxobjects.Add(face)
        datum.Commit()
    finally:
        datum.Destroy()

    composite = part.Annotations.CreatePmiFeatureControlFrameBuilder(None)
    try:
        composite.Origin.Plane.PlaneMethod = (
            NXOpen.Annotations.PlaneBuilder.PlaneMethodType.XyPlane
        )
        composite.Origin.OriginPoint = NXOpen.Point3d(0.0, length * 2, 0.0)
        composite.Characteristic = (
            NXOpen.Annotations.FeatureControlFrameBuilder.FcfCharacteristic.Position
        )
        composite.FrameStyle = (
            NXOpen.Annotations.FeatureControlFrameBuilder.FcfFrameStyle.CompositeFrame
        )
        composite.AssociatedObjects.Nxobjects.Add(face)
        existing = composite.FeatureControlFrameDataList.GetContents()
        for index, tolerance in enumerate(("0.1", "0.05")):
            frame = (
                existing[index]
                if index < len(existing)
                else part.Annotations.CreateFeatureControlFrameDataBuilder(None)
            )
            frame.ToleranceValue = tolerance
            frame.PrimaryDatumReference.Letter = "A"
            frame.PrimaryDatumReference.MaterialCondition = NXOpen.Annotations.DatumReferenceBuilder.DatumReferenceMaterialCondition.RegardlessOfFeatureSize
            if index >= len(existing):
                composite.FeatureControlFrameDataList.Append(frame)
        composite.Commit()
    finally:
        composite.Destroy()
