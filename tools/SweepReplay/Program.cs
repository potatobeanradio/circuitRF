// Sweep replay: frequency samplers replayed offline on a dense solved sweep.
//
//   SweepReplay dense <file.cem> --points <n> [--cores <n>] [-o <dir>]
//       Solves every point of the setup's own band on an n-point linear grid, adaptive sampling off, and writes the run's
//       .sNp into <dir> (default: the workspace's results/) and its .npy where the run service puts it, results/ beside
//       <dir>; both paths are printed. The grid and the switch are set in memory; the .cem is not written. Generated cells
//       are rebuilt in memory, as the CLI's em verb does.
//   SweepReplay replay <reference>...
//       Treats each dense sweep (.npy or .sNp) as the solver and runs today's bisection and the rational sampler on it at
//       1e-2, 1e-3 and 1e-4: solves, the worst |ΔS| of the published sweep over the whole grid, and whether a sampler that
//       claimed the tolerance was right. Markdown on stdout.
//   SweepReplay compare <a> <b>
//       The worst |ΔS| between two sweeps on the same grid, and whether they are identical to the bit.

using System.Globalization;
using System.Numerics;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.Layout.PCells;
using CircuitRF.Engine.Mom;
using NumFlat;
using RfCore;
using RfCore.Data;
using RfCore.Export;

CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

const string Usage = "SweepReplay dense <file.cem> --points <n> [--cores <n>] [-o <dir>] | replay <reference>... | compare <a> <b>";
if (args.Length < 2) { Console.Error.WriteLine(Usage); return 2; }
try
{
    return args[0] switch
    {
        "dense" => Dense(args[1], args[2..]),
        "replay" => Replay(args[1..]),
        "compare" when args.Length == 3 => Compare(args[1], args[2]),
        _ => Fail(Usage),
    };
}
catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or InvalidOperationException)
{
    return Fail(ex.Message);
}

static int Fail(string message) { Console.Error.WriteLine(message); return 2; }

static string? Opt(string[] a, string name) => Array.IndexOf(a, name) is var i and >= 0 && i + 1 < a.Length ? a[i + 1] : null;

// ── dense ────────────────────────────────────────────────────────────────────────────────────────

static int Dense(string cem, string[] rest)
{
    cem = Path.GetFullPath(cem);
    int points = int.Parse(Opt(rest, "--points") ?? throw new ArgumentException("--points <n> is required"));
    int? cores = Opt(rest, "--cores") is { } c ? int.Parse(c) : null;
    var setup = EmSetupPersistence.LoadFromFile(cem);
    string? cws = null;
    for (var d = Path.GetDirectoryName(cem); d is not null && cws is null; d = Path.GetDirectoryName(d))
        cws = Directory.EnumerateFiles(d, "*.cws").FirstOrDefault();
    var source = EmSetupResolver.Resolve(cem, setup.LayoutRef, cws, new TechnologyCache()).Source
                 ?? throw new InvalidDataException($"{cem}: the layout does not resolve; run `circuitrf check` on it");
    string outDir = Opt(rest, "-o") ?? Path.Combine(Path.GetDirectoryName(cws ?? cem)!, "results");

    var f = setup.Frequency;
    setup.Frequency = new CircuitRF.Core.Design.FrequencySpec(f.StartExpr, f.StopExpr, points,
                                                              CircuitRF.Core.Design.SweepKind.Linear, f.StartUnit, f.StopUnit);
    setup.AdditionalFrequencies = [];
    setup.AdaptiveSampling = false;
    using var cells = GeneratedCellsRun.Prepare(source.View, source.AbsolutePath);
    foreach (var u in cells.Unbuildable) Console.Error.WriteLine(u.Sentence);

    var sw = System.Diagnostics.Stopwatch.StartNew();
    var run = EmRunService.Run(setup, source, outDir, maxCores: cores);
    Console.WriteLine($"{run.Status} in {sw.Elapsed.TotalSeconds:F0} s, {run.PlanarSolve?.SolvedPointCount} point(s) solved");
    if (run.Error is { } e) Console.WriteLine(e);
    Console.WriteLine($"sNp: {run.SnpPath}");
    Console.WriteLine($"npy: {run.NpyPath}");
    return run.Status == EmRunStatus.Ok ? 0 : 1;
}

// ── replay ───────────────────────────────────────────────────────────────────────────────────────

static int Replay(string[] files)
{
    double[] tolerances = [1e-2, 1e-3, 1e-4];
    var refs = files.Select(p => (Name: Path.GetFileNameWithoutExtension(p).Replace("_em", ""), S: Read(p))).ToList();
    Console.WriteLine($"Host {Environment.MachineName}, {DateTime.UtcNow:yyyy-MM-dd HH:mm} UTC. Per reference: solves / worst |ΔS| of the " +
                      "published sweep over the whole grid against the reference. A claim is a sampler saying it met the tolerance; " +
                      "FAILED marks one the reference contradicts.");
    foreach (double tol in tolerances)
    {
        Console.WriteLine();
        Console.WriteLine($"## Tolerance {tol:G1}");
        Console.WriteLine();
        Console.WriteLine("| reference | points | bisection | rational | rational claim |");
        Console.WriteLine("|---|---:|---|---|---|");
        int tb = 0, tr = 0, failed = 0;
        foreach (var (name, (f, s)) in refs)
        {
            var b = Bisection(f, s, tol);
            var r = Rational(f, s, tol);
            tb += b.Solves; tr += r.Solves;
            bool fail = r.Claim == true && r.Worst > tol;
            if (fail || (b.Claim == true && b.Worst > tol)) failed++;
            string claim = r.Claim switch { true => fail ? "FAILED" : "held", false => "budget", null => "-" };
            Console.WriteLine($"| {name} | {f.Length} | {b.Solves} / {b.Worst:E2} | {r.Solves} / {r.Worst:E2} | {claim} |");
        }
        Console.WriteLine($"| **total** | | **{tb}** | **{tr} ({100.0 * (tr - tb) / tb:+0.0;-0.0} %)** | {failed} failed |");
    }
    return 0;
}

// Today's bisection, decision for decision as PlanarSolve.Run's adaptive branch takes it, minus the calibration replay
// (a reference's S is final): seed, then probe every interval's midpoint, split where the prediction misses by more than the
// tolerance, until no interval is left.
static (int Solves, double Worst, bool? Claim) Bisection(double[] f, Mat<Complex>[] s, double tol)
{
    var ad = PlanarAdaptiveSettings.Default with { Tolerance = tol };
    var solved = new SortedSet<int>(PlanarAdaptiveSweep.SeedIndices(f.Length, ad.InitialPoints));
    var seeds = solved.ToList();
    var work = seeds.Zip(seeds.Skip(1)).ToList();
    double worstStopped = 0;
    bool compared = false;
    while (work.Count > 0)
    {
        var nodes = solved.Select(i => f[i]).ToList();
        var values = solved.Select(i => s[i]).ToList();
        var probes = work.Where(w => w.Second - w.First >= 2 && !solved.Contains((w.First + w.Second) / 2))
                         .Select(w => (Lo: w.First, Hi: w.Second, Mid: (w.First + w.Second) / 2)).ToList();
        if (probes.Count == 0) break;
        var predicted = probes.Select(p => PlanarAdaptiveSweep.PredictAt(nodes, values, f[p.Mid], ad.Interpolant)).ToList();
        foreach (var p in probes) solved.Add(p.Mid);
        compared = true;
        var next = new List<(int First, int Second)>();
        for (int k = 0; k < probes.Count; k++)
        {
            var p = probes[k];
            double err = PlanarAdaptiveSweep.WorstAbsDiff(s[p.Mid], predicted[k]);
            if (err > tol && (p.Mid - p.Lo >= 2 || p.Hi - p.Mid >= 2) && solved.Count < f.Length)
            {
                if (p.Mid - p.Lo >= 2) next.Add((p.Lo, p.Mid));
                if (p.Hi - p.Mid >= 2) next.Add((p.Mid, p.Hi));
            }
            else worstStopped = Math.Max(worstStopped, err);
        }
        work = next;
    }
    var idx = solved.ToArray();
    var model = PlanarAdaptiveSweep.Model(idx.Select(i => f[i]).ToList(), idx.Select(i => s[i]).ToList(), f, ad.Interpolant);
    return (idx.Length, Worst(s, model), compared ? !(worstStopped > tol) : null);
}

static (int Solves, double Worst, bool? Claim) Rational(double[] f, Mat<Complex>[] s, double tol)
{
    var st = new PlanarRationalSettings(Tolerance: tol);
    var solved = new List<int>();
    var values = new List<Mat<Complex>>();
    PlanarSamplerDecision d;
    while ((d = PlanarRationalSampler.Next(f, solved, values, st)).Stop == PlanarSamplerStop.None)
    {
        solved.Add(d.Next);
        values.Add(s[d.Next]);
    }
    var model = PlanarRationalSampler.Model(f, solved, values, st);
    return (solved.Count, Worst(s, model), d.Stop switch
    {
        PlanarSamplerStop.Converged => true,
        PlanarSamplerStop.Budget => false,
        _ => null,
    });
}

static double Worst(Mat<Complex>[] a, Mat<Complex>[] b)
{
    double w = 0;
    for (int k = 0; k < a.Length; k++) w = Math.Max(w, PlanarAdaptiveSweep.WorstAbsDiff(a[k], b[k]));
    return w;
}

// ── compare ──────────────────────────────────────────────────────────────────────────────────────

static int Compare(string pa, string pb)
{
    var (fa, sa) = Read(pa);
    var (fb, sb) = Read(pb);
    if (!fa.SequenceEqual(fb)) return Fail($"the two sweeps are on different grids ({fa.Length} and {fb.Length} points)");
    bool identical = true;
    for (int k = 0; k < sa.Length && identical; k++)
        for (int i = 0; i < sa[k].RowCount; i++)
            for (int j = 0; j < sa[k].ColCount; j++)
                identical &= sa[k][i, j].Real.Equals(sb[k][i, j].Real) && sa[k][i, j].Imaginary.Equals(sb[k][i, j].Imaginary);
    Console.WriteLine($"{fa.Length} points, worst |ΔS| {Worst(sa, sb):E3}, {(identical ? "identical to the bit" : "not identical")}");
    return 0;
}

static (double[] F, Mat<Complex>[] S) Read(string path)
{
    var snp = path.EndsWith(".npy", StringComparison.OrdinalIgnoreCase)
        ? DataSetBuilder.ToSnp(DataSetImporter.Import(path).DataSet)
        : TouchstoneIO.ReadFile(path);
    return (snp.Frequencies, snp.Matrices);
}
