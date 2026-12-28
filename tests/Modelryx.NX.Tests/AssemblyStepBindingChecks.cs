using System.Text;
using System.Text.Json.Nodes;
using Modelryx.NX.Core;

internal static class AssemblyStepBindingChecks
{
    public static void Run(JsonObject navigation, JsonObject source, string directory)
    {
        var native = (JsonObject)navigation.DeepClone();
        var rootId = native["rootOccurrenceId"]!.GetValue<string>();
        native["items"]![0]!["nodeType"] = "assembly";
        var originalNavigation = native.ToJsonString();
        var baseline = (JsonObject)source.DeepClone();
        foreach (var node in baseline["nodes"]!.AsArray()) node!.AsObject().Remove("extras");
        var path = Path.Combine(directory, "assembly-step.glb");
        var tail = new float[] { 0, 0, 0, 1, 0, 0, 0, 1, 0 }.SelectMany(BitConverter.GetBytes).ToArray();
        baseline["buffers"]![0]!.AsObject().Remove("uri");

        void Write(JsonObject document)
        {
            var json = Encoding.UTF8.GetBytes(document.ToJsonString());
            var padded = (json.Length + 3) & ~3;
            using var writer = new BinaryWriter(File.Create(path));
            writer.Write(0x46546c67u); writer.Write(2u); writer.Write((uint)(28 + padded + tail.Length));
            writer.Write((uint)padded); writer.Write(0x4e4f534au); writer.Write(json);
            for (var i = json.Length; i < padded; i++) writer.Write((byte)' ');
            writer.Write((uint)tail.Length); writer.Write(0x004e4942u); writer.Write(tail);
        }
        void Reject(Action<JsonObject> change)
        {
            var document = (JsonObject)baseline.DeepClone(); change(document); Write(document);
            var before = File.ReadAllBytes(path);
            try { NxPreviewBindings.BindAssemblyStepGeometry(native, path); }
            catch (InvalidDataException)
            {
                if (!before.SequenceEqual(File.ReadAllBytes(path)) || native.ToJsonString() != originalNavigation)
                    throw new Exception("Rejected assembly bindings changed original evidence.");
                return;
            }
            throw new Exception("Invalid whole-assembly geometry was accepted.");
        }
        Write(baseline);
        NxPreviewBindings.BindAssemblyStepGeometry(native, path);
        var bound = NxPreviewBindings.Bind(native, path);
        var boundItems = bound["items"]!.AsArray().Where(item => item?["renderOccurrenceIds"] is not null).ToArray();
        if (boundItems.Length != 1 || boundItems[0]!["occurrenceId"]!.GetValue<string>() != rootId ||
            bound["items"]!.AsArray().Count != native["items"]!.AsArray().Count ||
            !File.ReadAllBytes(path).TakeLast(tail.Length).SequenceEqual(tail) || native.ToJsonString() != originalNavigation)
            throw new Exception("Whole-assembly binding must retain native children and binary geometry, binding only the root.");
        NxPreviewBindings.BindAssemblyStepGeometry(native, path); // Already bound root is accepted.
        Reject(doc => doc["nodes"]![0]!["extras"] = JsonNode.Parse("""{"modelryx":{"partId":"prototype:gear","occurrenceId":"occ:1"}}"""));
        Reject(doc => doc["nodes"]![1]!["extras"] = JsonNode.Parse("""{"modelryx":{"partId":"other","occurrenceId":"foreign"}}"""));
        Reject(doc => doc["nodes"]![1]!["extras"] = new JsonArray());
        Reject(doc => doc["nodes"]![0]!["extras"] = JsonNode.Parse("""{"modelryx":{"occurrenceId":123}}"""));
        Reject(doc => doc["nodes"]![1]!["children"] = new JsonArray(0));
        Reject(doc => doc["scenes"]![0]!["nodes"] = new JsonArray(0, 1));
        Reject(doc => doc["scenes"]![0]!["nodes"] = new JsonArray());
        Reject(doc => doc["nodes"]![1]!["mesh"] = 999);
        Reject(doc => { foreach (var node in doc["nodes"]!.AsArray()) node!.AsObject().Remove("mesh"); });
        // Root need not be the first navigation item.
        var reordered = (JsonObject)native.DeepClone();
        var root = reordered["items"]![0]!.DeepClone(); reordered["items"]!.AsArray().RemoveAt(0);
        reordered["items"]!.AsArray().Add(root);
        Write(baseline); NxPreviewBindings.BindAssemblyStepGeometry(reordered, path);
        Console.WriteLine("PASS: whole-assembly STEP root binding, graph rejection and atomic geometry preservation.");
    }
}
