namespace Modelryx.NX.Core;

public static class WorkspacePathGuard
{
    // Call immediately before accessing the file. This detects existing links, but is not an
    // atomic defence against another process replacing a path after the check.
    public static void RejectLinks(string workspace, string path)
    {
        var root = Path.GetFullPath(workspace).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var full = Path.GetFullPath(path);
        var prefix = root + Path.DirectorySeparatorChar;
        if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("NX workspace path escapes its workspace.");
        Check(root);
        var current = root;
        foreach (var part in Path.GetRelativePath(root, full).Split(Path.DirectorySeparatorChar))
        {
            current = Path.Combine(current, part);
            Check(current);
        }
    }

    private static void Check(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("NX workspace paths cannot contain filesystem links.");
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
    }
}

