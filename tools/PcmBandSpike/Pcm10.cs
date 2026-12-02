// PCM-10 — what the conforming-mesh series left open (brief-pcm-10-open-items.md). Release only; one solve at a time, on a
// COPY of examples/ (PCM9_EXAMPLES).
//
//   --pcm10 census     the strip halves of one example's band mesh (PCM10_ONLY, default the Klopfenstein taper): per grid cell
//                      that carries one, how many strips, on which faces, what else the cell carries
//   --pcm10 taper      one example at PCM10_FREQS (GHz), Band, with the strip-charge move restricted to PCM10_CLASS

using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Engine.Mom;
using RfCore;
using NumFlat;
using CircuitRF.Engine.Tests.Mom.Support;

internal static class Pcm10
{
    public static void Run(string which)
    {
        if (which == "census") Census();
        else if (which == "taper") Taper();
        else if (which == "censusall") CensusAll();
        else if (which == "ladder") Ladder();
        else if (which == "aimwall") AimWall();
        else if (which == "rim") Rim();
        else if (which == "vdipole") VDipole();
        else if (which == "vpatch") VPatch();
        else if (which == "mixedk") MixedK();
        else if (which == "mixedk0") MixedK0();
        else if (which == "mixedside") MixedSide();
        else if (which == "aimpatch") AimPatch();
        else Console.Error.WriteLine("--pcm10 census | taper");
    }

    /// <summary>R-pcm10-3 — the bordered accelerated operator against the dense band fill on the backside via at the end of a
    /// feed (PCM10_FEED µm, PCM10_MIN cells across): per block, the largest entry difference and the product's.</summary>
    private static void AimWall()
    {
        double feed = double.Parse(Environment.GetEnvironmentVariable("PCM10_FEED") ?? "600", CultureInfo.InvariantCulture);
        int minc = int.Parse(Environment.GetEnvironmentVariable("PCM10_MIN") ?? "2", CultureInfo.InvariantCulture);
        static EmPoint P(double x, double y) => new(x * 1e-6, y * 1e-6);
        static PlanarPolygon R(double x0, double y0, double x1, double y1) => new([P(x0, y0), P(x1, y0), P(x1, y1), P(x0, y1)]);
        var p = new PlanarProblem(
            [new PlanarConductorLayer("Metal1", (feed > 0 ? [R(-feed, -20, 1, 20), R(0, -50, 130, 50)] : [R(0, -50, 130, 50)]), 4.1e7, 3e-6, 100e-6)],
            GroundedSlab.GaAsStarter, 10e9, Vias: [new PlanarVia(PlanarVia.GroundTerminal, 0, [R(50, -30, 110, 30)], 4.1e7)]);
        double omega = 2 * Math.PI * 10e9;
        string cases = Environment.GetEnvironmentVariable("PCM10_CASES") ?? "wst";
        foreach (var (name, bc, walls) in new[] { ("band, walls", PlanarBoundaryCells.Band, true), ("band, solid via", PlanarBoundaryCells.Band, false),
                                                 ("staircase", PlanarBoundaryCells.Staircase, true) })
        {
            if (!cases.Contains(name[0] == 's' ? 't' : walls ? 'w' : 's')) continue;
            var ms = new PlanarMeshSettings(Auto: false, CellsPerWavelength: 20, MinCellsAcrossConductor: minc) { BoundaryCells = bc, ViaWalls = walls };
            var mesh = SurfaceMesher.Mesh(p, ms, PlanarEdgeReference.LocalConductorWidth).Mesh;
            int n = mesh.Bases.Count;
            var levels = PlanarLevels.From(p);
            var sw = Stopwatch.StartNew();
            var set = PlanarFrequencyKernel.Fit(p, 10e9).Set!;
            Console.WriteLine($"   fit {sw.Elapsed.TotalSeconds:F1} s"); sw.Restart();
            var st = PlanarFillSettings.Default;
            Complex[,] z;
            PlanarBorderedAimOperator op;
            bool band = bc == PlanarBoundaryCells.Band;
            if (band)
            {
                var dc = PlanarBandFill.BuildCores(mesh, st);
                var zm = PlanarSystem.BuildMultiLevel(dc, set.For(dc.GridCores), levels, omega).Matrix;
                z = new Complex[n, n]; for (int i = 0; i < n; i++) for (int j = 0; j < n; j++) z[i, j] = zm[i, j];
                Console.WriteLine($"   dense {sw.Elapsed.TotalSeconds:F1} s"); sw.Restart();
                var ac = PlanarBandFill.BuildCores(mesh, st, geometryOnlyGrid: true);
                op = PlanarBorderedAimOperator.Build(PlanarAimGeometry.Build(ac, 100e-6, new PlanarAimSettings { KeepNearExact = true }),
                                                     set.For(ac.GridCores), levels, omega);
            }
            else
            {
                var dc = PlanarFill.BuildCores(mesh, st);
                var zm = PlanarSystem.BuildMultiLevel(dc, set.For(dc), levels, omega).Matrix;
                z = new Complex[n, n]; for (int i = 0; i < n; i++) for (int j = 0; j < n; j++) z[i, j] = zm[i, j];
                var ac = PlanarFill.BuildGeometryOnlyCores(mesh, st);
                op = PlanarBorderedAimOperator.Build(PlanarAimGeometry.Build(ac, 100e-6, new PlanarAimSettings { KeepNearExact = true }),
                                                     set.For(ac), levels, omega);
            }
            int nh = op.Report.HorizontalCount;
            double zmax = 0; foreach (var v in z) zmax = Math.Max(zmax, v.Magnitude);
            // border entries, by family of the vertical
            double bWall = 0, bVia = 0, bZz = 0;
            for (int k = nh; k < n; k++)
            {
                bool w = mesh.Bases[k].IsWall;
                for (int j = 0; j < nh; j++) { double d = (op.ExactAt(k, j) - z[k, j]).Magnitude; if (w) bWall = Math.Max(bWall, d); else bVia = Math.Max(bVia, d); }
                for (int j = nh; j < n; j++) bZz = Math.Max(bZz, (op.ExactAt(k, j) - z[k, j]).Magnitude);
            }
            double near = 0;
            for (int i = 0; i < nh; i++) for (int j = 0; j < nh; j++) { var e = op.ExactAt(i, j); if (e != Complex.Zero) near = Math.Max(near, (e - z[i, j]).Magnitude); }
            // the product, x on the horizontal block and on the border
            var rng = new Random(1);
            double Prod(int lo, int hi)
            {
                var x = new Complex[n]; for (int j = lo; j < hi; j++) x[j] = new Complex(rng.NextDouble() - 0.5, rng.NextDouble() - 0.5);
                var y = op.Multiply(x); double d = 0, m = 0;
                for (int i = 0; i < n; i++) { Complex r = 0; for (int j = lo; j < hi; j++) r += z[i, j] * x[j]; d = Math.Max(d, (y[i] - r).Magnitude); m = Math.Max(m, r.Magnitude); }
                return d / m;
            }
            double ph = Prod(0, nh), pz = n > nh ? Prod(nh, n) : 0;
            // the solve: a gap 100 µm from the feed's open end
            var rhs = new NumFlat.Vec<Complex>(n);
            var xs = Enumerable.Range(0, nh).Where(b => mesh.Bases[b].Direction == PlanarBasisDirection.X)
                               .Select(b => (B: b, X: mesh.Cells[mesh.Bases[b].CellA].XMax)).ToList();
            double gapUm = double.Parse(Environment.GetEnvironmentVariable("PCM10_GAP") ?? (100 - feed).ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
            double gx = xs.Select(t => t.X).OrderBy(x => Math.Abs(x - gapUm * 1e-6)).First();
            foreach (var (b, x) in xs) if (x == gx) rhs[b] = 1.0;
            var zc = new NumFlat.Mat<Complex>(n, n); for (int i = 0; i < n; i++) for (int j = 0; j < n; j++) zc[i, j] = z[i, j];
            var iDense = zc.Lu().Solve(rhs);
            var iAim = op.Solve(rhs);
            double dI = 0, mI = 0; for (int i = 0; i < n; i++) { dI = Math.Max(dI, (iDense[i] - iAim[i]).Magnitude); mI = Math.Max(mI, iDense[i].Magnitude); }
            var res = op.Multiply(iAim) - rhs; double rr = 0; for (int i = 0; i < n; i++) rr = Math.Max(rr, res[i].Magnitude);
            var resD = new Complex[n]; { var zi = op.Multiply(iDense); for (int i = 0; i < n; i++) resD[i] = zi[i] - rhs[i]; }
            string solveLine = ($"   solve: |ΔI|/max|I| {dI / mI:E2}, {op.LastIterations} iterations, GMRES residual {op.LastResidual:E2}, " +
                              $"max|Z_aim·I_aim − b| {rr:E2}, max|Z_aim·I_dense − b| {resD.Max(c => c.Magnitude):E2}, max|I| {mI:E2}");
            Console.WriteLine($"{name}: N {n} (h {nh}, border {n - nh}, walls {mesh.Bases.Count(b => b.IsWall)}), near {op.Report.NearEntries / ((double)nh * nh):P0}; " +
                              $"entry diff / max|Z|: border wall×h {bWall / zmax:E2}, via×h {bVia / zmax:E2}, zz {bZz / zmax:E2}, near hh {near / zmax:E2}; " +
                              $"product: x on h {ph:E2}, x on border {pz:E2}  [{sw.Elapsed.TotalSeconds:F1} s]");
            Console.WriteLine(solveLine);
            Console.WriteLine($"     gap at x = {gx * 1e6:F2} µm on {rhs.Count(c => c != Complex.Zero)} bases; largest |I|:");
            foreach (int b in Enumerable.Range(0, n).OrderByDescending(b => iDense[b].Magnitude).Take(6))
            {
                var bb = mesh.Bases[b];
                string kind = bb.IsWall ? "wall" : bb.Direction == PlanarBasisDirection.Z ? "via" : bb.IsEdge ? "band edge" : bb.Direction.ToString();
                var ca = mesh.Cells[bb.CellA];
                Console.WriteLine($"     basis {b} {kind} cell A {bb.CellA} ({0.5e6 * (ca.XMin + ca.XMax):F1}, {0.5e6 * (ca.YMin + ca.YMax):F1}) B {bb.CellB}: I {iDense[b]:E3}");
            }
            foreach (int b in Enumerable.Range(0, n).OrderByDescending(b => (iDense[b] - iAim[b]).Magnitude).Take(6))
            {
                var bb = mesh.Bases[b];
                string kind = bb.IsWall ? "wall" : bb.Direction == PlanarBasisDirection.Z ? "via" : bb.IsEdge ? "band edge" : bb.Direction.ToString();
                var ca = mesh.Cells[bb.CellA];
                Console.WriteLine($"     basis {b} {kind} at ({0.5e6 * (ca.XMin + ca.XMax):F1}, {0.5e6 * (ca.YMin + ca.YMax):F1}) µm: |ΔI| {(iDense[b] - iAim[b]).Magnitude:E2}, |I| {iDense[b].Magnitude:E2}");
            }
        }
    }

    /// <summary>R-pcm10-4 — what walls on a stacked region's rim could save: N with the region joints solid (today) against N
    /// with every via-joined region's footprint REMOVED (both plates kept, unjoined) — an upper bound, since rim walls would
    /// add their outline and ring back. PMS fixture S and the MMIC Stage example, at the product's default mesh settings.</summary>
    private static void Rim()
    {
        var ms = CircuitRF.Design.Layout.Em.EmSetup.DefaultPlanarMesh;
        void One(string name, PlanarProblem p, IReadOnlyList<PlanarPort> ports, PlanarMeshSettings st)
        {
            PlanarMeshReport M(PlanarProblem q) => SurfaceMesher.Mesh(q, st, PlanarEdgeReference.LocalConductorWidth, ports: ports);
            var sw = Stopwatch.StartNew();
            var solid = M(p);
            var mesh = solid.Mesh;
            int zAll = mesh.Bases.Count(b => b.Direction == PlanarBasisDirection.Z);
            int zStack = mesh.Bases.Count(b => b.Direction == PlanarBasisDirection.Z && !b.IsWall && mesh.Cells[b.CellA].Stack >= 0);
            int stackCells = mesh.Cells.Count(c => c.Stack >= 0);
            // the via polygons that join a region: those the wall rule rejects (not to ground, wider than 4 × the via's length
            // is the rule; here simply the non-ground polygons over 100 µm, which on both fixtures are the region joints)
            static double Side(PlanarPolygon q) => Math.Max(q.Outer.Max(v => v.X) - q.Outer.Min(v => v.X), q.Outer.Max(v => v.Y) - q.Outer.Min(v => v.Y));
            var region = p.Vias!.SelectMany(v => v.ToGround ? [] : v.Polygons.Where(q => Side(q) >= 100e-6)).ToList();
            double perim = region.Sum(q => q.Outer.Select((v, i) => { var w = q.Outer[(i + 1) % q.Outer.Count]; return Math.Sqrt((w.X - v.X) * (w.X - v.X) + (w.Y - v.Y) * (w.Y - v.Y)); }).Sum());
            var noRegion = p with { Vias = p.Vias!.Select(v => v.ToGround ? v : v with { Polygons = v.Polygons.Where(q => Side(q) < 100e-6).ToList() }).Where(v => v.Polygons.Count > 0).ToList() };
            var nr = M(noRegion);
            Console.WriteLine($"| {name} | {st.BoundaryCells}{(st.LocalGrid ? ", local grid" : "")} | {solid.UnknownCount:N0} | {zAll:N0} ({zStack:N0} in {stackCells:N0} stacked-region cells) | " +
                              $"{region.Count} joint(s), perimeter {perim * 1e6:F0} µm | {nr.UnknownCount:N0} | {100.0 * (solid.UnknownCount - nr.UnknownCount) / solid.UnknownCount:F1} % | {sw.Elapsed.TotalSeconds:F1} |");
        }
        Console.WriteLine("| fixture | mesh | N (joints solid) | vertical bases | region joints | N joints removed | bound on the saving | s |");
        Console.WriteLine("|---|---|---|---|---|---|---|---|");
        var chip = SyntheticMmicChip.Build(SyntheticMmicChipSpec.S);
        foreach (var st in new[] { ms, new PlanarMeshSettings { LocalGrid = true } })
            One("PMS fixture S", chip.ToProblem(10e9), chip.Ports(), st);
        var (problem, ports, _, setup) = Meshed("Stage EM");
        One("MMIC Stage", problem, ports, setup.PlanarMesh);
    }

    /// <summary>R-pcm10-5 Part A — a short vertical dipole (a ground via under a small pad, its current uniform over the
    /// footprint and the slab) on a LOSSLESS grounded slab with PEC metal: the production vertical far field against the
    /// closed form, and the lossless balance ½Re(IᴴZI) (the fill) against ∫U dΩ (the new far field) + P_sw (closed form).</summary>
    private static void VDipole()
    {
        static EmPoint P(double x, double y) => new(x * 1e-6, y * 1e-6);
        static PlanarPolygon R(double x0, double y0, double x1, double y1) => new([P(x0, y0), P(x1, y0), P(x1, y1), P(x0, y1)]);
        double f = double.Parse(Environment.GetEnvironmentVariable("PCM10_F") ?? "5", CultureInfo.InvariantCulture) * 1e9;
        var cases = new[] { ("air 1.575 mm", 1.0, 1.575e-3), ("εr 2.2, 1.575 mm", 2.2, 1.575e-3), ("εr 10.2, 0.635 mm", 10.2, 0.635e-3), ("εr 4.4, 3.2 mm", 4.4, 3.2e-3) };
        double eta0 = FarFieldElementFactors.Eta0, omega = 2 * Math.PI * f, k0 = omega / EmConstants.C0;
        Complex J = Complex.ImaginaryOne;
        Complex c = -J * k0 * eta0 / (4 * Math.PI);
        foreach (var (name, er, h) in cases)
        {
            double pad = 1000, via = 200;
            var p = new PlanarProblem([new PlanarConductorLayer("M", [R(-pad / 2, -pad / 2, pad / 2, pad / 2)], 5.8e7, 1e-6, h)],
                                      new GroundedSlab(h, new EmMaterial(er)), f,
                                      Vias: [new PlanarVia(PlanarVia.GroundTerminal, 0, [R(-via / 2, -via / 2, via / 2, via / 2)], 5.8e7)]);
            var ms = new PlanarMeshSettings(Auto: false, CellsPerWavelength: 20, MinCellsAcrossConductor: 4) { BoundaryCells = PlanarBoundaryCells.Staircase };
            var mesh = SurfaceMesher.Mesh(p, ms, PlanarEdgeReference.LocalConductorWidth).Mesh;
            int n = mesh.Bases.Count;
            var vb = Enumerable.Range(0, n).Where(b => mesh.Bases[b].Direction == PlanarBasisDirection.Z).ToList();
            double aTot = vb.Sum(b => mesh.Cells[mesh.Bases[b].CellA].Area);
            var cur = new Complex[n];
            foreach (int b in vb) cur[b] = mesh.Cells[mesh.Bases[b].CellA].Area / aTot;
            var ff = FarFieldElementFactors.For(p, f);
            var levels = PlanarLevels.From(p);

            // the closed form: E_z of a unit θ̂ plane wave inside the slab, integrated over 0..h, times the footprint transform
            Complex Lat(double kx, double ky) => RooftopSpectrum.Pulse(kx, -via / 2 * 1e-6, via / 2 * 1e-6) * RooftopSpectrum.Pulse(ky, -via / 2 * 1e-6, via / 2 * 1e-6) / (via * via * 1e-12);
            Complex Oracle(double th, double ph)
            {
                double s = Math.Sin(th), kz0 = k0 * Math.Cos(th), kr = k0 * s;
                Complex kz1 = Complex.Sqrt(k0 * k0 * er - kr * kr);
                Complex den = er * kz0 * Complex.Cos(kz1 * h) + J * kz1 * Complex.Sin(kz1 * h);
                Complex intCos = kz1.Magnitude < 1e-12 ? h : Complex.Sin(kz1 * h) / kz1;
                Complex ez = -2 * s * Complex.FromPolarCoordinates(1, kz0 * h) * kz0 * intCos / den;
                return c * ez * Lat(kr * Math.Cos(ph), kr * Math.Sin(ph));
            }
            Complex Prod(double th, double ph)
            {
                double kr = k0 * Math.Sin(th), kx = kr * Math.Cos(ph), ky = kr * Math.Sin(ph);
                Complex sum = 0;
                foreach (int b in vb)
                {
                    var bs = mesh.Bases[b];
                    double zLo = bs.AttachesToGround ? levels.GroundZ : levels.Of(bs.LayerIndex);
                    double zHi = bs.AttachesToGround ? levels.Of(bs.LayerIndex) : levels.Of(bs.LayerIndex + 1);
                    sum += cur[b] * RooftopSpectrum.OfVertical(mesh, bs, kx, ky) * ff.Vertical(th, zLo, zHi);
                }
                return c * sum;
            }
            // pattern on a 1° θ grid at φ = 0 and 37°
            double peak = 0, worst = 0;
            var vals = new List<(Complex a, Complex b)>();
            for (int it = 0; it <= 90; it++) foreach (double phd in new[] { 0.0, 37.0 })
            {
                double th = it * Math.PI / 180, ph = phd * Math.PI / 180;
                var (a, b) = (Prod(th, ph), Oracle(th, ph));
                vals.Add((a, b)); peak = Math.Max(peak, b.Magnitude);
            }
            foreach (var (a, b) in vals) worst = Math.Max(worst, (a - b).Magnitude);
            Complex g90 = Prod(Math.PI / 2, 0), g899 = Prod(89.99 * Math.PI / 180, 0);

            // ∫U dΩ: Gauss in θ over [0, π/2], periodic rule in φ
            double Prad(Func<double, double, Complex> F, int nt = 64, int nphi = 16)
            {
                var (x, w) = GaussLeg(nt);
                double sum = 0;
                for (int i = 0; i < nt; i++)
                {
                    double th = Math.PI / 4 * (x[i] + 1);
                    double inner = 0;
                    for (int j = 0; j < nphi; j++) { var v = F(th, 2 * Math.PI * j / nphi); inner += v.Magnitude * v.Magnitude; }
                    sum += w[i] * Math.Sin(th) * inner * 2 * Math.PI / nphi;
                }
                return sum * Math.PI / 4 / (2 * eta0);
            }
            double pRad = Prad(Prod), pRadO = Prad(Oracle);

            // P_sw closed form: the TM pole of εr k_z0 cos(k_z1h) + j k_z1 sin(k_z1h), real in (k0, k0√εr)
            double pSw = 0, beta = double.NaN;
            if (er > 1)
            {
                double Dreal(double kr) { double a = Math.Sqrt(kr * kr - k0 * k0), k1 = Math.Sqrt(k0 * k0 * er - kr * kr); return -a * Math.Cos(k1 * h) + k1 / er * Math.Sin(k1 * h); }
                // TM0 is the root nearest k0 from above... scan for sign changes
                double lo = k0 * (1 + 1e-12), hi = k0 * Math.Sqrt(er) * (1 - 1e-12);
                int ns = 4000; double prev = Dreal(lo), plo = lo;
                var roots = new List<double>();
                for (int i = 1; i <= ns; i++)
                {
                    double kk = lo + (hi - lo) * i / ns, v = Dreal(kk);
                    if (Math.Sign(v) != Math.Sign(prev)) { double a = plo, b = kk; for (int it = 0; it < 200; it++) { double m = 0.5 * (a + b); if (Math.Sign(Dreal(m)) == Math.Sign(Dreal(a))) a = m; else b = m; } roots.Add(0.5 * (a + b)); }
                    prev = v; plo = kk;
                }
                foreach (double kp in roots)
                {
                    beta = kp;
                    // I_v(0|0) = N/D, N = cos + j(Z0/Z1) sin, D = Z0 cos + j Z1 sin; Z = kz/(ωε)
                    Complex Iv00(Complex kr)
                    {
                        Complex kz0 = -J * Complex.Sqrt(kr * kr - k0 * k0), kz1 = Complex.Sqrt(k0 * k0 * er - kr * kr);
                        Complex z0 = kz0 / (omega * EmConstants.Eps0), z1 = kz1 / (omega * EmConstants.Eps0 * er);
                        Complex cs = Complex.Cos(kz1 * h), sn = Complex.Sin(kz1 * h);
                        return (cs + J * (z0 / z1) * sn) / (z0 * cs + J * z1 * sn);
                    }
                    double rad = 1e-4 * k0;
                    Complex res = 0; int m = 64;
                    for (int j = 0; j < m; j++) { Complex e = Complex.FromPolarCoordinates(1, 2 * Math.PI * j / m); res += rad * e * Iv00(kp + rad * e); }
                    res /= m;
                    double kz1p = Math.Sqrt(k0 * k0 * er - kp * kp);
                    double sumIm = 0; int nphi = 360;
                    for (int j = 0; j < nphi; j++)
                    {
                        double ph = 2 * Math.PI * j / nphi;
                        Complex sv = kp * Lat(kp * Math.Cos(ph), kp * Math.Sin(ph)) * Math.Sin(kz1p * h) / (kz1p * omega * EmConstants.Eps0 * er);
                        sumIm += (Complex.Conjugate(sv) * res * sv).Imaginary;
                    }
                    pSw += kp * sumIm / (4.0 * nphi);
                }
            }

            // the fill
            var set = PlanarFrequencyKernel.Fit(p, f).Set!;
            var dc = PlanarFill.BuildCores(mesh, PlanarFillSettings.Default with { DirectVerticalKernel = Environment.GetEnvironmentVariable("PCM10_DIRECT") == "1" });
            var zm = PlanarSystem.BuildMultiLevel(dc, set.For(dc), levels, omega).Matrix;
            Complex pin = 0;
            foreach (int a in vb) foreach (int b in vb) pin += Complex.Conjugate(cur[a]) * zm[a, b] * cur[b];
            double pAcc = 0.5 * pin.Real;
            Console.WriteLine($"{name} @ {f / 1e9:G3} GHz: N {n}, {vb.Count} vertical bases; pattern |Δ|/peak {worst / peak:E2}; at 90° {g90.Magnitude / peak:E2}, 89.99° {g899.Magnitude / peak:E2}");
            Console.WriteLine($"   P_rad (production) {pRad:E6} W, closed form {pRadO:E6} W (rel {(pRad - pRadO) / pRadO:E2}); P_sw {pSw:E6} W (β/k0 {beta / k0:F6}); accepted ½Re(IᴴZI) {pAcc:E6} W");
            Console.WriteLine($"   balance (accepted − rad − sw)/accepted = {(pAcc - pRad - pSw) / pAcc:E3};  sw/acc {pSw / pAcc:F4}");
            if (er > 1)
            {
                var cv = new NumFlat.Vec<Complex>(n); for (int i = 0; i < n; i++) cv[i] = cur[i];
                var swp = PlanarSurfaceWaveLaunch.Compute(p, mesh, cv, f);
                var pat = PlanarFarField.Compute(p, mesh, cv, 1, f, PlanarFarFieldGrid.Hemisphere(1, 2));
                Console.WriteLine($"   production P_sw {swp.TotalW:E6} W (rel to closed form {(swp.TotalW - pSw) / pSw:E2}); production ∫U {pat.RadiatedPowerW:E6} (rel {(pat.RadiatedPowerW - pRadO) / pRadO:E2})");
            }
        }
    }

    /// <summary>R-pcm10-5 Part B — a probe-fed patch's lossless power balance against an edge-fed one's, on one lossless
    /// slab with PEC metal: the same patch, driven at its radiating edge or through a ground via under it.</summary>
    private static void VPatch()
    {
        static EmPoint P(double x, double y) => new(x * 1e-3, y * 1e-3);
        static PlanarPolygon R(double x0, double y0, double x1, double y1) => new([P(x0, y0), P(x1, y0), P(x1, y1), P(x0, y1)]);
        double er = double.Parse(Environment.GetEnvironmentVariable("PCM10_ER") ?? "2.2", CultureInfo.InvariantCulture);
        double h = double.Parse(Environment.GetEnvironmentVariable("PCM10_H") ?? "1.575", CultureInfo.InvariantCulture);
        double f = double.Parse(Environment.GetEnvironmentVariable("PCM10_F") ?? "5", CultureInfo.InvariantCulture) * 1e9;
        double cpl = double.Parse(Environment.GetEnvironmentVariable("PCM10_CPL") ?? "10", CultureInfo.InvariantCulture);
        double L = 300.0 / (2 * f / 1e9 * Math.Sqrt(er)) * 0.97, W = 1.2 * L;   // mm
        var slab = new GroundedSlab(h * 1e-3, new EmMaterial(er, 0));
        var layer = new PlanarConductorLayer("M", [R(0, 0, L, W)], 5.8e7, 1e-6, h * 1e-3);
        double probeX = L * 0.3, via = 0.6;
        bool wall = Environment.GetEnvironmentVariable("PCM10_WALL") == "1";
        bool squarePin = Environment.GetEnvironmentVariable("PCM10_WALL") == "square";   // the same pin, solid, on the staircase
        // the port's own via stays solid (a port is resolved over grid positions); WALL adds an octagonal shorting pin at
        // the patch's centre line, which Band meshes as a wall
        PlanarPolygon probe = R(probeX - via / 2, W / 2 - via / 2, probeX + via / 2, W / 2 + via / 2);
        PlanarVia[] vias = wall
            ? [new PlanarVia(PlanarVia.GroundTerminal, 0, [probe], 5.8e7),
               new PlanarVia(PlanarVia.GroundTerminal, 0, [new PlanarPolygon(Enumerable.Range(0, 8).Select(i =>
                   P(L / 2 + via / 2 * Math.Cos(i * Math.PI / 4 + Math.PI / 8), W / 2 + via / 2 * Math.Sin(i * Math.PI / 4 + Math.PI / 8))).ToList())], 5.8e7)]
            : squarePin
            ? [new PlanarVia(PlanarVia.GroundTerminal, 0, [probe], 5.8e7),
               new PlanarVia(PlanarVia.GroundTerminal, 0, [R(L / 2 - via / 2, W / 2 - via / 2, L / 2 + via / 2, W / 2 + via / 2)], 5.8e7)]
            : [new PlanarVia(PlanarVia.GroundTerminal, 0, [probe], 5.8e7)];
        foreach (var (name, prob, port) in new (string, PlanarProblem, PlanarPort)[]
        {
            ("edge-fed", new PlanarProblem([layer], slab, f), new PlanarPort(1, P(0, W / 2), PlanarPortSide.MinX, 50.0)),
            ("probe-fed", new PlanarProblem([layer], slab, f, Vias: vias),
                          new PlanarPort(1, P(probeX, W / 2), PlanarPortSide.MinX, 50.0, Kind: PlanarPortKind.Internal)),
        })
        {
            var sw = Stopwatch.StartNew();
            var ms = new PlanarMeshSettings(Auto: false, CellsPerWavelength: (int)cpl, MinCellsAcrossConductor: 4,
                                            BoundaryCells: wall ? PlanarBoundaryCells.Band : PlanarBoundaryCells.Staircase);
            var mesh = SurfaceMesher.Mesh(prob, ms, PlanarEdgeReference.LocalConductorWidth, ports: [port]).Mesh;
            var res = PlanarPorts.Resolve(mesh, port);
            var ctx = new PlanarSolveContext(mesh, [res], levels: PlanarLevels.From(prob));
            var sol = ctx.SolveAt(PlanarFrequencyKernel.Fit(prob, f), f);
            var pat = PlanarFarField.Compute(prob, mesh, sol.Currents[0], 1, f, PlanarFarFieldGrid.Hemisphere(1, 2));
            var bud = PlanarPowerBudget.For(prob, mesh, sol.Currents[0], pat, sol.Y[0, 0]);
            int nz = mesh.Bases.Count(b => b.Direction == PlanarBasisDirection.Z);
            if (wall) Console.WriteLine($"   walls {PlanarBandMesh.HasWalls(mesh)}, wall bases {mesh.Bases.Count(b => b.IsWall)}");
            Console.WriteLine($"{name}: L {L:F2} × W {W:F2} mm, εr {er}, h {h} mm, {f / 1e9:G3} GHz; N {mesh.Bases.Count} ({nz} vertical); {sw.Elapsed.TotalSeconds:F1} s");
            Console.WriteLine($"   accepted {bud.AcceptedW:E5} rad {bud.RadiatedW:E5} sw {bud.SurfaceWaveW:E5} → residual {bud.DielectricAndGroundW / bud.AcceptedW:E3}, sw share {bud.SurfaceWaveW / bud.AcceptedW:F4}, Zin {1 / sol.Y[0, 0]}");
            var met = PlanarMetrics.Evaluate(new PlanarMetricContext(prob, mesh, sol.Currents[0], pat, sol.Y[0, 0], 50.0));
            var d = met[PlanarMetric.DirectivityDbi];
            Console.WriteLine($"   directivity {(d.Ok ? d.Values[0].ToString("F3") : d.Verdict.Reason)} dBi");
            if (nz > 0 && wall)
            {
                var set = PlanarFrequencyKernel.Fit(prob, f).Set!;
                var bc = PlanarBandFill.BuildCores(mesh, PlanarFillSettings.Default with { UseRadialTable = Environment.GetEnvironmentVariable("PCM10_NOTABLE") != "1" });
                var zl = PlanarBandFill.FillMultiLevelLower(bc, set.For(bc.GridCores), PlanarLevels.From(prob), 2 * Math.PI * f);
                int n = mesh.Bases.Count;
                foreach (var (part, keep) in new (string, Func<int, bool>)[] {
                    ("in-plane only", b => mesh.Bases[b].Direction != PlanarBasisDirection.Z),
                    ("solid via only", b => mesh.Bases[b].Direction == PlanarBasisDirection.Z && !mesh.Bases[b].IsWall),
                    ("wall only", b => mesh.Bases[b].IsWall),
                    ("in-plane + wall", b => mesh.Bases[b].Direction != PlanarBasisDirection.Z || mesh.Bases[b].IsWall),
                    ("all", b => true) })
                {
                    var cv = new NumFlat.Vec<Complex>(n); for (int i = 0; i < n; i++) cv[i] = keep(i) ? sol.Currents[0][i] : 0;
                    Complex q = 0; for (int i = 0; i < n; i++) for (int j = 0; j < n; j++) q += Complex.Conjugate(cv[i]) * zl[i, j] * cv[j];
                    var pt = PlanarFarField.Compute(prob, mesh, cv, 1, f, PlanarFarFieldGrid.Hemisphere(1, 2));
                    var swp = PlanarSurfaceWaveLaunch.Compute(prob, mesh, cv, f);
                    double acc = 0.5 * q.Real;
                    Console.WriteLine($"   {part}: ½Re(IᴴZI) {acc:E5}  rad {pt.RadiatedPowerW:E5}  sw {swp.TotalW:E5}  residual {(acc - pt.RadiatedPowerW - swp.TotalW) / acc:E3}  (W {acc - pt.RadiatedPowerW - swp.TotalW:E3})");
                }
            }
            if (nz > 0 && wall && Environment.GetEnvironmentVariable("PCM10_PAIRS") is not null)
            {
                // R-pcm10-5 open item: the wall × horizontal cross power, fill against spectrum, by the horizontal bases'
                // distance from the pin. Lossless, so ½Re(cᴴZc) = P_rad + P_sw for ANY c, pair by pair.
                var set = PlanarFrequencyKernel.Fit(prob, f).Set!;
                var bc = PlanarBandFill.BuildCores(mesh, PlanarFillSettings.Default);
                var zl = PlanarBandFill.FillMultiLevelLower(bc, set.For(bc.GridCores), PlanarLevels.From(prob), 2 * Math.PI * f);
                int n = mesh.Bases.Count;
                var I = sol.Currents[0];
                (double X, double Y) Loc(int b)
                {
                    var bs = mesh.Bases[b];
                    if (bs.EdgeStart is { } a && bs.EdgeEnd is { } e) return (0.5 * (a.X + e.X), 0.5 * (a.Y + e.Y));
                    var c = mesh.Cells[bs.CellA]; return (c.CentroidX, c.CentroidY);
                }
                double Acc(Func<int, bool> keep)
                {
                    Complex q = 0;
                    for (int i = 0; i < n; i++) { if (!keep(i)) continue; for (int j = 0; j < n; j++) if (keep(j)) q += Complex.Conjugate(I[i]) * zl[i, j] * I[j]; }
                    return 0.5 * q.Real;
                }
                double Spec(Func<int, bool> keep)
                {
                    var cv = new NumFlat.Vec<Complex>(n); for (int i = 0; i < n; i++) cv[i] = keep(i) ? I[i] : 0;
                    return PlanarFarField.Compute(prob, mesh, cv, 1, f, PlanarFarFieldGrid.Hemisphere(1, 2)).RadiatedPowerW
                         + PlanarSurfaceWaveLaunch.Compute(prob, mesh, cv, f).TotalW;
                }
                double cx = L / 2 * 1e-3, cy = W / 2 * 1e-3;
                if (Environment.GetEnvironmentVariable("PCM10_PAIRS") == "one")
                {
                    // single pairs, unit currents: Re Z_vh (fill) against P(e_v + e_h) − P(e_v) − P(e_h) (spectrum)
                    double P1(params (int B, Complex C)[] cs)
                    {
                        var cv = new NumFlat.Vec<Complex>(n); foreach (var (b, c) in cs) cv[b] = c;
                        return PlanarFarField.Compute(prob, mesh, cv, 1, f, PlanarFarFieldGrid.Hemisphere(1, 2)).RadiatedPowerW
                             + PlanarSurfaceWaveLaunch.Compute(prob, mesh, cv, f).TotalW;
                    }
                    int wv = Enumerable.Range(0, n).First(b => mesh.Bases[b].IsWall);
                    int sv = Enumerable.Range(0, n).First(b => mesh.Bases[b].Direction == PlanarBasisDirection.Z && !mesh.Bases[b].IsWall);
                    var hs = Enumerable.Range(0, n).Where(b => mesh.Bases[b].Direction != PlanarBasisDirection.Z)
                                       .Select(b => (B: b, R: Math.Sqrt(Math.Pow(Loc(b).X - cx, 2) + Math.Pow(Loc(b).Y - cy, 2))))
                                       .OrderBy(t => t.R).ToList();
                    var pick = new[] { 0, 3, 10, 30, 60, 100, 150, 200, 250, hs.Count - 1 }.Select(k => hs[Math.Min(k, hs.Count - 1)]).ToList();
                    foreach (var (vert, vname) in new[] { (wv, "wall"), (sv, "solid probe via") })
                    {
                        double pv = P1((vert, 1));
                        Console.WriteLine($"   {vname} {vert}: Re Z_vv fill {zl[vert, vert].Real:E4} spectrum {pv:E4}");
                        // the wall entry's two terms apart, by reflection (ViaBand is internal)
                        var fillT = typeof(PlanarBandFill);
                        var bf = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Instance;
                        var lv = PlanarLevels.From(prob);
                        var pr = fillT.GetMethod("Pairings", bf, [typeof(PlanarBandCores), typeof(PlanarKernelSet), typeof(PlanarLevels)])!.Invoke(null, [bc, set, lv])!;
                        var vbT = fillT.GetNestedType("ViaBand", bf)!;
                        var vbI = vbT.GetConstructors(bf)[0].Invoke([bc, set, lv, pr, 2 * Math.PI * f]);
                        var parts = vbT.GetMethod("WallEntryParts", bf)!;
                        foreach (var (hb, r) in pick)
                        {
                            double ph = P1((hb, 1)), pvh = P1((vert, 1), (hb, 1));
                            double sp = pvh - pv - ph, fl = zl[vert, hb].Real;
                            string split = "";
                            if (mesh.Bases[vert].IsWall)
                            {
                                var t = ((Complex, Complex))parts.Invoke(vbI, [vert, hb])!;
                                split = $"  vertical {t.Item1.Real,11:E3} sca {t.Item2.Real,11:E3}  foot vec {(fl - t.Item1.Real - t.Item2.Real),11:E3}";
                                if (r < 3e-3)
                                {
                                    // the vertical (mixed) term by brute force: the exact z-averaged derivative, a finely graded
                                    // segment rule and a Duffy fan over each half from every outer point
                                    var dgx = (System.Collections.IDictionary)vbT.GetField("_dGExact", bf)!.GetValue(vbI)!;
                                    Func<double, Complex>? dG = null;
                                    var spanIdx = (System.Collections.IDictionary)vbT.GetField("_spanIndex", bf)!.GetValue(vbI)!;
                                    var wsp = vbT.GetMethod("SpanOfBasis", bf)!.Invoke(vbI, [mesh.Bases[vert]]);
                                    int wsi = (int)spanIdx[wsp!]!;
                                    var dgt = (System.Collections.IDictionary)vbT.GetField("_dG", bf)!.GetValue(vbI)!;
                                    dG = (Func<double, Complex>)dgx[(wsi, mesh.Bases[hb].LayerIndex)]!;
                                    var dGt = (Func<double, Complex>)dgt[(wsi, mesh.Bases[hb].LayerIndex)]!;
                                    if (hb == pick[0].B)
                                    {
                                        Console.WriteLine($"         spans {spanIdx.Count}, wall span {wsi}");
                                        foreach (double rr in new[] { 1e-5, 1e-4, 3e-4, 1e-3, 3e-3 }) Console.WriteLine($"         dG({rr:E0}) exact {dG(rr)}  table {dGt(rr)}");
                                    }
                                    var wb = mesh.Bases[vert];
                                    var s0 = wb.EdgeStart!.Value; var s1 = wb.EdgeEnd!.Value;
                                    double e = Math.Sqrt((s1.X - s0.X) * (s1.X - s0.X) + (s1.Y - s0.Y) * (s1.Y - s0.Y));
                                    var (ha, hb2) = PlanarBasisFunctions.HalfSupports(mesh, mesh.Bases[hb]);
                                    Complex bfSum = 0;
                                    foreach (var (sv0, wsv) in GradedSeg(e, 12, 16))
                                    {
                                        double ox = s0.X + sv0 / e * (s1.X - s0.X), oy = s0.Y + sv0 / e * (s1.Y - s0.Y);
                                        foreach (var half in new[] { ha, hb2 })
                                            foreach (var (px, py, pw) in Fan(half.Ring, ox, oy, 24))
                                            {
                                                double dx = ox - px, dy = oy - py, rho = Math.Sqrt(dx * dx + dy * dy);
                                                if (rho < 1e-15) continue;
                                                var (fx, fy) = half.Current.At(px, py);
                                                bfSum += wsv * pw * dG!(rho) * ((dx * fx + dy * fy) / rho);
                                            }
                                    }
                                    double ell = lv.Of(wb.LayerIndex) - lv.GroundZ;
                                    Complex bfVec = Complex.ImaginaryOne * Complex.ImaginaryOne * 2 * Math.PI * f * EmConstants.Mu0 * ell * bfSum / e;
                                    split += $"\n         vertical by brute force {bfVec.Real,11:E4} (fill {t.Item1.Real:E4}, Δ {(t.Item1.Real - bfVec.Real):E3}); fill − spectrum {fl - sp:E3}";
                                }
                            }
                            Console.WriteLine($"     h {hb,4} ({(mesh.Bases[hb].IsEdge ? "band" : "grid")}, {r * 1e3,6:F2} mm): Re Z fill {fl,12:E4}  spectrum {sp,12:E4}  ratio {fl / sp,8:F4}{split}");
                        }
                    }
                    // wall × wall: every wall against the first, and the first against itself
                    var ws = Enumerable.Range(0, n).Where(b => mesh.Bases[b].IsWall).ToArray();
                    double p0 = P1((ws[0], 1));
                    foreach (int wk in ws)
                    {
                        double sp = wk == ws[0] ? p0 : P1((ws[0], 1), (wk, 1)) - p0 - P1((wk, 1));
                        // a cross pair's P(a + b) − P(a) − P(b) is Re Z_ab; a self pair's P(e) is ½Re Z_ee
                        double fl = wk == ws[0] ? 0.5 * zl[wk, wk].Real : zl[Math.Max(wk, ws[0]), Math.Min(wk, ws[0])].Real;
                        Console.WriteLine($"     wall {ws[0]} × wall {wk}: fill {fl,12:E4}  spectrum {sp,12:E4}  ratio {fl / sp,8:F4}");
                    }
                    return;
                }
                Func<int, bool> isWall = b => mesh.Bases[b].IsWall;
                double aw = Acc(isWall), sw0 = Spec(isWall);
                double[] edges = [0, 0.5e-3, 1.5e-3, 4e-3, 1];
                for (int g = 0; g + 1 < edges.Length; g++)
                {
                    double lo = edges[g], hi = edges[g + 1];
                    Func<int, bool> grp = b =>
                    {
                        if (mesh.Bases[b].Direction == PlanarBasisDirection.Z) return false;
                        var (x, y) = Loc(b); double r = Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
                        return r >= lo && r < hi;
                    };
                    int cnt = Enumerable.Range(0, n).Count(grp);
                    double ag = Acc(grp), sg = Spec(grp);
                    Func<int, bool> both = b => isWall(b) || grp(b);
                    double crossFill = Acc(both) - aw - ag, crossSpec = Spec(both) - sw0 - sg;
                    Console.WriteLine($"   wall × horizontal at {lo * 1e3:F1}–{hi * 1e3:F1} mm ({cnt} bases): cross fill {crossFill:E4}  spectrum {crossSpec:E4}  miss {crossFill - crossSpec:E3} W");
                }
            }
            if (nz > 0 && !wall)
            {
                // the identity ½Re(IᴴZI) = P_rad + P_sw holds for ANY current on a lossless medium: split the solution
                var set = PlanarFrequencyKernel.Fit(prob, f).Set!;
                int zn = int.Parse(Environment.GetEnvironmentVariable("PCM10_ZN") ?? "2");
                var dc = PlanarFill.BuildCores(mesh, PlanarFillSettings.Default with { ViaZNodes = zn });
                var zm = PlanarSystem.BuildMultiLevel(dc, set.For(dc), PlanarLevels.From(prob), 2 * Math.PI * f).Matrix;
                int n = mesh.Bases.Count;
                Console.WriteLine($"   ViaZNodes {zn}");
                foreach (var (part, keep) in new (string, Func<int, bool>)[] { ("horizontal only", b => mesh.Bases[b].Direction != PlanarBasisDirection.Z),
                                                                               ("vertical only", b => mesh.Bases[b].Direction == PlanarBasisDirection.Z), ("both", b => true) })
                {
                    var cv = new NumFlat.Vec<Complex>(n); for (int i = 0; i < n; i++) cv[i] = keep(i) ? sol.Currents[0][i] : 0;
                    Complex q = 0; for (int i = 0; i < n; i++) for (int j = 0; j < n; j++) q += Complex.Conjugate(cv[i]) * zm[i, j] * cv[j];
                    var pt = PlanarFarField.Compute(prob, mesh, cv, 1, f, PlanarFarFieldGrid.Hemisphere(1, 2));
                    var swp = PlanarSurfaceWaveLaunch.Compute(prob, mesh, cv, f);
                    double acc = 0.5 * q.Real;
                    Console.WriteLine($"   {part}: ½Re(IᴴZI) {acc:E5}  rad {pt.RadiatedPowerW:E5}  sw {swp.TotalW:E5}  residual {(acc - pt.RadiatedPowerW - swp.TotalW) / acc:E3}  (W {acc - pt.RadiatedPowerW - swp.TotalW:E3})");
                }
            }
        }
    }

    /// <summary>The fill's DCIM mixed kernel (G′ at a via height against a level) against direct Sommerfeld integration of
    /// the same spectral function, on a lossy slab.</summary>
    private static void MixedK()
    {
        double f = 5e9, h = 1.575e-3, er = double.Parse(Environment.GetEnvironmentVariable("PCM10_ER") ?? "2.2", CultureInfo.InvariantCulture);
        static EmPoint P(double x, double y) => new(x * 1e-3, y * 1e-3);
        var layer = new PlanarConductorLayer("M", [new PlanarPolygon([P(0, 0), P(10, 0), P(10, 10), P(0, 10)])], 5.8e7, 1e-6, h);
        var prob = new PlanarProblem([layer], new GroundedSlab(h, new EmMaterial(er, 0.01)), f,
                                     Vias: [new PlanarVia(PlanarVia.GroundTerminal, 0, [new PlanarPolygon([P(4, 4), P(5, 4), P(5, 5), P(4, 5)])], 5.8e7)]);
        var set = PlanarFrequencyKernel.Fit(prob, f).Set!;
        var g = new LayeredSpectralGreens(prob.EffectiveStack, f);
        double zh = PlanarLevels.From(prob).Of(0);
        foreach (double zv in new[] { 0.25 * h, 0.5 * h, 0.9 * h })
        {
            var m = set.Model(GreensKernel.MixedVectorPotential, zv, zh);
            foreach (double rho in new[] { 0.2e-3, 1e-3, 3e-3, 10e-3 })
            {
                double d = rho * 1e-4;
                Complex sp = SommerfeldIntegral.EvaluateInterior(g, GreensKernel.MixedVectorPotential, rho + d, zv, zh).Value;
                Complex sm = SommerfeldIntegral.EvaluateInterior(g, GreensKernel.MixedVectorPotential, rho - d, zv, zh).Value;
                Complex ds = (sp - sm) / (2 * d);
                Complex df = m.DerivativeAtHeights(rho);
                var full = SommerfeldIntegral.EvaluateInterior(g, GreensKernel.MixedVectorPotential, rho, zv, zh);
                var tight = SommerfeldIntegral.EvaluateInterior(g, GreensKernel.MixedVectorPotential, rho, zv, zh, new SommerfeldSettings(RelativeTolerance: 1e-13, MaxTailPanels: 4000));
                Console.WriteLine($"z′/h {zv / h:F2} ρ {rho * 1e3,5:F1} mm: G DCIM {m.EvaluateAtHeights(rho),36} Sommerfeld {full.Value,36} (tail {full.TailConverged}, tight Δ {(tight.Value - full.Value).Magnitude / full.Value.Magnitude:E1});  G′ ratio {(df / ds).Real:F4}");
                var swapped = SommerfeldIntegral.EvaluateInterior(g, GreensKernel.MixedVectorPotential, rho, zh, zv);
                Console.WriteLine($"      Sommerfeld with the heights swapped (observer on the level) {swapped.Value,36}; DCIM/swapped {(m.EvaluateAtHeights(rho) / swapped.Value).Real:F6}");
            }
        }
    }

    /// <summary>The fill's mixed derivative at SMALL ρ on a lossless slab: per z node of the fill's rule, the DCIM model's
    /// radial derivative against the Sommerfeld one, with the model's log-asymptote parameters.</summary>
    private static void MixedK0()
    {
        double f = double.Parse(Environment.GetEnvironmentVariable("PCM10_F") ?? "5e9", CultureInfo.InvariantCulture);
        double h = double.Parse(Environment.GetEnvironmentVariable("PCM10_H") ?? "1.575e-3", CultureInfo.InvariantCulture);
        double er = double.Parse(Environment.GetEnvironmentVariable("PCM10_ER") ?? "4.4", CultureInfo.InvariantCulture);
        bool quiet = Environment.GetEnvironmentVariable("PCM10_IMAGES") is null;
        static EmPoint P(double x, double y) => new(x * 1e-3, y * 1e-3);
        var layer = new PlanarConductorLayer("M", [new PlanarPolygon([P(0, 0), P(10, 0), P(10, 10), P(0, 10)])], 5.8e7, 1e-6, h);
        // PCM10_TWO=<gap>: a second level <gap> metres above the slab, an interior via between them, the horizontal level the
        // via's LOWER one (the mixed-form asymptote)
        double gap = double.Parse(Environment.GetEnvironmentVariable("PCM10_TWO") ?? "0", CultureInfo.InvariantCulture);
        var prob = gap > 0
            ? new PlanarProblem([layer, new PlanarConductorLayer("U", [new PlanarPolygon([P(0, 0), P(10, 0), P(10, 10), P(0, 10)])], 5.8e7, 1e-6, h + gap)],
                                new GroundedSlab(h, new EmMaterial(er, 1e-3)), f,
                                Vias: [new PlanarVia(0, 1, [new PlanarPolygon([P(4, 4), P(5, 4), P(5, 5), P(4, 5)])], 5.8e7)])
            : new PlanarProblem([layer], new GroundedSlab(h, new EmMaterial(er, 1e-3)), f,
                                Vias: [new PlanarVia(PlanarVia.GroundTerminal, 0, [new PlanarPolygon([P(4, 4), P(5, 4), P(5, 5), P(4, 5)])], 5.8e7)]);
        var set = PlanarFrequencyKernel.Fit(prob, f).Set!;
        var g = new LayeredSpectralGreens(prob.EffectiveStack, f);
        var lvls = PlanarLevels.From(prob);
        double zh = lvls.Of(0);
        double spLo = gap > 0 ? lvls.Of(0) : lvls.GroundZ, spHi = gap > 0 ? lvls.Of(1) : lvls.Of(0);
        double[] gz = [0.5 - 0.5 / Math.Sqrt(3), 0.5 + 0.5 / Math.Sqrt(3)];
        foreach (double zf in gz)
        {
            double zv = spLo + zf * (spHi - spLo);
            var m = set.Model(GreensKernel.MixedVectorPotential, zv, zh);
            Console.WriteLine($"z frac {zf:F3}, d {Math.Abs(zh - zv):E2}: log coefficient {m.MixedLogCoefficient}, near depth {m.MixedLogNearDepth:E3}, far depth {m.MixedLogFarDepth:E3}");
            if (!quiet) foreach (var im in m.Images) Console.WriteLine($"      image depth {im.Depth,40}  amplitude {im.Amplitude}");
            if (!quiet) foreach (var pw in m.SurfaceWaves) Console.WriteLine($"      pole kρ {pw.KRho,40}  residue {pw.Residue}");
            double dz = Math.Abs(zh - zv);
            Complex Asym(double r)
            {
                if (m.MixedLogCoefficient == Complex.Zero) return 0;
                double pp = m.MixedLogNearDepth, qq = m.MixedLogFarDepth, rp = Math.Sqrt(pp * pp + r * r), rq = Math.Sqrt(qq * qq + r * r);
                return m.MixedLogCoefficient / (4 * Math.PI * Complex.ImaginaryOne) * (r / (rq * (qq + rq)) - r / (rp * (pp + rp)));
            }
            Complex Rest(double r) => m.DerivativeAtHeights(r) - Asym(r);
            double kap = double.Parse(Environment.GetEnvironmentVariable("PCM10_KAPPA") ?? "0.9", CultureInfo.InvariantCulture);
            double r0 = kap * dz, eps = 1e-3;
            Complex v0 = Rest(r0);
            Complex s0 = (Rest(r0 * (1 + eps)) - Rest(r0 * (1 - eps))) / (2 * r0 * eps);
            // a·g(ρ) + b·ρ, g = ρ/(R(R + d)) = ∂ρ ln(R + d), R = √(ρ² + d²): value and slope at r0
            static double Gs(double r, double dd) { double R = Math.Sqrt(r * r + dd * dd); return r / (R * (R + dd)); }
            double g0 = Gs(r0, dz), gp = (Gs(r0 * (1 + eps), dz) - Gs(r0 * (1 - eps), dz)) / (2 * r0 * eps);
            // [g0 r0; gp 1]·[a; b] = [v0; s0]
            double det = g0 * 1 - r0 * gp;
            Complex A = (v0 * 1 - r0 * s0) / det, B = (g0 * s0 - gp * v0) / det;
            foreach (double fr in new[] { 0.01, 0.03, 0.1, 0.3, 0.6, 0.9, 1.5, 3 })
            {
                double rho = fr * dz, d = rho * 1e-3;
                Complex sp = SommerfeldIntegral.EvaluateInterior(g, GreensKernel.MixedVectorPotential, rho + d, zv, zh).Value;
                Complex sm = SommerfeldIntegral.EvaluateInterior(g, GreensKernel.MixedVectorPotential, rho - d, zv, zh).Value;
                Complex ds = (sp - sm) / (2 * d);
                Complex df = m.DerivativeAtHeights(rho);
                Complex dc = rho < r0 ? A * Gs(rho, dz) + B * rho + Asym(rho) : df;
                if (fr == 3 && Environment.GetEnvironmentVariable("PCM10_TIGHT") is not null)
                {
                    var ts = new SommerfeldSettings(RelativeTolerance: 1e-13, MaxTailPanels: 20000);
                    Complex tp = SommerfeldIntegral.EvaluateInterior(g, GreensKernel.MixedVectorPotential, rho + d, zv, zh, ts).Value;
                    Complex tm = SommerfeldIntegral.EvaluateInterior(g, GreensKernel.MixedVectorPotential, rho - d, zv, zh, ts).Value;
                    var full = SommerfeldIntegral.EvaluateInterior(g, GreensKernel.MixedVectorPotential, rho, zv, zh);
                    Console.WriteLine($"      tight Sommerfeld G′ {(tp - tm) / (2 * d)}, tail converged {full.TailConverged}; G DCIM {m.EvaluateAtHeights(rho)} Sommerfeld {full.Value}");
                }
                Console.WriteLine($"   ρ/d {fr,4:F2} (ρ {rho:E2}): G′ DCIM {df,44}  Sommerfeld {ds,44}  |Δ|/|S| {(df - ds).Magnitude / ds.Magnitude:E2}  continued {(dc - ds).Magnitude / ds.Magnitude:E2}");
            }
        }
    }

    /// <summary>The interior via's open item: the mixed kernel with the horizontal level a hair below, on and a hair above
    /// the slab's top interface, by the direct integral and by a fit at that exact pair.</summary>
    private static void MixedSide()
    {
        double f = double.Parse(Environment.GetEnvironmentVariable("PCM10_F") ?? "5e9", CultureInfo.InvariantCulture);
        double h = double.Parse(Environment.GetEnvironmentVariable("PCM10_H") ?? "1.575e-3", CultureInfo.InvariantCulture);
        double er = double.Parse(Environment.GetEnvironmentVariable("PCM10_ER") ?? "4.4", CultureInfo.InvariantCulture);
        double gap = double.Parse(Environment.GetEnvironmentVariable("PCM10_TWO") ?? "1e-3", CultureInfo.InvariantCulture);
        var stack = new GroundedSlab(h, new EmMaterial(er, 1e-3));
        var prob = new PlanarProblem([new PlanarConductorLayer("M", [], 5.8e7, 1e-6, h)], stack, f);
        var g = new LayeredSpectralGreens(prob.EffectiveStack, f);
        double zv = h + 0.211 * gap;
        foreach (double sh in new[] { -1e-9, 0.0, 1e-9 })
        {
            double zh = h * (1 + sh);
            var m = Dcim.FitAtHeights(g, GreensKernel.MixedVectorPotential, zv, zh);
            Console.WriteLine($"zh = h·(1{sh:+0e0;-0e0;+0}): region {prob.EffectiveStack.RegionOf(zh)}, log coeff {m.MixedLogCoefficient}, fit residual {m.FitResidual:E2}, images {m.Images.Count}");
            foreach (double fr in new[] { 0.6, 1.0, 3.0, 10.0 })
            {
                double rho = fr * (zv - h), e = rho * 1e-3;
                Complex s1 = SommerfeldIntegral.EvaluateInterior(g, GreensKernel.MixedVectorPotential, rho, zv, zh).Value;
                Complex d1 = m.EvaluateAtHeights(rho);
                Complex sd = (SommerfeldIntegral.EvaluateInterior(g, GreensKernel.MixedVectorPotential, rho + e, zv, zh).Value
                            - SommerfeldIntegral.EvaluateInterior(g, GreensKernel.MixedVectorPotential, rho - e, zv, zh).Value) / (2 * e);
                Complex dd = m.DerivativeAtHeights(rho);
                Console.WriteLine($"   ρ/d {fr,4}: G |Δ|/|S| {(d1 - s1).Magnitude / s1.Magnitude:E2}   G′ |Δ|/|S| {(dd - sd).Magnitude / sd.Magnitude:E2}");
            }
        }
        // the kernel and the k_ρ-form log pair (the subtraction before Part D) along the fit's near path, the level on the interface
        {
            var a = g.AsymptoticAtHeights(GreensKernel.MixedVectorPotential, zv, h);
            Complex km = a.ReferenceWavenumber; double reg = 1.0 / km.Magnitude;
            var ds = DcimSettings.Default;
            foreach (int i in new[] { 0, 1, 2, 5, 20, ds.Samples - 1 })
            {
                double t = i * ds.PathExtent / (ds.Samples - 1);
                Complex kz = km * new Complex(1.0 - t / ds.PathExtent, -t), w = km * km - kz * kz;
                Complex k = g.KernelAtHeights(GreensKernel.MixedVectorPotential, Complex.Sqrt(w), zv, h);
                Complex sub = a.ImageCoefficient * (Complex.Exp(-Complex.Sqrt(w) * a.ImageDepth) - Complex.Exp(-Complex.Sqrt(w) * (a.ImageDepth + reg))) / (2.0 * Complex.ImaginaryOne * w);
                Console.WriteLine($"   sample {i,3}: w {w,40}  2jkz·K {2.0 * Complex.ImaginaryOne * kz * k,44}  2jkz·sub {2.0 * Complex.ImaginaryOne * kz * sub,44}");
            }
        }
        // the spectral kernel itself along real kρ, both sides
        foreach (double kr in new[] { 10.0, 100.0, 1e3, 1e4, 1e5 })
        {
            Complex a = g.KernelAtHeights(GreensKernel.MixedVectorPotential, kr, zv, h * (1 - 1e-9));
            Complex b = g.KernelAtHeights(GreensKernel.MixedVectorPotential, kr, zv, h);
            Console.WriteLine($"   kρ {kr,8}: below {a,44}  on {b,44}");
        }
    }

    /// <summary>R-pcm10-6 item 3 — PCM-6b's chamfered patch, Band, accelerated against dense: the accelerated operator's
    /// columns (its product with each unit vector) against dense Z, and the current error δI ≈ −Z⁻¹ΔZ·I split by which
    /// entries carry ΔZ.</summary>
    private static void AimPatch()
    {
        const double a = 28.6, c = 4.0, w = 3.0, feed = 18.0;
        static EmPoint M(double x, double y) => new(x * 1e-3, y * 1e-3);
        double f = 2.45e9, omega = 2 * Math.PI * f;
        var problem = new PlanarProblem([new PlanarConductorLayer("Top", [new PlanarPolygon([M(c, 0), M(a / 2 - w / 2, 0), M(a / 2 - w / 2, -feed),
            M(a / 2 + w / 2, -feed), M(a / 2 + w / 2, 0), M(a, 0), M(a, a - c), M(a - c, a), M(0, a), M(0, c)])], 5.8e7, 35e-6)],
            GroundedSlab.Fr4Starter, f);
        var bcSel = Environment.GetEnvironmentVariable("PCM10_BC") == "Staircase" ? PlanarBoundaryCells.Staircase : PlanarBoundaryCells.Band;
        var mesh = SurfaceMesher.Mesh(problem, new PlanarMeshSettings { CurrentModel = PlanarCurrentModel.Sheet, Auto = false, BoundaryCells = bcSel },
                                      PlanarEdgeReference.LocalConductorWidth).Mesh;
        int n = mesh.Bases.Count;
        var st = PlanarFillSettings.Default with { ConductorLoss = PlanarConductorLoss.For(problem) };
        var pair = PlanarKernelPair.Fit(problem.Slab, f);
        // the gap: y-rooftops on the feed gridline nearest y = −10 mm
        var cand = new List<(int B, double C)>();
        for (int b = 0; b < n; b++)
        {
            if (mesh.Bases[b].Direction != PlanarBasisDirection.Y) continue;
            var cell = mesh.Cells[mesh.Bases[b].CellA];
            if (Math.Abs(cell.CentroidX - a / 2 * 1e-3) < w / 2 * 1e-3) cand.Add((b, cell.YMax));
        }
        double g0 = cand.Select(t => t.C).OrderBy(v => Math.Abs(v + 10e-3)).First();
        var rhs = new Vec<Complex>(n);
        foreach (var (b, v) in cand) if (v == g0) rhs[b] = 1.0;

        bool band = PlanarBandMesh.HasBand(mesh);
        BlockLowerMatrix zd; PlanarSystem sys; PlanarAimOperator op;
        var aimSt = new PlanarAimSettings { KeepNearExact = true };
        if (band)
        {
            var bcd = PlanarBandFill.BuildCores(mesh, st);
            var k = pair.For(bcd.GridCores, st.Order);
            zd = PlanarBandFill.FillLower(bcd, k.VectorPotential, k.Scalar, omega).Copy();
            sys = PlanarSystem.Build(bcd, k.VectorPotential, k.Scalar, omega);
            var gc = PlanarBandFill.BuildCores(mesh, st, geometryOnlyGrid: true);
            var kk = pair.For(gc.GridCores, st.Order);
            op = PlanarAimOperator.Build(PlanarAimGeometry.Build(gc, problem.Slab.HeightM, aimSt), kk.VectorPotential, kk.Scalar, omega);
        }
        else
        {
            var cores = PlanarFill.BuildCores(mesh, st); var k = pair.For(cores, st.Order);
            zd = PlanarFill.FillLower(cores, k.VectorPotential, k.Scalar, omega);
            sys = PlanarSystem.Build(cores, k.VectorPotential, k.Scalar, omega);
            var g = PlanarFill.BuildGeometryOnlyCores(mesh, st); var kk = pair.For(g, st.Order);
            op = PlanarAimOperator.Build(g, kk.VectorPotential, kk.Scalar, omega, problem.Slab.HeightM, aimSt);
        }
        sys.Factor();
        var iD = sys.Solve(rhs);
        var iA = op.Solve(rhs);
        double mx = Enumerable.Range(0, n).Max(i => iD[i].Magnitude);
        double actual = Enumerable.Range(0, n).Max(i => (iA[i] - iD[i]).Magnitude) / mx;

        // the accelerated operator's columns
        var za = new Complex[n, n];
        var e = new Complex[n];
        for (int j = 0; j < n; j++)
        {
            Array.Clear(e); e[j] = 1;
            var col = op.Multiply(e);
            for (int i = 0; i < n; i++) za[i, j] = col[i];
        }
        string Cat(int b)
        {
            var bs = mesh.Bases[b];
            if (!bs.IsEdge) return "grid";
            bool tri = mesh.Cells[bs.CellA].Shape?.Kind == PlanarElementKind.Triangle || mesh.Cells[bs.CellB].Shape?.Kind == PlanarElementKind.Triangle;
            bool strip = !mesh.Cells[bs.CellA].IsBand || !mesh.Cells[bs.CellB].IsBand;
            return tri ? "band-tri" : strip ? "band-strip" : "band-rect";
        }
        var cats = Enumerable.Range(0, n).Select(Cat).ToArray();
        foreach (var g in cats.GroupBy(x => x)) Console.WriteLine($"  {g.Key}: {g.Count()} bases");
        double zScale = Enumerable.Range(0, n).Max(i => zd.Lower(i, i).Magnitude);
        var keys = new Dictionary<string, Vec<Complex>>();
        var worstEntry = new Dictionary<string, double>();
        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++)
            {
                Complex dz = za[i, j] - zd[i, j];
                string ci = cats[i], cj = cats[j];
                string key = (string.CompareOrdinal(ci, cj) <= 0 ? ci + "×" + cj : cj + "×" + ci) + (op.IsNear(i, j) ? " near" : " far");
                if (!keys.TryGetValue(key, out var r)) { r = new Vec<Complex>(n); keys[key] = r; worstEntry[key] = 0; }
                r[i] += dz * iD[j];
                worstEntry[key] = Math.Max(worstEntry[key], dz.Magnitude / zScale);
            }
        Console.WriteLine($"{(band ? "Band" : "Staircase")}: N {n}, |ΔI|/max|I| accelerated vs dense {actual:E2}");
        var total = new Vec<Complex>(n);
        foreach (var (key, r) in keys.OrderBy(kv => kv.Key))
        {
            var di = sys.Solve(r);
            for (int i = 0; i < n; i++) total[i] += di[i];
            double m = Enumerable.Range(0, n).Max(i => di[i].Magnitude) / mx;
            Console.WriteLine($"  {key,-28} δI {m:E2}   worst |ΔZ_ij|/max|Z_ii| {worstEntry[key]:E2}");
        }
        Console.WriteLine($"  linearised total {Enumerable.Range(0, n).Max(i => total[i].Magnitude) / mx:E2}");
        // a near entry = NearExact + (the grid product's entry − its projected correction); split which half differs
        double exBB = 0, opBB = 0, exGG = 0;
        for (int i = 0; i < n; i++)
            for (int j = 0; j <= i; j++)
            {
                if (!op.IsNear(i, j)) continue;
                double ex = (op.NearExactAt(i, j) - zd[i, j]).Magnitude / zScale, o = (za[i, j] - zd[i, j]).Magnitude / zScale;
                if (cats[i] != "grid" && cats[j] != "grid") { exBB = Math.Max(exBB, ex); opBB = Math.Max(opBB, o); }
                else if (cats[i] == "grid" && cats[j] == "grid") exGG = Math.Max(exGG, ex);
            }
        Console.WriteLine($"  near band×band: |NearExact − dense| {exBB:E2}, |operator − dense| {opBB:E2}; grid×grid |NearExact − dense| {exGG:E2}");
        if (band)
        {
            var bcd2 = PlanarBandFill.BuildCores(mesh, st);
            var k2 = pair.For(bcd2.GridCores, st.Order);
            var be = PlanarBandFill.BandEntryFill.Single(bcd2, k2.VectorPotential, k2.Scalar, omega);
            double asym = 0, dLo = 0, dHi = 0; int cnt = 0;
            for (int i = 0; i < n; i++)
                for (int j = 0; j < i; j++)
                {
                    if (!op.IsNear(i, j) || cats[i] == "grid" || cats[j] == "grid") continue;
                    Complex ea = be.At(i, j), eb = be.At(j, i), d = zd[i, j];
                    asym = Math.Max(asym, (ea - eb).Magnitude / zScale);
                    dLo = Math.Max(dLo, (ea - d).Magnitude / zScale);      // row i ≥ j: the dense fill's own lower entry
                    dHi = Math.Max(dHi, (eb - d).Magnitude / zScale);
                    cnt++;
                }
            Console.WriteLine($"  band entry filler on {cnt} near band pairs: |At(i,j) − At(j,i)| {asym:E2}; At(row ≥ col) vs dense {dLo:E2}; At(row < col) vs dense {dHi:E2}");
        }
    }

    /// <summary>Gauss nodes over a polygon (fanned from its first vertex, each triangle in collapsed coordinates).</summary>
    private static List<(double X, double Y, double W)> PolyNodes(IReadOnlyList<EmPoint> ring, int n)
    {
        var (gx, gw) = GaussLeg(n);
        var r = new List<(double, double, double)>();
        var a = ring[0];
        for (int k = 1; k + 1 < ring.Count; k++)
        {
            var b = ring[k]; var c = ring[k + 1];
            double cr = Math.Abs((b.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (b.Y - a.Y));
            for (int i = 0; i < n; i++)
                for (int j = 0; j < n; j++)
                {
                    double u = 0.5 * (gx[i] + 1), v = 0.5 * (gx[j] + 1);
                    double px = a.X + u * ((1 - v) * (b.X - a.X) + v * (c.X - a.X)), py = a.Y + u * ((1 - v) * (b.Y - a.Y) + v * (c.Y - a.Y));
                    r.Add((px, py, 0.25 * gw[i] * gw[j] * u * cr));
                }
        }
        return r;
    }

    /// <summary>Composite Gauss on [0, e], cut geometrically (ratio 0.3) toward both ends.</summary>
    private static List<(double S, double W)> GradedSeg(double e, int levels, int n)
    {
        var cuts = new List<double> { 0, e, 0.5 * e };
        for (int k = 1; k <= levels; k++) { double d = 0.5 * e * Math.Pow(0.3, k); cuts.Add(d); cuts.Add(e - d); }
        cuts = cuts.Distinct().OrderBy(c => c).ToList();
        var (gx, gw) = GaussLeg(n);
        var r = new List<(double, double)>();
        for (int p = 0; p + 1 < cuts.Count; p++)
        {
            double lo = cuts[p], hi = cuts[p + 1], h = 0.5 * (hi - lo);
            for (int i = 0; i < n; i++) r.Add((0.5 * (lo + hi) + h * gx[i], h * gw[i]));
        }
        return r;
    }

    /// <summary>∫_polygon as signed Duffy triangles (p, v_k, v_{k+1}) collapsed at p, each v range cut into 8 panels graded
    /// toward the foot of the perpendicular — exact for any p, the 1/|r − p| cancelled.</summary>
    private static List<(double X, double Y, double W)> Fan(IReadOnlyList<EmPoint> ring, double px, double py, int n)
    {
        var (gx, gw) = GaussLeg(n);
        var r = new List<(double, double, double)>();
        double sgn = 0;
        for (int k = 0; k < ring.Count; k++) sgn += ring[k].X * ring[(k + 1) % ring.Count].Y - ring[(k + 1) % ring.Count].X * ring[k].Y;
        sgn = Math.Sign(sgn);
        for (int k = 0; k < ring.Count; k++)
        {
            double ax = ring[k].X - px, ay = ring[k].Y - py, bx = ring[(k + 1) % ring.Count].X - px, by = ring[(k + 1) % ring.Count].Y - py;
            double cr = ax * by - ay * bx;
            if (Math.Abs(cr) < 1e-30) continue;
            double ex = bx - ax, ey = by - ay, l2 = ex * ex + ey * ey;
            double vf = Math.Clamp(-(ax * ex + ay * ey) / l2, 0, 1);
            var cuts = new List<double> { 0, 1, vf };
            for (int g = 1; g <= 10; g++) { double d = Math.Pow(0.3, g); if (vf - d > 0) cuts.Add(vf - d); if (vf + d < 1) cuts.Add(vf + d); }
            cuts = cuts.Distinct().OrderBy(c => c).ToList();
            for (int c = 0; c + 1 < cuts.Count; c++)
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
                        r.Add((px + u * qx, py + u * qy, sgn * wu * wv * u * cr));
                    }
                }
            }
        }
        return r;
    }

    private static (double[] X, double[] W) GaussLeg(int n)
    {
        var x = new double[n]; var w = new double[n];
        for (int i = 0; i < n; i++)
        {
            double z = Math.Cos(Math.PI * (i + 0.75) / (n + 0.5)), pp = 0;
            for (int it = 0; it < 100; it++)
            {
                double p1 = 1, p2 = 0;
                for (int j = 1; j <= n; j++) { double p3 = p2; p2 = p1; p1 = ((2 * j - 1) * z * p2 - (j - 1) * p3) / j; }
                pp = n * (z * p1 - p2) / (z * z - 1);
                double dz = p1 / pp; z -= dz; if (Math.Abs(dz) < 1e-16) break;
            }
            x[i] = z; w[i] = 2 / ((1 - z * z) * pp * pp);
        }
        return (x, w);
    }

    private static string Only => Environment.GetEnvironmentVariable("PCM10_ONLY") ?? "Taper-MoM";

    private static double[] Freqs(string dflt) => (Environment.GetEnvironmentVariable("PCM10_FREQS") ?? dflt).Split(',')
        .Select(v => double.Parse(v, CultureInfo.InvariantCulture)).ToArray();

    /// <summary>The example's problem and mesh as the run builds them (ground paths, feed leads, the setup's mesh).</summary>
    internal static (PlanarProblem Problem, IReadOnlyList<PlanarPort> Ports, PlanarMesh Mesh, EmSetup Setup) Meshed(string only)
    {
        var x = Pcm9.PlanarSetups(only).First();
        var (problem, ports) = Pcm9.ExtractPublic(x.Setup, x.Source);
        var meshed = PlanarGroundPath.Extend(problem, ports).Problem;
        var feed = PlanarFeedExtension.ExtendDetailed(meshed, ports, PlanarSolveSettings.Default.Calibration, null);
        meshed = feed.Problem;
        var rep = SurfaceMesher.Mesh(meshed, x.Setup.PlanarMesh, PlanarEdgeReference.LocalConductorWidth, ports: ports, leads: feed.Leads);
        return (meshed, ports, rep.Mesh, x.Setup);
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // census
    // ══════════════════════════════════════════════════════════════════════════════════════════

    internal sealed record StripCell(int Cell, int Strips, int Faces, double StripAreaFraction, int GridHalves, int WholeBandHalves,
                                     bool FaceFullyBand, bool Overlap, bool OnBandElement);

    /// <summary>Every grid cell carrying a strip half, classified.</summary>
    internal static Dictionary<int, StripCell> Classify(PlanarMesh mesh)
    {
        var strips = new Dictionary<int, List<(PlanarBasisHalf H, int Basis)>>();
        var grid = new Dictionary<int, int>();
        var wholeBand = new Dictionary<int, int>();
        for (int b = 0; b < mesh.Bases.Count; b++)
        {
            var bb = mesh.Bases[b];
            if (bb.Direction == PlanarBasisDirection.Z) continue;
            PlanarBasisHalf ha, hb;
            try { (ha, hb) = PlanarBasisFunctions.HalfSupports(mesh, bb); }
            catch (ArgumentException) { continue; }                                   // a local-grid rooftop
            foreach (var h in new[] { ha, hb })
            {
                if (!h.IsWholeCell) (strips.TryGetValue(h.CellIndex, out var l) ? l : strips[h.CellIndex] = []).Add((h, b));
                else if (bb.IsEdge) wholeBand[h.CellIndex] = wholeBand.GetValueOrDefault(h.CellIndex) + 1;
                else grid[h.CellIndex] = grid.GetValueOrDefault(h.CellIndex) + 1;
            }
        }
        var outp = new Dictionary<int, StripCell>();
        foreach (var (c, l) in strips)
        {
            var cell = mesh.Cells[c];
            if (cell.Shape is not null)
            {
                outp[c] = new StripCell(c, l.Count, -1, double.NaN, grid.GetValueOrDefault(c), wholeBand.GetValueOrDefault(c), false, false, true);
                continue;
            }
            double area = (cell.XMax - cell.XMin) * (cell.YMax - cell.YMin);
            // the face a strip sits on: its first two ring points
            var faces = l.Select(t => FaceOf(cell, t.H.Ring[0], t.H.Ring[1])).ToList();
            double frac = l.Sum(t => t.H.Area) / area;
            bool full = faces.Distinct().Any(f => l.Where((t, i) => faces[i] == f).Sum(t => t.H.Area) > area * (1 - 1e-9));
            outp[c] = new StripCell(c, l.Count, faces.Distinct().Count(), frac, grid.GetValueOrDefault(c), wholeBand.GetValueOrDefault(c),
                                    full, faces.Distinct().Count() > 1, false);
        }
        return outp;
    }

    private static int FaceOf(PlanarCell c, EmPoint a, EmPoint b)
    {
        double tol = 1e-9 * Math.Max(c.XMax - c.XMin, c.YMax - c.YMin);
        if (Math.Abs(a.X - c.XMin) < tol && Math.Abs(b.X - c.XMin) < tol) return 0;
        if (Math.Abs(a.X - c.XMax) < tol && Math.Abs(b.X - c.XMax) < tol) return 1;
        if (Math.Abs(a.Y - c.YMin) < tol && Math.Abs(b.Y - c.YMin) < tol) return 2;
        if (Math.Abs(a.Y - c.YMax) < tol && Math.Abs(b.Y - c.YMax) < tol) return 3;
        return -1;
    }

    private static void CensusAll()
    {
        Console.WriteLine("| Setup | N | band elements | grid cells with a strip | of them on 2 faces | band elements with a strip | s |");
        Console.WriteLine("|---|---|---|---|---|---|---|");
        foreach (var x in Pcm9.PlanarSetups(Environment.GetEnvironmentVariable("PCM10_ONLY")))
        {
            var sw = Stopwatch.StartNew();
            PlanarMesh mesh;
            try { mesh = Meshed(x.Rel).Mesh; }
            catch (Exception ex) { Console.WriteLine($"| {x.Rel} | {ex.GetType().Name}: {ex.Message[..Math.Min(80, ex.Message.Length)].Replace('|', '/')} |"); continue; }
            if (!PlanarBandMesh.HasBand(mesh)) continue;
            var cls = Classify(mesh);
            Console.WriteLine($"| {x.Rel} | {mesh.Bases.Count:N0} | {mesh.Cells.Count(c => c.Shape is not null):N0} | {cls.Values.Count(c => !c.OnBandElement)} | " +
                              $"{cls.Values.Count(c => !c.OnBandElement && c.Overlap)} | {cls.Values.Count(c => c.OnBandElement)} | {sw.Elapsed.TotalSeconds:F1} |");
        }
    }

    private static void Census()
    {
        var (_, _, mesh, _) = Meshed(Only);
        var cls = Classify(mesh);
        Console.WriteLine($"N {mesh.Bases.Count}, cells {mesh.Cells.Count}, grid cells with a strip {cls.Count}");
        foreach (var s in cls.Values.Where(s => !s.OnBandElement))
        {
            var c = mesh.Cells[s.Cell];
            Console.WriteLine($"  grid cell {s.Cell} [{c.XMin * 1e6:F2}, {c.XMax * 1e6:F2}] × [{c.YMin * 1e6:F2}, {c.YMax * 1e6:F2}] µm: {s}");
            for (int b = 0; b < mesh.Bases.Count; b++)
            {
                var bb = mesh.Bases[b];
                if (!bb.IsEdge || (bb.CellA != s.Cell && bb.CellB != s.Cell)) continue;
                var (ha, hb) = PlanarBasisFunctions.HalfSupports(mesh, bb);
                var h = ha.CellIndex == s.Cell ? ha : hb;
                int other = ha.CellIndex == s.Cell ? hb.CellIndex : ha.CellIndex;
                Console.WriteLine($"    basis {b}: whole {h.IsWholeCell}, face ({h.Ring[0].X * 1e6:F2},{h.Ring[0].Y * 1e6:F2})–({h.Ring[1].X * 1e6:F2},{h.Ring[1].Y * 1e6:F2}), other side {mesh.Cells[other].Shape?.Kind.ToString() ?? "grid"}");
            }
        }
        foreach (var g in cls.Values.GroupBy(s => (s.OnBandElement, s.Strips, s.Faces, s.GridHalves, s.WholeBandHalves, s.FaceFullyBand))
                             .OrderByDescending(g => g.Count()))
            Console.WriteLine($"  {(g.Key.OnBandElement ? "BAND ELEMENT" : "grid cell")}: strips {g.Key.Strips} on {g.Key.Faces} face(s), grid halves {g.Key.GridHalves}, whole band halves " +
                              $"{g.Key.WholeBandHalves}, a face fully band {g.Key.FaceFullyBand}: {g.Count()} cells; strip area / cell " +
                              $"{g.Min(s => s.StripAreaFraction):F3}–{g.Max(s => s.StripAreaFraction):F3}");
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // one example, the move restricted to a class of strip cell
    // ══════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>One example at one frequency, Band, the setup's own mesh refined by each factor in PCM10_SCALE (cells across
    /// and cells per wavelength together); prints S as complex numbers.</summary>
    private static void Ladder()
    {
        var x = Pcm9.PlanarSetups(Only).First();
        double ghz = Freqs("6.25")[0];
        var setup = x.Setup;
        setup.Frequency = new CircuitRF.Core.Design.FrequencySpec(ghz.ToString("R", CultureInfo.InvariantCulture),
            ghz.ToString("R", CultureInfo.InvariantCulture), 1, CircuitRF.Core.Design.SweepKind.Linear, "GHz", "GHz");
        var drawn = setup.PlanarMesh.Resolved;
        string bc = Environment.GetEnvironmentVariable("PCM10_BC") ?? "Band";
        setup.AcceleratedSolve = Environment.GetEnvironmentVariable("PCM10_AIM") == "1";
        foreach (var k in (Environment.GetEnvironmentVariable("PCM10_SCALE") ?? "1,2").Split(',').Select(int.Parse))
        {
            setup.PlanarMesh = drawn with
            {
                BoundaryCells = Enum.Parse<PlanarBoundaryCells>(bc),
                MinCellsAcrossConductor = drawn.MinCellsAcrossConductor * k, CellsPerWavelength = drawn.CellsPerWavelength * k,
            };
            var sw = Stopwatch.StartNew();
            var r = EmRunService.Run(setup, x.Source, Path.Combine(Path.GetTempPath(), "pcm10"));
            if (r.Data?["S"] is not { } s) { Console.WriteLine($"{x.Rel} {bc} ×{k} protect {PlanarBandMeshPublic()}: {r.Status} {r.Error}"); continue; }
            int n = s.Axes[1].Length;
            Console.WriteLine($"{x.Rel} {bc} ×{k} aim {setup.AcceleratedSolve} N {r.PlanarMesh?.UnknownCount} walls {r.PlanarMesh?.Mesh.Bases.Count(b => b.IsWall)} {sw.Elapsed.TotalSeconds:F0} s @ {ghz} GHz: " +
                string.Join(" ", Enumerable.Range(0, n * n).Select(i => $"{s.ComplexValues[i].Real:R},{s.ComplexValues[i].Imaginary:R}")));
            Console.Out.Flush();
        }
    }

    private static string PlanarBandMeshPublic() => "production";

    private static void Taper()
    {
        var x = Pcm9.PlanarSetups(Only).First();
        var ghz = Freqs("6.25");
        var setup = x.Setup;
        setup.Frequency = new CircuitRF.Core.Design.FrequencySpec(
            ghz[0].ToString("R", CultureInfo.InvariantCulture), ghz[^1].ToString("R", CultureInfo.InvariantCulture), ghz.Length,
            CircuitRF.Core.Design.SweepKind.Linear, "GHz", "GHz");
        string bc = Environment.GetEnvironmentVariable("PCM10_BC") ?? "Band";
        setup.PlanarMesh = setup.PlanarMesh with { BoundaryCells = Enum.Parse<PlanarBoundaryCells>(bc) };
        var sw = Stopwatch.StartNew();
        var r = EmRunService.Run(setup, x.Source, Path.Combine(Path.GetTempPath(), "pcm10"));
        Console.WriteLine($"## {x.Rel} {bc}, protect {PlanarBandMeshPublic()}: {r.Status}, N {r.PlanarMesh?.UnknownCount}, {sw.Elapsed.TotalSeconds:F0} s {r.Error}");
        if (r.Data?["S"] is not { } s) return;
        int n = s.Axes[1].Length;
        for (int fi = 0; fi < s.Axes[0].Length; fi++)
            Console.WriteLine($"{s.Axes[0].Values[fi] / 1e9:F3} GHz " + string.Join("  ", Enumerable.Range(0, n * n).Select(k =>
            {
                var v = s.ComplexValues[fi * n * n + k];
                return $"S{k / n + 1}{k % n + 1} {v.Real:F5}{(v.Imaginary >= 0 ? "+" : "-")}j{Math.Abs(v.Imaginary):F5}";
            })));
    }
}
