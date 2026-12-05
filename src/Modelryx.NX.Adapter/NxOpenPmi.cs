#if MODELRYX_NXOPEN
using NXOpen;
using NXOpen.Annotations;
using System.Text.Json.Nodes;
using Modelryx.NX.Core;
using Modelryx.NX.Automation;

namespace Modelryx.NX.Adapter;

internal sealed partial class NxOpenSimplePartBackend
{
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
}
#endif
