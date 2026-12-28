using System.IO.Compression;
using System.Text.Json.Nodes;

namespace Modelryx.NX.Core;

public static class NxComponentBundlePublisher
{
    // The converter accepts relative directories; the public server contract requires flat ZIPs.
    public static void Write(string source, string destination)
    {
        NxComponentBundleValidator.Validate(source);
        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var input = ZipFile.OpenRead(source))
            using (var output = ZipFile.Open(temporary, ZipArchiveMode.Create))
            {
                var entries = input.Entries.ToDictionary(entry => entry.FullName, StringComparer.OrdinalIgnoreCase);
                JsonObject manifest;
                using (var stream = input.GetEntry("manifest.json")!.Open())
                    manifest = JsonNode.Parse(stream)!.AsObject();
                var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var item in manifest["components"]!.AsArray())
                {
                    var original = item!["file"]!.GetValue<string>();
                    if (!files.TryGetValue(original, out var flat))
                    {
                        flat = $"component-{files.Count + 1:D4}.step";
                        files.Add(original, flat);
                        using var from = entries[original].Open();
                        using var to = output.CreateEntry(flat, CompressionLevel.Optimal).Open();
                        from.CopyTo(to);
                    }
                    item["file"] = flat;
                }
                using var writer = new StreamWriter(output.CreateEntry("manifest.json").Open());
                writer.Write(manifest.ToJsonString());
            }
            NxComponentBundleValidator.Validate(temporary);
            File.Move(temporary, destination, overwrite: false);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
