namespace Modelryx.NX.Adapter;

internal static class NxAdapterResultFile
{
    public static async Task WriteAsync(string resultPath, string json)
    {
        var directory = Path.GetDirectoryName(resultPath);
        if (string.IsNullOrWhiteSpace(directory))
            throw new InvalidDataException("The result path must have a parent directory.");

        Directory.CreateDirectory(directory);
        var temporaryPath = resultPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temporaryPath, json);
            File.Move(temporaryPath, resultPath, overwrite: false);
        }
        finally
        {
            if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
        }
    }
}
