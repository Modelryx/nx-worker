namespace Modelryx.NX.Api;

public static class NativeCapabilities
{
    public static bool Available(bool adapterAvailable, bool processingEnabled, bool qualified) =>
        adapterAvailable && processingEnabled && qualified;
    public static Dictionary<string, string[]> PreferredOutputs(bool qualified, bool assemblyQualified = false,
        bool drawingQualified = false, bool glbQualified = false, bool drawingPdfEnabled = false,
        bool assemblyGlbQualified = false, bool stepQualified = false, bool assemblyStepQualified = false,
        bool relatedDrawingsQualified = false, bool savedViewsQualified = false, bool assemblyStepGlbQualified = false)
    {
        var outputs = new Dictionary<string, string[]>();
        if (!qualified) return outputs;
        outputs.Add("part", (glbQualified ? new[] { "glb" } : []).Concat(stepQualified ? ["step"] : []).ToArray());
        if (assemblyQualified) outputs.Add("assembly", (assemblyGlbQualified || assemblyStepGlbQualified ? new[] { "glb" } : [])
            .Concat(assemblyGlbQualified ? ["component-geometry"] : [])
            .Concat(assemblyStepQualified ? ["step"] : []).ToArray());
        if (drawingQualified) outputs.Add("drawing", drawingPdfEnabled ? ["drawing-pdf"] : []);
        foreach (var kind in new[] { "part", "assembly" }.Where(outputs.ContainsKey))
            outputs[kind] = outputs[kind].Concat(relatedDrawingsQualified && drawingQualified ? new[] { "drawing-representations" } : [])
                .Concat(savedViewsQualified ? new[] { "presentation-representations" } : []).ToArray();
        return outputs;
    }

    public static string[] DocumentKinds(bool qualified) => PreferredOutputs(qualified).Keys.ToArray();
    public static string[] Features(bool qualified) => qualified ? ["metadata-v1", "model-preview-v1"] : [];
    public static string[] OutputRoles(bool qualified, IEnumerable<string>? preferredOutputs = null) => qualified
        ? ["native-snapshot", "part-metadata", "model-preview", .. (preferredOutputs ?? [])] : [];

    public static bool AssemblyGlbAvailable(bool nativeQualified, bool assemblyQualified,
        bool enabled, bool glbQualified, bool developmentAllowed) => enabled &&
        (nativeQualified ? assemblyQualified && glbQualified : developmentAllowed);

    public static bool AssemblyStepGlbAvailable(bool nativeQualified, bool assemblyQualified,
        bool enabled, bool stepQualified, bool fallbackQualified, bool developmentAllowed) => enabled &&
        (nativeQualified ? assemblyQualified && stepQualified && fallbackQualified : developmentAllowed);

    // Development capabilities never make the host ready or alter the production capability set.
    // Assembly metadata/navigation is advertised here; optional component-bundle GLB conversion
    // is gated separately by job-processing configuration and converter capabilities.
    public static bool DevelopmentAvailable(bool adapterAvailable, bool processingEnabled,
        bool allowUnqualifiedAdapter, bool qualified) =>
        adapterAvailable && processingEnabled && allowUnqualifiedAdapter && !qualified;
    public static string[] DevelopmentDocumentKinds(bool available, bool drawings = false) => !available ? []
        : drawings ? ["part", "assembly", "drawing"] : ["part", "assembly"];
    public static string[] DevelopmentFeatures(bool available, bool drawings = false) => !available ? []
        : new[] { "metadata-v1", "model-preview-v1", "assembly-occurrences-v1", "dependency-discovery-v1" }
            .Concat(drawings ? ["drawing-metadata-v1"] : Array.Empty<string>()).ToArray();
}

