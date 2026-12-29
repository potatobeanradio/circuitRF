// A layout alone, as a 3D view that places it and nothing else would build it: the side view's picture and the bond-wire check read one.
//
// Framework-free.

using CircuitRF.Design.ThreeD;
using CircuitRF.WBond;

namespace CircuitRF.Design.Layout;

public static class LayoutIn3d
{
    /// <summary>What every name in the result starts with, and a slash.</summary>
    public const string Root = "LayoutAlone";

    /// <param name="view">The layout as it is now. It is read on the calling thread and must not change meanwhile.</param>
    /// <param name="wires">Its bond wires as they are now; null reads the <c>.wBond</c> beside it.</param>
    /// <param name="technology">Its technology as it is now; null reads it from its file. <paramref name="cache"/> then holds it for that file.</param>
    public static C3dElaboration Elaborate(string clayPath, LayoutView view, WBondDesign? wires, string? workspaceCws, Technology? technology = null,
                                           TechnologyCache? cache = null, CancellationToken cancel = default)
    {
        string clay = Path.GetFullPath(clayPath);
        cache ??= new TechnologyCache();
        if (technology is not null && TechnologyResolver.ResolveForDocument(view.TechRef, clay, workspaceCws, cache).Resolution.ResolvedPath is { } techPath)
            cache.SetLive(techPath, technology);
        var elaborator = new C3dElaborator(cache)
        {
            LayoutsInMemory = new Dictionary<string, LayoutView> { [clay] = view },
            WiresInMemory = wires is null ? null : new Dictionary<string, WBondDesign> { [clay] = wires },
            LayoutFiles = new HashSet<string> { clay },
        };
        var document = new C3dDocument
        {
            DbuPerMicron = view.DbuPerMicron,
            Instances = [new C3dInstance { Name = Root, CellRef = clay, View = C3dInstanceView.Layout }],
        };
        return elaborator.Elaborate(document, Path.Combine(Path.GetDirectoryName(clay)!, "side.c3d"), workspaceCws,
                                    new C3dElaborationOptions { PadsOptional = true, Cancellation = cancel });
    }
}
