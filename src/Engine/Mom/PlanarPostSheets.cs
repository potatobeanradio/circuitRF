// BST-6 Part C — a solid post's lateral conduction, as a sheet class on its footprint cells.
//
// A via joining two metal levels over an area is a slab of metal. Its vertical basis carries current UP the post, uniform
// over the footprint, and nothing carries current ACROSS it: on a via-stacked line the post's 16 µm × 3 µm of gold is 28 %
// of the line's conductance and the two-level model left it out (BST-1 §2's DC table: R +40 %). This pass gives the
// footprint cells of the level(s) PlanarMeshSettings.PostSheet names the post's σ·h in parallel with their own sheet —
// a PlanarMeshStack class, which the AC fill (PlanarConductorLoss.SheetTable) and the DC point (PlanarDcSolve) both
// already read. No unknown is added and no geometry moves: a mesh it acts on has the same cells, bases and order.
//
// Who takes it, and why: only a SOLID via between two METAL levels, i.e. a grid vertical basis that is neither a ground
// attachment (its lower terminal is the plane, whose lateral path is not a meshed sheet) nor a wall (PCM-7: a wall carries
// its current on its outline, so its footprint is not a slab). A PMS-3 stacked interior is one sheet standing for the
// levels a post joins and carries no vertical basis there, so its cells take the whole post where a post covers them.
//
// h is the gap between the two levels' metal — the upper level's base less the lower level's top — which is the via
// entry's own height on the shipped technologies; σ is PlanarDcSolve.ViaSigmaFor's, the same lookup the post's vertical
// basis makes. The technology has no plated/hollow flag, so a via is solid here as it already is in its vertical basis.

namespace CircuitRF.Engine.Mom;

/// <summary>BST-6 — applies <see cref="PlanarMeshSettings.PostSheet"/> to a built mesh. See the file header.</summary>
public static class PlanarPostSheets
{
    /// <summary>
    /// The mesh with every footprint cell <paramref name="mode"/> names carrying its post's lateral sheet, and how many
    /// cells took it. <see cref="PlanarPostSheet.None"/>, or a mesh with no solid interior post, returns the mesh itself
    /// (by reference) and 0.
    /// </summary>
    public static (PlanarMesh Mesh, int Cells) Apply(PlanarMesh mesh, PlanarProblem problem, PlanarPostSheet mode)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        ArgumentNullException.ThrowIfNull(problem);
        if (mode == PlanarPostSheet.None) return (mesh, 0);

        // Per cell: the post metal it carries sideways, as Σσt and Σt (a level between two posts can take two).
        var sigmaT = new double[mesh.Cells.Count];
        var thick  = new double[mesh.Cells.Count];
        bool any = false;

        void Give(int cell, double sigma, double t)
        {
            var c = mesh.Cells[cell];
            if (c.Film >= 0 || !(sigma > 0) || !(t > 0)) return;   // BST-12: a band element inside a post takes it too
            sigmaT[cell] += sigma * t;
            thick[cell]  += t;
            any = true;
        }

        foreach (var b in mesh.Bases)
        {
            if (b.Direction != PlanarBasisDirection.Z || b.IsWall || b.AttachesToGround) continue;
            double sigma = PlanarDcSolve.ViaSigmaFor(problem, b, mesh.Cells[b.CellA]);
            double h = PostHeightM(problem, b.LayerIndex, b.LayerIndex + 1);
            switch (mode)
            {
                case PlanarPostSheet.Lower: Give(b.CellA, sigma, h); break;
                case PlanarPostSheet.Upper: Give(b.CellB, sigma, h); break;
                default: Give(b.CellA, sigma, 0.5 * h); Give(b.CellB, sigma, 0.5 * h); break;
            }
        }

        // PMS-3 — a stacked interior has no vertical basis; where a post covers its cell, the cell takes the whole post.
        for (int ci = 0; ci < mesh.Cells.Count; ci++)
        {
            var c = mesh.Cells[ci];
            if (c.Stack < 0 || thick[ci] > 0) continue;
            var st = mesh.Stacks[c.Stack];
            foreach (var v in problem.ViaList)
            {
                if (v.ToGround || v.LowerLayerIndex < st.LowerLayerIndex || v.UpperLayerIndex > st.UpperLayerIndex) continue;
                if (!v.Polygons.Any(p => p.Contains(c.CentroidX, c.CentroidY))) continue;
                Give(ci, v.SigmaSm, PostHeightM(problem, v.LowerLayerIndex, v.UpperLayerIndex));
            }
        }
        if (!any) return (mesh, 0);

        // One class per distinct (base class, post metal): a level's own metal is the stack (L, L, L).
        var stacks  = mesh.Stacks.ToList();
        var classOf = new Dictionary<(int Stack, int Level, double SigmaT, double T), int>();
        var cells   = mesh.Cells.ToArray();
        int n = 0;
        for (int ci = 0; ci < cells.Length; ci++)
        {
            if (!(thick[ci] > 0)) continue;
            var c = cells[ci];
            var key = (c.Stack, c.Stack >= 0 ? -1 : c.LayerIndex, sigmaT[ci], thick[ci]);
            if (!classOf.TryGetValue(key, out int k))
            {
                var baseStack = c.Stack >= 0 ? mesh.Stacks[c.Stack]
                                             : new PlanarMeshStack(c.LayerIndex, c.LayerIndex, c.LayerIndex);
                k = stacks.Count;
                stacks.Add(baseStack with { PostSigmaSm = sigmaT[ci] / thick[ci], PostThicknessM = thick[ci] });
                classOf[key] = k;
            }
            cells[ci] = c with { Stack = k };
            n++;
        }
        return (mesh with { Cells = cells, Stacks = stacks }, n);
    }

    /// <summary>
    /// The height of the post between two levels: the upper level's metal base less the lower level's metal top, or the
    /// distance between the two sheets where the stackup puts them in contact.
    /// </summary>
    public static double PostHeightM(PlanarProblem problem, int lower, int upper)
    {
        double zLo = problem.LevelZ(lower), zHi = problem.LevelZ(upper) - (problem.Layers[upper].Faces?.BelowM ?? 0);
        double gap = zHi - (zLo + (problem.Layers[lower].Faces?.AboveM ?? Math.Max(0, problem.Layers[lower].ThicknessM)));
        // a bridge lifted beside thick metal: its post ends at the bridge's top face (PlanarThickProblem.StandsBeside)
        if (gap <= 0 && problem.Layers[lower].Faces is { } below && problem.Layers[upper].Faces is { BesideBelow: true } own
            && problem.LevelZ(upper) + own.AboveM - (zLo + below.AboveM) is > 0 and var up) return up;
        return gap > 0 ? gap : Math.Max(0, zHi - zLo);
    }
}
