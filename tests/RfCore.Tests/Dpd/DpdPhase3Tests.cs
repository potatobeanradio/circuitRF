// DPD Phase 3 (brief DPD-3): Volterra / DDR, OMP / LASSO pruning, RLS / NLMS, DLA, ILC + model fit, model sweep / Pareto.
//
//   VOL  Volterra and DDR term lists: counts, DDR R >= K = full Volterra, R = 0 and M = 1 = odd memoryless polynomial
//        (same output to machine precision); a Volterra truth is identified to NMSE < -60 dB.
//   PRN  OMP / LASSO pruning: a 20-term GMP beats the 20-term MP K5 M4 on the W-H PA (validation NMSE), identity kept.
//   ADP  RLS (β = 1) gives the LS coefficients; NLMS gets within 12 dB of the LS fit (slow on correlated columns).
//   DLA  Direct learning (damped Gauss-Newton) improves ACPR by > 15 dB on the Wiener-Hammerstein PA, like ILA.
//   AT7  ILC result >= every parametric model (NMSE and ACPR) on the same plant (upper-bound sanity).
//   ILF  A model fitted to the ILC input (x -> u_opt) is a working DPD (> 15 dB ACPR improvement).
//   SWP  The model sweep's Pareto front: NMSE falls as the coefficient count grows along it; OMP rows join the table.

using System;
using System.Linq;
using System.Numerics;
using RfCore.Dpd;
using RfCore.Signals;
using Xunit;
using Xunit.Abstractions;

namespace RfCore.Tests.Dpd;

[Trait("Category", "Benchmark")]   // the DPD runs together took about 17 min, far over the ~5 s routine budget

public class DpdPhase3Tests(ITestOutputHelper output)
{
    private const double Fs = DpdCoreTests.Fs;
    private static ModulatedSignal? _sig;
    private static ModulatedSignal Signal => _sig ??= SignalComposer.Generate(new SignalSpec { Carriers = [DpdCoreTests.Nr20], RecordSeconds = 0.25e-3 });

    private static Complex[] X(double rms)
    {
        var x = Signal.Composite(Fs);
        double s = rms / Math.Sqrt(DpdMetrics.MeanPower(x));
        for (int i = 0; i < x.Length; i++) x[i] *= s;
        return x;
    }

    private static double Acpr(Complex[] y) => SignalMeasure.Aclr(y, Fs, DpdCoreTests.Nr20, 0, 4096).WorstAcpr1;

    [Fact]
    public void MVOL_ModifiedVolterraAndDdr_AddTheEvenOrders()
    {
        // MDDR R = 1, M = 4: order 2 -> x(n)|x(n)|, 3 delayed |x|, 3 delayed x = 7; order 4 -> 1 + 3 x 3 = 10
        Assert.Equal((4 + 7 + 7) + (7 + 10), new DpdBasis(DpdModelSpec.MDdr(5, 4, 1)).Count);
        // MVolterra M = 3: odd 3 + 18 + 60, even 3 x 3 and 18 x 3
        var mv = new DpdBasis(DpdModelSpec.MVolterra(5, 3));
        Assert.Equal((3 + 18 + 60) + (9 + 54), mv.Count);
        Assert.Equal(mv.Count, mv.Terms.Distinct().Count());
        Assert.Equal(mv.Count, DpdBasis.FullCount(DpdModelSpec.MVolterra(5, 3)));
        Assert.Equal(mv.Terms, new DpdBasis(DpdModelSpec.MDdr(5, 3, 5)).Terms);                // R >= K: all of them
        Assert.Equal(new DpdBasis(DpdModelSpec.Volterra(5, 3)).Terms, mv.Terms.Where(t => t.EnvTap == 0));   // the published model inside

        // M = 1 is the memoryless polynomial with every order
        var x = X(0.3);
        var y = WienerHammersteinPa.Default().Run(x);
        var v = new DpdModel(DpdModelSpec.MVolterra(6, 1));
        var p = new DpdModel(DpdModelSpec.Memoryless(6));
        Assert.Equal(p.CoeffCount, v.CoeffCount);
        v.Fit(x, y, periodic: true); p.Fit(x, y, periodic: true);
        Assert.True(DpdMetrics.NmseDbAligned(p.Apply(x, true), v.Apply(x, true)) < -200);

        // a turned input gives the same output turned: every term keeps the carrier phase
        var m = new DpdModel(DpdModelSpec.MDdr(6, 3, 2));
        m.Fit(x, y, periodic: true);
        var w = Complex.FromPolarCoordinates(1, 0.7);
        var a = m.Apply(x, true); var b = m.Apply([.. x.Select(s => s * w)], true);
        Assert.True(a.Zip(b, (s, t) => (s * w - t).Magnitude).Max() < 1e-9 * a.Max(s => s.Magnitude));

        // the even orders are fitted: a PA with x|x| and x(n-1)|x(n)| terms is reached by MDDR, not by DDR
        Complex[] z = [.. x.Select((s, n) => s - 0.2 * s * s.Magnitude + 0.05 * x[(n - 1 + x.Length) % x.Length] * s.Magnitude)];
        double Nmse(DpdModelSpec sp) { var d = new DpdModel(sp); d.Fit(x, z, periodic: true); return DpdMetrics.NmseDbAligned(z, d.Apply(x, true)); }
        double ddr = Nmse(DpdModelSpec.Ddr(5, 3, 1)), mddr = Nmse(DpdModelSpec.MDdr(5, 3, 1));
        Assert.True(mddr < -150 && ddr > -90, $"DDR {ddr:0.0} dB, MDDR {mddr:0.0} dB");
    }

    [Fact]
    public void VOL_VolterraAndDdr_TermListsAndIdentities()
    {
        Assert.Equal(4 + 40 + 200, new DpdBasis(DpdModelSpec.Volterra(5, 4)).Count);
        Assert.Equal(new DpdBasis(DpdModelSpec.Volterra(5, 4)).Terms, new DpdBasis(DpdModelSpec.Ddr(5, 4, 5)).Terms);
        // DDR R = 1, M = 4: order 1 -> 4 terms; order 3 -> 1 + 2 x 3 = 7; order 5 -> 7
        Assert.Equal(4 + 7 + 7, new DpdBasis(DpdModelSpec.Ddr(5, 4, 1)).Count);
        Assert.Equal(3, new DpdBasis(DpdModelSpec.Ddr(5, 4, 0)).Count);
        Assert.Equal(DpdBasis.FullCount(DpdModelSpec.Volterra(7, 3)), new DpdBasis(DpdModelSpec.Volterra(7, 3)).Count);

        // Volterra M = 1 == odd memoryless polynomial: same span, same fitted output
        var x = X(0.3);
        var y = WienerHammersteinPa.Default().Run(x);
        var v = new DpdModel(DpdModelSpec.Volterra(7, 1));
        var p = new DpdModel(DpdModelSpec.Memoryless(7, oddOnly: true));
        Assert.Equal(p.CoeffCount, v.CoeffCount);
        v.Fit(x, y, periodic: true); p.Fit(x, y, periodic: true);
        Assert.True(DpdMetrics.NmseDbAligned(p.Apply(x, true), v.Apply(x, true)) < -200);

        // identification of a Volterra truth
        var truth = new DpdModel(DpdModelSpec.Volterra(5, 3));
        var rng = new Random(3);
        var c = truth.Basis.Terms.Select(t => t.IsLinear ? Complex.One
            : Complex.FromPolarCoordinates(0.05 * Math.Pow(0.5, t.Order) * (0.5 + rng.NextDouble()), 2 * Math.PI * rng.NextDouble())).ToArray();
        truth.SetCoeffs(c);
        var yt = truth.Apply(x, true);
        var m = new DpdModel(DpdModelSpec.Volterra(5, 3));
        m.Fit(x, yt, periodic: true);
        double nm = DpdMetrics.NmseDbAligned(yt, m.Apply(x, true));
        Assert.True(nm < -60, $"Volterra identification NMSE {nm:0.0} dB");
        Assert.Contains("Eun", m.Spec.Citation);
    }

    [Theory]
    [InlineData(DpdPrune.Omp)]
    [InlineData(DpdPrune.Lasso)]
    public void PRN_Pruning_KeepsTheAccuracyWithFewerTerms(DpdPrune how)
    {
        // the GMP post-inverse of the Wiener-Hammerstein PA: 52 terms against a pruned 20
        var pa = WienerHammersteinPa.Default();
        var x = X(0.15);
        var y = pa.Run(x);
        var al = DpdAlign.Align(x, y, 32, true);
        var z = DpdAlign.Undo(y, al, true, divideGain: true);
        var full = DpdModelSpec.Gmp(7, 4, 3, 2, 2, 3, 2, 2);
        int n = x.Length, te = n / 2;
        double Val(DpdModelSpec s)
        {
            var m = new DpdModel(s);
            m.Fit(z, x, null, 0, te, periodic: true);
            var uh = m.Apply(z, true);
            return DpdMetrics.NmseDbAligned(x.AsSpan(te).ToArray(), uh.AsSpan(te).ToArray());
        }
        var pruned = DpdIla.Prune(full, how, 20, z, x, 0, te, periodic: true);
        double vFull = Val(full), vPruned = Val(pruned), vMp = Val(DpdModelSpec.Mp(5, 4));
        output.WriteLine($"{how}: kept {pruned.Keep!.Length} of {new DpdBasis(full).Count}: val NMSE {vPruned:0.0} dB; full {vFull:0.0}; MP K5 M4 (20 terms) {vMp:0.0}");
        Assert.Equal(20, pruned.Keep!.Length);
        Assert.Contains(new DpdBasis(full).IdentityIndex, pruned.Keep!);
        Assert.True(vPruned < vMp - 1, $"{how} 20 terms {vPruned:0.0} dB vs MP K5 M4 20 terms {vMp:0.0} dB");
        Assert.True(vPruned > vFull - 0.5, "a subset cannot beat the full model on its own training problem by much");
    }

    [Fact]
    public void ADP_RlsMatchesLs_AndNlmsConverges()
    {
        var x = X(0.3);
        var y = WienerHammersteinPa.Default().Run(x);
        var spec = DpdModelSpec.Mp(5, 3);
        var ls = new DpdModel(spec); var fl = ls.Fit(x, y, new DpdSolveOptions { Solver = DpdSolver.Ls }, periodic: true);
        var rls = new DpdModel(spec); var fr = rls.Fit(x, y, new DpdSolveOptions { Solver = DpdSolver.Rls, RlsDelta = 1e-9 }, periodic: true);
        output.WriteLine($"LS {fl.FitNmseDb:0.00} dB, RLS {fr.FitNmseDb:0.00} dB");
        Assert.True(Math.Abs(fr.FitNmseDb - fl.FitNmseDb) < 0.05, $"RLS {fr.FitNmseDb:0.00} vs LS {fl.FitNmseDb:0.00} dB");
        for (int j = 0; j < ls.CoeffCount; j++)
            Assert.True((rls.Coeffs[j] - ls.Coeffs[j]).Magnitude < 1e-3 * (ls.Coeffs.Max(v => v.Magnitude)), $"coefficient {j}");

        var mp2 = DpdModelSpec.Mp(3, 2);
        var l2 = new DpdModel(mp2); var f2 = l2.Fit(x, y, periodic: true);
        var lm = new DpdModel(mp2); var fm = lm.Fit(x, y, new DpdSolveOptions { Solver = DpdSolver.Lms, LmsStep = 0.5, Epochs = 10 }, periodic: true);
        output.WriteLine($"MP K3 M2: LS {f2.FitNmseDb:0.00} dB, NLMS {fm.FitNmseDb:0.00} dB");
        // NLMS converges slowly on correlated columns (cond ~1e2..1e3): it reaches the LS fit's neighbourhood, not its floor
        Assert.True(fm.FitNmseDb < f2.FitNmseDb + 12, $"NLMS {fm.FitNmseDb:0.0} vs LS {f2.FitNmseDb:0.0} dB");
        Assert.True(fm.FitNmseDb < -25);
    }

    private static DpdIlaOptions Opt(DpdModelSpec s, int it = 6) => new() { Model = s, Iterations = it, StopDeltaNmseDb = 0.05 };

    [Fact]
    public void ILA_NeverPlaysAbovePeakLimit()
    {
        var pa = WienerHammersteinPa.Default();
        var x = X(0.15);
        double free = DpdIla.Run(u => pa.Run(u), x, Opt(DpdModelSpec.Mp(5, 4), 2)).U.Max(v => v.Magnitude), most = 0.0;
        DpdIla.Run(u => { most = Math.Max(most, u.Max(v => v.Magnitude)); return pa.Run(u); }, x, Opt(DpdModelSpec.Mp(5, 4), 2) with { MaxAmplitude = 0.95 * free });
        Assert.True(most <= 0.95 * free * (1 + 1e-12), $"{most} against {0.95 * free}");
    }

    [Fact]
    public void DLA_DirectLearning_ImprovesAcprLikeIla()
    {
        var pa = WienerHammersteinPa.Default();
        var x = X(0.15);
        var ila = DpdIla.Run(u => pa.Run(u), x, Opt(DpdModelSpec.Mp(5, 4)));
        var dla = DpdDla.Run(u => pa.Run(u), x, Opt(DpdModelSpec.Mp(5, 4), 8));
        double a0 = Acpr(dla.Y0), ai = Acpr(ila.Y), ad = Acpr(dla.Y);
        output.WriteLine($"ACPR1 no DPD {a0:0.0}, ILA {ai:0.0}, DLA {ad:0.0} dBc; DLA NMSE log " +
                         string.Join(" ", dla.Log.Select(l => l.NmseValDb.ToString("0.0"))));
        Assert.True(a0 - ad > 15, $"DLA: ACPR {a0:0.0} -> {ad:0.0}");
        Assert.True(ad < ai + 3, $"DLA {ad:0.0} vs ILA {ai:0.0} dBc");
    }

    [Fact]
    public void AT7_Ilc_IsTheUpperBound_AndAModelFitsIt()
    {
        var pa = WienerHammersteinPa.Default();
        var x = X(0.15);
        var ilc = DpdIlc.Run(u => pa.Run(u), x, new DpdIlcOptions { Iterations = 40, FitModel = DpdModelSpec.Gmp(5, 4, 3, 2, 2, 3, 2, 2) });
        double ilcNmse = ilc.NmseDb[^1], ilcAcpr = Acpr(ilc.Y);
        var models = new (string, DpdIlaResult)[]
        {
            ("ILA MP K5 M4", DpdIla.Run(u => pa.Run(u), x, Opt(DpdModelSpec.Mp(5, 4)))),
            ("ILA GMP", DpdIla.Run(u => pa.Run(u), x, Opt(DpdModelSpec.Gmp(5, 4, 3, 2, 2, 3, 2, 2)))),
            ("ILA DDR K5 M4 R2", DpdIla.Run(u => pa.Run(u), x, Opt(DpdModelSpec.Ddr(5, 4, 2)))),
            ("DLA MP K5 M4", DpdDla.Run(u => pa.Run(u), x, Opt(DpdModelSpec.Mp(5, 4), 8))),
        };
        output.WriteLine($"ILC: NMSE {ilcNmse:0.0} dB, ACPR1 {ilcAcpr:0.0} dBc; ILC+GMP fit: NMSE {ilc.NmseFitDb:0.0}, ACPR1 {Acpr(ilc.YFit!):0.0}");
        foreach (var (name, r) in models)
        {
            double nm = r.Log[r.BestIteration].NmseValDb, ac = Acpr(r.Y);
            output.WriteLine($"{name}: NMSE {nm:0.0} dB, ACPR1 {ac:0.0} dBc");
            Assert.True(ilcNmse <= nm + 0.1, $"{name}: NMSE {nm:0.0} beats ILC {ilcNmse:0.0}");
            Assert.True(ilcAcpr <= ac + 0.5, $"{name}: ACPR {ac:0.0} beats ILC {ilcAcpr:0.0}");
        }
        // ILF: the model fitted to u_opt is a working DPD
        Assert.True(Acpr(ilc.Y0) - Acpr(ilc.YFit!) > 15, $"ILC fit: ACPR {Acpr(ilc.Y0):0.0} -> {Acpr(ilc.YFit!):0.0}");
    }

    [Fact]
    public void SWP_ModelSweep_GivesAMonotonePareto()
    {
        var pa = WienerHammersteinPa.Default();
        var x = X(0.15);
        var y = pa.Run(x);
        var al = DpdAlign.Align(x, y, 32, true);
        var z = DpdAlign.Undo(y, al, true, divideGain: true);
        var grid = DpdSweep.Grid(["MP", "GMP", "DDR"], [3, 5, 7], [1, 2, 4]);
        var rows = DpdSweep.Run(z, x, grid, 0.5, null, [4, 8, 12, 16], DpdModelSpec.Gmp(7, 4, 3, 2, 2, 3, 2, 2));
        foreach (var r in rows.OrderBy(r => r.Coeffs))
            output.WriteLine($"{r.Label,-34} {r.Coeffs,4} coeffs {r.Flops,5} flop  val {r.NmseValDb,7:0.0} dB {(r.Pareto ? "*" : "")}");
        var front = rows.Where(r => r.Pareto).OrderBy(r => r.Coeffs).ToList();
        Assert.True(front.Count >= 3);
        for (int i = 1; i < front.Count; i++) Assert.True(front[i].NmseValDb < front[i - 1].NmseValDb);
        Assert.Contains(rows, r => r.Label.Contains("OMP"));
    }

    [Fact]
    public void DVR_DecomposedVectorRotation_LinearisesLikeMp()
    {
        // DVR (Zhu 2015): M linear taps + 2 x K x M zone terms; K = 6 zones, M = 4 -> 4 + 48 = 52 terms
        var spec = DpdModelSpec.DvrModel(6, 4);
        Assert.Equal(4 + 2 * 6 * 4, new DpdBasis(spec).Count);
        Assert.Equal(0, new DpdBasis(spec).IdentityIndex);
        Assert.Contains("Zhu", spec.Citation);
        var x = X(0.15);
        Assert.Equal(x.Max(v => v.Magnitude), spec.ForInput(x).DvrMax, 12);
        Assert.Equal(0.5, (spec with { DvrMax = 0.5 }).ForInput(x).DvrMax);

        var pa = WienerHammersteinPa.Default();
        var mp = DpdIla.Run(u => pa.Run(u), x, Opt(DpdModelSpec.Mp(5, 4)));
        var dvr = DpdIla.Run(u => pa.Run(u), x, Opt(spec));
        double a0 = Acpr(mp.Y0), am = Acpr(mp.Y), ad = Acpr(dvr.Y);
        output.WriteLine($"ACPR1 no DPD {a0:0.0}, MP K5 M4 {am:0.0}, DVR K6 M4 {ad:0.0} dBc ({new DpdBasis(spec).Count} coeffs); DVR log " + string.Join(" ", dvr.Log.Select(l => $"{l.NmseValDb:0.0}/{l.FitNmseDb:0.0}")));
        Assert.True(a0 - ad > 15, $"DVR: ACPR {a0:0.0} -> {ad:0.0}");
        Assert.True(ad < am + 6, $"DVR {ad:0.0} vs MP {am:0.0} dBc");
        Assert.True(Sweep_Label_Ok());
    }

    private static bool Sweep_Label_Ok() => DpdSweep.Label(DpdModelSpec.DvrModel(6, 4)) == "DVR K6 M4";
}
