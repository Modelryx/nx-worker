#if MODELRYX_NXOPEN
using NXOpen;
using Modelryx.NX.Core;

namespace Modelryx.NX.Adapter;

internal sealed class NxPackageLoadScope : IDisposable
{
    private readonly LoadOptions options;
    private readonly LoadOptions.LoadMethod method;
    private readonly string[] directories;
    private readonly bool[] recursive;

    public NxPackageLoadScope(Session session, string workspace)
    {
        options = session.Parts.LoadOptions;
        method = options.ComponentLoadMethod;
        options.GetSearchDirectories(out directories, out recursive);
        var root = Path.GetFullPath(workspace);
        WorkspacePathGuard.RejectLinks(root, Path.Combine(root, ".nx-load-scope"));
        var search = Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories).Prepend(root).ToArray();
        foreach (var directory in search.Skip(1)) WorkspacePathGuard.RejectLinks(root, directory);
        try
        {
            options.SetSearchDirectories(search, new bool[search.Length]);
            options.ComponentLoadMethod = LoadOptions.LoadMethod.SearchDirectories;
        }
        catch { Dispose(); throw; }
    }

    public void Dispose()
    {
        options.SetSearchDirectories(directories, recursive);
        options.ComponentLoadMethod = method;
    }
}
#endif
