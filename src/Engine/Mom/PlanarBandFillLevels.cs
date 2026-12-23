// PCM-6b — the band fill on the GENERAL kernel: a band on a layered stack, on several levels, and beside a via.
//
// WHAT CHANGES, AND WHAT DOES NOT. PCM-4's band fill integrates every support pair as one 3×3 moment matrix per kernel —
// geometry only — and multiplies it by ONE pair of kernel terms for the whole problem. On the general kernel the terms
// depend on the two supports' LEVELS, so each support pair reads the (level, level) pairing its two supports lie on, and
// nothing else moves: the moments are functions of ρ alone at fixed heights, so the same closed-form inner integrals and
// the same outer rules serve a cross-level pair. A cross-level pair carries no 1/ρ (its extracted Inverse is zero) but
// still carries the logarithms of the surface-wave poles, and those are taken out in closed form exactly as on one level —
// the remainder is smooth and goes on the rule the grid uses for it. `src/Engine/Mom/CLAUDE.md` names the trap this
// avoids ("different levels ⇒ smooth ⇒ plain quadrature").
//
// THE GRID BLOCK IS FillMultiLevelLower's ON THE GRID MESH, bit for bit — vias and all — copied through the grid ↔ mesh
// maps (on several levels a level's band sits between its grid and the next level's, so the grid part is not a prefix).
//
// MIM-8's SHALLOW IMAGES. A pairing whose fit carries images shallower than a few cells (a thin passivation or cover over
// the level) is resolved as the grid resolves it: the terms with those images subtracted (TermsQ) for the pairs whose ρ
// range reaches the peak, and the images put back in CLOSED FORM over the two supports
// (PolygonIntegrals.InverseAtComplexOffset — the polygon form of ShallowImageCore's rectangle); the untreated view (TermsQFar)
// for the rest. The treated moment is geometry and the image depth only, so it is integrated once per mesh and depth.
// Reusing the one-slab terms on such a stack is the shortcut PCM-6 refused; it is not taken here.
//
// THE VIA × BAND BLOCK. A via stays on its grid footprint (PCM-5 R-pcm5-5), but a band half on a level the via joins
// still couples to its vertical current through G_A^zx: the z-averaged radial derivative the grid's mixed block reads,
// odd in the lateral offset, integrated by graded direct quadrature over the via's footprint and the band half's polygon,
// with the half's affine current dotted into the offset.

using System.Numerics;

namespace CircuitRF.Engine.Mom;

public static partial class PlanarBandFill
{
    /// <summary>PCM-6b — one (level, level) pairing's kernel as the band rows read it.</summary>
    internal sealed class BandPairing
    {
        /// <summary>The vector kernel's terms and remainder (null on a scalar-only resolution).</summary>
        public PlanarKernelTerms A = null!;
        public Func<double, Complex> RemA = null!;
        /// <summary>The scalar kernel with MIM-8's shallow images subtracted, for the pairs whose ρ range reaches them.</summary>
        public required PlanarKernelTerms Q;
        public required Func<double, Complex> RemQ;
        /// <summary>The scalar kernel untreated — the same object as <see cref="Q"/> when nothing was shallow.</summary>
        public required PlanarKernelTerms QFar;
        public required Func<double, Complex> RemQFar;
        /// <summary>The images <see cref="Q"/> has had subtracted; empty when nothing was shallow.</summary>
        public required IReadOnlyList<ComplexImage> Shallow;
        /// <summary>BST-13 — where the band's elements are larger than the grid's cells, the vector kernel with its images
        /// shallower than half an element (across levels MIM-12a's transmitted chain, which is the direct term; on one level
        /// a cover's images; and any shallow fitted image) taken out of the remainder, for the near and mid pairs; null when
        /// nothing was taken out.</summary>
        public PlanarKernelTerms? ANear;
        public Func<double, Complex>? RemANear;
        /// <summary>BST-13 — the images <see cref="ANear"/> has had subtracted, put back in closed form.</summary>
        public ComplexImage[] ADirect = [];
    }

    /// <summary>BST-13 — a measurement seam, not a setting: true gives every pairing BST-12's arithmetic (the grid's shallow
    /// threshold, and the product rule on the vector kernel's whole remainder), so what the band-scale threshold replaced
    /// stays measurable (tools/PcmBandSpike --bst13, and <c>Bst13CrossLevelBandTests</c>, which run alone because this is
    /// process-wide).</summary>
    internal static bool BandScaleImagesOffForTest;

    /// <summary>PCM-6b — every pairing a band mesh's supports meet, by level.</summary>
    internal sealed class BandPairings
    {
        private readonly BandPairing?[,] _p;

        private BandPairings(int layers) => _p = new BandPairing?[layers, layers];

        /// <summary>PCM-7b — the grid fill's own P over grid-mesh cell indices (area-averaged), which a pair of WHOLE grid
        /// cells takes in the band rows instead of the band's polygon moments; null when there is no grid part or its cores
        /// are geometry-only, until the accelerator hands its own grid pulse potential in (the near field's grid pairs read it).</summary>
        public Func<int, int, Complex>? GridP { get; internal set; }

        /// <summary>What the scalar moments of a cell's strips gain so that they sum to the cell's (<see cref="PlanarStripSums"/>), or
        /// null when no grid cell meets the band over part of a side, and in the accelerator's near field. Formed on first reading,
        /// which is before any parallel loop over the rows.</summary>
        public PlanarStripSums.Shifts? Strips => _strips?.Value;
        private Lazy<PlanarStripSums.Shifts?>? _strips;

        private void MakeStripsAddUp(PlanarBandCores cores, object kernel)
        {
            if (GridP is null && cores.GridCellCount > 0 || cores.StripSums.Value is not { } sums) return;
            var sup = cores.Supports;
            _strips = new(() => cores.StripsAt(kernel, () => sums.Against(cores.Settings, (a, b) =>
            {
                InRowOrder(cores, ref a, ref b);
                return RawScalarMoment(cores, this, a, b) / (sup[a].Area * sup[b].Area);
            })));
        }

        /// <summary>The unnormalised pulse moment ∫∫G of two supports from the grid fill's own P, when both are whole grid
        /// cells of the grid part; otherwise null.</summary>
        public Complex? GridMoment(PlanarBandCores cores, int s, int c)
        {
            if (GridP is not { } gp) return null;
            var sa = cores.Supports[s]; var sc = cores.Supports[c];
            if (sa.Cell < 0 || sc.Cell < 0 || cores.SupportOfCell[sa.Cell] != s || cores.SupportOfCell[sc.Cell] != c) return null;
            int ga = cores.GridCellOf[sa.Cell], gc = cores.GridCellOf[sc.Cell];
            if (ga < 0 || gc < 0) return null;
            return gp(ga, gc) * (sa.Area * sc.Area);
        }

        /// <summary>BST-13 harness: replace one pairing (both orders).</summary>
        internal void SetForSpike(int la, int lb, BandPairing p) { _p[la, lb] = p; _p[lb, la] = p; }

        /// <summary>The pairing of two levels.</summary>
        public BandPairing At(int la, int lb) => _p[la, lb] ?? throw new InvalidOperationException(
            $"The band fill met a support pair on levels {la} and {lb}, whose pairing was not resolved.");

        private static int LayersOf(PlanarBandCores cores)
        {
            int layers = 1;
            foreach (var s in cores.Supports) layers = Math.Max(layers, s.Layer + 1);
            return layers;
        }

        /// <summary>One level over one slab: every pair takes the same terms, and nothing is shallow — PCM-4's fill,
        /// arithmetic and all. <paramref name="termsA"/> may be null for a scalar-only caller.</summary>
        public static BandPairings Single(PlanarBandCores cores, PlanarKernelTerms? termsA, PlanarKernelTerms termsQ)
        {
            var st = cores.Settings;
            var ta = termsA?.With(st.Order, cores.RhoFloorM);
            var tq = termsQ.With(st.Order, cores.RhoFloorM);
            var remA = ta is null ? null : RemainderOf(ta, cores);
            var remQ = RemainderOf(tq, cores);
            var one = new BandPairing
            {
                A = ta!, RemA = remA!, Q = tq, RemQ = remQ, QFar = tq, RemQFar = remQ, Shallow = [],
            };
            int layers = LayersOf(cores);
            var r = new BandPairings(layers)
            {
                GridP = cores.GridCellCount > 0 ? PlanarFill.GridPotential(cores.GridCores, termsQ) : null,
            };
            for (int a = 0; a < layers; a++)
                for (int b = 0; b < layers; b++) r._p[a, b] = one;
            r.MakeStripsAddUp(cores, termsQ);
            return r;
        }

        /// <summary>
        /// <b>The general kernel's pairings</b>, resolved as <c>PlanarFill.MultiLevelPairings.Resolve</c> resolves the
        /// grid's — the same kernel-set calls with the same shallow threshold (the largest grid cell on either level, which
        /// is the threshold the grid block was filled at, so the fit objects are the very ones it read), and remainders
        /// tabulated on the band's own smallest edge as PCM-4's are.
        /// </summary>
        /// <param name="gridP">The grid block's own cell potential, from the fill that just formed it; null to form it here.</param>
        public static BandPairings Resolve(PlanarBandCores cores, PlanarKernelSet set, PlanarLevels levels,
                                           Func<int, int, Complex>? gridP = null)
        {
            var st = cores.Settings;
            int layers = LayersOf(cores);
            var has = new bool[layers];
            foreach (var s in cores.Supports) has[s.Layer] = true;

            var layerCell = new double[layers];
            foreach (var c in cores.GridMesh.Cells)
                if (c.LayerIndex < layers) layerCell[c.LayerIndex] = Math.Max(layerCell[c.LayerIndex], Math.Max(c.Width, c.Height));
            for (int c = 0; c < cores.Mesh.Cells.Count; c++)
            {
                var cell = cores.Mesh.Cells[c];
                if (cell.IsBand && layerCell[cell.LayerIndex] == 0)
                    layerCell[cell.LayerIndex] = Math.Max(layerCell[cell.LayerIndex], Math.Max(cell.Width, cell.Height));
            }

            var bandDiam = new double[layers];
            foreach (var sp in cores.Supports)
                if (sp.Cell >= 0 && cores.Mesh.Cells[sp.Cell].IsBand) bandDiam[sp.Layer] = Math.Max(bandDiam[sp.Layer], sp.Diam);
            if (st.ShallowCellM > 0) Array.Fill(layerCell, st.ShallowCellM);
            if (st.ShallowBandCellM > 0) Array.Fill(bandDiam, st.ShallowBandCellM);

            var r = new BandPairings(layers)
            {
                GridP = gridP ?? (cores.GridCellCount > 0 ? PlanarFill.GridPotential(cores.GridCores, set, levels) : null),
            };
            double rhoMaxQ = Math.Max(cores.ExtentM, cores.MinEdgeM * 8);
            for (int la = 0; la < layers; la++)
            {
                if (!has[la]) continue;
                for (int lb = la; lb < layers; lb++)
                {
                    if (!has[lb]) continue;
                    double za = levels.Of(la), zb = levels.Of(lb);
                    double shallow = st.ShallowImageCells * Math.Max(layerCell[la], layerCell[lb]);
                    // BST-13 — the band's own elements set the threshold too, as the grid's cells set the grid's: a 143 µm
                    // row 6 µm under its partner (or 3 µm beside it) is what the remainder's product rule cannot resolve,
                    // in the scalar kernel as in the vector. Where no band element is larger than the grid's cells, nothing
                    // changes.
                    double thrBand = st.ShallowImageCells * Math.Max(bandDiam[la], bandDiam[lb]);
                    bool banded = !BandScaleImagesOffForTest && (thrBand > shallow || st.CloseFaces && thrBand > 0);
                    if (banded) shallow = Math.Max(shallow, thrBand);

                    ShallowImageSplit split;
                    PlanarKernelTerms tq;
                    Func<double, Complex> rq;
                    if (st.DirectScalarKernel)
                    {
                        split = set.GetDirectMinusShallowImages(GreensKernel.ScalarPotential, za, zb, shallow, rhoMaxQ,
                                                                st.ScalarTableSamples, st);
                        tq = split.Terms.With(st.Order, cores.RhoFloorM);
                        rq = tq.Remainder;
                    }
                    else
                    {
                        split = set.GetMinusShallowImages(GreensKernel.ScalarPotential, za, zb, shallow, st.CloseFaces);
                        tq = split.Terms.With(st.Order, cores.RhoFloorM);
                        rq = RemainderOf(tq, cores);
                    }

                    PlanarKernelTerms tqFar = tq;
                    Func<double, Complex> rqFar = rq;
                    if (split.Removed.Count > 0)
                    {
                        if (st.DirectScalarKernel)
                        {
                            tqFar = set.GetDirectMinusShallowImages(GreensKernel.ScalarPotential, za, zb, 0.0, rhoMaxQ,
                                                                    st.ScalarTableSamples, st).Terms.With(st.Order, cores.RhoFloorM);
                            rqFar = tqFar.Remainder;
                        }
                        else
                        {
                            tqFar = set.GetWhole(GreensKernel.ScalarPotential, za, zb, shallow).With(st.Order, cores.RhoFloorM);
                            rqFar = RemainderOf(tqFar, cores);
                        }
                    }

                    var ta = set.Get(GreensKernel.VectorPotential, za, zb).With(st.Order, cores.RhoFloorM);
                    var p = new BandPairing
                    {
                        A = ta, RemA = RemainderOf(ta, cores),
                        Q = tq, RemQ = rq, QFar = tqFar, RemQFar = rqFar, Shallow = split.Removed,
                    };
                    if (banded)
                    {
                        var (near, removed) = NearVectorSplit(set, za, zb, shallow, st, cores);
                        if (removed.Length > 0) { p.ANear = near; p.RemANear = RemainderOf(near, cores); p.ADirect = removed; }
                    }
                    r._p[la, lb] = r._p[lb, la] = p;
                }
            }
            // The shallow memo keeps only this fill's depths: a fitted image moves with frequency.
            cores.ShallowMemo.Keep(r._p.Cast<BandPairing?>().Select(q => q?.Shallow));
            r.MakeStripsAddUp(cores, set);
            return r;
        }
    }

    /// <summary>
    /// BST-13 — a pairing's vector kernel for the band's near and mid pairs, where its elements are larger than the grid's cells: MIM-8's shallow-image split
    /// (<see cref="PlanarKernelSet.GetMinusShallowImages"/>, which peels MIM-12a's transmitted chain across a region
    /// thinner than <paramref name="thr"/> before fitting, and strips every fitted image shallower than it), and an extracted
    /// asymptote of real depth under the threshold taken out the same way. What is left of each removed piece in the
    /// terms is its wave correction, which is O(k) and carries no peak.
    /// </summary>
    internal static (PlanarKernelTerms Near, ComplexImage[] Removed) NearVectorSplit(
        PlanarKernelSet set, double za, double zb, double thr, PlanarFillSettings st, PlanarBandCores cores)
    {
        var split = set.GetMinusShallowImages(GreensKernel.VectorPotential, za, zb, thr);
        var t = split.Terms.With(st.Order, cores.RhoFloorM);
        var removed = new List<ComplexImage>(split.Removed);
        var pieces = set.Model(GreensKernel.VectorPotential, za, zb).AsymptotePieces
                        .Where(x => x.Coefficient != Complex.Zero && x.Depth > 0 && x.Depth < thr).ToArray();
        if (pieces.Length > 0)
        {
            Complex constant = t.Constant;
            foreach (var (c, d) in pieces) constant -= c / (4.0 * Math.PI * d);
            var whole = t;
            Complex Reduced(double rho)
            {
                Complex v = whole.Evaluate(rho);
                foreach (var (c, d) in pieces) v -= c / (4.0 * Math.PI * Math.Sqrt(rho * rho + d * d));
                return v;
            }
            t = new PlanarKernelTerms(Reduced, t.Inverse, t.Log, constant, t.Linear, t.Order, t.RhoFloor, t.SmallestImageDepth);
            foreach (var (c, d) in pieces) removed.Add(new ComplexImage(c, d));
        }
        return (t, [.. removed]);
    }

    /// <summary>BST-13 — <c>∫_a ∫_c φ^a_i φ^c_j dS dS′ / √(ρ² + depth²)</c>, the 3×3 the vector rows read, for one ordered
    /// pair: the inner integral in closed form over the polygon (<see cref="PolygonIntegrals.InverseMomentsAtOffset"/>) and
    /// the outer on the rule <see cref="SingularMoments"/> takes for the same pair, as <see cref="ShallowMoment"/> does for
    /// the pulse.</summary>
    internal static void DirectMoments(PlanarBandCores.Support a, PlanarBandCores.Support c, bool self,
                                       PlanarFillSettings st, Complex depth, Span<Complex> m)
    {
        var rule = RuleOf(a, c, self, st);
        void At(double x, double y, double w, Span<Complex> q)
        {
            Complex i0, gx, gy;
            if (depth.Imaginary == 0) (i0, gx, gy) = PolygonIntegrals.InverseMomentsAtOffset(c.Ring, x, y, Math.Abs(depth.Real));
            else (i0, gx, gy) = PolygonIntegrals.InverseMomentsAtComplexOffset(c.Ring, x, y, depth);
            Complex j0 = i0, j1 = gx + (x - c.Ox) * i0, j2 = gy + (y - c.Oy) * i0;
            double p0 = w, p1 = w * (x - a.Ox), p2 = w * (y - a.Oy);
            q[0] += p0 * j0; q[1] += p0 * j1; q[2] += p0 * j2;
            q[3] += p1 * j0; q[4] += p1 * j1; q[5] += p1 * j2;
            q[6] += p2 * j0; q[7] += p2 * j1; q[8] += p2 * j2;
        }
        int few = ShallowImageCore.SmoothNodes(depth, a.Diam);
        if (few > 0 || rule is PairRule.Mid or PairRule.Far)
        {
            int nodes = rule == PairRule.Mid ? st.MidNodes : rule == PairRule.Far ? st.FarNodes : few;
            var (xs, ys, ws) = a.Nodes(few > 0 ? Math.Min(few, nodes) : nodes);
            for (int t = 0; t < xs.Length; t++) At(xs[t], ys[t], ws[t], m);
            return;
        }
        var pieces = new List<EmPoint[]>();
        if (!self && BoxesOverlap(a, c) && Clip(a.Ring, c.Ring) is { Length: >= 3 } inter
            && PolygonIntegrals.Area(inter, inter[0].X, inter[0].Y) > 1e-9 * Math.Min(a.Area, c.Area))
            pieces = CutAlong(a.Ring, c.Ring);
        else pieces.Add(a.Ring);
        var edges = GeometricEdges(TouchingLevels);
        foreach (var piece in pieces)
            foreach (var tri in Triangles(piece))
                foreach (var (x, y, w) in MapNodes(tri, edges, TouchingNodes, c.Ox, c.Oy))
                    At(x, y, w, m);
    }

    /// <summary>PCM-6b — the general kernel's pairings for a band mesh (what the fill, the pulse and the reciprocity
    /// instrument read).</summary>
    internal static BandPairings Pairings(PlanarBandCores cores, PlanarKernelSet set, PlanarLevels levels)
        => BandPairings.Resolve(cores, set, levels);

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // The matrix at one frequency, on the general kernel
    // ══════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// <b>PCM-6b — the Galerkin matrix's lower triangle of a band mesh on the general kernel</b>: any number of levels, a
    /// layered stack, vias on their grid footprints. The grid block is <see cref="PlanarFill.FillMultiLevelLower"/>'s on
    /// the grid mesh, copied through the maps; the band rows take each support pair's own pairing
    /// (<see cref="BandPairings.Resolve"/>); the via × band block is <see cref="AddViaBandBlock"/>'s; conductor loss as
    /// on one level. See the file header.
    /// </summary>
    /// <summary>BST-12 spike probe: each stage of <see cref="FillMultiLevelLower"/> and its wall seconds.</summary>
    internal static Action<string, double>? FillStageProbeForSpike;

    public static BlockLowerMatrix FillMultiLevelLower(PlanarBandCores cores, PlanarKernelSet set, PlanarLevels levels,
                                                       double omega)
    {
        ArgumentNullException.ThrowIfNull(cores);
        ArgumentNullException.ThrowIfNull(set);
        ArgumentNullException.ThrowIfNull(levels);
        var z = new BlockLowerMatrix(cores.Mesh.Bases.Count);
        var probe = FillStageProbeForSpike;
        var sw = probe is null ? null : System.Diagnostics.Stopwatch.StartNew();
        void Stage(string name) { if (sw is not null) { probe!(name, sw.Elapsed.TotalSeconds); sw.Restart(); } }
        Func<int, int, Complex>? gridP = null;
        if (cores.GridBasisCount > 0)
        {
            CopyGridBlock(z, cores, PlanarFill.FillMultiLevelLower(cores.GridCores, set, levels, omega, out var potential));
            gridP = potential.Either();
        }
        Stage("grid");
        var pr = BandPairings.Resolve(cores, set, levels, gridP);
        Stage("pairings");
        FillBandRows(z, cores, pr, omega);
        Stage("band rows");
        AddViaBandBlock(z, cores, set, levels, pr, omega);
        Stage("via x band");
        AddWallBlock(z, cores, set, levels, pr, omega);
        Stage("walls");
        AddBandVerticalBlock(z, cores, set, levels, pr, omega);
        Stage("band verticals");
        AddBandSurfaceImpedance(z, cores, omega);
        Stage("surface");
        return z;
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // MIM-8's shallow images over two band supports
    // ══════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>Σ A/(4π)·∫∫ dS dS′/√(ρ² + b²) over one ordered support pair, the images of <paramref name="images"/> — the
    /// scalar pulse moment the subtracted terms no longer carry, put back. Memoised per cached slot and depth.</summary>
    private static Complex ShallowPulse(PlanarBandCores cores, int s, int c, int slot, IReadOnlyList<ComplexImage> images)
    {
        var st = cores.Settings;
        var a = cores.Supports[s]; var b = cores.Supports[c];
        // BST-14 Part D — the moment is symmetric, its rule is not: the outer support is integrated by a rule and the inner
        // in closed form, and with a 414 µm element outer over a 52 µm one 3 µm away the rule is 0.25-0.32 % off where the
        // other way round is exact to 7 digits. The memo is per unordered pair, so whichever ordered call came first set
        // the entry for both, and the dense fill and the accelerator, filling in different orders, disagreed by 1.1 % on
        // such pairs (Pcm6bBandAimTests.B3's 1.31e-3). The smaller support is always outer (ties to the lower index).
        if (b.Diam < a.Diam || (b.Diam == a.Diam && c < s)) (a, b) = (b, a);
        Complex v = Complex.Zero;
        foreach (var im in images)
        {
            Complex m = slot >= 0
                ? cores.ShallowMemo.GetOrAdd(slot, im.Depth, static (_, d, k) => ShallowMoment(k.a, k.b, k.self, k.st, d), (a, b, self: s == c, st))
                : ShallowMoment(a, b, s == c, st, im.Depth);
            v += im.Amplitude / (4.0 * Math.PI) * m;
        }
        return v;
    }

    /// <summary>
    /// <c>∫_a ∫_c dS dS′ / √(ρ² + depth²)</c>: the inner integral in closed form over the polygon
    /// (<see cref="PolygonIntegrals.InverseAtComplexOffset"/>) and the outer on the rule <see cref="SingularMoments"/> takes
    /// for the same pair — the image's peak is narrower than the 1/ρ it tends to as the depth falls, so the rule that
    /// carries 1/ρ carries it.
    /// </summary>
    internal static Complex ShallowMoment(PlanarBandCores.Support a, PlanarBandCores.Support c, bool self,
                                          PlanarFillSettings st, Complex depth)
    {
        var rule = RuleOf(a, c, self, st);
        Complex sum = Complex.Zero;
        int few = ShallowImageCore.SmoothNodes(depth, a.Diam);
        if (few > 0 || rule is PairRule.Mid or PairRule.Far)
        {
            int nodes = rule == PairRule.Mid ? st.MidNodes : rule == PairRule.Far ? st.FarNodes : few;
            var (xs, ys, ws) = a.Nodes(few > 0 ? Math.Min(few, nodes) : nodes);
            for (int t = 0; t < xs.Length; t++) sum += ws[t] * PolygonIntegrals.InverseAtComplexOffset(c.Ring, xs[t], ys[t], depth);
            return sum;
        }
        var pieces = new List<EmPoint[]>();
        if (!self && BoxesOverlap(a, c) && Clip(a.Ring, c.Ring) is { Length: >= 3 } inter
            && PolygonIntegrals.Area(inter, inter[0].X, inter[0].Y) > 1e-9 * Math.Min(a.Area, c.Area))
            pieces = CutAlong(a.Ring, c.Ring);
        else pieces.Add(a.Ring);
        var edges = GeometricEdges(TouchingLevels);
        foreach (var piece in pieces)
            foreach (var tri in Triangles(piece))
                foreach (var (x, y, w) in MapNodes(tri, edges, TouchingNodes, c.Ox, c.Oy))
                    sum += w * PolygonIntegrals.InverseAtComplexOffset(c.Ring, x, y, depth);
        return sum;
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // R-6b-3 — the via × band block
    // ══════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Every entry between a via (vertical) basis and a band basis. A via follows every horizontal basis (R-via-5), so
    /// each entry is row v, column b, written by v's own iteration. See <see cref="ViaBand.Entry"/>.
    /// </summary>
    private static void AddViaBandBlock(BlockLowerMatrix z, PlanarBandCores cores, PlanarKernelSet set,
                                        PlanarLevels levels, BandPairings pr, double omega)
    {
        var mesh = cores.Mesh;
        int n = mesh.Bases.Count;
        // PCM-7 — a wall is not a grid via: its row is AddWallBlock's
        // BST-9 spike — a band vertical's row is AddBandVerticalBlock's
        var vias = Enumerable.Range(0, n).Where(i => mesh.Bases[i].Direction == PlanarBasisDirection.Z && !mesh.Bases[i].IsWall
                                                    && !PlanarBandMesh.IsBandVertical(mesh, mesh.Bases[i])).ToArray();
        var band = Enumerable.Range(0, n).Where(i => mesh.Bases[i].IsEdge).ToArray();
        if (vias.Length == 0 || band.Length == 0) return;
        var vb = new ViaBand(cores, set, levels, pr, omega);
        PlanarFill.ForRowsOf(cores.Settings, vias.Length, k =>
        {
            int v = vias[k];
            foreach (int b in band) z.Lower(v, b) += vb.Entry(v, b);
        });
    }

    /// <summary>
    /// <b>R-6b-3 — a via (vertical) basis against any HORIZONTAL basis, on the band's polygon arithmetic.</b> Two terms,
    /// as the grid's via × rooftop entry has: the scalar one — the via's two foot pulses (±1/A on its footprint cells, the
    /// grounded foot none) against the half's own pulse, through the band's support-pair scalar moment on the pairing the
    /// two levels name — and the vector one, <c>jωµ₀·ℓ_v·Σ_halves ∫_v ∫_h (1/A_v)·j·∂G/∂ρ·f_h·(r − r′)/ρ</c> with the
    /// z-averaged radial derivative the grid's mixed block reads per (span, level). The fill applies it to band bases;
    /// applied to a grid rooftop it reproduces the grid fill's own entry, which is its gate.
    /// </summary>
    internal sealed partial class ViaBand
    {
        private readonly PlanarBandCores _cores;
        private readonly BandPairings _pr;
        private readonly Complex _ss, _sv;
        private readonly double _floor;
        private readonly Dictionary<ViaZIntegral.Span, int> _spanIndex = [];
        private readonly List<ViaZIntegral.Span> _spans = [];
        private readonly Dictionary<(int Span, int Level), Func<double, Complex>> _dG = [];
        /// <summary>PCM-7 — the same derivative untabulated: a wall's own foot triangles touch its segment, so ρ reaches 0
        /// there, where a table spaced at a fraction of a grid cell cannot follow a 1/ρ.</summary>
        private readonly Dictionary<(int Span, int Level), Func<double, Complex>> _dGExact = [];
        private readonly PlanarLevels _levels;

        public ViaBand(PlanarBandCores cores, PlanarKernelSet set, PlanarLevels levels, BandPairings pr, double omega)
        {
            _cores = cores; _pr = pr; _levels = levels;
            _ss = 1.0 / (Complex.ImaginaryOne * omega * EmConstants.Eps0);
            _sv = Complex.ImaginaryOne * omega * EmConstants.Mu0;
            _floor = Math.Max(cores.RhoFloorM, 1e-30);
            var st = cores.Settings;
            var mesh = cores.Mesh;
            var hLevels = mesh.Bases.Where(b => b.Direction != PlanarBasisDirection.Z).Select(b => b.LayerIndex).Distinct().ToArray();
            foreach (var b in mesh.Bases)
            {
                if (b.Direction != PlanarBasisDirection.Z) continue;
                var sp = SpanOf(b);
                if (_spanIndex.ContainsKey(sp)) continue;
                int si = _spans.Count;
                _spanIndex[sp] = si; _spans.Add(sp);
                var subs = ViaZIntegral.SubSpans(sp, set.Stack);
                foreach (int l in hLevels)
                {
                    var raw = subs.Length == 1
                        ? ViaZIntegral.AveragedMixedDerivative(set, sp, levels.Of(l), st.ViaZNodes)
                        : ViaZIntegral.AveragedMixedDerivativeSplit(set, sp, subs, levels.Of(l), st.ViaZNodes);
                    _dGExact[(si, l)] = raw;
                    // Tabulated on the GRID's spacing, as the grid's mixed block tabulates it: the band never comes within
                    // a cell of a via (PCM-5's veto), and the band's own smallest edge — a µm-scale triangle — would sample
                    // this z-averaged derivative, a costly function, thousands of times for nothing.
                    if (st.UseRadialTable)
                    {
                        double spacing = st.TableCellFraction * cores.GridOrBandMinEdgeM;
                        raw = RadialRemainderTable.BuildFrom(raw, Math.Max(cores.ExtentM, spacing * 8), spacing,
                                                             st.MaxTableSamples, PlanarFill.TableLoop(st)).Evaluate;
                    }
                    _dG[(si, l)] = raw;
                }
            }
        }

        internal ViaZIntegral.Span SpanOfBasis(PlanarBasis b) => SpanOf(b);

        /// <summary>A solid via's footprint cell as a support.</summary>
        private PlanarBandCores.Support SolidFoot(PlanarBasis vb)
        {
            var foot = _cores.Mesh.Cells[vb.AttachesToGround ? vb.CellB : vb.CellA];
            var vs = new PlanarBandCores.Support
            {
                Ring = [new(foot.XMin, foot.YMin), new(foot.XMax, foot.YMin), new(foot.XMax, foot.YMax), new(foot.XMin, foot.YMax)],
                Cell = vb.CellA, Layer = foot.LayerIndex,
            };
            vs.Init();
            return vs;
        }

        private ViaZIntegral.Span SpanOf(PlanarBasis b) => b.AttachesToGround
            ? new ViaZIntegral.Span(_levels.GroundZ, _levels.Of(b.LayerIndex))
            : new ViaZIntegral.Span(_levels.Of(b.LayerIndex), _levels.Of(b.LayerIndex + 1));

        /// <summary>Z[v, b] for a via v and a horizontal basis b.</summary>
        public Complex Entry(int v, int b)
        {
            var cores = _cores;
            var mesh = cores.Mesh;
            var st = cores.Settings;
            var vb = mesh.Bases[v];
            var sp = SpanOf(vb);
            int si = _spanIndex[sp];
            var vs = SolidFoot(vb);
            var dG = _dG[(si, mesh.Bases[b].LayerIndex)];
            var h0 = cores.Halves[2 * b]; var h1 = cores.Halves[2 * b + 1];
            Complex vec = ViaBandHalf(vs, cores, h0, dG, _floor, st) + ViaBandHalf(vs, cores, h1, dG, _floor, st);

            var (pa, pb) = PlanarBasisFunctions.Halves(mesh, vb);
            Complex sca = Complex.Zero;
            foreach (var h in new[] { h0, h1 })
                foreach (var p in new[] { pa, pb })
                {
                    if (p.Sign == 0) continue;                    // a ground attachment's grounded foot
                    int sc = cores.SupportOfCell[p.CellIndex];
                    sca += h.Div * (p.Sign / cores.Supports[sc].Area) * ScalarMoment(cores, _pr, h.Support, sc);
                }
            return _sv * sp.Length * vec + _ss * sca;
        }
    }

    /// <summary>A pair the way round <see cref="FillBandRows"/> integrates it, outer support first. The two orders agree to
    /// about 1e-9, which is not enough between two rows a closed current crosses: its charge cancels to the last digit or its
    /// inductance is lost below a few hundred megahertz. Thick metal's fill only, so every other fill keeps its numbers.</summary>
    private static void InRowOrder(PlanarBandCores cores, ref int s, ref int c)
    {
        if (cores.RowOf[s] < 0 || (cores.RowOf[c] >= 0 && c < s)) (s, c) = (c, s);
    }

    /// <summary>
    /// <b>BST-15 — the grounded edge port's column entry of a band basis whose pulse is not on whole cells.</b> The port's
    /// update (<see cref="PlanarGroundedEdgePort"/>) removes a port rooftop's outer pulse from every row, and reads each
    /// row's own two pulses as whole cells. A band basis's half on a grid cell is the STRIP of it its edge spans, and the
    /// band rows hold the outer pulse's potential over that strip: for such a basis this returns
    /// <c>Σ_h div_h·∫_h∫_outer G_q / A_outer</c> over its own two halves, the very moments its row was filled from. Null
    /// for every other basis (a grid basis, a vertical, a wall, a band basis on whole supports), which takes the cell form.
    /// Without it the difference stays in the system as the potential of a charge I/(jω) at the port, a series reactance
    /// in 1/ω (RESOLVED.md §BST-15).
    /// </summary>
    internal static Func<int, int, Complex?> PortRows(PlanarBandCores cores, BandPairings pr)
    {
        var mesh = cores.Mesh;
        _ = pr.Strips;
        return (basis, outerCell) =>
        {
            if (cores.IsGridBasis(basis)) return null;
            var b = mesh.Bases[basis];
            if (b.Direction == PlanarBasisDirection.Z || b.IsWall) return null;
            var h0 = cores.Halves[2 * basis]; var h1 = cores.Halves[2 * basis + 1];
            var (pa, pb) = PlanarBasisFunctions.Halves(mesh, b);
            int ca = cores.SupportOfCell[pa.CellIndex], cb = cores.SupportOfCell[pb.CellIndex];
            if ((h0.Support == ca && h1.Support == cb) || (h0.Support == cb && h1.Support == ca)) return null;
            int so = cores.SupportOfCell[outerCell];
            return (h0.Div * ScalarMoment(cores, pr, h0.Support, so) + h1.Div * ScalarMoment(cores, pr, h1.Support, so))
                   / cores.Supports[so].Area;
        };
    }

    /// <summary>The scalar kernel's unnormalised pulse moment <c>∫_s ∫_c G_q</c> over two supports, on the pairing their
    /// levels name, shallow images treated as the band rows treat them — the scalar half of PairKernel, alone.</summary>
    internal static Complex ScalarMoment(PlanarBandCores cores, BandPairings pr, int s, int c)
        => RawScalarMoment(cores, pr, s, c) + (pr.Strips is { } g ? g.Of(s, c) * (cores.Supports[s].Area * cores.Supports[c].Area) : Complex.Zero);

    /// <summary><see cref="ScalarMoment"/> as it is integrated, before a cell's strips are made to sum to it.</summary>
    private static Complex RawScalarMoment(PlanarBandCores cores, BandPairings pr, int s, int c)
    {
        if (pr.GridMoment(cores, s, c) is { } g) return g;          // PCM-7b — two whole grid cells: the grid's own P
        var st = cores.Settings;
        if (st.CloseFaces) InRowOrder(cores, ref s, ref c);
        var sa = cores.Supports[s]; var sb = cores.Supports[c];
        int q9 = 9 * cores.Kernels;
        bool wantRad = cores.Kernels > 2;
        ReadOnlySpan<double> Q;
        int? slot = CachedSlot(cores, s, c);
        if (slot is { } sl) Q = cores.NearQ.AsSpan(sl * q9, q9);
        else
        {
            var q = new double[q9];
            SingularMoments(sa, sb, s == c, st, wantRad, q);
            Q = q;
        }
        var p = pr.At(sa.Layer, sb.Layer);
        var rule = RuleOf(sa, sb, s == c, st);
        bool near = p.Shallow.Count > 0 && rule <= PairRule.Mid;
        var t = near ? p.Q : p.QFar;
        Complex w = t.Inverse * Q[0] + t.Log * Q[9] + RemainderPulse(sa, sb, RemainderNodes(rule, st), near ? p.RemQ : p.RemQFar);
        if (wantRad && t.ExtractsLinear) w += t.Linear * Q[18];
        if (t.ExtractsConstant) w += t.Constant * sa.Area * sb.Area;
        if (near) w += ShallowPulse(cores, s, c, slot ?? -1, p.Shallow);
        return w;
    }

    /// <summary>One band half against one via footprint: <c>∫_v ∫_h (1/A_v)·j·dG(ρ)·f_h(r′)·(r − r′)/ρ</c>. Both supports
    /// on PCM-1's geometric panels when they are near (τ &lt; NearRatio), MidNodes or FarNodes beyond. The integrand is odd
    /// in r − r′, so a node pair closer than the ρ floor contributes its limit, zero.</summary>
    internal static Complex ViaBandHalf(PlanarBandCores.Support via, PlanarBandCores cores, in PlanarBandCores.Half h,
                                        Func<double, Complex> dG, double floor, PlanarFillSettings st,
                                        int touchLevels = TouchingLevels, int touchNodes = TouchingNodes)
    {
        var c = cores.Supports[h.Support];
        var (vx, vy, vw) = NodesFor(via, c, st, touchLevels, touchNodes);
        var (cx, cy, cw) = NodesFor(c, via, st, touchLevels, touchNodes);
        double invAv = 1.0 / via.Area;
        Complex sum = Complex.Zero;
        for (int i = 0; i < vx.Length; i++)
        {
            double x = vx[i], y = vy[i];
            Complex s = Complex.Zero;
            for (int j = 0; j < cx.Length; j++)
            {
                double dx = x - cx[j], dy = y - cy[j];
                double rho = Math.Sqrt(dx * dx + dy * dy);
                if (rho <= floor) continue;
                double u = cx[j] - c.Ox, w = cy[j] - c.Oy;
                double fx = h.F0 + h.F1 * u + h.F2 * w, fy = h.F3 + h.F4 * u + h.F5 * w;
                s += cw[j] * dG(rho) * ((dx * fx + dy * fy) / rho);
            }
            sum += vw[i] * invAv * s;
        }
        return Complex.ImaginaryOne * sum;
    }

    /// <summary>The nodes over <paramref name="s"/> for its pair with <paramref name="other"/>: geometric panels, a triangle
    /// collapsed away from the partner, when the two TOUCH (the only pairs whose integrand reaches ρ → 0); one panel of
    /// NearNodes, MidNodes or FarNodes by τ otherwise — the grid's mixed block's tiers. The band never touches a via (PCM-5's
    /// veto keeps it off the footprint and the cell around it), so in the fill the geometric rule serves the gate only.</summary>
    private static (double[] X, double[] Y, double[] W) NodesFor(PlanarBandCores.Support s, PlanarBandCores.Support other,
                                                                 PlanarFillSettings st, int touchLevels = TouchingLevels,
                                                                 int touchNodes = TouchingNodes)
    {
        double tau = Tau(s, other);
        if (tau >= st.FarRatio) return s.Nodes(st.FarNodes);
        if (tau >= st.NearRatio) return s.Nodes(st.MidNodes);
        if (!Touch(s, other)) return s.Nodes(st.NearNodes);
        if (touchLevels < 0) return s.Nodes(touchNodes);                 // BST-12 — one Gauss panel, no grading
        var edges = GeometricEdges(touchLevels);
        var list = new List<(double X, double Y, double W)>();
        foreach (var tri in Triangles(s.Ring))
            list.AddRange(MapNodes(tri, edges, touchNodes, other.Ox, other.Oy));
        return (list.Select(t => t.X).ToArray(), list.Select(t => t.Y).ToArray(), list.Select(t => t.W).ToArray());
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // Part B — the band in the accelerated solve
    // ══════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// <b>R-6b-5 — a band basis's projection moments</b> about the stencil's centre (<paramref name="xs"/>,
    /// <paramref name="ys"/>): <c>∫ f_x (x−x_s)^a (y−y_s)^b dS</c>, the same with f_y, and the charge pulse's, for
    /// <c>a, b &lt; side</c>, summed over the basis's two halves. Each half is an affine current on a convex polygon, so
    /// the integrands are polynomials and a Gauss rule of <c>2M + 6</c> nodes per axis on the polygon's bilinear map (a
    /// triangle collapsed at a vertex) is exact for them — the moments are exact, not approximated.
    /// </summary>
    internal static (double[,] X, double[,] Y, double[,] Q) ProjectionMoments(PlanarBandCores cores, int basis, int side,
                                                                             double xs, double ys)
    {
        var mx = new double[side, side];
        var my = new double[side, side];
        var mq = new double[side, side];
        int nodes = 2 * (side - 1) + 6;
        for (int hh = 0; hh < 2; hh++)
        {
            var h = cores.Halves[2 * basis + hh];
            var sp = cores.Supports[h.Support];
            foreach (var (x, y, w) in MapNodesOf(sp.Ring, nodes))
            {
                double u = x - sp.Ox, v = y - sp.Oy;
                double fx = h.F0 + h.F1 * u + h.F2 * v, fy = h.F3 + h.F4 * u + h.F5 * v;
                double dx = x - xs, dy = y - ys, px = 1.0;
                for (int a = 0; a < side; a++)
                {
                    double py = 1.0;
                    for (int b = 0; b < side; b++)
                    {
                        double m = w * px * py;
                        mx[a, b] += fx * m; my[a, b] += fy * m; mq[a, b] += h.Div * m;
                        py *= dy;
                    }
                    px *= dx;
                }
            }
        }
        return (mx, my, mq);
    }

    /// <summary>
    /// <b>R-6b-6 — the exact entry Z[i, j] of two horizontal bases at least one of which is a band basis, on demand</b>,
    /// for the accelerated solve's near field: the band fill's own per-support-pair integration (the same kernel per
    /// ordered support pair <see cref="EntryAt(PlanarBandCores, int, int, BandPairings, double)"/> forms, from the cores'
    /// cached singular moments where the pair has them), conductor loss included. Each ordered support pair's kernel is
    /// memoised, so the many basis pairs that share it pay for it once. Thread-safe.
    /// </summary>
    public sealed class BandEntryFill
    {
        private readonly PlanarBandCores _cores;
        private readonly BandPairings _pr;
        private readonly Complex _sv, _ss;
        private readonly Complex[]? _zs;
        private readonly System.Collections.Concurrent.ConcurrentDictionary<long, (Complex[] Ka, Complex Kq)> _memo = new();

        internal BandEntryFill(PlanarBandCores cores, BandPairings pr, double omega)
        {
            _cores = cores; _pr = pr;
            _sv = Complex.ImaginaryOne * omega * EmConstants.Mu0;
            _ss = 1.0 / (Complex.ImaginaryOne * omega * EmConstants.Eps0);
            _zs = PlanarConductorLoss.TableFor(cores.Settings.ConductorLoss, cores.Mesh, omega);
        }

        /// <summary>One level over one slab, with the single kernel pair.</summary>
        public static BandEntryFill Single(PlanarBandCores cores, PlanarKernelTerms termsA, PlanarKernelTerms termsQ,
                                           double omega)
            => new(cores, BandPairings.Single(cores, termsA, termsQ), omega);

        /// <summary>The general kernel's pairings.</summary>
        public static BandEntryFill General(PlanarBandCores cores, PlanarKernelSet set, PlanarLevels levels, double omega)
            => new(cores, BandPairings.Resolve(cores, set, levels), omega);

        /// <summary>The supports' pairings this fill reads — shared with the via border.</summary>
        internal BandPairings Pairings => _pr;

        /// <summary>PCM-10 R-pcm10-5 — the VECTOR term of two halves alone, <c>jωµ₀∫_h∫_k f_h·G_A·f_k</c>, h outer: what a
        /// wall's foot current adds to its row (the scalar term of the same pair the row already carries).</summary>
        internal Complex Vector(in PlanarBandCores.Half h, in PlanarBandCores.Half k)
        {
            var (ka, _) = Kernel(h.Support, k.Support);
            return _sv * (Row(h.F0, h.F1, h.F2, k.F0, k.F1, k.F2, ka, 0) + Row(h.F3, h.F4, h.F5, k.F3, k.F4, k.F5, ka, 0));
        }

        private (Complex[] Ka, Complex Kq) Kernel(int s, int c)
        {
            long key = (long)s << 32 | (uint)c;
            if (_memo.TryGetValue(key, out var hit)) return hit;
            var cores = _cores;
            // BST-14 Part D — the pair in the orientation the dense fill integrates it (FillBandRows: the band row outer, the
            // lower row of two), transposed. The remainder's rule is not symmetric in the two supports, and an accelerated
            // entry the other way round from the dense one differed by 3.7e-7 of max|Z| across levels, which B3's
            // ill-conditioned system turned into 1.3e-3 in the current.
            if (cores.RowOf[c] >= 0 && !(cores.RowOf[s] >= 0 && s <= c))
            {
                var (kt, kqt) = Kernel(c, s);
                var t = new Complex[9];
                for (int u = 0; u < 3; u++)
                    for (int v = 0; v < 3; v++) t[3 * u + v] = kt[3 * v + u];
                return _memo[key] = (t, kqt);
            }
            int q9 = 9 * cores.Kernels;
            int? slot = CachedSlot(cores, s, c);
            double[] q;
            if (slot is { } sl)
            {
                // cached once per unordered pair, with the ROW support outer: read it as is, or transposed block by
                // block when c is the row (Q_ij with φ^c on i), which is the same integral the other way round
                q = cores.NearQ.AsSpan(sl * q9, q9).ToArray();
                int r = cores.RowOf[s];
                bool sOuter = r >= 0 && Array.BinarySearch(cores.NearPartner, cores.NearStart[r], cores.NearStart[r + 1] - cores.NearStart[r], c) >= 0;
                if (!sOuter)
                    for (int kk = 0; kk < cores.Kernels; kk++)
                        for (int a = 0; a < 3; a++)
                            for (int b = a + 1; b < 3; b++)
                                (q[9 * kk + 3 * a + b], q[9 * kk + 3 * b + a]) = (q[9 * kk + 3 * b + a], q[9 * kk + 3 * a + b]);
            }
            else
            {
                q = new double[q9];
                SingularMoments(cores.Supports[s], cores.Supports[c], s == c, cores.Settings, cores.Kernels > 2, q);
            }
            var ka = new Complex[9];
            var kq = PairKernel(cores, s, c, _pr, slot ?? -1, q, ka);
            return _memo[key] = (ka, kq);
        }

        /// <summary>Z[i, j], both horizontal.</summary>
        public Complex At(int i, int j)
        {
            var cores = _cores;
            Complex z = Complex.Zero;
            for (int hi = 0; hi < 2; hi++)
            {
                var h = cores.Halves[2 * i + hi];
                for (int hj = 0; hj < 2; hj++)
                {
                    var k = cores.Halves[2 * j + hj];
                    var (ka, kq) = Kernel(h.Support, k.Support);
                    Complex t = Row(h.F0, h.F1, h.F2, k.F0, k.F1, k.F2, ka, 0) + Row(h.F3, h.F4, h.F5, k.F3, k.F4, k.F5, ka, 0);
                    z += _sv * t + _ss * (h.Div * k.Div) * kq;
                }
            }
            if (_zs is { } zs)
            {
                var mesh = cores.Mesh;
                for (int hi = 0; hi < 2; hi++)
                    for (int hj = 0; hj < 2; hj++)
                    {
                        var h = cores.Halves[2 * i + hi]; var k = cores.Halves[2 * j + hj];
                        int cell = cores.Supports[h.Support].Cell;
                        if (cell != cores.Supports[k.Support].Cell) continue;
                        z += zs[mesh.SheetClassOf(mesh.Cells[cell])] * Overlap(cores, h, k);
                    }
            }
            return z;
        }
    }
}
