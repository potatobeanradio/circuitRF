using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Netlist;
using CircuitRF.Core.Design;
using CircuitRF.PaDesign;
using CircuitRF.Engine.HarmonicBalance;
using Xunit;

namespace CircuitRF.PaDesign.Tests;

/// <summary>DOH-6: level 2 extracted from drive sweeps into several loads predicts a load it was not extracted at —
/// the back-off load — better than the same extraction from one load (note §7.3).</summary>
public class Level2ExtractionTests
{
    private const double F0 = 2e9, Vdd = 48, Vgs = -2.6;

    // 16 HB drive points, ~9 s: over the routine tier's ~5 s line.
    [Fact, Trait("Category", "Benchmark")]
    public void SeveralLoads_PredictTheBackOffLoad_BetterThanOne()
    {
        // The shipped synthetic 48 V GaN at 2 fingers (0.5 mm): small, so each HB point is quick.
        var m = new ModelRef { File = ModelFile(), Fingers = 2, UnitWidthUm = 250 };
        double mm = m.WidthMm, ropt = 80 / mm;
        var loads = Benches.Loads(ropt, 2.5);
        var sweeps = loads.Select(z => Sweep(m, z)).ToList();
        var multi = Extraction.Fit(sweeps, F0, mm, Vdd, Vgs, "synthetic 48 V GaN");
        var single = Extraction.Fit([sweeps[0]], F0, mm, Vdd, Vgs, "synthetic 48 V GaN", smallSignal: (multi.Y12, multi.Y22));

        // Back-off: the main device sees twice Ropt, which neither fit was extracted at.
        var held = Sweep(m, 2 * ropt);
        double worstMulti = 0, worstSingle = 0;
        foreach (var p in held.Points.Where(p => p.Id.Magnitude > 0.1 * held.Points[^1].Id.Magnitude))
        {
            double a = p.Vg.Magnitude;
            var id = p.Id * Complex.Conjugate(p.Vg) / a;
            var im = multi.CurrentInto(2 * ropt * mm, a, F0) * mm;
            var isg = single.CurrentInto(2 * ropt * mm, a, F0) * mm;
            worstMulti = Math.Max(worstMulti, Math.Abs((im / id).Phase * 180 / Math.PI));
            worstSingle = Math.Max(worstSingle, Math.Abs((isg / id).Phase * 180 / Math.PI));
        }
        Assert.True(worstMulti < 3, $"several loads miss the back-off phase by {worstMulti:F2}°");
        Assert.True(worstMulti < 0.5 * worstSingle, $"several loads {worstMulti:F2}° against one load {worstSingle:F2}°");
    }

    private static LoadSweep Sweep(ModelRef m, Complex z)
    {
        const double lo = 0.5, hi = 6.5;
        const int pts = 5;
        string text = Benches.Sweep(m, F0, Vdd, Vgs, z, lo, hi, pts);
        var list = new List<SweepPoint>();
        for (int i = 0; i < pts; i++)
        {
            double v = lo + (hi - lo) * i / (pts - 1);
            var (lib, tb) = new CnlReader().Read(Regex.Replace(text, @"(?m)^vn=.*$", "vn=" + v.ToString("R", CultureInfo.InvariantCulture)));
            var nl = new Elaborator(lib).Elaborate(tb);
            var ds = new HbEngine(nl, tb).Run(HbEngine.Resolve(tb.Analyses.OfType<HarmonicBalanceAnalysis>().First(), nl.ResolvedGlobals)).DataSet;
            Complex At(string cube, string row, int h)
            {
                var c = ds[cube];
                int r = Array.FindIndex(c.Axes[0].Labels!, l => string.Equals(l, row, StringComparison.OrdinalIgnoreCase));
                return c.ComplexValues[r * c.Axes[1].Length + h];
            }
            list.Add(new SweepPoint(At("V", "g", 1), At("V", "d", 1), At("I", "Ig", 1), -At("I", "Id", 1), -At("I", "Id", 0).Real));
        }
        return new LoadSweep(z, list);
    }

    private static string ModelFile()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "circuitRF.slnx"))) dir = dir.Parent;
        return Path.Combine(dir!.FullName, "examples", "Pulsed Radar", "radar-gan", "radar_gan_8x250.cmodel");
    }

    /// <summary>A new design's gate voltages may be another device's: the model's own transfer curve gives the main one its idle current, and the
    /// peaking one the depth below pinch-off that turns it on at the drive asked for.</summary>
    [Fact]
    public void GateVoltages_ComeFromTheTransferCurve()
    {
        double[] v = [.. Enumerable.Range(0, 131).Select(k => -10 + 0.1 * k)];
        double[] amps = [.. v.Select(x => 0.04 * Math.Log(1 + Math.Exp((x + 3) / 0.1)))];     // 2 mm, 200 mA/mm a volt above -3 V
        var g = Benches.GateVoltages(v, amps, 2, present: -2, idleMaPerMm: 15, fullMaPerMm: 600, turnOn: 0.4)!.Value;
        Assert.InRange(20 * Math.Log(1 + Math.Exp((g.Main + 3) / 0.1)), 14, 16);
        Assert.Equal(200, g.MainMaPerMm, 0);
        Assert.InRange(g.Peaking, -5.9, -5.3);       // pinch-off near -3.3 V, full current at 0 V
        // a device that turns on at a positive gate voltage, and never reaches the current asked for
        double[] up = [.. Enumerable.Range(0, 181).Select(k => -10 + 0.1 * k)];
        var l = Benches.GateVoltages(up, [.. up.Select(x => 2e-3 * 250 * Math.Tanh(0.03 * Math.Log(1 + Math.Exp((x - 2.5) / 0.1))))], 2, present: -2.6, idleMaPerMm: 4, fullMaPerMm: 800, turnOn: 0.4)!.Value;
        Assert.InRange(l.Main, 2.2, 2.6);
        Assert.InRange(l.Peaking, -2, l.Main - 1);
        Assert.Equal(0, l.MainMaPerMm, 3);
        Assert.Null(Benches.GateVoltages(v, [.. v.Select(_ => 0.0)], 2, -2, 15, 600, 0.4));
    }
}
