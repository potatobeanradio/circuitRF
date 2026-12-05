// BST-13 — the band's cross-level entries at close level spacing (docs/briefs/brief-bst-13-cross-level-band-remainder.md).
// Release only; one solve at a time, under a memory watchdog.
//
//   --bst13 ref <cell> <cfg> [GHz] [dz,..]   A.1/A.2: sampled cross-level support pairs (rows, triangles, strips; the one
//                                            stacked over each and its neighbour), the vector 3×3 under BST-12's rule
//                                            (0), the closed form (1, shipped) and Δz panels (2, the rejected candidate:
//                                            the remainder by a product rule on panels of Δz), against a reference
//                                            on panels of Δz/BST13_REFDIV with BST13_REFN nodes; at each Δz (µm, default
//                                            3,6,20) the kernel is the stack's own at Metal1's height and Metal1 + Δz.
//   --bst13 filltime <cell> <cfg> [GHz]      the whole fill under 0 and 1, its time, and every class's worst move
//                                            against the closed form

using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using CircuitRF.Engine.Mom;

internal static class Bst13
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static void Run(string which, string[] rest)
    {
        switch (which)
        {
            case "ref": Ref(rest[0], rest[1], rest.Length > 2 ? double.Parse(rest[2], Inv) * 1e9 : 30e9,
                            rest.Length > 3 ? rest[3] : "3,6,20"); break;
            case "model": { Environment.SetEnvironmentVariable("BST13_ONLYMODEL", "1"); Ref(rest[0], rest[1], 30e9, rest[2]); } break;
            case "walls":
                {
                    PlanarBandMesher.NearParallelWallsOffForTest = Environment.GetEnvironmentVariable("BST13_WALLTOL") == "off";
                    PlanarBandMesher.HullProbeForSpike = (layer, hulls) => Console.WriteLine($"  band pass, level {layer}: {hulls.Count} stack hulls");
                    var l = Bst.Load(rest[0]);
                    var b = Bst9.Build(l, Bst9.Parse(rest[1]), deembed: false, out _);
                    Console.WriteLine($"{rest[0]}: N {b.Mesh.Bases.Count}, band elements {b.Mesh.Cells.Count(c => c.IsBand)}");
                    PlanarBandMesher.HullProbeForSpike = null;
                    var m = b.Mesh;
                    double Len(EmPoint p, EmPoint q) => Math.Sqrt((p.X - q.X) * (p.X - q.X) + (p.Y - q.Y) * (p.Y - q.Y)) * 1e6;
                    foreach (var g in m.Cells.Where(c => c.IsBand).GroupBy(c => (c.LayerIndex, c.Shape!.Ring.Count)))
                    {
                        var longest = g.Select(c => c.Shape!.Ring.Select((p, i) => Len(p, c.Shape.Ring[(i + 1) % c.Shape.Ring.Count])).ToArray()).ToList();
                        var mx = longest.Select(e => e.Max()).OrderBy(x => x).ToArray();
                        var mn = longest.Select(e => e.Min()).OrderBy(x => x).ToArray();
                        Console.WriteLine($"  level {g.Key.LayerIndex}, {g.Key.Count}-gons {g.Count()}: longest edge median {mx[mx.Length / 2]:F1} max {mx[^1]:F1} µm; shortest edge min {mn[0]:F4} median {mn[mn.Length / 2]:F2} µm");
                    }
                    foreach (var lv in m.Cells.Where(c => !c.IsBand).GroupBy(c => c.LayerIndex))
                        Console.WriteLine($"  level {lv.Key} grid cells {lv.Count()}: longest side max {lv.Max(c => Math.Max(c.Width, c.Height)) * 1e6:F1} µm, median {lv.Select(c => Math.Max(c.Width, c.Height)).Order().ElementAt(lv.Count() / 2) * 1e6:F1} µm, aspect max {lv.Max(c => Math.Max(c.Width, c.Height) / Math.Min(c.Width, c.Height)):F0}");
                    int edges = m.Bases.Count(x => x.IsEdge);
                    Console.WriteLine($"  edge bases {edges}, band verticals {m.Bases.Count(x => PlanarBandMesh.IsBandVertical(m, x))}");
                    // elements with a side that no basis crosses (a free side inside the metal would be a non-conforming joint)
                    var sides = new Dictionary<int, int>();
                    foreach (var x in m.Bases) { if (x.CellA >= 0) sides[x.CellA] = sides.GetValueOrDefault(x.CellA) + 1; if (x.CellB >= 0 && x.CellB != x.CellA) sides[x.CellB] = sides.GetValueOrDefault(x.CellB) + 1; }
                    var hist = m.Cells.Select((c, i) => (c, i)).Where(t => t.c.IsBand).GroupBy(t => (t.c.Shape!.Ring.Count, sides.GetValueOrDefault(t.i))).OrderBy(g => g.Key);
 if (Environment.GetEnvironmentVariable("BST13_VERTS") == "1")
                    {
                        var vs = m.Bases.Where(x => x.Direction == PlanarBasisDirection.Z && !x.AttachesToGround).Select(x =>
                        {
                            var c = m.Cells[x.CellA];
                            double cx = c.Shape is { } sh ? sh.Ring.Average(q => q.X) : 0.5 * (c.XMin + c.XMax);
                            double cy = c.Shape is { } sh2 ? sh2.Ring.Average(q => q.Y) : 0.5 * (c.YMin + c.YMax);
                            return (X: cx * 1e6, Y: cy * 1e6, Band: PlanarBandMesh.IsBandVertical(m, x));
                        }).OrderBy(t => t.X).ToList();
                        Console.WriteLine("  verticals (x µm, y µm, b=band g=grid): " + string.Join(" ", vs.Select(t => $"{t.X:F0},{t.Y:F0}{(t.Band ? "b" : "g")}")));
                    }
                    Console.WriteLine("  (vertices, bases touching): " + string.Join(", ", hist.Select(g => $"{g.Key}:{g.Count()}")));
                }
                break;
            case "examples": Examples(rest.Length > 0 && rest[0] == "band2"); break;
            case "reach": Reach(); break;
            case "filltime": FillTime(rest[0], rest[1], rest.Length > 2 ? double.Parse(rest[2], Inv) * 1e9 : 30e9); break;
            default: Console.Error.WriteLine("--bst13 ref | filltime"); break;
        }
    }

    private sealed record Sample(string Kind, int S, int C);

    private static List<Sample> Samples(PlanarBandCores cores, int perKind)
    {
        var sup = cores.Supports;
        string KindOf(int s)
        {
            var x = sup[s];
            if (x.Cell >= 0 && cores.SupportOfCell[x.Cell] != s) return "strip";
            if (x.Cell < 0 || !cores.Mesh.Cells[x.Cell].IsBand) return "grid";
            return x.Ring.Length == 3 ? "tri" : x.Run >= 0 ? "row" : "quad";
        }
        var list = new List<Sample>();
        var rng = new Random(13);
        foreach (var kind in new[] { "row", "tri", "strip" })
        {
            var cand = Enumerable.Range(0, sup.Length).Where(s => sup[s].Layer == 0 && KindOf(s) == kind).ToArray();
            if (cand.Length == 0) continue;
            foreach (int s in cand.OrderBy(_ => rng.Next()).Take(perKind))
            {
                var a = sup[s];
                // the support stacked over it (largest overlap of centroid) and its nearest neighbour beyond that
                var near = Enumerable.Range(0, sup.Length).Where(c => sup[c].Layer == 1 && KindOf(c) != "grid")
                    .OrderBy(c => Math.Pow(sup[c].Ox - a.Ox, 2) + Math.Pow(sup[c].Oy - a.Oy, 2)).Take(2);
                foreach (int c in near) list.Add(new Sample(kind + "/" + KindOf(c), s, c));
            }
        }
        return list;
    }

    private static void Ref(string cell, string cfg, double f, string dzs)
    {
        Environment.SetEnvironmentVariable("BST_LOCAL", "off");
        var l = Bst.Load(cell);
        var b = Bst9.Build(l, Bst9.Parse(cfg), deembed: false, out _);
        var mesh = b.Mesh;
        var levels = PlanarLevels.From(b.Meshed);
        var st = PlanarFillSettings.Default;
        var cores = PlanarBandFill.BuildCores(mesh, st);
        var set = PlanarFrequencyKernel.Fit(b.Meshed, f).Set!.For(cores.GridCores);
        double z0 = levels.Of(0), z1 = levels.Of(1);
        Console.WriteLine($"{cell} [{cfg}] @ {f / 1e9:F0} GHz: N {mesh.Bases.Count}, levels at {z0 * 1e6:F3} / {z1 * 1e6:F3} µm");
        int perKind = int.Parse(Environment.GetEnvironmentVariable("BST13_PER") ?? "4", Inv);
        double refDiv = double.Parse(Environment.GetEnvironmentVariable("BST13_REFDIV") ?? "4", Inv);
        int refN = int.Parse(Environment.GetEnvironmentVariable("BST13_REFN") ?? "4", Inv);
        var samples = Samples(cores, perKind);
        Console.WriteLine($"  {samples.Count} sampled pairs; reference on panels of Δz/{refDiv} with {refN}×{refN} nodes");

        foreach (double dzUm in dzs.Split(',').Select(t => double.Parse(t, Inv)))
        {
            double za = z0, zb = z0 + dzUm * 1e-6;
            Console.WriteLine($"\n  Δz {dzUm} µm");
            var ta = set.Get(GreensKernel.VectorPotential, za, zb).With(st.Order, cores.RhoFloorM);
            foreach (var pc in set.Model(GreensKernel.VectorPotential, za, zb).AsymptotePieces)
                Console.WriteLine($"    asymptote piece C {pc.Coefficient.ToString("G6", Inv)} at depth {pc.Depth * 1e6:G9} µm");
            {
                var md = set.Model(GreensKernel.VectorPotential, za, zb);
                foreach (var im in md.Images) Console.WriteLine($"    image A {im.Amplitude.ToString("G5", Inv)} depth {(im.Depth * 1e6).ToString("G5", Inv)} µm");
                foreach (var im in md.TransmittedImages) Console.WriteLine($"    transmitted A {im.Amplitude.ToString("G5", Inv)} depth {(im.Depth * 1e6).ToString("G5", Inv)} µm");
                foreach (var sw in md.SurfaceWaves) Console.WriteLine($"    surface wave residue {sw.Residue.ToString("G4", Inv)}");
                Console.WriteLine($"    ReferenceK {md.ReferenceK.ToString("G5", Inv)}, fit residual {md.FitResidual:E2}");
            }
            double bandDiam = cores.Supports.Where(x => x.Cell >= 0 && cores.Mesh.Cells[x.Cell].IsBand).Max(x => x.Diam);
            double thr = st.ShallowImageCells * bandDiam;
            var (nearT, removed) = PlanarBandFill.NearVectorSplit(set, za, zb, thr, st, cores);
            // the reference kernel: the WHOLE kernel from the same (peeled) fit, its remainder evaluated exactly
            var tw = set.GetWhole(GreensKernel.VectorPotential, za, zb, thr).With(st.Order, cores.RhoFloorM);
            Console.WriteLine($"    threshold {thr * 1e6:F1} µm; removed: " + string.Join(", ", removed.Select(im => $"{im.Amplitude.ToString("G4", Inv)} at {(im.Depth * 1e6).ToString("G4", Inv)} µm")));
            if (Environment.GetEnvironmentVariable("BST13_ONLYMODEL") == "1") continue;
            var pr0 = PlanarBandFill.BandPairings.Resolve(cores, set, levels);
            var basePair = pr0.At(0, 1);
            PlanarBandFill.BandPairing Make(int method)
            {
                var p = new PlanarBandFill.BandPairing
                {
                    A = ta, RemA = PlanarBandFill.RemainderOf(ta, cores),
                    Q = basePair.Q, RemQ = basePair.RemQ, QFar = basePair.QFar, RemQFar = basePair.RemQFar,
                    Shallow = basePair.Shallow,
                };
                if (method == 1 && removed.Length > 0)
                {
                    p.ANear = nearT; p.RemANear = PlanarBandFill.RemainderOf(nearT, cores); p.ADirect = removed;
                }
                return p;
            }

            var results = new List<(Sample S, Complex[][] T)>();   // per sample: per half pair, [ref, m0, m1, m2]
            // the SCALAR term too, at the mesh's own spacing only (the pairing's scalar view belongs to it): Z units
            bool own = Math.Abs(zb - z1) < 1e-12;
            var tqw = set.GetWhole(GreensKernel.ScalarPotential, za, zb, thr).With(st.Order, cores.RhoFloorM);
            double w = 2 * Math.PI * f;
            Complex sv = Complex.ImaginaryOne * w * EmConstants.Mu0, ss = 1.0 / (Complex.ImaginaryOne * w * EmConstants.Eps0);
            var zrows = new List<(string Kind, Complex Vr, Complex V0, Complex V1, Complex Sr, Complex S0, Complex S1)>();
            double refSecs = 0; var msecs = new double[3];
            foreach (var smp in samples)
            {
                var a = cores.Supports[smp.S]; var c = cores.Supports[smp.C];
                var q = new double[9 * cores.Kernels];
                PlanarBandFill.SingularMoments(a, c, smp.S == smp.C, st, cores.Kernels > 2, q);
                var kas = new Complex[4][];
                var kqs = new Complex[3];
                for (int m = 0; m < 3; m++)
                {
                    PlanarBandFill.BandScaleImagesOffForTest = m != 1;
                    var pr = PlanarBandFill.BandPairings.Resolve(cores, set, levels);
                    if (!own) pr.SetForSpike(0, 1, Make(m));   // at the mesh's own spacing the pairing is the fill's own
                    var ka = new Complex[9];
                    var sw = Stopwatch.StartNew();
                    kqs[m] = PlanarBandFill.PairKernel(cores, smp.S, smp.C, pr, -1, q, ka);
                    if (m == 2)
                    {
                        // the panelling candidate: the rule's extracted terms, the remainder on panels of Δz
                        var rp = new Complex[9];
                        PanelledRemainder(a, c, dzUm * 1e-6, PlanarBandFill.RemainderOf(ta, cores), rp);
                        double aa2 = a.Area * c.Area;
                        for (int k = 0; k < 9; k++)
                        {
                            ka[k] = ta.Inverse * q[k] + ta.Log * q[9 + k] + rp[k];
                            if (cores.Kernels > 2 && ta.ExtractsLinear) ka[k] += ta.Linear * q[18 + k];
                        }
                        if (ta.ExtractsConstant) ka[0] += ta.Constant * aa2;
                    }
                    msecs[m] += sw.Elapsed.TotalSeconds;
                    kas[m + 1] = ka;
                }
                PlanarBandFill.BandScaleImagesOffForTest = false;
                // the reference: the same extracted terms, the remainder EXACT (no table) on fine panels
                var swr = Stopwatch.StartNew();
                var rr = RefRemainder(a, c, tw.Remainder, dzUm * 1e-6 / refDiv, refN);
                refSecs += swr.Elapsed.TotalSeconds;
                var kr = new Complex[9];
                double aa = a.Area * c.Area;
                for (int k = 0; k < 9; k++)
                {
                    kr[k] = tw.Inverse * q[k] + tw.Log * q[9 + k] + rr[k];
                    if (cores.Kernels > 2 && tw.ExtractsLinear) kr[k] += tw.Linear * q[18 + k];
                }
                if (tw.ExtractsConstant) kr[0] += tw.Constant * aa;
                kas[0] = kr;
                // every half pair on the two supports: the vector contribution tr(F_hᵀ F_k K)
                var ts = new List<Complex[]>();
                for (int x = cores.HalfStart[smp.S]; x < cores.HalfStart[smp.S + 1]; x++)
                    for (int y = cores.HalfStart[smp.C]; y < cores.HalfStart[smp.C + 1]; y++)
                    {
                        var h = cores.Halves[cores.HalfOf[x]]; var k = cores.Halves[cores.HalfOf[y]];
                        var t = new Complex[4];
                        for (int m = 0; m < 4; m++) t[m] = Tr(h, k, kas[m]);
                        ts.Add(t);
                    }
                results.Add((smp, ts.ToArray()));
                if (own)
                {
                    var rq = RefPulse(a, c, tqw.Remainder, dzUm * 1e-6 / refDiv, refN);
                    Complex kqr = tqw.Inverse * q[0] + tqw.Log * q[9] + rq;
                    if (cores.Kernels > 2 && tqw.ExtractsLinear) kqr += tqw.Linear * q[18];
                    if (tqw.ExtractsConstant) kqr += tqw.Constant * aa;
                    int idx = 0;
                    for (int x = cores.HalfStart[smp.S]; x < cores.HalfStart[smp.S + 1]; x++)
                        for (int y = cores.HalfStart[smp.C]; y < cores.HalfStart[smp.C + 1]; y++, idx++)
                        {
                            var h = cores.Halves[cores.HalfOf[x]]; var k = cores.Halves[cores.HalfOf[y]];
                            double dd = h.Div * k.Div;
                            var t = ts[idx];
                            zrows.Add((smp.Kind, sv * t[0], sv * t[1], sv * t[2], ss * dd * kqr, ss * dd * kqs[0], ss * dd * kqs[1]));
                        }
                }
            }
            double scale = results.SelectMany(r => r.T).Max(t => t[0].Magnitude);
            Console.WriteLine($"  reference {refSecs:F1} s; PairKernel {msecs[0] * 1e3:F0} / {msecs[1] * 1e3:F0} / {msecs[2] * 1e3:F0} ms (rule / closed / panels)");
            foreach (var g in results.GroupBy(r => r.S.Kind))
            {
                var all = g.SelectMany(r => r.T).ToArray();
                string E(int m) => $"{all.Max(t => (t[m] - t[0]).Magnitude) / scale:E2} ({all.Max(t => t[0].Magnitude > 0 ? (t[m] - t[0]).Magnitude / t[0].Magnitude : 0):E1} rel)";
                Console.WriteLine($"   {g.Key,-14} {g.Count(),2} pairs {all.Length,3} half pairs: rule {E(1)}   closed {E(2)}   panels {E(3)}");
            }
            if (zrows.Count > 0)
            {
                double zs = zrows.Max(r => (r.Vr + r.Sr).Magnitude);
                Console.WriteLine($"  in Z units (of the largest sampled |vector + scalar|): the vector term and the SCALAR term against their references");
                foreach (var g in zrows.GroupBy(r => r.Kind))
                    Console.WriteLine($"   {g.Key,-14} vector: rule {g.Max(r => (r.V0 - r.Vr).Magnitude) / zs:E2}, closed {g.Max(r => (r.V1 - r.Vr).Magnitude) / zs:E2};  scalar: rule {g.Max(r => (r.S0 - r.Sr).Magnitude) / zs:E2}, closed {g.Max(r => (r.S1 - r.Sr).Magnitude) / zs:E2};  largest |vector| {g.Max(r => r.Vr.Magnitude) / zs:E2}, |scalar| {g.Max(r => r.Sr.Magnitude) / zs:E2}");
                var sh1 = PlanarBandFill.BandPairings.Resolve(cores, set, levels).At(0, 1).Shallow;
                PlanarBandFill.BandScaleImagesOffForTest = true;
                int sh0 = PlanarBandFill.BandPairings.Resolve(cores, set, levels).At(0, 1).Shallow.Count;
                PlanarBandFill.BandScaleImagesOffForTest = false;
                Console.WriteLine($"   scalar pairing: rule {sh0} shallow images treated; closed {sh1.Count}" + string.Join("", sh1.Select(im => $", {im.Amplitude.ToString("G3", Inv)} at {(im.Depth * 1e6).ToString("G4", Inv)} µm")));
            }
        }
    }

    private static Complex Tr(in PlanarBandCores.Half h, in PlanarBandCores.Half k, Complex[] K)
    {
        Complex Row(double a0, double a1, double a2, double b0, double b1, double b2)
            => a0 * (b0 * K[0] + b1 * K[1] + b2 * K[2]) + a1 * (b0 * K[3] + b1 * K[4] + b2 * K[5]) + a2 * (b0 * K[6] + b1 * K[7] + b2 * K[8]);
        return Row(h.F0, h.F1, h.F2, k.F0, k.F1, k.F2) + Row(h.F3, h.F4, h.F5, k.F3, k.F4, k.F5);
    }

    private static Complex[] RefRemainder(PlanarBandCores.Support a, PlanarBandCores.Support c, Func<double, Complex> rem,
                                          double h, int n)
    {
        var an = PanelNodes(a.Ring, h, n).ToArray();
        var cn = PanelNodes(c.Ring, h, n).ToArray();
        var parts = new Complex[an.Length][];
        Parallel.For(0, an.Length, new ParallelOptions { MaxDegreeOfParallelism = 8 }, i =>
        {
            var (x, y, wa) = an[i];
            Complex s0 = 0, s1 = 0, s2 = 0;
            foreach (var (cx, cy, wc) in cn)
            {
                double dx = x - cx, dy = y - cy;
                Complex g = rem(Math.Sqrt(dx * dx + dy * dy)) * wc;
                s0 += g; s1 += g * (cx - c.Ox); s2 += g * (cy - c.Oy);
            }
            double ua = x - a.Ox, va = y - a.Oy;
            parts[i] = [wa * s0, wa * s1, wa * s2, wa * ua * s0, wa * ua * s1, wa * ua * s2, wa * va * s0, wa * va * s1, wa * va * s2];
        });
        var r = new Complex[9];
        foreach (var p in parts) for (int k = 0; k < 9; k++) r[k] += p[k];
        return r;
    }

    private static Complex RefPulse(PlanarBandCores.Support a, PlanarBandCores.Support c, Func<double, Complex> rem,
                                    double h, int n)
    {
        var an = PanelNodes(a.Ring, h, n).ToArray();
        var cn = PanelNodes(c.Ring, h, n).ToArray();
        var parts = new Complex[an.Length];
        Parallel.For(0, an.Length, new ParallelOptions { MaxDegreeOfParallelism = 8 }, i =>
        {
            var (x, y, wa) = an[i];
            Complex s0 = 0;
            foreach (var (cx, cy, wc) in cn) { double dx = x - cx, dy = y - cy; s0 += rem(Math.Sqrt(dx * dx + dy * dy)) * wc; }
            parts[i] = wa * s0;
        });
        Complex r = 0;
        foreach (var p in parts) r += p;
        return r;
    }

    /// <summary>The panelling candidate: the remainder's 3×3 by a product rule on panels no longer than Δz on both
    /// supports (not taken: its remainder still holds the fitted images near Δz).</summary>
    private static void PanelledRemainder(PlanarBandCores.Support a, PlanarBandCores.Support c, double dz,
                                          Func<double, Complex> rem, Span<Complex> ra)
    {
        var an = PanelNodes(a.Ring, dz, 4);
        var cn = PanelNodes(c.Ring, dz, 4);
        foreach (var (x, y, wa) in an)
        {
            double ua = x - a.Ox, va = y - a.Oy;
            Complex s0 = 0, s1 = 0, s2 = 0;
            foreach (var (cx, cy, wc) in cn)
            {
                double dx = x - cx, dy = y - cy;
                Complex g = rem(Math.Sqrt(dx * dx + dy * dy)) * wc;
                s0 += g; s1 += g * (cx - c.Ox); s2 += g * (cy - c.Oy);
            }
            ra[0] += wa * s0;      ra[1] += wa * s1;      ra[2] += wa * s2;
            ra[3] += wa * ua * s0; ra[4] += wa * ua * s1; ra[5] += wa * ua * s2;
            ra[6] += wa * va * s0; ra[7] += wa * va * s1; ra[8] += wa * va * s2;
        }
    }

    /// <summary>Gauss nodes on panels of a convex polygon's quads (a triangle as the quad with vertex 0 repeated), each
    /// parametric axis split so no panel side is longer than <paramref name="h"/>.</summary>
    private static List<(double X, double Y, double W)> PanelNodes(EmPoint[] ring, double h, int n)
    {
        var list = new List<(double, double, double)>();
        foreach (var tri in PlanarBandFill.Triangles(ring))
        {
            EmPoint[] q = tri.Length == 3 ? [tri[1], tri[2], tri[0], tri[0]] : tri;
            double L(EmPoint u, EmPoint v) => Math.Sqrt((u.X - v.X) * (u.X - v.X) + (u.Y - v.Y) * (u.Y - v.Y));
            int mu = Math.Max(1, (int)Math.Ceiling(Math.Max(L(q[0], q[1]), L(q[3], q[2])) / h));
            int mv = Math.Max(1, (int)Math.Ceiling(Math.Max(L(q[0], q[3]), L(q[1], q[2])) / h));
            var (gx, gw) = Legendre.Nodes(n);
            for (int pu = 0; pu < mu; pu++)
                for (int pv = 0; pv < mv; pv++)
                    for (int i = 0; i < n; i++)
                        for (int j = 0; j < n; j++)
                        {
                            double xi = (pu + 0.5 * (1 + gx[i])) / mu, et = (pv + 0.5 * (1 + gx[j])) / mv;
                            double jw = 0.25 * gw[i] * gw[j] / (mu * mv);
                            double n0 = (1 - xi) * (1 - et), n1 = xi * (1 - et), n2 = xi * et, n3 = (1 - xi) * et;
                            double x = n0 * q[0].X + n1 * q[1].X + n2 * q[2].X + n3 * q[3].X;
                            double y = n0 * q[0].Y + n1 * q[1].Y + n2 * q[2].Y + n3 * q[3].Y;
                            double dxu = (1 - et) * (q[1].X - q[0].X) + et * (q[2].X - q[3].X);
                            double dyu = (1 - et) * (q[1].Y - q[0].Y) + et * (q[2].Y - q[3].Y);
                            double dxv = (1 - xi) * (q[3].X - q[0].X) + xi * (q[2].X - q[1].X);
                            double dyv = (1 - xi) * (q[3].Y - q[0].Y) + xi * (q[2].Y - q[1].Y);
                            double jac = Math.Abs(dxu * dyv - dyu * dxv);
                            if (jac > 0) list.Add((x, y, jw * jac));
                        }
        }
        return list;
    }

    /// <summary>Every shipped planar setup's product mesh with the near-wall tolerance off and on: which change.</summary>
    private static void Examples(bool band2 = false)
    {
        int same = 0, changed = 0;
        foreach (var (cem, rel, setup, source) in Pcm9.PlanarSetups(Environment.GetEnvironmentVariable("PCM9_ONLY")))
        {
            (long H, int N, int B, string? V) At(bool on)
            {
                if (band2) setup.PlanarMesh = setup.PlanarMesh with { TwoLevelBand = on };
                else PlanarBandMesher.NearParallelWallsOffForTest = !on;
                var pre = CircuitRF.Design.Layout.Em.EmRunService.Preflight(setup, source, null, 16_000_000_000L);
                if (pre.PlanarMesh is not { } pm) return (0, -1, 0, null);
                var m = pm.Mesh;
                var h = new HashCode();
                foreach (var c in m.Cells)
                {
                    h.Add(c.LayerIndex); h.Add(c.IX); h.Add(c.IY); h.Add(c.XMin); h.Add(c.XMax); h.Add(c.YMin); h.Add(c.YMax);
                    if (c.Shape is { } sh) foreach (var p in sh.Ring) { h.Add(p.X); h.Add(p.Y); }
                }
                foreach (var b in m.Bases) { h.Add(b.CellA); h.Add(b.CellB); h.Add((int)b.Direction); h.Add(b.EdgeStart); h.Add(b.EdgeEnd); }
                var src = m.BlockSource ?? m;
                return (h.ToHashCode(), m.Bases.Count, m.Cells.Count(c => c.IsBand), PlanarBandMesh.HasBand(src) ? PlanarBandMesh.Validate(src) : null);
            }
            var a = At(false); var b2 = At(true);
            PlanarBandMesher.NearParallelWallsOffForTest = false;
            if (a.H == b2.H) { same++; continue; }
            changed++;
            Console.WriteLine($"| {rel} | N {a.N} → {b2.N} | band elements {a.B} → {b2.B} | {b2.V ?? "valid"} |");
        }
        Console.WriteLine($"{same} setups bit-identical, {changed} changed");
    }

    /// <summary>Every shipped planar setup: on which levels a band element is larger than the grid's largest cell, the
    /// condition under which the band-scale threshold moves anything.</summary>
    private static void Reach()
    {
        int none = 0;
        foreach (var (cem, rel, setup, source) in Pcm9.PlanarSetups(Environment.GetEnvironmentVariable("PCM9_ONLY")))
        {
            var pre = CircuitRF.Design.Layout.Em.EmRunService.Preflight(setup, source, null, 16_000_000_000L);
            if (pre.PlanarMesh is not { } pm) continue;
            var m = pm.Mesh.BlockSource ?? pm.Mesh;
            if (!PlanarBandMesh.HasBand(m)) { none++; continue; }
            var levels = m.Cells.Select(c => c.LayerIndex).Distinct().Order().ToList();
            var cores = PlanarBandFill.BuildCores(m);
            var hits = new List<string>();
            foreach (int lv in levels)
            {
                double grid = m.Cells.Where(c => c.LayerIndex == lv && !c.IsBand).Select(c => Math.Max(c.Width, c.Height)).DefaultIfEmpty(0).Max();
                double band = cores.Supports.Where(x => x.Layer == lv && x.Cell >= 0 && m.Cells[x.Cell].IsBand).Select(x => x.Diam).DefaultIfEmpty(0).Max();
                if (band > grid) hits.Add($"level {lv}: band {band * 1e6:F1} µm > grid {grid * 1e6:F1} µm");
            }
            if (hits.Count == 0) { none++; continue; }
            Console.WriteLine($"| {rel} | {string.Join("; ", hits)} |");
        }
        Console.WriteLine($"{none} setups untouched");
    }

    private static void FillTime(string cell, string cfg, double f)
    {
        Environment.SetEnvironmentVariable("BST_LOCAL", "off");
        var l = Bst.Load(cell);
        var b = Bst9.Build(l, Bst9.Parse(cfg), deembed: false, out _);
        var mesh = b.Mesh;
        var levels = PlanarLevels.From(b.Meshed);
        double w = 2 * Math.PI * f;
        var st = PlanarFillSettings.Default;
        var methods = (Environment.GetEnvironmentVariable("BST13_METHODS") ?? "0,1").Split(',').Select(int.Parse).ToArray();
        var z = new Dictionary<int, BlockLowerMatrix>();
        foreach (int m in methods)
        {
            PlanarBandFill.BandScaleImagesOffForTest = m != 1;
            var sw = Stopwatch.StartNew();
            var cores = PlanarBandFill.BuildCores(mesh, st);
            double coreS = sw.Elapsed.TotalSeconds;
            var set = PlanarFrequencyKernel.Fit(b.Meshed, f).Set!.For(cores.GridCores);
            sw.Restart();
            z[m] = PlanarBandFill.FillMultiLevelLower(cores, set, levels, w);
            double fillS = sw.Elapsed.TotalSeconds;
            sw.Restart();
            PlanarBandFill.FillMultiLevelLower(cores, set, levels, w);      // a second frequency's fill, the memo warm
            Console.WriteLine($"{cell} [{cfg}] method {m}: N {mesh.Bases.Count}, cores {coreS:F1} s, fill {fillS:F1} s (again {sw.Elapsed.TotalSeconds:F1} s)");
        }
        PlanarBandFill.BandScaleImagesOffForTest = false;
        if (methods.Length < 2) return;
        int n = mesh.Bases.Count, refm = methods.Contains(1) ? 1 : methods[^1];
        bool Band(int i) => mesh.Bases[i].IsEdge || mesh.Cells[mesh.Bases[i].CellA].IsBand || mesh.Cells[mesh.Bases[i].CellB].IsBand;
        double scale = 0;
        for (int i = 0; i < n; i++) scale = Math.Max(scale, z[refm].Lower(i, i).Magnitude);
        foreach (int m in methods.Where(x => x != refm))
        {
            var cls = new Dictionary<string, (double Max, double Scale, int N)>();
            for (int i = 0; i < n; i++)
                for (int j = 0; j <= i; j++)
                {
                    var bi = mesh.Bases[i]; var bj = mesh.Bases[j];
                    string dz = bi.Direction == PlanarBasisDirection.Z || bj.Direction == PlanarBasisDirection.Z ? "z" : "h";
                    string lv = bi.LayerIndex == bj.LayerIndex ? "same" : "cross";
                    string k = $"{dz} {lv} {(Band(i) || Band(j) ? "band" : "grid")}";
                    var a = z[m].Lower(i, j); var c = z[refm].Lower(i, j);
                    var t = cls.GetValueOrDefault(k);
                    cls[k] = (Math.Max(t.Max, (a - c).Magnitude), Math.Max(t.Scale, c.Magnitude), t.N + 1);
                }
            Console.WriteLine($"  method {m} against {refm}:");
            foreach (var (k, v) in cls.OrderBy(e => e.Key))
                Console.WriteLine($"    {k,-16} {v.N,9}: worst |Δ| {v.Max / scale:E2} of max|Z_ii|, {v.Max / Math.Max(v.Scale, 1e-300):E2} of the class's max{(v.Max == 0 ? "  (bit-identical)" : "")}");
        }
    }
}
