using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using CircuitRF.Core.Expressions;
using CircuitRF.Core.Netlist;
using RfCore.Data;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Core.Tests.Expressions;

/// <summary>
/// impulse, step, tdr and timegate (Evaluator.SParamTime.cs) on S-parameters computed in closed form: a lossless line
/// section, a pure delay, a shunt capacitor (an RC low-pass with R = Z0/2), and a DUT reflection beside a fixture
/// reflection well separated from it in time.
/// </summary>
public sealed class TimeDomainSParameterTests(ITestOutputHelper output)
{
    private const double Z0 = 50, Df = 25e6;

    /// <summary>A two-port run SP1 over <paramref name="f"/>, 50 Ω ports, S11 = S22 and S21 = S12 from <paramref name="s"/>.</summary>
    private static Evaluator Run(double[] f, Func<double, (Complex S11, Complex S21)> s)
    {
        var data = new Complex[f.Length * 4];
        for (int k = 0; k < f.Length; k++)
        {
            var (r, t) = s(f[k]);
            data[4 * k] = data[4 * k + 3] = r;
            data[4 * k + 1] = data[4 * k + 2] = t;
        }
        var ds = new DataSet();
        ds.Add("S", new DataCube([new Axis("freq", f, "Hz"), new Axis("i", [1.0, 2]), new Axis("j", [1.0, 2])], data));
        ds.Add("Z0", DataSetBuilder.BuildZ0Cube([new(Z0, 0), new(Z0, 0)]));
        return new Evaluator(new MeasurementContext(new Dictionary<string, DataSet> { ["SP1"] = ds }));
    }

    /// <summary>n points of step <see cref="Df"/>, the first at <paramref name="first"/>·Δf.</summary>
    private static double[] Grid(int first, int n) => [.. Enumerable.Range(first, n).Select(k => k * Df)];

    private static DataCube Cube(Evaluator ev, string expr) => ev.Eval(expr, new Scope("t")).AsCube();

    /// <summary>A lossless line of impedance z1 and delay tau between 50 Ω ports, from its ABCD matrix.</summary>
    private static (Complex, Complex) Line(double f, double z1, double tau)
    {
        double th = 2 * Math.PI * f * tau;
        Complex a = Math.Cos(th), b = new Complex(0, z1 * Math.Sin(th)), c = new Complex(0, Math.Sin(th) / z1);
        var den = a + b / Z0 + c * Z0 + a;
        return ((b / Z0 - c * Z0) / den, 2 / den);
    }

    [Fact]
    public void Tdr_OfALineSection_IsZ1From0To2Tau_ThenZ0ToGammaCubed()
    {
        const double z1 = 75, tau = 1e-9;
        double gamma = (z1 - Z0) / (z1 + Z0), after = Z0 * (1 + Math.Pow(gamma, 3)) / (1 - Math.Pow(gamma, 3));
        var ev = Run(Grid(1, 800), f => Line(f, z1, tau));   // 25 MHz … 20 GHz: DC is extrapolated
        var z = Cube(ev, "tdr(SP1.S, 1)");
        var t = z.Axes[0].Values;
        Assert.Equal("time", z.Axes[0].Name);
        Assert.Equal("Ohm", z.Unit);
        double[] In(double a, double b) => [.. t.Select((x, k) => (x, k)).Where(p => p.x > a && p.x < b).Select(p => z.RealValues[p.k])];

        var before = In(-5e-9, -0.15e-9); var plateau = In(0.15e-9, 1.85e-9); var back = In(2.15e-9, 3.85e-9);
        output.WriteLine($"before {before.Min():F4}…{before.Max():F4}, plateau {plateau.Min():F4}…{plateau.Max():F4}, " +
                         $"after {back.Min():F4}…{back.Max():F4} (closed form {after:F4})");
        Assert.All(before, v => Assert.InRange(v, Z0 - 0.1, Z0 + 0.1));
        Assert.All(plateau, v => Assert.InRange(v, z1 * 0.995, z1 * 1.005));
        Assert.All(back, v => Assert.InRange(v, after - 0.1, after + 0.1));

        // the plateau starts at 0 and ends at 2τ: where Z crosses half-way, to within 20 ps
        int up = Array.FindIndex(z.RealValues, v => v > (Z0 + z1) / 2);
        int down = Array.FindIndex(z.RealValues, up, v => v < (after + z1) / 2);
        output.WriteLine($"rises at {t[up] * 1e12:F1} ps, falls at {t[down] * 1e12:F1} ps");
        Assert.InRange(t[up], -20e-12, 20e-12);
        Assert.InRange(t[down], 2 * tau - 20e-12, 2 * tau + 20e-12);

        // the reflection form reads the same, and vf (or ε_eff = 1/vf²) puts it over distance, round trip halved
        Assert.Equal(z.RealValues, Cube(ev, "tdr(SP1.S(1, 1), 50)").RealValues);
        var d = Cube(ev, "tdr(SP1.S, 1, 6, 0.5)");
        Assert.Equal("distance", d.Axes[0].Name);
        Assert.Equal(Evaluator.SpeedOfLight * 0.5 * t[^1] / 2, d.Axes[0].Values[^1], 1e-12);
        Assert.Equal(d.Axes[0].Values, Cube(ev, "tdr(SP1.S, 1, 6, 4)").Axes[0].Values);
    }

    [Fact]
    public void ImpulseAndStep_DelayPeaksAtTau_RcStepFollowsItsExponential_LowAndBandPassAgree()
    {
        const double tau = 1.3e-9, rc = 1e-9, c = 2 * rc / Z0;
        var ev = Run(Grid(0, 801), f => (0, Complex.Exp(new Complex(0, -2 * Math.PI * f * tau))));
        var lp = Cube(ev, "impulse(SP1.S(2, 1))");
        double dt = lp.Axes[0].Values[1] - lp.Axes[0].Values[0];
        double peakAt = ev.Eval("tmax(impulse(SP1.S(2, 1)))", new Scope("t")).AsReal();
        output.WriteLine($"low-pass peak {lp.RealValues.Max():F5} at {peakAt * 1e9:F5} ns, step {dt * 1e12:F2} ps");
        Assert.InRange(peakAt, tau - dt, tau + dt);
        Assert.InRange(lp.RealValues.Max(), 0.99, 1.0);

        // band-pass, on the same grid without its DC point: the envelope peaks at τ too, at the same height
        var evBp = Run(Grid(1, 800), f => (0, Complex.Exp(new Complex(0, -2 * Math.PI * f * tau))));
        var bp = Cube(evBp, "impulse(SP1.S(2, 1), \"bandpass\")");
        double bpAt = bp.Axes[0].Values[Array.IndexOf(bp.RealValues, bp.RealValues.Max())];
        output.WriteLine($"band-pass peak {bp.RealValues.Max():F5} at {bpAt * 1e9:F5} ns");
        Assert.InRange(bpAt, tau - dt, tau + dt);
        Assert.InRange(bp.RealValues.Max() - lp.RealValues.Max(), -0.005, 0.005);
        // and low-pass on the grid without DC agrees with low-pass on the grid with it
        Assert.InRange(Cube(evBp, "impulse(SP1.S(2, 1))").RealValues.Max() - lp.RealValues.Max(), -0.005, 0.005);

        // a shunt C between 50 Ω ports: S21 = 1/(1 + jωC·Z0/2), whose step is 1 − e^(−t/RC)
        foreach (int first in new[] { 0, 1 })
        {
            var rcRun = Run(Grid(first, 800), f => (0, 1 / new Complex(1, 2 * Math.PI * f * c * Z0 / 2)));
            var s = Cube(rcRun, "step(SP1.S(2, 1))");
            var ts = s.Axes[0].Values;
            double worst = 0, early = 0;
            for (int k = 0; k < ts.Length; k++)
                if (ts[k] > 0.2e-9) worst = Math.Max(worst, Math.Abs(s.RealValues[k] - (1 - Math.Exp(-ts[k] / rc))));
                else if (ts[k] < -0.2e-9) early = Math.Max(early, Math.Abs(s.RealValues[k]));
            output.WriteLine($"RC step from {first}·Δf: worst |Δ| {worst:E2} after 0.2 ns, {early:E2} before −0.2 ns, final {s.RealValues[^1]:F6}");
            // from one step above DC, the extrapolated DC is off by 4(ω₁RC)⁴ = 2.4e-3 (ω₁ the first point), and the
            // step carries a ramp of that size from −T/2 to T/2
            Assert.True(worst < 5e-3, $"RC step off by {worst}");
            Assert.True(early < (first == 0 ? 1e-5 : 2e-3), $"RC step moves {early} before t = 0");
            Assert.Equal(1, s.RealValues[^1], first == 0 ? 1e-9 : 3e-3);
        }
    }

    [Fact]
    public void Timegate_KeepsTheDutWithoutTheFixture_AndAGateOverEverythingChangesNothing()
    {
        const double td = 1e-9, tf = 6e-9;
        Complex Dut(double f) => 0.3 / new Complex(1, f / 8e9) * Complex.Exp(new Complex(0, -2 * Math.PI * f * td));
        Complex Fixture(double f) => 0.2 * Complex.Exp(new Complex(0, -2 * Math.PI * f * tf));
        var f = Grid(1, 800);
        var ev = Run(f, x => (Dut(x) + Fixture(x), 0));
        bool Mid(int k) => f[k] > 0.2 * f[^1] && f[k] < 0.8 * f[^1];

        foreach (string mode in new[] { "lowpass", "bandpass" })
        {
            var g = Cube(ev, $"timegate(SP1.S(1, 1), 0.5n, 2.5n, \"{mode}\")").ComplexValues;
            double mid = 0, edge = 0;
            for (int k = 0; k < f.Length; k++)
            {
                double e = (g[k] - Dut(f[k])).Magnitude;
                if (Mid(k)) mid = Math.Max(mid, e); else edge = Math.Max(edge, e);
            }
            var all = Cube(ev, $"timegate(SP1.S(1, 1), -20n, 20n, \"{mode}\")").ComplexValues;
            double same = f.Select((x, k) => (all[k] - Dut(x) - Fixture(x)).Magnitude).Max();
            output.WriteLine($"{mode}: mid-band |Δ| {mid:E2}, band edges {edge:E2}, gate over everything {same:E2}");
            Assert.True(mid < 1e-3, $"{mode}: the gated DUT is off by {mid} mid-band");
            Assert.True(same < 1e-12, $"{mode}: a gate over the whole span moved the data by {same}");
        }
    }

    [Fact]
    public void Refusals_AreCodedDiagnostics()
    {
        var ev = Run(Grid(1, 40), _ => (0.1, 0.9));
        string Code(Evaluator e, string expr) =>
            Assert.ThrowsAny<ExpressionException>(() => e.Eval(expr, new Scope("t"))).Diagnostic?.Id ?? "(none)";

        double[] uneven = [.. Grid(1, 40).Select((x, k) => k == 20 ? x + 1e6 : x)];
        Assert.Equal("measure.time-domain.grid", Code(Run(uneven, _ => (0.1, 0.9)), "impulse(SP1.S(2, 1))"));
        Assert.Equal("measure.time-domain.grid-short", Code(Run(Grid(1, 2), _ => (0.1, 0.9)), "step(SP1.S(2, 1))"));

        var offset = Run(Grid(40, 40), _ => (0.1, 0.9));   // 1 GHz in 25 MHz steps: no harmonic grid
        Assert.Equal("measure.time-domain.harmonic", Code(offset, "step(SP1.S(2, 1))"));
        Assert.Equal("measure.time-domain.harmonic", Code(offset, "tdr(SP1.S, 1)"));
        Assert.Equal(1, offset.Eval("impulse(SP1.S(2, 1), \"bandpass\")", new Scope("t")).AsCube().Rank);

        Assert.Equal("measure.time-domain.gate", Code(ev, "timegate(SP1.S(1, 1), 0, 25n)"));     // past 1/(2Δf) = 20 ns
        Assert.Equal("measure.time-domain.gate", Code(ev, "timegate(SP1.S(1, 1), 2n, 1n)"));

        Assert.Equal("measure.time-domain.operand", Code(ev, "impulse(mag(SP1.S(2, 1)))"));
        Assert.Equal("measure.time-domain.operand", Code(ev, "step(0.5)"));
        Assert.Equal("measure.time-domain.mode", Code(ev, "impulse(SP1.S(2, 1), \"highpass\")"));
        Assert.Equal("measure.time-domain.argument", Code(ev, "impulse(SP1.S(2, 1), \"lowpass\", -1)"));
        Assert.Equal("measure.time-domain.argument", Code(ev, "tdr(SP1.S(1, 1), -50)"));
        Assert.Equal("measure.time-domain.reference", Code(ev, "tdr(SP1.S(1, 1))"));
    }

    /// <summary><c>check</c>'s reading of a bench (TimeDomainUse): a time-domain function over an S-parameter result is still
    /// a misuse, but over impulse, step or tdr of one, directly or through a measurement, it is not.</summary>
    [Fact]
    public void Check_TakesTheTransformsAsWaveforms()
    {
        var (_, tb) = new CnlReader().Read("""
            R:R1 a 0 R=50
            Port:P1 a 0 Num=1 Z=50 Ohm
            analysis SP1 type=sparam start=0 stop=2 npts=21 Unit=GHz
            measure Bad = tmax(SP1.S(1,1))
            measure H = impulse(SP1.S(1,1))
            measure Direct = tmax(impulse(SP1.S(1,1)))
            measure Named = rise(step(SP1.S(1,1)))
            measure Through = tmax(H)
            """);
        var found = TimeDomainUse.Find(tb);
        Assert.Equal("Bad", Assert.Single(found).Measurement);
    }
}
