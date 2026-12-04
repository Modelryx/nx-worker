namespace Modelryx.NX.Core;

public static class NxDerivedArtifactValidator
{
    private const int TailWindowBytes = 8192;
    private const int HeadWindowCharacters = 1024 * 1024;
    private const int MaxGlbJsonBytes = 16 * 1024 * 1024;

    public static void ValidateExtension(string role, string path, bool allowBinaryParasolid = true)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        var valid = role.ToLowerInvariant() switch
        {
            "step" => extension is ".step" or ".stp",
            "parasolid" => extension == ".x_t" || (allowBinaryParasolid && extension == ".x_b"),
            "glb" => extension == ".glb",
            "drawing-pdf" => extension == ".pdf",
            "component-bundle" or "drawing-representations" or "presentation-representations" => extension == ".zip",
            _ => false
        };
        if (!valid) throw new InvalidDataException($"NX output '{role}' has an incompatible file extension.");
    }

    public static void ValidateGlb(string path)
    {
        if (!File.Exists(path)) throw new InvalidDataException("NX GLB output is missing.");
        using var stream = File.OpenRead(path);
        using var reader = new BinaryReader(stream);
        if (stream.Length < 20 || stream.Length > uint.MaxValue || reader.ReadUInt32() != 0x46546C67 ||
            reader.ReadUInt32() != 2 || reader.ReadUInt32() != stream.Length)
            throw new InvalidDataException("NX GLB header or declared length is invalid.");
        var first = true;
        var binarySeen = false;
        while (stream.Position < stream.Length)
        {
            if (stream.Length - stream.Position < 8) throw new InvalidDataException("NX GLB chunk header is truncated.");
            var length = reader.ReadUInt32();
            var type = reader.ReadUInt32();
            if (length % 4 != 0 || length > stream.Length - stream.Position)
                throw new InvalidDataException("NX GLB chunk length is invalid.");
            if (first)
            {
                if (type != 0x4E4F534A || length == 0 || length > MaxGlbJsonBytes)
                    throw new InvalidDataException("NX GLB must begin with a bounded JSON chunk.");
                try
                {
                    using var json = System.Text.Json.JsonDocument.Parse(reader.ReadBytes((int)length));
                    if (json.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object ||
                        !json.RootElement.TryGetProperty("asset", out var asset) ||
                        asset.ValueKind != System.Text.Json.JsonValueKind.Object ||
                        !asset.TryGetProperty("version", out var version) || version.ValueKind != System.Text.Json.JsonValueKind.String ||
                        version.GetString() != "2.0")
                        throw new InvalidDataException("NX GLB JSON must identify glTF version 2.0.");
                }
                catch (System.Text.Json.JsonException error) { throw new InvalidDataException("NX GLB JSON is invalid.", error); }
                first = false;
            }
            else
            {
                if (type == 0x4E4F534A || (type == 0x004E4942 && binarySeen))
                    throw new InvalidDataException("NX GLB has duplicate standard chunks.");
                if (type == 0x004E4942) binarySeen = true;
                stream.Seek(length, SeekOrigin.Current);
            }
        }
    }

    public static void ValidatePdf(string path)
    {
        if (!File.Exists(path)) throw new InvalidDataException("NX PDF output is missing.");
        using var stream = File.OpenRead(path);
        Span<byte> signature = stackalloc byte[8];
        if (stream.Read(signature) != 8 || !signature[..5].SequenceEqual("%PDF-"u8) ||
            signature[5] is < (byte)'0' or > (byte)'9' || signature[6] != (byte)'.' ||
            signature[7] is < (byte)'0' or > (byte)'9')
            throw new InvalidDataException("NX drawing PDF header is invalid.");
        stream.Seek(Math.Max(0, stream.Length - TailWindowBytes), SeekOrigin.Begin);
        using var reader = new StreamReader(stream);
        if (!reader.ReadToEnd().TrimEnd().EndsWith("%%EOF", StringComparison.Ordinal))
            throw new InvalidDataException("NX drawing PDF is incomplete.");
    }

    public static void ValidateStep(string path)
    {
        if (!File.Exists(path)) throw new InvalidDataException("NX STEP output is missing.");
        var extension = Path.GetExtension(path);
        if (!extension.Equals(".step", StringComparison.OrdinalIgnoreCase) &&
            !extension.Equals(".stp", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("NX STEP output must use a .step or .stp extension.");

        var info = new FileInfo(path);
        if (info.Length == 0) throw new InvalidDataException("NX STEP output is empty.");

        using var stream = File.OpenRead(path);
        using var reader = new StreamReader(stream, System.Text.Encoding.UTF8,
            detectEncodingFromByteOrderMarks: true, bufferSize: 4096, leaveOpen: true);
        var header = new System.Text.StringBuilder();
        while (header.Length < 256)
        {
            var character = reader.Read();
            if (character < 0 || character == '\n') break;
            header.Append((char)character);
        }
        if (header.Length == 256) throw new InvalidDataException("NX STEP output header is too long.");
        var first = header.ToString().TrimStart('\uFEFF').Trim();
        if (!string.Equals(first, "ISO-10303-21;", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("NX STEP output has an invalid ISO-10303-21 header.");

        var headBuffer = new char[HeadWindowCharacters];
        var headLength = reader.ReadBlock(headBuffer, 0, headBuffer.Length);
        var head = new string(headBuffer, 0, headLength);
        if (!head.Contains("HEADER;", StringComparison.OrdinalIgnoreCase) ||
            !head.Contains("DATA;", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("NX STEP output has no HEADER or DATA section within the validation window.");

        stream.Seek(Math.Max(0, stream.Length - TailWindowBytes), SeekOrigin.Begin);
        reader.DiscardBufferedData();
        var tail = reader.ReadToEnd();
        if (!tail.Contains("END-ISO-10303-21;", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("NX STEP output is incomplete.");
    }

    public static void ValidateDerivedProvenance(string role, IReadOnlyDictionary<string, string>? provenance)
    {
        if (provenance is null)
            throw new InvalidDataException($"NX derived output '{role}' is missing provenance.");
        Require(provenance, role, "source_role");
        Require(provenance, role, "generator");
    }

    private static void Require(IReadOnlyDictionary<string, string> provenance, string role, string key)
    {
        var matches = provenance.Where(pair => string.Equals(pair.Key, key, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (matches.Length != 1 || string.IsNullOrWhiteSpace(matches[0].Value))
            throw new InvalidDataException($"NX derived output '{role}' has no '{key}' provenance.");
    }
}

