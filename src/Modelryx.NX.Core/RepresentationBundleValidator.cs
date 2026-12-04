using System.IO.Compression;
using System.Text.Json;

namespace Modelryx.NX.Core;

public static class RepresentationBundleValidator
{
    public static int Validate(string path, string role)
    {
        if (role is not ("drawing-representations" or "presentation-representations"))
            throw new InvalidDataException("Unknown representation bundle role.");
        using var archive = ZipFile.OpenRead(path);
        if (archive.Entries.Count is < 1 or > 501) throw new InvalidDataException("Representation bundle inventory exceeds its limits.");
        var files = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        long expanded = 0;
        foreach (var entry in archive.Entries)
        {
            var name = NxRelativePath.Normalize(entry.FullName);
            expanded = checked(expanded + entry.Length);
            if (name != entry.FullName || name.Contains('/') || name.Contains('\\') || entry.Length < 1 ||
                expanded > 536870912 || !files.TryAdd(name, entry) ||
                ((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000 || (entry.ExternalAttributes & 0x400) != 0)
                throw new InvalidDataException("Representation bundle contains unsafe or oversized entries.");
        }
        if (!files.TryGetValue("manifest.json", out var manifest) || manifest.FullName != "manifest.json" || manifest.Length > 4194304)
            throw new InvalidDataException("Representation bundle requires a bounded manifest.");
        try
        {
            using var input = manifest.Open(); using var document = JsonDocument.Parse(input);
            var root = document.RootElement;
            var records = root.GetProperty(role == "drawing-representations" ? "drawings" : "views");
            if (records.ValueKind != JsonValueKind.Array || records.GetArrayLength() > 500)
                throw new InvalidDataException("Invalid representation records.");
            var failures = root.GetProperty("failures");
            if (failures.ValueKind != JsonValueKind.Array || failures.GetArrayLength() > 100)
                throw new InvalidDataException("Invalid representation failures.");
            if (records.GetArrayLength() == 0 && !root.GetProperty("discoveryComplete").GetBoolean())
                throw new InvalidDataException("An empty representation bundle must report completed discovery.");
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "manifest.json" };
            foreach (var record in records.EnumerateArray())
            {
                var name = record.GetProperty("file").GetString()!;
                if (!used.Add(name) || !files.TryGetValue(name, out var entry) || name != entry.FullName || entry.Length > 268435456)
                    throw new InvalidDataException("Representation file is absent, repeated or oversized.");
                using var stream = entry.Open();
                if (role == "drawing-representations")
                {
                    if (!name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) || record.GetProperty("sheetCount").GetInt32() < 1)
                        throw new InvalidDataException("Drawing representation requires sheets and a PDF.");
                    using var reader = new StreamReader(stream);
                    var text = reader.ReadToEnd();
                    if (!text.StartsWith("%PDF-", StringComparison.Ordinal) || !text.TrimEnd().EndsWith("%%EOF", StringComparison.Ordinal))
                        throw new InvalidDataException("Drawing representation PDF is incomplete.");
                }
                else
                {
                    if (string.IsNullOrWhiteSpace(record.GetProperty("viewName").GetString()) ||
                        record.GetProperty("viewType").GetString() is not ("saved" or "exploded"))
                        throw new InvalidDataException("Saved-view camera identity is invalid.");
                    Span<byte> header = new byte[24]; stream.ReadExactly(header);
                    if (!name.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
                        !header[..8].SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ||
                        !header[12..16].SequenceEqual("IHDR"u8) ||
                        System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(header[16..20]) is 0 or > 8192 ||
                        System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(header[20..24]) is 0 or > 8192)
                        throw new InvalidDataException("Saved-view image is invalid or oversized.");
                    var tail = new byte[12];
                    while (true)
                    {
                        var chunk = new byte[8192]; var count = stream.Read(chunk);
                        if (count == 0) break;
                        if (count >= 12) chunk.AsSpan(count - 12, 12).CopyTo(tail);
                        else { tail.AsSpan(count).CopyTo(tail); chunk.AsSpan(0, count).CopyTo(tail.AsSpan(12 - count)); }
                    }
                    if (!tail.AsSpan().SequenceEqual(new byte[] { 0, 0, 0, 0, 73, 69, 78, 68, 174, 66, 96, 130 }))
                        throw new InvalidDataException("Saved-view PNG is incomplete.");
                }
            }
            if (used.Count != files.Count) throw new InvalidDataException("Representation bundle contains unreferenced files.");
            return failures.GetArrayLength();
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or EndOfStreamException)
        { throw new InvalidDataException("Representation manifest or artifact is malformed.", error); }
    }
}
