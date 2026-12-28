using System.IO.Compression;
using System.Text.Json.Nodes;

namespace Modelryx.NX.Core;

// 
public static class NxComponentBundleValidator
{
    public static IReadOnlySet<string> Validate(string path)
    {
        try { return ValidateCore(path); }
        catch (Exception error) when (error is System.Text.Json.JsonException or InvalidOperationException or FormatException or OverflowException)
        { throw new InvalidDataException("Component bundle manifest is malformed.", error); }
    }

    private static IReadOnlySet<string> ValidateCore(string path)
    {
        using var archive = ZipFile.OpenRead(path);
        if (archive.Entries.Count is < 2 or > 501)
            throw new InvalidDataException("Component bundle has an invalid entry count.");
        var files = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        foreach (var entry in archive.Entries)
        {
            var name = NxRelativePath.Normalize(entry.FullName).Replace('\\', '/');
            total = checked(total + entry.Length);
            if (name != entry.FullName || !files.TryAdd(name, entry) || entry.Length == 0 || total > 2L * 1024 * 1024 * 1024 ||
                ((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000 || (entry.ExternalAttributes & 0x400) != 0 ||
                (name != "manifest.json" && !name.EndsWith(".step", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("Component bundle inventory is invalid or exceeds its limits.");
        }
        if (!files.TryGetValue("manifest.json", out var manifest) || manifest.Length > 4 * 1024 * 1024)
            throw new InvalidDataException("Component bundle requires a bounded manifest.json.");
        using var input = manifest.Open();
        var document = JsonNode.Parse(input)?.AsObject() ?? throw new InvalidDataException("Component manifest is empty.");
        if (document["geometryUnits"]?.GetValue<string>() != "millimeter" || document["components"] is not JsonArray components ||
            components.Count is < 1 or > 10000)
            throw new InvalidDataException("Component bundle requires explicit millimeter geometry and component records.");
        var identities = new HashSet<string>(StringComparer.Ordinal);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "manifest.json" };
        foreach (var component in components)
        {
            if (component is not JsonObject item || string.IsNullOrWhiteSpace(item["partId"]?.GetValue<string>()) ||
                item["occurrenceId"]?.GetValue<string>() is not { Length: > 0 } id || string.IsNullOrWhiteSpace(id) || !identities.Add(id) ||
                item["transformUnits"]?.GetValue<string>() != "millimeter" || item["nodeType"]?.GetValue<string>() is not ("part" or "assembly") ||
                item["transform"] is not JsonArray transform || transform.Count != 16 ||
                transform.Any(cell => cell is not JsonValue value || !value.TryGetValue<double>(out var number) || !double.IsFinite(number)))
                throw new InvalidDataException("Component identity or world transform is invalid.");
            if (transform[12]!.GetValue<double>() != 0 || transform[13]!.GetValue<double>() != 0 ||
                transform[14]!.GetValue<double>() != 0 || transform[15]!.GetValue<double>() != 1)
                throw new InvalidDataException("Component transform must be affine.");
            var file = NxRelativePath.Normalize(item["file"]?.GetValue<string>() ?? "").Replace('\\', '/');
            if (item["color"] is { } color && (color is not JsonArray rgba || rgba.Count is not (3 or 4) ||
                    rgba.Any(cell => cell is not JsonValue value || !value.TryGetValue<double>(out var number) || !double.IsFinite(number) || number < 0 || number > 1)))
                throw new InvalidDataException("Component appearance must contain normalized finite RGB or RGBA values.");
            if (file == "manifest.json" || !files.ContainsKey(file))
                throw new InvalidDataException("Component geometry is missing from its bundle.");
            if (used.Add(file)) ValidateStepEntry(files[file]);
        }
        if (used.Count != files.Count) throw new InvalidDataException("Component bundle contains unreferenced geometry.");
        return identities;
    }

    private static void ValidateStepEntry(ZipArchiveEntry entry)
    {
        using var reader = new StreamReader(entry.Open());
        var buffer = new char[8192];
        var head = new System.Text.StringBuilder();
        var tail = "";
        int count;
        while ((count = reader.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (head.Length < 1024 * 1024) head.Append(buffer, 0, Math.Min(count, 1024 * 1024 - head.Length));
            tail += new string(buffer, 0, count);
            if (tail.Length > 8192) tail = tail[^8192..];
        }
        var text = head.ToString().TrimStart('\uFEFF', ' ', '\r', '\n', '\t');
        if (!text.StartsWith("ISO-10303-21;", StringComparison.OrdinalIgnoreCase) ||
            !text.Contains("HEADER;", StringComparison.OrdinalIgnoreCase) || !text.Contains("DATA;", StringComparison.OrdinalIgnoreCase) ||
            !tail.TrimEnd().EndsWith("END-ISO-10303-21;", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Component STEP geometry is invalid or incomplete.");
    }
}

