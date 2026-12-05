// BST-14 Part A — what made each band element (tools/PcmBandSpike --bst14 census). A spike probe only: nothing here runs
// unless PlanarBandMesher.OriginProbeForSpike is set, and nothing it computes reaches a mesh.
//
// Every element is tagged by the construction that made it: a stack row (plain, wall to wall, or a chain's), a chain
// joint's fan, a film column's fan, a curved-row trapezoid or end column, or a region triangle. A region triangle is
// tagged with what its connected removed region holds, in a fixed order: a via or port veto bordering it, a film
// boundary, a post outline, an outline corner (a ring vertex turning by 30° or more: a line end, a bend, a T), and
// "edge" when it holds none of them (the uncovered stretch of an oblique edge). A region holds several at once at a bend,
// so the tag is the region's SET, and the levers (--bst14 levers) are what attribute a count to one cause.

namespace CircuitRF.Engine.Mom;

internal sealed partial class PlanarBandMesher
{
    private IReadOnlyList<(EmPoint Centroid, string Origin)> Origins(List<PlanarCell> elements, List<Stack> stacks,
                                                                    int[] comp, int nComp)
    {
        var tag = new string?[elements.Count];
        for (int k = 0; k < elements.Count; k++)
        {
            var sh = elements[k].Shape!;
            if (sh.Kind == PlanarElementKind.RotatedRectangle && sh.Run >= 0 && sh.Run < stacks.Count)
            {
                var st = stacks[sh.Run];
                tag[k] = st.Chain >= 0 ? "chain stack" : st.Opposite >= 0 ? "wall stack" : "edge stack";
            }
            else if (sh.Kind == PlanarElementKind.CurvedRowTrapezoid) tag[k] = "curved row";
        }
        foreach (var jt in _joints)
            foreach (var (_, id) in jt.Tris)
                if (id >= 0 && id < tag.Length) tag[id] = jt.Sync is null ? "chain joint fan" : "film column fan";
        foreach (var blk in _blocks)
            foreach (var col in blk.Tris)
                if (col is not null)
                    foreach (var (_, id) in col)
                        if (id >= 0 && id < tag.Length) tag[id] = "curved-row end column";

        int CompAt(BandPt p) { int ix = Cell(_gx, p.X), iy = Cell(_gy, p.Y); return ix >= 0 && iy >= 0 ? comp[iy * _nx + ix] : -1; }
        var has = new SortedSet<string>[nComp];
        for (int c = 0; c < nComp; c++) has[c] = new SortedSet<string>(StringComparer.Ordinal);
        // a vetoed position beside a removed one
        for (int iy = 0; iy < _ny; iy++)
            for (int ix = 0; ix < _nx; ix++)
            {
                int p = iy * _nx + ix;
                if (comp[p] < 0) continue;
                foreach (int q in new[] { ix > 0 ? p - 1 : -1, ix + 1 < _nx ? p + 1 : -1, iy > 0 ? p - _nx : -1, iy + 1 < _ny ? p + _nx : -1 })
                    if (q >= 0 && _in.Veto[q]) has[comp[p]].Add("veto");
            }
        void Along(BandPt a, BandPt b, string what)
        {
            int n = Math.Max(1, (int)Math.Ceiling((b - a).Len / 0.5));
            for (int i = 0; i <= n; i++)
            {
                var q = a + ((double)i / n) * (b - a);
                int c = CompAt(q);
                if (c >= 0 && !InAnyStack(q) && !InAnyBlock(q)) has[c].Add(what);
            }
        }
        foreach (var (a, b) in _filmEdges.Except(_postEdges)) Along(a, b, "film");
        foreach (var (a, b) in _postEdges) Along(a, b, "post");
        double cos30 = Math.Cos(30 * Math.PI / 180);
        foreach (var ring in _rings)
            for (int i = 0; i < ring.Length; i++)
            {
                BandPt u = ring[i] - ring[(i + ring.Length - 1) % ring.Length], w = ring[(i + 1) % ring.Length] - ring[i];
                if (u.Len == 0 || w.Len == 0 || u.Dot(w) / (u.Len * w.Len) > cos30) continue;
                int c = CompAt(ring[i]);
                if (c >= 0) has[c].Add("corner");
            }

        var result = new (EmPoint, string)[elements.Count];
        for (int k = 0; k < elements.Count; k++)
        {
            var sh = elements[k].Shape!;
            var cm = new EmPoint(sh.CentroidX, sh.CentroidY);
            string t = tag[k] ?? "";
            if (t.Length == 0)
            {
                int c = CompAt(ToU(cm));
                t = "region: " + (c >= 0 && has[c].Count > 0 ? string.Join("+", has[c]) : "edge");
            }
            result[k] = (cm, t);
        }
        return result;
    }
}
