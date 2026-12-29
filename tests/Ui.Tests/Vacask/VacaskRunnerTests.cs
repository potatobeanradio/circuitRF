using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using CircuitRF.Core.Design;
using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Netlist;
using CircuitRF.Design.Circuit;
using CircuitRF.Engine;
using CircuitRF.Engine.Transient;
using CircuitRF.Engine.Vacask;
using CircuitRF.Ui.ViewModels;
using RfCore;
using RfCore.Data;
using RfCore.Spice;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Ui.Tests.Vacask;

/// <summary>A test that needs a live VACASK: skipped, with the reason, when discovery finds none.</summary>
internal sealed class VacaskFactAttribute : FactAttribute
{
    public VacaskFactAttribute()
    {
        if (VacaskLocator.Find() is null)
            Skip = "no usable VACASK is discovered here (circuitrf solver install vacask, Settings ▸ Solvers, CIRCUITRF_VACASK or PATH); this gate runs where one is.";
    }
}

/// <summary>
/// brief VCK-3 gates: a bench solved by VACASK against the native engine (gate 1, live), a binary and an ASCII rawfile of one run
/// read to the same cubes (gate 2), the Solver row on the cards (gate 3), a cancelled run (gate 4), and the key and its refusals.
/// </summary>
[Collection("VACASK live")]   // one at a time: the cancellation gate counts vacask processes, and another class's run would be one
public sealed class VacaskRunnerTests(ITestOutputHelper output)
{
    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "circuitRF.slnx"))) dir = dir.Parent;
        return dir!.FullName;
    }

    private static string Raw(string name) => Path.Combine(Root(), "testdata", "vacask", "raw", name);

    private static (Library Lib, TestBench Tb, ElaboratedNetlist Nl) Read(string cnl)
    {
        VacaskLocator.Ensure();
        var (lib, tb) = new CnlReader().Read(cnl);
        return (lib, tb, new Elaborator(lib).Elaborate(tb));
    }

    // ── gate 1: against VACASK ───────────────────────────────────────────

    private const string TwoPort = """
        Port:P1 a 0 Num=1 Z=50
        Term:P2 b 0 Num=2 Z=75
        L:L1 a m L=2n
        R:R1 m b R=3
        C:C1 b 0 C=1p
        C:C2 a 0 C=0.3p
        analysis SP1 type=sparam start=1 stop=4 npts=7 Unit=GHz
        """;

    /// <summary>A lumped two-port: native against VACASK's <c>acsp</c>, the complex VSWR between the two reflections at every port
    /// (1.000 is the same impedance), and |ΔS| beside it, which also sees S21 and S12.</summary>
    [VacaskFact]
    public void Live_SParameters_NativeAgainstAcsp()
    {
        var (_, tb, nl) = Read(TwoPort);
        var spa = tb.Analyses.OfType<SParameterAnalysis>().Single();
        var native = SParameterEngine.Run(nl, spa.Expand(nl.ResolvedGlobals, nl.GlobalsWithExplicitUnit));
        var (_, tbV, nlV) = Read(TwoPort.Replace("Unit=GHz", "Unit=GHz Solver=vacask"));
        var vac = VacaskRunner.RunSParam(tbV.Analyses.OfType<SParameterAnalysis>().Single(), nlV, null);

        Assert.Equal(native["S"].Axes[0].Values, vac["S"].Axes[0].Values);
        Assert.Equal(native["S"].Axes.Select(a => a.Values.Length), vac["S"].Axes.Select(a => a.Values.Length));
        var sn = native["S"].ComplexValues; var sv = vac["S"].ComplexValues;
        int nf = native["S"].Axes[0].Values.Length;
        double worstVswr = 1, worstDs = 0;
        for (int f = 0; f < nf; f++)
            for (int i = 0; i < 2; i++)
                for (int j = 0; j < 2; j++)
                {
                    var a = sn[(f * 2 + i) * 2 + j]; var b = sv[(f * 2 + i) * 2 + j];
                    worstDs = Math.Max(worstDs, (a - b).Magnitude);
                    if (i == j) worstVswr = Math.Max(worstVswr, RfHelpers.VswrFromGamma(a, b));
                }
        output.WriteLine($"native vs acsp: worst reflection VSWR {worstVswr:F9}, worst |ΔS| {worstDs:E2}");
        Assert.True(worstVswr < 1.0001, $"VSWR {worstVswr}");
        Assert.True(worstDs < 1e-6, $"|ΔS| {worstDs:E2}");
        Assert.Equal(native["Z0"].ComplexValues.Select(z => z.Real), vac["Z0"].ComplexValues.Select(z => z.Real));
        Assert.Contains(VacaskRunner.Provenance(vac), l => l.StartsWith("Vacask.Version = "));
    }

    private const string Rc = """
        V_Pulse:VS in 0 V1=0 V2=1 Delay=0.1u Rise=1n Fall=1n Width=10u Period=40u
        R:R1 in out R=1 kOhm
        C:C1 out 0 C=1 nF
        IProbe:IP1 out x
        R:R2 x 0 R=1 MOhm
        analysis TR1 type=tran Stop=5u Step=10n RelTol=1e-5
        """;

    /// <summary>A 1 F capacitor averaging a supply, as op-amp macromodels have one: VACASK aborts the first step on the rounding of its charge, so the
    /// run is made again without the residual check, and says so.</summary>
    [VacaskFact]
    public void Live_AOneFaradCapacitor_IsRunAgainWithoutTheResidualCheck()
    {
        const string cnl = """
            Vdc:VCC vcc 0 Vdc=5
            V_Pulse:VS in 0 V1=0 V2=1 Delay=0 Rise=1n Fall=1n Width=500n Period=4u
            R:R1 vcc m R=1 MOhm
            R:R2 m 0 R=1 MOhm
            C:C1 m 0 C=1
            VCVS:E1 mid 0 m 0 E=1
            R:R3 in out R=1 kOhm
            C:C2 out mid C=1 pF
            analysis TR1 type=tran Solver=vacask Stop=2u Step=20n
            """;
        var (_, tb, nl) = Read(cnl);
        var p = TransientRunner.Resolve(tb.Analyses.OfType<TransientAnalysis>().Single(), nl.ResolvedGlobals);
        var theirs = TransientRunner.Run(p, nl, AnalysisSettings.Default.WithRunFiles(null, "f", "test"));
        Assert.Contains(nl.Notes, n => n.Contains("nr_residualcheck=0"));
        var ours = Tran(cnl.Replace("Solver=vacask ", ""), "native", null);
        foreach (string net in new[] { "out", "mid" })
            Assert.All(Net(theirs, net).Zip(Net(ours, net)), v => Assert.Equal(v.Second, v.First, 2e-3));
    }

    private const string Rlc = """
        V_Pulse:VS in 0 V1=0 V2=1 Delay=0.1u Rise=2n Fall=2n Width=10u Period=40u
        R:R1 in a R=20
        L:L1 a out L=1u
        C:C1 out 0 C=1n
        R:R2 out 0 R=10 kOhm
        analysis TR1 type=tran Stop=2u Step=5n RelTol=1e-5
        """;

    private static DataSet Tran(string cnl, string solver, string? dir)
    {
        var (_, tb, nl) = Read(cnl.Replace("type=tran ", $"type=tran Solver={solver} "));
        var p = TransientRunner.Resolve(tb.Analyses.OfType<TransientAnalysis>().Single(), nl.ResolvedGlobals);
        return TransientRunner.Run(p, nl, AnalysisSettings.Default.WithRunFiles(dir, "rc", "test"));
    }

    private static double[] Net(DataSet ds, string net)
    {
        var v = ds["V"];
        int n = Array.IndexOf(v.Axes[1].Labels!.ToArray(), net);
        Assert.True(n >= 0, $"net {net} not recorded");
        int nn = v.Axes[1].Values.Length;
        return [.. Enumerable.Range(0, v.Axes[0].Values.Length).Select(k => v.RealValues[k * nn + n])];
    }

    /// <summary>An RC and an RLC transient against VACASK's <c>tran</c>, on the output grid: the same axes and cubes, and each net
    /// within 2e-3 of the swing of the native run (two adaptive steppers about a 1–2 ns edge).</summary>
    [VacaskFact]
    public void Live_Transients_NativeAgainstTran()
    {
        string dir = Path.Combine(Path.GetTempPath(), "crf-vacask-" + Guid.NewGuid().ToString("N"));
        try
        {
            foreach (var (name, cnl, nets) in new[] { ("RC", Rc, new[] { "in", "out" }), ("RLC", Rlc, new[] { "a", "out" }) })
            {
                var nat = Tran(cnl, "native", null);
                var vac = Tran(cnl, "vacask", dir);
                Assert.Equal(nat["V"].Axes[0].Values, vac["V"].Axes[0].Values);
                Assert.Equal(nat["V"].Axes[1].Labels, vac["V"].Axes[1].Labels);
                foreach (string cube in new[] { "I", "P", "Vprobe", "OP.V", "Tran.AcceptedSteps" })
                    Assert.Equal(nat.Contains(cube), vac.Contains(cube));
                foreach (string net in nets)
                {
                    var a = Net(nat, net); var b = Net(vac, net);
                    double swing = a.Max() - a.Min(), worst = a.Zip(b, (x, y) => Math.Abs(x - y)).Max();
                    output.WriteLine($"{name} {net}: worst |native - VACASK| {worst:E2} V of a {swing:F3} V swing");
                    Assert.True(worst < 2e-3 * Math.Max(swing, 1e-3), $"{name} {net}: {worst:E2} V");
                }
                var prov = VacaskRunner.Provenance(vac);
                Assert.True(File.Exists(prov.Single(l => l.StartsWith("Vacask.Deck = "))["Vacask.Deck = ".Length..]));
            }
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    /// <summary>What the native run says and VACASK's own reading of the same line would not: a tone is its DC value in an operating point, and a
    /// whole number in an expression is a real (<c>1/2</c> is 0 in the Verilog-A VACASK makes of it, and 3e9 is past its integers).</summary>
    [VacaskFact]
    public void Live_DcOfADrivenBench_AndWholeNumbersInExpressions_NativeAgainstVacask()
    {
        const string bench = "V_1Tone:V1 t 0 Freq=1e9 V=1 Vdc=0.5\nP1Tone:P1 p 0 Num=1 Z=50 Pavl=10 Freq=1e9\nV_Pulse:V2 q 0 V1=1 V2=2 Width=1n Period=2n Dc=0.4\n"
                           + "R:R1 t d R=100\nDiode:D1 d 0 Is=1e-14 N=1\nR:R2 p 0 R=50\nR:R3 q 0 R=50\nanalysis DC1 type=dc";
        var (_, tb, nl) = Read(bench);
        var n = NonlinearDcEngine.Run(nl);
        var (_, _, nl2) = Read(bench);
        var v = VacaskRunner.SolveDc(tb.Analyses.OfType<DcAnalysis>().Single(), nl2, null, null, out _);
        foreach (string net in new[] { "t", "p", "q", "d" })
        {
            Assert.True(nl.Nodes.TryGetIndex(net, out int k));
            Assert.Equal(n.NodeVoltages[k - 1], v.NodeVoltages[k - 1], 1e-4);
        }

        const string expr = "Vdc:V1 a 0 Vdc=1.5\nR:Ra a 0 R=50\nSDD:X1 e 0 a 0 I[1,0]=_v1-1/2*_v2+if(_v2>1,3,0)/2 I[2,0]=0\nSDD:X2 f 0 a 0 I[1,0]=_v1-3000000000*_v2/6000000000 I[2,0]=0\n"
                          + "analysis TR1 type=tran Stop=1n Step=0.5n";
        var nat = Tran(expr, "native", null);
        var vac = Tran(expr, "vacask", null);
        foreach (string net in new[] { "e", "f" }) Assert.Equal(Net(nat, net)[^1], Net(vac, net)[^1], 1e-6);
        Assert.Equal(-0.75, Net(vac, "e")[^1], 1e-6);
    }

    /// <summary>A diode's and a BJT's operating point against VACASK's <c>op</c>. The two programs use slightly different physical
    /// constants, so a 0.66 V junction differs by about 2e-5 V: within 1e-4 V (measured, <c>src/Engine/RESOLVED.md</c>).</summary>
    [VacaskFact]
    public void Live_OperatingPoints_NativeAgainstOp()
    {
        foreach (var cnl in new[]
                 {
                     "Vdc:V1 a 0 Vdc=1\nR:R1 a b R=1 kOhm\nDiode:D1 b 0 Is=1e-14 N=1.05\nanalysis DC1 type=dc",
                     "Vdc:V1 a 0 Vdc=3\nR:R1 a c R=1 kOhm\nVdc:V2 bb 0 Vdc=0.7\nR:R2 bb b R=10\nBJT_NPN:Q1 c b 0 Is=1e-16 Bf=100\nanalysis DC1 type=dc",
                 })
        {
            var (_, tb, nl) = Read(cnl);
            var nat = DcResultPacker.Pack(NonlinearDcEngine.Run(nl), nl);
            var (_, tbV, nlV) = Read(cnl + " Solver=vacask");
            var vac = VacaskRunner.RunDc(tbV.Analyses.OfType<DcAnalysis>().Single(), nlV, null);
            Assert.Equal(nat["V"].Axes[0].Labels, vac["V"].Axes[0].Labels);
            // the nets a deck has: the elaborator's own internal nodes (a device's series resistances, `__bjt_Q1_ci`) are inside
            // VACASK's model, which does not report them
            var names = nat["V"].Axes[0].Labels!;
            double worst = Enumerable.Range(0, names.Length).Where(k => !names[k].StartsWith("__"))
                .Max(k => Math.Abs(nat["V"].RealValues[k] - vac["V"].RealValues[k]));
            output.WriteLine($"op: worst node |native - VACASK| {worst:E2} V");
            Assert.True(worst < 1e-4, $"{worst:E2} V");
        }
    }

    /// <summary>A sweep around a VACASK analysis runs one VACASK process per point, each on that point's own netlist.</summary>
    [VacaskFact]
    public void Live_ASweepAroundAVacaskAnalysis_RunsOneProcessPerPoint()
    {
        const string bench = "Rv = 1000\nVdc:V1 a 0 Vdc=1\nR:R1 a b R=Rv\nR:R2 b 0 R=1 kOhm\nanalysis DC1 type=dc Solver=vacask\n"
                           + "analysis SW1 type=sweep Var=Rv Start=1000 Stop=3000 Step=1000 Inner=DC1\n";
        VacaskLocator.Ensure();
        var (lib, tb) = new CnlReader().Read(bench);
        var sweep = tb.Analyses.OfType<ParametricSweepAnalysis>().Single();
        var ds = ParametricSweepEngine.Run(sweep, lib, tb, null, baseDirectory: null);
        var v = ds["V"];
        int bIdx = Array.IndexOf(v.Axes[^1].Labels!.ToArray(), "b");
        var vb = Enumerable.Range(0, 3).Select(k => v.RealValues[k * v.Axes[^1].Values.Length + bIdx]).ToArray();
        // b = 1 V · 1k / (Rv + 1k)
        Assert.Equal([0.5, 1.0 / 3, 0.25], vb, new DoubleComparer(1e-9));
    }

    private sealed class DoubleComparer(double tol) : IEqualityComparer<double>
    {
        public bool Equals(double x, double y) => Math.Abs(x - y) <= tol;
        public int GetHashCode(double d) => 0;
    }

    // ── gate 4: cancel ───────────────────────────────────────────────────

    [VacaskFact]
    public async Task Live_CancelLeavesNoProcessAndNoResult()
    {
        string dir = Path.Combine(Path.GetTempPath(), "crf-vacask-" + Guid.NewGuid().ToString("N"));
        int before = Process.GetProcessesByName("vacask").Length;
        using var cts = new CancellationTokenSource();
        var control = new RunControl { Token = cts.Token };
        string longRun = Rc.Replace("Stop=5u Step=10n RelTol=1e-5", "Stop=1 Step=1n MaxStep=1n");
        var run = Task.Run(() =>
        {
            var (_, tb, nl) = Read(longRun.Replace("type=tran ", "type=tran Solver=vacask "));
            var p = TransientRunner.Resolve(tb.Analyses.OfType<TransientAnalysis>().Single(), nl.ResolvedGlobals);
            return TransientRunner.Run(p, nl, AnalysisSettings.Default.WithRunFiles(dir, "rc", "test"), control);
        });
        await Task.Delay(1500);
        Assert.False(run.IsCompleted, "the long run finished before it was cancelled");
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        await Task.Delay(300);
        Assert.Equal(before, Process.GetProcessesByName("vacask").Length);
        try { Directory.Delete(dir, true); } catch (IOException) { }
    }

    // ── gate 2: the rawfile ──────────────────────────────────────────────

    /// <summary>A VACASK binary rawfile and an ASCII one of the same run read to identical vectors: a real transient, and a complex
    /// S-parameter sweep.</summary>
    [Theory]
    [InlineData("passives")]
    [InlineData("sparam")]
    public void Gate2_ABinaryAndAnAsciiRawfile_OfTheSameRun_ReadToTheSameCubes(string name)
    {
        var bin = RawFileReader.Read(Raw($"{name}.binary.raw")).Single();
        var asc = RawFileReader.Read(Raw($"{name}.ascii.raw")).Single();
        Assert.Equal(bin.IsComplex, asc.IsComplex);
        Assert.Equal(name == "sparam", bin.IsComplex);
        Assert.Equal(bin.Points, asc.Points);
        Assert.Equal(bin.Variables.Select(v => v.Name), asc.Variables.Select(v => v.Name));
        for (int v = 0; v < bin.Variables.Count; v++)
            for (int p = 0; p < bin.Points; p++)
            {
                var (a, b) = bin.IsComplex ? (bin.Complex![v][p], asc.Complex![v][p]) : (new Complex(bin.Real![v][p], 0), new Complex(asc.Real![v][p], 0));
                // ASCII holds 16 significant digits; the binary is exact
                Assert.True((a - b).Magnitude <= 1e-14 * Math.Max(1, a.Magnitude), $"{bin.Variables[v].Name} point {p}: {a} vs {b}");
            }
        Assert.Contains(bin.Variables, v => v.Name is "time" or "frequency");
    }

    // ── gate 3: the row ──────────────────────────────────────────────────

    private static void Stub(NgspiceProgram? ng, VacaskProgram? vk) { NgspiceAvailability.Set(ng); VacaskAvailability.Set(vk); }

    private static readonly VacaskProgram Found = new("/opt/vacask/bin/vacask", "0.3.4", null);

    /// <summary>With discovery finding nothing the three cards have no Solver row at all; with VACASK found it appears, enabled, on
    /// DC, S-parameters and transient, without reopening a card.</summary>
    [Fact]
    public void Gate3_TheRowAppearsOnlyWhereASolverIsFound()
    {
        try
        {
            Stub(null, null);
            var tran = TranBodyViewModel.FromAnalysis(new TransientAnalysis("TR1") { StopExpr = "1u" });
            var sp = SpBodyViewModel.FromAnalysis(new SParameterAnalysis("SP1", new FrequencySpec("1", "2", 2, SweepKind.Linear, "GHz", "GHz")), new CircuitRF.Design.Schematic.SchematicEditModel());
            var dc = new SolverRowViewModel(Analysis.SolverNgspice, Analysis.SolverVacask);
            Assert.False(tran.SolverRow.IsVisible);
            Assert.False(sp.SolverRow.IsVisible);
            Assert.False(dc.IsVisible);
            Assert.Equal(["native"], tran.SolverRow.Choices.Select(c => c.Key));

            Stub(null, Found);
            Assert.True(tran.SolverRow.IsVisible);
            Assert.True(sp.SolverRow.IsVisible);
            Assert.True(dc.IsVisible);
            Assert.Equal(["native", "vacask"], tran.SolverRow.Choices.Select(c => c.Key));
            Assert.Equal(["native", "vacask"], sp.SolverRow.Choices.Select(c => c.Key));
            var vk = tran.SolverRow.Choices.Single(c => c.Key == "vacask");
            Assert.True(vk.IsEnabled);
            Assert.Equal("vacask 0.3.4", vk.Label.Replace("VACASK", "vacask"));
            Assert.Contains("/opt/vacask/bin/vacask", vk.Tooltip);

            // ngspice runs a transient, S-parameters and DC, and no harmonic balance
            Stub(new NgspiceProgram("/opt/ngspice/bin/ngspice", "47"), null);
            Assert.True(tran.SolverRow.IsVisible);
            Assert.Equal(["native", "ngspice"], tran.SolverRow.Choices.Select(c => c.Key));
            Assert.Equal(["native", "ngspice"], sp.SolverRow.Choices.Select(c => c.Key));
            Assert.Equal(["native", "ngspice"], dc.Choices.Select(c => c.Key));
            Assert.False(new HbBodyViewModel(new CircuitRF.Design.Schematic.SchematicEditModel()).SolverRow.IsVisible);

            // uninstalling takes the row away again
            Stub(null, null);
            Assert.False(tran.SolverRow.IsVisible);
        }
        finally { Stub(null, null); }
    }

    /// <summary>A bench naming VACASK with none found: the row shown, the value kept (not rewritten to native), greyed, with the
    /// note and the install verb — and its run refused, never run native.</summary>
    [Fact]
    public void Gate3_ABenchNamingVacaskWithNoneFound_ShowsTheDisabledRow_AndItsRunIsRefused()
    {
        try
        {
            Stub(null, null);
            var tran = TranBodyViewModel.FromAnalysis(new TransientAnalysis("TR1") { StopExpr = "1u", Solver = Analysis.SolverVacask });
            var row = tran.SolverRow;
            Assert.True(row.IsVisible);
            Assert.True(row.Greyed);
            Assert.Equal("vacask", row.Selected);
            Assert.Equal("vacask", tran.BuildAnalysis("TR1", true).Solver);
            Assert.Contains("Settings ▸ Solvers", row.Note);
            Assert.Contains("circuitrf solver install vacask", row.NoteTip);
            Assert.False(row.Choices.Single(c => c.Key == "vacask").IsEnabled);

            using (VacaskRunner.Override(() => null))
            {
                var (_, tb, nl) = Read("Vdc:V1 a 0 Vdc=1\nR:R1 a 0 R=1\nanalysis DC1 type=dc Solver=vacask");
                var ex = Assert.Throws<VacaskRefusedException>(() => VacaskRunner.RunDc(tb.Analyses.OfType<DcAnalysis>().Single(), nl, null));
                Assert.Contains(VacaskRunner.InstallVerb, ex.Message);
                Assert.Contains("does not fall back", ex.Message);
            }

            Stub(null, Found);   // found while the card is open: the row follows, no reopening
            Assert.False(row.Greyed);
            Assert.Equal("", row.Note);
            Assert.True(row.Choices.Single(c => c.Key == "vacask").IsEnabled);
        }
        finally { Stub(null, null); }
    }

    // ── the key ──────────────────────────────────────────────────────────

    [Fact]
    public void TheKey_IsReadWrittenAndKept_OnDcSparamAndTransient()
    {
        const string cnl = "Vdc:V1 a 0 Vdc=1\nR:R1 a 0 R=1\nPort:P1 a 0 Num=1\nanalysis DC1 type=dc Solver=vacask\n"
                         + "analysis SP1 type=sparam start=1 stop=2 npts=2 Unit=GHz Solver=vacask\nanalysis TR1 type=tran Stop=1n Solver=vacask\n";
        var (lib, tb) = new CnlReader().Read(cnl);
        Assert.All(tb.Analyses, a => Assert.Equal("vacask", Analysis.SolverOf(a)));
        var (_, again) = new CnlReader().Read(CnlWriter.Write(tb, lib, "h"));
        Assert.All(again.Analyses, a => Assert.Equal("vacask", Analysis.SolverOf(a)));
        // absent means native, and writes nothing
        var (lib0, tb0) = new CnlReader().Read(cnl.Replace(" Solver=vacask", ""));
        Assert.All(tb0.Analyses, a => Assert.Equal("native", Analysis.SolverOf(a)));
        Assert.DoesNotContain("Solver", CnlWriter.Write(tb0, lib0, "h"));
        // the .csch's own analysis record carries it too
        var dto = CircuitRF.Design.Schematic.AnalysisSerialization.Serialize(tb.Analyses, []);
        var back = CircuitRF.Design.Schematic.AnalysisSerialization.Deserialize(dto);
        Assert.All(back.Analyses, a => Assert.Equal("vacask", Analysis.SolverOf(a)));
    }

    [Fact]
    public void ASolverTheTypeCannotUse_IsRefusedByName_AndNeverRunNative()
    {
        var (_, tb, nl) = Read("Port:P1 a 0 Num=1\nR:R1 a 0 R=50\nanalysis HB1 type=hb Tone=1 GHz MaxHarm=3 Solver=ngspice\n");
        var hb = tb.Analyses.Single();
        Assert.Contains("Solver must be native or vacask, not 'ngspice'", Analysis.SolverRefusal(hb));
        Assert.Contains("HB1", Analysis.SolverRefusal(hb));
        Assert.Null(Analysis.SolverRefusal(new TransientAnalysis("T") { Solver = "ngspice" }));
        Assert.NotNull(Analysis.SolverRefusal(new DcAnalysis("D") { Solver = "spice" }));
    }
}
