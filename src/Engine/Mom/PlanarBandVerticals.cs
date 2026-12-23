// BST-12 — the fill of a post's vertical basis standing on two band elements (the two-level band,
// PlanarMeshSettings.TwoLevelBand). With the setting off no mesh carries such a basis and nothing here runs.
//
// A band vertical's row against every earlier basis:
//   - a HORIZONTAL basis (a grid rooftop or a band edge): ViaBand's two terms, the z-averaged ∂G/∂ρ against the half's
//     affine current and the foot pulses against the half's pulse through G_q, with the foot the element's own polygon;
//     a half that TOUCHES the foot is integrated in the divergence form, fanned from the foot's outline nodes
//     (PlanarBandVerticalsDivergence.cs): the product rule on the area form converged to 8e-3 and took 99 % of the time.
//   - a VERTICAL basis (a grid via or another band vertical, itself included): the grid's ẑẑ split carried onto polygons
//     — the bounded z-averaged terms through the band's singular moments and remainder rule, plus the singular half's
//     closed form in z with the in-plane mean at each offset from PolygonIntegrals (ShallowMoment) — and the four foot
//     pulses through G_q (ScalarMoment), and on the diagonal the barrel's series impedance.

using System.Numerics;

namespace CircuitRF.Engine.Mom;

public static partial class PlanarBandFill
{
    private static void AddBandVerticalBlock(BlockLowerMatrix z, PlanarBandCores cores, PlanarKernelSet set,
                                             PlanarLevels levels, BandPairings pr, double omega)
    {
        var mesh = cores.Mesh;
        int n = mesh.Bases.Count;
        var bandV = Enumerable.Range(0, n).Where(i => PlanarBandMesh.IsBandVertical(mesh, mesh.Bases[i])).ToArray();
        if (bandV.Length == 0) return;
        if (mesh.Bases.Any(b => b.IsWall))
            throw new PlanarBandRefusedException("the two-level band", "The two-level band does not fill wall vias beside a post's verticals on band elements.");
        var bv = new BandVerticals(cores, set, levels, pr, omega);
        bv.TabulatePairs(bandV);
        PlanarFill.ForRowsOf(cores.Settings, bandV.Length, k =>
        {
            int v = bandV[k];
            for (int b = 0; b <= v; b++) z.Lower(v, b) += bv.Entry(v, b);
        });
    }

    /// <summary>BST-12 — the entries of a vertical basis on band elements. See the file header.</summary>
    internal sealed class BandVerticals
    {
        private readonly PlanarBandCores _cores;
        private readonly PlanarKernelSet _set;
        private readonly PlanarLevels _levels;
        private readonly BandPairings _pr;
        private readonly ViaBand _vb;
        private readonly double _omega;
        private readonly Complex _ss, _sv;
        private readonly Dictionary<(double, double, double, double), (PlanarKernelTerms T, Func<double, Complex> Rem,
                                    LayeredSpectralGreens.InteriorAsymptote Asym)> _zz = [];
        private readonly object _lock = new();

        public BandVerticals(PlanarBandCores cores, PlanarKernelSet set, PlanarLevels levels, BandPairings pr, double omega)
        {
            _cores = cores; _set = set; _levels = levels; _pr = pr; _omega = omega;
            _vb = new ViaBand(cores, set, levels, pr, omega);
            _vb.TabulateWallDerivatives(set, everyVertical: true);   // the fill check applies it to grid vias too
            _ss = 1.0 / (Complex.ImaginaryOne * omega * EmConstants.Eps0);
            _sv = Complex.ImaginaryOne * omega * EmConstants.Mu0;
        }

        private int FootSupport(PlanarBasis b) => _cores.SupportOfCell[b.AttachesToGround ? b.CellB : b.CellA];

        public Complex Entry(int v, int b)
        {
            var mesh = _cores.Mesh;
            var bb = mesh.Bases[b];
            if (bb.Direction != PlanarBasisDirection.Z) return _vb.EntryOnSupport(v, b, FootSupport(mesh.Bases[v]));
            return VerticalPair(v, b);
        }

        /// <summary>
        /// Builds every table <see cref="VerticalPair"/> will read, before the rows run. A table's samples run on the row loop too, and
        /// that takes a core permit: built from inside a row it is under the lock the other rows wait on while they hold every permit,
        /// and the run stops for good.
        /// </summary>
        internal void TabulatePairs(int[] bandVerticals)
        {
            var bases = _cores.Mesh.Bases;
            var rows = bandVerticals.Select(v => _vb.SpanOfBasis(bases[v])).Distinct().ToArray();
            var columns = bases.Where(b => b.Direction == PlanarBasisDirection.Z).Select(b => _vb.SpanOfBasis(b)).Distinct().ToArray();
            foreach (var si in rows) foreach (var sj in columns) ZzTerms(si, sj);
        }

        /// <summary>Z[i, j] between two vertical bases, at least one of them on band elements.</summary>
        public Complex VerticalPair(int i, int j)
        {
            var cores = _cores;
            var mesh = cores.Mesh;
            var st = cores.Settings;
            var bi = mesh.Bases[i]; var bj = mesh.Bases[j];
            var si = _vb.SpanOfBasis(bi); var sj = _vb.SpanOfBasis(bj);
            int fa = FootSupport(bi), fb = FootSupport(bj);
            var a = cores.Supports[fa]; var c = cores.Supports[fb];
            bool self = fa == fb;

            var (t, rem, asym) = ZzTerms(si, sj);
            bool wantRad = t.ExtractsLinear;
            Span<double> q = stackalloc double[27];
            q.Clear();
            SingularMoments(a, c, self, st, wantRad, q);
            var rule = RuleOf(a, c, self, st);
            double inv = 1.0 / (a.Area * c.Area);
            Complex core = inv * (t.Inverse * q[0] + t.Log * q[9]
                                  + RemainderPulse(a, c, RemainderNodes(rule, st), rem));
            if (wantRad) core += inv * t.Linear * q[18];
            if (t.ExtractsConstant) core += t.Constant;

            // the singular half, closed form in z, the in-plane mean at each offset over the two polygons
            if (!asym.IsMixedForm)
            {
                double Mean(double tau) => inv * ShallowMoment(a, c, self, st, tau).Real;
                if (asym.DirectCoefficient != Complex.Zero)
                    core += asym.DirectCoefficient / (4 * Math.PI)
                          * ViaZIntegral.PrismCore(Mean, si, sj, sumFamily: false, floorZ: 0.0, st.ViaZStaticNodes);
                if (asym.ImageCoefficient != Complex.Zero)
                {
                    double floorZ = 0.5 * (si.Mid + sj.Mid - asym.ImageDepth);
                    core += asym.ImageCoefficient / (4 * Math.PI)
                          * ViaZIntegral.PrismCore(Mean, si, sj, sumFamily: true, floorZ, st.ViaZStaticNodes);
                }
            }
            Complex e = _sv * si.Length * sj.Length * core;

            // the four foot pulses through G_q
            var (pa, pb) = PlanarBasisFunctions.Halves(mesh, bi);
            var (qa, qb) = PlanarBasisFunctions.Halves(mesh, bj);
            Complex sca = Complex.Zero;
            foreach (var p in new[] { pa, pb })
                foreach (var r in new[] { qa, qb })
                {
                    if (p.Sign == 0 || r.Sign == 0) continue;
                    int sp = cores.SupportOfCell[p.CellIndex], sr = cores.SupportOfCell[r.CellIndex];
                    sca += p.Sign * r.Sign / (cores.Supports[sp].Area * cores.Supports[sr].Area) * ScalarMoment(cores, _pr, sp, sr);
                }
            e += _ss * sca;

            if (i == j && st.ConductorLoss is { } loss) e += loss.BarrelAt(mesh, _levels, bi, _omega);
            return e;
        }

        private (PlanarKernelTerms, Func<double, Complex>, LayeredSpectralGreens.InteriorAsymptote) ZzTerms(
            ViaZIntegral.Span si, ViaZIntegral.Span sj)
        {
            var key = (si.Lo, si.Hi, sj.Lo, sj.Hi);
            lock (_lock)
            {
                if (_zz.TryGetValue(key, out var hit)) return hit;
                var st = _cores.Settings;
                if (st.TakesDirectVertical(si, sj))
                    throw new PlanarBandRefusedException("the two-level band spike", "The two-level band spike does not take the direct vertical kernel.");
                if (ViaZIntegral.SubSpans(si, _set.Stack).Length > 1 || ViaZIntegral.SubSpans(sj, _set.Stack).Length > 1)
                    throw new PlanarBandRefusedException("the two-level band spike", "The two-level band spike does not fill a via crossing an interface.");
                var t = ViaZIntegral.AveragedTerms(_set, GreensKernel.VerticalVectorPotential, si, sj, st.ViaZNodes, st.Order,
                                                   _cores.RhoFloorM);
                var asym = _set.Asymptote(GreensKernel.VerticalVectorPotential, si.Mid, sj.Mid);
                var r = (t, RemainderOf(t, _cores), asym);
                _zz[key] = r;
                return r;
            }
        }
    }

    internal sealed partial class ViaBand
    {
        /// <summary>BST-12 — <see cref="Entry"/> with the foot the support <paramref name="foot"/> (a band element's
        /// polygon), and a half that touches it in the divergence form.</summary>
        public Complex EntryOnSupport(int v, int b, int foot)
        {
            var cores = _cores;
            var mesh = cores.Mesh;
            var st = cores.Settings;
            var vb = mesh.Bases[v];
            var sp = SpanOf(vb);
            int si = _spanIndex[sp];
            var vs = cores.Supports[foot];
            int lvl = mesh.Bases[b].LayerIndex;
            var h0 = cores.Halves[2 * b]; var h1 = cores.Halves[2 * b + 1];
            Complex vec = Complex.Zero;
            foreach (var h in new[] { h0, h1 })
            {
                // BST-12 — a half that TOUCHES the foot in the divergence form, fanned from each outline node
                // (PlanarBandVerticalsDivergence.cs, RESOLVED.md §BST-12 §2); every other half on the tabulated derivative
                vec += Touch(vs, cores.Supports[h.Support]) && !AreaRuleForSpike
                    ? ViaBandHalfFan(vs, cores, h, PotentialOf(si, lvl), SideNodes, FanNodes, 0.25 * sp.Length)
                    : ViaBandHalf(vs, cores, h, Touch(vs, cores.Supports[h.Support]) ? ExactDG((si, lvl)) : _dG[(si, lvl)], _floor, st);
            }
            var (pa, pb) = PlanarBasisFunctions.Halves(mesh, vb);
            Complex sca = Complex.Zero;
            foreach (var h in new[] { h0, h1 })
                foreach (var p in new[] { pa, pb })
                {
                    if (p.Sign == 0) continue;
                    int sc = cores.SupportOfCell[p.CellIndex];
                    sca += h.Div * (p.Sign / cores.Supports[sc].Area) * ScalarMoment(cores, _pr, h.Support, sc);
                }
            return _sv * sp.Length * vec + _ss * sca;
        }

        /// <summary>BST-12 spike — the vector term of band vertical v's foot against one half (0 or 1) of horizontal basis b,
        /// on a chosen touching rule (levels &lt; 0: one Gauss panel of <paramref name="nodes"/>); null when they do not touch.</summary>
        internal Complex? TouchingHalfForSpike(int v, int b, int half, int levels, int nodes)
        {
            var cores = _cores;
            var mesh = cores.Mesh;
            var vb = mesh.Bases[v];
            int si = _spanIndex[SpanOf(vb)];
            var vs = cores.Supports[cores.SupportOfCell[vb.AttachesToGround ? vb.CellB : vb.CellA]];
            var h = cores.Halves[2 * b + half];
            if (!Touch(vs, cores.Supports[h.Support])) return null;
            return ViaBandHalf(vs, cores, h, ExactDG((si, mesh.Bases[b].LayerIndex)), _floor, cores.Settings, levels, nodes);
        }

        private readonly Dictionary<(int, int), MixedPotentialTable> _gm = [];

        /// <summary>BST-12 — G_m for (span, level), built once from the touching derivative.</summary>
        internal MixedPotentialTable PotentialOf(int si, int lvl)
        {
            lock (_gm)
            {
                if (_gm.TryGetValue((si, lvl), out var t)) return t;
                return _gm[(si, lvl)] = MixedPotentialTable.Build(ExactDG((si, lvl)), 1e-13, Math.Max(_cores.ExtentM, 1e-6) * 1.5);
            }
        }

        /// <summary>BST-12 spike — the touching derivative of span si against level lvl, for probing.</summary>
        internal Func<double, Complex> ExactDGForSpike(int v, int lvl) => ExactDG((_spanIndex[SpanOf(_cores.Mesh.Bases[v])], lvl));

        /// <summary>BST-12 spike — TouchingHalfForSpike in the divergence form.</summary>
        internal Complex? TouchingHalfDivergenceForSpike(int v, int b, int half, int cLevels, int cNodes, int edgeNodes, int edgeLevels)
        {
            var cores = _cores;
            var mesh = cores.Mesh;
            var vb = mesh.Bases[v];
            int si = _spanIndex[SpanOf(vb)];
            var vs = cores.Supports[cores.SupportOfCell[vb.AttachesToGround ? vb.CellB : vb.CellA]];
            var h = cores.Halves[2 * b + half];
            if (!Touch(vs, cores.Supports[h.Support])) return null;
            return ViaBandHalfDivergence(vs, cores, h, PotentialOf(si, mesh.Bases[b].LayerIndex), cLevels, cNodes, edgeNodes, edgeLevels);
        }

        internal Complex? TouchingHalfFanForSpike(int v, int b, int half, int sideNodes, int fanNodes, double rho0)
        {
            var cores = _cores;
            var mesh = cores.Mesh;
            var vb = mesh.Bases[v];
            int si = _spanIndex[SpanOf(vb)];
            var vs = cores.Supports[cores.SupportOfCell[vb.AttachesToGround ? vb.CellB : vb.CellA]];
            var h = cores.Halves[2 * b + half];
            if (!Touch(vs, cores.Supports[h.Support])) return null;
            return ViaBandHalfFan(vs, cores, h, PotentialOf(si, mesh.Bases[b].LayerIndex), sideNodes, fanNodes, rho0);
        }

        /// <summary>BST-12 — a measurement seam, set by nothing in the product: true puts a touching half on the area form's
        /// geometric rule (BST-9's spike), for the harness's comparison (RESOLVED.md §BST-12 §2).</summary>
        internal static bool AreaRuleForSpike;
        internal const int FanNodes = 6, SideNodes = 4;
    }
}
