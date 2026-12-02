// PCM-8 Part A — check, rank and loop (see Pcm8.cs's header).

using System.Diagnostics;
using System.Numerics;
using CircuitRF.Engine.Mom;
using NumFlat;
using RfCore;

internal static partial class Pcm8
{
    /// <summary>Everything a mode starts from: the production default mesh, its ports, the model, the kernel.</summary>
    internal sealed class Case
    {
        public required Fx Fx;
        public required PlanarProblem Meshed;
        public required PlanarMeshReport Report;
        public required IReadOnlyList<PlanarPortResolution> Ports;
        public required P8Model Model;
        public required PlanarKernelPair Pair;
        public required Complex Zs;
    }

    internal static Case Setup(Fx fx)
    {
        var (meshed, report, ports, _) = Prepare(fx, Product);
        var mesh = report.Mesh;
        double h = meshed.Slab.HeightM;
        bool InWindow(PlanarCell c)
        {
            double cx = c.CentroidX, cy = c.CentroidY;
            foreach (var p in ports)
            {
                bool alongX = p.Side is PlanarPortSide.MinX or PlanarPortSide.MaxX;
                double inward = p.Side is PlanarPortSide.MinX or PlanarPortSide.MinY ? 1 : -1;
                double along = (alongX ? cx : cy) - p.OuterEdgeM;
                double across = alongX ? cy : cx;
                double t0 = p.TransverseLines.Min(), t1 = p.TransverseLines.Max(), tol = 1e-9;
                if (along * inward >= -tol && along * inward <= 3 * h && across >= t0 - tol && across <= t1 + tol) return true;
            }
            return false;
        }
        var model = P8Model.From(mesh, c => !InWindow(mesh.Cells[c]));
        // LFE's grounded edge port (the product's EdgePortReturn): each port rooftop's charge on the OUTER cell is dropped
        foreach (var t in PlanarGroundedEdgePort.Terminals(mesh, ports))
        {
            var b = model.Bases[t.Basis];
            model.Bases[t.Basis] = b.H0.Cell == t.OuterCell ? b with { H0 = b.H0 with { Rho = 0 } }
                                 : b.H1.Cell == t.OuterCell ? b with { H1 = b.H1 with { Rho = 0 } }
                                 : throw new InvalidOperationException("port terminal not on its basis");
        }
        var pair = PlanarFrequencyKernel.Fit(meshed, F).Pair!;
        var zs = PlanarConductorLoss.For(meshed).SheetAt(0, 2 * Math.PI * F);
        return new Case { Fx = fx, Meshed = meshed, Report = report, Ports = ports, Model = model, Pair = pair, Zs = zs };
    }

    // ── the algebra on a filled Z ─────────────────────────────────────────────────────────────────────

    internal static Mat<Complex> Sub(Mat<Complex> Z, IReadOnlyList<int> idx)
    {
        int n = idx.Count;
        var m = new Mat<Complex>(n, n);
        for (int j = 0; j < n; j++)
            for (int i = j; i < n; i++)
                m[i, j] = Z[idx[i], idx[j]];
        return m;
    }

    /// <summary>Solves the system on positions <paramref name="idx"/> of <paramref name="Z"/> for every port; currents are
    /// in idx's order. Port bases are coarse bases, which sit at their own positions 0…N−1.</summary>
    internal static (Mat<Complex> Y, Vec<Complex>[] I, PlanarSystem Sys) SolvePorts(Mat<Complex> Z, IReadOnlyList<int> idx,
                                                                                 IReadOnlyList<PlanarPortResolution> ports)
    {
        var sys = PlanarSystem.Wrap(Sub(Z, idx));
        var pos = new Dictionary<int, int>();
        for (int k = 0; k < idx.Count; k++) pos[idx[k]] = k;
        var rhs = ports.Select(p =>
        {
            var v = new Vec<Complex>(idx.Count);
            foreach (int m in p.BasisIndices) v[pos[m]] = p.PositiveWeight;
            return v;
        }).ToArray();
        var I = sys.Solve(rhs);
        var Y = new Mat<Complex>(ports.Count, ports.Count);
        for (int j = 0; j < ports.Count; j++)
            for (int i = 0; i < ports.Count; i++)
            {
                Complex s = 0;
                foreach (int m in ports[i].BasisIndices) s += I[j][pos[m]];
                Y[i, j] = ports[i].PositiveWeight * s;
            }
        return (Y, I, sys);
    }

    internal static Mat<Complex> SOf(Mat<Complex> Y, IReadOnlyList<PlanarPortResolution> ports)
        => PlanarExcitation.RawScattering(Y, PlanarExcitation.ReferenceImpedances(ports));

    internal static (double Vswr, double DS) Diff(Mat<Complex> a, Mat<Complex> b)
    {
        double v = 1, d = 0;
        for (int i = 0; i < a.RowCount; i++)
            for (int j = 0; j < a.ColCount; j++)
            {
                d = Math.Max(d, (a[i, j] - b[i, j]).Magnitude);
                if (i == j) v = Math.Max(v, RfHelpers.VswrFromGamma(a[i, j], b[i, j]));
            }
        return (v, d);
    }

    internal static string Fmt(Mat<Complex> s) => string.Join(" ", Enumerable.Range(0, s.RowCount * s.ColCount)
        .Select(k => { var c = s[k / s.ColCount, k % s.ColCount]; return $"{c.Real:F5}{(c.Imaginary >= 0 ? "+" : "-")}j{Math.Abs(c.Imaginary):F5}"; }));

    /// <summary>Small dense complex solve (Gauss, partial pivoting), for the per-element blocks.</summary>
    internal static Complex[,] Inverse(Complex[,] a)
    {
        int n = a.GetLength(0);
        var m = (Complex[,])a.Clone();
        var inv = new Complex[n, n];
        for (int i = 0; i < n; i++) inv[i, i] = 1;
        for (int c = 0; c < n; c++)
        {
            int p = c;
            for (int r = c + 1; r < n; r++) if (m[r, c].Magnitude > m[p, c].Magnitude) p = r;
            for (int k = 0; k < n; k++) { (m[c, k], m[p, k]) = (m[p, k], m[c, k]); (inv[c, k], inv[p, k]) = (inv[p, k], inv[c, k]); }
            Complex d = m[c, c];
            for (int k = 0; k < n; k++) { m[c, k] /= d; inv[c, k] /= d; }
            for (int r = 0; r < n; r++)
            {
                if (r == c) continue;
                Complex f = m[r, c];
                if (f == Complex.Zero) continue;
                for (int k = 0; k < n; k++) { m[r, k] -= f * m[c, k]; inv[r, k] -= f * inv[c, k]; }
            }
        }
        return inv;
    }

    /// <summary>δY_ij = r_iᵀ W r_j for a symmetric W (the local inverse or the Schur inverse).</summary>
    internal static Mat<Complex> DeltaY(Complex[][] r, Complex[,] W)
    {
        int p = r.Length, n = W.GetLength(0);
        var d = new Mat<Complex>(p, p);
        for (int i = 0; i < p; i++)
            for (int j = 0; j < p; j++)
            {
                Complex s = 0;
                for (int a = 0; a < n; a++)
                {
                    if (r[i][a] == Complex.Zero) continue;
                    Complex t = 0;
                    for (int b = 0; b < n; b++) t += W[a, b] * r[j][b];
                    s += r[i][a] * t;
                }
                d[i, j] = s;
            }
        return d;
    }

    internal static Mat<Complex> Plus(Mat<Complex> a, Mat<Complex> b)
    {
        var c = new Mat<Complex>(a.RowCount, a.ColCount);
        for (int i = 0; i < a.RowCount; i++) for (int j = 0; j < a.ColCount; j++) c[i, j] = a[i, j] + b[i, j];
        return c;
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // check — the prototype against the production fill on the default mesh
    // ══════════════════════════════════════════════════════════════════════════════════════════

    private static void Check(Fx fx)
    {
        var cs = Setup(fx);
        var mesh = cs.Report.Mesh;
        var sw = Stopwatch.StartNew();
        var st = PlanarFillSettings.Default with
        {
            ConductorLoss = PlanarConductorLoss.For(cs.Meshed), EdgePortReturn = PlanarEdgePortReturn.Ground,
        };
        var ctx = new PlanarSolveContext(mesh, cs.Ports, st);
        var prod = ctx.SolveAt(cs.Pair, F);
        double tp = sw.Elapsed.TotalSeconds;
        sw.Restart();
        var ids = Enumerable.Range(0, cs.Model.CoarseCount).ToList();
        var Z = cs.Model.Fill(ids, cs.Pair, F, cs.Zs, out var stats);
        var (Y, _, _) = SolvePorts(Z, ids, cs.Ports);
        double tq = sw.Elapsed.TotalSeconds;
        var sp = SOf(prod.Y, cs.Ports); var sq = SOf(Y, cs.Ports);
        var (v, d) = Diff(sp, sq);
        double dy = 0, ymax = 0;
        for (int i = 0; i < Y.RowCount; i++) for (int j = 0; j < Y.ColCount; j++)
        { dy = Math.Max(dy, (Y[i, j] - prod.Y[i, j]).Magnitude); ymax = Math.Max(ymax, prod.Y[i, j].Magnitude); }
        Console.WriteLine($"| {fx.Name} | {mesh.Bases.Count} | {stats.Tiles} | {Fmt(sp)} | {Fmt(sq)} | {dy / ymax:E2} | {v:F6} | {d:E2} | {tp:F1} | {tq:F1} |");
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // rank — A.1 and A.2 on the default mesh
    // ══════════════════════════════════════════════════════════════════════════════════════════

    private static void Rank(Fx fx)
    {
        var cs = Setup(fx);
        var m = cs.Model;
        int N = m.CoarseCount, P = cs.Ports.Count;
        var elems = m.Roots.Where(r => r.Refinable).ToList();
        foreach (var e in elems) m.Generate(e);
        var all = Enumerable.Range(0, m.Bases.Count).ToList();          // coarse 0…N−1, then every element's children
        var allOnce = m.Dedupe(all);                                     // a face split held from both sides, once
        var sw = Stopwatch.StartNew();
        var Z = m.Fill(all, cs.Pair, F, cs.Zs, out var stats);
        double tFill = sw.Elapsed.TotalSeconds;
        var coarse = Enumerable.Range(0, N).ToList();
        sw.Restart();
        var (Y0, I0, sys0) = SolvePorts(Z, coarse, cs.Ports);
        var S0 = SOf(Y0, cs.Ports);
        double tSolve = sw.Elapsed.TotalSeconds;
        var (YU, _, _) = SolvePorts(Z, allOnce, cs.Ports);
        var SU = SOf(YU, cs.Ports);
        var (vU, dU) = Diff(S0, SU);
        Console.WriteLine($"## {fx.Name}: N {N}, refinable elements {elems.Count} of {m.Roots.Count}, uniform N {allOnce.Count}, " +
                          $"face splits {m.FaceSplitsAdded} (skipped {m.FaceSplitsSkipped}), " +
                          $"tiles {stats.Tiles}, fill {tFill:F1} s ({stats.TilePairs:N0} tile pairs, {stats.NearPairs:N0} near), coarse solve {tSolve:F2} s");
        Console.WriteLine($"   S default {Fmt(S0)}");
        Console.WriteLine($"   S uniform {Fmt(SU)}   (VSWR {vU:F5}, |ΔS| {dU:E3})");

        // ── per element: indicator (ii), and the true change by the Schur complement ──
        sw.Restart();
        var I0arr = I0.Select(v => Enumerable.Range(0, N).Select(k => v[k]).ToArray()).ToArray();
        // X = Z_cc⁻¹ Z_c,C for every candidate column
        var candCols = Enumerable.Range(N, all.Count - N).ToList();
        var rhs = candCols.Select(c => { var v = new Vec<Complex>(N); for (int k = 0; k < N; k++) v[k] = Z[k, c]; return v; }).ToList();
        var X = sys0.Solve(rhs);
        var colOf = new Dictionary<int, int>();   // position in `all` → column of X
        for (int k = 0; k < candCols.Count; k++) colOf[candCols[k]] = k;
        int ne = elems.Count;
        var etaII = new double[ne]; var truth = new double[ne];
        var dSTrue = new Mat<Complex>[ne];
        Parallel.For(0, ne, ei =>
        {
            var C = elems[ei].Internal;
            int nc = C.Count;
            var r = new Complex[P][];
            for (int j = 0; j < P; j++)
            {
                r[j] = new Complex[nc];
                for (int a = 0; a < nc; a++)
                {
                    Complex s = 0;
                    for (int k = 0; k < N; k++) s += Z[C[a], k] * I0arr[j][k];
                    r[j][a] = s;
                }
            }
            var D = new Complex[nc, nc]; var Sc = new Complex[nc, nc];
            for (int a = 0; a < nc; a++)
                for (int b = 0; b < nc; b++)
                {
                    D[a, b] = Z[C[a], C[b]];
                    Complex s = 0; var xb = X[colOf[C[b]]];
                    for (int k = 0; k < N; k++) s += Z[C[a], k] * xb[k];
                    Sc[a, b] = D[a, b] - s;
                }
            var dyLocal = DeltaY(r, Inverse(D));
            var dyTrue = DeltaY(r, Inverse(Sc));
            var sLocal = SOf(Plus(Y0, dyLocal), cs.Ports);
            var sTrue = SOf(Plus(Y0, dyTrue), cs.Ports);
            etaII[ei] = Diff(S0, sLocal).DS;
            truth[ei] = Diff(S0, sTrue).DS;
        });
        double tRank = sw.Elapsed.TotalSeconds;

        // ── indicator (i): the jump of the solved charge density between neighbours × element size ──
        var etaI = new double[ne];
        {
            var roots = m.Roots;
            var rho = new double[P][];
            for (int j = 0; j < P; j++)
            {
                var q = new Complex[roots.Count];
                for (int b = 0; b < N; b++)
                    foreach (var hh in new[] { m.Bases[b].H0, m.Bases[b].H1 })
                        q[hh.Cell] += I0arr[j][b] * hh.Rho * P8Model.Area(hh.ChargeRing);
                rho[j] = roots.Select((rt, c) => (q[c] / P8Model.Area(rt.Ring)).Magnitude).ToArray();
            }
            var adj = P8Model.Adjacency(roots);
            for (int ei = 0; ei < ne; ei++)
            {
                int c = elems[ei].Cell;
                double s = 0;
                for (int j = 0; j < P; j++)
                {
                    double mx = rho[j].Max();
                    double jump = 0;
                    foreach (int o in adj[c]) jump = Math.Max(jump, Math.Abs(rho[j][c] - rho[j][o]));
                    s += jump / mx;
                }
                etaI[ei] = s * roots[c].Diam;
            }
        }

        // ── the tables ──
        double total = truth.Sum();
        Console.WriteLine($"   per-element pass {tRank:F1} s; true change: sum {total:E3}, largest {truth.Max():E3}");
        string Kind(int ei) { var e = elems[ei]; var c = m.Mesh.Cells[e.Cell]; return e.Kind == P8Kind.Rect ? (c.IsBlock ? "block" : "grid") : e.Kind.ToString(); }
        Console.WriteLine("| indicator | Spearman vs true | captured by top 10 % (sum) | top 20 % (sum) | top 10 % together / uniform | top 20 % together / uniform | top-20 % kinds |");
        Console.WriteLine("|---|---|---|---|---|---|---|");
        foreach (var (name, eta) in new[] { ("(i) charge jump", etaI), ("(ii) adjoint-weighted residual", etaII), ("oracle (true change)", truth) })
        {
            double rs = Spearman(eta, truth);
            var order = Enumerable.Range(0, ne).OrderByDescending(i => eta[i]).ToArray();
            string Cap(double frac) => $"{order.Take((int)Math.Ceiling(frac * ne)).Sum(i => truth[i]) / total:P1}";
            string Group(double frac)
            {
                var pick = order.Take((int)Math.Ceiling(frac * ne)).ToList();
                var idx = m.Dedupe(coarse.Concat(pick.SelectMany(i => elems[i].Internal)));
                var (Yg, _, _) = SolvePorts(Z, idx, cs.Ports);
                return $"{Diff(S0, SOf(Yg, cs.Ports)).DS / dU:P1}";
            }
            var kinds = order.Take((int)Math.Ceiling(0.2 * ne)).GroupBy(Kind).OrderByDescending(g => g.Count()).Select(g => $"{g.Key} {g.Count()}");
            Console.WriteLine($"| {name} | {rs:F3} | {Cap(0.1)} | {Cap(0.2)} | {Group(0.1)} | {Group(0.2)} | {string.Join(", ", kinds)} |");
        }
        long extra = elems.Sum(e => (long)e.Internal.Count) * N;
        Console.WriteLine($"   (ii)'s extra fill: {elems.Sum(e => e.Internal.Count):N0} child bases × N = {extra:N0} entries " +
                          $"against N² = {(long)N * N:N0} for the coarse matrix ({(double)extra / ((long)N * N):F2}×)");
        if (Environment.GetEnvironmentVariable("PCM8_DUMP") is { } dump)
            File.WriteAllLines(Path.Combine(dump, $"rank-{fx.Name}.csv"),
                new[] { "kind,x_um,y_um,diam_um,eta_i,eta_ii,true" }
                .Concat(Enumerable.Range(0, ne).Select(i => $"{Kind(i)},{elems[i].Centroid.X * 1e6:F2},{elems[i].Centroid.Y * 1e6:F2},{elems[i].Diam * 1e6:F3},{etaI[i]:E4},{etaII[i]:E4},{truth[i]:E4}")));
    }

    internal static double Spearman(double[] a, double[] b)
    {
        double[] Ranks(double[] v)
        {
            var o = Enumerable.Range(0, v.Length).OrderBy(i => v[i]).ToArray();
            var r = new double[v.Length];
            for (int i = 0; i < o.Length;)
            {
                int j = i;
                while (j + 1 < o.Length && v[o[j + 1]] == v[o[i]]) j++;
                for (int k = i; k <= j; k++) r[o[k]] = 0.5 * (i + j);
                i = j + 1;
            }
            return r;
        }
        var ra = Ranks(a); var rb = Ranks(b);
        double ma = ra.Average(), mb = rb.Average(), sab = 0, saa = 0, sbb = 0;
        for (int i = 0; i < a.Length; i++) { sab += (ra[i] - ma) * (rb[i] - mb); saa += (ra[i] - ma) * (ra[i] - ma); sbb += (rb[i] - mb) * (rb[i] - mb); }
        return sab / Math.Sqrt(saa * sbb);
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // loop — A.3: solve → indicator → refine the top fraction (2:1 kept) → re-solve, to the tolerance
    // ══════════════════════════════════════════════════════════════════════════════════════════

    internal const double TolVswr = 1.005, TolDs = 1e-3;

    private static void Loop(Fx fx)
    {
        double frac = double.Parse(Environment.GetEnvironmentVariable("PCM8_FRAC") ?? "0.2", System.Globalization.CultureInfo.InvariantCulture);
        int maxPass = int.Parse(Environment.GetEnvironmentVariable("PCM8_PASSES") ?? "6");
        int maxN = int.Parse(Environment.GetEnvironmentVariable("PCM8_MAXN") ?? "9000");
        string ind = Environment.GetEnvironmentVariable("PCM8_IND") ?? "ii";
        var cs = Setup(fx);
        var m = cs.Model;
        int N = m.CoarseCount, P = cs.Ports.Count;
        Console.WriteLine($"## {fx.Name}: loop, top {frac:P0} by indicator ({ind}) per pass, 2:1 kept; stop at VSWR ≤ {TolVswr} and |ΔS| ≤ {TolDs}");
        Console.WriteLine("| pass | N (solved) | N filled (with candidates) | tiles | fill s | solve s | indicator s | S | VSWR vs previous | \\|ΔS\\| vs previous | VSWR / \\|ΔS\\| vs one more uniform level |");
        Console.WriteLine("|---|---|---|---|---|---|---|---|---|---|---|");
        Mat<Complex>? prev = null;
        double total = 0;
        for (int pass = 0; pass <= maxPass; pass++)
        {
            var leaves = m.Leaves().Where(l => l.Refinable).ToList();
            foreach (var l in leaves) m.Generate(l);
            var active = m.Dedupe(Enumerable.Range(0, N).Concat(m.Nodes.Where(n => n.Refined).SelectMany(n => n.Internal)));
            var cand = leaves.SelectMany(l => l.Internal).ToList();
            var all = active.Concat(cand).ToList();
            var allOnce = m.Dedupe(all);
            if (all.Count > maxN) { Console.WriteLine($"   stopped: the next fill would hold {all.Count:N0} bases (cap {maxN:N0})"); break; }
            var sw = Stopwatch.StartNew();
            var Z = m.Fill(all, cs.Pair, F, cs.Zs, out var stats);
            double tFill = sw.Elapsed.TotalSeconds; sw.Restart();
            var act = Enumerable.Range(0, active.Count).ToList();
            var (Y, I, _) = SolvePorts(Z, act, cs.Ports);
            var S = SOf(Y, cs.Ports);
            double tSolve = sw.Elapsed.TotalSeconds; sw.Restart();
            var (YU, _, _) = SolvePorts(Z, PositionsOf(all, allOnce), cs.Ports);
            var SUp = SOf(YU, cs.Ports);
            var (vU, dU) = Diff(S, SUp);
            // indicator (ii) per leaf, on the filled block
            var pos = new Dictionary<int, int>();
            for (int k = 0; k < all.Count; k++) pos[all[k]] = k;
            var eta = new double[leaves.Count];
            Parallel.For(0, leaves.Count, li =>
            {
                var C = leaves[li].Internal.Select(b => pos[b]).ToArray();
                int nc = C.Length;
                var r = new Complex[P][];
                for (int j = 0; j < P; j++)
                {
                    r[j] = new Complex[nc];
                    for (int a = 0; a < nc; a++)
                    {
                        Complex s = 0;
                        for (int k = 0; k < act.Count; k++) s += Z[C[a], k] * I[j][k];
                        r[j][a] = s;
                    }
                }
                var D = new Complex[nc, nc];
                for (int a = 0; a < nc; a++) for (int b = 0; b < nc; b++) D[a, b] = Z[C[a], C[b]];
                eta[li] = Diff(S, SOf(Plus(Y, DeltaY(r, Inverse(D))), cs.Ports)).DS;
            });
            double tInd = sw.Elapsed.TotalSeconds;
            total += tFill + tSolve + tInd;
            string vs = prev is not { } pv ? "— | —" : $"{Diff(pv, S).Vswr:F5} | {Diff(pv, S).DS:E2}";
            Console.WriteLine($"| {pass} | {active.Count:N0} | {all.Count:N0} | {stats.Tiles:N0} | {tFill:F1} | {tSolve:F1} | {tInd:F1} | {Fmt(S)} | {vs} | {vU:F5} / {dU:E2} |");
            if (Environment.GetEnvironmentVariable("PCM8_SHOWU") is not null) Console.WriteLine($"   one more uniform level (N {allOnce.Count:N0}): {Fmt(SUp)}");
            Console.Out.Flush();
            if (prev is { } pp && Diff(pp, S) is var (v, d) && v <= TolVswr && d <= TolDs)
            {
                Console.WriteLine($"   converged at pass {pass}: N {active.Count:N0}; time over all passes {total:F1} s (prototype)");
                break;
            }
            prev = S;
            // mark
            var order = Enumerable.Range(0, leaves.Count).OrderByDescending(i => eta[i]).ToList();
            int take = frac >= 1 ? leaves.Count : (int)Math.Ceiling(frac * leaves.Count);
            foreach (int i in order.Take(take)) leaves[i].Refined = true;
            Balance(m);
            if (pass == maxPass) Console.WriteLine($"   pass limit reached; time over all passes {total:F1} s (prototype)");
        }
    }

    private static List<int> PositionsOf(List<int> all, List<int> ids)
    {
        var pos = new Dictionary<int, int>();
        for (int k = 0; k < all.Count; k++) pos.TryAdd(all[k], k);
        return ids.Select(i => pos[i]).ToList();
    }

    /// <summary>2:1 — no leaf is more than one level deeper than a leaf it touches: refine the coarser one until so.</summary>
    internal static void Balance(P8Model m)
    {
        for (int guard = 0; guard < 50; guard++)
        {
            var leaves = m.Leaves().ToList();
            var adj = P8Model.Adjacency(leaves);
            bool changed = false;
            for (int i = 0; i < leaves.Count; i++)
                foreach (int j in adj[i])
                    if (leaves[j].Depth > leaves[i].Depth + 1 && leaves[i].Refinable)
                    {
                        m.Generate(leaves[i]);
                        if (!leaves[i].Refined) { leaves[i].Refined = true; changed = true; }
                    }
            if (!changed) return;
        }
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // prod — today's way: uniform density through the production mesher and the production solve (de-embedded)
    // ══════════════════════════════════════════════════════════════════════════════════════════

    private static void Prod(Fx fx)
    {
        int maxN = int.Parse(Environment.GetEnvironmentVariable("PCM8_MAXN") ?? "9000");
        var levels = new (string Name, PlanarMeshSettings Ms)[]
        {
            ("default", Product),
            ("×2 (40 cells/λ, 6 edge cells, 8 across)", Product with { Auto = false, CellsPerWavelength = 40, EdgeCells = 6, MinCellsAcrossConductor = 8 }),
            ("×4 (80 cells/λ, 12 edge cells, 16 across)", Product with { Auto = false, CellsPerWavelength = 80, EdgeCells = 12, MinCellsAcrossConductor = 16 }),
        };
        Console.WriteLine($"## {fx.Name}: production, uniform density");
        Console.WriteLine("| mesh | N | s | S (de-embedded) | VSWR / \\|ΔS\\| vs previous | raw S |");
        Console.WriteLine("|---|---|---|---|---|---|");
        Mat<Complex>? prev = null;
        foreach (var (name, ms) in levels)
        {
            int n = Prepare(fx, ms).Report.UnknownCount;
            if (n > maxN) { Console.WriteLine($"| {name} | {n:N0} | not solved (cap {maxN:N0}) | | | |"); continue; }
            var sw = Stopwatch.StartNew();
            var st = PlanarSolveSettings.Default with
            {
                Fill = PlanarFillSettings.Default with { EdgePortReturn = PlanarEdgePortReturn.Ground },
            };
            var r = new PlanarKernel().Solve(fx.Problem, ms, fx.Ports, [F], st);
            double t = sw.Elapsed.TotalSeconds;
            var pt = r.Solve.Points[0];
            string vs = prev is { } pv ? $"{Diff(pv, pt.S).Vswr:F5} / {Diff(pv, pt.S).DS:E2}" : "—";
            Console.WriteLine($"| {name} | {r.MeshReport.UnknownCount:N0} | {t:F1} | {Fmt(pt.S)} | {vs} | {Fmt(pt.RawS)} |");
            Console.Out.Flush();
            prev = pt.S;
        }
    }
}
