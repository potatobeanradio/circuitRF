// THE PORT GROWS ITS OWN PATH TO GROUND — the same rule R-fed-1's calibration feed follows.
//
// An internal port's two terminals are the metal and the ground plane, so SOMETHING has to carry
// its current down there: in this kernel only a vertical (via) basis does, and with no via under the
// port there is nothing for the excitation to drive. PlanarPorts refuses that by name, which is
// correct and is also a chore — what is missing is one cell of geometry, and a user who wants a port
// "inside the metal, referenced to ground" is not asking a different question just because they have
// not drawn the via yet.
//
// So the solver builds it, BEFORE meshing, and the three rules are the feed extension's own:
//
//   * A DRAWN VIA ALWAYS WINS. This only fills in where the artwork has none — it never widens,
//     moves or replaces one, and it never touches a conductor polygon at all.
//   * WHAT IT BUILT IS REPORTED, by port number and by size, because the path is real metal and its
//     inductance is in the answer. A via that appears in a result and nowhere in the drawing is
//     exactly the kind of thing a user must not have to discover.
//   * NOTHING IS INVENTED WITHOUT A SIZE. The width comes from the caller (the technology's own
//     default via size), and a port that names no width is left to the refusal instead — a headless
//     caller with no technology to ask does not get a via of some plausible-looking default.
//
// HOW BIG IS IT, AND WHY NOT A MESH CELL. The path is a SQUARE of the technology's own default via
// drill, centred on the port's label — 0.305 mm on the shipped PCB starter (a 12 mil drill), 60 µm
// on the MMIC one. A mesh cell is the obvious candidate and is the wrong one: this via's inductance
// is part of the port's answer, so sizing it from the mesh would make the answer a function of
// Cells per wavelength, and refining the mesh — the one thing a user does to CONVERGE a result —
// would move it for a reason that has nothing to do with convergence. A process dimension does not
// move, and it is the via that board would really have. (It typically MESHES to about one cell,
// because its own four edges are hard gridlines; that is a consequence, not the definition.)
//
// The problem reaches the mesher BY REFERENCE when nothing was grown (Assert.Same is the gate), so a
// board that draws its own vias is bit-identical to before this existed.

namespace CircuitRF.Engine.Mom;

/// <summary>One path this step created, for the report.</summary>
/// <param name="PortNumber">The port it was grown for.</param>
/// <param name="WidthM">The side of the square footprint.</param>
/// <param name="LayerIndex">The conductor level it attaches to.</param>
/// <param name="OtherLayerIndex">LVP-1 — for a port between two levels, the other level the via joins; null for a path to
/// the ground plane.</param>
public readonly record struct PlanarGrownGroundPath(int PortNumber, double WidthM, int LayerIndex, int? OtherLayerIndex = null);

public static class PlanarGroundPath
{
    /// <summary>
    /// Adds a via to the ground plane under every <see cref="PlanarPortKind.Internal"/> port that
    /// has none and that names a width. Returns the same problem instance when nothing was grown.
    /// </summary>
    public static (PlanarProblem Problem, IReadOnlyList<PlanarGrownGroundPath> Grown, IReadOnlyList<string> Notes)
        Extend(PlanarProblem problem, IReadOnlyList<PlanarPort> ports)
    {
        ArgumentNullException.ThrowIfNull(problem);
        ArgumentNullException.ThrowIfNull(ports);

        List<PlanarVia>? added = null;
        Dictionary<int, List<PlanarPolygon>>? barrels = null;   // LVP-2 — a grown chain's footprint on the levels it passes
        var grown = new List<PlanarGrownGroundPath>();
        var notes = new List<string>();

        foreach (var port in ports)
        {
            if (port.Kind != PlanarPortKind.Internal) continue;
            if (port.GroundPathWidthM is not { } w || !(w > 0)) continue;

            // LVP-1 — a port between two levels grows the via BETWEEN them, on the same three rules: a drawn via joining
            // that pair at the label wins, the width is the caller's (the technology's default via), and it is reported.
            // LVP-2 — between levels that are not adjacent it is a CHAIN, as the extractor builds a drawn via spanning
            // several levels: one via per gap, and the barrel's own cross-section on each level it passes.
            if (port.IsBetweenLevels)
            {
                int lo = Math.Min(port.LayerIndex!.Value, port.NegativeLayerIndex!.Value);
                int hi = Math.Max(port.LayerIndex!.Value, port.NegativeLayerIndex!.Value);
                if (lo < 0 || hi >= problem.Layers.Count) continue;
                bool any = false;
                for (int i = lo; i < hi; i++)
                {
                    if (CoveredByAVia(problem, i, i + 1, port.Location)) continue;
                    added ??= [.. problem.ViaList];
                    added.Add(new PlanarVia(i, i + 1, [Square(port.Location, w)], problem.Layers[port.LayerIndex!.Value].SigmaSm));
                    any = true;
                }
                if (!any) continue;
                for (int i = lo + 1; i < hi; i++)
                {
                    barrels ??= new Dictionary<int, List<PlanarPolygon>>();
                    if (!barrels.TryGetValue(i, out var list)) barrels[i] = list = [];
                    list.Add(Square(port.Location, w));
                }
                grown.Add(new PlanarGrownGroundPath(port.Number, w, port.LayerIndex!.Value, port.NegativeLayerIndex));
                continue;
            }

            if (CoveredByAGroundVia(problem, port.Location)) continue;

            // WHICH LEVEL the path attaches to. An explicit one is honoured as given; otherwise the
            // levels whose metal is actually under the point are the candidates, and more than one
            // is left to PlanarPorts' own ambiguity refusal rather than resolved by a guess here.
            int? level = port.LayerIndex ?? SoleLevelUnder(problem, port.Location);
            if (level is not { } li) continue;

            double h = 0.5 * w;
            var foot = new PlanarPolygon([
                new EmPoint(port.Location.X - h, port.Location.Y - h),
                new EmPoint(port.Location.X + h, port.Location.Y - h),
                new EmPoint(port.Location.X + h, port.Location.Y + h),
                new EmPoint(port.Location.X - h, port.Location.Y + h)]);

            added ??= [.. problem.ViaList];
            added.Add(new PlanarVia(PlanarVia.GroundTerminal, li, [foot],
                                    problem.Layers[li].SigmaSm));
            grown.Add(new PlanarGrownGroundPath(port.Number, w, li));
        }

        if (added is null) return (problem, grown, notes);

        foreach (var g in grown)
            if (g.OtherLayerIndex is { } other)
            {
                int lo = Math.Min(g.LayerIndex, other), hi = Math.Max(g.LayerIndex, other);
                string through = hi - lo == 1 ? "" :
                    " passing through " + string.Join(" and ", Enumerable.Range(lo + 1, hi - lo - 1)
                        .Select(i => $"'{problem.Layers[i].Name}'")) + " with its own cross-section there,";
                notes.Add(
                    $"Port {g.PortNumber} is a port between '{problem.Layers[g.LayerIndex].Name}' and " +
                    $"'{problem.Layers[other].Name}' and the artwork has no via joining them under it, so one was built " +
                    $"for it: a {SurfaceMesher.Eng(g.WidthM)}m square between the two levels,{through} the size this " +
                    "technology's own vias are. The port is the gap in that via at the port's own level, and the via's " +
                    "inductance is part of what the port sees. Draw a via yourself where you want a different size or " +
                    "shape, and the port stands on yours.");
            }
            else
            notes.Add(
                $"Port {g.PortNumber} is an internal port and the artwork has no via to the " +
                $"ground plane under it, so one was built for it: a " +
                $"{SurfaceMesher.Eng(g.WidthM)}m square from '{problem.Layers[g.LayerIndex].Name}' " +
                "down to the plane, the size this technology's own vias are. It is REAL metal in " +
                "the solve and its inductance is part of what this port sees — a port to ground has " +
                "to get there somehow. Draw a via yourself where you want a different size or shape, " +
                "and it is used instead of this one.");

        if (barrels is null) return (problem with { Vias = added }, grown, notes);
        var layers = problem.Layers.Select((l, i) => barrels.TryGetValue(i, out var extra)
            ? l with { Polygons = [.. l.Polygons, .. extra] } : l).ToList();
        return (problem with { Vias = added, Layers = layers }, grown, notes);
    }

    /// <summary>The square footprint a grown path takes, centred on the port.</summary>
    internal static PlanarPolygon Square(EmPoint at, double w)
    {
        double h = 0.5 * w;
        return new PlanarPolygon([
            new EmPoint(at.X - h, at.Y - h), new EmPoint(at.X + h, at.Y - h),
            new EmPoint(at.X + h, at.Y + h), new EmPoint(at.X - h, at.Y + h)]);
    }

    /// <summary>
    /// <b>LVP-1 R-lvp1-4 — the levels whose metal a vertical path from <paramref name="fromLevel"/> down to the ground plane
    /// would pass through</b>, lowest first. A path to the plane is a ground attachment, which nothing joins to the metal it
    /// crosses: its current would run through that metal without touching it. Overlap is asked of the footprint's corners
    /// and centre against each polygon, and of each polygon's vertices against the footprint.
    /// </summary>
    public static IReadOnlyList<int> LevelsCrossedToGround(PlanarProblem problem, PlanarPolygon footprint, int fromLevel)
    {
        ArgumentNullException.ThrowIfNull(problem);
        ArgumentNullException.ThrowIfNull(footprint);
        var found = new List<int>();
        if (fromLevel < 0 || fromLevel >= problem.Layers.Count) return found;
        double zFrom = problem.LevelZ(fromLevel);
        var probe = new List<EmPoint>(footprint.Outer);
        double cx = 0, cy = 0;
        foreach (var v in footprint.Outer) { cx += v.X; cy += v.Y; }
        if (footprint.Outer.Count > 0) probe.Add(new EmPoint(cx / footprint.Outer.Count, cy / footprint.Outer.Count));
        // A corner exactly on a neighbour's edge is not an overlap: pull every probe a part in 10⁶ toward the centre.
        var c = probe[^1];
        for (int i = 0; i < probe.Count - 1; i++)
            probe[i] = new EmPoint(probe[i].X + 1e-6 * (c.X - probe[i].X), probe[i].Y + 1e-6 * (c.Y - probe[i].Y));

        for (int li = 0; li < problem.Layers.Count; li++)
        {
            if (li == fromLevel || !(problem.LevelZ(li) < zFrom)) continue;
            bool hit = false;
            foreach (var poly in problem.Layers[li].Polygons)
            {
                if (probe.Any(q => poly.Contains(q.X, q.Y)) ||
                    poly.Outer.Any(v => footprint.Contains(v.X, v.Y)))
                { hit = true; break; }
            }
            if (hit) found.Add(li);
        }
        found.Sort((a, b) => problem.LevelZ(a).CompareTo(problem.LevelZ(b)));
        return found;
    }

    /// <summary>LVP-1 — whether a drawn (or already grown) via joining exactly <paramref name="lo"/> and
    /// <paramref name="hi"/> covers the point.</summary>
    internal static bool CoveredByAVia(PlanarProblem problem, int lo, int hi, EmPoint at)
    {
        foreach (var via in problem.ViaList)
        {
            if (via.ToGround || via.LowerLayerIndex != lo || via.UpperLayerIndex != hi) continue;
            foreach (var poly in via.Polygons)
                if (poly.Contains(at.X, at.Y)) return true;
        }
        return false;
    }

    private static bool CoveredByAGroundVia(PlanarProblem problem, EmPoint at)
    {
        foreach (var via in problem.ViaList)
        {
            if (!via.ToGround) continue;
            foreach (var poly in via.Polygons)
                if (poly.Contains(at.X, at.Y)) return true;
        }
        return false;
    }

    private static int? SoleLevelUnder(PlanarProblem problem, EmPoint at)
    {
        int found = -1;
        for (int li = 0; li < problem.Layers.Count; li++)
            foreach (var poly in problem.Layers[li].Polygons)
                if (poly.Contains(at.X, at.Y))
                {
                    if (found >= 0 && found != li) return null;   // ambiguous — PlanarPorts says so
                    found = li;
                    break;
                }

        return found >= 0 ? found : null;
    }
}
