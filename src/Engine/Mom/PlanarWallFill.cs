// PCM-7 — the WALL basis in the fill (brief-pcm-7-via-walls.md; RESOLVED.md §PCM-7).
//
// A wall basis is a via basis whose current is uniform on a PANEL — the outline edge e (a segment) times the via's length ℓ
// — instead of over a footprint cell. Everything about it that is not that footprint is a via's: its two pulses are ±1/area
// on its foot triangles (band elements, so the band's support-pair scalar moment carries them), its current flows +z, it
// follows every horizontal basis (R-via-5), and a ground wall has the one meshed foot and its image as the return.
//
// PCM-10 R-pcm10-5 — a pulse over the foot triangle is the divergence of a current that SPREADS over it, so the wall's
// current is the panel and, on each foot, the triangle half whose edge is the segment (PlanarBasisFunctions.WallFeet). A
// panel alone ends on the segment as a line charge, which no term here carries: the fill and the far field then described
// two different currents, and the lossless balance of a wall pin missed by 3.5e-4. The fans' vector terms are below
// (WallEntries); their scalar terms are the foot pulses that were always there.
//
// THE FOUR TERMS of a wall's row, all written here (a wall is neither grid nor band, so neither block fills it):
//
//   • × a horizontal basis (grid rooftop or band edge basis): the via × band entry (ViaBand) with the footprint a SEGMENT —
//     the vector term jωµ₀·ℓ·Σ_halves (1/e)∫_e ∫_h j·dG(ρ)·f_h·(r − r′)/ρ, dG the z-averaged radial derivative of the mixed
//     component the grid reads, and the scalar term, the foot pulses against the half's pulse. The vector integrand is
//     1/ρ-singular where a half touches the segment (the wall's own foot triangles, and the triangles across the outline):
//     the inner integral is split into triangles FANNED FROM THE OUTER POINT and each is integrated in Duffy coordinates,
//     which cancel the 1/ρ exactly.
//   • × a vertical basis (grid via or wall): the ẑẑ entry as the grid builds it — the z-averaged BOUNDED terms of the span
//     pair (ViaZIntegral.AveragedTerms) over the two footprints, plus the two extracted asymptotes' static parts in closed
//     form in z (Part A's panel core: the z double integral reduced to ∫W(t)·S(|t|)dt, S the footprints' mean of
//     1/√(ρ² + t²), inner closed form along a segment or over a rectangle) — and the scalar term, foot pulse against foot
//     pulse. A pair either of whose spans crosses a dielectric interface is PSV-3's split pair, the prism terms put back
//     with the panel core.
//   • the foot fans: against a horizontal basis, the band's own half-pair vector term (BandEntryFill.Vector); against a
//     vertical basis, the via × half mixed term (ViaBand.VerticalAgainstHalf) both ways round; fan against fan, the
//     half-pair vector term again. Their sheet loss is not booked (the barrel's is), here or in the Gram.
//   • the barrel: (ℓ/e)·η_c·coth(γ·A/P) with A and P the WHOLE footprint's, so a wall set's DC limit is ℓ/(σA).

using System.Numerics;

namespace CircuitRF.Engine.Mom;

public static partial class PlanarBandFill
{
    /// <summary>A vertical basis's footprint: a segment (a wall) or a rectangle (a grid via's foot cell).</summary>
    internal readonly record struct ViaFoot(bool IsSegment, EmPoint A, EmPoint B, double X0, double Y0, double X1, double Y1)
    {
        public double Measure => IsSegment
            ? Math.Sqrt((B.X - A.X) * (B.X - A.X) + (B.Y - A.Y) * (B.Y - A.Y))
            : (X1 - X0) * (Y1 - Y0);

        public double Diam => IsSegment ? Measure : Math.Sqrt((X1 - X0) * (X1 - X0) + (Y1 - Y0) * (Y1 - Y0));

        public (double X, double Y) Centre => IsSegment ? (0.5 * (A.X + B.X), 0.5 * (A.Y + B.Y)) : (0.5 * (X0 + X1), 0.5 * (Y0 + Y1));

        public static ViaFoot Of(PlanarMesh mesh, PlanarBasis b)
        {
            if (b.IsWall) return new ViaFoot(true, b.EdgeStart!.Value, b.EdgeEnd!.Value, 0, 0, 0, 0);
            var c = mesh.Cells[b.AttachesToGround ? b.CellB : b.CellA];
            return new ViaFoot(false, default, default, c.XMin, c.YMin, c.XMax, c.YMax);
        }

        /// <summary>Outer nodes (x, y, w), the weights summing to <see cref="Measure"/>, graded toward the ends/edges when
        /// <paramref name="graded"/>.</summary>
        public List<(double X, double Y, double W)> Nodes(int n, bool graded)
        {
            var r = new List<(double, double, double)>();
            if (IsSegment)
            {
                double e = Measure;
                foreach (var (s, w) in WallRule(0, e, n, graded, graded, 6))
                    r.Add((A.X + s / e * (B.X - A.X), A.Y + s / e * (B.Y - A.Y), w));
                return r;
            }
            foreach (var (x, wx) in WallRule(X0, X1, n, graded, graded))
                foreach (var (y, wy) in WallRule(Y0, Y1, n, graded, graded))
                    r.Add((x, y, wx * wy));
            return r;
        }

        /// <summary>∫ dℓ′ / √(|r − r′|² + τ²) over a segment, or ∫∫ dS′ / √(ρ² + τ²) over a rectangle — closed form.</summary>
        public double InverseFrom(double x, double y, double tau)
        {
            if (!IsSegment) return RectangleIntegrals.InverseAtOffset(X0 - x, X1 - x, Y0 - y, Y1 - y, tau);
            double e = Measure, ux = (B.X - A.X) / e, uy = (B.Y - A.Y) / e;
            double qx = x - A.X, qy = y - A.Y, a = qx * ux + qy * uy;
            double q = Math.Sqrt(Math.Max(0, qx * qx + qy * qy - a * a) + tau * tau);
            if (q < 1e-300) return double.PositiveInfinity;
            return Math.Asinh((e - a) / q) + Math.Asinh(a / q);
        }
    }

    /// <summary>Composite Gauss-Legendre on [a, b], cut geometrically toward the flagged ends.</summary>
    internal static List<(double X, double W)> WallRule(double a, double b, int n, bool gradeLo, bool gradeHi, int levels = 10)
    {
        var edges = new List<double> { a, b, 0.5 * (a + b) };
        double h = 0.5 * (b - a);
        for (int k = 1; k <= levels; k++)
        {
            double d = h * Math.Pow(0.3, k);
            if (gradeLo) edges.Add(a + d);
            if (gradeHi) edges.Add(b - d);
        }
        edges = edges.Distinct().OrderBy(e => e).ToList();
        var (gx, gw) = Legendre.Nodes(n);
        var r = new List<(double, double)>();
        for (int p = 0; p + 1 < edges.Count; p++)
        {
            double lo = edges[p], hi = edges[p + 1], hh = 0.5 * (hi - lo), c = 0.5 * (hi + lo);
            if (!(hh > 0)) continue;
            for (int i = 0; i < n; i++) r.Add((c + hh * gx[i], hh * gw[i]));
        }
        return r;
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // The block
    // ══════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>Every entry of every wall row: walls follow every other basis, so the whole row is column ≤ row.</summary>
    private static void AddWallBlock(BlockLowerMatrix z, PlanarBandCores cores, PlanarKernelSet set, PlanarLevels levels,
                                     BandPairings pr, double omega)
    {
        var mesh = cores.Mesh;
        int n = mesh.Bases.Count;
        var walls = Enumerable.Range(0, n).Where(i => mesh.Bases[i].IsWall).ToArray();
        if (walls.Length == 0) return;
        var we = new WallEntries(cores, set, levels, pr, omega);
        // Parallel over ENTRIES, not rows: a board has a handful of wall rows — often no more than the row loop's serial
        // cutoff — and each is as long as the mesh. Every (w, j) is still written exactly once, so the matrix does not
        // depend on the schedule. start[k] is the flat index of wall k's first entry.
        var start = new int[walls.Length + 1];
        for (int k = 0; k < walls.Length; k++) start[k + 1] = start[k] + walls[k] + 1;
        PlanarFill.ForRowsOf(cores.Settings, start[^1], e =>
        {
            int k = Array.BinarySearch(start, e);
            if (k < 0) k = ~k - 1;
            int w = walls[k], j = e - start[k];
            z.Lower(w, j) += we.Entry(w, j);
        });
    }

    /// <summary>
    /// PCM-10 R-pcm10-3 — one entry of a wall's row, <c>Z[w, j]</c> for <c>j ≤ w</c> (walls follow every other basis): the dense
    /// band fill's wall block reads it, and so does the accelerated solve's dense border
    /// (<see cref="PlanarBorderedAimOperator"/>), so a wall means the same thing in both.
    /// </summary>
    internal sealed class WallEntries
    {
        private readonly PlanarBandCores _cores;
        private readonly PlanarLevels _levels;
        private readonly BandPairings _pr;
        private readonly ViaBand _vb;
        private readonly BandEntryFill _bf;
        private readonly Dictionary<int, PlanarBandCores.Half[]> _feet = [];
        private readonly double _omega;
        private readonly Complex _sv, _ss;
        private readonly Dictionary<(ViaZIntegral.Span, ViaZIntegral.Span),
                                    (PlanarKernelTerms T, Func<double, Complex> Rem, ViaZIntegral.PrismTerm[] Prisms)> _zz = [];

        public WallEntries(PlanarBandCores cores, PlanarKernelSet set, PlanarLevels levels, BandPairings pr, double omega,
                           ViaBand? viaBand = null, BandEntryFill? bandFill = null)
        {
            _cores = cores; _levels = levels; _pr = pr; _omega = omega;
            _vb = viaBand ?? new ViaBand(cores, set, levels, pr, omega);
            if (cores.Settings.TabulateWallDerivative) _vb.TabulateWallDerivatives(set);
            _bf = bandFill ?? new BandEntryFill(cores, pr, omega);
            _sv = Complex.ImaginaryOne * omega * EmConstants.Mu0;
            _ss = 1.0 / (Complex.ImaginaryOne * omega * EmConstants.Eps0);
            var mesh = cores.Mesh;
            var st = cores.Settings;
            int n = mesh.Bases.Count;

            // the ẑẑ objects per span pair, resolved before the rows
            // A pair either of whose spans crosses a dielectric interface is PSV-3's split pair, exactly as the grid fills it: the
            // bounded terms over every sub-span pair (normalised to the whole spans) and a list of prism terms — same-region
            // asymptotes and the transmitted direct term — which a wall puts back with its panel core instead of a prism core.
            var walls = Enumerable.Range(0, n).Where(i => mesh.Bases[i].IsWall).ToArray();
            var verticals = Enumerable.Range(0, n).Where(i => mesh.Bases[i].Direction == PlanarBasisDirection.Z).ToArray();
            const GreensKernel kzz = GreensKernel.VerticalVectorPotential;
            foreach (int w in walls) _feet[w] = FeetOf(cores, w);
            foreach (int w in walls)
                foreach (int v in verticals)
                {
                    var key = (SpanOf(mesh.Bases[w]), SpanOf(mesh.Bases[v]));
                    if (_zz.ContainsKey(key)) continue;
                    var (si, sj) = key;
                    var subI = ViaZIntegral.SubSpans(si, set.Stack);
                    var subJ = ViaZIntegral.SubSpans(sj, set.Stack);
                    // BST-7 — DirectVerticalKernel reaches a wall's ẑẑ entries too, by the grid's own construction
                    // (PlanarFill's ZzTerms / ZzSplitTerms): a direct table already IS the remainder.
                    bool direct = st.TakesDirectVertical(si, sj);
                    double rhoMax = Math.Max(cores.ExtentM, Math.Max(cores.GridCores.ExtentM, cores.GridCores.MinCellEdgeM * 8));
                    if (subI.Length == 1 && subJ.Length == 1)
                    {
                        var t = direct
                            ? ViaZIntegral.AveragedTermsDirect(set, kzz, si, sj, st.ViaZNodes, st.Order, cores.RhoFloorM,
                                                               rhoMax, st.VerticalTableSamples, st)
                            : ViaZIntegral.AveragedTerms(set, kzz, si, sj, st.ViaZNodes, st.Order, cores.RhoFloorM);
                        _zz[key] = (t, direct ? t.Remainder : RemainderOf(t, cores),
                                    WholePrisms(set.Asymptote(kzz, si.Mid, sj.Mid), si, sj));
                    }
                    else
                    {
                        Func<double, double, PlanarKernelTerms> minusStatic = direct
                            ? (za, zb) =>
                              {
                                  var d = set.GetDirectMinusStaticAsymptotes(kzz, za, zb, rhoMax, st.VerticalTableSamples, st);
                                  Complex c = set.TransmittedDirect(kzz, za, zb);
                                  return c == Complex.Zero ? d : PlanarKernelTerms.MinusStaticPiece(d, c, Math.Abs(za - zb));
                              }
                            : (za, zb) => set.GetMinusStaticAndTransmitted(kzz, za, zb);
                        var (t, prisms) = ViaZIntegral.SplitTerms(set, kzz, si, sj, subI, subJ, st.ViaZNodes, st.Order,
                                                                  cores.RhoFloorM, minusStatic);
                        _zz[key] = (t, direct ? t.Remainder : RemainderOf(t, cores), prisms);
                    }
                }
        }

        private ViaZIntegral.Span SpanOf(PlanarBasis b) => b.AttachesToGround
            ? new(_levels.GroundZ, _levels.Of(b.LayerIndex))
            : new(_levels.Of(b.LayerIndex), _levels.Of(b.LayerIndex + 1));

        /// <summary><c>Z[w, j]</c>, <paramref name="w"/> a wall and <paramref name="j"/> ≤ <paramref name="w"/> any basis; the
        /// wall's barrel on the diagonal.</summary>
        public Complex Entry(int w, int j)
        {
            var mesh = _cores.Mesh;
            var bw = mesh.Bases[w];
            var bj = mesh.Bases[j];
            Complex e;
            var feet = _feet[w];
            if (bj.Direction != PlanarBasisDirection.Z)
            {
                e = _vb.WallEntry(w, j);
                // PCM-10 R-pcm10-5 — the foot fan's vector term against both halves (its scalar term is WallEntry's)
                foreach (var f in feet)
                    e += _bf.Vector(f, _cores.Halves[2 * j]) + _bf.Vector(f, _cores.Halves[2 * j + 1]);
            }
            else
            {
                var spw = SpanOf(bw);
                var spj = SpanOf(bj);
                var (t, rem, prisms) = _zz[(spw, spj)];
                var fw = ViaFoot.Of(mesh, bw);
                var fj = ViaFoot.Of(mesh, bj);
                Complex core = BoundedMean(fw, fj, t, rem, _cores.RhoFloorM) + SingularPanel(fw, fj, prisms);
                e = _sv * spw.Length * spj.Length * core + _ss * FootScalar(_cores, _pr, mesh, bw, bj);
                // PCM-10 R-pcm10-5 — the foot fans: w's against j's vertical current, j's (a wall's) against w's, and the
                // two fans against each other. On the diagonal the two mixed terms are the one value twice, as they must be.
                foreach (var f in feet) e += _vb.VerticalAgainstHalf(j, f);
                if (bj.IsWall)
                    foreach (var g in _feet[j])
                    {
                        e += _vb.VerticalAgainstHalf(w, g);
                        foreach (var f in feet) e += _bf.Vector(f, g);
                    }
            }
            if (j == w && _cores.Settings.ConductorLoss is { } loss) e += loss.BarrelAt(mesh, _levels, bw, _omega);
            return e;
        }
    }

    /// <summary>PCM-10 R-pcm10-5 — a wall's foot fans (<see cref="PlanarBasisFunctions.WallFeet"/>) as band halves on their
    /// triangles' supports, the affine current re-centred on the support's own origin.</summary>
    internal static PlanarBandCores.Half[] FeetOf(PlanarBandCores cores, int w)
    {
        var feet = PlanarBasisFunctions.WallFeet(cores.Mesh, cores.Mesh.Bases[w]);
        var r = new PlanarBandCores.Half[feet.Length];
        for (int k = 0; k < feet.Length; k++)
        {
            int s = cores.SupportOfCell[feet[k].CellIndex];
            var sup = cores.Supports[s];
            var c = feet[k].Current;
            double u = sup.Ox - c.OriginX, v = sup.Oy - c.OriginY;
            var at = new PlanarAffineCurrent(sup.Ox, sup.Oy, c.C0x + c.Mxx * u + c.Mxy * v, c.Mxx, c.Mxy,
                                             c.C0y + c.Myx * u + c.Myy * v, c.Myx, c.Myy);
            r[k] = new PlanarBandCores.Half(s, w, feet[k].Divergence, at);
        }
        return r;
    }

    /// <summary>The foot pulses of two vertical bases against each other, through the band's support-pair scalar moment.</summary>
    private static Complex FootScalar(PlanarBandCores cores, BandPairings pr, PlanarMesh mesh, PlanarBasis a, PlanarBasis b)
    {
        var (a0, a1) = PlanarBasisFunctions.Halves(mesh, a);
        var (b0, b1) = PlanarBasisFunctions.Halves(mesh, b);
        Complex v = Complex.Zero;
        foreach (var p in new[] { a0, a1 })
        {
            if (p.Sign == 0) continue;
            int sp = cores.SupportOfCell[p.CellIndex];
            foreach (var q in new[] { b0, b1 })
            {
                if (q.Sign == 0) continue;
                int sq = cores.SupportOfCell[q.CellIndex];
                v += p.Sign / cores.Supports[sp].Area * (q.Sign / cores.Supports[sq].Area) * ScalarMoment(cores, pr, sp, sq);
            }
        }
        return v;
    }

    /// <summary>The bounded half of a ẑẑ pair, averaged over the two footprints: the terms' extracted singular parts with
    /// their footprint means, and the remainder on a graded product rule.</summary>
    private static Complex BoundedMean(ViaFoot a, ViaFoot b, PlanarKernelTerms t, Func<double, Complex> rem, double floor)
    {
        bool near = Separation(a, b) < 1.5 * Math.Max(a.Diam, b.Diam);
        var na = a.Nodes(near ? 8 : 4, near);
        var nb = b.Nodes(near ? 8 : 4, near);
        double ma = a.Measure, mb = b.Measure;
        Complex v = Complex.Zero;
        double mInv = 0, mLog = 0, mRad = 0;
        foreach (var (x, y, wa) in na)
            foreach (var (u, w, wb) in nb)
            {
                double rho = Math.Max(Math.Sqrt((x - u) * (x - u) + (y - w) * (y - w)), floor);
                v += wa * wb * rem(rho);
                mLog += wa * wb * Math.Log(rho);
                mRad += wa * wb * rho;
            }
        if (t.Inverse != Complex.Zero)
        {
            // ⟨1/ρ⟩ with the inner integral closed form: finite unless the two footprints share a segment
            foreach (var (x, y, wa) in na) mInv += wa * b.InverseFrom(x, y, 0);
            if (double.IsInfinity(mInv) || double.IsNaN(mInv))
                throw new NotSupportedException("A wall pair's bounded ẑẑ terms carry a 1/ρ on a shared segment.");
        }
        double norm = 1.0 / (ma * mb);
        v = norm * v + t.Inverse * (norm * mInv) + t.Log * (norm * mLog);
        if (t.ExtractsConstant) v += t.Constant;
        if (t.ExtractsLinear) v += t.Linear * (norm * mRad);
        return v;
    }

    private static double Separation(ViaFoot a, ViaFoot b)
    {
        var (ax, ay) = a.Centre; var (bx, by) = b.Centre;
        return Math.Sqrt((ax - bx) * (ax - bx) + (ay - by) * (ay - by));
    }

    /// <summary>An unsplit pair's two extracted asymptotes as prism terms over the whole spans (weight 1): the direct one and
    /// the image one, as <see cref="ViaZIntegral.SplitTerms"/> lists them per sub-span pair.</summary>
    internal static ViaZIntegral.PrismTerm[] WholePrisms(LayeredSpectralGreens.InteriorAsymptote asym, ViaZIntegral.Span si,
                                                        ViaZIntegral.Span sj)
    {
        if (asym.IsMixedForm) return [];
        var r = new List<ViaZIntegral.PrismTerm>(2);
        if (asym.DirectCoefficient != Complex.Zero) r.Add(new(si, sj, false, 0.0, asym.DirectCoefficient, 1.0));
        if (asym.ImageCoefficient != Complex.Zero)
            r.Add(new(si, sj, true, 0.5 * (si.Mid + sj.Mid - asym.ImageDepth), asym.ImageCoefficient, 1.0));
        return [.. r];
    }

    /// <summary>The extracted asymptotes' static parts, z-integrated in closed form (Part A's panel core), each weighted to
    /// the whole spans.</summary>
    internal static Complex SingularPanel(ViaFoot a, ViaFoot b, ViaZIntegral.PrismTerm[] prisms)
    {
        Complex v = Complex.Zero;
        foreach (var p in prisms)
            v += p.Weight * p.Coefficient / (4 * Math.PI) * PanelCore(a, b, p.A, p.B, p.SumFamily, p.FloorZ);
        return v;
    }

    /// <summary>
    /// <c>(1/(|a||b|ℓ_iℓ_j)) ∫∫dz dz′ ∫_a ∫_b 1/√(ρ² + t²)</c>: the z double integral as ∫W(t)·S(|t|)dt (W the trapezoidal
    /// density of t, cut at its knots and at 0 and graded toward 0), S with the inner integral closed form. A segment is
    /// always the outer footprint. Part A checked it against the closed-form self panel to 1e-8 (RESOLVED §PCM-7).
    /// </summary>
    internal static double PanelCore(ViaFoot a, ViaFoot b, ViaZIntegral.Span si, ViaZIntegral.Span sj, bool sum, double floorZ)
    {
        if (!a.IsSegment && b.IsSegment) (a, b, si, sj) = (b, a, sj, si);
        double[] knots = sum
            ? [si.Lo + sj.Lo - 2 * floorZ, si.Lo + sj.Hi - 2 * floorZ, si.Hi + sj.Lo - 2 * floorZ, si.Hi + sj.Hi - 2 * floorZ]
            : [si.Lo - sj.Hi, si.Lo - sj.Lo, si.Hi - sj.Hi, si.Hi - sj.Lo];
        double kmin = knots.Min(), kmax = knots.Max();
        var edges = knots.Append(0.0).Where(x => x >= kmin && x <= kmax).Distinct().OrderBy(x => x).ToList();
        bool near = Separation(a, b) < 1.5 * Math.Max(a.Diam, b.Diam);
        var na = a.Nodes(near ? 8 : 4, near);
        double total = 0;
        for (int p = 0; p + 1 < edges.Count; p++)
        {
            double lo = edges[p], hi = edges[p + 1];
            if (!(hi > lo)) continue;
            foreach (var (t, w) in WallRule(lo, hi, 10, lo == 0, hi == 0, 14))
            {
                double dens = Density(t, si, sj, sum, floorZ);
                if (dens <= 0) continue;
                double s = 0;
                foreach (var (x, y, wa) in na) s += wa * b.InverseFrom(x, y, Math.Abs(t));
                total += w * dens * s;
            }
        }
        return total / (a.Measure * b.Measure * si.Length * sj.Length);

        static double Density(double t, ViaZIntegral.Span si, ViaZIntegral.Span sj, bool sum, double floorZ)
        {
            double lo, hi;
            if (sum) { double s = t + 2 * floorZ; lo = Math.Max(si.Lo, s - sj.Hi); hi = Math.Min(si.Hi, s - sj.Lo); }
            else { lo = Math.Max(si.Lo, t + sj.Lo); hi = Math.Min(si.Hi, t + sj.Hi); }
            return Math.Max(0, hi - lo);
        }
    }

    /// <summary>Each wall's barrel, ohms: CL1.2 with the WHOLE footprint's area and perimeter, per unit ℓ/e.</summary>
    internal sealed partial class ViaBand
    {
        /// <summary>The touching halves' exact derivative per (span, level) from a per-frequency table
        /// (<see cref="PlanarWallDerivativeTable"/>), wall spans only; null (the direct function) unless
        /// <see cref="PlanarFillSettings.TabulateWallDerivative"/> is on.</summary>
        private Dictionary<(int Span, int Level), Func<double, Complex>>? _dGWall;

        internal void TabulateWallDerivatives(PlanarKernelSet set, bool everyVertical = false)
        {
            if (_dGWall is not null) return;
            var mesh = _cores.Mesh;
            // BST-9 spike — a band vertical's touching halves read the same table
            var wallSpans = mesh.Bases.Where(b => b.IsWall || PlanarBandMesh.IsBandVertical(mesh, b) || (everyVertical && b.Direction == PlanarBasisDirection.Z)).Select(b => _spanIndex[SpanOf(b)]).ToHashSet();
            var t = new Dictionary<(int Span, int Level), Func<double, Complex>>();
            foreach (var (key, exact) in _dGExact)
                if (wallSpans.Contains(key.Span))
                    t[key] = PlanarWallDerivativeTable.Build(set, _spans[key.Span], _levels.Of(key.Level), _cores.Settings.ViaZNodes,
                                                             exact, Math.Max(_cores.ExtentM, 10 * _floor), _floor).Evaluate;
            _dGWall = t;
        }

        /// <summary>The exact derivative a touching half reads: the table when there is one, else the direct function.</summary>
        internal Func<double, Complex> ExactDG((int Span, int Level) key) =>
            _dGWall is { } t && t.TryGetValue(key, out var f) ? f : _dGExact[key];

        /// <summary>Z[w, b] for a WALL w and a horizontal basis b: <see cref="Entry"/> with the footprint a segment.</summary>
        public Complex WallEntry(int w, int b)
        {
            var (v, s) = WallEntryParts(w, b);
            return v + s;
        }

        /// <summary>
        /// PCM-10 R-pcm10-5 — <c>Z[v, h]</c>'s vector term for a vertical basis v (wall or solid) and one horizontal half h:
        /// v's current against h's through the z-averaged mixed derivative, as <see cref="Entry"/> and
        /// <see cref="WallEntryParts"/> form it per half. A wall's foot fan meets every vertical basis this way.
        /// </summary>
        public Complex VerticalAgainstHalf(int v, in PlanarBandCores.Half h)
        {
            var cores = _cores;
            var vb = cores.Mesh.Bases[v];
            var sp = SpanOfBasis(vb);
            int level = cores.Supports[h.Support].Layer;
            var key = (_spanIndex[sp], level);
            if (!_dG.TryGetValue(key, out var dG))
                throw new InvalidOperationException($"No mixed derivative for a vertical span against level {level}.");
            Complex vec = vb.IsWall
                ? WallBandHalf(ViaFoot.Of(cores.Mesh, vb), cores, h, dG, ExactDG(key), _floor)
                : ViaBandHalf(SolidFoot(vb), cores, h, dG, _floor, cores.Settings);
            return _sv * sp.Length * vec;
        }

        /// <summary><see cref="WallEntry"/>'s vector and scalar terms apart.</summary>
        public (Complex Vector, Complex Scalar) WallEntryParts(int w, int b)
        {
            var cores = _cores;
            var mesh = cores.Mesh;
            var st = cores.Settings;
            var wb = mesh.Bases[w];
            var sp = SpanOfBasis(wb);
            var key = (_spanIndex[sp], mesh.Bases[b].LayerIndex);
            var dG = _dG[key]; var dGx = ExactDG(key);
            var foot = ViaFoot.Of(mesh, wb);
            var h0 = cores.Halves[2 * b]; var h1 = cores.Halves[2 * b + 1];
            Complex vec = WallBandHalf(foot, cores, h0, dG, dGx, _floor) + WallBandHalf(foot, cores, h1, dG, dGx, _floor);

            var (pa, pb) = PlanarBasisFunctions.Halves(mesh, wb);
            Complex sca = Complex.Zero;
            foreach (var h in new[] { h0, h1 })
                foreach (var p in new[] { pa, pb })
                {
                    if (p.Sign == 0) continue;
                    int sc = cores.SupportOfCell[p.CellIndex];
                    sca += h.Div * (p.Sign / cores.Supports[sc].Area) * ScalarMoment(cores, _pr, h.Support, sc);
                }
            return (_sv * sp.Length * vec, _ss * sca);
        }
    }

    /// <summary>One half against a wall's segment: <c>j·(1/e)∫_e ∫_h dG(ρ)·f_h(r′)·(r − r′)/ρ</c>, ViaBandHalf's form. Near, the inner integral is
    /// fanned from the outer point and each triangle taken in Duffy coordinates (the 1/ρ cancels); apart, a plain rule.</summary>
    internal static Complex WallBandHalf(ViaFoot seg, PlanarBandCores cores, in PlanarBandCores.Half h,
                                         Func<double, Complex> dGTable, Func<double, Complex> dGExact, double floor)
    {
        var c = cores.Supports[h.Support];
        var (sx, sy) = seg.Centre;
        double dx0 = Math.Max(0, Math.Max(c.X0 - sx, sx - c.X1)), dy0 = Math.Max(0, Math.Max(c.Y0 - sy, sy - c.Y1));
        double tau = Math.Sqrt(dx0 * dx0 + dy0 * dy0) / Math.Max(c.Diam, seg.Diam);
        // three tiers: a half that TOUCHES the segment (the wall's own foot triangles and the ones across its edge or at its
        // ends) reaches ρ → 0 and takes graded outer nodes, the inner fan from each outer point and the exact derivative;
        // a near half a plain rule on the table; beyond, fewer nodes
        bool touching = SegmentPolygonDistance(seg, c.Ring) <= 1e-6 * Math.Max(c.Diam, seg.Diam);
        bool near = touching || tau < 1.5;
        var dG = touching ? dGExact : dGTable;
        var outer = touching ? seg.Nodes(6, true) : seg.Nodes(near ? 6 : tau < 4 ? 4 : 2, false);
        double e = seg.Measure;
        var hh = h;
        Complex sum = Complex.Zero;
        foreach (var (x, y, wo) in outer)
        {
            Complex s = Complex.Zero;
            void Point(double px, double py, double wt)
            {
                double dx = x - px, dy = y - py;
                double rho = Math.Sqrt(dx * dx + dy * dy);
                if (rho <= floor) return;
                double u = px - c.Ox, w = py - c.Oy;
                double fx = hh.F0 + hh.F1 * u + hh.F2 * w, fy = hh.F3 + hh.F4 * u + hh.F5 * w;
                s += wt * dG(rho) * ((dx * fx + dy * fy) / rho);
            }
            if (touching) FanFrom(c.Ring, x, y, 8, Point);
            else FanFrom(c.Ring, c.Ox, c.Oy, near ? 6 : tau < 4 ? 4 : 2, Point);
            sum += wo * s;
        }
        return Complex.ImaginaryOne * sum / e;            // the j of j·∂G/∂ρ, as ViaBandHalf's
    }

    /// <summary>The shortest distance from a segment to a polygon (0 when they meet).</summary>
    private static double SegmentPolygonDistance(ViaFoot seg, EmPoint[] ring)
    {
        double d = double.PositiveInfinity;
        for (int k = 0; k < ring.Length; k++)
        {
            var p = ring[k]; var q = ring[(k + 1) % ring.Length];
            d = Math.Min(d, SegSegDistance(seg.A.X, seg.A.Y, seg.B.X, seg.B.Y, p.X, p.Y, q.X, q.Y));
        }
        return d;
    }

    private static double SegSegDistance(double ax, double ay, double bx, double by, double cx, double cy, double dx, double dy)
    {
        static double O(double px, double py, double qx, double qy, double rx, double ry) => (qx - px) * (ry - py) - (qy - py) * (rx - px);
        static double P(double px, double py, double ax, double ay, double bx, double by)
        {
            double ux = bx - ax, uy = by - ay, l2 = ux * ux + uy * uy;
            double t = l2 > 0 ? Math.Clamp(((px - ax) * ux + (py - ay) * uy) / l2, 0, 1) : 0;
            double ex = px - (ax + t * ux), ey = py - (ay + t * uy);
            return Math.Sqrt(ex * ex + ey * ey);
        }
        if (Math.Sign(O(ax, ay, bx, by, cx, cy)) * Math.Sign(O(ax, ay, bx, by, dx, dy)) < 0 &&
            Math.Sign(O(cx, cy, dx, dy, ax, ay)) * Math.Sign(O(cx, cy, dx, dy, bx, by)) < 0) return 0;
        return Math.Min(Math.Min(P(ax, ay, cx, cy, dx, dy), P(bx, by, cx, cy, dx, dy)),
                        Math.Min(P(cx, cy, ax, ay, bx, by), P(dx, dy, ax, ay, bx, by)));
    }

    /// <summary>∫_polygon g dS as the signed sum of the triangles (p, v_k, v_{k+1}), each in Duffy coordinates collapsed at
    /// p: exact for any p (inside, on the boundary or outside), and the 1/|r − p| of a kernel centred at p cancels.
    /// <para><b>The v rule is graded toward the foot of the perpendicular from p onto the far edge.</b> After the Duffy map
    /// the integrand in v carries <c>h/|q(v)|</c>, h the distance from p to that edge's line — a peak of width h/ℓ at the foot.
    /// A wall's outer point lies ON the boundary of the triangle across its edge, so one fan triangle is nearly flat (its
    /// angle at p close to 180°) and h/ℓ is a few per cent: an 8-node plain rule in v read the flat triangle across a 60 µm
    /// edge 60 % off. The v range is split at the foot and graded geometrically toward it (ratio 0.2) down to h/ℓ.</para></summary>
    private static void FanFrom(EmPoint[] ring, double px, double py, int n, Action<double, double, double> visit)
    {
        var (gx, gw) = Legendre.Nodes(n);
        Span<double> cuts = stackalloc double[2 * MaxFanLevels + 3];
        for (int k = 0; k < ring.Length; k++)
        {
            double ax = ring[k].X - px, ay = ring[k].Y - py;
            double bx = ring[(k + 1) % ring.Length].X - px, by = ring[(k + 1) % ring.Length].Y - py;
            double cross = ax * by - ay * bx;
            if (Math.Abs(cross) <= 1e-30) continue;
            double ex = bx - ax, ey = by - ay, l2 = ex * ex + ey * ey;
            double vF = Math.Clamp(-(ax * ex + ay * ey) / l2, 0, 1), hOverL = Math.Abs(cross) / l2;
            int nc = FanCuts(vF, hOverL, cuts);
            for (int c = 0; c + 1 < nc; c++)
            {
                double v0 = cuts[c], v1 = cuts[c + 1];
                if (v1 <= v0) continue;
                for (int j = 0; j < n; j++)
                {
                    double v = 0.5 * (v0 + v1) + 0.5 * (v1 - v0) * gx[j], wv = 0.5 * (v1 - v0) * gw[j];
                    double qx = (1 - v) * ax + v * bx, qy = (1 - v) * ay + v * by;
                    for (int i = 0; i < n; i++)
                    {
                        double u = 0.5 * (gx[i] + 1), wu = 0.5 * gw[i];
                        visit(px + u * qx, py + u * qy, wu * wv * u * cross);
                    }
                }
            }
        }
    }

    private const int MaxFanLevels = 12;
    private const double FanGrading = 0.2;

    /// <summary>The v cuts of one fan triangle, ascending: 0, 1, the foot vF, and on each side of it geometric cuts at
    /// vF ± L·0.2^k until the panel next to the foot is no longer than h/ℓ (at most <see cref="MaxFanLevels"/>).</summary>
    private static int FanCuts(double vF, double hOverL, Span<double> cuts)
    {
        int nc = 0;
        cuts[nc++] = 0;
        double lo = vF;                                  // below the foot, cuts ascending toward it
        if (lo > 0)
            for (int k = Levels(lo, hOverL); k >= 1; k--) cuts[nc++] = vF - lo * Math.Pow(FanGrading, k);
        if (vF > 0 && vF < 1) cuts[nc++] = vF;
        double hi = 1 - vF;
        if (hi > 0)
            for (int k = 1; k <= Levels(hi, hOverL); k++) cuts[nc++] = vF + hi * Math.Pow(FanGrading, k);
        cuts[nc++] = 1;
        cuts[..nc].Sort();
        return nc;

        static int Levels(double len, double hl) =>
            hl >= len ? 0 : Math.Min(MaxFanLevels, (int)Math.Ceiling(Math.Log(hl / len) / Math.Log(FanGrading)) + 1);
    }
}
