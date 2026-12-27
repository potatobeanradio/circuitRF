using System.Numerics;
using CircuitRF.Core.Design;
using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Netlist;
using CircuitRF.Engine;
using CircuitRF.Engine.Transient;
using CircuitRF.Engine.Vacask;
using RfCore;
using RfCore.Data;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Ui.Tests.Vacask;

/// <summary>
/// brief VCK-6 gates that a VACASK 0.3.4 can answer: S-parameter noise (the passive two-port and a transistor stage, native against VACASK's
/// noise analysis through the sensing outputs), transient noise against 4kTR, and the refusals of what 0.3.4 has no analysis for.
/// Each live gate is skipped, with its reason, where VACASK is not discovered.
/// </summary>
[Collection("VACASK live")]   // one at a time: the cancellation gate counts vacask processes, and another class's run would be one
public sealed class VacaskNoiseTests(ITestOutputHelper output)
{
    private static (TestBench Tb, ElaboratedNetlist Nl, SParameterAnalysis Sp) Read(string cnl)
    {
        VacaskLocator.Ensure();
        var (lib, tb) = new CnlReader().Read(cnl);
        return (tb, new Elaborator(lib).Elaborate(tb), tb.Analyses.OfType<SParameterAnalysis>().Single());
    }

    private static (DataSet Native, DataSet Vac) Both(string body)
    {
        var (_, nl, sp) = Read(body + " Noise=yes\n");
        var native = SParameterEngine.Run(nl, sp.Expand(nl.ResolvedGlobals), AnalysisSettings.Default.WithNoiseOf(sp));
        var (_, nlV, spV) = Read(body + " Noise=yes Solver=vacask\n");
        return (native, VacaskRunner.RunSParam(spV, nlV, null));
    }

    private static Complex[] C(DataSet ds, string name) => ds[name].ComplexValues;
    private static double[] R(DataSet ds, string name) => ds[name].RealValues;

    /// <summary>A reactive, lossy two-port: its noise is thermal, so Cs is kT(I − S·Sᴴ) exactly, and a complex S makes the quadrature
    /// outputs carry the imaginary parts. Native, VACASK and the closed form agree; Γopt by the complex VSWR between the two.</summary>
    [VacaskFact]
    public void Gate1_PassiveTwoPort_NoiseParameters_NativeAgainstVacaskAgainstKtISSh()
    {
        const string body = """
            Port:P1 a 0 Num=1 Z=50
            Port:P2 b 0 Num=2 Z=50
            L:L1 a m L=3n
            R:R1 m b R=12
            C:C1 b 0 C=1p
            C:C2 m 0 C=0.5p
            R:R2 a 0 R=400
            analysis SP1 type=sparam start=0.5 stop=4 npts=5 Unit=GHz
            """;
        var (native, vac) = Both(body);
        var s = C(vac, "S"); var cs = C(vac, "Cs"); var csn = C(native, "Cs");
        int nf = vac["S"].Axes[0].Values.Length;
        double kt = 1.380649e-23 * (273.15 + Read(body + "\n").Nl.AmbientC);   // the parts sit at the bench's ambient
        double worstClosed = 0, worstNative = 0, worstNf = 0, worstVswr = 1;
        for (int f = 0; f < nf; f++)
        {
            for (int i = 0; i < 2; i++)
                for (int j = 0; j < 2; j++)
                {
                    Complex ssh = Complex.Zero;
                    for (int k = 0; k < 2; k++) ssh += s[(f * 2 + i) * 2 + k] * Complex.Conjugate(s[(f * 2 + j) * 2 + k]);
                    Complex closed = kt * ((i == j ? 1 : 0) - ssh);
                    double scale = kt;
                    worstClosed = Math.Max(worstClosed, (cs[(f * 2 + i) * 2 + j] - closed).Magnitude / scale);
                    worstNative = Math.Max(worstNative, (cs[(f * 2 + i) * 2 + j] - csn[(f * 2 + i) * 2 + j]).Magnitude / scale);
                }
            worstNf = Math.Max(worstNf, Math.Abs(R(vac, "NFmin")[f] - R(native, "NFmin")[f]));
            worstVswr = Math.Max(worstVswr, RfHelpers.VswrFromGamma(C(vac, "Sopt")[f], C(native, "Sopt")[f]));
        }
        output.WriteLine($"Cs vs kT(I-SSh) {worstClosed:E2} kT, vs native {worstNative:E2} kT; |dNFmin| {worstNf:E2} dB; Gopt VSWR {worstVswr:F6}");
        Assert.True(worstClosed < 1e-6, $"Cs against the closed form: {worstClosed:E2} kT");
        Assert.True(worstNative < 1e-6, $"Cs against native: {worstNative:E2} kT");
        Assert.True(worstNf < 0.01, $"|dNFmin| {worstNf:F4} dB");
        Assert.True(worstVswr < 1.01, $"Gopt VSWR {worstVswr:F6}");
    }

    /// <summary>Series and parallel RLCs and an impedance block, noise included.</summary>
    [VacaskFact]
    public void RlcPartsAndAnImpedanceBlock_AgreeWithCircuitRf()
    {
        var (_, nl, sp) = Read(CircuitRF.Ui.Tests.Transient.SpicePassThroughTests.RlcAndZPort + "vacask\n");
        CircuitRF.Ui.Tests.Transient.SpicePassThroughTests.Agree(VacaskRunner.RunSParam(sp, nl, null), nl, sp);
    }

    /// <summary>A common-emitter stage biased by a resistor: NFmin, Rn and Γopt, native against VACASK. The two programs' junction
    /// models and their noise sources are written differently (the native shot noise, ngspice's own forms in VACASK's), so this is a
    /// check of the whole route on a real device, not of an identity.</summary>
    [VacaskFact]
    public void Gate2_BjtStage_NoiseParameters_NativeAgainstVacask()
    {
        const string body = """
            Vdc:VCC vcc 0 Vdc=5
            R:RB vcc bb R=60 kOhm
            R:RC vcc c R=300
            C:CI in bb C=20 pF
            C:CO c out C=20 pF
            Port:P1 in 0 Num=1 Z=50
            Port:P2 out 0 Num=2 Z=50
            BJT_NPN:Q1 c bb 0 Is=1e-16 Bf=100 Rb=25 Cje=0.5p Cjc=0.2p Tf=15p
            analysis SP1 type=sparam start=0.3 stop=1.5 npts=4 Unit=GHz
            """;
        var (native, vac) = Both(body);
        int nf = vac["S"].Axes[0].Values.Length;
        double worstNf = 0, worstRn = 0, worstVswr = 1, worstS = 0;
        for (int f = 0; f < nf; f++)
        {
            double nfV = R(vac, "NFmin")[f], nfN = R(native, "NFmin")[f];
            worstNf = Math.Max(worstNf, Math.Abs(nfV - nfN));
            worstRn = Math.Max(worstRn, Math.Abs(R(vac, "Rn")[f] / R(native, "Rn")[f] - 1));
            worstVswr = Math.Max(worstVswr, RfHelpers.VswrFromGamma(C(vac, "Sopt")[f], C(native, "Sopt")[f]));
            for (int k = 0; k < 4; k++) worstS = Math.Max(worstS, (C(vac, "S")[f * 4 + k] - C(native, "S")[f * 4 + k]).Magnitude);
            output.WriteLine($"f{f}: NFmin {nfN:F4} / {nfV:F4} dB  Rn {R(native, "Rn")[f]:F3} / {R(vac, "Rn")[f]:F3}  Gopt {C(native, "Sopt")[f]:F4} / {C(vac, "Sopt")[f]:F4}");
        }
        output.WriteLine($"|dS| {worstS:E2}; |dNFmin| {worstNf:F4} dB; Rn ratio {worstRn:P2}; Gopt VSWR {worstVswr:F4}");
        Assert.True(worstNf < 0.01, $"|dNFmin| {worstNf:F4} dB");
        Assert.True(worstRn < 0.005, $"Rn differs by {worstRn:P2}");
        Assert.True(worstVswr < 1.01, $"Gopt VSWR {worstVswr:F4}");
    }

    private static DataSet Tran(string cnl)
    {
        VacaskLocator.Ensure();
        var (lib, tb) = new CnlReader().Read(cnl);
        var nl = new Elaborator(lib).Elaborate(tb);
        var p = TransientRunner.Resolve(tb.Analyses.OfType<TransientAnalysis>().Single(), nl.ResolvedGlobals);
        return TransientRunner.Run(p, nl, AnalysisSettings.Default.WithRunFiles(null, "noise", "test"));
    }

    /// <summary>Gate 5: a resistor's noise through an RC, from a VACASK transient with noise. The averaged periodogram (Hann windows, half
    /// overlap) from 80 kHz to 1 MHz is compared with 4kTR/(1+(f/fc)²). The record's scatter is what bounds it: 186 bins of 39 half-overlapped
    /// segments give a standard error near 2 % (a band of a dozen bins, 5-20 kHz, reads 12 % low by that scatter alone), and the test allows 4 σ, 8 %. A second run with the
    /// same seed repeats the record exactly, and a different seed does not.</summary>
    [VacaskFact]
    public void Gate5_TransientNoise_ResistorSpectrumIs4kTR()
    {
        const double r = 1000, c = 1e-9, step = 1e-7;
        string cnl(string noise) => $"""
            R:R1 out 0 R={r} Ohm
            C:C1 out 0 C={c}
            IProbe:IP1 out x
            R:R2 x 0 R=1 TOhm
            analysis TR1 type=tran Stop=4m Step={step} Solver=vacask Noise=yes {noise}
            """;
        var a = Tran(cnl("NoiseSeed=7"));
        var again = Tran(cnl("NoiseSeed=7"));
        var other = Tran(cnl("NoiseSeed=8"));
        double[] V(DataSet d) => d["V"].RealValues;
        Assert.Equal(V(a), V(again));
        Assert.NotEqual(V(a), V(other));

        var v = V(a);
        int nNode = a["V"].Axes[1].Values.Length;
        int col = Array.IndexOf(a["V"].Axes[1].Labels!.ToArray(), "out");
        double[] x = [.. Enumerable.Range(0, a["V"].Axes[0].Values.Length).Select(k => v[k * nNode + col])];
        const int seg = 2000, hop = 1000;
        double fs = 1 / step, fc = 1 / (2 * Math.PI * r * c), kT = 1.380649e-23 * (273.15 + 27.0);
        var psd = new double[seg / 2 + 1];
        int count = 0;
        for (int start = 0; start + seg <= x.Length; start += hop, count++)
        {
            var w = new double[seg]; double mean = 0, win2 = 0;
            for (int i = 0; i < seg; i++) { double h = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / seg); win2 += h * h; w[i] = x[start + i] * h; mean += w[i]; }
            for (int k = 1; k < psd.Length; k++)
            {
                Complex acc = 0;
                for (int i = 0; i < seg; i++) acc += w[i] * Complex.FromPolarCoordinates(1, -2 * Math.PI * k * i / seg);
                psd[k] += 2 * acc.Magnitude * acc.Magnitude / (fs * win2);
            }
        }
        foreach (var (lo, hi) in new[] { (5e3, 2e4), (2e4, 8e4), (8e4, 3e5), (3e5, 1e6) })
        {
            double sum = 0; int nb = 0;
            for (int k = 1; k < psd.Length; k++)
            {
                double f = k * fs / seg;
                if (f < lo || f > hi) continue;
                sum += psd[k] / count / (4 * kT * r / (1 + (f / fc) * (f / fc)));
                nb++;
            }
            output.WriteLine($"band {lo:G3}-{hi:G3} Hz: {nb} bins, measured / 4kTR model = {sum / nb:F4}");
        }
        // the asserted band: 186 bins, from just under the corner (159 kHz) to six times it, where the RC's own roll-off is part of the model
        double tot = 0; int nbins = 0;
        for (int k = 1; k < psd.Length; k++)
        {
            double f = k * fs / seg;
            if (f < 8e4 || f > 1e6) continue;
            tot += psd[k] / count / (4 * kT * r / (1 + (f / fc) * (f / fc)));
            nbins++;
        }
        double ratio = tot / nbins;
        output.WriteLine($"asserted band 80 kHz - 1 MHz: {nbins} bins, ratio {ratio:F4}");
        Assert.InRange(ratio, 0.92, 1.08);
    }

    /// <summary>What a VACASK 0.3.4 has no analysis for is refused by name, before anything runs: the small-signal sweep and noise of a
    /// shooting run (no pac, pnoise), harmonic-balance noise (no hbnoise) and an oscillator's phase noise.</summary>
    [Theory]
    [InlineData("analysis HB1 type=hb Tone=1e9 MaxHarm=5 Solver=vacask Method=shooting SSStart=1 SSStop=2 SSNpts=2 SSUnit=MHz SParams=yes", "pac")]
    [InlineData("analysis HB1 type=hb Tone=1e9 MaxHarm=5 Solver=vacask SSStart=1 SSStop=2 SSNpts=2 SSUnit=MHz Noise=yes", "hbnoise")]
    public void WhatVacaskHasNoAnalysisFor_IsRefusedByName(string analysis, string missing)
    {
        var (lib, tb) = new CnlReader().Read("V_1Tone:V1 a 0 V=1 Freq=1e9\nR:R1 a 0 R=50\nPort:P1 a 0 Num=1\n" + analysis + "\n");
        var nl = new Elaborator(lib).Elaborate(tb);
        var ex = Assert.Throws<InvalidOperationException>(() => CircuitRF.Core.Netlist.Vacask.VacaskPeriodic.Resolve(tb.Analyses.OfType<HarmonicBalanceAnalysis>().Single(), nl));
        Assert.Contains(missing, ex.Message);
        Assert.Contains("0.3.4", ex.Message);
    }

    /// <summary>The time-domain noise keys belong to VACASK's transient: the native and ngspice solvers refuse them by name.</summary>
    [Theory]
    [InlineData("native")]
    [InlineData("ngspice")]
    public void TransientNoise_IsRefusedWithOtherSolvers(string solver)
    {
        var (lib, tb) = new CnlReader().Read($"R:R1 a 0 R=50\nIProbe:IP a b\nR:R2 b 0 R=50\nanalysis TR1 type=tran Stop=1n Solver={solver} Noise=yes\n");
        var nl = new Elaborator(lib).Elaborate(tb);
        var ex = Assert.Throws<TransientRefusedException>(() => TransientRunner.Resolve(tb.Analyses.OfType<TransientAnalysis>().Single(), nl.ResolvedGlobals));
        Assert.Contains("VACASK", ex.Message);
    }

    /// <summary>R-vck6-1: the S-parameters of a diode driven by a large tone, read at small offsets from it: native harmonic balance against
    /// VACASK's <c>hbac</c> (one run per excited port). The complex VSWR between each port's reflection, and |ΔS| beside it for the transmission.
    /// At 0 dBm the two agree to 2e-7. At 12 dBm the diode conducts hard and the two programs' diode models differ in the large-signal state
    /// itself (DC 0.03 %, the third harmonic 0.1 %, the fourth, 50 dB down, 13 %), and the S-parameters follow it: |ΔS| 1.4e-3, reflection
    /// VSWR 1.005. The gate holds that, not an identity.</summary>
    [VacaskFact]
    public void SParametersUnderDrive_NativeAgainstHbac()
    {
        VacaskLocator.Ensure();
        foreach (var (pavl, dsMax, vswrMax) in new[] { (0, 1e-5, 1.0001), (12, 3e-3, 1.01) })
        {
            string body = $"""
                P1Tone:P1 in 0 Pavl={pavl} dBm Z=50 Freq=1 GHz Num=1
                Diode:D1 in out Is=1e-14 N=1.05 Rs=5
                R:RB out 0 R=100
                C:CO out o2 C=5 pF
                Port:P2 o2 0 Num=2 Z=50
                analysis HB1 type=hb Tone=1e9 MaxHarm=16 SSStart=1 SSStop=9 SSNpts=3 SSUnit=MHz SParams=yes
                """;
            DataSet Run(string text)
            {
                var (lib, tb) = new CnlReader().Read(text + "\n");
                var nl = new Elaborator(lib).Elaborate(tb);
                return CircuitRF.Design.Circuit.HbCircuitRun.Solve(lib, tb, nl, tb.Analyses.OfType<HarmonicBalanceAnalysis>().Single(),
                                                                  CircuitRF.Design.Circuit.HbCircuitRun.Settings(), null).Data;
            }
            var native = Run(body);
            var vac = Run(body + " Solver=vacask");
            Assert.Equal(native["S"].Axes.Select(a => a.Values.Length), vac["S"].Axes.Select(a => a.Values.Length));
            var sn = native["S"].ComplexValues; var sv = vac["S"].ComplexValues;
            double worstVswr = 1, worstDs = 0;
            for (int f = 0; f < 3; f++)
                for (int i = 0; i < 2; i++)
                    for (int j = 0; j < 2; j++)
                    {
                        var a = sn[(f * 2 + i) * 2 + j]; var b = sv[(f * 2 + i) * 2 + j];
                        worstDs = Math.Max(worstDs, (a - b).Magnitude);
                        if (i == j) worstVswr = Math.Max(worstVswr, RfHelpers.VswrFromGamma(a, b));
                    }
            output.WriteLine($"{pavl} dBm: worst reflection VSWR {worstVswr:F6}; worst |dS| {worstDs:E2}");
            Assert.True(worstVswr < vswrMax, $"{pavl} dBm: VSWR {worstVswr}");
            Assert.True(worstDs < dsMax, $"{pavl} dBm: |dS| {worstDs:E2}");
        }
    }

    /// <summary>brief S2L-3 R-s2l3-2: a resistor with Noise=off is written noisy=0, and VACASK's noise analysis then counts none of it: the attenuator's
    /// noise-wave correlation with one resistor off, native against VACASK, and the deck's line itself.</summary>
    [VacaskFact]
    public void ANoiseOffResistor_IsNoisy0_AndVacaskCountsNoneOfIt()
    {
        const string body = """
            Port:P1 a 0 Num=1 Z=50
            Port:P2 b 0 Num=2 Z=50
            R:RA a b R=100
            R:RB a 0 R=300 Noise=off
            R:RC b 0 R=250
            analysis SP1 type=sparam start=1 stop=3 npts=3 Unit=GHz
            """;
        var (native, vac) = Both(body);
        var cn = C(native, "Cs"); var cv = C(vac, "Cs");
        double scale = cn.Max(c => c.Magnitude);
        double worst = cn.Zip(cv, (a, b) => (a - b).Magnitude).Max() / scale;
        output.WriteLine($"Cs native vs VACASK with RB off: {worst:E2} of the noise");
        Assert.True(worst < 1e-6, $"{worst:E2}");

        var (_, nl, spV) = Read(body + " Noise=yes Solver=vacask\n");
        var deck = CircuitRF.Core.Netlist.Vacask.VacaskDeckWriter.Write(new CircuitRF.Core.Netlist.Vacask.VacaskDeckRequest { Netlist = nl, Analyses = [spV], BenchName = "b", Version = "t" });
        Assert.True(deck.Ok, string.Join("; ", deck.Refusals.Select(r => r.Message)));
        string line(string path) => deck.Text!.Split('\n').Single(l => l.StartsWith(deck.Names.Instances.Single(i => i.Path == path).Deck + " "));
        Assert.Contains("noisy=0", line("RB"));
        Assert.DoesNotContain("noisy=0", line("RA"));
    }
}
