// ================================================================
//  HbPortSTests.cs — S-parameters under drive (SParams=yes on an HB analysis).
//
//  The ports' S is the WSProbe's conversion-matrix solve with the ports' geometry (HbPortS). The
//  two gates that carry the weight are independent of each other:
//    - at a vanishing drive the periodic linearisation IS the DC one, so HB1.S equals SP1.S of the
//      same netlist, and at a real drive it must not;
//    - a pumped conductance whose S11 under drive has a closed form on one sideband each side.
// ================================================================

using System.Numerics;
using CircuitRF.Core.Design;
using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Expressions;
using CircuitRF.Core.Netlist;
using CircuitRF.Engine.HarmonicBalance;
using RfCore.Data;
using Xunit.Abstractions;

namespace CircuitRF.Engine.Tests.HarmonicBalance;

public sealed class HbPortSTests(ITestOutputHelper output)
{
    // ── Fixtures ────────────────────────────────────────────────────────────

    private static string TestData(params string[] parts)
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null)
        {
            var cand = Path.Combine(dir, "testdata");
            if (Directory.Exists(cand)) return Path.Combine([cand, .. parts]);
            dir = Path.GetDirectoryName(dir);
        }
        throw new DirectoryNotFoundException("testdata not found above " + AppContext.BaseDirectory);
    }

    private const string Ports = "hb/hb_ports_two_port.cnl";

    /// <summary>20 points over 1.95 .. 2.05 GHz; none is f0 = 2 GHz, which is degenerate by design.</summary>
    private const string SsSweep = "SSStart=1.95 SSStop=2.05 SSNpts=20 SSUnit=GHz";

    /// <summary>
    /// A fixture (a path under testdata, or the netlist text itself) with globals rewritten, keys appended to its
    /// <c>analysis</c> line, extra lines inserted before it and any line rewritten — through the ordinary reader.
    /// </summary>
    private static (Library Lib, TestBench Tb, ElaboratedNetlist Nl) Load(
        string name, (string Var, string Value)[]? globals = null, string analysisExtra = "",
        string[]? extraLines = null, Func<string, string>? rewrite = null)
    {
        var lines = (name.Contains('\n') ? name.Split('\n') : File.ReadAllLines(TestData(name.Split('/')))).ToList();
        if (rewrite is not null) lines = [.. lines.Select(rewrite)];
        foreach (var (v, val) in globals ?? [])
        {
            int at = lines.FindIndex(l => l.TrimStart().StartsWith(v + " ", StringComparison.Ordinal)
                                       || l.TrimStart().StartsWith(v + "=", StringComparison.Ordinal));
            Assert.True(at >= 0, $"no global '{v}' to override");
            lines[at] = $"{v} = {val}";
        }
        int an = lines.FindIndex(l => l.TrimStart().StartsWith("analysis ", StringComparison.Ordinal));
        if (analysisExtra.Length > 0) lines[an] += " " + analysisExtra;
        if (extraLines is not null) lines.InsertRange(an, extraLines);

        var tmp = Path.Combine(Path.GetTempPath(), $"hbps_{Guid.NewGuid():N}.cnl");
        File.WriteAllLines(tmp, lines);
        try
        {
            var (lib, tb) = CnlReader.ReadFile(tmp);
            return (lib, tb, new Elaborator(lib).Elaborate(tb));
        }
        finally { File.Delete(tmp); }
    }

    private static (DataSet Ds, ElaboratedNetlist Nl) RunHb(
        string name, (string Var, string Value)[]? globals = null, string analysisExtra = "",
        string[]? extraLines = null, Func<string, string>? rewrite = null, AnalysisSettings? settings = null,
        bool parallelCapable = false)
    {
        var (lib, tb, nl) = Load(name, globals, analysisExtra, extraLines, rewrite);
        var hba = tb.Analyses.OfType<HarmonicBalanceAnalysis>().Single();
        var p   = HbEngine.Resolve(hba, nl.ResolvedGlobals, nl.GlobalsWithExplicitUnit);
        var eng = new HbEngine(nl, tb, settings ?? new AnalysisSettings(), null, parallelCapable ? lib : null);
        return (eng.Run(p).DataSet, nl);
    }

    private static DataSet RunSp(string name, (string Var, string Value)[]? globals = null)
    {
        var (_, tb, nl) = Load(name, globals,
            extraLines: ["analysis SP1 type=sparam start=1.95 stop=2.05 npts=20 Unit=GHz"]);
        var sp = tb.Analyses.OfType<SParameterAnalysis>().Single();
        return SParameterEngine.Run(nl, sp.Expand(nl.ResolvedGlobals, nl.GlobalsWithExplicitUnit),
                                    new AnalysisSettings { NonlinearAbsTol = 1e-14 });
    }

    private static double[] Eval(string expr, string group, DataSet ds)
        => new Evaluator(new MeasurementContext(new Dictionary<string, DataSet> { [group] = ds }))
               .Eval(expr, new Scope("t")).AsCube().RealValues;

    private static double WorstRel(Complex[] a, Complex[] b)
    {
        Assert.Equal(a.Length, b.Length);
        double worst = 0;
        for (int i = 0; i < a.Length; i++)
            worst = Math.Max(worst, (a[i] - b[i]).Magnitude / Math.Max(1e-30, a[i].Magnitude));
        return worst;
    }

    // ══ 1 — the low-drive limit is the S-parameter run ═══════════════════════

    /// <summary>
    /// At −100 dBm every entry of HB1.S equals SP1.S of the same netlist, and K and mu with it; at 0 dBm the same
    /// comparison must fail, because an S that agreed with the linear one everywhere would not be seeing the drive.
    /// </summary>
    [Fact]
    public void LowDrive_EqualsTheSParameterRun_AndFullDriveDoesNot()
    {
        var sp  = RunSp(Ports);
        var low = RunHb(Ports, [("Pin", "-100")], SsSweep + " SParams=yes").Ds;

        Assert.Equal(["ssfreq", "i", "j"], low["S"].Axes.Select(a => a.Name));
        var (spF, hbF) = (sp["S"].Axes[0].Values, low["S"].Axes[0].Values);
        Assert.Equal(spF.Length, hbF.Length);
        for (int i = 0; i < spF.Length; i++) Assert.Equal(spF[i], hbF[i], 1e-3);
        Assert.Equal([1.0, 2.0], low["S"].Axes[1].Values);
        Assert.Equal(sp["Z0"].ComplexValues, low["Z0"].ComplexValues);

        double sRel = WorstRel(sp["S"].ComplexValues, low["S"].ComplexValues);
        output.WriteLine($"−100 dBm: worst |HB1.S − SP1.S| / |SP1.S| = {sRel:E2}");
        Assert.True(sRel < 1e-6, $"HB1.S differs from SP1.S by {sRel:E2} relative at −100 dBm");

        foreach (var fn in new[] { "K", "mu" })
        {
            var a = Eval($"{fn}(SP1.S)", "SP1", sp);
            var b = Eval($"{fn}(HB1.S)", "HB1", low);
            for (int i = 0; i < a.Length; i++)
                Assert.True(Math.Abs(a[i] - b[i]) <= 1e-6 * Math.Abs(a[i]), $"{fn}: {a[i]} vs {b[i]}");
        }

        var hot = RunHb(Ports, [("Pin", "0")], SsSweep + " SParams=yes").Ds;
        double hRel = WorstRel(sp["S"].ComplexValues, hot["S"].ComplexValues);
        output.WriteLine($"0 dBm: worst relative deviation from SP1.S = {hRel:E2}");
        Assert.True(hRel > 1e-2, $"at 0 dBm HB1.S is within {hRel:E2} of SP1.S — the solve is not seeing the drive");
    }

    // ══ 2 — a pumped conductance, in closed form ═════════════════════════════

    private static string Pumped(double km) => $"""
        SDD:D1  n1 0  n2 0  I[2,0]=0.01*_v2 + {km.ToString("R", System.Globalization.CultureInfo.InvariantCulture)}*_v1*_v2
        V_1Tone:Vp  n_s 0  Freq=1e9  V=0.8
        R:Rp  n_s n1  R=1
        Term:T1  n2 0  Num=1 Z=50 Ohm
        analysis HB1 type=hb Tone=1e9 MaxHarm=3 Tol=1e-12 SSStart=0.3 SSStop=0.4 SSNpts=3 SSUnit=GHz SSMaxHarm=1 SParams=yes
        """;

    /// <summary>
    /// <c>g(t) = G0 + km·v1(t)</c> at the port node, with <c>v2 = 0</c>. On one sideband each side, with
    /// <c>y = 1/R + G0</c> and <c>c = km·|V1|/2</c>: <c>Y_d = (y² − 2c²)/y − 1/R</c> and
    /// <c>S11 = (1/R − Y_d)/(1/R + Y_d)</c>, flat in ssfreq. <c>km = 0</c> is the cold value.
    /// </summary>
    [Theory]
    [InlineData(0.02)]
    [InlineData(0.0)]
    public void APumpedConductance_MatchesItsClosedForm(double km)
    {
        var (ds, _) = RunHb(Pumped(km));
        var v = ds["V"];
        int n1 = Array.IndexOf(v.Axes[0].Labels!, "n1");
        double vp = ((Complex)v[n1, 1]).Magnitude;

        double r = 50, g0 = 0.01, y = 1 / r + g0, c = km * vp / 2;
        double yd = (y * y - 2 * c * c) / y - 1 / r;
        double s11 = (1 / r - yd) / (1 / r + yd);
        output.WriteLine($"km = {km}: S11 = {s11:R}");
        foreach (var s in ds["S"].ComplexValues)
            Assert.True((s - s11).Magnitude <= 1e-9, $"S11 = {s}, closed form {s11}");
    }

    // ══ 3 — f0 itself is degenerate ══════════════════════════════════════════

    [Fact]
    public void AtF0_SIsNaNWithOneWarning_AndBesideItIsFinite()
    {
        var (at, nl) = RunHb(Ports, analysisExtra: "SSStart=2 SSStop=2 SSNpts=1 SSUnit=GHz SParams=yes");
        Assert.All(at["S"].ComplexValues, s => Assert.True(Complex.IsNaN(s)));
        var warn = nl.Warnings.Where(w => w.Contains("HB S-parameters") && w.Contains("commensurate")).ToList();
        Assert.Single(warn);
        output.WriteLine(warn[0]);

        var (beside, _) = RunHb(Ports, analysisExtra: "SSStart=1.999 SSStop=2.001 SSNpts=2 SSUnit=GHz SParams=yes");
        Assert.All(beside["S"].ComplexValues, s => Assert.True(double.IsFinite(s.Real) && double.IsFinite(s.Imaginary)));
    }

    // ══ 4 — no key, no change ════════════════════════════════════════════════

    /// <summary>Without SParams=yes there is no S or Z0; with it, every other cube is the same value for value —
    /// the solution, a WSProbe's wsp and the noise figure.</summary>
    [Fact]
    public void TheKeyChangesNothingElse()
    {
        string noise = SsSweep + " Noise=yes NoiseIn=1 NoiseOut=2";
        var off = RunHb(Ports, analysisExtra: noise).Ds;
        var no  = RunHb(Ports, analysisExtra: noise + " SParams=no").Ds;
        var yes = RunHb(Ports, analysisExtra: noise + " SParams=yes").Ds;
        Assert.False(off.Contains("S"));
        Assert.False(off.Contains("Z0"));
        Assert.False(no.Contains("S"));
        Assert.True(yes.Contains("S"));
        foreach (var cube in new[] { "V", "I", "NF" }) AssertSame(off[cube], yes[cube], cube);

        // A probed netlist with a port added: the probes' wsp is untouched by the ports' solve.
        string[] term = ["Term:T9 n_out 0 Num=1 Z=50 Ohm"];
        var probed  = RunHb("wsprobe/hb_pumped_two_port.cnl", analysisExtra: SsSweep, extraLines: term).Ds;
        var probedS = RunHb("wsprobe/hb_pumped_two_port.cnl", analysisExtra: SsSweep + " SParams=yes", extraLines: term).Ds;
        Assert.True(probedS.Contains("S"));
        AssertSame(probed["wsp"], probedS["wsp"], "wsp");

        static void AssertSame(DataCube a, DataCube b, string what)
        {
            Assert.Equal(a.Axes.Select(x => x.Name), b.Axes.Select(x => x.Name));
            if (a.DataKind == DataKind.Complex) Assert.Equal(a.ComplexValues, b.ComplexValues);
            else Assert.Equal(a.RealValues, b.RealValues);
            _ = what;
        }
    }

    // ══ 5 — refusals ═════════════════════════════════════════════════════════

    /// <summary>Each Error of the feature, raised by the run with its own coded text (the too-large one through the
    /// shared ceiling message, whose code prefix it replaces).</summary>
    [Theory]
    [InlineData("hb.sparams.no-ss-sweep")]
    [InlineData("hb.sparams.no-ports")]
    [InlineData("hb.sparams.port-z-not-positive")]
    [InlineData("hb.sparams.port-z-varies")]
    [InlineData("hb.sparams.tones-unsupported")]
    [InlineData("hb.sparams.two-tone-grid-path")]
    [InlineData("hb.sparams.conversion-matrix-too-large")]
    public void EachRefusalCarriesItsText(string code)
    {
        static string Analysis(int tones) =>
            $"analysis HB1 type=hb NumFreqs={tones} Tone[1]=f0 Tone[2]=2.01e9 {(tones == 3 ? "Tone[3]=2.02e9 " : "")}MaxMixOrder=3 {SsSweep} SParams=yes";
        (Action Run, string Expect) c = code switch
        {
            "hb.sparams.no-ss-sweep" => (() => RunHb(Ports, analysisExtra: "SParams=yes"),
                HbPortSDiagnostics.NoSsSweep("HB1").Render()),
            "hb.sparams.no-ports" => (() => RunHb("wsprobe/hb_pumped_two_port.cnl", analysisExtra: SsSweep + " SParams=yes"),
                HbPortSDiagnostics.NoPorts().Render()),
            "hb.sparams.port-z-not-positive" => (() => RunHb(Ports, [("Zl", "0")], SsSweep + " SParams=yes"),
                "SParams=yes: port T2 presents Z = 0+j0 Ω at 1.95 GHz"),
            "hb.sparams.port-z-varies" => (() => RunHb(Ports, analysisExtra: "SSStart=2.9 SSStop=3.1 SSNpts=4 SSUnit=GHz SParams=yes",
                    rewrite: l => l.StartsWith("P1Tone:", StringComparison.Ordinal) ? l + " Z[2]=30 Ohm" : l),
                HbPortSDiagnostics.PortZVaries("P1").Render()),
            "hb.sparams.tones-unsupported" => (() => RunHb(Ports,
                    rewrite: l => l.StartsWith("analysis ", StringComparison.Ordinal) ? Analysis(3) : l),
                HbPortSDiagnostics.TonesUnsupported(3).Render()),
            "hb.sparams.two-tone-grid-path" => (() => RunHb(Ports,
                    rewrite: l => l.StartsWith("analysis ", StringComparison.Ordinal) ? Analysis(2) : l,
                    settings: new AnalysisSettings { HbTwoToneOnLattice = false }),
                HbPortSDiagnostics.TwoToneGridPath().Render()),
            _ => (() => throw new InvalidOperationException(HbPortSDiagnostics.TooLarge(2400, 2, 1200)), code),
        };
        var ex = Assert.Throws<InvalidOperationException>(c.Run);
        output.WriteLine(ex.Message);
        Assert.StartsWith(c.Expect, ex.Message);
    }

    /// <summary>What <c>check</c> asks before anything is solved: no port, and a port with no resistance.</summary>
    [Fact]
    public void Validate_RefusesNoPortAndANonPositivePort()
    {
        foreach (var (name, globals) in new (string, (string, string)[])[]
                 { ("wsprobe/hb_pumped_two_port.cnl", []), (Ports, [("Zl", "0")]) })
        {
            var (_, tb, nl) = Load(name, globals, SsSweep + " SParams=yes");
            var p = HbEngine.Resolve(tb.Analyses.OfType<HarmonicBalanceAnalysis>().Single(),
                                     nl.ResolvedGlobals, nl.GlobalsWithExplicitUnit);
            var ex = Assert.Throws<InvalidOperationException>(() => HbPortSDiagnostics.Validate(nl, p));
            output.WriteLine(ex.Message);
        }
    }

    // ══ 6 — a drive sweep stacks, and K reads it ═════════════════════════════

    [Fact]
    public void ADriveSweepStacks_AndKReadsTheStackedCube()
    {
        var (lib, tb, _) = Load(Ports, analysisExtra: SsSweep + " SParams=yes",
            extraLines: ["analysis SW1 type=parametric_sweep Var=Pin Start=-20 Stop=0 Npts=3 Inner=HB1"]);
        var ds = ParametricSweepEngine.Run(tb.Analyses.OfType<ParametricSweepAnalysis>().Single(), lib, tb,
                                           new AnalysisSettings());

        Assert.Equal(["Pin", "ssfreq", "i", "j"], ds["S"].Axes.Select(a => a.Name));
        Assert.Equal(["Pin", "port"], ds["Z0"].Axes.Select(a => a.Name));
        var k = Eval("K(HB1.S)", "HB1", ds);
        Assert.Equal(3 * 20, k.Length);
        Assert.All(k, x => Assert.True(double.IsFinite(x)));
    }

    // ══ 7 — parallel equals serial ═══════════════════════════════════════════

    [Fact]
    public void ParallelEqualsSerial_BitForBit()
    {
        // 128 points over 1.501 .. 2.499 GHz; none is 2 GHz.
        const string wide = "SSStart=1.501 SSStop=2.499 SSNpts=128 SSUnit=GHz SParams=yes";
        var serial   = RunHb(Ports, analysisExtra: wide, settings: new AnalysisSettings { MaxParallelism = 1 },
                             parallelCapable: true).Ds;
        var parallel = RunHb(Ports, analysisExtra: wide, settings: new AnalysisSettings { MaxParallelism = 4 },
                             parallelCapable: true).Ds;
        Assert.Equal(serial["S"].ComplexValues, parallel["S"].ComplexValues);
    }

    // ══ 8 — the key round-trips through .cnl ═════════════════════════════════

    [Fact]
    public void SParamsRoundTripsThroughCnl_AndIsWrittenOnlyWhenSet()
    {
        string Line(HarmonicBalanceAnalysis hba)
        {
            var tb = new TestBench("T");
            tb.Analyses.Add(hba);
            return CnlWriter.Write(tb, new Library("L")).Split('\n').First(l => l.Contains("type=hb"));
        }
        var set = new HarmonicBalanceAnalysis("HB1") { ToneExpr = "2e9", SsStartExpr = "1.9", SsStopExpr = "2.1", SParamsExpr = "yes" };
        string line = Line(set);
        Assert.Contains("SParams=yes", line);
        Assert.DoesNotContain("SParams", Line(new HarmonicBalanceAnalysis("HB1") { ToneExpr = "2e9" }));

        var tmp = Path.Combine(Path.GetTempPath(), $"hbps_rt_{Guid.NewGuid():N}.cnl");
        File.WriteAllText(tmp, line + "\n");
        try
        {
            var (_, back) = CnlReader.ReadFile(tmp);
            Assert.True(back.Analyses.OfType<HarmonicBalanceAnalysis>().Single().SParams);
        }
        finally { File.Delete(tmp); }
    }
}
