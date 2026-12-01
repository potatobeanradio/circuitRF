// PCM-3 — the rotation oracle and the bend, on the prototype solver (Solve.cs).
//
//   check   : the prototype's Z against PlanarFill.Fill on a staircase mesh, same rooftops, same order.
//   lines   : γ of an oblique GaAs line at 0/15/45° by line-length differencing, staircase vs band.
//   bend    : γ along a curved line (MCurve's W and R), arc 90° vs 180°, curved rows vs a staircase ladder.
//
// Line-length differencing: T(L₂)·T(L₁)⁻¹ = P·T_line(ΔL)·P⁻¹ whatever the ports, feeds and bends are, provided they are
// the same in both, so its eigenvalues are e^{±γΔL}. Gap ports sit in the Manhattan feeds.

using System.Diagnostics;
using System.Numerics;
using CircuitRF.Engine.Mom;

internal static class Experiments
{
    private const double Sigma = 5.8e7, Thick = 4e-6;

    public static void Run(string outDir, string which)
    {
        var sb = new System.Text.StringBuilder();
        void Say(string s) { Console.WriteLine(s); sb.AppendLine(s); }
        if (which.Contains("debug")) Debug(Say);
        if (which.Contains("check")) Check(Say);
        if (which.Contains("lines")) Lines(Say);
        if (which.Contains("cutfit")) CutFit.Lines(Say);
        if (which.Contains("bend")) Bend(Say);
        File.AppendAllText(Path.Combine(outDir, "pcm3-report.md"), sb.ToString());
    }

    // ── staircase → prototype mesh, keeping each rooftop's face for the ports ───────────────────────────
    internal sealed record GridFace(int Basis, bool AlongX, double Face, double Lo, double Hi);

    internal static (SMesh M, List<GridFace> Faces) FromGrid(PlanarMesh mesh, Func<int, bool> keep)
    {
        var m = new SMesh();
        var elemOf = new Dictionary<int, int>();
        int E(int ci)
        {
            if (elemOf.TryGetValue(ci, out int e)) return e;
            var c = mesh.Cells[ci];
            return elemOf[ci] = m.Elem([new(c.XMin, c.YMin), new(c.XMax, c.YMin), new(c.XMax, c.YMax), new(c.XMin, c.YMax)]);
        }
        var faces = new List<GridFace>();
        foreach (var b in mesh.Bases)
        {
            if (b.Direction == PlanarBasisDirection.Z || b.AttachesToGround) continue;
            if (!keep(b.CellA) || !keep(b.CellB)) continue;
            var a = mesh.Cells[b.CellA]; var c = mesh.Cells[b.CellB];
            bool x = b.Direction == PlanarBasisDirection.X;
            Pt s = x ? new Pt(1, 0) : new Pt(0, 1);
            var h0 = m.Quad(E(b.CellA), s, new Pt(a.XMin, a.YMin), +1);
            var h1 = m.Quad(E(b.CellB), s, new Pt(c.XMax, c.YMax), -1);
            m.Bases.Add(new SBasis(h0, h1));
            faces.Add(new GridFace(m.Bases.Count - 1, x, x ? a.XMax : a.YMax, x ? a.YMin : a.XMin, x ? a.YMax : a.XMax));
        }
        return (m, faces);
    }

    /// <summary>Face positions of along-x rooftops crossing the feed [lo, hi], as distances from x0 in direction dir.</summary>
    private static List<double> OffsetsFrom(List<GridFace> faces, double x0, int dir, double lo, double hi) =>
        faces.Where(f => f.AlongX && f.Lo >= lo - 1e-12 && f.Hi <= hi + 1e-12).Select(f => dir * (f.Face - x0)).Where(v => v > 0).Distinct().ToList();

    /// <summary>A port position both meshes have within 1 µm (the shipped grid nudges its lines as the layout's length
    /// changes), nearest mid-feed; returns each mesh's own face position and the largest mismatch.</summary>
    private static (double[] Each, double Mismatch) CommonOffset(List<double>[] sets, double near)
    {
        double best = double.PositiveInfinity; double[]? pick = null; double mis = 0;
        foreach (var v in sets[0])
        {
            var each = new double[sets.Length];
            each[0] = v;
            double worst = 0; bool ok = true;
            for (int k = 1; k < sets.Length; k++)
            {
                double u = sets[k].OrderBy(x => Math.Abs(x - v)).First();
                if (Math.Abs(u - v) > 0.2e-6) { ok = false; break; }
                each[k] = u; worst = Math.Max(worst, Math.Abs(u - v));
            }
            if (!ok) continue;
            double score = Math.Abs(v - near);
            if (score < best) { best = score; pick = each; mis = worst; }
        }
        if (pick is null) throw new InvalidOperationException("the two meshes share no port position within 1 µm");
        return (pick, mis);
    }

    private static List<(int, double)> PortAt(List<GridFace> faces, bool alongX, double near, double lo, double hi)
    {
        // the face line nearest `near` that crosses the feed [lo, hi]
        var cands = faces.Where(f => f.AlongX == alongX && f.Lo >= lo - 1e-12 && f.Hi <= hi + 1e-12).Select(f => f.Face).Distinct().ToList();
        double best = cands.OrderBy(v => Math.Abs(v - near)).First();
        return faces.Where(f => f.AlongX == alongX && f.Face == best && f.Lo >= lo - 1e-12 && f.Hi <= hi + 1e-12).Select(f => (f.Basis, 1.0)).ToList();
    }

    // ── band → prototype mesh ───────────────────────────────────────────────────────────────────────────
    private static (SMesh M, List<GridFace> Faces) FromBand(Fixture fx, PlanarMesh mesh, BandResult res)
    {
        var (m, f, _) = FromBandCuts(fx, mesh, res);
        return (m, f);
    }

    /// <summary>The band mesh, and each stack's along-cuts: the face midpoint and every row's along rooftop across it.</summary>
    internal static (SMesh M, List<GridFace> Faces, List<(Pt Mid, List<(int, double)> Bases)> Cuts) FromBandCuts(Fixture fx, PlanarMesh mesh, BandResult res)
    {
        var cutList = new List<(Pt Mid, List<(int, double)> Bases)>();
        var (m, faces) = FromGrid(mesh, ci => !res.Removed[mesh.Cells[ci].IX, mesh.Cells[ci].IY]);
        static Pt Mt(Pt p) => new(p.X * 1e-6, p.Y * 1e-6);
        var V = res.Verts;
        // stacks
        var rectRings = new List<Pt[]>();
        foreach (var st in res.Stacks)
        {
            int nR = st.Rows;
            var ids = st.Rects.Select(r => m.Elem(r.Select(Mt).ToArray())).ToArray();
            foreach (var r in st.Rects) rectRings.Add(r.Select(Mt).ToArray());
            for (int i = 0; i < st.Along; i++)
                for (int j = 0; j < nR; j++)
                {
                    var r = st.Rects[i * nR + j].Select(Mt).ToArray();
                    Pt s = (r[1] - r[0]).Unit, n = (r[3] - r[0]).Unit;
                    if (i + 1 < st.Along)
                    {
                        var r2 = st.Rects[(i + 1) * nR + j].Select(Mt).ToArray();
                        m.Bases.Add(new SBasis(m.Quad(ids[i * nR + j], s, r[0], +1), m.Quad(ids[(i + 1) * nR + j], s, r2[1], -1)));
                        if (j == 0) cutList.Add((0.5 * (r[1] + st.Rects[i * nR + nR - 1].Select(Mt).ToArray()[2]), []));
                        cutList[^1].Bases.Add((m.Bases.Count - 1, 1.0));
                    }
                    if (j + 1 < nR)
                    {
                        var r2 = st.Rects[i * nR + j + 1].Select(Mt).ToArray();
                        m.Bases.Add(new SBasis(m.Quad(ids[i * nR + j], n, r[0], +1), m.Quad(ids[i * nR + j + 1], n, r2[3], -1)));
                    }
                }
        }
        // triangles
        var triIds = res.Tris.Select(t => m.Elem([Mt(V[t.A]), Mt(V[t.B]), Mt(V[t.C])])).ToArray();
        var byEdge = new Dictionary<long, List<int>>();
        for (int t = 0; t < res.Tris.Count; t++)
        {
            var (a, b, c) = res.Tris[t];
            foreach (var (u, w) in new[] { (a, b), (b, c), (c, a) })
            {
                long k = Cdt.EdgeKey(u, w);
                if (!byEdge.TryGetValue(k, out var l)) byEdge[k] = l = [];
                l.Add(t);
            }
        }
        double[] gx = mesh.GridX.ToArray(), gy = mesh.GridY.ToArray();
        var cellAt = new Dictionary<(int, int), int>();
        for (int i = 0; i < mesh.Cells.Count; i++) cellAt[(mesh.Cells[i].IX, mesh.Cells[i].IY)] = i;
        int Free(int t, int u, int w) { var (a, b, c) = res.Tris[t]; return a != u && a != w ? a : b != u && b != w ? b : c; }
        foreach (var (k, l) in byEdge.OrderBy(kv => kv.Key))
        {
            int u = (int)(k >> 32), w = (int)(k & 0xFFFFFFFF);
            if (l.Count == 2)
            {
                m.Bases.Add(new SBasis(m.Tri(triIds[l[0]], Mt(V[Free(l[0], u, w)]), +1), m.Tri(triIds[l[1]], Mt(V[Free(l[1], u, w)]), -1)));
                continue;
            }
            Pt pu = V[u], pw = V[w], mid = 0.5 * (pu + pw);
            int t0 = l[0];
            Pt third = V[Free(t0, u, w)];
            Pt nrm = (pw - pu).Left.Unit;
            if (nrm.Dot(third - mid) > 0) nrm = -1 * nrm;
            Pt q = mid + 1e-5 * nrm;
            Pt[]? coarse = null;
            int ix = Band.Cell(gx.Select(v => v * 1e6).ToArray(), q.X), iy = Band.Cell(gy.Select(v => v * 1e6).ToArray(), q.Y);
            if (ix >= 0 && iy >= 0 && !res.Removed[ix, iy] && cellAt.TryGetValue((ix, iy), out int ci))
            {
                var c = mesh.Cells[ci];
                coarse = [new(c.XMin, c.YMin), new(c.XMax, c.YMin), new(c.XMax, c.YMax), new(c.XMin, c.YMax)];
            }
            else
            {
                Pt qm = Mt(q);
                coarse = rectRings.FirstOrDefault(r => Band.InConvex(r, qm));
            }
            if (coarse is null) continue;   // the outline
            var ch = m.CoarseHalf(coarse, Mt(pu), Mt(pw), +1);
            m.Bases.Add(new SBasis(ch, m.Tri(triIds[t0], Mt(third), -1)));
        }
        return (m, faces, cutList);
    }

    private static void Debug(Action<string> say)
    {
        double f = 10e9;
        foreach (double L in new[] { 720.0, 1440 })
        {
            var fx = new Fixture("line 0°", "GaAs", GroundedSlab.GaAsStarter, 20e9, [Fixtures.ZLine(72, 0, 216, L)]);
            var mesh = Spike.Mesh(Spike.Problem(fx), new PlanarMeshSettings()).Mesh;
            var (m, faces) = FromGrid(mesh, _ => true);
            var p1 = PortAt(faces, true, 108e-6, -36e-6, 36e-6);
            var p2 = PortAt(faces, true, (216 + L + 108) * 1e-6, -36e-6, 36e-6);
            var faceX = faces.Where(q => p1.Any(p => p.Item1 == q.Basis)).Select(q => q.Face).Distinct();
            var faceX2 = faces.Where(q => p2.Any(p => p.Item1 == q.Basis)).Select(q => q.Face).Distinct();
            var z = Proto.Fill(m, Proto.BuildCores(m), fx.Slab, f, Sigma, Thick, loss: true);
            var Y = Proto.PortY(z, [p1, p2]);
            var T = Proto.Abcd(Y);
            Complex det = T[0, 0] * T[1, 1] - T[0, 1] * T[1, 0];
            say($"L={L}: port faces x = {string.Join(",", faceX.Select(v => (v * 1e6).ToString("F1")))} / {string.Join(",", faceX2.Select(v => (v * 1e6).ToString("F1")))} µm, {p1.Count}/{p2.Count} bases; " +
                $"Y = [{Y[0, 0]:G4} {Y[0, 1]:G4}; {Y[1, 0]:G4} {Y[1, 1]:G4}]; AD−BC = {det:G6}; A = {T[0, 0]:G5} D = {T[1, 1]:G5}");
        }
    }

    // ── check ───────────────────────────────────────────────────────────────────────────────────────────
    private static void Check(Action<string> say)
    {
        var fx = new Fixture("line 0°", "GaAs", GroundedSlab.GaAsStarter, 20e9, [Fixtures.ZLine(72, 0, 216, 720)]);
        var mesh = Spike.Mesh(Spike.Problem(fx), new PlanarMeshSettings()).Mesh;
        var (m, _) = FromGrid(mesh, _ => true);
        double f = 10e9, w = 2 * Math.PI * f;
        var sw = Stopwatch.StartNew();
        var cores = Proto.BuildCores(m);
        var zp = Proto.Fill(m, cores, fx.Slab, f, Sigma, Thick, loss: false);
        double tp = sw.Elapsed.TotalSeconds;
        var pc = PlanarFill.BuildCores(mesh);
        var pair = PlanarKernelPair.Fit(fx.Slab, f).For(pc, PlanarExtractionOrder.Constant);
        var zr = PlanarFill.Fill(pc, pair.VectorPotential, pair.Scalar, w);
        double worst = 0, worstDiag = 0, scale = 0;
        int n = m.Bases.Count;
        for (int i = 0; i < n; i++) for (int j = 0; j < n; j++) scale = Math.Max(scale, zr[i, j].Magnitude);
        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++)
            {
                double d = (zp[i, j] - zr[i, j]).Magnitude;
                worst = Math.Max(worst, d / scale);
                if (i == j) worstDiag = Math.Max(worstDiag, d / zr[i, i].Magnitude);
            }
        say("### Check — prototype Z against PlanarFill.Fill (GaAs 72 µm line, staircase, 10 GHz)");
        say("");
        say($"N = {n}, elements = {m.Elems.Count}. Largest |ΔZ| / max|Z| = {worst:E2}; largest diagonal |ΔZ|/|Z| = {worstDiag:E2}. Prototype fill {tp:F1} s.");
        say("");
    }

    // ── lines ───────────────────────────────────────────────────────────────────────────────────────────
    private static void Lines(Action<string> say)
    {
        const double W = 72, Feed = 1000, L1 = 720, L2 = 2160, PortOff = 500;
        double[] freqs = [5e9, 10e9, 20e9];
        var st = new PlanarMeshSettings();
        say("### Lines — γ of an oblique 72 µm GaAs line by line-length differencing (ΔL = 1,440 µm, 1 mm feeds, gap ports pinned 500 µm from each open end)");
        say("");
        say("β/k₀ (effective index) and α (dB/mm) at 5 / 10 / 20 GHz; Δ columns against the 0° row of the same representation.");
        say("");
        say("| θ | mesh | N (L₁ / L₂) | β/k₀ @5 | @10 | @20 | α dB/mm @5 | @10 | @20 | max |Δβ|/β vs 0° | max |Δα|/α vs 0° | s |");
        say("|---|---|---|---|---|---|---|---|---|---|---|---|");
        var zero = new Dictionary<string, Complex[]>();
        var portNote = new List<string>();
        foreach (double deg in new[] { 0.0, 15, 45 })
            foreach (string rep in new[] { "staircase", "band" })
            {
                if (deg == 0 && rep == "band") continue;          // at 0° the band is the staircase, bit for bit (PCM-2)
                var sw = Stopwatch.StartNew();
                var t = new Complex[2][][,];
                int[] ns = new int[2];
                double th = deg * Math.PI / 180;
                var built = new (SMesh M, List<GridFace> F, double XEnd, double YR)[2];
                for (int li = 0; li < 2; li++)
                {
                    double L = li == 0 ? L1 : L2;
                    var ring = Fixtures.ZLine(W, deg, Feed, L, PortOff);
                    var fx = new Fixture("line", "GaAs", GroundedSlab.GaAsStarter, 20e9, [ring]);
                    var mesh = Spike.Mesh(Spike.Problem(fx), st).Mesh;
                    SMesh m; List<GridFace> faces;
                    if (rep == "staircase") (m, faces) = FromGrid(mesh, _ => true);
                    else { var (_, res) = Spike.BuildBand(fx, mesh, st); (m, faces) = FromBand(fx, mesh, res); }
                    built[li] = (m, faces, (2 * Feed + L * Math.Cos(th)) * 1e-6, L * Math.Sin(th) * 1e-6);
                }
                // each port at a distance from its feed's open end that BOTH meshes have a face at, nearest mid-feed
                var (o1, m1) = CommonOffset(built.Select(b => OffsetsFrom(b.F, 0.0, +1, -0.5 * W * 1e-6, 0.5 * W * 1e-6)).ToArray(), PortOff * 1e-6);
                var (o2, m2) = CommonOffset(built.Select(b => OffsetsFrom(b.F, b.XEnd, -1, b.YR - 0.5 * W * 1e-6, b.YR + 0.5 * W * 1e-6)).ToArray(), PortOff * 1e-6);
                for (int li = 0; li < 2; li++)
                {
                    var (m, faces, xEnd, yR) = built[li];
                    ns[li] = m.Bases.Count;
                    var p1 = PortAt(faces, true, o1[li], -0.5 * W * 1e-6, 0.5 * W * 1e-6);
                    var p2 = PortAt(faces, true, xEnd - o2[li], yR - 0.5 * W * 1e-6, yR + 0.5 * W * 1e-6);
                    var cores = Proto.BuildCores(m);
                    t[li] = new Complex[freqs.Length][,];
                    for (int fi = 0; fi < freqs.Length; fi++)
                    {
                        var z = Proto.Fill(m, cores, GroundedSlab.GaAsStarter, freqs[fi], Sigma, Thick, loss: true);
                        t[li][fi] = Proto.Abcd(Proto.PortY(z, [p1, p2]));
                    }
                }
                portNote.Add($"{deg:F0}° {rep}: ports {o1[0] * 1e6:F2} µm and {o2[0] * 1e6:F2} µm from the open ends; the two lengths' ports differ by {m1 * 1e6:F3} / {m2 * 1e6:F3} µm");
                var g = new Complex[freqs.Length];
                for (int fi = 0; fi < freqs.Length; fi++)
                {
                    double k0 = 2 * Math.PI * freqs[fi] / Proto.C0;
                    g[fi] = Proto.Gamma(t[1][fi], t[0][fi], (L2 - L1) * 1e-6, 2.8 * k0);
                }
                if (deg == 0) zero[rep] = g;
                var z0 = zero["staircase"];
                string Neff(int fi) => (g[fi].Imaginary / (2 * Math.PI * freqs[fi] / Proto.C0)).ToString("F4");
                string Alpha(int fi) => (g[fi].Real * 8.685889638 / 1000).ToString("F4");
                double dB = Enumerable.Range(0, freqs.Length).Max(fi => Math.Abs(g[fi].Imaginary - z0[fi].Imaginary) / z0[fi].Imaginary);
                double dA = Enumerable.Range(0, freqs.Length).Max(fi => Math.Abs(g[fi].Real - z0[fi].Real) / z0[fi].Real);
                say($"| {deg:F0}° | {rep} | {ns[0]} / {ns[1]} | {Neff(0)} | {Neff(1)} | {Neff(2)} | {Alpha(0)} | {Alpha(1)} | {Alpha(2)} | {dB:P2} | {dA:P1} | {sw.Elapsed.TotalSeconds:F0} |");
            }
        say("");
        foreach (var n in portNote) say("- " + n);
        say("");
    }

    // ── the bend ────────────────────────────────────────────────────────────────────────────────────────
    // Self-built meshes only: feeds of rectangles on the 0° line's rows, then either a straight middle (the check that
    // differencing reproduces the standing-wave fit's β) or a curved-row arc. The two lengths' meshes are identical
    // outside the middle by construction, which the shipped tensor grid cannot give.
    private static void Bend(Action<string> say)
    {
        const double W = 72, Lf = 400;
        double[] freqs = [10e9, 20e9, 30e9];
        var st = new PlanarMeshSettings();
        var strip = new PlanarProblem([new PlanarConductorLayer("Metal",
            [new PlanarPolygon([new EmPoint(0, 0), new EmPoint(400e-6, 0), new EmPoint(400e-6, W * 1e-6), new EmPoint(0, W * 1e-6)])],
            Sigma, Thick)], GroundedSlab.GaAsStarter, 30e9);
        var sm = Spike.Mesh(strip, st).Mesh;
        var ys = sm.GridY.Select(v => (v - sm.GridY[0]) * 1e6).Where(v => v <= W + 1e-6).ToList(); ys[^1] = W;
        var xs = sm.GridX.Select(v => (v - sm.GridX[0]) * 1e6).ToArray();
        double pitch = xs.Zip(xs.Skip(1), (a, b) => b - a).Max();
        say($"### Bend — β along a curved 72 µm GaAs line by differencing two self-built meshes (feeds {Lf} µm, gap at mid-feed)");
        say("");
        say($"Rows across = the 0° line's {ys.Count - 1} rows; along pitch {pitch:F1} µm. β/k₀ and α (dB/mm) at 10 / 20 / 30 GHz.");
        say("");
        say("| middle | N (short / long) | ΔL µm | β/k₀ @10 | @20 | @30 | α @10 | @20 | @30 | s |");
        say("|---|---|---|---|---|---|---|---|---|---|");

        void Row(string name, double dL, Func<int, (SMesh M, List<(int, double)> P1, List<(int, double)> P2)> build)
        {
            var sw = Stopwatch.StartNew();
            var t = new Complex[2][][,]; int[] ns = new int[2];
            for (int li = 0; li < 2; li++)
            {
                var (m, p1, p2) = build(li);
                ns[li] = m.Bases.Count;
                var cores = Proto.BuildCores(m);
                t[li] = new Complex[freqs.Length][,];
                for (int fi = 0; fi < freqs.Length; fi++)
                {
                    var z = Proto.Fill(m, cores, GroundedSlab.GaAsStarter, freqs[fi], Sigma, Thick, loss: true);
                    t[li][fi] = Proto.Abcd(Proto.PortY(z, [p1, p2]));
                }
            }
            var g = Enumerable.Range(0, freqs.Length).Select(fi =>
                Proto.Gamma(t[1][fi], t[0][fi], dL * 1e-6, 2.9 * 2 * Math.PI * freqs[fi] / Proto.C0)).ToArray();
            string Ne(int fi) => (g[fi].Imaginary / (2 * Math.PI * freqs[fi] / Proto.C0)).ToString("F4");
            string Al(int fi) => (g[fi].Real * 8.685889638 / 1000).ToString("F4");
            say($"| {name} | {ns[0]} / {ns[1]} | {dL:F0} | {Ne(0)} | {Ne(1)} | {Ne(2)} | {Al(0)} | {Al(1)} | {Al(2)} | {sw.Elapsed.TotalSeconds:F0} |");
        }

        Row("straight (check)", 720, li => StraightRows(li == 0 ? 720 : 1440, W, Lf, ys, pitch));
        foreach (double R in new[] { 216.0, 1000 })
        {
            double rOut = R + W / 2, step = 2 * Math.Acos(1 - 1.0 / rOut);
            int segPer90 = (int)Math.Ceiling(0.5 * Math.PI / step);
            Row($"curved rows, R = {R:F0} µm, 90° vs 180° ({segPer90} / {2 * segPer90} segments)", R * Math.PI / 2,
                li => CurvedRows(li == 0 ? 90 : 180, R, W, Lf, ys, pitch, segPer90));
            if (R < 500)
                Row($"triangles ≤ 10 µm (reference: current in every direction), R = {R:F0} µm", R * Math.PI / 2,
                    li => TriArc(li == 0 ? 90 : 180, R, W, Lf, ys, pitch, segPer90, 10));
        }
        say("");
    }

    /// <summary>The arc of CurvedRows filled with quality triangles of edge ≲ h instead, the same feeds, the same end
    /// cuts: a reference that carries current in every direction inside the bend.</summary>
    private static (SMesh, List<(int, double)>, List<(int, double)>) TriArc(double ang, double R, double W, double Lf,
                                                                            List<double> ys, double pitch, int segPer90, double h)
    {
        var m = new SMesh();
        int rows = ys.Count - 1;
        static Pt Mt(Pt p) => new(p.X * 1e-6, p.Y * 1e-6);
        int nSeg = (int)Math.Round(segPer90 * ang / 90);
        double dTh = ang * Math.PI / 180 / nSeg, rOut = R + W / 2, a0 = -0.5 * Math.PI;
        Pt P(int k, int j) { double th = a0 + dTh * k, rr = rOut - ys[j]; return new Pt(rr * Math.Cos(th), rr * Math.Sin(th)); }
        // the arc's outline in order: outer edge, end cut, inner edge back, start cut
        var ring = new List<Pt>();
        for (int k = 0; k <= nSeg; k++) ring.Add(P(k, 0));
        for (int j = 1; j <= rows; j++) ring.Add(P(nSeg, j));
        for (int k = nSeg - 1; k >= 0; k--) ring.Add(P(k, rows));
        for (int j = rows - 1; j >= 1; j--) ring.Add(P(0, j));
        var poly = Fixtures.Ccw(ring.ToArray());
        var cdt = new Cdt(-rOut - 10, -rOut - 10, rOut + 10, rOut + 10, 1e-6);
        var idx = poly.Select(p => cdt.Insert(p, input: true)).ToArray();
        for (int i = 0; i < idx.Length; i++) cdt.InsertSegment(idx[i], idx[(i + 1) % idx.Length]);
        bool In(Pt p)
        {
            bool inside = false;
            for (int i = 0, j = poly.Length - 1; i < poly.Length; j = i++)
                if ((poly[i].Y > p.Y) != (poly[j].Y > p.Y) && p.X < (poly[j].X - poly[i].X) * (p.Y - poly[i].Y) / (poly[j].Y - poly[i].Y) + poly[i].X) inside = !inside;
            return inside;
        }
        cdt.Refine(In, _ => h / Math.Sqrt(3), 20.7, 0.05 * (ys[1] - ys[0]), 200_000);
        var tris = cdt.LiveTriangles().Where(t => !cdt.IsSuper(t.A) && !cdt.IsSuper(t.B) && !cdt.IsSuper(t.C)
                                                  && In((1.0 / 3) * (cdt.V[t.A] + cdt.V[t.B] + cdt.V[t.C]))).ToList();
        var V = cdt.V;
        var tid = tris.Select(t => m.Elem([Mt(V[t.A]), Mt(V[t.B]), Mt(V[t.C])])).ToArray();

        // feeds, exactly as CurvedRows builds them
        int nF = Math.Max(2, (int)Math.Ceiling(Lf / pitch)); if (nF % 2 == 1) nF++;
        Pt F1(int i, int j) => new(-Lf + Lf * i / nF, -rOut + ys[j]);
        double aE = a0 + ang * Math.PI / 180;
        Pt dir = new(-Math.Sin(aE), Math.Cos(aE));
        Pt F2(int i, int j) => P(nSeg, j) + (Lf * i / nF) * dir;
        var f1 = new int[nF, rows]; var f2 = new int[nF, rows];
        for (int i = 0; i < nF; i++) for (int j = 0; j < rows; j++)
        {
            f1[i, j] = m.Elem([Mt(F1(i, j)), Mt(F1(i + 1, j)), Mt(F1(i + 1, j + 1)), Mt(F1(i, j + 1))]);
            f2[i, j] = m.Elem([Mt(F2(i, j)), Mt(F2(i + 1, j)), Mt(F2(i + 1, j + 1)), Mt(F2(i, j + 1))]);
        }
        var port1 = new List<(int, double)>(); var port2 = new List<(int, double)>();
        Pt across2 = (F2(0, 1) - F2(0, 0)).Unit;
        for (int i = 0; i < nF; i++)
            for (int j = 0; j < rows; j++)
            {
                if (i + 1 < nF)
                {
                    m.Bases.Add(new SBasis(m.Quad(f1[i, j], new(1, 0), Mt(F1(i, j)), +1), m.Quad(f1[i + 1, j], new(1, 0), Mt(F1(i + 2, j)), -1)));
                    if (i + 1 == nF / 2) port1.Add((m.Bases.Count - 1, 1.0));
                    m.Bases.Add(new SBasis(m.Quad(f2[i, j], dir, Mt(F2(i, j)), +1), m.Quad(f2[i + 1, j], dir, Mt(F2(i + 2, j)), -1)));
                    if (i + 1 == nF / 2) port2.Add((m.Bases.Count - 1, 1.0));
                }
                if (j + 1 < rows)
                {
                    m.Bases.Add(new SBasis(m.Quad(f1[i, j], new(0, 1), Mt(F1(i, j)), +1), m.Quad(f1[i, j + 1], new(0, 1), Mt(F1(i, j + 2)), -1)));
                    m.Bases.Add(new SBasis(m.Quad(f2[i, j], across2, Mt(F2(i, j)), +1), m.Quad(f2[i, j + 1], across2, Mt(F2(i, j + 2)), -1)));
                }
            }
        // triangle bases: shared edges, and edges on the end cuts against the feed cell of that row
        var byEdge = new Dictionary<long, List<int>>();
        for (int t = 0; t < tris.Count; t++)
            foreach (var (u, w) in new[] { (tris[t].A, tris[t].B), (tris[t].B, tris[t].C), (tris[t].C, tris[t].A) })
            {
                long k = Cdt.EdgeKey(u, w);
                if (!byEdge.TryGetValue(k, out var l)) byEdge[k] = l = [];
                l.Add(t);
            }
        int Free(int t, int u, int w) { var (a, b, c) = tris[t]; return a != u && a != w ? a : b != u && b != w ? b : c; }
        Pt[] Ring1(int j) => [F1(nF - 1, j), F1(nF, j), F1(nF, j + 1), F1(nF - 1, j + 1)];
        Pt[] Ring2(int j) => [F2(0, j), F2(1, j), F2(1, j + 1), F2(0, j + 1)];
        foreach (var (k, l) in byEdge.OrderBy(kv => kv.Key))
        {
            int u = (int)(k >> 32), w = (int)(k & 0xFFFFFFFF);
            if (l.Count == 2)
            {
                m.Bases.Add(new SBasis(m.Tri(tid[l[0]], Mt(V[Free(l[0], u, w)]), +1), m.Tri(tid[l[1]], Mt(V[Free(l[1], u, w)]), -1)));
                continue;
            }
            Pt mid = 0.5 * (V[u] + V[w]);
            Pt[]? coarse = null;
            if (Math.Abs(mid.X) < 1e-6 && mid.Y < 0) { for (int j = 0; j < rows; j++) if (InSpan(F1(nF, j), F1(nF, j + 1), mid)) coarse = Ring1(j); }
            else
                for (int j = 0; j < rows; j++) if (InSpan(F2(0, j), F2(0, j + 1), mid) && OnLine(F2(0, 0), F2(0, rows), mid)) coarse = Ring2(j);
            if (coarse is null) continue;
            var ch = m.CoarseHalf(coarse.Select(Mt).ToArray(), Mt(V[u]), Mt(V[w]), +1);
            m.Bases.Add(new SBasis(ch, m.Tri(tid[l[0]], Mt(V[Free(l[0], u, w)]), -1)));
        }
        return (m, port1, port2);
    }

    private static bool InSpan(Pt a, Pt b, Pt p) { Pt d = b - a; double t = (p - a).Dot(d) / d.Dot(d); return t >= -1e-9 && t <= 1 + 1e-9 && Math.Abs(d.Cross(p - a)) / d.Len < 1e-6; }
    private static bool OnLine(Pt a, Pt b, Pt p) { Pt d = b - a; return Math.Abs(d.Cross(p - a)) / d.Len < 1e-6; }

    /// <summary>A straight line of feeds and a middle, all rectangles on the given rows; ports at mid-feed.</summary>
    private static (SMesh, List<(int, double)>, List<(int, double)>) StraightRows(double mid, double W, double Lf, List<double> ys, double pitch)
    {
        var m = new SMesh();
        static Pt Mt(Pt p) => new(p.X * 1e-6, p.Y * 1e-6);
        int nF = Math.Max(2, (int)Math.Ceiling(Lf / pitch)); if (nF % 2 == 1) nF++;
        int nM = Math.Max(1, (int)Math.Ceiling(mid / pitch));
        var x = new List<double>();
        for (int i = 0; i <= nF; i++) x.Add(Lf * i / nF);
        for (int i = 1; i <= nM; i++) x.Add(Lf + mid * i / nM);
        for (int i = 1; i <= nF; i++) x.Add(Lf + mid + Lf * i / nF);
        int nx = x.Count - 1, rows = ys.Count - 1;
        var id = new int[nx, rows];
        for (int i = 0; i < nx; i++) for (int j = 0; j < rows; j++)
            id[i, j] = m.Elem([Mt(new(x[i], ys[j])), Mt(new(x[i + 1], ys[j])), Mt(new(x[i + 1], ys[j + 1])), Mt(new(x[i], ys[j + 1]))]);
        var p1 = new List<(int, double)>(); var p2 = new List<(int, double)>();
        for (int i = 0; i < nx; i++)
            for (int j = 0; j < rows; j++)
            {
                if (i + 1 < nx)
                {
                    m.Bases.Add(new SBasis(m.Quad(id[i, j], new(1, 0), Mt(new(x[i], 0)), +1), m.Quad(id[i + 1, j], new(1, 0), Mt(new(x[i + 2], 0)), -1)));
                    if (i + 1 == nF / 2) p1.Add((m.Bases.Count - 1, 1.0));
                    if (i + 1 == nx - nF / 2) p2.Add((m.Bases.Count - 1, 1.0));
                }
                if (j + 1 < rows)
                    m.Bases.Add(new SBasis(m.Quad(id[i, j], new(0, 1), Mt(new(0, ys[j])), +1), m.Quad(id[i, j + 1], new(0, 1), Mt(new(0, ys[j + 2])), -1)));
            }
        return (m, p1, p2);
    }

    private static List<Pt[]> Union(List<Pt[]> rings)
    {
        // in integer picometres: exact, and Clipper's integer path takes no precision argument
        var paths = new Clipper2Lib.Paths64(rings.Select(r => new Clipper2Lib.Path64(r.Select(p => new Clipper2Lib.Point64((long)Math.Round(p.X * 1e6), (long)Math.Round(p.Y * 1e6))))));
        var u = Clipper2Lib.Clipper.Union(paths, Clipper2Lib.FillRule.NonZero);
        return u.Select(p => p.Select(q => new Pt(q.X * 1e-6, q.Y * 1e-6)).ToArray()).ToList();
    }

    /// <summary>Curved rows on the arc, rectangles on the feeds, every row shared across the joints. Along-the-line
    /// bases everywhere; across-the-line bases only in the feeds (a curved row has none).</summary>
    private static (SMesh, List<(int, double)>, List<(int, double)>) CurvedRows(double ang, double R, double W, double Lf,
                                                                                List<double> ys, double pitch, int segPer90)
    {
        var m = new SMesh();
        int rows = ys.Count - 1;
        static Pt Mt(Pt p) => new(p.X * 1e-6, p.Y * 1e-6);
        int nSeg = (int)Math.Round(segPer90 * ang / 90);
        double dTh = ang * Math.PI / 180 / nSeg, rOut = R + W / 2, a0 = -0.5 * Math.PI;
        double chord = 2 * R * Math.Sin(dTh / 2);
        int sub = Math.Max(1, (int)Math.Ceiling(chord / pitch));
        int nCut = nSeg * sub;
        // arc cells [k, j]: k along (0..nCut-1), j across from the OUTER edge
        Pt P(int k, int j)
        {
            int seg = Math.Min(k / sub, nSeg - 1);
            double th = a0 + dTh * k / sub, mid = a0 + dTh * (seg + 0.5);
            // row j's vertices sit at radius rOut − ys[j] on every cut through a flattened vertex, exactly where the
            // drawn polygon's own vertices are for j = 0 and j = rows; a sub-cut lies on that row's chord
            double ap = (rOut - ys[j]) * Math.Cos(dTh / 2);
            double rr = ap / Math.Cos(th - mid);
            return new Pt(rr * Math.Cos(th), rr * Math.Sin(th));
        }
        var arc = new int[nCut, rows];
        for (int k = 0; k < nCut; k++) for (int j = 0; j < rows; j++)
            arc[k, j] = m.Elem([Mt(P(k, j)), Mt(P(k + 1, j)), Mt(P(k + 1, j + 1)), Mt(P(k, j + 1))]);
        // feed 1: x ∈ [−Lf, 0], rows match the arc's at its start cut (outer edge at y = −R − W/2)
        int nF = Math.Max(2, (int)Math.Ceiling(Lf / pitch));
        if (nF % 2 == 1) nF++;
        var f1 = new int[nF, rows];
        Pt F1(int i, int j) => new(-Lf + Lf * i / nF, -rOut + ys[j]);
        for (int i = 0; i < nF; i++) for (int j = 0; j < rows; j++)
            f1[i, j] = m.Elem([Mt(F1(i, j)), Mt(F1(i + 1, j)), Mt(F1(i + 1, j + 1)), Mt(F1(i, j + 1))]);
        // feed 2: from the arc's end cut outward, rows matching
        double aE = a0 + ang * Math.PI / 180;
        Pt dir = new(-Math.Sin(aE), Math.Cos(aE));
        Pt F2(int i, int j) { Pt baseP = P(nCut, j); return baseP + (Lf * i / nF) * dir; }
        var f2 = new int[nF, rows];
        for (int i = 0; i < nF; i++) for (int j = 0; j < rows; j++)
            f2[i, j] = m.Elem([Mt(F2(i, j)), Mt(F2(i + 1, j)), Mt(F2(i + 1, j + 1)), Mt(F2(i, j + 1))]);

        Pt Ex = new(1, 0);
        var port1 = new List<(int, double)>();
        var port2 = new List<(int, double)>();
        // feed 1: along (+x) and across
        for (int i = 0; i < nF; i++)
            for (int j = 0; j < rows; j++)
            {
                if (i + 1 < nF)
                {
                    m.Bases.Add(new SBasis(m.Quad(f1[i, j], Ex, Mt(F1(i, j)), +1), m.Quad(f1[i + 1, j], Ex, Mt(F1(i + 2, j)), -1)));
                    if (i + 1 == nF / 2) port1.Add((m.Bases.Count - 1, 1.0));
                }
                if (j + 1 < rows)
                {
                    Pt ny = new(0, 1);
                    m.Bases.Add(new SBasis(m.Quad(f1[i, j], ny, Mt(F1(i, j)), +1), m.Quad(f1[i, j + 1], ny, Mt(F1(i, j + 2)), -1)));
                }
            }
        // feed 1 → arc: a rectangle half against a trapezoid half (non-conforming by a linear factor; it cancels in
        // the differencing, being the same joint in both arcs)
        Pt Chord(int k, int j) => (P(k + 1, j) - P(k, j)).Unit;
        for (int j = 0; j < rows; j++)
            m.Bases.Add(new SBasis(m.Quad(f1[nF - 1, j], Ex, Mt(F1(nF - 1, j)), +1),
                                   m.Trap(arc[0, j], Chord(0, j), Mt(P(1, j)), Mt(P(1, j + 1)), Mt(P(0, j)), Mt(P(0, j + 1)), -1)));
        // along the arc
        for (int k = 0; k + 1 < nCut; k++)
            for (int j = 0; j < rows; j++)
                m.Bases.Add(new SBasis(
                    m.Trap(arc[k, j], Chord(k, j), Mt(P(k, j)), Mt(P(k, j + 1)), Mt(P(k + 1, j)), Mt(P(k + 1, j + 1)), +1),
                    m.Trap(arc[k + 1, j], Chord(k + 1, j), Mt(P(k + 2, j)), Mt(P(k + 2, j + 1)), Mt(P(k + 1, j)), Mt(P(k + 1, j + 1)), -1)));
        // arc → feed 2
        for (int j = 0; j < rows; j++)
            m.Bases.Add(new SBasis(
                m.Trap(arc[nCut - 1, j], Chord(nCut - 1, j), Mt(P(nCut - 1, j)), Mt(P(nCut - 1, j + 1)), Mt(P(nCut, j)), Mt(P(nCut, j + 1)), +1),
                m.Quad(f2[0, j], dir, Mt(F2(1, j)), -1)));
        // feed 2
        Pt across = (F2(0, 1) - F2(0, 0)).Unit;
        for (int i = 0; i < nF; i++)
            for (int j = 0; j < rows; j++)
            {
                if (i + 1 < nF)
                {
                    m.Bases.Add(new SBasis(m.Quad(f2[i, j], dir, Mt(F2(i, j)), +1), m.Quad(f2[i + 1, j], dir, Mt(F2(i + 2, j)), -1)));
                    if (i + 1 == nF / 2) port2.Add((m.Bases.Count - 1, 1.0));
                }
                if (j + 1 < rows)
                    m.Bases.Add(new SBasis(m.Quad(f2[i, j], across, Mt(F2(i, j)), +1), m.Quad(f2[i, j + 1], across, Mt(F2(i, j + 2)), -1)));
            }
        return (m, port1, port2);
    }
}

internal static class CutFit
{
    private const double Sigma = 5.8e7, Thick = 4e-6;

    /// <summary>Rotated lines: one mesh each, gap in the left feed, the oblique section's cut currents fitted.</summary>
    public static void Lines(Action<string> say)
    {
        const double W = 72, Feed = 400, L = 2160;
        double[] freqs = [10e9, 20e9, 30e9];
        var st = new PlanarMeshSettings();
        say("### Lines — β by a standing-wave fit of the cut currents along the oblique section; R′ = Re Zs·∫|J|²dA / ∫|I|²ds");
        say("");
        say("72 µm GaAs line, oblique section 2,160 µm, gap 200 µm into the left feed, the far feed open. Cuts within 2·W of either bend are not used. "
          + "β/k₀ at 10 / 20 / 30 GHz; R′ in Ω/mm at the same; Δ against the 0° row.");
        say("");
        say("| θ | mesh | N | cuts | β/k₀ @10 | @20 | @30 | fit resid. (worst) | R′ @10 | @20 | @30 | max |Δβ|/β | max |ΔR′|/R′ |");
        say("|---|---|---|---|---|---|---|---|---|---|---|---|---|");
        Complex[]? b0 = null; double[]? r0 = null;
        foreach (double deg in new[] { 0.0, 15, 30, 45 })
            foreach (string rep in new[] { "staircase", "band" })
            {
                if (deg == 0 && rep == "band") continue;
                double th = deg * Math.PI / 180;
                var fx = new Fixture("line", "GaAs", GroundedSlab.GaAsStarter, 30e9, [Fixtures.ZLine(W, deg, Feed, L)]);
                var mesh = Spike.Mesh(Spike.Problem(fx), st).Mesh;
                var (m, faces, cuts) = Build(fx, mesh, rep, deg, Feed, L, W);
                var gap = faces.Where(f => f.AlongX && f.Lo >= -0.5 * W * 1e-6 - 1e-12 && f.Hi <= 0.5 * W * 1e-6 + 1e-12)
                               .Select(f => f.Face).Distinct().OrderBy(v => Math.Abs(v - 200e-6)).First();
                var port = faces.Where(f => f.AlongX && f.Face == gap && f.Lo >= -0.5 * W * 1e-6 - 1e-12 && f.Hi <= 0.5 * W * 1e-6 + 1e-12).Select(f => (f.Basis, 1.0)).ToList();
                var cores = Proto.BuildCores(m);
                var beta = new Complex[freqs.Length]; var rp = new double[freqs.Length]; double worstRes = 0;
                for (int fi = 0; fi < freqs.Length; fi++)
                {
                    var z = Proto.Fill(m, cores, GroundedSlab.GaAsStarter, freqs[fi], Sigma, Thick, loss: true);
                    var I = Proto.SolveGap(z, port);
                    var s = cuts.Select(c => c.S).ToArray();
                    var ic = cuts.Select(c => c.Bases.Aggregate(Complex.Zero, (acc, b) => acc + b.Sign * I[b.Basis])).ToArray();
                    double k0 = 2 * Math.PI * freqs[fi] / Proto.C0;
                    var (g, res) = Proto.FitStanding(s, ic, 2.9 * k0);
                    beta[fi] = g; worstRes = Math.Max(worstRes, res);
                    // R′ between the first and last cut
                    double j2 = Proto.JSquared(m, I, RegionElems(m, cuts, deg, Feed, W));
                    double i2 = 0;
                    for (int k = 0; k + 1 < s.Length; k++) i2 += 0.5 * (ic[k].Magnitude * ic[k].Magnitude + ic[k + 1].Magnitude * ic[k + 1].Magnitude) * (s[k + 1] - s[k]);
                    rp[fi] = PlanarSurfaceImpedance.Sheet(Sigma, Thick, 2 * Math.PI * freqs[fi]).Real * j2 / i2 / 1000;
                }
                if (deg == 0) { b0 = beta; r0 = rp; }
                string Ne(int fi) => (beta[fi].Imaginary / (2 * Math.PI * freqs[fi] / Proto.C0)).ToString("F4");
                double dB = Enumerable.Range(0, freqs.Length).Max(fi => Math.Abs(beta[fi].Imaginary - b0![fi].Imaginary) / b0[fi].Imaginary);
                double dR = Enumerable.Range(0, freqs.Length).Max(fi => Math.Abs(rp[fi] - r0![fi]) / r0[fi]);
                say($"| {deg:F0}° | {rep} | {m.Bases.Count} | {cuts.Count} | {Ne(0)} | {Ne(1)} | {Ne(2)} | {worstRes:E1} | {rp[0]:F3} | {rp[1]:F3} | {rp[2]:F3} | {dB:P2} | {dR:P1} |");
            }
        say("");
    }

    private sealed record Cut(double S, List<(int Basis, double Sign)> Bases, HashSet<int> Region);

    /// <summary>Cuts across the oblique section: for the staircase, vertical gridlines (every x-rooftop on the line
    /// crosses one); for the band, the stack's own along-cuts. S is the distance along the line.</summary>
    private static (SMesh, List<Experiments.GridFace>, List<Cut>) Build(Fixture fx, PlanarMesh mesh, string rep, double deg, double feed, double L, double W)
    {
        double th = deg * Math.PI / 180;
        Pt start = new(feed * 1e-6, 0), dir = new(Math.Cos(th), Math.Sin(th));
        double margin = 2 * W * 1e-6, len = L * 1e-6;
        var cuts = new List<Cut>();
        SMesh m; List<Experiments.GridFace> faces;
        if (rep == "staircase" || deg == 0)
        {
            var (mm, ff) = Experiments.FromGrid(mesh, _ => true);
            m = mm; faces = ff;
            // vertical gridlines whose crossing of the centre line is inside the section
            var xs = ff.Where(f => f.AlongX).Select(f => f.Face).Distinct().OrderBy(v => v);
            foreach (double x in xs)
            {
                double s = (x - start.X) / dir.X;
                if (s < margin || s > len - margin) continue;
                double yc = start.Y + s * dir.Y;
                double half = 0.5 * W * 1e-6 / Math.Cos(th) + 1e-9;
                var bs = ff.Where(f => f.AlongX && f.Face == x && f.Lo >= yc - half - 1e-12 && f.Hi <= yc + half + 1e-12).Select(f => (f.Basis, 1.0)).ToList();
                if (bs.Count > 0) cuts.Add(new Cut(s, bs, []));
            }
        }
        else
        {
            var (_, res) = Spike.BuildBand(fx, mesh, new PlanarMeshSettings());
            var (mm, ff, stackCuts) = Experiments.FromBandCuts(fx, mesh, res);
            m = mm; faces = ff;
            foreach (var (mid, bs) in stackCuts)
            {
                double s = (mid - start).Dot(dir);
                if (s < margin || s > len - margin) continue;
                cuts.Add(new Cut(s, bs, []));
            }
        }
        cuts = cuts.OrderBy(c => c.S).ToList();
        return (m, faces, cuts);
    }

    /// <summary>Every element whose centroid lies on the line between the first and last cut.</summary>
    private static HashSet<int> RegionElems(SMesh m, List<Cut> cuts, double deg, double feed, double W)
    {
        double th = deg * Math.PI / 180;
        Pt start = new(feed * 1e-6, 0), dir = new(Math.Cos(th), Math.Sin(th)), nrm = dir.Left;
        double s0 = cuts[0].S, s1 = cuts[^1].S;
        var set = new HashSet<int>();
        for (int e = 0; e < m.Elems.Count; e++)
        {
            Pt c = m.Elems[e].Centroid - start;
            double s = c.Dot(dir), y = c.Dot(nrm);
            if (s > s0 && s < s1 && Math.Abs(y) < 0.5 * W * 1e-6) set.Add(e);
        }
        return set;
    }
}
