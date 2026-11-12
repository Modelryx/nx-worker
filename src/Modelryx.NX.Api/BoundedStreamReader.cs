using System.Text;

namespace Modelryx.NX.Api;

public sealed record BoundedText(string Text, bool Truncated);

public static class BoundedStreamReader
{
    public static async Task<BoundedText> ReadAsync(TextReader reader, int maxCharacters)
    {
        if (maxCharacters < 1) throw new ArgumentOutOfRangeException(nameof(maxCharacters));
        var result = new StringBuilder(Math.Min(maxCharacters, 4096));
        var buffer = new char[4096];
        var truncated = false;
        int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory())) != 0)
        {
            var take = Math.Min(count, maxCharacters - result.Length);
            if (take > 0) result.Append(buffer, 0, take);
            if (take < count) truncated = true;
        }
        return new BoundedText(result.ToString(), truncated);
    }
}

