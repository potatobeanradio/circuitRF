// BST-11 — the band's own check of each triangulated region before anything is filled
// (brief-bst-11-band-triangulation-overlap.md, RESOLVED.md §BST-11).
//
// PlanarBandMesh.Validate reads a finished mesh and cannot see a region whose triangles overlap another band element or
// spill over a position the band did not take: every basis it is handed may still conform. So the mesher asks three
// things of every region, by name, and sends one that fails back to the grid as it does a failed triangulation:
//   1. every band basis whose shared edge should be a triangle's side IS one of its sides;
//   2. every band basis that joins a grid cell (or a rotated rectangle, or a curved-row trapezoid) lies on one of its faces;
//   3. the region's band elements cover the metal of its removed positions: their total area is that metal's area.

namespace CircuitRF.Engine.Mom;

internal sealed partial class PlanarBandMesher
{
    /// <summary>BST-11 — the round-off a region's band area may stand from its removed metal, as a fraction of that metal,
    /// on top of what the outline snap (R-pcm5b-9) moved. Re-flattened rings are what the metal is read from, so every
    /// other difference is a defect: correct regions measure 1e-14 to 1e-13 on the shipped examples and BST fixtures.</summary>
    public const double RegionAreaTolerance = 1e-9;

    /// <summary>BST-11 spike probe: per region, its band area and removed metal area in µm². Null in every product run.</summary>
    internal static Action<int, int, double, double, double>? AreaProbeForSpike;

    /// <summary>One band basis as <see cref="CheckRegion"/> reads it: side A a band element or a grid cell's ring (in that
    /// order of preference), side B a band element, and the shared edge.</summary>
    internal readonly record struct RegionBasis(PlanarCell? A, EmPoint[]? GridA, PlanarCell B, EmPoint Start, EmPoint End);

    /// <summary>
    /// <b>BST-11 — the three checks of one region</b>, or null when it passes: every basis's shared edge is a side of each
    /// triangle it joins and lies on a face of each quad or grid cell it joins, and the band elements' total area is the
    /// removed metal's, to <see cref="RegionAreaTolerance"/> of it beyond what the outline snap moved
    /// (<paramref name="snapAllowanceUm2"/>). Areas in µm².
    /// </summary>
    internal static string? CheckRegion(IEnumerable<RegionBasis> bases, double bandAreaUm2, double metalAreaUm2,
                                        double snapAllowanceUm2)
    {
        foreach (var b in bases)
        {
            string? why = EdgeOffSupport(b.B, b.Start, b.End)
                          ?? (b.A is { } a ? EdgeOffSupport(a, b.Start, b.End)
                                           : b.GridA is { } g ? EdgeOffGridCell(g, b.Start, b.End) : null);
            if (why is not null) return why;
        }
        if (Math.Abs(bandAreaUm2 - metalAreaUm2) > RegionAreaTolerance * metalAreaUm2 + snapAllowanceUm2)
            return $"its band elements cover {bandAreaUm2:G6} µm² where its removed metal is {metalAreaUm2:G6} µm² " +
                   $"({Math.Abs(bandAreaUm2 - metalAreaUm2):G3} µm² apart; the outline snap allows {snapAllowanceUm2:G3} µm²)";
        return null;
    }

    /// <summary>The regions that fail <see cref="CheckRegion"/>, each with the sentence that names why.</summary>
    private List<(int Comp, string Why)> ValidateRegions(List<PlanarCell> elements, List<PlanarBandBasisSpec> bases,
                                                         bool[] removed, int[] comp, int nComp, bool[] failed,
                                                         double[] snapAllowance)
    {
        int CompOf(PlanarCell c)
        {
            var ring = c.Shape!.Ring;
            double x = 0, y = 0;
            foreach (var p in ring) { x += p.X; y += p.Y; }
            var u = ToU(new EmPoint(x / ring.Count, y / ring.Count));
            int ix = Cell(_gx, u.X), iy = Cell(_gy, u.Y);
            return ix >= 0 && iy >= 0 ? comp[iy * _nx + ix] : -1;
        }
        var elemComp = new int[elements.Count];
        for (int i = 0; i < elements.Count; i++) elemComp[i] = CompOf(elements[i]);

        // each basis goes to the region of its band element B (else A's): a basis no region claims is between two
        // elements whose centroids are both on kept positions, which the area check of their region then sees
        var byComp = new List<RegionBasis>[nComp];
        for (int c = 0; c < nComp; c++) byComp[c] = [];
        foreach (var b in bases)
        {
            int c = elemComp[b.ElementB] >= 0 ? elemComp[b.ElementB] : b.ElementA >= 0 ? elemComp[b.ElementA] : -1;
            if (c < 0) continue;
            byComp[c].Add(new RegionBasis(b.ElementA >= 0 ? elements[b.ElementA] : null,
                                          b.ElementA >= 0 ? null : GridRing(b.GridPositionA),
                                          elements[b.ElementB], b.Start, b.End));
        }

        var band = new double[nComp];
        for (int i = 0; i < elements.Count; i++)
            if (elemComp[i] >= 0) band[elemComp[i]] += elements[i].Shape!.Area * 1e12;
        var boxes = _rings.Select(r => (r.Min(q => q.X), r.Min(q => q.Y), r.Max(q => q.X), r.Max(q => q.Y))).ToArray();
        var metal = new double[nComp];
        for (int p = 0; p < removed.Length; p++)
        {
            if (!removed[p]) continue;
            int ix = p % _nx, iy = p / _nx;
            metal[comp[p]] += MetalAreaIn(boxes, _gx[ix], _gy[iy], _gx[ix + 1], _gy[iy + 1]);
        }

        var refused = new List<(int Comp, string Why)>();
        for (int c = 0; c < nComp; c++)
        {
            if (failed[c]) continue;
            AreaProbeForSpike?.Invoke(_in.LayerIndex, c, band[c], metal[c], snapAllowance[c]);
            if (CheckRegion(byComp[c], band[c], metal[c], snapAllowance[c]) is { } why)
                refused.Add((c, $"BST-11: level {_in.LayerIndex}, band region {c}: {why}"));
        }
        return refused;
    }

    private EmPoint[] GridRing(int position)
    {
        int ix = position % _nx, iy = position / _nx;
        double x0 = _in.GridX[ix], x1 = _in.GridX[ix + 1], y0 = _in.GridY[iy], y1 = _in.GridY[iy + 1];
        return [new(x0, y0), new(x1, y0), new(x1, y1), new(x0, y1)];
    }

    /// <summary>Why (start, end) is not a side of a triangle element, or does not lie on a face of a quad element, or null.</summary>
    private static string? EdgeOffSupport(PlanarCell cell, EmPoint e0, EmPoint e1)
    {
        var shape = cell.Shape!;
        var r = shape.Ring;
        double scale = 0;
        foreach (var u in r) foreach (var v in r) scale = Math.Max(scale, Math.Abs(u.X - v.X) + Math.Abs(u.Y - v.Y));
        double tol = 1e-9 * scale;
        if (shape.Kind == PlanarElementKind.Triangle)
        {
            for (int i = 0; i < 3; i++)
            {
                var u = r[i]; var v = r[(i + 1) % 3];
                if ((Close(u, e0, tol) && Close(v, e1, tol)) || (Close(u, e1, tol) && Close(v, e0, tol))) return null;
            }
            return $"a basis's shared edge {Um(e0)}–{Um(e1)} is not a side of the triangle {string.Join(" ", r.Select(Um))}";
        }
        if (OnSomeFace(r, e0, e1, tol)) return null;
        return $"a basis's shared edge {Um(e0)}–{Um(e1)} lies on no face of the {shape.Kind} {string.Join(" ", r.Select(Um))}";
    }

    /// <summary>Why (start, end) lies on no face of a grid cell, or null.</summary>
    private static string? EdgeOffGridCell(EmPoint[] r, EmPoint e0, EmPoint e1)
    {
        double tol = 1e-9 * ((r[2].X - r[0].X) + (r[2].Y - r[0].Y));
        if (OnSomeFace(r, e0, e1, tol)) return null;
        return $"a basis's shared edge {Um(e0)}–{Um(e1)} lies on no face of the grid cell from {Um(r[0])} to {Um(r[2])}";
    }

    private static bool OnSomeFace(IReadOnlyList<EmPoint> r, EmPoint e0, EmPoint e1, double tol)
    {
        for (int i = 0; i < r.Count; i++)
            if (OnSeg(r[i], r[(i + 1) % r.Count], e0, tol) && OnSeg(r[i], r[(i + 1) % r.Count], e1, tol)) return true;
        return false;
    }

    private static bool Close(EmPoint a, EmPoint b, double tol) => Math.Abs(a.X - b.X) <= tol && Math.Abs(a.Y - b.Y) <= tol;

    private static bool OnSeg(EmPoint a, EmPoint b, EmPoint p, double tol)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y, px = p.X - a.X, py = p.Y - a.Y;
        double len = Math.Sqrt(dx * dx + dy * dy);
        if (Math.Abs(dx * py - dy * px) > tol * len) return false;
        double t = dx * px + dy * py;
        return t >= -tol * len && t <= len * len + tol * len;
    }

    private static string Um(EmPoint p) => $"({p.X * 1e6:F3}, {p.Y * 1e6:F3}) µm";

    /// <summary>The level's metal inside an axis-aligned rectangle, in µm²: each ring clipped to it (Sutherland–Hodgman,
    /// exact for any ring against a convex window), outer rings counter-clockwise and holes clockwise as AddRing leaves
    /// them, so the signed areas add to the metal.</summary>
    private double MetalAreaIn((double, double, double, double)[] boxes, double x0, double y0, double x1, double y1)
    {
        double area = 0;
        for (int k = 0; k < _rings.Count; k++)
        {
            var (bx0, by0, bx1, by1) = boxes[k];
            if (bx1 <= x0 || bx0 >= x1 || by1 <= y0 || by0 >= y1) continue;
            var ring = _rings[k];
            if (bx0 >= x0 && bx1 <= x1 && by0 >= y0 && by1 <= y1) { area += SignedArea(ring); continue; }
            List<BandPt> poly = [.. ring];
            poly = ClipHalf(poly, p => p.X - x0, (a, b) => Lerp(a, b, (x0 - a.X) / (b.X - a.X)));
            poly = ClipHalf(poly, p => x1 - p.X, (a, b) => Lerp(a, b, (x1 - a.X) / (b.X - a.X)));
            poly = ClipHalf(poly, p => p.Y - y0, (a, b) => Lerp(a, b, (y0 - a.Y) / (b.Y - a.Y)));
            poly = ClipHalf(poly, p => y1 - p.Y, (a, b) => Lerp(a, b, (y1 - a.Y) / (b.Y - a.Y)));
            if (poly.Count >= 3) area += SignedArea(poly);
        }
        return area;
    }

    private static BandPt Lerp(BandPt a, BandPt b, double t) => a + t * (b - a);

    private static List<BandPt> ClipHalf(List<BandPt> poly, Func<BandPt, double> inside, Func<BandPt, BandPt, BandPt> cut)
    {
        var res = new List<BandPt>(poly.Count + 4);
        for (int i = 0; i < poly.Count; i++)
        {
            BandPt a = poly[i], b = poly[(i + 1) % poly.Count];
            double da = inside(a), db = inside(b);
            if (da >= 0) res.Add(a);
            if ((da >= 0) != (db >= 0)) res.Add(cut(a, b));
        }
        return res;
    }

    private static double SignedArea(IReadOnlyList<BandPt> r)
    {
        double s = 0;
        for (int i = 0, j = r.Count - 1; i < r.Count; j = i++) s += r[j].Cross(r[i]);
        return 0.5 * s;
    }
}
