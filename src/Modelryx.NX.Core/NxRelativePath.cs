namespace Modelryx.NX.Core;

/// <summary>Validates paths carried between NX's Windows host and other worker environments.</summary>
public static class NxRelativePath
{
    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value[0] is '/' or '\\' || Path.IsPathRooted(value))
            throw new InvalidDataException("NX path must be relative.");
        var parts = value.Replace('\\', '/').Split('/');
        foreach (var part in parts)
        {
            if (part.Length == 0 || part is "." or ".." || part.EndsWith(' ') || part.EndsWith('.') ||
                part.Any(c => char.IsControl(c) || "<>:\"|?*".Contains(c)) ||
                ReservedNames.Contains(part.Split('.')[0]))
                throw new InvalidDataException("NX path contains an invalid or non-portable component.");
        }
        return Path.Combine(parts);
    }
}

