// The thermal writer's precedence cuts, done in the plane where they can be: an upright prism (a box, a z-extruded polygon)
// cut by upright prisms is, band by band in z, a polygon difference. Gmsh's OpenCASCADE BooleanDifference of a board's
// laminate slab against its pours and the effective blocks over it took minutes per slab on a real board; the same cut as
// polygons is milliseconds, and leaves Gmsh only the cuts a prism cannot state (a via's cylinder, a void, a kernel solid).

using Clipper2Lib;
using CircuitRF.Engine.Em3d;

namespace CircuitRF.Design.Em3d;

/// <summary>
/// Plans which precedence cuts are made as polygon differences before Gmsh sees the solids, and what each cut solid becomes:
/// a stack of z-bands, each a set of polygons with holes, extruded. A solid is processed after every solid that outranks it,
/// and a tool subtracts the pieces it was itself cut to — so where two cut solids meet, both are written from the same
/// integer vertices and coincide exactly. <c>A − (B − C) − C = A − B − C</c> when C outranks B and B outranks A, so cutting
/// with the pieces is the same solid as cutting with the original.
/// </summary>
internal static class GmshPrismCuts
{
    /// <summary>Integer units per metre: a nanometre, the layout's own grid, so a drawn vertex is exact.</summary>
    private const double Scale = 1e9;

    /// <summary>Heights within this of each other are one height, metres.</summary>
    private const double ZTol = 1e-10;

    /// <summary>A piece smaller than this (nm²) is a sliver left by a tool's edge on the target's: dropped.</summary>
    private const double SliverNm2 = 1000;

    /// <summary>One band of a solid: its height range and its footprint there (NonZero).</summary>
    public sealed record Band(double Z0, double Z1, Paths64 Area);

    /// <summary>Test seam: true makes every cut Gmsh's again, so a test can solve one model both ways. Per async flow, so a
    /// test running beside it is untouched.</summary>
    internal static readonly AsyncLocal<bool> Off = new();

    /// <summary>A solid's plan: its bands, and whether they replace the primitive (Cut) or only describe it as a tool.</summary>
    public sealed record Plan(IReadOnlyList<Band> Bands, bool Cut, IReadOnlySet<int> Handled);

    /// <summary>
    /// For each solid, its plan, or null when it is no upright prism. <paramref name="toolsOf"/> gives the solids that
    /// outrank and may overlap solid i (the writer's own list); <paramref name="outranks"/> orders them.
    /// </summary>
    public static Plan?[] Make(IReadOnlyList<Em3dSolid> solids, Func<int, IReadOnlyList<int>> toolsOf, Comparison<int> outranks)
    {
        var plans = new Plan?[solids.Count];
        if (Off.Value) return plans;
        var order = Enumerable.Range(0, solids.Count).ToList();
        order.Sort((a, b) => outranks(b, a));                 // the highest-ranked first: every tool is planned before its targets
        foreach (int i in order)
        {
            if (Prism(solids[i].Primitive) is not { } me) continue;
            var tools = toolsOf(i).Where(j => plans[j] is not null).ToList();
            var bandsOf = tools.SelectMany(j => plans[j]!.Bands.Where(b => b.Z1 > me.Z0 + ZTol && b.Z0 < me.Z1 - ZTol)).ToList();
            if (bandsOf.Count == 0) { plans[i] = new Plan([me], false, new HashSet<int>()); continue; }

            var levels = new List<double> { me.Z0, me.Z1 };
            foreach (var b in bandsOf)
            {
                if (b.Z0 > me.Z0 + ZTol && b.Z0 < me.Z1 - ZTol) levels.Add(b.Z0);
                if (b.Z1 > me.Z0 + ZTol && b.Z1 < me.Z1 - ZTol) levels.Add(b.Z1);
            }
            levels.Sort();
            var cuts = new List<double> { levels[0] };
            foreach (double z in levels.Skip(1)) if (z - cuts[^1] > ZTol) cuts.Add(z);

            var bands = new List<Band>();
            List<Band>? lastCover = null;
            for (int k = 0; k + 1 < cuts.Count; k++)
            {
                double za = cuts[k], zb = cuts[k + 1];
                var cover = bandsOf.Where(b => b.Z0 <= za + ZTol && b.Z1 >= zb - ZTol).ToList();
                // a band under the same tools as the one below it is the same polygons: one taller band
                if (lastCover is not null && bands.Count > 0 && cover.Count == lastCover.Count && cover.All(lastCover.Contains))
                {
                    bands[^1] = bands[^1] with { Z1 = zb };
                    continue;
                }
                lastCover = cover;
                var area = cover.Count == 0 ? me.Area
                         : Clipper.Difference(me.Area, new Paths64(cover.SelectMany(b => b.Area)), FillRule.NonZero);
                bands.Add(new Band(za, zb, Clean(area)));
            }
            // cut to nothing: today's path, which says what it always said
            if (bands.All(b => b.Area.Count == 0)) continue;
            plans[i] = new Plan([.. bands.Where(b => b.Area.Count > 0)], true, new HashSet<int>(tools));
        }
        return plans;
    }

    /// <summary>The band's footprint as outlines with their holes, metres: one extrusion each.</summary>
    public static IEnumerable<Em3dExtrudedPolygon> Pieces(Band band)
    {
        var tree = new PolyTree64();
        var clipper = new Clipper64();
        clipper.AddSubject(band.Area);
        clipper.Execute(ClipType.Union, FillRule.NonZero, tree);
        foreach (var outer in Outers(tree))
            yield return new Em3dExtrudedPolygon(Ring(outer.Polygon!), [.. Enumerable.Range(0, outer.Count).Select(k => Ring(outer[k].Polygon!))],
                                                band.Z0, band.Z1);
    }

    private static IEnumerable<PolyPath64> Outers(PolyPath64 node)
    {
        for (int k = 0; k < node.Count; k++)
        {
            var child = node[k];
            if (!child.IsHole) yield return child;
            for (int h = 0; h < child.Count; h++)
                foreach (var nested in Outers(child[h])) yield return nested;
        }
    }

    private static IReadOnlyList<Point2> Ring(Path64 p) => [.. p.Select(q => new Point2(q.X / Scale, q.Y / Scale))];

    private static Paths64 Clean(Paths64 area)
        => Clipper.Union(new Paths64(area.Where(p => Math.Abs(Clipper.Area(p)) >= SliverNm2)), FillRule.NonZero);

    private static Band? Prism(Em3dPrimitive p) => p switch
    {
        Em3dBox b when b.Max.Z > b.Min.Z => new Band(b.Min.Z, b.Max.Z,
            [[P(b.Min.X, b.Min.Y), P(b.Max.X, b.Min.Y), P(b.Max.X, b.Max.Y), P(b.Min.X, b.Max.Y)]]),
        Em3dExtrudedPolygon e when e.ZTop > e.ZBottom => new Band(e.ZBottom, e.ZTop,
            Clipper.Union(new Paths64(new[] { e.Outline }.Concat(e.Holes).Select(r => new Path64(r.Select(q => P(q.X, q.Y))))), FillRule.EvenOdd)),
        _ => null,
    };

    private static Point64 P(double x, double y) => new((long)Math.Round(x * Scale), (long)Math.Round(y * Scale));
}
