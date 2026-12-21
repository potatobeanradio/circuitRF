using System;
using System.Linq;
using System.Numerics;
using CircuitRF.Core.Design;
using CircuitRF.Core.Devices;
using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Netlist;
using CircuitRF.Engine;
using CircuitRF.Engine.Transient;
using RfCore.Data;
using Xunit;

namespace CircuitRF.Ui.Tests;

/// <summary>
/// brief S2L-3 R-s2l3-1, R-s2l3-3: the current-controlled sources against closed forms. Both two-ports sense port 1's current through an <c>IProbe</c> that
/// shorts it to ground, so the control current is the whole Norton current of an incident wave, I = 2·a/√Z0, and every S-parameter is known exactly.
/// </summary>
[Xunit.Collection("VACASK live")]   // the VACASK classes run one at a time
public sealed class CurrentControlledSourceTests
{
    private static DataSet SParams(string circuit)
    {
        var (lib, tb) = new CnlReader().Read(circuit + "\nanalysis SP1 type=sparam start=1 stop=3 npts=3 Unit=GHz\n");
        var nl = new Elaborator(lib).Elaborate(tb);
        return SParameterEngine.Run(nl, tb.Analyses.OfType<SParameterAnalysis>().Single().Expand(nl.ResolvedGlobals));
    }

    private static Complex S(DataSet ds, int f, int i, int j) => ds["S"].ComplexValues[(f * 2 + i) * 2 + j];

    /// <summary>CCCS: port 1 is shorted by the probe, so S11 = −1 and V(out) = −Z0·F·I with I = 2a/√Z0, giving S21 = −2F; the open output makes S22 = +1.</summary>
    [Theory]
    [InlineData(0.25)]
    [InlineData(-3.0)]
    public void Cccs_TwoPort_MatchesItsClosedForm(double f)
    {
        var ds = SParams($"""
            Port:P1 in 0 Num=1 Z=50
            IProbe:IP1 in 0
            CCCS:F1 out 0 F={f} Probe="IP1"
            Port:P2 out 0 Num=2 Z=50
            """);
        for (int k = 0; k < 3; k++)
        {
            Assert.True((S(ds, k, 0, 0) - (-1)).Magnitude < 1e-9, $"S11 {S(ds, k, 0, 0)}");
            Assert.True((S(ds, k, 1, 0) - (-2 * f)).Magnitude < 1e-9, $"S21 {S(ds, k, 1, 0)}");
            Assert.True(S(ds, k, 0, 1).Magnitude < 1e-9, $"S12 {S(ds, k, 0, 1)}");
            Assert.True((S(ds, k, 1, 1) - 1).Magnitude < 1e-9, $"S22 {S(ds, k, 1, 1)}");
        }
    }

    /// <summary>CCVS: V(out) = H·I forces port 2's voltage, so S21 = 2H/Z0 and, with the voltage pinned, S22 = −1 and S12 = 0.</summary>
    [Theory]
    [InlineData(10.0)]
    [InlineData(-75.0)]
    public void Ccvs_TwoPort_MatchesItsClosedForm(double h)
    {
        var ds = SParams($"""
            Port:P1 in 0 Num=1 Z=50
            IProbe:IP1 in 0
            CCVS:H1 out 0 H={h} Probe="IP1"
            Port:P2 out 0 Num=2 Z=50
            """);
        for (int k = 0; k < 3; k++)
        {
            Assert.True((S(ds, k, 0, 0) - (-1)).Magnitude < 1e-9, $"S11 {S(ds, k, 0, 0)}");
            Assert.True((S(ds, k, 1, 0) - (2 * h / 50)).Magnitude < 1e-9, $"S21 {S(ds, k, 1, 0)}");
            Assert.True(S(ds, k, 0, 1).Magnitude < 1e-9, $"S12 {S(ds, k, 0, 1)}");
            Assert.True((S(ds, k, 1, 1) - (-1)).Magnitude < 1e-9, $"S22 {S(ds, k, 1, 1)}");
        }
    }

    /// <summary>The source is stamped after its probe whatever order the netlist is written in: the same S-parameters with the source written first.</summary>
    [Fact]
    public void ASourceWrittenBeforeItsProbe_StampsTheSame()
    {
        var after = SParams("Port:P1 in 0 Num=1 Z=50\nIProbe:IP1 in 0\nCCCS:F1 out 0 F=0.5 Probe=\"IP1\"\nPort:P2 out 0 Num=2 Z=50");
        var before = SParams("Port:P1 in 0 Num=1 Z=50\nCCCS:F1 out 0 F=0.5 Probe=\"IP1\"\nIProbe:IP1 in 0\nPort:P2 out 0 Num=2 Z=50");
        Assert.True((S(after, 1, 1, 0) - S(before, 1, 1, 0)).Magnitude < 1e-12);
        Assert.True((S(before, 1, 1, 0) - (-1.0)).Magnitude < 1e-9);
    }

    [Theory]
    [InlineData("CCCS:F1 out 0 F=1 Probe=\"IPX\"", "not in the circuit")]
    [InlineData("CCCS:F1 out 0 F=1 Probe=\"R1\"", "is a R, not an IProbe")]
    [InlineData("CCCS:F1 out 0 F=1", "Probe names the IProbe")]
    [InlineData("CCVS:H1 out 0 H=1 Probe=\"IPX\"", "not in the circuit")]
    public void AMissingOrNonProbeControl_IsRefusedByNameAtElaboration(string source, string expected)
    {
        var (lib, tb) = new CnlReader().Read("R:R1 in 0 R=50\nIProbe:IP1 in x\nR:R2 x 0 R=1\n" + source + "\nR:RL out 0 R=50\n");
        var ex = Assert.Throws<InvalidOperationException>(() => new Elaborator(lib).Elaborate(tb));
        Assert.Contains(expected, ex.Message);
        Assert.Contains("F1".Length > 0 && source.StartsWith("CCCS") ? "F1" : "H1", ex.Message);
    }

    [Theory]
    [InlineData("CCCS:F1 out 0 H=2 Probe=\"IP1\"", "'H' is not one of its parameters; its gain is F")]
    [InlineData("CCVS:H1 out 0 F=2 Probe=\"IP1\"", "'F' is not one of its parameters; its gain is H")]
    public void TheOtherSourcesGainKey_IsRefused(string source, string expected)
    {
        var (lib, tb) = new CnlReader().Read("IProbe:IP1 in x\nR:R1 x 0 R=1\n" + source + "\nR:RL out 0 R=50\n");
        var ex = Assert.ThrowsAny<Exception>(() => new Elaborator(lib).Elaborate(tb));
        Assert.Contains(expected, ex.Message);
    }

    private static (double[] T, double[] V) Tran(string circuit, string net)
    {
        var (lib, tb) = new CnlReader().Read(circuit);
        var nl = new Elaborator(lib).Elaborate(tb);
        var p = TransientRunner.Resolve(tb.Analyses.OfType<TransientAnalysis>().Single(), nl.ResolvedGlobals);
        var ds = TransientRunner.Run(p, nl, AnalysisSettings.Default);
        var v = ds["V"];
        int n = Array.IndexOf(v.Axes[1].Labels!.ToArray(), net), nn = v.Axes[1].Values.Length;
        return (v.Axes[0].Values, Enumerable.Range(0, v.Axes[0].Values.Length).Select(k => v.RealValues[k * nn + n]).ToArray());
    }

    /// <summary>
    /// A transient against the answer in closed form. The probe's current is V(t)/R1, a ramp to 1 V in 1 ns, then flat. CCVS into nothing else:
    /// V(out) = H·V(t)/R1 at every output point, algebraic, so exact to the solver's own tolerance. CCCS into R2 ∥ C: V(out) = −F·R2·I0·(1 − e^(−t/R2C))
    /// once the ramp is over, to the step's accuracy (the ramp is 1 ns of a 100 ns run; the closed form is the response to the ramp itself).
    /// </summary>
    [Fact]
    public void Transient_AgainstTheAnalyticAnswer()
    {
        const string source = "V_Pulse:VS in 0 V1=0 V2=1 Delay=0 Rise=1n Fall=1n Width=1 Period=2\nR:R1 in a R=100\nIProbe:IP1 a 0\n";
        var (t, v) = Tran(source + "CCVS:H1 out 0 H=250 Probe=\"IP1\"\nR:RL out 0 R=1 MOhm\nanalysis TR1 type=tran Stop=5n Step=0.05n RelTol=1e-6\n", "out");
        double worst = 0;
        for (int k = 0; k < t.Length; k++) worst = Math.Max(worst, Math.Abs(v[k] - 250 * Math.Min(1, t[k] / 1e-9) / 100));
        Assert.True(worst < 1e-9, $"CCVS: worst |V - H·I| {worst:E2} V");

        // CCCS into R2 and C: the exact response to a unit ramp of the current I(t) = I0·min(1, t/Tr), I0 = 10 mA, F = 3, R2 = 200 Ω, C = 20 pF (τ = 4 ns)
        const double i0 = 0.01, f = 3, r2 = 200, c = 20e-12, tau = r2 * c, tr = 1e-9;
        var (t2, v2) = Tran(source + $"CCCS:F1 out 0 F={f} Probe=\"IP1\"\nR:R2 out 0 R={r2}\nC:C1 out 0 C={c}\nanalysis TR1 type=tran Stop=30n Step=0.1n RelTol=1e-6\n", "out");
        // unit-ramp response of an RC driven by −F·I: v = −F·R2·I0 · [ t/Tr − τ/Tr·(1 − e^(−t/τ)) ] during the ramp, then the step's remainder
        double Exact(double tt)
        {
            double ramp(double x) => x <= 0 ? 0 : x - tau * (1 - Math.Exp(-x / tau));
            return -f * r2 * i0 / tr * (ramp(tt) - ramp(tt - tr));
        }
        double worst2 = 0, swing = Math.Abs(Exact(30e-9));
        for (int k = 0; k < t2.Length; k++) worst2 = Math.Max(worst2, Math.Abs(v2[k] - Exact(t2[k])));
        Assert.True(worst2 < 2e-3 * swing, $"CCCS: worst |V - exact| {worst2:E2} V of a {swing:F3} V swing");
    }

    private const string ProbedBench = "V_Pulse:VS in 0 V1=0 V2=1 Delay=0 Rise=1n Fall=1n Width=1 Period=2\nR:R1 in a R=100\nIProbe:IP1 a 0\n";

    /// <summary>The same two sources on ngspice's F and H: the native transient against ngspice's, at every output point. The pulse's corner is at 1 ns, on the
    /// 0.1 ns output grid, which a resample that read a point a rounding error above a recorded one as past the end of the record turned into the final value.</summary>
    [CircuitRF.Ui.Tests.Transient.NgspiceFact]
    public void Live_Ngspice_AgreesWithTheNativeTransient()
    {
        foreach (var (line, tag) in new[] { ("CCVS:H1 out 0 H=250 Probe=\"IP1\"\nR:RL out 0 R=1 MOhm", "CCVS"), ("CCCS:F1 out 0 F=3 Probe=\"IP1\"\nR:R2 out 0 R=200\nC:C1 out 0 C=20 pF", "CCCS") })
        {
            string tran = "analysis TR1 type=tran Stop=20n Step=0.1n RelTol=1e-6";
            var (t, v) = Tran(ProbedBench + line + "\n" + tran + "\n", "out");
            var (tn, vn) = Tran(ProbedBench + line + "\n" + tran + " Solver=ngspice\n", "out");
            Assert.Equal(t, tn);
            double swing = v.Max() - v.Min(), worst = v.Zip(vn, (a, b) => Math.Abs(a - b)).Max();
            Assert.True(worst < 2e-3 * Math.Max(swing, 1e-6), $"{tag}: worst |native - ngspice| {worst:E2} V of a {swing:F3} V swing");
        }
    }

    /// <summary>The same two-ports on VACASK's cccs and ccvs: S21 and S22 against the native engine's, and both against the closed form.</summary>
    [CircuitRF.Ui.Tests.Vacask.VacaskFact]
    public void Live_Vacask_AgreesWithTheClosedForm()
    {
        CircuitRF.Design.Circuit.VacaskLocator.Ensure();
        foreach (var (src, s21, s22) in new[] { ("CCCS:F1 out 0 F=0.25 Probe=\"IP1\"", -0.5, 1.0), ("CCVS:H1 out 0 H=10 Probe=\"IP1\"", 0.4, -1.0) })
        {
            string bench = $"Port:P1 in 0 Num=1 Z=50\nIProbe:IP1 in 0\n{src}\nPort:P2 out 0 Num=2 Z=50\n";
            var (lib, tb) = new CnlReader().Read(bench + "analysis SP1 type=sparam start=1 stop=3 npts=3 Unit=GHz Solver=vacask\n");
            var nl = new Elaborator(lib).Elaborate(tb);
            var ds = CircuitRF.Engine.Vacask.VacaskRunner.RunSParam(tb.Analyses.OfType<SParameterAnalysis>().Single(), nl, null);
            for (int k = 0; k < 3; k++)
            {
                Assert.True((S(ds, k, 1, 0) - s21).Magnitude < 1e-6, $"{src}: S21 {S(ds, k, 1, 0)}");
                Assert.True((S(ds, k, 1, 1) - s22).Magnitude < 1e-6, $"{src}: S22 {S(ds, k, 1, 1)}");
                Assert.True((S(ds, k, 0, 0) - (-1)).Magnitude < 1e-6, $"{src}: S11 {S(ds, k, 0, 0)}");
            }
        }
    }

    /// <summary>The same sources in DC and in harmonic balance: V(out) = −F·R2·I for the CCCS and H·I for the CCVS, with I the probe's current.</summary>
    [Fact]
    public void DcAndHarmonicBalance_AgreeWithTheClosedForm()
    {
        const string bench = "Vdc:V1 in 0 Vdc=2\nR:R1 in a R=100\nIProbe:IP1 a 0\n";   // I = 20 mA
        var (lib, tb) = new CnlReader().Read(bench + "CCCS:F1 out 0 F=3 Probe=\"IP1\"\nR:R2 out 0 R=200\nCCVS:H1 o2 0 H=50 Probe=\"IP1\"\nR:R3 o2 0 R=1 kOhm\n");
        var nl = new Elaborator(lib).Elaborate(tb);
        var dc = CircuitRF.Engine.NonlinearDcEngine.Run(nl, null);
        double V(string net) => dc.NodeVoltages[nl.Nodes.GetOrAssign(net) - 1];
        // the DC engine's own gmin (1e-12 S) is the last digits
        Assert.True(Math.Abs(V("out") - (-3 * 200 * 0.02)) < 1e-8, $"DC V(out) {V("out")}");
        Assert.True(Math.Abs(V("o2") - 50 * 0.02) < 1e-8, $"DC V(o2) {V("o2")}");

        // harmonic balance: a 1 GHz tone of 1 V behind the same network, phasors at the fundamental
        string hb = "V_1Tone:V1 in 0 Freq=1 GHz V=1\nR:R1 in a R=100\nIProbe:IP1 a 0\nCCCS:F1 out 0 F=3 Probe=\"IP1\"\nR:R2 out 0 R=200\nCCVS:H1 o2 0 H=50 Probe=\"IP1\"\nR:R3 o2 0 R=1 kOhm\n"
                  + "analysis HB1 type=hb Tone=1e9 MaxHarm=3\n";
        var (lib2, tb2) = new CnlReader().Read(hb);
        var nl2 = new Elaborator(lib2).Elaborate(tb2);
        var ds = CircuitRF.Design.Circuit.HbCircuitRun.Solve(lib2, tb2, nl2, tb2.Analyses.OfType<HarmonicBalanceAnalysis>().Single(),
                                                             CircuitRF.Design.Circuit.HbCircuitRun.Settings(), null).Data;
        var v = ds["V"]; int m = v.Axes[1].Length; var labels = v.Axes[0].Labels!.ToArray();
        Complex Phasor(string net) => v.ComplexValues[Array.IndexOf(labels, net) * m + 1];
        Assert.True((Phasor("out") - (-3 * 200 * 0.01)).Magnitude < 1e-7, $"HB V(out) {Phasor("out")}");
        Assert.True((Phasor("o2") - 50 * 0.01).Magnitude < 1e-7, $"HB V(o2) {Phasor("o2")}");
    }

    /// <summary>The schematic side: palette entries under Sources, two pins in the order the models read, and the line a drawn instance extracts to.</summary>
    [Fact]
    public void TheSchematicSide_RegistryPinsAndExtraction()
    {
        using var _ = new System.IO.StringWriter();
        Assert.Equal("CCCS", CircuitRF.Design.Schematic.ComponentTypeRegistry.EngineReference(CircuitRF.Design.Schematic.SymbolKind.Cccs));
        Assert.Equal("CCVS", CircuitRF.Design.Schematic.ComponentTypeRegistry.EngineReference(CircuitRF.Design.Schematic.SymbolKind.Ccvs));
        Assert.Equal("F", CircuitRF.Design.Schematic.ComponentTypeRegistry.Get(CircuitRF.Design.Schematic.SymbolKind.Cccs).InstancePrefix);
        Assert.Equal("H", CircuitRF.Design.Schematic.ComponentTypeRegistry.Get(CircuitRF.Design.Schematic.SymbolKind.Ccvs).InstancePrefix);
        Assert.Equal(CircuitRF.Design.Schematic.ComponentCategory.Sources, CircuitRF.Design.Schematic.ComponentTypeRegistry.Get(CircuitRF.Design.Schematic.SymbolKind.Cccs).Category);
        Assert.Equal(["out+", "out-"], CircuitRF.Design.Schematic.SymbolPortDefs.For(CircuitRF.Design.Schematic.SymbolKind.Cccs).Select(p => p.Name));
        Assert.Contains(CircuitRF.Design.Schematic.LibraryCatalog.Search("CCCS"), i => i.Kind == CircuitRF.Design.Schematic.SymbolKind.Cccs);
        Assert.Contains(CircuitRF.Design.Schematic.LibraryCatalog.Search("transresistance"), i => i.Kind == CircuitRF.Design.Schematic.SymbolKind.Ccvs);

        var model = new CircuitRF.Design.Schematic.SchematicEditModel();
        foreach (var (name, kind) in new[] { ("F1", CircuitRF.Design.Schematic.SymbolKind.Cccs), ("H1", CircuitRF.Design.Schematic.SymbolKind.Ccvs) })
        {
            var comp = new CircuitRF.Design.Schematic.EditableComponent { InstanceName = name, Symbol = kind };
            foreach (var d in CircuitRF.Design.Schematic.ComponentTypeRegistry.DefaultParameters(kind, 0))
                comp.Parameters.Add(new CircuitRF.Design.Schematic.EditableParameter { Name = d.Name, Expression = d.Expression, Unit = d.Unit });
            model.Components.Add(comp);
        }
        string text = CircuitRF.Design.Schematic.SchematicCircuit.CnlTextOf(model, "b");
        Assert.Contains("CCCS:F1", text);
        Assert.Contains("CCVS:H1", text);
        Assert.Contains("Probe=\"IP1\"", text);
    }
}
