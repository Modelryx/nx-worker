using System.Text.Json.Nodes;
using System.Text;

namespace Modelryx.NX.Core;

public static class NxPreviewBindings
{
    // A native or STEP-converted single-part GLB represents that part as a whole. Exporters
    // may not retain NX occurrence IDs, so assign the known root to its mesh nodes only at
    // this boundary. Never infer individual assembly/component identities from geometry.
    public static void BindSinglePartStepGeometry(JsonObject navigation, string glbPath)
    {
        var items = navigation["items"] as JsonArray;
        if (items is null || items.Count != 1 || items[0] is not JsonObject root ||
            root["nodeType"]?.GetValue<string>() != "part" ||
            root["occurrenceId"]?.GetValue<string>() != navigation["rootOccurrenceId"]?.GetValue<string>())
            throw new InvalidDataException("Single-part STEP binding requires exactly one part root.");
        BindWholeModelStepGeometry(navigation, glbPath, root, false);
    }

    // Whole-assembly STEP preserves the selected shape, but does not guarantee component IDs.
    // Bind only the known assembly root; retain the native children as unbound navigation.
    public static void BindAssemblyStepGeometry(JsonObject navigation, string glbPath)
    {
        var rootId = navigation["rootOccurrenceId"]?.GetValue<string>();
        var roots = (navigation["items"] as JsonArray)?.OfType<JsonObject>()
            .Where(item => item["occurrenceId"]?.GetValue<string>() == rootId).ToArray();
        if (roots is not { Length: 1 } || roots[0]["nodeType"]?.GetValue<string>() != "assembly")
            throw new InvalidDataException("Assembly STEP binding requires one assembly root.");
        BindWholeModelStepGeometry(navigation, glbPath, roots[0], true);
    }

    private static void BindWholeModelStepGeometry(JsonObject navigation, string glbPath, JsonObject root, bool assembly)
    {
        var rootId = root["occurrenceId"]!.GetValue<string>();
        var partId = root["partId"]!.GetValue<string>();
        NxDerivedArtifactValidator.ValidateGlb(glbPath);
        var bytes = File.ReadAllBytes(glbPath);
        var jsonLength = checked((int)BitConverter.ToUInt32(bytes, 12));
        var gltf = JsonNode.Parse(bytes.AsSpan(20, jsonLength))!.AsObject();
        var nodes = gltf["nodes"] as JsonArray ?? throw new InvalidDataException("GLB has no nodes.");
        var meshCount = 0;
        var changed = false;
        foreach (var entry in nodes)
        {
            if (entry is not JsonObject node) throw new InvalidDataException("GLB node must be an object.");
            if (!assembly && node["mesh"] is null) continue;
            var extras = node["extras"] as JsonObject;
            if (node["extras"] is not null && extras is null) throw new InvalidDataException("GLB node extras must be an object.");
            if (extras is null) { extras = new JsonObject(); node["extras"] = extras; }
            var metadata = extras["modelryx"] as JsonObject;
            if (extras["modelryx"] is not null && metadata is null) throw new InvalidDataException("GLB modelryx extras must be an object.");
            if (metadata is null) { metadata = new JsonObject(); extras["modelryx"] = metadata; }
            var occurrence = OptionalString(metadata["occurrenceId"]);
            if (occurrence is not null && (occurrence != rootId || OptionalString(metadata["partId"]) != partId))
                throw new InvalidDataException("STEP GLB contains conflicting occurrence identity.");
            if (node["mesh"] is null) continue;
            if (occurrence is null)
            {
                metadata["partId"] = partId;
                metadata["occurrenceId"] = rootId;
                changed = true;
            }
            meshCount++;
        }
        if (meshCount == 0) throw new InvalidDataException("STEP GLB has no mesh nodes to bind.");
        if (!changed) { RequireRootBinding(navigation, glbPath, rootId); return; }
        var json = Encoding.UTF8.GetBytes(gltf.ToJsonString());
        var paddedLength = checked((json.Length + 3) & ~3);
        var tailOffset = checked(20 + jsonLength);
        var resultLength = checked(20 + paddedLength + bytes.Length - tailOffset);
        using var stream = new MemoryStream(resultLength);
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, true))
        {
            writer.Write(0x46546c67u); writer.Write(2u); writer.Write((uint)resultLength);
            writer.Write((uint)paddedLength); writer.Write(0x4e4f534au); writer.Write(json);
            for (var i = json.Length; i < paddedLength; i++) writer.Write((byte)0x20);
            writer.Write(bytes, tailOffset, bytes.Length - tailOffset);
        }
        var temporary = glbPath + ".binding-" + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllBytes(temporary, stream.ToArray());
            NxDerivedArtifactValidator.ValidateGlb(temporary);
            RequireRootBinding(navigation, temporary, rootId);
            File.Move(temporary, glbPath, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static void RequireRootBinding(JsonObject navigation, string glbPath, string rootId)
    {
        var bound = Bind(navigation, glbPath);
        var root = bound["items"]!.AsArray().Single(item => item?["occurrenceId"]?.GetValue<string>() == rootId);
        if (root?["renderOccurrenceIds"] is not JsonArray ids ||
            !ids.Any(id => id?.GetValue<string>() == rootId))
            throw new InvalidDataException("STEP GLB has no active mesh bound to the NX root.");
    }

    // Consume exporter identities only. Names, labels and JSON node positions are never identities.
    // Work on a clone so an invalid graph or conflicting identity cannot leave partial bindings.
    public static JsonObject Bind(JsonObject navigation, string glbPath)
    {
        NxDerivedArtifactValidator.ValidateGlb(glbPath);
        using var stream = File.OpenRead(glbPath);
        using var reader = new BinaryReader(stream);
        stream.Position = 12;
        var length = reader.ReadUInt32();
        reader.ReadUInt32();
        var gltf = JsonNode.Parse(reader.ReadBytes(checked((int)length)))!.AsObject();
        var result = (JsonObject)navigation.DeepClone();
        var items = result["items"]!.AsArray().ToDictionary(
            item => item!["occurrenceId"]!.GetValue<string>(), item => item!.AsObject(), StringComparer.Ordinal);
        foreach (var item in items.Values)
        {
            item.Remove("renderOccurrenceId");
            item.Remove("renderOccurrenceIds");
        }
        if (gltf["nodes"] is not JsonArray nodes || gltf["scenes"] is not JsonArray scenes || scenes.Count == 0)
            return result;
        var scene = scenes[Index(gltf["scene"] ?? JsonValue.Create(0), scenes.Count, "scene")] as JsonObject
            ?? throw new InvalidDataException("GLB scene must be an object.");
        var roots = scene["nodes"] as JsonArray ?? [];
        var meshCount = (gltf["meshes"] as JsonArray)?.Count ?? 0;
        var pending = new Stack<(int Index, string? PartId, string? OccurrenceId)>();
        foreach (var root in roots) pending.Push((Index(root, nodes.Count, "root node"), null, null));
        var visited = new HashSet<int>();
        var bound = new HashSet<string>(StringComparer.Ordinal);
        while (pending.TryPop(out var entry))
        {
            if (!visited.Add(entry.Index))
                throw new InvalidDataException("GLB render graph has a cycle or a node with multiple parents.");
            var node = nodes[entry.Index] as JsonObject
                ?? throw new InvalidDataException("GLB node must be an object.");
            var partId = entry.PartId;
            var occurrenceId = entry.OccurrenceId;
            if (node["extras"] is JsonObject extras && extras["modelryx"] is JsonObject metadata)
            {
                var ownPart = OptionalString(metadata["partId"]);
                var ownOccurrence = OptionalString(metadata["occurrenceId"]);
                if (ownOccurrence is not null && items.TryGetValue(ownOccurrence, out var target) &&
                    ownPart != target["partId"]!.GetValue<string>())
                    throw new InvalidDataException("GLB occurrence identity conflicts with its native prototype key.");
                // Mirror viewer inheritance: a partId defines new metadata even without an occurrenceId.
                if (ownPart is not null) { partId = ownPart; occurrenceId = ownOccurrence; }
            }
            if (node["mesh"] is { } mesh)
            {
                _ = Index(mesh, meshCount, "mesh");
                if (occurrenceId is not null && items.TryGetValue(occurrenceId, out var target) &&
                    partId == target["partId"]!.GetValue<string>())
                {
                    if (target["properties"]?["load_state"]?.GetValue<string>() is "missing" or "unresolved")
                        throw new InvalidDataException("GLB cannot bind an unresolved native occurrence.");
                    bound.Add(occurrenceId);
                }
            }
            if (node["children"] is { } childNodes)
            {
                if (childNodes is not JsonArray children)
                    throw new InvalidDataException("GLB node children must be an array.");
                foreach (var child in children)
                    pending.Push((Index(child, nodes.Count, "child node"), partId, occurrenceId));
            }
        }
        foreach (var occurrenceId in bound)
            items[occurrenceId]["renderOccurrenceIds"] = new JsonArray(JsonValue.Create(occurrenceId));
        return result;
    }

    private static int Index(JsonNode? value, int count, string label)
    {
        if (value is not JsonValue json || !json.TryGetValue<int>(out var index) || index < 0 || index >= count)
            throw new InvalidDataException($"GLB {label} index is invalid.");
        return index;
    }

    private static string? OptionalString(JsonNode? value)
    {
        if (value is null) return null;
        if (value is not JsonValue json || !json.TryGetValue<string>(out var text) || string.IsNullOrWhiteSpace(text))
            throw new InvalidDataException("GLB modelryx identity must be a nonblank string.");
        return text;
    }
}


