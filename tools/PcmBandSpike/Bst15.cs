// BST-15 — the band's low-frequency error on a round stacked turn (docs/briefs/brief-bst-15-band-low-frequency.md,
// src/Engine/Mom/RESOLVED.md §BST-15). Release; one solve at a time, under a memory watchdog.
//
//   --bst15 table <gap,…> [GHz,…] [variant]   band and staircase on the neutral fixture (RoundStackedTurnFixture), raw edge
//                                            ports: apparent L = Im(−1/Y12)/ω for each, S11/S22 complex VSWR, |ΔS21|
//   --bst15 conserve <gap> [variant]          every band basis: flux through its shared edge, leakage through every other
//                                            side of each half, every interior element side not shared whole, and the
//                                            bases with a half on a strip of a grid cell
//   --bst15 wcheck <cem | gap[:fN]> [GHz,…]   the grounded port's W formed from whole cells and from the band fill's own
//                                            halves, on one factorisation, and the answer with each
//   --bst15 setup <cem[:mods]> [GHz,…] [lever,…] [ref.s2p]
//                                            a planar setup, band against staircase, raw; with a Touchstone reference,
//                                            the pairwise complex VSWR and |ΔS21| of all three
//
// Fixture variants (comma list): fN (feeds N µm long), gN (a spiral growing N µm a radian), iN (the lower level inset N µm),
// one (Metal1 only), same (both ports on Metal1; default: port 1 on Metal2), xN / sxN (N cells across on both meshes / on
// the staircase alone), nosub (no facet subdivision along chords), nocut (no post cut angles: uniform cuts), norows (no
// curved rows), vmin / vall (the post's band verticals thinned to the ends / kept on every element), cellrows (the
// grounded port's rows from whole cells, as before the fix), aim (the accelerated solve), stair-only, band-only.
// Setup levers: onelevelband, vall, nopms3, postnone, nobandv, series, sxN, cellrows, reflN (N pH of series inductance
// off the reference), stair-only, band-only, diag. Setup mods on the path: :<µm> (the level gap), :epsN, :bst12img, :nvK.
// The other modes (pq, pq2, charge, eig, graph, dump, power, currents, dc) are the attribution's own probes; `power`
// lacks the grounded port's update and its split is not valid.

using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using NumFlat;
using CircuitRF.Engine.Mom;
using CircuitRF.Engine.Tests.Mom.Support;
using RfCore;

internal static class Bst15
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static void Run(string which, string[] rest)
    {
        switch (which)
        {
            case "table":
            {
                var gaps = rest[0].Split(',').Select(s => double.Parse(s, Inv)).ToArray();
                var f = (rest.Length > 1 ? rest[1] : "1,2,3,10").Split(',').Select(s => double.Parse(s, Inv) * 1e9).ToArray();
                var v = rest.Length > 2 ? rest[2].Split(',').ToHashSet() : [];
                foreach (double g in gaps) Table(g, f, v);
                break;
            }
            case "conserve":
                Conserve(double.Parse(rest[0], Inv), rest.Length > 1 ? rest[1].Split(',').ToHashSet() : []);
                break;
            case "setup":   // --bst15 setup <cem> [GHz] [lever,…] [ref.s2p]: a local setup, band against staircase, raw; with a
                          // Touchstone reference, the pairwise complex VSWR and |ΔS21| of all three at its frequencies
                Setup(rest[0], (rest.Length > 1 ? rest[1] : "1,3").Split(',').Select(x => double.Parse(x, Inv) * 1e9).ToArray(),
                    rest.Length > 2 ? rest[2].Split(',').ToHashSet() : [], rest.Length > 3 ? rest[3] : null);
                break;
            case "pq":    // --bst15 pq <cem | gap> [GHz]: P11 + P22 − 2·P12 of every coincident support pair on the two levels
                PqCheck(rest[0], rest.Length > 1 ? double.Parse(rest[1], Inv) * 1e9 : 1e9);
                break;
            case "pq2":   // --bst15 pq2 <cem | gap[:gN]> [GHz]: Pii + Pjj − Pij − Pji of every near pair, same-level and cross-level
                PairEnergy(rest[0], rest.Length > 1 ? double.Parse(rest[1], Inv) * 1e9 : 1e9);
                break;
            case "charge":   // --bst15 charge <cem | gap[:gN]> [GHz]: the solved charge, port 1 driven, band and staircase
                Charge(rest[0], rest.Length > 1 ? double.Parse(rest[1], Inv) * 1e9 : 1e9);
                break;
            case "eig":   // --bst15 eig <cem | gap[:gN]> [band|stair]: the scalar part of Z separated at 0.5/1/2 GHz, its eigenvalues
                ScalarEig(rest[0], rest.Length < 2 || rest[1] == "band", rest.Length > 2 ? int.Parse(rest[2]) : 0);
                break;
            case "graph":   // --bst15 graph <cem | gap[:gN]>: the MoM basis graph's components, and which hold the ports
                Graph(rest[0]);
                break;
            case "dump":   // --bst15 dump <cem | gap[:gN]>: the extracted problem's levels, polygons and vias
            {
                var (p, ports, _) = Load(rest[0]);
                for (int l = 0; l < p.Layers.Count; l++)
                {
                    var L = p.Layers[l];
                    Console.WriteLine($"level {l} {L.Name}: z {L.ZM * 1e6:F3} µm, t {L.ThicknessM * 1e6:F3} µm, {L.Polygons.Count} polygons");
                    foreach (var poly in L.Polygons) { var (a, b, c, d) = poly.Bounds(); Console.WriteLine($"   {poly.Outer.Count} vertices, {poly.Holes?.Count ?? 0} holes, x {a * 1e6:F1}..{c * 1e6:F1}, y {b * 1e6:F1}..{d * 1e6:F1} µm"); }
                }
                foreach (var v in p.Vias ?? [])
                    foreach (var poly in v.Polygons) { var (a, b, c, d) = poly.Bounds(); Console.WriteLine($"via {v.LowerLayerIndex}->{v.UpperLayerIndex}: {poly.Outer.Count} vertices, {poly.Holes?.Count ?? 0} holes, x {a * 1e6:F1}..{c * 1e6:F1}, y {b * 1e6:F1}..{d * 1e6:F1} µm"); }
                foreach (var pt in ports) Console.WriteLine($"port {pt}");
                break;
            }
            case "power":   // --bst15 power <cem | gap[:gN]> [GHz]: port 1's solved current, its reactive power split by basis group
                Power(rest[0], rest.Length > 1 ? double.Parse(rest[1], Inv) * 1e9 : 1e9);
                break;
            case "currents":   // --bst15 currents <cem | gap[:gN]> <GHz> <out-prefix>: every basis's current, port 1 driven, as CSV
                Currents(rest[0], double.Parse(rest[1], Inv) * 1e9, rest[2]);
                break;
            case "wcheck":   // --bst15 wcheck <cem | gap[:gN][:fN]> [GHz,…]: the grounded port's W = D P S as the solve forms it (each half's
                             // whole cell) against the band fill's own halves (a strip of a grid cell where the basis has one), and
                             // the answer with each
                WCheck(rest[0], (rest.Length > 1 ? rest[1] : "1").Split(',').Select(x => double.Parse(x, Inv) * 1e9).ToArray());
                break;
            case "dc":   // --bst15 dc <cem | gap[:gN]>: the 0 Hz conduction solve, band and staircase
                Dc(rest[0]);
                break;
            default: Console.Error.WriteLine("--bst15 table <gaps> [GHz] [variant] | conserve <gap> [variant]"); break;
        }
    }

    private static void Set(HashSet<string> v)
    {
        PlanarBandMesher.FacetSubdivisionOffForTest = v.Contains("nosub") || v.Contains("nocut");
        PlanarBandMesher.PostCutAnglesOffForTest = v.Contains("nocut");
        PlanarBandMesher.CurvedRowsOffForTest = v.Contains("norows");
        PlanarBandMesher.DiagnosticForSpike = v.Contains("diag") ? Console.WriteLine : null;
        PlanarGroundedEdgePort.WholeCellRowsForTest = v.Contains("cellrows");   // the grounded port's update as before BST-15
    }

    private static void Reset() => Set([]);

    /// <summary>"gN": the turn grows N µm a radian (a spiral).</summary>
    private static double Growth(HashSet<string> v)
        => v.FirstOrDefault(t => t.Length > 1 && t[0] == 'g' && char.IsDigit(t[1])) is { } g ? double.Parse(g[1..], Inv) : 0;

    internal static (PlanarProblem P, IReadOnlyList<PlanarPort> Ports, PlanarMeshReport Rep) Mesh(double gap, bool band, HashSet<string> v)
    {
        var (p, ports) = RoundStackedTurnFixture.Build(gap, twoLevel: !v.Contains("one"), crossLevels: !v.Contains("same"), growth: Growth(v),
                                                         lowerInsetUm: v.FirstOrDefault(t => t.Length > 1 && t[0] == 'i' && char.IsDigit(t[1])) is { } ins ? double.Parse(ins[1..], Inv) : 0,
                                                         feedUm: v.FirstOrDefault(t => t.Length > 1 && t[0] == 'f' && char.IsDigit(t[1])) is { } fd ? double.Parse(fd[1..], Inv) : RoundStackedTurnFixture.FeedUm);
        Set(v);
        try
        {
            var rep = SurfaceMesher.Mesh(p, RoundStackedTurnFixture.Settings(band) with
                                         {
                                             MemoryLimitBytes = 12_000_000_000,
                                             PostVerticalsPerWavelength = v.Contains("vall") ? 0 : v.Contains("vmin") ? 1 : PlanarMeshSettings.DefaultPostVerticalsPerWavelength,
                                             // "xN": cells across on both meshes; "sxN": on the staircase alone (the reference mesh)
                                             MinCellsAcrossConductor = !band && v.FirstOrDefault(t => t.Length > 2 && t.StartsWith("sx") && char.IsDigit(t[2])) is { } sxc ? int.Parse(sxc[2..], Inv)
                                                                     : v.FirstOrDefault(t => t.Length > 1 && t[0] == 'x' && char.IsDigit(t[1])) is { } xc ? int.Parse(xc[1..], Inv) : 2,
                                         },
                                         PlanarEdgeReference.LocalConductorWidth, ports: ports);
            return (p, ports, rep);
        }
        finally { Reset(); }
    }

    internal static (int N, Complex[][] S, string Note) Solve(double gap, bool band, HashSet<string> v, double[] f)
    {
        var (p, ports, rep) = Mesh(gap, band, v);
        var mesh = rep.Mesh;
        var resolved = PlanarPorts.ResolveAll(mesh, ports);
        Set(v);
        try
        {
            // "aim": the accelerated solve (the band's near entries and projection, the same port update)
            var raw = RoundStackedTurnFixture.Raw;
            if (v.Contains("aim")) raw = raw with { Fill = raw.Fill! with { Aim = new PlanarAimSettings() } };
            var r = PlanarSolve.Run(p, mesh, resolved, f, raw);
            var s = r.Points.Select(pt => new[] { pt.S[0, 0], pt.S[0, 1], pt.S[1, 0], pt.S[1, 1] }).ToArray();
            int curved = rep.BandLevels.Count(l => l.CurvedRowCells > 0);
            string note = $"band elements {mesh.Cells.Count(c => c.IsBand)}, curved-row levels {curved}, " +
                          $"band verticals {mesh.Bases.Count(b => PlanarBandMesh.IsBandVertical(mesh, b))}, " +
                          $"grid verticals {mesh.Bases.Count(b => b.Direction == PlanarBasisDirection.Z && !PlanarBandMesh.IsBandVertical(mesh, b))}" +
                          (rep.AllFindings.Any(x => x.ToString().Contains("STAIRCASED", StringComparison.Ordinal)) ? ", STAIRCASED note" : "");
            return (r.UnknownCount, s, note);
        }
        finally { Reset(); }
    }

    /// <summary>Im(−1/Y12)/ω, nH, from S at 50 Ω.</summary>
    internal static double LApp(Complex[] s, double f)
    {
        Complex s11 = s[0], s12 = s[1], s21 = s[2], s22 = s[3];
        Complex d = (1 + s11) * (1 + s22) - s12 * s21;
        Complex y12 = -2 * s12 / d / 50;
        return (-1 / y12).Imaginary / (2 * Math.PI * f) * 1e9;
    }

    private static void Table(double gap, double[] f, HashSet<string> v)
    {
        var sw = Stopwatch.StartNew();
        var b = v.Contains("stair-only") ? default : Solve(gap, true, v, f);
        double tb = sw.Elapsed.TotalSeconds;
        var s = v.Contains("band-only") ? default : Solve(gap, false, v, f);
        double ts = sw.Elapsed.TotalSeconds - tb;
        Console.WriteLine($"gap {gap} µm [{string.Join(',', v)}]: band N {b.N} ({tb:F0} s; {b.Note}); staircase N {s.N} ({ts:F0} s; {s.Note})");
        Console.WriteLine("   GHz   L_band nH  L_stair nH   ratio   VSWR11   VSWR22   |ΔS21|   X_band−X_stair Ω");
        for (int k = 0; k < f.Length; k++)
        {
            if (b.S is null || s.S is null)
            {
                var one = (b.S ?? s.S)![k];
                Console.WriteLine($"{f[k] / 1e9,6:F2}  {LApp(one, f[k]),9:F4}");
                continue;
            }
            double lb = LApp(b.S[k], f[k]), ls = LApp(s.S[k], f[k]);
            double v11 = RfHelpers.VswrFromGamma(s.S[k][0], b.S[k][0]), v22 = RfHelpers.VswrFromGamma(s.S[k][3], b.S[k][3]);
            double d21 = (b.S[k][2] - s.S[k][2]).Magnitude;
            double dx = (lb - ls) * 1e-9 * 2 * Math.PI * f[k];
            Console.WriteLine($"{f[k] / 1e9,6:F2}  {lb,9:F4}  {ls,10:F4}  {lb / ls,6:F3}  {v11,7:F4}  {v22,7:F4}  {d21,7:E2}  {dx,10:F3}");
        }
    }

    // ── any local planar setup: band against staircase, raw ─────────────────────────────────

    /// <summary>A two-port Touchstone file's rows as (Hz, [S11, S12, S21, S22]).</summary>
    private static List<(double F, Complex[] S)> ReadS2p(string path)
    {
        double unit = 1e9; string fmt = "MA";
        var rows = new List<(double, Complex[])>();
        foreach (string raw in File.ReadLines(path))
        {
            string line = raw.Split('!')[0].Trim();
            if (line.Length == 0) continue;
            if (line[0] == '#')
            {
                var o = line[1..].ToUpperInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                unit = o.Contains("HZ") ? 1 : o.Contains("KHZ") ? 1e3 : o.Contains("MHZ") ? 1e6 : 1e9;
                fmt = o.Contains("RI") ? "RI" : o.Contains("DB") ? "DB" : "MA";
                continue;
            }
            var t = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(x => double.Parse(x, Inv)).ToArray();
            if (t.Length < 9) continue;
            Complex C(int k) => fmt == "RI" ? new Complex(t[k], t[k + 1])
                              : Complex.FromPolarCoordinates(fmt == "DB" ? Math.Pow(10, t[k] / 20) : t[k], t[k + 1] * Math.PI / 180);
            rows.Add((t[0] * unit, [C(1), C(5), C(3), C(7)]));   // file order S11 S21 S12 S22
        }
        return rows;
    }

    private static void Setup(string cem, double[] f, HashSet<string> v, string? refS2p = null)
    {
        var (p, ports, basis0) = Load(cem);
        PlanarBandFill.BandScaleImagesOffForTest = cem.Contains(":bst12img");
        cem = cem.Split(':')[0];
        var basis = basis0 with { BoundaryCells = PlanarBoundaryCells.Staircase };
        if (v.Contains("onelevelband")) basis = basis with { TwoLevelBand = false };
        if (v.Contains("vall")) basis = basis with { PostVerticalsPerWavelength = 0 };
        if (v.Contains("nopms3")) basis = basis with { StackedRegions = false };
        if (v.Contains("postnone")) basis = basis with { PostSheet = PlanarPostSheet.None };
        Console.WriteLine($"{Path.GetFileName(cem)} [{string.Join(',', v)}]: levels {string.Join(", ", p.Layers.Select(l => $"{l.Name} z {l.ZM * 1e6:F3} µm"))}; " +
                          $"vias {p.ViaList.Count}; ports {string.Join(", ", ports.Select(q => $"{q.Number} on level {q.LayerIndex}"))}");
        var rows = new List<(string, int, Complex[][])>();
        foreach (bool band in new[] { true, false })
        {
            if ((band && v.Contains("stair-only")) || (!band && v.Contains("band-only"))) continue;
            Set(v);
            try
            {
                var ms = basis with { BoundaryCells = band ? PlanarBoundaryCells.Band : PlanarBoundaryCells.Staircase };
                // "sxN": the staircase at N cells across (the reference mesh)
                if (!band && v.FirstOrDefault(t => t.Length > 2 && t.StartsWith("sx") && char.IsDigit(t[2])) is { } sxc)
                    ms = ms with { MinCellsAcrossConductor = int.Parse(sxc[2..], Inv) };
                var rep = SurfaceMesher.Mesh(p, ms, PlanarEdgeReference.LocalConductorWidth, ports: ports);
                var m = rep.Mesh;
                // "nobandv": the band verticals removed (the levels then join only through the grid's verticals)
                if (band && v.Contains("nobandv")) { var m0 = m; m = m with { Bases = m.Bases.Where(b => !PlanarBandMesh.IsBandVertical(m0, b)).ToList() }; }
                var r = PlanarSolve.Run(p, m, PlanarPorts.ResolveAll(m, ports), f,
                    new PlanarSolveSettings(Fill: PlanarFillSettings.Default with { EdgePortReturn = v.Contains("series") ? PlanarEdgePortReturn.SeriesGap : PlanarEdgePortReturn.Ground }, Deembed: false));
                int tri = m.Cells.Count(c => c.Shape?.Kind == PlanarElementKind.Triangle);
                int trap = m.Cells.Count(c => c.Shape?.Kind == PlanarElementKind.CurvedRowTrapezoid);
                Console.WriteLine($"  {(band ? "band" : "stair")}: N {r.UnknownCount}, triangles {tri}, curved-row {trap}, band verticals " +
                                  $"{m.Bases.Count(b => PlanarBandMesh.IsBandVertical(m, b))}, grid verticals " +
                                  $"{m.Bases.Count(b => b.Direction == PlanarBasisDirection.Z && !PlanarBandMesh.IsBandVertical(m, b))}, walls {m.Bases.Count(b => b.IsWall)}");
                rows.Add((band ? "band" : "stair", r.UnknownCount, r.Points.Select(pt => new[] { pt.S[0, 0], pt.S[0, 1], pt.S[1, 0], pt.S[1, 1] }).ToArray()));
            }
            finally { Reset(); }
        }
        for (int k = 0; k < f.Length; k++)
            Console.WriteLine($"  {f[k] / 1e9,5:F2} GHz  " + string.Join("   ", rows.Select(r =>
            {
                Complex s11 = r.Item3[k][0], s12 = r.Item3[k][1], s21 = r.Item3[k][2], s22 = r.Item3[k][3];
                Complex y12 = -2 * s12 / ((1 + s11) * (1 + s22) - s12 * s21) / 50;
                Complex z = -1 / y12;
                return $"{r.Item1} L {z.Imaginary / (2 * Math.PI * f[k]) * 1e9:F4} nH R {z.Real:F3}";
            })));
        if (refS2p is null) return;
        var reference = ReadS2p(refS2p);
        // "reflN": N pH of series inductance taken off the reference, half at each port (a 3D lumped port's sheet)
        if (v.FirstOrDefault(t => t.StartsWith("refl") && t.Length > 4) is { } rl)
        {
            double lp = double.Parse(rl[4..], Inv) * 1e-12 / 2;
            reference = reference.Select(r =>
            {
                Complex s11 = r.S[0], s12 = r.S[1], s21 = r.S[2], s22 = r.S[3];
                Complex d = (1 - s11) * (1 - s22) - s12 * s21;
                Complex z11 = 50 * ((1 + s11) * (1 - s22) + s12 * s21) / d, z22 = 50 * ((1 - s11) * (1 + s22) + s12 * s21) / d;
                Complex z12 = 50 * 2 * s12 / d, z21 = 50 * 2 * s21 / d;
                Complex jwl = Complex.ImaginaryOne * 2 * Math.PI * r.F * lp;
                z11 -= jwl; z22 -= jwl;
                Complex e = (z11 + 50) * (z22 + 50) - z12 * z21;
                return (r.F, new[] { ((z11 - 50) * (z22 + 50) - z12 * z21) / e, 2 * 50 * z12 / e, 2 * 50 * z21 / e, ((z11 + 50) * (z22 - 50) - z12 * z21) / e });
            }).ToList();
            Console.WriteLine($"  reference with {lp * 2e12:F0} pH of series inductance removed, half at each port");
        }
        Console.WriteLine($"  pairwise against {Path.GetFileName(refS2p)}: complex VSWR on S11 / S22, |ΔS21|");
        for (int k = 0; k < f.Length; k++)
        {
            var hit = reference.Where(r => Math.Abs(r.F - f[k]) < 1e-6 * f[k]).ToList();
            if (hit.Count == 0) { Console.WriteLine($"  {f[k] / 1e9,5:F2} GHz  (not in the reference)"); continue; }
            var all = rows.Select(r => (r.Item1, r.Item3[k])).Append(("ref", hit[0].S)).ToList();
            var parts = new List<string>();
            for (int a = 0; a < all.Count; a++)
                for (int b = a + 1; b < all.Count; b++)
                    parts.Add($"{all[a].Item1}|{all[b].Item1} {RfHelpers.VswrFromGamma(all[a].Item2[0], all[b].Item2[0]):F4} / " +
                              $"{RfHelpers.VswrFromGamma(all[a].Item2[3], all[b].Item2[3]):F4}, {(all[a].Item2[2] - all[b].Item2[2]).Magnitude:E2}");
            Complex[] rs = hit[0].S;
            Complex zr = -1 / (-2 * rs[1] / ((1 + rs[0]) * (1 + rs[3]) - rs[1] * rs[2]) / 50);
            Console.WriteLine($"  {f[k] / 1e9,5:F2} GHz  ref L {zr.Imaginary / (2 * Math.PI * f[k]) * 1e9:F4} nH R {zr.Real:F3}   " + string.Join("   ", parts));
        }
    }

    private static (PlanarProblem P, IReadOnlyList<PlanarPort> Ports, PlanarMeshSettings Ms) Load(string what)
    {
        string[] wp = what.Split(':');
        if (double.TryParse(wp[0], NumberStyles.Float, Inv, out double gap))
        {
            string? gArg = wp.Skip(1).FirstOrDefault(a => a.StartsWith('g'));
            string? iArg = wp.Skip(1).FirstOrDefault(a => a.StartsWith('i'));
            string? fArg = wp.Skip(1).FirstOrDefault(a => a.StartsWith('f'));
            var (fp, fports) = RoundStackedTurnFixture.Build(gap, growth: gArg is null ? 0 : Growth([gArg]),
                                                             lowerInsetUm: iArg is null ? 0 : double.Parse(iArg[1..], Inv),
                                                             feedUm: fArg is null ? RoundStackedTurnFixture.FeedUm : double.Parse(fArg[1..], Inv));
            return (fp, fports, RoundStackedTurnFixture.Settings(true) with { MemoryLimitBytes = 12_000_000_000 });
        }
        string cem = Path.GetFullPath(wp[0]);
        var setup = CircuitRF.Design.Layout.Em.EmSetupPersistence.LoadFromFile(cem);
        string? cws = null;
        for (var d = Path.GetDirectoryName(cem); d is not null && cws is null; d = Path.GetDirectoryName(d))
            cws = Directory.EnumerateFiles(d, "*.cws").FirstOrDefault();
        var res = CircuitRF.Design.Layout.Em.EmSetupResolver.Resolve(cem, setup.LayoutRef, cws, new CircuitRF.Design.Layout.TechnologyCache());
        var (p, ports) = Pcm9.ExtractPublic(setup, res.Source!);
        // "<cem>:gapUm": the thinnest medium layer between the two levels opened to that thickness, the upper level moved with it
        if (wp.Length > 1 && double.TryParse(wp[1], NumberStyles.Float, Inv, out double gapUm) && p.MediumStack is { } stk)
        {
            double z0 = p.Layers[0].ZM, z1 = p.Layers[1].ZM;
            int k = -1;
            for (int i = 0; i < stk.LayerCount; i++)
                if (stk.InterfaceZ[i] >= z0 - 1e-12 && stk.InterfaceZ[i + 1] <= z1 + 1e-12 && (k < 0 || stk.Layers[i].ThicknessM < stk.Layers[k].ThicknessM)) k = i;
            if (k < 0) throw new InvalidOperationException("no medium layer between the levels");
            double d = gapUm * 1e-6 - stk.Layers[k].ThicknessM;
            var ml = stk.Layers.Select((L, i) => i == k ? L with { ThicknessM = gapUm * 1e-6 } : L).ToList();
            var newStack = new LayerStack(stk.Bottom, ml, stk.Top);
            var lv = p.Layers.Select(L => L.ZM > stk.InterfaceZ[k] + 1e-12 ? L with { ZM = L.ZM + d } : L).ToList();
            Console.WriteLine($"gap: medium layer {k} {stk.Layers[k].ThicknessM * 1e6:F3} µm -> {gapUm:F3} µm; levels at {string.Join(", ", lv.Select(L => (L.ZM * 1e6).ToString("F3", Inv)))} µm");
            p = p with { MediumStack = newStack, Layers = lv };
        }
        // "<cem>:epsN": the thin layer between the levels given εr N (its loss kept)
        if (wp.FirstOrDefault(a => a.StartsWith("eps")) is { } ea && p.MediumStack is { } es)
        {
            double eps = double.Parse(ea[3..], Inv);
            double z0 = p.Layers[0].ZM, z1 = p.Layers[1].ZM;
            int k = -1;
            for (int i = 0; i < es.LayerCount; i++)
                if (es.InterfaceZ[i] >= z0 - 1e-12 && es.InterfaceZ[i + 1] <= z1 + 1e-12 && (k < 0 || es.Layers[i].ThicknessM < es.Layers[k].ThicknessM)) k = i;
            var old = es.Layers[k].Material;
            var ml = es.Layers.Select((L, i) => i == k ? L with { Material = old with { EpsR = eps } } : L).ToList();
            p = p with { MediumStack = new LayerStack(es.Bottom, ml, es.Top) };
            Console.WriteLine($"eps: medium layer {k} εr {old.EpsR} -> {eps}; below it εr {(k > 0 ? es.Layers[k - 1].Material.EpsR : double.NaN)}");
        }
        if (wp.Contains("bst12img")) Console.WriteLine("bst12img: BST-12 image arithmetic on every pairing");
        // "<cem>:nvK": via polygon K (in the dump's order) removed
        var drop = wp.Skip(1).Where(a => a.StartsWith("nv")).Select(a => int.Parse(a[2..])).ToHashSet();
        if (drop.Count > 0 && p.Vias is { } vias)
        {
            var flat = vias.SelectMany(v => v.Polygons.Select(poly => (v, poly))).ToList();
            var keep = flat.Where((_, k) => !drop.Contains(k)).Select(t => t.v with { Polygons = [t.poly] }).ToList();
            Console.WriteLine($"vias: {flat.Count} polygons, {keep.Count} kept");
            p = p with { Vias = keep };
        }
        return (p, ports, setup.PlanarMesh with { MemoryLimitBytes = 12_000_000_000, BoundaryCells = PlanarBoundaryCells.Band });
    }

    /// <summary>
    /// The difference-mode potential of every support pair that is one element on both levels: D = (P11 + P22 − 2·P12)/A²
    /// with P the scalar kernel's pulse moment. Two plates d apart read D ≈ d/(ε A)·(the kernel's normalisation) and positive;
    /// reported as D·A/d, which should be one number for every element kind, by kind.
    /// </summary>
    private static void PqCheck(string what, double f)
    {
        var (p, ports, ms) = Load(what);
        var rep = SurfaceMesher.Mesh(p, ms, PlanarEdgeReference.LocalConductorWidth, ports: ports);
        var mesh = PlanarLocalGridFill.SupportMesh(rep.Mesh);
        var cores = PlanarBandFill.BuildCores(mesh, PlanarFillSettings.Default);
        var set = PlanarFrequencyKernel.Fit(p, f).Set!.For(cores.GridCores);
        var levels = PlanarLevels.From(p);
        var pr = PlanarBandFill.BandPairings.Resolve(cores, set, levels);
        double d = levels.Of(1) - levels.Of(0);
        var sup = cores.Supports;
        var byKey = new Dictionary<(long, long, long), int>();
        static long K(double v) => (long)Math.Round(v * 1e9);   // 1 nm
        for (int i = 0; i < sup.Length; i++)
            if (sup[i].Layer == 0) byKey[(K(sup[i].Ox), K(sup[i].Oy), K(sup[i].Area * 1e6))] = i;
        var stats = new Dictionary<string, List<double>>();
        int neg = 0;
        for (int j = 0; j < sup.Length; j++)
        {
            if (sup[j].Layer != 1 || !byKey.TryGetValue((K(sup[j].Ox), K(sup[j].Oy), K(sup[j].Area * 1e6)), out int i)) continue;
            Complex p11 = PlanarBandFill.ScalarMoment(cores, pr, i, i), p22 = PlanarBandFill.ScalarMoment(cores, pr, j, j);
            Complex p12 = PlanarBandFill.ScalarMoment(cores, pr, i, j), p21 = PlanarBandFill.ScalarMoment(cores, pr, j, i);
            double a = sup[i].Area;
            Complex dd = (p11 + p22 - p12 - p21) / (a * a);
            double norm = dd.Real * a / d;
            var c = sup[i].Cell >= 0 ? mesh.Cells[sup[i].Cell] : null;
            string kind = c is null ? "?" : c.Shape?.Kind.ToString() ?? (c.IsBand ? "band" : "grid");
            (stats.TryGetValue(kind, out var l) ? l : stats[kind] = []).Add(norm);
            if (norm < 0 && neg++ < 10)
                Console.WriteLine($"  negative: {kind} at ({sup[i].Ox * 1e6:F2}, {sup[i].Oy * 1e6:F2}) µm, A {a * 1e12:F2} µm², diam {sup[i].Diam * 1e6:F2} µm, " +
                                  $"P11/A² {(p11 / (a * a)).Real:E4}, P22/A² {(p22 / (a * a)).Real:E4}, P12/A² {(p12 / (a * a)).Real:E4}, D·A/d {norm:E3}");
        }
        Console.WriteLine($"{what}: levels {d * 1e6:F3} µm apart; D·A/d by kind (min / median / max, count):");
        foreach (var (kind, l) in stats.OrderBy(k => k.Key))
        {
            l.Sort();
            Console.WriteLine($"  {kind,-20} {l[0],12:E3} {l[l.Count / 2],12:E3} {l[^1],12:E3}  ({l.Count}, {l.Count(x => x < 0)} negative)");
        }
    }

    private static void PairEnergy(string what, double f)
    {
        var (p, ports, ms) = Load(what);
        var rep = SurfaceMesher.Mesh(p, ms, PlanarEdgeReference.LocalConductorWidth, ports: ports);
        var mesh = PlanarLocalGridFill.SupportMesh(rep.Mesh);
        var cores = PlanarBandFill.BuildCores(mesh, PlanarFillSettings.Default);
        var set = PlanarFrequencyKernel.Fit(p, f).Set!.For(cores.GridCores);
        var pr = PlanarBandFill.BandPairings.Resolve(cores, set, PlanarLevels.From(p));
        var sup = cores.Supports;
        int n = sup.Length;
        var self = new double[n];
        for (int i = 0; i < n; i++) self[i] = PlanarBandFill.ScalarMoment(cores, pr, i, i).Real / (sup[i].Area * sup[i].Area);
        string Kind(int i) => sup[i].Cell >= 0 && mesh.Cells[sup[i].Cell].Shape is { } sh ? sh.Kind.ToString() : "grid";
        var stats = new Dictionary<string, (int N, int Neg, double Worst)>();
        var worstList = new List<(double R, string Text)>();
        for (int i = 0; i < n; i++)
            for (int j = i + 1; j < n; j++)
            {
                double dx = sup[i].Ox - sup[j].Ox, dy = sup[i].Oy - sup[j].Oy, dmax = Math.Max(sup[i].Diam, sup[j].Diam);
                if (dx * dx + dy * dy > 1.0 * dmax * dmax) continue;
                if (!mesh.Cells[sup[i].Cell].IsBand && !mesh.Cells[sup[j].Cell].IsBand) continue;   // grid pairs are the grid's
                double pij = PlanarBandFill.ScalarMoment(cores, pr, i, j).Real / (sup[i].Area * sup[j].Area);
                double pji = PlanarBandFill.ScalarMoment(cores, pr, j, i).Real / (sup[i].Area * sup[j].Area);
                double e = self[i] + self[j] - pij - pji;
                double rel = e / (self[i] + self[j]);
                string key = (sup[i].Layer == sup[j].Layer ? "same " : "cross ") + string.Join("/", new[] { Kind(i), Kind(j) }.Order());
                var st = stats.TryGetValue(key, out var x) ? x : (N: 0, Neg: 0, Worst: double.PositiveInfinity);
                stats[key] = (st.N + 1, st.Neg + (e < 0 ? 1 : 0), Math.Min(st.Worst, rel));
                if (e < 0)
                    worstList.Add((rel, $"{key} ({sup[i].Ox * 1e6:F2}, {sup[i].Oy * 1e6:F2}) L{sup[i].Layer} A {sup[i].Area * 1e12:F2} µm² d {sup[i].Diam * 1e6:F2} | " +
                                        $"({sup[j].Ox * 1e6:F2}, {sup[j].Oy * 1e6:F2}) L{sup[j].Layer} A {sup[j].Area * 1e12:F2} µm² d {sup[j].Diam * 1e6:F2}: " +
                                        $"Pii {self[i]:E4} Pjj {self[j]:E4} Pij {pij:E4} Pji {pji:E4} → E/(Pii+Pjj) {rel:E3}"));
            }
        Console.WriteLine($"{what}: {n} supports; near pairs by kind (count, negative, worst E/(Pii+Pjj)):");
        foreach (var (k, st) in stats.OrderBy(k => k.Key)) Console.WriteLine($"  {k,-48} {st.N,8} {st.Neg,6} {st.Worst,12:E3}");
        foreach (var (_, t) in worstList.OrderBy(w => w.R).Take(15)) Console.WriteLine("  " + t);
    }

    private static void Charge(string what, double f)
    {
        var (p, ports, ms0) = Load(what);
        double w = 2 * Math.PI * f;
        foreach (bool band in new[] { true, false })
        {
            var ms = ms0 with { BoundaryCells = band ? PlanarBoundaryCells.Band : PlanarBoundaryCells.Staircase };
            var m = SurfaceMesher.Mesh(p, ms, PlanarEdgeReference.LocalConductorWidth, ports: ports).Mesh;
            var r = PlanarSolve.Run(p, m, PlanarPorts.ResolveAll(m, ports), [f],
                new PlanarSolveSettings(Fill: PlanarFillSettings.Default with { EdgePortReturn = PlanarEdgePortReturn.Ground }, Deembed: false,
                                        CurrentDensityPortNumber: 1, CurrentDensityFrequencyHz: f));
            var I = r.CapturedCurrents!.Value;
            var q = new Complex[m.Cells.Count];
            for (int b = 0; b < m.Bases.Count; b++)
            {
                var (ha, hb) = PlanarBasisFunctions.Halves(m, m.Bases[b]);
                q[ha.CellIndex] += -ha.Sign * I[b] / (Complex.ImaginaryOne * w);
                q[hb.CellIndex] += -hb.Sign * I[b] / (Complex.ImaginaryOne * w);
            }
            {
                Complex sumZ = 0; double absZ = 0;
                var vz = new List<(int B, Complex I)>();
                for (int b = 0; b < m.Bases.Count; b++)
                    if (m.Bases[b].Direction == PlanarBasisDirection.Z) { sumZ += I[b]; absZ += I[b].Magnitude; vz.Add((b, I[b])); }
                Complex y11 = r.Points[0].RawS[0, 0];
                var sp = r.Points[0].S;
                Complex s11 = sp[0, 0], s12 = sp[0, 1], s21 = sp[1, 0], s22 = sp[1, 1];
                Complex dd = (1 + s11) * (1 + s22) - s12 * s21;
                Complex Y11 = ((1 - s11) * (1 + s22) + s12 * s21) / dd / 50;
                Console.WriteLine($"   verticals {vz.Count}: Σ I_z {sumZ.Magnitude * 1e3:F4} mA ∠{sumZ.Phase * 180 / Math.PI:F1}°, Σ|I_z| {absZ * 1e3:F4} mA; port 1 current (Y11 at 1 V) {Y11.Magnitude * 1e3:F4} mA ∠{Y11.Phase * 180 / Math.PI:F1}°");
                foreach (var (b, iz) in vz.OrderByDescending(t => t.I.Magnitude).Take(6))
                {
                    var c = m.Cells[m.Bases[b].CellA];
                    Console.WriteLine($"     vertical {b} {(PlanarBandMesh.IsBandVertical(m, m.Bases[b]) ? "band" : "grid")} at ({c.CentroidX * 1e6:F2}, {c.CentroidY * 1e6:F2}) µm: {iz.Magnitude * 1e3:F4} mA ∠{iz.Phase * 180 / Math.PI:F1}°");
                }
            }
            const double bin = 10e-6;
            var bins = new Dictionary<(long, long), (Complex Q0, Complex Q1)>();
            double t0 = 0, t1 = 0;
            for (int c = 0; c < m.Cells.Count; c++)
            {
                var cell = m.Cells[c];
                var key = ((long)Math.Floor(cell.CentroidX / bin), (long)Math.Floor(cell.CentroidY / bin));
                var cur = bins.TryGetValue(key, out var x) ? x : default;
                if (cell.LayerIndex == 0) { cur.Q0 += q[c]; t0 += q[c].Magnitude; } else { cur.Q1 += q[c]; t1 += q[c].Magnitude; }
                bins[key] = cur;
            }
            double sumAbs = bins.Values.Sum(v => v.Q0.Magnitude + v.Q1.Magnitude), sumNet = bins.Values.Sum(v => (v.Q0 + v.Q1).Magnitude);
            Console.WriteLine($"{(band ? "band " : "stair")}: N {m.Bases.Count}; Σ|Q| level0 {t0 * 1e15:F3} fC, level1 {t1 * 1e15:F3} fC; over 10 µm bins " +
                              $"Σ(|Q0|+|Q1|) {sumAbs * 1e15:F3} fC, Σ|Q0+Q1| {sumNet * 1e15:F3} fC (difference-mode share {1 - sumNet / sumAbs:F3}); " +
                              $"total Q0 {bins.Values.Aggregate(Complex.Zero, (a, v) => a + v.Q0).Magnitude * 1e15:F3}, Q1 {bins.Values.Aggregate(Complex.Zero, (a, v) => a + v.Q1).Magnitude * 1e15:F3} fC");
            {
                string Kd(int c) => m.Cells[c].Shape?.Kind.ToString() ?? (m.Cells[c].IsBlock ? "block" : "grid");
                int shown = 0;
                foreach (int c in Enumerable.Range(0, m.Cells.Count).OrderByDescending(c => q[c].Magnitude).Take(8))
                {
                    if (shown++ < 3)
                        for (int b = 0; b < m.Bases.Count; b++)
                        {
                            var bs = m.Bases[b];
                            if (bs.CellA != c && bs.CellB != c) continue;
                            int o = bs.CellA == c ? bs.CellB : bs.CellA;
                            Console.WriteLine($"       basis {b} {bs.Direction}{(bs.AttachesToGround ? " (ground)" : "")} cells {bs.CellA}->{bs.CellB} (other L{m.Cells[o].LayerIndex} {Kd(o)} at ({m.Cells[o].CentroidX * 1e6:F2}, {m.Cells[o].CentroidY * 1e6:F2})): I {I[b].Magnitude * 1e3:F3} mA ∠{I[b].Phase * 180 / Math.PI:F0}°");
                        }
                    var cell = m.Cells[c];
                    int nb = m.Bases.Count(b => b.CellA == c || b.CellB == c);
                    int nv = m.Bases.Count(b => (b.CellA == c || b.CellB == c) && b.Direction == PlanarBasisDirection.Z);
                    double area = cell.Shape?.Area ?? (cell.XMax - cell.XMin) * (cell.YMax - cell.YMin);
                    Console.WriteLine($"   cell {c} L{cell.LayerIndex} {Kd(c)} at ({cell.CentroidX * 1e6:F2}, {cell.CentroidY * 1e6:F2}) µm, A {area * 1e12:F2} µm², " +
                                      $"bases {nb} ({nv} vertical), stack {cell.Stack}: Q {q[c].Magnitude * 1e15:F2} fC ∠{q[c].Phase * 180 / Math.PI:F0}°");
                }
            }
            foreach (var (k, v) in bins.OrderByDescending(kv => (kv.Value.Q0 - kv.Value.Q1).Magnitude).Take(8))
                Console.WriteLine($"   bin ({k.Item1 * 10}, {k.Item2 * 10}) µm: Q0 {v.Q0.Magnitude * 1e15:F3} fC ∠{v.Q0.Phase * 180 / Math.PI:F0}°, Q1 {v.Q1.Magnitude * 1e15:F3} fC ∠{v.Q1.Phase * 180 / Math.PI:F0}°");
        }
    }

    private static void ScalarEig(string what, bool band, int part)
    {
        var (p, ports, ms0) = Load(what);
        var ms = ms0 with { BoundaryCells = band ? PlanarBoundaryCells.Band : PlanarBoundaryCells.Staircase };
        var mesh = PlanarLocalGridFill.SupportMesh(SurfaceMesher.Mesh(p, ms, PlanarEdgeReference.LocalConductorWidth, ports: ports).Mesh);
        var cores = PlanarBandFill.BuildCores(mesh, PlanarFillSettings.Default);
        var levels = PlanarLevels.From(p);
        double[] f = [0.5e9, 1e9, 2e9];
        var zs = f.Select(fk => PlanarBandFill.FillMultiLevelLower(cores, PlanarFrequencyKernel.Fit(p, fk).Set!.For(cores.GridCores), levels, 2 * Math.PI * fk)).ToArray();
        int n = mesh.Bases.Count;
        // jωZ = S + jωR − ω²L at three ω: S from the inverse of [1, jω, −ω²]
        var a = new Complex[3, 3];
        for (int k = 0; k < 3; k++) { double w = 2 * Math.PI * f[k]; a[k, 0] = 1; a[k, 1] = Complex.ImaginaryOne * w; a[k, 2] = -w * w; }
        var inv = Inv3(a);
        var sm = new NumFlat.Mat<double>(n, n);
        double imMax = 0, reMax = 0;
        for (int i = 0; i < n; i++)
            for (int j = 0; j <= i; j++)
            {
                Complex sv = 0;
                for (int k = 0; k < 3; k++) sv += inv[part, k] * Complex.ImaginaryOne * (2 * Math.PI * f[k]) * zs[k].Lower(i, j);
                sm[i, j] = sm[j, i] = sv.Real;
                imMax = Math.Max(imMax, Math.Abs(sv.Imaginary)); reMax = Math.Max(reMax, Math.Abs(sv.Real));
            }
        var evd = NumFlat.MatrixDecompositions.Evd(sm);
        var d = evd.D;
        var order = Enumerable.Range(0, n).OrderBy(i => d[i]).ToArray();
        double max = d[order[^1]];
        Console.WriteLine($"part {new[] { "S", "R", "L" }[part]}: largest |Re| {reMax:E3}, largest |Im| {imMax:E3}");
        Console.WriteLine($"{what} [{(band ? "band" : "stair")}]: N {n}; eigenvalues relative to the largest: lowest " +
                          string.Join(", ", order.Take(8).Select(i => (d[i] / max).ToString("E2", Inv))) + $"; negative below −1e-9: {order.Count(i => d[i] / max < -1e-9)}");
        foreach (int e in order.Take(2))
        {
            Console.WriteLine($"  eigenvalue {d[e] / max:E3}: its largest components");
            foreach (int b in Enumerable.Range(0, n).OrderByDescending(b => Math.Abs(evd.V[b, e])).Take(10))
            {
                var bs = mesh.Bases[b];
                var c = mesh.Cells[bs.CellA];
                string kind = bs.Direction == PlanarBasisDirection.Z ? (PlanarBandMesh.IsBandVertical(mesh, bs) ? "band vertical" : "grid vertical")
                            : bs.IsEdge ? $"edge {mesh.Cells[bs.CellA].Shape?.Kind.ToString() ?? "grid"}|{mesh.Cells[bs.CellB].Shape?.Kind.ToString() ?? "grid"}" : "grid " + bs.Direction;
                Console.WriteLine($"    basis {b} L{bs.LayerIndex} {kind} near ({c.CentroidX * 1e6:F2}, {c.CentroidY * 1e6:F2}) µm: {evd.V[b, e]:F4}");
            }
        }
    }

    private static void WCheck(string what, double[] freqs)
    {
        var (p, ports, ms) = Load(what);
        var m0 = SurfaceMesher.Mesh(p, ms, PlanarEdgeReference.LocalConductorWidth, ports: ports).Mesh;
        var resolved = PlanarPorts.ResolveAll(m0, ports);
        var mesh = PlanarLocalGridFill.SupportMesh(m0);
        var st = PlanarFillSettings.Default with { EdgePortReturn = PlanarEdgePortReturn.Ground };
        var cores = PlanarBandFill.BuildCores(mesh, st);
        var levels = PlanarLevels.From(p);
        var terms = PlanarGroundedEdgePort.Terminals(mesh, resolved);
        var sup = cores.Supports;
        int n = mesh.Bases.Count, k = terms.Count, np = resolved.Count;
        // how many horizontal bases have a half that is not its cell's whole support
        int strips = 0;
        for (int i = 0; i < n; i++)
        {
            if (mesh.Bases[i].Direction == PlanarBasisDirection.Z) continue;
            var (ha, hb) = PlanarBasisFunctions.Halves(mesh, mesh.Bases[i]);
            var fa = cores.Halves[2 * i]; var fb = cores.Halves[2 * i + 1];
            bool same = (fa.Support == cores.SupportOfCell[ha.CellIndex] && fb.Support == cores.SupportOfCell[hb.CellIndex]) ||
                        (fa.Support == cores.SupportOfCell[hb.CellIndex] && fb.Support == cores.SupportOfCell[ha.CellIndex]);
            if (!same) strips++;
        }
        Console.WriteLine($"{what}: N {n}, supports {sup.Length} ({mesh.Cells.Count} cells), port rooftops {k}, horizontal bases with a strip half {strips}");
        foreach (double f in freqs)
        {
            double w = 2 * Math.PI * f;
            var set = PlanarFrequencyKernel.Fit(p, f).Set!.For(cores.GridCores);
            var pr = PlanarBandFill.BandPairings.Resolve(cores, set, levels);
            Complex Pav(int sa, int sb) => PlanarBandFill.ScalarMoment(cores, pr, Math.Max(sa, sb), Math.Min(sa, sb)) / (sup[sa].Area * sup[sb].Area);
            var so = terms.Select(t => cores.SupportOfCell[t.OuterCell]).ToArray();
            var wUsed = new Complex[k][]; var wFill = new Complex[k][];
            double worst = 0, pSelf = 0; int worstI = -1, worstT = -1;
            for (int t = 0; t < k; t++)
            {
                wUsed[t] = new Complex[n]; wFill[t] = new Complex[n];
                pSelf = Math.Max(pSelf, Pav(so[t], so[t]).Magnitude);
                int tt = t;
                Parallel.For(0, n, i =>
                {
                    var (ha, hb) = PlanarBasisFunctions.Halves(mesh, mesh.Bases[i]);
                    Complex u = ha.Sign * Pav(cores.SupportOfCell[ha.CellIndex], so[tt]) + hb.Sign * Pav(cores.SupportOfCell[hb.CellIndex], so[tt]);
                    wUsed[tt][i] = u;
                    if (mesh.Bases[i].Direction == PlanarBasisDirection.Z) { wFill[tt][i] = u; return; }
                    var fa = cores.Halves[2 * i]; var fb = cores.Halves[2 * i + 1];
                    wFill[tt][i] = Math.Sign(fa.Div) * Pav(fa.Support, so[tt]) + Math.Sign(fb.Div) * Pav(fb.Support, so[tt]);
                });
                for (int i = 0; i < n; i++)
                {
                    double d = (wUsed[t][i] - wFill[t][i]).Magnitude;
                    if (d > worst) { worst = d; worstI = i; worstT = t; }
                }
            }
            Console.WriteLine($"  {f / 1e9:F2} GHz: the outer cells' self potential {pSelf:E3}; largest |W_used − W_fill| {worst:E3} ({worst / pSelf:E2} of it)");
            if (worstI >= 0)
            {
                var bs = mesh.Bases[worstI]; var ca = mesh.Cells[bs.CellA]; var cb = mesh.Cells[bs.CellB];
                var oc = mesh.Cells[terms[worstT].OuterCell];
                Console.WriteLine($"     at basis {worstI} L{bs.LayerIndex} cells ({ca.CentroidX * 1e6:F2}, {ca.CentroidY * 1e6:F2}) {Kind(mesh, bs.CellA)} / ({cb.CentroidX * 1e6:F2}, {cb.CentroidY * 1e6:F2}) {Kind(mesh, bs.CellB)}; " +
                                  $"outer cell L{oc.LayerIndex} at ({oc.CentroidX * 1e6:F2}, {oc.CentroidY * 1e6:F2}) µm");
            }
            // the same per basis kind
            var byKind = new Dictionary<string, (int N, double Worst, double Sum)>();
            for (int i = 0; i < n; i++)
            {
                var bs = mesh.Bases[i];
                string kind = bs.Direction == PlanarBasisDirection.Z ? "vertical" : cores.IsGridBasis(i) ? "grid" : $"band {Kind(mesh, bs.CellA)}|{Kind(mesh, bs.CellB)}";
                double d = 0;
                for (int t = 0; t < k; t++) d = Math.Max(d, (wUsed[t][i] - wFill[t][i]).Magnitude);
                var cur = byKind.TryGetValue(kind, out var x) ? x : default;
                byKind[kind] = (cur.N + 1, Math.Max(cur.Worst, d), cur.Sum + d);
            }
            foreach (var (kind, v) in byKind.OrderByDescending(kv => kv.Value.Worst))
                Console.WriteLine($"     {kind,-48} {v.N,6} bases, worst {v.Worst / pSelf:E2}, mean {v.Sum / v.N / pSelf:E2} of the self potential");

            var system = PlanarSystem.BuildMultiLevel(cores, set, levels, w);
            foreach (bool fill in new[] { false, true })
            {
                var y = Woodbury(system, resolved, terms, fill ? wFill : wUsed, (t, u) => Pav(so[t], so[u]), w, n);
                Complex z = -1 / y[0, 1];
                Console.WriteLine($"     W {(fill ? "from the fill's halves" : "as the solve forms it")}: L {z.Imaginary / w * 1e9:F4} nH, R {z.Real:F3} Ω; Y11 {y[0, 0]}, Y12 {y[0, 1]}, Y22 {y[1, 1]}");
            }
        }
    }

    /// <summary>PlanarGroundedEdgePort.Solve's algebra with W handed in.</summary>
    private static Complex[,] Woodbury(IPlanarOperator system, IReadOnlyList<PlanarPortResolution> ports,
                                       IReadOnlyList<PlanarGroundedEdgePort.Terminal> terms, Complex[][] wcol,
                                       Func<int, int, Complex> q, double omega, int n)
    {
        int k = terms.Count, p = ports.Count;
        var l = new NumFlat.Vec<Complex>[2 * k];
        for (int t = 0; t < k; t++)
        {
            var u = new NumFlat.Vec<Complex>(n);
            u[terms[t].Basis] = terms[t].Sign;
            l[t] = u;
            var wv = new NumFlat.Vec<Complex>(n);
            for (int i = 0; i < n; i++) wv[i] = wcol[t][i];
            l[k + t] = wv;
        }
        var rhs = new NumFlat.Vec<Complex>[p + 2 * k];
        for (int j = 0; j < p; j++) rhs[j] = PlanarExcitation.RightHandSide(n, ports[j]);
        for (int c = 0; c < 2 * k; c++) rhs[p + c] = l[c];
        var sol = system.Solve(rhs);
        static Complex Dot(NumFlat.Vec<Complex> a, NumFlat.Vec<Complex> b) { Complex s = 0; for (int i = 0; i < a.Count; i++) s += a[i] * b[i]; return s; }
        Complex inv = Complex.ImaginaryOne * omega * EmConstants.Eps0;
        var g = new NumFlat.Mat<Complex>(2 * k, 2 * k);
        for (int r = 0; r < 2 * k; r++)
            for (int c = 0; c < 2 * k; c++)
                g[r, c] = Dot(l[r], sol[p + c]);
        for (int t = 0; t < k; t++)
        {
            g[t, k + t] -= inv;
            g[k + t, t] -= inv;
            for (int u = 0; u < k; u++) g[k + t, k + u] -= inv * q(t, u);
        }
        var gLu = g.Lu();
        var y = new Complex[p, p];
        for (int j = 0; j < p; j++)
        {
            var yv = sol[j];
            var ly = new NumFlat.Vec<Complex>(2 * k);
            for (int r = 0; r < 2 * k; r++) ly[r] = Dot(l[r], yv);
            var coef = gLu.Solve(ly);
            var x = yv.Copy();
            for (int c = 0; c < 2 * k; c++)
            {
                var xc = sol[p + c];
                for (int i = 0; i < n; i++) x[i] -= coef[c] * xc[i];
            }
            for (int i = 0; i < p; i++) y[i, j] = PlanarExcitation.PortCurrent(x, ports[i]);
        }
        return y;
    }

    private static Complex[,] Inv3(Complex[,] a)
    {
        var r = new Complex[3, 3];
        Complex det = a[0, 0] * (a[1, 1] * a[2, 2] - a[1, 2] * a[2, 1]) - a[0, 1] * (a[1, 0] * a[2, 2] - a[1, 2] * a[2, 0]) + a[0, 2] * (a[1, 0] * a[2, 1] - a[1, 1] * a[2, 0]);
        for (int i = 0; i < 3; i++)
            for (int j = 0; j < 3; j++)
            {
                int i1 = (j + 1) % 3, i2 = (j + 2) % 3, j1 = (i + 1) % 3, j2 = (i + 2) % 3;
                r[i, j] = (a[i1, j1] * a[i2, j2] - a[i1, j2] * a[i2, j1]) / det;
            }
        return r;
    }

    private static void Dc(string what)
    {
        var (p, ports, ms0) = Load(what);
        foreach (bool band in new[] { true, false })
        {
            var m = SurfaceMesher.Mesh(p, ms0 with { BoundaryCells = band ? PlanarBoundaryCells.Band : PlanarBoundaryCells.Staircase },
                                       PlanarEdgeReference.LocalConductorWidth, ports: ports).Mesh;
            var r = PlanarDcSolve.Solve(p, m, PlanarPorts.ResolveAll(m, ports));
            Console.WriteLine($"{(band ? "band " : "stair")}: Y12 {r.Y[0, 1]}, R12 = −1/Y12 {(-1 / r.Y[0, 1]).Real * 1e3:F3} mΩ");
            foreach (var t in r.Notes) Console.WriteLine("   " + t[..Math.Min(300, t.Length)]);
        }
    }

    private static void Graph(string what)
    {
        var (p, ports, ms0) = Load(what);
        foreach (bool band in new[] { true, false })
        {
            var m = SurfaceMesher.Mesh(p, ms0 with { BoundaryCells = band ? PlanarBoundaryCells.Band : PlanarBoundaryCells.Staircase },
                                       PlanarEdgeReference.LocalConductorWidth, ports: ports).Mesh;
            var parent = Enumerable.Range(0, m.Cells.Count).ToArray();
            int Find(int x) { while (parent[x] != x) x = parent[x] = parent[parent[x]]; return x; }
            foreach (var b in m.Bases) { int a = Find(b.CellA), c = Find(b.CellB); if (a != c) parent[a] = c; }
            var res = PlanarPorts.ResolveAll(m, ports);
            var comps = Enumerable.Range(0, m.Cells.Count).GroupBy(Find).OrderByDescending(g => g.Count()).ToList();
            Console.WriteLine($"{(band ? "band " : "stair")}: {m.Cells.Count} cells in {comps.Count} components; largest " +
                              string.Join(", ", comps.Take(6).Select(g => $"{g.Count()} (levels {string.Join("/", g.Select(c => m.Cells[c].LayerIndex).Distinct().Order())})")));
            foreach (var r in res)
            {
                var roots = r.BasisIndices.Select(b => Find(m.Bases[b].CellA)).Distinct().ToList();
                Console.WriteLine($"   port: components {string.Join(", ", roots.Select(x => $"{x} ({comps.First(g => g.Key == x).Count()} cells)"))}");
            }
            // per-level components: is each level's metal one piece?
            foreach (int lvl in m.Cells.Select(c => c.LayerIndex).Distinct().Order())
            {
                var pl = Enumerable.Range(0, m.Cells.Count).ToArray();
                int F(int x) { while (pl[x] != x) x = pl[x] = pl[pl[x]]; return x; }
                foreach (var b in m.Bases)
                    if (b.Direction != PlanarBasisDirection.Z && m.Cells[b.CellA].LayerIndex == lvl) { int a = F(b.CellA), c = F(b.CellB); if (a != c) pl[a] = c; }
                var cl = Enumerable.Range(0, m.Cells.Count).Where(c => m.Cells[c].LayerIndex == lvl).GroupBy(F).OrderByDescending(g => g.Count()).ToList();
                Console.WriteLine($"   level {lvl} alone: {cl.Count} components: " + string.Join(", ", cl.Take(8).Select(g =>
                {
                    double x = g.Average(c => m.Cells[c].CentroidX), y = g.Average(c => m.Cells[c].CentroidY);
                    return $"{g.Count()} cells about ({x * 1e6:F0}, {y * 1e6:F0}) µm";
                })));
            }
        }
    }

    private static void Power(string what, double f)
    {
        var (p, ports, ms0) = Load(what);
        foreach (bool band in new[] { true, false })
        {
            var m = SurfaceMesher.Mesh(p, ms0 with { BoundaryCells = band ? PlanarBoundaryCells.Band : PlanarBoundaryCells.Staircase },
                                       PlanarEdgeReference.LocalConductorWidth, ports: ports).Mesh;
            var r = PlanarSolve.Run(p, m, PlanarPorts.ResolveAll(m, ports), [f],
                new PlanarSolveSettings(Fill: PlanarFillSettings.Default with { EdgePortReturn = PlanarEdgePortReturn.Ground }, Deembed: false,
                                        CurrentDensityPortNumber: 1, CurrentDensityFrequencyHz: f));
            var I = r.CapturedCurrents!.Value;
            var sm = PlanarLocalGridFill.SupportMesh(m);
            var cores = PlanarBandFill.BuildCores(sm, PlanarFillSettings.Default);
            var levels = PlanarLevels.From(p);
            var z1 = PlanarBandFill.FillMultiLevelLower(cores, PlanarFrequencyKernel.Fit(p, f).Set!.For(cores.GridCores), levels, 2 * Math.PI * f);
            var z2 = PlanarBandFill.FillMultiLevelLower(cores, PlanarFrequencyKernel.Fit(p, f / 2).Set!.For(cores.GridCores), levels, Math.PI * f);
            int n = sm.Bases.Count;
            string G(int b)
            {
                var bs = sm.Bases[b];
                if (bs.Direction == PlanarBasisDirection.Z) return PlanarBandMesh.IsBandVertical(sm, bs) ? "vert-band" : "vert-grid";
                string k = sm.Cells[bs.CellA].IsBand || sm.Cells[bs.CellB].IsBand ? "band" : "grid";
                return $"L{bs.LayerIndex}-{k}";
            }
            var g = Enumerable.Range(0, n).Select(G).ToArray();
            var acc = new Dictionary<string, (Complex P1, Complex P2)>();
            Complex t1 = 0, t2 = 0;
            for (int i = 0; i < n; i++)
                for (int j = 0; j <= i; j++)
                {
                    Complex w = i == j ? Complex.Conjugate(I[i]) * I[j] : 2 * (Complex.Conjugate(I[i]) * I[j]).Real;
                    Complex a = w * z1.Lower(i, j), b = w * z2.Lower(i, j);
                    string key = string.CompareOrdinal(g[i], g[j]) <= 0 ? $"{g[i]} × {g[j]}" : $"{g[j]} × {g[i]}";
                    var cur = acc.TryGetValue(key, out var x) ? x : default;
                    acc[key] = (cur.P1 + a, cur.P2 + b);
                    t1 += a; t2 += b;
                }
            var sp = r.Points[0].S;
            Complex dd = (1 + sp[0, 0]) * (1 + sp[1, 1]) - sp[0, 1] * sp[1, 0];
            Complex y11 = ((1 - sp[0, 0]) * (1 + sp[1, 1]) + sp[0, 1] * sp[1, 0]) / dd / 50;
            Console.WriteLine($"{(band ? "band " : "stair")}: N {n}; IᴴZI {t1 * 1e3:F4} mVA (Y11* = {Complex.Conjugate(y11) * 1e3:F4} mA); split of Im: inductive A = (4X(f) − 2X(f/2))/3, capacitive B = A − X(f)");
            foreach (var (k, v) in acc.OrderByDescending(kv => Math.Abs(kv.Value.P1.Imaginary)))
            {
                double A = (4 * v.P1.Imaginary - 2 * v.P2.Imaginary) / 3, B = A - v.P1.Imaginary;
                Console.WriteLine($"   {k,-26} Re {v.P1.Real * 1e3,10:F4}  Im {v.P1.Imaginary * 1e3,10:F4}  (inductive {A * 1e3,10:F4}, capacitive {B * 1e3,10:F4}) mVA");
            }
        }
    }

    private static void Currents(string what, double f, string prefix)
    {
        var (p, ports, ms0) = Load(what);
        foreach (bool band in new[] { true, false })
        {
            var m = SurfaceMesher.Mesh(p, ms0 with { BoundaryCells = band ? PlanarBoundaryCells.Band : PlanarBoundaryCells.Staircase },
                                       PlanarEdgeReference.LocalConductorWidth, ports: ports).Mesh;
            var r = PlanarSolve.Run(p, m, PlanarPorts.ResolveAll(m, ports), [f],
                new PlanarSolveSettings(Fill: PlanarFillSettings.Default with { EdgePortReturn = PlanarEdgePortReturn.Ground }, Deembed: false,
                                        CurrentDensityPortNumber: 1, CurrentDensityFrequencyHz: f));
            var I = r.CapturedCurrents!.Value;
            using var w = new StreamWriter($"{prefix}-{(band ? "band" : "stair")}.csv");
            w.WriteLine("b,level,kind,ax,ay,bx,by,re,im");
            for (int b = 0; b < m.Bases.Count; b++)
            {
                var bs = m.Bases[b];
                var ca = m.Cells[bs.CellA]; var cb = m.Cells[bs.CellB];
                string kind = bs.Direction == PlanarBasisDirection.Z ? (PlanarBandMesh.IsBandVertical(m, bs) ? "vband" : "vgrid")
                            : ca.IsBand || cb.IsBand ? "band" : "grid";
                w.WriteLine(string.Join(",", b, bs.LayerIndex, kind, (ca.CentroidX * 1e6).ToString("F3", Inv), (ca.CentroidY * 1e6).ToString("F3", Inv),
                    (cb.CentroidX * 1e6).ToString("F3", Inv), (cb.CentroidY * 1e6).ToString("F3", Inv), I[b].Real.ToString("R", Inv), I[b].Imaginary.ToString("R", Inv)));
            }
            Console.WriteLine($"{(band ? "band" : "stair")}: wrote {m.Bases.Count} bases");
        }
    }

    // ── Part A.1: charge conservation of the mesh ───────────────────────────────────────────────

    private static void Conserve(double gap, HashSet<string> v)
    {
        var (_, _, rep) = Mesh(gap, true, v);
        var m = rep.Mesh;
        int checkedB = 0, badFlux = 0, badLeak = 0;
        double worstFlux = 0, worstLeak = 0;
        foreach (var bs in m.Bases)
        {
            if (!bs.IsEdge || bs.Direction == PlanarBasisDirection.Z || bs.IsWall) continue;
            PlanarBasisHalf A, B;
            try { (A, B) = PlanarBasisFunctions.HalfSupports(m, bs); }
            catch (ArgumentException ex) { Console.WriteLine($"  basis on level {bs.LayerIndex}: {ex.Message}"); continue; }
            checkedB++;
            var e0 = bs.EdgeStart!.Value; var e1 = bs.EdgeEnd!.Value;
            foreach (var h in new[] { A, B })
            {
                var (shared, other, worstSide) = Flux(h, e0, e1);
                double fe = Math.Abs(Math.Abs(shared) - 1);
                worstFlux = Math.Max(worstFlux, fe); worstLeak = Math.Max(worstLeak, Math.Abs(worstSide));
                if (fe > 1e-6) { badFlux++; if (badFlux <= 10) Console.WriteLine($"  flux {shared:F6} through its edge, half on cell {h.CellIndex} ({Kind(m, h.CellIndex)}) at {At(e0, e1)}"); }
                if (Math.Abs(worstSide) > 1e-6)
                {
                    badLeak++;
                    if (badLeak <= 20) Console.WriteLine($"  leak {worstSide:E3} through another side of the half on cell {h.CellIndex} ({Kind(m, h.CellIndex)}), basis edge at {At(e0, e1)}, sum of others {other:E3}");
                }
            }
        }
        Console.WriteLine($"gap {gap} [{string.Join(',', v)}]: {checkedB} band bases; flux off 1 on {badFlux} halves (worst {worstFlux:E2}); " +
                          $"current leaving through another side on {badLeak} halves (worst {worstLeak:E2})");
        HangingSides(m);
        // the bases whose pulse the band fill puts on a strip of a grid cell (what the grounded port's update reads as the whole cell)
        var sm = PlanarLocalGridFill.SupportMesh(m);
        var cores = PlanarBandFill.BuildCores(sm, PlanarFillSettings.Default);
        var byLevel = new SortedDictionary<int, int>();
        for (int i = 0; i < sm.Bases.Count; i++)
        {
            if (sm.Bases[i].Direction == PlanarBasisDirection.Z) continue;
            var (ha, hb) = PlanarBasisFunctions.Halves(sm, sm.Bases[i]);
            var fa = cores.Halves[2 * i]; var fb = cores.Halves[2 * i + 1];
            int ca = cores.SupportOfCell[ha.CellIndex], cb = cores.SupportOfCell[hb.CellIndex];
            if (!((fa.Support == ca && fb.Support == cb) || (fa.Support == cb && fb.Support == ca)))
                byLevel[sm.Bases[i].LayerIndex] = byLevel.GetValueOrDefault(sm.Bases[i].LayerIndex) + 1;
        }
        Console.WriteLine($"  bases with a half on a strip of a grid cell: {(byLevel.Count == 0 ? "none" : string.Join(", ", byLevel.Select(kv => $"level {kv.Key}: {kv.Value}")))}; " +
                          $"grid cells {sm.Cells.Count(c => !c.IsBand)}, band elements {sm.Cells.Count(c => c.IsBand)}");
    }

    private static string At(EmPoint a, EmPoint b) => $"({(a.X + b.X) * 0.5e6:F2}, {(a.Y + b.Y) * 0.5e6:F2}) µm";

    private static string Kind(PlanarMesh m, int c) => m.Cells[c].Shape?.Kind.ToString() ?? (m.Cells[c].IsBand ? "band" : "grid");

    /// <summary>∫ f·n̂ over the half's shared edge (the one on e0–e1) and over each other side, Gauss 8 per side.</summary>
    private static (double Shared, double Other, double WorstSide) Flux(PlanarBasisHalf h, EmPoint e0, EmPoint e1)
    {
        var ring = h.Ring;
        double area = 0;
        for (int i = 0; i < ring.Count; i++) { var p = ring[i]; var q = ring[(i + 1) % ring.Count]; area += p.X * q.Y - q.X * p.Y; }
        double orient = Math.Sign(area);
        double shared = 0, other = 0, worst = 0;
        double[] gx = [-0.9602898564975363, -0.7966664774136267, -0.5255324099163290, -0.1834346424956498,
                       0.1834346424956498, 0.5255324099163290, 0.7966664774136267, 0.9602898564975363];
        double[] gw = [0.1012285362903763, 0.2223810344533745, 0.3137066458778873, 0.3626837833783620,
                       0.3626837833783620, 0.3137066458778873, 0.2223810344533745, 0.1012285362903763];
        double len = Math.Sqrt((e1.X - e0.X) * (e1.X - e0.X) + (e1.Y - e0.Y) * (e1.Y - e0.Y));
        for (int i = 0; i < ring.Count; i++)
        {
            var p = ring[i]; var q = ring[(i + 1) % ring.Count];
            double dx = q.X - p.X, dy = q.Y - p.Y;
            double l = Math.Sqrt(dx * dx + dy * dy);
            if (l == 0) continue;
            // outward normal of a counter-clockwise ring: (dy, −dx)/l
            double nx = orient * dy / l, ny = -orient * dx / l;
            double s = 0;
            for (int g = 0; g < 8; g++)
            {
                double t = 0.5 * (gx[g] + 1);
                var (fx, fy) = h.Current.At(p.X + t * dx, p.Y + t * dy);
                s += 0.5 * gw[g] * (fx * nx + fy * ny) * l;
            }
            bool onShared = DistToSeg(p, e0, e1) < 1e-6 * len && DistToSeg(q, e0, e1) < 1e-6 * len;
            if (onShared) shared += s;
            else { other += s; if (Math.Abs(s) > Math.Abs(worst)) worst = s; }
        }
        return (shared, other, worst);
    }

    private static double DistToSeg(EmPoint p, EmPoint a, EmPoint b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y, l2 = dx * dx + dy * dy;
        double t = l2 > 0 ? Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / l2, 0, 1) : 0;
        double ex = p.X - (a.X + t * dx), ey = p.Y - (a.Y + t * dy);
        return Math.Sqrt(ex * ex + ey * ey);
    }

    /// <summary>Every side of a band element that has a vertex of another element of its level strictly inside it (a hanging
    /// vertex), and every side covered by band bases over only part of its length.</summary>
    private static void HangingSides(PlanarMesh m)
    {
        var byLevel = new Dictionary<int, List<int>>();
        for (int i = 0; i < m.Cells.Count; i++)
            if (m.Cells[i].IsBand && m.Cells[i].Shape is not null)
                (byLevel.TryGetValue(m.Cells[i].LayerIndex, out var l) ? l : byLevel[m.Cells[i].LayerIndex] = []).Add(i);
        // covered length of each element side by edge bases
        var edgesOf = new Dictionary<int, List<(EmPoint, EmPoint)>>();
        foreach (var b in m.Bases)
            if (b.IsEdge && !b.IsWall && b.Direction != PlanarBasisDirection.Z)
                foreach (int c in new[] { b.CellA, b.CellB })
                    (edgesOf.TryGetValue(c, out var l) ? l : edgesOf[c] = []).Add((b.EdgeStart!.Value, b.EdgeEnd!.Value));
        int hanging = 0, partial = 0;
        foreach (var (lvl, cells) in byLevel)
        {
            var verts = cells.SelectMany(c => m.Cells[c].Shape!.Ring).ToList();
            // grid cell corners on this level
            foreach (var c in m.Cells)
                if (c.LayerIndex == lvl && !c.IsBand)
                    verts.AddRange([new EmPoint(c.XMin, c.YMin), new EmPoint(c.XMax, c.YMin), new EmPoint(c.XMax, c.YMax), new EmPoint(c.XMin, c.YMax)]);
            var bins = new Dictionary<(long, long), List<EmPoint>>();
            const double bin = 5e-6;
            foreach (var p in verts) (bins.TryGetValue(((long)Math.Floor(p.X / bin), (long)Math.Floor(p.Y / bin)), out var l) ? l : bins[((long)Math.Floor(p.X / bin), (long)Math.Floor(p.Y / bin))] = []).Add(p);
            foreach (int ci in cells)
            {
                var ring = m.Cells[ci].Shape!.Ring;
                for (int i = 0; i < ring.Count; i++)
                {
                    var a = ring[i]; var b = ring[(i + 1) % ring.Count];
                    double len = Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));
                    double tol = 1e-6 * len;
                    long x0 = (long)Math.Floor(Math.Min(a.X, b.X) / bin) - 1, x1 = (long)Math.Floor(Math.Max(a.X, b.X) / bin) + 1;
                    long y0 = (long)Math.Floor(Math.Min(a.Y, b.Y) / bin) - 1, y1 = (long)Math.Floor(Math.Max(a.Y, b.Y) / bin) + 1;
                    bool hang = false; EmPoint hp = default;
                    for (long x = x0; x <= x1 && !hang; x++)
                        for (long y = y0; y <= y1 && !hang; y++)
                            if (bins.TryGetValue((x, y), out var l))
                                foreach (var p in l)
                                {
                                    double da = Math.Sqrt((p.X - a.X) * (p.X - a.X) + (p.Y - a.Y) * (p.Y - a.Y));
                                    double db = Math.Sqrt((p.X - b.X) * (p.X - b.X) + (p.Y - b.Y) * (p.Y - b.Y));
                                    if (da > 1e-3 * len && db > 1e-3 * len && DistToSeg(p, a, b) < tol) { hang = true; hp = p; break; }
                                }
                    // coverage by bases
                    double cov = 0;
                    if (edgesOf.TryGetValue(ci, out var es))
                        foreach (var (e0, e1) in es)
                            if (DistToSeg(e0, a, b) < tol && DistToSeg(e1, a, b) < tol)
                                cov += Math.Sqrt((e1.X - e0.X) * (e1.X - e0.X) + (e1.Y - e0.Y) * (e1.Y - e0.Y));
                    bool part = cov > 1e-6 * len && Math.Abs(cov - len) > 1e-6 * len;
                    if (hang) { hanging++; if (hanging <= 15) Console.WriteLine($"  hanging vertex at ({hp.X * 1e6:F3}, {hp.Y * 1e6:F3}) µm on a side of cell {ci} ({Kind(m, ci)}, level {lvl}), side {len * 1e6:F2} µm, covered {cov / len:F3}"); }
                    if (part) { partial++; if (partial <= 15) Console.WriteLine($"  side of cell {ci} ({Kind(m, ci)}, level {lvl}) at {At(a, b)} covered {cov / len:F3} by bases"); }
                }
            }
        }
        Console.WriteLine($"  hanging vertices on {hanging} element sides; {partial} sides covered by bases over only part of their length");
    }
}
