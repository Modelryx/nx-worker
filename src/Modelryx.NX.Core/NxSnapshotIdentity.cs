namespace Modelryx.NX.Core;

public static class NxSnapshotIdentity
{
    public static void ValidateSourceFilename(NxSnapshot snapshot, string rootPath)
    {
        if (string.IsNullOrWhiteSpace(snapshot.SourceFilename) ||
            !string.Equals(snapshot.SourceFilename, Path.GetFileName(rootPath), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("NX snapshot source filename does not match the declared root document.");
    }
}

