// ================================================================
//  DpdRunner.cs  —  digital predistortion with the envelope engine as the plant (docs/design/dpd.md §7)
//
//  One dpd analysis = one envelope analysis of the same bench, run in-process several times:
//    1. reference x: the MOD_Source's own signal (Signal Designer), with CFR (Cfr=, the peak-cancellation clip) and a
//       smooth band limit (RefBandLimit=yes), at the DPD rate (Rate=, auto 12 x the signal bandwidth);
//    2. drive (Drive=): pin as given; pout or compression read off the PA's AM-AM: a CW harmonic-balance sweep
//       (DriveBy=cw, DpdCwSweep.cs), checked and corrected once by the no-DPD run, or ONE probe run (DriveBy=signal);
//    3. plant call: the predistorted record u is played by the MOD_Source through ModSourceModel.UseSignal on every
//       freshly elaborated netlist (nothing is written to a file or the signal cache), the envelope runs one signal record
//       (Envelope=single), and node B's fundamental is read back, rotated to record time 0 and resampled to the DPD rate;
//    4. learning (RfCore.Dpd): ILA (keep the best iteration) or ILC, with the correction bandwidth;
//    5. results, both states (no DPD, DPD) at the same output power: PSD, ACLR, EVM against the ideal symbols, NMSE
//       against the original x, AM-AM / AM-PM, CCDF, Pout, gain, drain efficiency, the iteration log and the coefficients.
//  Powers: x and u are in sqrt(W) of available power; y is node B scaled to sqrt(W) of delivered power (an IProbe's
//  0.5 Re V I*, a net's |V|^2 / 100), so AM-AM gains are power gains.
// ================================================================

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using CircuitRF.Core.Design;
using CircuitRF.Core.Devices;
using CircuitRF.Core.Elaboration;
using CircuitRF.Engine.Envelope;
using RfCore.Data;
using RfCore.Dpd;
using RfCore.Signals;

namespace CircuitRF.Engine.Dpd;

public static class DpdRunner
{
    private sealed record PlantCall(Complex[] Y, double PoutW, double PdcW, double SkipS)
    {
        /// <summary>Impairment call index and the TX LO rotation of this run (shared-LO observation).</summary>
        public int Call { get; init; }
        public Complex[]? Lo { get; init; }
        /// <summary>Case 2: node A's voltage (record rate) and its residual against the u asked for (dB).</summary>
        public Complex[]? VA { get; init; }
        public double ResidualDb { get; init; } = double.NaN;
        /// <summary>The Baseband key's places round DC in this run, and their sample rate.</summary>
        public (Complex[] V, Complex[] I)[]? Baseband { get; init; }
        public double BasebandRate { get; init; }
    }

    /// <summary>One line for the run plan (CircuitEvaluation.DescribePlanned).</summary>
    public static string Describe(DpdAnalysis a, EnvelopeAnalysis env) =>
        $"DPD '{a.Name}': {a.Get("Model")} K{a.Get("K")} M{a.Get("M")} by {a.Get("Learning")}, around envelope '{env.Name}', " +
        $"drive {a.Get("Drive")}, CFR {a.Get("Cfr")}, correction {a.Get("CorrectionBW")}";

    /// <summary>The envelope analysis a dpd analysis measures with: the one its Envelope= names, else the bench's only envelope
    /// analysis (enabled or not: a bench may keep it switched off and run only the dpd).</summary>
    public static EnvelopeAnalysis EnvelopeFor(DpdAnalysis dpa, TestBench tb)
    {
        var envs = tb.Analyses.OfType<EnvelopeAnalysis>().ToList();
        string name = dpa.Get("Envelope");
        if (name.Length > 0)
            return envs.FirstOrDefault(e => e.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                   ?? throw new DpdRefusalException(DpdDiagnostics.EnvelopeNotFound(dpa.Name, name));
        return envs.Count == 1 ? envs[0]
            : throw new DpdRefusalException(envs.Count == 0 ? DpdDiagnostics.NoEnvelope(dpa.Name) : DpdDiagnostics.EnvelopeAmbiguous(dpa.Name));
    }

    /// <summary>The directive with every numeric key written as an expression of the bench's variables evaluated.</summary>
    internal static DpdAnalysis Resolve(DpdAnalysis a, IReadOnlyDictionary<string, CircuitRF.Core.Expressions.Value> globals)
    {
        var changes = new List<KeyValuePair<string, string>>();
        foreach (var kv in a.Expressions())
        {
            try
            {
                var v = HarmonicBalance.HbEngine.BuildEvaluator(globals)
                    .EvalExpr(CircuitRF.Core.Expressions.Parser.Parse(kv.Value), HarmonicBalance.HbEngine.BuildScope(globals));
                double d = v.Kind == CircuitRF.Core.Expressions.ValueKind.Real ? v.AsReal() : v.AsComplex().Real;
                changes.Add(new(kv.Key, d.ToString("G17", CultureInfo.InvariantCulture)));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                throw new DpdRefusalException(DpdDiagnostics.BadValue(a.Name, kv.Key, kv.Value, ex.Message));
            }
        }
        return changes.Count == 0 ? a : a.With(changes);
    }

    /// <summary>
    /// Runs <paramref name="a"/>: <paramref name="fresh"/> returns a newly elaborated netlist on every call (the runner sets
    /// the source's signal on each); <paramref name="env"/> is the envelope analysis that is the measurement.
    /// </summary>
    public static DataSet Run(DpdAnalysis a, EnvelopeAnalysis env, Func<ElaboratedNetlist> fresh, RunControl? control = null,
                              Action<string>? note = null)
    {
        var inv = CultureInfo.InvariantCulture;
        if (note is { } later) note = m => { control?.Notes?.Invoke(new RunNote(false, m)); later(m); };      // said as it is known, and kept for the end
        double Num(string key) => double.Parse(a.Get(key), NumberStyles.Float, inv);
        int Int(string key) => (int)Math.Round(Num(key));
        bool Yes(string key) => a.Get(key).Equals("yes", StringComparison.OrdinalIgnoreCase);

        // ── the bench: source and envelope plan ───────────────────────────────────────────────────────
        var nl0 = fresh();
        a = Resolve(a, nl0.ResolvedGlobals);
        var src = FindSource(nl0, a.Get("Source"), a.Name);
        var srcName = src.InstanceName;
        var basePlan = EnvelopeRunner.Resolve(env, nl0.ResolvedGlobals);

        // ── reference x (unit mean power) ─────────────────────────────────────────────────────────────
        var spec0 = src.Spec;
        var sig0 = SignalCache.Get(spec0);
        double rec = sig0.RecordSeconds;
        string cfrTxt = a.Get("Cfr");
        double? cfr = cfrTxt.Equals("off", StringComparison.OrdinalIgnoreCase) ? null : double.Parse(cfrTxt, NumberStyles.Float, inv);
        var sigCfr = cfr is double c ? SignalCache.Get(spec0 with { ClipPaprDb = c }) : sig0;
        double span = sig0.InstantaneousBandwidthHz;

        // ── the plant: one single envelope, or the two-fundamental lattice (one band per carrier group) ─────────
        var lgroups = EnvelopeEngineMt.Plan([src]);
        string plantKey = a.Get("Plant").ToLowerInvariant();
        bool caseTwo = a.Get("NodeA").Trim().Length > 0;
        bool lattice = plantKey == "lattice" ||
                       (plantKey == "auto" && Yes("MultiBand") && !Yes("SubBand") && !caseTwo && lgroups.Count == 2 && !OneEnvelopeServes());
        // one envelope over both bands is the faster plant, down to a circuit of one transistor, while its record fits in memory (it keeps two
        // probes: 6 GB at 3.9 million steps) and the third-order products stay above DC
        bool OneEnvelopeServes()
        {
            var (b, hw) = GroupBands(lgroups, src.FcHz, Num("BandWindow"));
            double r = a.Get("Rate").Equals("auto", StringComparison.OrdinalIgnoreCase) ? LatticeRate(b, hw, sig0) : Num("Rate");
            return Math.Max(Math.Abs(2 * b[0].CentreHz - b[1].CentreHz), Math.Abs(2 * b[1].CentreHz - b[0].CentreHz)) < src.FcHz && rec * r * basePlan.Params.Oversample <= 4e6;
        }
        if (lattice)
        {
            if (lgroups.Count != 2) throw new DpdRefusalException(DpdDiagnostics.LatticeNeedsTwoGroups(a.Name, lgroups.Count));
            if (Yes("MultiBand") && Yes("SubBand")) throw new DpdRefusalException(DpdDiagnostics.LatticeUnsupported(a.Name, "the sub-band IM3 corrections"));
            if (caseTwo) throw new DpdRefusalException(DpdDiagnostics.LatticeUnsupported(a.Name, "a Case 2 node A"));
        }
        // the bands: user-set (centre:half-width) or automatic; the DPD and the lattice use the same ones
        double bandWindow = Num("BandWindow");
        string bandsTxt = a.Get("Bands");
        (DpdBand Band, double Hw)[]? userBands = null;
        if (!bandsTxt.Equals("auto", StringComparison.OrdinalIgnoreCase))
        {
            var ub = new List<(DpdBand, double)>();
            foreach (var item in bandsTxt.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var pr = item.Split(':');
                if (pr.Length != 2 || !double.TryParse(pr[0], NumberStyles.Float, inv, out double bc) || !double.TryParse(pr[1], NumberStyles.Float, inv, out double bh) || bh <= 0)
                    throw new DpdRefusalException(DpdDiagnostics.BadBands(a.Name, bandsTxt, $"'{item}' is not centre:half-width in Hz"));
                var inside = sig0.Carriers.Where(cr => Math.Abs(cr.OffsetHz - bc) + cr.Spec.BandwidthHz / 2 <= bh).ToList();
                if (inside.Count == 0) throw new DpdRefusalException(DpdDiagnostics.BadBands(a.Name, bandsTxt, $"no carrier lies inside the band at {bc / 1e6:0.##} MHz"));
                double occ = 2 * inside.Max(cr => Math.Abs(cr.OffsetHz - bc) + cr.Spec.BandwidthHz / 2);
                ub.Add((new DpdBand(bc, occ), bh));
            }
            ub.Sort((p1, p2) => p1.Item1.CentreHz.CompareTo(p2.Item1.CentreHz));
            foreach (var cr in sig0.Carriers)
                if (!ub.Any(b => Math.Abs(cr.OffsetHz - b.Item1.CentreHz) + cr.Spec.BandwidthHz / 2 <= b.Item2))
                    throw new DpdRefusalException(DpdDiagnostics.BadBands(a.Name, bandsTxt, $"the carrier at {cr.OffsetHz / 1e6:0.##} MHz is in no band"));
            for (int b = 1; b < ub.Count; b++)
                if (ub[b].Item1.CentreHz - ub[b - 1].Item1.CentreHz < ub[b].Item2 + ub[b - 1].Item2)
                    throw new DpdRefusalException(DpdDiagnostics.BadBands(a.Name, bandsTxt, "two windows overlap"));
            if (ub.Count is < 2 or > 4) throw new DpdRefusalException(DpdDiagnostics.BadBands(a.Name, bandsTxt, "it needs 2 to 4 bands"));
            if (lattice && ub.Count != 2) throw new DpdRefusalException(DpdDiagnostics.BadBands(a.Name, bandsTxt, "the lattice plays exactly two bands"));
            userBands = [.. ub];
        }
        // two bands far apart need the rate that holds their third-order products on either plant; 12 times the whole span is four times that for nothing
        bool twoBands = lattice || (Yes("MultiBand") && lgroups.Count == 2 && userBands is null or { Length: 2 });
        var (lbands, lhw) = !twoBands ? ([], []) : userBands is { } ubl ? ([.. ubl.Select(b => b.Band)], [.. ubl.Select(b => b.Hw)]) : GroupBands(lgroups, src.FcHz, bandWindow);
        double rate = !a.Get("Rate").Equals("auto", StringComparison.OrdinalIgnoreCase) ? Num("Rate")
                    : twoBands ? LatticeRate(lbands, lhw, sig0) : AutoRate(span, sig0);
        double rbL = lattice ? BandRateFor(2 * lhw.Max(), sig0) : 0;
        Complex[] Ref(ModulatedSignal sg)
        {
            var x = sg.Composite(rate);
            if (Yes("RefBandLimit"))
                x = DpdSignal.BandLimit(x, rate, [.. sg.Carriers.Select(cr => (cr.OffsetHz, 1.0075 * cr.OccupiedBwHz / 2, 1.075 * cr.Spec.BandwidthHz / 2))]);
            double s = 1 / Math.Sqrt(DpdMetrics.MeanPower(x));
            for (int i = 0; i < x.Length; i++) x[i] *= s;
            return x;
        }
        var xUnit = Ref(sigCfr);
        double paprOrig = SignalMeasure.PaprDb(Ref(sig0)), paprCfr = SignalMeasure.PaprDb(xUnit);
        note?.Invoke($"DPD '{a.Name}': reference {sig0.Carriers.Count} carrier(s), record {rec * 1e3:0.###} ms at {rate / 1e6:0.##} MS/s, " +
                     $"PAPR {paprOrig:0.00} dB" + (cfr is null ? "" : $" -> {paprCfr:0.00} dB after CFR"));

        // ── output node ───────────────────────────────────────────────────────────────────────────────
        string output = a.Get("Output");
        // the runs are read at the output, node A and the supplies: nothing else of them is kept
        string nodeAName = a.Get("NodeA").Trim();
        string[] read = [.. nl0.Nodes.LabeledNames.Where(n => n.Equals(output, StringComparison.OrdinalIgnoreCase) || n.Equals(nodeAName, StringComparison.OrdinalIgnoreCase))];
        var plan = basePlan with { Mode = lattice ? "lattice" : "single", Params = basePlan.Params with { StopS = rec, Only = read } };
        if (lattice && !a.Get("MixOrder").Equals("env", StringComparison.OrdinalIgnoreCase))
        {
            if (!int.TryParse(a.Get("MixOrder"), NumberStyles.Integer, inv, out int mo) || mo < 3)
                throw new DpdRefusalException(DpdDiagnostics.BadMixOrder(a.Name, a.Get("MixOrder")));
            plan = plan with { MaxMixOrder = mo };
        }
        if (lattice)
            note?.Invoke($"DPD '{a.Name}': lattice plant - bands at {string.Join(", ", lbands.Select(b => $"{b.CentreHz / 1e6:0.##}"))} MHz, " +
                         $"each played +-{lhw.Max() / 1e6:0.##} MHz at {rbL / 1e6:0.##} MS/s, mixing order {plan.MaxMixOrder}, output rebuilt from the lattice products at {rate / 1e6:0.##} MS/s");
        // the RF-cycle grid of the device equations: the engine's smallest grid for this MaxHarm, times a whole factor
        int rfPoints = RfPoints(a), rfMin = HarmonicBalance.HbFft.GridSize(plan.Params.MaxHarm, 1), rfOver = Math.Max(1, rfPoints / rfMin);
        plan = plan with { Params = plan.Params with { FftOverSample = rfOver } };
        // A stated warm-up is what a segment needs to settle, so a short record is cut into as many of that length as there are cores: the
        // four warm-ups a segment automatic asks for save work on a busy machine, and left a 0.1 ms record on two cores of ten.
        if (!lattice && plan.Segments == 0 && plan.WarmupS > 0)
            plan = plan with { Segments = (int)Math.Clamp(rec / Math.Max(plan.WarmupS, 5e-6), 1, Environment.ProcessorCount) };
        // One envelope is stepped at the DPD rate times the Accuracy's oversampling: that rate is the one whose band holds the drive and what
        // the PA makes of it. The general rule, five times a carrier's bandwidth taken up the rate ladder, read the predistorted drive as an
        // ordinary carrier and stepped a 100 MHz signal 1.6 times, and two carriers 400 MHz apart twice, as finely for nothing. A DPD rate under four times
        // the signal's span is left to that rule.
        if (!lattice && plan.Params.StepS <= 0 && rate >= 4 * span)
            plan = plan with { Params = plan.Params with { StepS = 1 / (rate * EnvelopeEngine.Oversample(plan.Params.Oversample, rate, 0.5 * span)) } };
        if (!lattice)
            note?.Invoke($"DPD '{a.Name}': {rfOver * rfMin} time points per RF cycle" + (rfPoints < rfMin ? $" (RfPoints={rfPoints}: the least for {plan.Params.MaxHarm} harmonics is {rfMin})" : ""));
        bool droppedNoted = false;
        var carrier = new CarrierSpec { Standard = CarrierStandard.File, BandwidthHz = span, FilePath = "dpd", SampleRateHz = rate };
        int nRec = xUnit.Length;
        int calls = 0;
        int impCall = 0;
        double Off(string key, double whenOff = double.NaN) => a.Get(key).Equals("off", StringComparison.OrdinalIgnoreCase) ? whenOff : Num(key);
        string? Prof(string key) => a.Get(key).Equals("off", StringComparison.OrdinalIgnoreCase) || a.Get(key).Trim().Length == 0 ? null : a.Get(key);
        var tx = new DpdTxImpairments
        {
            DacBits = (int)Off("TxDacBits", 0), DacFullScaleDb = Num("TxDacFs"), DacZoh = Yes("TxZoh"),
            DacFilterBwHz = Off("TxDacFilterBW"), DacFilterOrder = Int("TxDacFilterOrder"),
            IqGainDb = Num("TxIqGain"), IqPhaseDeg = Num("TxIqPhase"), IqSkewSeconds = Num("TxIqSkew"), LoLeakageDbc = Off("TxLoLeak"),
            PhaseNoise = Prof("TxPhaseNoise"), CfoHz = Num("TxCfo"), BbFilterBwHz = Off("TxBbBW"), BbFilterOrder = Int("TxBbOrder"), Seed = Int("ImpSeed"),
        };
        var orx = new DpdOrxImpairments
        {
            BwHz = Off("OrxBW"), Order = Int("OrxOrder"), AdcBits = (int)Off("OrxAdcBits", 0), AdcFullScaleDb = Num("OrxAdcFs"),
            IqGainDb = Num("OrxIqGain"), IqPhaseDeg = Num("OrxIqPhase"), DcDbc = Off("OrxDc"), PhaseNoise = Prof("OrxPhaseNoise"),
            SnrDb = Off("OrxSnr"), GainErrorDb = Num("OrxGainError"), Seed = Int("ImpSeed") + 1,
        };
        try { if (tx.PhaseNoise is { } tp) DpdImpairments.ParseProfile(tp); if (orx.PhaseNoise is { } op) DpdImpairments.ParseProfile(op); }
        catch (FormatException) { throw new DpdRefusalException(DpdDiagnostics.BadList(a.Name, "TxPhaseNoise / OrxPhaseNoise", (tx.PhaseNoise ?? "") + " " + (orx.PhaseNoise ?? ""))); }
        bool loShared = Yes("LoShared");
        if (tx.Any || orx.Any)
            note?.Invoke($"DPD '{a.Name}': impairments on - TX {(tx.Any ? "yes" : "no")}, ORx {(orx.Any ? "yes" : "no")}" +
                         (tx.IqGainDb != 0 || tx.IqPhaseDeg != 0 ? $", TX image rejection {DpdImpairments.ImageRejectionDb(tx.IqGainDb, tx.IqPhaseDeg):0.0} dB" : ""));

        string nodeA = a.Get("NodeA").Trim(), baseband = a.Get("Baseband").Trim();
        DpdBaseband.Place[]? places = null;
        DpdPathCompensator? comp = null;
        Complex[]? tried = null;                                           // a drive whose peaks a harder trial already covered
        bool Tried(Complex[] u) => tried is not null && u.AsSpan().SequenceEqual(tried);
        // u played by the source as one envelope
        Func<ElaboratedNetlist> Played(Complex[] u, double pu)
        {
            var native = u.Select(v => v / Math.Sqrt(pu)).ToArray();
            var sg = new ModulatedSignal(spec0 with { Carriers = [carrier], ClipPaprDb = null, ShapingFloorDbc = null },
                [new CarrierRecord { Spec = carrier, Native = native, NativeRateHz = rate, OccupiedBwHz = span, OffsetHz = 0 }], rec);
            return () => { var nl = fresh(); FindSource(nl, srcName, a.Name).UseSignal(sg, 10 * Math.Log10(pu) + 30); return nl; };
        }
        // a drive's highest peaks first, a fraction of a microsecond each: what would stop a run of many minutes stops here
        void Trial(Complex[] u, string what)
        {
            const double Warm = 0.5e-6, Half = 0.2e-6;
            if (lattice || rec < 1e-4) return;
            var at = new List<int>();
            foreach (int i in Enumerable.Range(0, u.Length).OrderByDescending(i => u[i].Magnitude))
            {
                if (at.All(j => Math.Abs(i - j) > 1e-6 * rate)) at.Add(i);
                if (at.Count >= Math.Clamp(Environment.ProcessorCount, 1, 8)) break;
            }
            control?.SetStageLabel($"{a.Name}: trial at the peaks of {what}");
            var sw = System.Diagnostics.Stopwatch.StartNew();
            double peak = 20 * Math.Log10(u[at[0]].Magnitude) + 30;
            if (EnvelopeRunner.Trial(plan, Played(u, DpdMetrics.MeanPower(u)), [.. at.Select(i => i / rate)], Warm, Half, Half, AnalysisSettings.Default, control) is { } bad)
                throw new DpdRefusalException(DpdDiagnostics.TrialFailed(a.Name, what, peak, bad.At, bad.Why));
            note?.Invoke($"DPD '{a.Name}': trial at the {at.Count} highest peaks of {what}, up to {peak:0.0} dBm in: converged ({sw.Elapsed.TotalSeconds:0} s)");
        }
        PlantCall Plant(Complex[] u0)
        {
            // two carriers far apart are several million steps, gigabytes a run: they go before the fit's own arrays come, not when memory is short
            var done = PlantRun(u0);
            if (plan.Params.StepS > 0 && rec / plan.Params.StepS > 1e6) GC.Collect();
            return done;
        }
        PlantCall PlantRun(Complex[] u0)
        {
            control?.Token.ThrowIfCancellationRequested();
            int ic = impCall++;
            var uIn = u0;
            if (comp is not null) u0 = comp.Apply(u0);                   // Case 2: the source drive that makes node A see u
            var u = DpdImpairments.ApplyTx(u0, rate, tx, ic);
            var lo = loShared ? DpdImpairments.LoRotation(u.Length, rate, tx, ic) : null;
            double pu = DpdMetrics.MeanPower(u);
            ModulatedSignal? sig;
            if (!lattice)
            {
                sig = null;
            }
            else
            {
                // one File carrier per lattice band: the record's window round the band, at the band rate
                int nL = sig0.LengthAt(rbL);
                var specs = new CarrierSpec[lbands.Length];
                var recs = new CarrierRecord[lbands.Length];
                double kept = 0;
                for (int b = 0; b < lbands.Length; b++)
                {
                    var wb = DpdBands.Split(u, rate, lbands[b], lhw[b]);
                    kept += DpdMetrics.MeanPower(wb);
                    var nat = Fft.ResamplePeriodic(wb, nL);
                    for (int k = 0; k < nat.Length; k++) nat[k] /= Math.Sqrt(pu);
                    specs[b] = new CarrierSpec { Standard = CarrierStandard.File, BandwidthHz = lbands[b].BandwidthHz, OffsetHz = lbands[b].CentreHz, FilePath = "dpd", SampleRateHz = rbL };
                    recs[b] = new CarrierRecord { Spec = specs[b], Native = nat, NativeRateHz = rbL, OccupiedBwHz = lbands[b].BandwidthHz, OffsetHz = lbands[b].CentreHz };
                }
                double lost = 10 * Math.Log10(Math.Max(1 - kept / pu, 1e-30));
                if (!droppedNoted && lost > -60)
                {
                    droppedNoted = true;
                    note?.Invoke($"DPD '{a.Name}': lattice plant - {lost:0.0} dB of the drive lies outside the two bands and is not played (a correction there, e.g. a single-band DPD's IM3 term, has no effect)");
                }
                sig = new ModulatedSignal(spec0 with { Carriers = [.. specs], ClipPaprDb = null, ShapingFloorDbc = null }, recs, rec);
            }
            double pavgDbm = 10 * Math.Log10(pu) + 30;
            string which = calls == 0 ? "the signal" : $"drive {calls + 1}";
            if (!Tried(u0)) { Trial(u, which); }
            control?.SetStageLabel($"{a.Name}: envelope run {calls + 1}, {pavgDbm:0.0} dBm in");
            ElaboratedNetlist Elab()
            {
                var nl = fresh();
                FindSource(nl, srcName, a.Name).UseSignal(sig!, pavgDbm);
                return nl;
            }
            var elab = sig is null ? Played(u, pu) : Elab;
            var p = plan;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                var (r, skip, _) = EnvelopeRunner.Record(p, elab, AnalysisSettings.Default, control, note);
                calls++;
                int per = (int)Math.Round(rec / r.StepS);
                int i0 = 0;
                while (i0 < r.Time.Length && r.Time[i0] < skip - 1e-15) i0++;
                if (r.Time.Length - i0 < per)
                {
                    p = plan with { Params = plan.Params with { StopS = rec + skip + 2 * r.StepS } };   // one more run, covering the settle skip
                    continue;
                }
                Complex[] Rot(Complex[] v)
                {
                    var o = new Complex[per];
                    for (int k = 0; k < per; k++) o[(i0 + k) % per] = v[i0 + k];   // record time of sample i0 + k, periodic
                    return o;
                }
                Complex[] y; Complex[]? cur;
                int len;
                if (!lattice)
                {
                    var (v, iC) = OutputSeries(r, output, a.Name);
                    y = Rot(v); cur = iC is null ? null : Rot(iC); len = per;
                }
                else
                {
                    // the composite round the carrier: every lattice product of the fundamental zone (k1 + k2 = 1: the
                    // carriers, IM3, IM5, ...) shifted to its offset from Fc, at the DPD rate
                    if (r.MixTones is null || r.MixFreqHz is null) throw new DpdRefusalException(DpdDiagnostics.LatticeNeedsTwoGroups(a.Name, 1));
                    y = new Complex[nRec]; cur = null; len = nRec;
                    // The lattice keeps one of each conjugate pair: a product stored as (k1,k2) with k1 + k2 = -1 (e.g. (1,-2)
                    // at f1 - 2 f2 < 0) is the fundamental-zone product (-k1,-k2) (2 f2 - f1), read conjugated at -f.
                    for (int m = 0; m < r.MixTones.Length; m++)
                    {
                        int zone = r.MixTones[m].Sum();
                        if (zone is not (1 or -1)) continue;
                        double df = zone * r.MixFreqHz[m] - src.FcHz;
                        if (Math.Abs(df) >= 0.5 * rate) continue;
                        var (v, iC) = OutputSeries(r, output, a.Name, m);
                        if (zone < 0) { v = [.. v.Select(Complex.Conjugate)]; if (iC is not null) iC = [.. iC.Select(Complex.Conjugate)]; }
                        var vr = Fft.ResamplePeriodic(Rot(v), nRec);
                        var ir = iC is null ? null : Fft.ResamplePeriodic(Rot(iC), nRec);
                        if (ir is not null) cur ??= new Complex[nRec];
                        double w = 2 * Math.PI * df / rate;
                        for (int k = 0; k < nRec; k++)
                        {
                            var e = Complex.FromPolarCoordinates(1, w * k);
                            y[k] += vr[k] * e;
                            if (ir is not null) cur![k] += ir[k] * e;
                        }
                    }
                }
                double pw = 0, vv = 0;
                for (int k = 0; k < len; k++)
                {
                    vv += y[k].Real * y[k].Real + y[k].Imaginary * y[k].Imaginary;
                    pw += cur is null ? (y[k].Real * y[k].Real + y[k].Imaginary * y[k].Imaginary) / 100.0
                                      : 0.5 * (y[k] * Complex.Conjugate(cur[k])).Real;
                }
                pw /= len; vv /= len;
                var yr = lattice ? y : Fft.ResamplePeriodic(y, nRec);
                double sc = Math.Sqrt(Math.Max(pw, 1e-30) / Math.Max(vv, 1e-300));
                for (int k = 0; k < yr.Length; k++) yr[k] *= sc;                   // node voltage -> sqrt(W) delivered
                double pdc = 0;
                for (int s = 0; s < r.SupplyNames.Length; s++)
                {
                    double acc = 0;
                    for (int k = i0; k < i0 + per; k++) acc += r.SupplyCurrent[k][s];
                    pdc += -r.SupplyVoltage[s] * acc / per;      // branch current flows + node -> source; a supply delivers -V*I (EnvelopeDataSet)
                }
                note?.Invoke($"DPD '{a.Name}': envelope run {calls}: Pavg {pavgDbm:0.00} dBm -> Pout {10 * Math.Log10(pw) + 30:0.00} dBm");
                Complex[]? va = null;
                if (nodeA.Length > 0)
                {
                    var (vA0, _) = NodeSeries(r, nodeA, a.Name);
                    var vr = new Complex[per];
                    for (int k = 0; k < per; k++) vr[(i0 + k) % per] = vA0[i0 + k];
                    va = Fft.ResamplePeriodic(vr, nRec);
                }
                if (baseband.Length > 0 && !lattice) places ??= DpdBaseband.Places(baseband, r.IProbeNames, a.Name);
                return new PlantCall(yr, pw, pdc, skip)
                {
                    Baseband = places is null ? null : DpdBaseband.Record(r, places, i0, per), BasebandRate = 1 / r.StepS,
                    Call = ic, Lo = lo, VA = va,
                    ResidualDb = va is null || comp is null ? double.NaN : DpdPathCompensator.ResidualDb(uIn, va),
                };
            }
            throw new DpdRefusalException(DpdDiagnostics.RecordTooShort(a.Name));
        }

        // ── the static AM-AM from a CW power sweep; null = use the signal probe ───────────────────────────────────
        DpdCwCurve? CwCurve(bool forPout)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var nl = fresh();
            double compDb = Num("Comp"), top = forPout ? Num("Pout") + paprCfr + 0.5 : double.NaN;
            bool peak = a.Get("CompRef").Equals("peak", StringComparison.OrdinalIgnoreCase);
            bool Enough(IReadOnlyList<double> p, IReadOnlyList<double> g)
            {
                if (g.Count < 8) return false;
                if (forPout) return p[^1] + g[^1] >= top || g[^1] <= g.Max() - 6;          // the target's peaks covered, or saturated
                return g[^1] <= (peak ? g.Max() : g.Take(5).Average()) - compDb - 1;
            }
            var c = DpdCwSweep.Run(nl, FindSource(nl, srcName, a.Name), output, plan.Params.MaxHarm, rfPoints, src.PavgDbm - 25, Enough, control?.Child());
            note?.Invoke(c is null
                ? $"DPD '{a.Name}': the CW sweep did not reach the drive ({sw.Elapsed.TotalSeconds:0.0} s); one run with the signal finds it instead"
                : $"DPD '{a.Name}': CW sweep {c.PinDbm[0]:0.0} .. {c.PinDbm[^1]:0.0} dBm, {c.PinDbm.Length} points in {sw.Elapsed.TotalSeconds:0.0} s: gain {c.GainDb[0]:0.00} dB small-signal, {c.GainDb.Max():0.00} dB peak, up to {c.PinDbm[^1] + c.GainDb[^1]:0.0} dBm out");
            return c;
        }

        // ── model (refused before any circuit run when too large) ─────────────────────────────────────────
        if (Yes("MultiBand") && userBands is null && sig0.Carriers.Count is < 2 or > 4)       // refused before any circuit run
            throw new DpdRefusalException(DpdDiagnostics.MultiBandNeedsCarriers(a.Name, sig0.Carriers.Count));
        var setup = Setup(a);
        var spec = setup.Spec; var nn = setup.Net; var prune = setup.Prune; var solver = setup.Solver; var grid = setup.Grid;
        bool sweepOn = a.Get("Sweep").Equals("models", StringComparison.OrdinalIgnoreCase);

        // ── Case 2: source -> node A compensator, from a low-drive run (before the drive is set: the probes go through it) ─
        if (nodeA.Length > 0)
        {
            // wideband probe: the DPD output spans ~5x the signal, so the path is identified over 80 % of the DPD rate
            var sLow = Scale(DpdPathCompensator.Multisine(nRec, rate, 0.8 * rate), src.PavgDbm + Num("NodeAProbe"));
            var pcLow = Plant(sLow);
            comp = DpdPathCompensator.Fit(sLow, pcLow.VA!, Int("NodeATaps"));
            note?.Invoke($"DPD '{a.Name}': node A '{nodeA}': source -> A FIR fitted ({Int("NodeATaps")} taps, fit {comp.FitNmseDb:0.0} dB, " +
                         $"|H(0)| {comp.H0.Magnitude:0.###} V per sqrt(W)); uncompensated residual {DpdPathCompensator.ResidualDb(sLow, pcLow.VA!):0.0} dB (wideband probe, {0.8 * rate / 1e6:0} MHz)");
        }

        // ── drive ─────────────────────────────────────────────────────────────────────────────────────
        string drive = a.Get("Drive").ToLowerInvariant();
        double pinDbm;
        object? driveInfo = null;
        DpdCwCurve? sweep = null;
        double targetDbm = double.NaN, pCompDbm = double.NaN;
        double peakShort = 0;                                            // the signal's peaks over the most the amplifier gives, held there
        bool checkPout = false;                                          // the no-DPD run checks (and corrects once) the drive
        if (drive == "pin")
            pinDbm = a.Values.TryGetValue("Pin", out var pinTxt) && pinTxt.Trim().Length > 0 ? Num("Pin") : src.PavgDbm;
        else
        {
            double probeDbm = a.Get("Probe").Equals("auto", StringComparison.OrdinalIgnoreCase) ? src.PavgDbm + 6 : Num("Probe");
            string known = drive == "pout" ? a.Get("KnownGain").Trim() : "";
            Complex[] xp, ya;
            var curve = known.Length > 0 || comp is not null || !a.Get("DriveBy").Equals("cw", StringComparison.OrdinalIgnoreCase) ? null : CwCurve(drive == "pout");
            if (known.Length > 0)
            {
                // a constant gain: the estimate below gives Pin = Pout - KnownGain
                double gk = Math.Pow(10, Num("KnownGain") / 20);
                xp = Scale(xUnit, Num("Pout") - Num("KnownGain"));
                ya = [.. xp.Select(v => v * gk)];
                checkPout = true;
            }
            else if (curve is not null)
            {
                probeDbm = curve.PinDbm[^1] - paprCfr;                          // the signal with its peaks at the top of the sweep
                xp = Scale(xUnit, probeDbm);
                ya = curve.Apply(xp);
                checkPout = true;
            }
            else
            {
                xp = Scale(xUnit, probeDbm);
                var pc = Plant(xp);
                var al = DpdAlign.Align(xp, pc.Y, 64, true);
                ya = DpdAlign.Undo(pc.Y, al, true, divideGain: false);
            }
            if (drive == "pout")
            {
                targetDbm = Num("Pout");
                if (curve is not null && Int("Iterations") > 0
                    && curve.PinDbm.Zip(curve.GainDb, (pi, gi) => pi + gi).Max() is var top)
                    peakShort = DpdPeaks.Short(a.Name, src.FcHz, targetDbm, paprCfr, top, control, note);
            }
            else
            {
                DpdCompressionPoint cp;
                try { cp = DpdCompression.Find(xp, ya, Num("Comp"), a.Get("CompRef").Equals("peak", StringComparison.OrdinalIgnoreCase)); }
                catch (Exception ex) when (ex is InvalidOperationException or ArgumentException) { throw new DpdRefusalException(DpdDiagnostics.NoCompression(a.Name, Num("Comp"), probeDbm)); }
                pCompDbm = cp.PoutInstDb + 30;
                double papr = a.Get("PaprRef").Equals("cfr", StringComparison.OrdinalIgnoreCase) ? paprCfr : paprOrig;
                targetDbm = pCompDbm - papr;
                note?.Invoke($"DPD '{a.Name}': P{Num("Comp"):0.#}dB {pCompDbm:0.00} dBm (gain {cp.SmallSignalGainDb:0.00} dB small-signal, " +
                             $"{cp.PeakGainDb:0.00} dB peak) - PAPR {papr:0.00} dB -> target Pout {targetDbm:0.00} dBm");
            }
            var est = DpdDrive.ScaleForPout(xUnit, xp, ya, Math.Pow(10, (targetDbm - 30) / 10));
            pinDbm = 20 * Math.Log10(est.Scale) + 30;
            driveInfo = new { probeDbm, predictedDbm = 10 * Math.Log10(est.PredictedMeanPower) + 30 };
            sweep = curve;
        }
        var x0 = Scale(xUnit, pinDbm);
        // the DPD's peaks held to what the PA can follow: a polynomial fitted below saturation asks for any drive above it
        double mostIn = a.Get("PeakLimit").ToLowerInvariant() switch
        {
            "off" => double.PositiveInfinity,
            "auto" => sweep is not null ? Math.Min(sweep.PinDbm[^1], sweep.PinFor(targetDbm + paprCfr) + 1) : pinDbm + paprCfr + 8,
            _ => Num("PeakLimit"),
        };
        double most = Math.Pow(10, (mostIn - 30) / 20);
        // the predistorter the static curve asks for, and a trial at the peaks it plays, before the first long run
        if (sweep is not null && nn is null && !lattice && !Yes("MultiBand") && Int("Iterations") > 0)
        {
            var u = DpdIla.Run(sweep.Apply, x0, new DpdIlaOptions
            {
                Model = spec, Iterations = 1, Periodic = true, MaxLag = 64, SampleRateHz = rate, Solver = solver, MaxAmplitude = most,
            }).U;
            Trial(u, "the signal with the DPD the power sweep predicts");
            tried = x0;
        }
        // the no-DPD run is needed anyway: run it now as the check of an estimated drive, and reuse it when it is close enough
        PlantCall? noDpd = null;
        if (checkPout && !Yes("IqCorrector"))
        {
            double tol = Num("PoutTol");
            noDpd = Plant(x0);
            double err = 10 * Math.Log10(noDpd.PoutW) + 30 - targetDbm, shown = Math.Round(err, 2) + 0.0;
            if (Math.Abs(err) > tol)
            {
                var al = DpdAlign.Align(x0, noDpd.Y, 64, true);
                var est = DpdDrive.ScaleForPout(xUnit, x0, DpdAlign.Undo(noDpd.Y, al, true, divideGain: false), Math.Pow(10, (targetDbm - 30) / 10));
                double was = pinDbm;
                pinDbm = 20 * Math.Log10(est.Scale) + 30;
                if (pinDbm > mostIn)
                    throw new DpdRefusalException(DpdDiagnostics.OutOfReach(a.Name, -shown, was, mostIn));
                x0 = Scale(xUnit, pinDbm);
                noDpd = null;
                note?.Invoke($"DPD '{a.Name}': drive check: Pout {shown:+0.00;-0.00;0.00} dB from the target, over the {tol:0.##} dB tolerance: Pin {was:0.00} -> {pinDbm:0.00} dBm, the no-DPD run is repeated");
            }
            else note?.Invoke($"DPD '{a.Name}': drive check: Pout {shown:+0.00;-0.00;0.00} dB from the target, kept; average gain {targetDbm + err - pinDbm:0.00} dB (KnownGain for the next run of this design)");
        }
        if (comp is not null && a.Get("NodeAComp").Equals("mp", StringComparison.OrdinalIgnoreCase))
        {
            var pcMp = Plant(x0);
            double fd = comp.FitMp(x0, pcMp.VA!, DpdModelSpec.Mp(5, 4));
            note?.Invoke($"DPD '{a.Name}': node A MP compensator fitted at the drive (fit {fd:0.0} dB; FIR residual there {pcMp.ResidualDb:0.0} dB)");
        }

        // ── learning ──────────────────────────────────────────────────────────────────────────────────
        var gain = a.Get("Gain").ToLowerInvariant() switch
        {
            "small_signal" => DpdGainMode.SmallSignal,
            "peak" => DpdGainMode.PeakPreserving,
            _ => DpdGainMode.TargetPout,
        };
        string cbwTxt = a.Get("CorrectionBW");
        double cbw = cbwTxt.Equals("full", StringComparison.OrdinalIgnoreCase) ? double.NaN : Num("CorrectionBW");
        if (!double.IsNaN(cbw) && cbw < 3 * span)
            note?.Invoke($"DPD '{a.Name}': correction bandwidth {cbw / 1e6:0.#} MHz is under 3x the signal's {span / 1e6:0.#} MHz: " +
                         "the distortion beyond it stays uncorrected and shows as a slope back to the PA's own skirt");
        var calls_ = new List<PlantCall>();
        DpdIqCorrector? iqc = null;
        Complex[] PlantY(Complex[] u)
        {
            PlantCall pc;
            if (u.Count(v => v.Magnitude > 0.999999 * most) is > 0 and var held)
                note?.Invoke($"DPD '{a.Name}': {held} of {u.Length} samples of the drive are held at {mostIn:0.0} dBm in (PeakLimit)");
            if (noDpd is not null && iqc is null && u.AsSpan().SequenceEqual(x0)) { pc = noDpd; noDpd = null; }
            else pc = Plant(iqc is null ? u : iqc.Apply(u));
            calls_.Add(pc);
            return DpdImpairments.ApplyOrx(pc.Y, rate, orx, pc.Call, pc.Lo);     // what the identification sees
        }
        if (Yes("IqCorrector"))
        {
            // the separate IQ corrector, fitted on one no-DPD run at the drive (u = x0 -> observed y/G)
            var pc0 = Plant(x0);
            var yo = DpdImpairments.ApplyOrx(pc0.Y, rate, orx, pc0.Call, pc0.Lo);
            var al0 = DpdAlign.Align(x0, yo, 64, true);
            iqc = DpdIqCorrector.Fit(x0, DpdAlign.Undo(yo, al0, true, divideGain: true), Int("IqTaps"));
            note?.Invoke($"DPD '{a.Name}': IQ corrector fitted ({Int("IqTaps")} taps), image rejection seen {iqc.ImageRejectionDb:0.0} dB");
        }

        Complex g; double delay; Complex[] u1; int best; double[] nmseIter; DpdModel? model = null;
        string learning = a.Get("Learning").ToUpperInvariant();
        PlantCall? ilcBound = null;
        int multiCoeffs = 0;
        IReadOnlyList<CarrierRecord> carriers0() => sig0.Carriers;
        DpdIlaOptions IlaOptions(DpdModelSpec s) => new()
        {
            Model = s, Iterations = Int("Iterations"), Step = Num("Step"), StopDeltaNmseDb = Num("StopNmse"), RollbackDb = Num("Rollback"),
            TrainFraction = Num("Train"), Periodic = true, MaxLag = 64, GainMode = gain, SampleRateHz = rate, CorrectionBandwidthHz = cbw,
            CorrectionRolloff = Num("Rolloff"), Solver = solver, Prune = prune, PruneTerms = Int("PruneTerms"), MaxAmplitude = most,
        };
        DpdNeuralNet? net = null;
        bool multi = Yes("MultiBand");
        DpdBand[] mbands = userBands is { } um ? [.. um.Select(b => b.Band)] : [.. carriers0().Select(cr => new DpdBand(cr.OffsetHz, cr.Spec.BandwidthHz))];
        double[] mhw = userBands is { } uh ? [.. uh.Select(b => b.Hw)] : DpdBands.AutoHalfWidths(mbands, bandWindow);
        string mixTxt = a.Get("BandMix");
        int mixK = mixTxt.Equals("off", StringComparison.OrdinalIgnoreCase) ? 0 : mixTxt.Equals("auto", StringComparison.OrdinalIgnoreCase) ? (mbands.Length >= 3 ? Int("K") : 0) : Int("BandMix");
        string brTxt = a.Get("BandRate");
        double bandRate = !multi || brTxt.Equals("full", StringComparison.OrdinalIgnoreCase) ? 0
                        : brTxt.Equals("auto", StringComparison.OrdinalIgnoreCase) ? BandRateFor(2 * mhw.Max(), sig0)
                        : Num("BandRate");
        if (bandRate >= rate) bandRate = 0;
        if (nn is not null && !multi)
        {
            if (learning == "ILC")
            {
                var ri = DpdIlc.Run(PlantY, x0, new DpdIlcOptions
                {
                    Iterations = Int("Iterations"), Step = Num("Step"), Periodic = true, MaxLag = 64, GainMode = gain,
                    MaxAmplitude = 2.5 * x0.Max(v => v.Magnitude), SampleRateHz = rate, CorrectionBandwidthHz = cbw, CorrectionRolloff = Num("Rolloff"),
                });
                ilcBound = calls_[^1];
                net = new DpdNeuralNet(nn);
                int te = (int)Math.Round(x0.Length * Math.Clamp(Num("Train"), 0.05, 1.0));
                net.Train(x0, ri.U, 0, te);
                u1 = net.Apply(x0);
                var yo = PlantY(u1);
                g = ri.Gain; delay = ri.DelaySamples; best = calls_.Count - 1;
                nmseIter = [.. ri.NmseDb, DpdMetrics.NmseDbAligned(x0, DpdAlign.Undo(yo, new DpdAlignResult(ri.DelaySamples, ri.Gain, 0), true, true))];
            }
            else
            {
                var rn = DpdNnIla.Run(PlantY, x0, new DpdNnIlaOptions
                {
                    Net = nn, Iterations = Int("Iterations"), StopDeltaNmseDb = Num("StopNmse"), RollbackDb = Num("Rollback"), TrainFraction = Num("Train"),
                });
                net = rn.Net; g = rn.Gain; delay = rn.DelaySamples; u1 = rn.U; best = rn.BestIteration; nmseIter = rn.NmseDb;
            }
            note?.Invoke($"DPD '{a.Name}': {nn.Kind} {string.Join("x", nn.Hidden)} x {nn.Taps} taps, {net.ParameterCount} parameters, {net.FlopsPerSample} flop/sample");
        }
        else if (multi)
        {
            var r = DpdMultiBandIla.Run(PlantY, x0, new DpdMultiBandOptions
            {
                Bands = mbands, SampleRateHz = rate, K = Int("K"), M = Int("M"), Iterations = Int("Iterations"), Step = Num("Step"),
                StopDeltaNmseDb = Num("StopNmse"), RollbackDb = Num("Rollback"), TrainFraction = Num("Train"), Solver = solver,
                SubBands = Yes("SubBand"), SubBandK = Int("SubBandK"), BandRateHz = bandRate, BandTaper = Num("BandTaper"), HalfWidthsHz = mhw, MixK = mixK,
            });
            g = r.Gain; delay = r.DelaySamples; u1 = r.U; best = r.BestIteration; nmseIter = r.NmseDb;
            multiCoeffs = r.CoeffCount;
            note?.Invoke($"DPD '{a.Name}': multi-band DPD, {mbands.Length} bands" + (Yes("SubBand") ? " + IM3 sub-bands" : "") + $", {r.CoeffCount} coefficients" + (r.MixCoeffCount > 0 ? $" ({r.MixCoeffCount} in-band mixing)" : "") +
                         $", each band at {(bandRate > 0 ? bandRate : rate) / 1e6:0.##} MS/s");
        }
        else if (learning == "ILC")
        {
            bool fitIt = Yes("IlcFit");
            var r = DpdIlc.Run(PlantY, x0, new DpdIlcOptions
            {
                Iterations = Int("Iterations"), Step = Num("Step"), Periodic = true, MaxLag = 64, GainMode = gain,
                MaxAmplitude = 2.5 * x0.Max(v => v.Magnitude), SampleRateHz = rate, CorrectionBandwidthHz = cbw, CorrectionRolloff = Num("Rolloff"),
                FitModel = fitIt ? spec : null, FitSolver = solver, Prune = prune, PruneTerms = Int("PruneTerms"), TrainFraction = Num("Train"),
            });
            g = r.Gain; delay = r.DelaySamples;
            if (r.Model is not null)
            {
                ilcBound = calls_[^2];
                u1 = r.UFit!; best = calls_.Count - 1; model = r.Model;
                nmseIter = [.. r.NmseDb, r.NmseFitDb];
            }
            else { u1 = r.U; best = calls_.Count - 1; nmseIter = r.NmseDb; }
        }
        else
        {
            var r = learning == "DLA" ? DpdDla.Run(PlantY, x0, IlaOptions(spec)) : DpdIla.Run(PlantY, x0, IlaOptions(spec));
            g = r.Gain; delay = r.DelaySamples; u1 = r.U; best = r.BestIteration; model = r.Model;
            nmseIter = [.. r.Log.Select(l => l.NmseValDb)];
        }

        // ── results ───────────────────────────────────────────────────────────────────────────────────
        var s0 = calls_[0]; var s1 = calls_[Math.Min(best, calls_.Count - 1)];
        var ds = new DataSet();
        var stateAxis = new Axis("state", [0, 1], "", ["no DPD", "DPD"]);
        var ys = new[] { s0.Y, s1.Y };
        var states = new[] { s0, s1 };
        var carriers = sig0.Carriers;
        // EVM, NMSE and AM-AM / AM-PM as a signal analyser measures them: carrier frequency tracked (a TX CFO taken off), phase noise left in
        Complex[] Track(Complex[] y) => tx.CfoHz == 0 ? y : [.. y.Select((v, i) => v * Complex.FromPolarCoordinates(1, -2 * Math.PI * tx.CfoHz * i / rate))];
        var aligns = ys.Select(y => DpdAlign.Align(x0, Track(y), 64, true)).ToArray();

        // PSD (dBm/Hz) of the output in both states, and of x G and u G for reference
        int nseg = Math.Min(DpdMetrics.SpectrumLength(rate), nRec);
        var (f, _) = SignalMeasure.Welch(ys[0], rate, nseg);
        var order = Enumerable.Range(0, f.Length).OrderBy(i => f[i]).ToArray();
        double[] Psd(Complex[] y) { var (_, p) = SignalMeasure.Welch(y, rate, nseg); return [.. order.Select(i => 10 * Math.Log10(Math.Max(p[i], 1e-30)) + 30)]; }
        var freqAxis = new Axis("freq", [.. order.Select(i => f[i])], "Hz");
        ds.Add("PSD", new DataCube([stateAxis, freqAxis], [.. Psd(ys[0]), .. Psd(ys[1])]) { Unit = "dBm/Hz" });
        ds.Add("PSD_ref", new DataCube([new Axis("signal", [0, 1], "", ["x G", "u G"]), freqAxis],
            [.. Psd([.. x0.Select(v => v * g)]), .. Psd([.. u1.Select(v => v * g)])]) { Unit = "dBm/Hz" });

        // ACLR per carrier, EVM against the ideal symbols
        string[] aclrLabels = ["Pch_dBm", "ACPR1L", "ACPR1U", "ACPR2L", "ACPR2U"];
        (double Pct, (Complex[], Complex[]) Symbols) Evm(Complex[] y, CarrierRecord cr)
        {
            try
            {
                if (SignalEvm.Demodulate(cr, rec, Track(y), rate, 0, cr.OffsetHz, out _) is { } d) { var q = SignalEvm.Evaluate(d); return (q.RmsPercent, (q.Received, q.Ideal)); }
            }
            catch (ArgumentException) { }
            return (double.NaN, ([], []));
        }
        var aclr = new List<double>(); var evm = new List<double>();
        var symbols = new List<(Complex[] Points, Complex[] Ideal)>();                  // the constellation of each state and carrier
        foreach (var y in ys)
            foreach (var cr in carriers)
            {
                var ac = SignalMeasure.Aclr(y, rate, cr.Spec, cr.OffsetHz, nseg);
                aclr.AddRange([10 * Math.Log10(Math.Max(ac.ChannelPower, 1e-30)) + 30, ac.Acpr1L, ac.Acpr1U, ac.Acpr2L, ac.Acpr2U]);
                var (e, sym) = Evm(y, cr);
                evm.Add(e); symbols.Add(sym);
            }
        var carrierAxis = new Axis("carrier", Index(carriers.Count), "", [.. carriers.Select(cr => cr.Spec.Label)]);
        // image of each off-centre carrier: its channel power mirrored about the LO, relative to the carrier (IQ imbalance)
        if (carriers.Any(cr => Math.Abs(cr.OffsetHz) > cr.Spec.BandwidthHz / 2))
        {
            var img = new List<double>();
            foreach (var y in ys)
                foreach (var cr in carriers)
                {
                    double pc = SignalMeasure.Aclr(y, rate, cr.Spec, cr.OffsetHz, nseg).ChannelPower;
                    double pm = SignalMeasure.Aclr(y, rate, cr.Spec, -cr.OffsetHz, nseg).ChannelPower;
                    img.Add(Math.Abs(cr.OffsetHz) > cr.Spec.BandwidthHz / 2 ? 10 * Math.Log10(Math.Max(pm, 1e-30) / Math.Max(pc, 1e-30)) : double.NaN);
                }
            ds.Add("Image_dBc", new DataCube([stateAxis, carrierAxis], img.ToArray()) { Unit = "dBc" });
        }
        if (places is not null && s0.Baseband is { } b0 && s1.Baseband is { } b1) DpdBaseband.Add(ds, stateAxis, places, [b0, b1], s0.BasebandRate);
        else if (baseband.Length > 0) note?.Invoke($"DPD '{a.Name}': Baseband is not reported for carriers in two tone groups");
        if (iqc is not null) ds.Add("__DpdIqCorrectorIrr_dB", DataCube.Scalar(iqc.ImageRejectionDb));
        if (carriers.Count == 2)
        {
            // cross-band intermodulation: the IM3 / IM5 bands of two carriers, relative to the nearer carrier's channel
            double f1 = carriers[0].OffsetHz, f2 = carriers[1].OffsetHz, bw = Math.Max(carriers[0].Spec.BandwidthHz, carriers[1].Spec.BandwidthHz);
            var prods = new (string, double, double)[] { ("IM3L", 2 * f1 - f2, f1), ("IM3U", 2 * f2 - f1, f2), ("IM5L", 3 * f1 - 2 * f2, f1), ("IM5U", 3 * f2 - 2 * f1, f2) };
            var keep = prods.Where(p => Math.Abs(p.Item2) < rate / 2 - bw / 2).ToArray();
            var im = new List<double>();
            foreach (var y in ys) foreach (var (_, fp, fr) in keep) im.Add(DpdMultiBandIla.RelPowerDb(y, rate, fp, fr, bw));
            ds.Add("IM_dBc", new DataCube([stateAxis, new Axis("product", Index(keep.Length), "", [.. keep.Select(p => p.Item1)])], im.ToArray()) { Unit = "dBc" });
        }
        if (multiCoeffs > 0) ds.Add("__DpdCoeffs", DataCube.Scalar(multiCoeffs));
        if (net is not null) { ds.Add("__DpdCoeffs", DataCube.Scalar(net.ParameterCount)); ds.Add("__DpdFlops", DataCube.Scalar(net.FlopsPerSample)); }
        ds.Add("ACLR", new DataCube([stateAxis, carrierAxis, new Axis("metric", Index(5), "", aclrLabels)], aclr.ToArray()));
        ds.Add("EVM_pct", new DataCube([stateAxis, carrierAxis], evm.ToArray()) { Unit = "%" });
        AddConstellation(ds, stateAxis, carrierAxis, symbols);
        // the whole signal: every carrier's symbols together, the total channel power and the worst carrier's ACPR. One carrier or
        // several give the same shapes, so one data display reads both.
        double Pooled(IEnumerable<(double Pct, int Symbols)> parts)
        {
            var q = parts.Where(v => v.Symbols > 0 && !double.IsNaN(v.Pct)).ToArray();
            return q.Length == 0 ? double.NaN : Math.Sqrt(q.Sum(v => v.Pct * v.Pct * v.Symbols) / q.Sum(v => (double)v.Symbols));
        }
        double[] PerState(List<double> pct) => [.. Enumerable.Range(0, 2).Select(s => Pooled(Enumerable.Range(s * carriers.Count, carriers.Count).Select(j => (pct[j], symbols[j].Points.Length))))];
        var whole = new List<double>();
        for (int s = 0; s < 2; s++)
            for (int k = 0; k < 5; k++)
            {
                var v = Enumerable.Range(0, carriers.Count).Select(c => aclr[(s * carriers.Count + c) * 5 + k]).ToArray();
                whole.Add(k == 0 ? 10 * Math.Log10(v.Sum(q => Math.Pow(10, q / 10))) : v.Max());
            }
        ds.Add("ACLR_all", new DataCube([stateAxis, new Axis("metric", Index(5), "", aclrLabels)], whole.ToArray()));
        ds.Add("EVM_all_pct", new DataCube([stateAxis], PerState(evm)) { Unit = "%" });
        // the same read against the input signal's own symbols (x, after CFR) in place of the ideal points: what the PA and the DPD
        // add, with the CFR's own error taken out. Drawn about the ideal points: ideal + (received - input).
        {
            var input = carriers.Select(cr => Evm(x0, cr).Symbols).ToArray();
            var against = new List<(Complex[] Points, Complex[] Ideal)>(); var evmIn = new List<double>();
            for (int j = 0; j < symbols.Count; j++)
            {
                var (got, ideal) = symbols[j]; var sent = input[j % carriers.Count].Item1;
                if (got.Length == 0 || sent.Length != got.Length) { against.Add(([], [])); evmIn.Add(double.NaN); continue; }
                Complex num = Complex.Zero; double den = 0, err = 0;
                for (int i = 0; i < got.Length; i++) { num += got[i] * Complex.Conjugate(sent[i]); den += sent[i].Real * sent[i].Real + sent[i].Imaginary * sent[i].Imaginary; }
                var c0 = num / den; var pts = new Complex[got.Length];
                for (int i = 0; i < got.Length; i++) { var d = got[i] / c0 - sent[i]; pts[i] = ideal[i] + d; err += d.Real * d.Real + d.Imaginary * d.Imaginary; }
                against.Add((pts, ideal)); evmIn.Add(100 * Math.Sqrt(err / den));
            }
            ds.Add("EVMin_pct", new DataCube([stateAxis, carrierAxis], evmIn.ToArray()) { Unit = "%" });
            AddConstellation(ds, stateAxis, carrierAxis, against, "ConstIn", null);
            ds.Add("EVMin_all_pct", new DataCube([stateAxis], PerState(evmIn)) { Unit = "%" });
        }

        double SrcDbm(Complex[] u) => 10 * Math.Log10(DpdMetrics.MeanPower(comp is null ? u : comp.Apply(u))) + 30;
        double[] pinState = comp is null ? [pinDbm, SrcDbm(u1)] : [SrcDbm(x0), SrcDbm(u1)];
        if (comp is not null)
        {
            ds.Add("NodeA_residual_dB", new DataCube([new Axis("iteration", Index(calls_.Count), "")], [.. calls_.Select(cl => cl.ResidualDb)]) { Unit = "dB" });
            ds.Add("NodeA_H", new DataCube([new Axis("tap", [.. Enumerable.Range(0, comp.H.Length).Select(i => (double)(i - comp.H.Length / 4))], "")], comp.H));
            ds.Add("__DpdNodeAFit_dB", DataCube.Scalar(comp.FitNmseDb));
            double worst = calls_.Max(cl => double.IsNaN(cl.ResidualDb) ? double.NegativeInfinity : cl.ResidualDb);
            if (worst > -30) note?.Invoke($"DPD '{a.Name}': node A residual reached {worst:0.0} dB, above -30 dB: node A does not follow u closely (try NodeAComp=mp or more taps)");
        }
        ds.Add("Pin_dBm", new DataCube([stateAxis], pinState) { Unit = "dBm" });
        ds.Add("Pavg_dBm", new DataCube([stateAxis], [.. states.Select(s => 10 * Math.Log10(s.PoutW) + 30)]) { Unit = "dBm" });
        ds.Add("Gt_dB", new DataCube([stateAxis], [.. states.Select((s, i) => 10 * Math.Log10(s.PoutW) + 30 - pinState[i])]) { Unit = "dB" });
        ds.Add("DE_pct", new DataCube([stateAxis], [.. states.Select(s => s.PdcW > 0 ? 100 * s.PoutW / s.PdcW : double.NaN)]) { Unit = "%" });
        ds.Add("NMSE_dB", new DataCube([stateAxis], [.. aligns.Select(al => al.NmseDb)]) { Unit = "dB" });
        ds.Add("PAPR_dB", new DataCube([new Axis("signal", [0, 1, 2, 3], "", ["x", "u", "y no DPD", "y DPD"])],
            [SignalMeasure.PaprDb(x0), SignalMeasure.PaprDb(u1), SignalMeasure.PaprDb(ys[0]), SignalMeasure.PaprDb(ys[1])]) { Unit = "dB" });

        // AM-AM / AM-PM against the original x, both states on one input-power grid
        var amGrid = Enumerable.Range(0, 81).Select(i => 10 * Math.Log10(x0.Max(v => v.Magnitude * v.Magnitude)) + 30 - 40 + 0.5 * i).ToArray();
        var amam = new List<double>(); var ampm = new List<double>();
        for (int s = 0; s < 2; s++)
        {
            var ya = DpdAlign.Undo(Track(ys[s]), aligns[s], true, divideGain: false);
            var b = DpdMetrics.AmPm(x0, ya, 0.5, -40);
            foreach (double p in amGrid)
            {
                int k = Array.FindIndex(b.PinDb, q => Math.Abs(q + 30 - p - 0.25) < 0.26);
                amam.Add(k >= 0 ? b.GainDb[k] : double.NaN);
                ampm.Add(k >= 0 ? b.PhaseDeg[k] - b.PhaseDeg[0] : double.NaN);
            }
        }
        var pinAxis = new Axis("Pin_inst", amGrid, "dBm");
        ds.Add("AMAM", new DataCube([stateAxis, pinAxis], amam.ToArray()) { Unit = "dB" });
        ds.Add("AMPM", new DataCube([stateAxis, pinAxis], ampm.ToArray()) { Unit = "deg" });

        // the same, sample by sample against the instantaneous output power: the spread at one power is the memory effect
        {
            int stride = Math.Max(1, (nRec + EnvelopeDataSet.ConstMaxSamples - 1) / EnvelopeDataSet.ConstMaxSamples), ns = (nRec + stride - 1) / stride;
            var po = new double[2 * ns]; var ga = new double[2 * ns]; var ph = new double[2 * ns];
            double floor = x0.Max(v => v.Magnitude) * Math.Pow(10, -30 / 20.0);              // the lowest samples are division noise
            for (int s = 0; s < 2; s++)
            {
                var ya = DpdAlign.Undo(Track(ys[s]), aligns[s], true, divideGain: false);
                double rot = Math.Atan2(aligns[s].Gain.Imaginary, aligns[s].Gain.Real);
                for (int i = 0; i < ns; i++)
                {
                    var (xi, yi) = (x0[i * stride], ya[i * stride]); int k = s * ns + i;
                    if (xi.Magnitude < floor) { po[k] = ga[k] = ph[k] = double.NaN; continue; }
                    var h = yi / xi;
                    po[k] = 20 * Math.Log10(Math.Max(yi.Magnitude, 1e-15)) + 30; ga[k] = 20 * Math.Log10(Math.Max(h.Magnitude, 1e-15));
                    ph[k] = (h * Complex.FromPolarCoordinates(1, -rot)).Phase * 180 / Math.PI;
                }
            }
            var sampleAxis = new Axis("sample", Index(ns));
            ds.Add("AMAM_Pout_dBm", new DataCube([stateAxis, sampleAxis], po) { Unit = "dBm" });
            ds.Add("AMAM_Gain_dB", new DataCube([stateAxis, sampleAxis], ga) { Unit = "dB" });
            ds.Add("AMPM_Phase_deg", new DataCube([stateAxis, sampleAxis], ph) { Unit = "deg" });
        }

        // CCDF
        var ccdfSignals = new[] { x0, u1, ys[0], ys[1] };
        var cc = ccdfSignals.Select(z => SignalMeasure.Ccdf(z)).ToArray();
        var probAxis = new Axis("prob", cc[0].prob, "");
        var ccdf = new List<double>();
        foreach (var z in ccdfSignals) { var (db, prob) = SignalMeasure.Ccdf(z); ccdf.AddRange(Interp(prob, db, cc[0].prob)); }
        ds.Add("CCDF", new DataCube([new Axis("signal", [0, 1, 2, 3], "", ["x", "u", "y no DPD", "y DPD"]), probAxis], ccdf.ToArray()) { Unit = "dB" });

        // the iteration log
        var iterAxis = new Axis("iteration", Index(calls_.Count), "");
        ds.Add("NMSE_iter", new DataCube([iterAxis], [.. Enumerable.Range(0, calls_.Count).Select(i => i < nmseIter.Length ? nmseIter[i] : double.NaN)]) { Unit = "dB" });
        var acprIter = calls_.Select(cl => carriers.Select(cr => SignalMeasure.Aclr(cl.Y, rate, cr.Spec, cr.OffsetHz, nseg)).ToArray()).ToArray();
        ds.Add("ACPR1_iter", new DataCube([iterAxis], [.. acprIter.Select(c => c.Max(ac => ac.WorstAcpr1))]) { Unit = "dBc" });
        ds.Add("ACPR1LU_iter", new DataCube([iterAxis, new Axis("side", [0, 1], "", ["lower", "upper"])], [.. acprIter.SelectMany(c => new[] { c.Max(ac => ac.Acpr1L), c.Max(ac => ac.Acpr1U) })]) { Unit = "dBc" });
        ds.Add("EVM_iter", new DataCube([iterAxis], [.. calls_.Select(cl => Pooled(carriers.Select(cr => { var (e, sym) = Evm(cl.Y, cr); return (e, sym.Item1.Length); })))]) { Unit = "%" });
        ds.Add("Pout_iter", new DataCube([iterAxis], [.. calls_.Select(cl => 10 * Math.Log10(cl.PoutW) + 30)]) { Unit = "dBm" });
        if (model is not null)
        {
            ds.Add("Coeffs", new DataCube([new Axis("term", Index(model.CoeffCount), "",
                [.. model.Basis.Terms.Select(t => t.Label)])], model.Coeffs.ToArray()));
            ds.Add("__DpdModelJson_len", DataCube.Scalar(model.ToJson().Length));
        }
        ds.Add("__DpdPin_dBm", DataCube.Scalar(pinDbm));
        ds.Add("__DpdTargetPout_dBm", DataCube.Scalar(targetDbm));
        ds.Add("__DpdPcomp_dBm", DataCube.Scalar(pCompDbm));
        if (peakShort > 0) ds.Add("__DpdPeakShort_dB", DataCube.Scalar(peakShort));
        ds.Add("__DpdPaprOrig_dB", DataCube.Scalar(paprOrig));
        ds.Add("__DpdPaprCfr_dB", DataCube.Scalar(paprCfr));
        ds.Add("__DpdRate_Hz", DataCube.Scalar(rate));
        ds.Add("__DpdBestIteration", DataCube.Scalar(best));
        ds.Add("__DpdDelay_samples", DataCube.Scalar(delay));
        ds.Add("__DpdGain_dB", DataCube.Scalar(20 * Math.Log10(g.Magnitude)));
        if (model is not null)
        {
            ds.Add("__DpdCoeffs", DataCube.Scalar(model.CoeffCount));
            ds.Add("__DpdFlops", DataCube.Scalar(model.FlopsPerSample));
        }
        if (ilcBound is not null)
        {
            // the ILC input itself (the bound the fitted model is measured against)
            ds.Add("PSD_bound", new DataCube([freqAxis], Psd(ilcBound.Y)) { Unit = "dBm/Hz" });
            ds.Add("__DpdIlcBoundAcpr1_dBc", DataCube.Scalar(carriers.Max(cr => SignalMeasure.Aclr(ilcBound.Y, rate, cr.Spec, cr.OffsetHz, nseg).WorstAcpr1)));
            ds.Add("__DpdIlcBoundNmse_dB", DataCube.Scalar(DpdAlign.Align(x0, ilcBound.Y, 64, true).NmseDb));
        }

        // ── model sweep (offline on the DPD state's run) and in-loop verification of the best Pareto picks ──────
        if (sweepOn)
        {
            var al1 = DpdAlign.Align(x0, s1.Y, 64, true);
            var z1 = DpdAlign.Undo(s1.Y, new DpdAlignResult(al1.DelaySamples, g, 0), true, divideGain: true);
            var big = grid.Where(sp => sp.Kind == DpdModelKind.Gmp).OrderByDescending(DpdBasis.FullCount).FirstOrDefault();
            var rows = DpdSweep.Run(z1, u1, grid, Num("Train"), solver, big is null ? null : [4, 8, 12, 16, 24, 32], big);
            int nv = Math.Max(0, Int("Verify"));
            var verify = new Dictionary<DpdSweepRow, (double acpr, double evm, double nmse, int runs)>();
            foreach (var row in rows.Where(r => r.Pareto).OrderBy(r => r.NmseValDb).Take(nv))
            {
                int before = calls_.Count;
                var rv = learning == "DLA" ? DpdDla.Run(PlantY, x0, IlaOptions(row.Spec) with { Prune = DpdPrune.None })
                                           : DpdIla.Run(PlantY, x0, IlaOptions(row.Spec) with { Prune = DpdPrune.None });
                var yTrue = calls_[Math.Min(before + rv.BestIteration, calls_.Count - 1)].Y;      // the PA output, not the ORx view
                double ev = double.NaN;
                try
                {
                    var dmd = SignalEvm.Demodulate(carriers[0], rec, Track(yTrue), rate, 0, carriers[0].OffsetHz, out _);
                    if (dmd is not null) ev = SignalEvm.Evaluate(dmd).RmsPercent;
                }
                catch (ArgumentException) { }
                verify[row] = (carriers.Max(cr => SignalMeasure.Aclr(yTrue, rate, cr.Spec, cr.OffsetHz, nseg).WorstAcpr1), ev,
                               rv.Log[rv.BestIteration].NmseValDb, calls_.Count - before);
                note?.Invoke($"DPD '{a.Name}': verify {row.Label}: ACPR1 {verify[row].acpr:0.0} dBc, EVM {ev:0.00} %");
            }
            string[] sm = ["Coeffs", "Flops", "NMSE_val_dB", "NMSE_train_dB", "Pareto", "ACPR1_dBc", "EVM_pct", "NMSE_loop_dB"];
            var vals = new List<double>();
            foreach (var row in rows)
            {
                var hasV = verify.TryGetValue(row, out var v);
                vals.AddRange([row.Coeffs, row.Flops, row.NmseValDb, row.NmseTrainDb, row.Pareto ? 1 : 0,
                               hasV ? v.acpr : double.NaN, hasV ? v.evm : double.NaN, hasV ? v.nmse : double.NaN]);
            }
            ds.Add("Sweep", new DataCube([new Axis("candidate", Index(rows.Count), "", [.. rows.Select(r => r.Label)]),
                                          new Axis("metric", Index(sm.Length), "", sm)], vals.ToArray()));
            note?.Invoke($"DPD '{a.Name}': model sweep {rows.Count} candidates, {rows.Count(r => r.Pareto)} on the Pareto front, {verify.Count} verified in the loop");
        }
        ds.Add("__DpdEnvelopeRuns", DataCube.Scalar(calls));
        note?.Invoke($"DPD '{a.Name}': {calls} envelope runs; ACPR1 {Worst(aclr, 0, carriers.Count):0.0} -> {Worst(aclr, 1, carriers.Count):0.0} dBc, " +
                     $"Pout {10 * Math.Log10(s0.PoutW) + 30:0.00} -> {10 * Math.Log10(s1.PoutW) + 30:0.00} dBm");
        if (carriers.Count > 0 && DpdMetrics.HeldByRate(freqAxis.Values, Psd(ys[0]), Psd(ys[1]), carriers.Min(c => c.OffsetHz - c.OccupiedBwHz / 2), carriers.Max(c => c.OffsetHz + c.OccupiedBwHz / 2), rate))
            note?.Invoke($"DPD '{a.Name}': what is left is flat over the DPD's band: try a higher Rate");
        return ds;
    }

    /// <summary>What the directive's model, solver, pruning and model-sweep keys ask for.</summary>
    internal sealed record ModelSetup(DpdModelSpec Spec, DpdNnSpec? Net, DpdPrune Prune, DpdSolveOptions Solver, List<DpdModelSpec> Grid);

    /// <summary>Reads the model keys (refused when the model is too large).</summary>
    internal static ModelSetup Setup(DpdAnalysis a)
    {
        var inv = CultureInfo.InvariantCulture;
        double Num(string key) => double.Parse(a.Get(key), NumberStyles.Float, inv);
        int Int(string key) => (int)Math.Round(Num(key));
        bool Yes(string key) => a.Get(key).Equals("yes", StringComparison.OrdinalIgnoreCase);
        List<T> List<T>(string key, Func<string, T?> parse)
        {
            var r = new List<T>();
            foreach (var t in a.Get(key).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                r.Add(parse(t) ?? throw new DpdRefusalException(DpdDiagnostics.BadList(a.Name, key, a.Get(key))));
            if (r.Count == 0) throw new DpdRefusalException(DpdDiagnostics.BadList(a.Name, key, a.Get(key)));
            return r;
        }
        var spec = a.Get("Model").ToUpperInvariant() switch
        {
            "MEMORYLESS" => DpdModelSpec.Memoryless(Int("K"), Yes("OddOnly")),
            "GMP" => DpdModelSpec.Gmp(Int("K"), Int("M"), Int("Kb"), Int("Lb"), Int("Mb"), Int("Kc"), Int("Lc"), Int("Mc"), Yes("OddOnly")),
            "VOLTERRA" => DpdModelSpec.Volterra(Int("K"), Int("M")),
            "DDR" => DpdModelSpec.Ddr(Int("K"), Int("M"), Int("R")),
            "MVOLTERRA" => DpdModelSpec.MVolterra(Int("K"), Int("M")),
            "MDDR" => DpdModelSpec.MDdr(Int("K"), Int("M"), Int("R")),
            "DVR" => DpdModelSpec.DvrModel(Int("K"), Int("M")),
            _ => DpdModelSpec.Mp(Int("K"), Int("M"), Yes("OddOnly")),
        };
        string modelName = a.Get("Model").ToUpperInvariant();
        DpdNnSpec? nn = modelName is "RVTDNN" or "ARVTDNN" or "R2TDNN" ? new DpdNnSpec
        {
            Kind = modelName switch { "RVTDNN" => DpdNnKind.Rvtdnn, "ARVTDNN" => DpdNnKind.Arvtdnn, _ => DpdNnKind.R2tdnn },
            Taps = Int("M"), Epochs = Int("NnEpochs"), LearningRate = Num("NnRate"), Seed = Int("NnSeed"),
            Hidden = [.. List("NnHidden", t => int.TryParse(t, NumberStyles.Integer, inv, out int v) && v >= 1 ? v : (int?)null).Select(v => v!.Value)],
        } : null;
        if (nn is not null) spec = DpdModelSpec.Mp(1, 1);                 // the polynomial path is not used
        if (Int("ConjK") > 0) spec = spec with { Kq = Int("ConjK"), Lq = Int("ConjM") > 0 ? Int("ConjM") : Int("M") };
        int fullTerms = DpdBasis.FullCount(spec);
        if (fullTerms > MaxTerms) throw new DpdRefusalException(DpdDiagnostics.ModelTooLarge(a.Name, DpdSweep.Label(spec), fullTerms, MaxTerms));
        var prune = a.Get("Prune").ToLowerInvariant() switch { "omp" => DpdPrune.Omp, "lasso" => DpdPrune.Lasso, _ => DpdPrune.None };
        string lam = a.Get("Lambda");
        var solver = new DpdSolveOptions
        {
            Solver = a.Get("Solver").ToLowerInvariant() switch { "ridge" => DpdSolver.Ridge, "rls" => DpdSolver.Rls, "lms" => DpdSolver.Lms, _ => DpdSolver.Ls },
            Lambda = lam.Equals("auto", StringComparison.OrdinalIgnoreCase) ? double.NaN : double.Parse(lam, NumberStyles.Float, inv),
            Forgetting = Num("Forgetting"), LmsStep = Num("LmsStep"), Epochs = Int("Epochs"),
        };

        bool sweepOn = a.Get("Sweep").Equals("models", StringComparison.OrdinalIgnoreCase);
        List<DpdModelSpec> grid = [];
        if (sweepOn)
        {
            var kinds = List("SweepModels", t => t.ToUpperInvariant() is "MP" or "GMP" or "DDR" or "MDDR" or "DVR" or "VOLTERRA" or "MVOLTERRA" or "MEMORYLESS" or "POLY" ? t : null);
            var ks = List("SweepK", t => int.TryParse(t, NumberStyles.Integer, inv, out int v) && v >= 1 ? v : (int?)null).Select(v => v!.Value).ToArray();
            var ms = List("SweepM", t => int.TryParse(t, NumberStyles.Integer, inv, out int v) && v >= 1 ? v : (int?)null).Select(v => v!.Value).ToArray();
            grid = DpdSweep.Grid(kinds!, ks, ms, Int("R"), 2, MaxTerms);
        }
        return new ModelSetup(spec, nn, prune, solver, grid);
    }

    /// <summary>Const [state, carrier, symbol], the received points, and ConstRef [carrier, symbol], the ideal ones: the cubes and the
    /// thinning of an envelope result.</summary>
    private static void AddConstellation(DataSet ds, Axis state, Axis carrier, List<(Complex[] Points, Complex[] Ideal)> symbols,
                                         string name = "Const", string? reference = "ConstRef")
    {
        int nc = carrier.Length, longest = symbols.Max(q => q.Points.Length);
        if (longest == 0) return;
        int Stride(int n) => Math.Max(1, (n + EnvelopeDataSet.ConstMaxSamples - 1) / EnvelopeDataSet.ConstMaxSamples);
        int ns = symbols.Max(q => (q.Points.Length + Stride(q.Points.Length) - 1) / Stride(q.Points.Length));
        var nan = new Complex(double.NaN, double.NaN);
        var got = new Complex[symbols.Count * ns]; var ideal = new Complex[nc * ns];
        Array.Fill(got, nan); Array.Fill(ideal, nan);
        for (int j = 0; j < symbols.Count; j++)
        {
            var (pt, id) = symbols[j]; int step = Stride(pt.Length);
            for (int i = 0, k = 0; i < pt.Length; i += step, k++)
            {
                got[j * ns + k] = pt[i];
                if (j < nc) ideal[j * ns + k] = id[i];
            }
        }
        var symbol = new Axis("symbol", Index(ns));
        ds.Add(name, new DataCube([state, carrier, symbol], got));
        if (reference is not null) ds.Add(reference, new DataCube([carrier, symbol], ideal));
        // and every carrier's points in one set
        var all = new Axis("symbol", Index(nc * ns));
        ds.Add(name + "_all", new DataCube([state, all], (Complex[])got.Clone()));
        if (reference is not null) ds.Add(reference + "_all", new DataCube([all], (Complex[])ideal.Clone()));
    }

    /// <summary>Largest term count a DPD model may have (a bigger basis is refused before any circuit run).</summary>
    internal const int MaxTerms = 600;

    private static double Worst(List<double> aclr, int state, int nc)
    {
        double w = double.NegativeInfinity;
        for (int c = 0; c < nc; c++) { int b = (state * nc + c) * 5; w = Math.Max(w, Math.Max(aclr[b + 1], aclr[b + 2])); }
        return w;
    }

    private static double[] Interp(double[] xs, double[] ys, double[] at)
    {
        // CCDF curves: dB above mean at each probability of the first curve (probabilities descend)
        var r = new double[at.Length];
        for (int i = 0; i < at.Length; i++)
        {
            int k = Array.FindIndex(xs, p => p <= at[i]);
            r[i] = k < 0 ? double.NaN : k == 0 ? ys[0] : ys[k - 1] + (ys[k] - ys[k - 1]) * (at[i] - xs[k - 1]) / (xs[k] - xs[k - 1]);
        }
        return r;
    }

    private static double[] Index(int n) => [.. Enumerable.Range(0, n).Select(i => (double)i)];

    private static Complex[] Scale(Complex[] xUnit, double pinDbm)
    {
        double s = Math.Sqrt(Math.Pow(10, (pinDbm - 30) / 10));
        return [.. xUnit.Select(v => v * s)];
    }

    /// <summary>The RfPoints key: auto is 64 time points per RF cycle.</summary>
    internal static int RfPoints(DpdAnalysis a)
    {
        string v = a.Get("RfPoints");
        if (v.Equals("auto", StringComparison.OrdinalIgnoreCase)) return 64;
        if (double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) && d is >= 16 and <= 4096 && d == Math.Floor(d) && BitOperations.IsPow2((int)d)) return (int)d;
        throw new DpdRefusalException(DpdDiagnostics.BadRfPoints(a.Name, v));
    }

    /// <summary>Each carrier group as a band round the carrier frequency, with the half-width its window takes.</summary>
    private static (DpdBand[] Bands, double[] HalfWidths) GroupBands(IReadOnlyList<(double centreHz, List<(int src, int car)> members, double needRate, double edgeHz)> groups, double fc, double window)
    {
        DpdBand[] bands = [.. groups.Select(g => new DpdBand(g.centreHz - fc, Math.Max(2 * g.edgeHz, 1e6)))];
        return (bands, DpdBands.HalfWidths(bands, window));
    }

    /// <summary>The DPD rate of two bands: the smallest 1.92 MHz x 2^k rate holding both IM3 bands with their windows.</summary>
    internal static double LatticeRate(IReadOnlyList<DpdBand> bands, double[] hw, ModulatedSignal sig)
    {
        double f1 = bands[0].CentreHz, f2 = bands[1].CentreHz;
        double edge = Math.Max(Math.Abs(2 * f1 - f2), Math.Abs(2 * f2 - f1)) + hw.Max();
        double r = 1.92e6;
        while (r < 2 * edge) r *= 2;
        return SignalRate.Divides(sig, r) ? r : SignalRate.AtLeast(r, [sig]);
    }

    /// <summary>A band's rate: the smallest 1.92 MHz x 2^k rate of at least <paramref name="need"/> that divides the record.</summary>
    internal static double BandRateFor(double need, ModulatedSignal sig)
    {
        double r = 1.92e6;
        while (r < need) r *= 2;
        return SignalRate.Divides(sig, r) ? r : SignalRate.AtLeast(r, [sig]);
    }

    /// <summary>The smallest 1.92 MHz x 2^k rate of at least 12 x the signal's span that divides its record.</summary>
    internal static double AutoRate(double span, ModulatedSignal sig)
    {
        double r = 1.92e6;
        while (r < 12 * span) r *= 2;
        return SignalRate.Divides(sig, r) ? r : SignalRate.AtLeast(r, [sig]);
    }

    private static ModSourceModel FindSource(ElaboratedNetlist nl, string name, string analysis)
    {
        var all = nl.Components.Select(c => c.Model).OfType<ModSourceModel>().ToList();
        if (name.Length == 0)
            return all.Count == 1 ? all[0]
                : throw new DpdRefusalException(all.Count == 0 ? DpdDiagnostics.NoSource(analysis) : DpdDiagnostics.SourceAmbiguous(analysis));
        return all.FirstOrDefault(m => m.InstanceName.Equals(name, StringComparison.OrdinalIgnoreCase))
               ?? throw new DpdRefusalException(DpdDiagnostics.SourceNotFound(analysis, name));
    }

    /// <summary>Node A's fundamental voltage per step: an IProbe's voltage or a labeled net's.</summary>
    private static (Complex[] V, Complex[]? I) NodeSeries(EnvelopeRunResult r, string name, string analysis)
    {
        int nt = r.Time.Length;
        int ip = Array.FindIndex(r.IProbeNames, n => n.Equals(name, StringComparison.OrdinalIgnoreCase) || n.EndsWith("." + name, StringComparison.OrdinalIgnoreCase));
        if (ip >= 0) return ([.. Enumerable.Range(0, nt).Select(t => r.IProbeVoltage[t][ip][1])], null);
        int np = Array.FindIndex(r.ProbeNames, n => n.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (np >= 0) return ([.. Enumerable.Range(0, nt).Select(t => r.Probe[t][np][1])], null);
        throw new DpdRefusalException(DpdDiagnostics.NodeANotFound(analysis, name));
    }

    /// <summary>Node B's fundamental per step: an IProbe (voltage and current) or a labeled net (voltage).</summary>
    private static (Complex[] V, Complex[]? I) OutputSeries(EnvelopeRunResult r, string output, string analysis, int k = 1)
    {
        int nt = r.Time.Length;
        int ip = output.Length == 0 ? (r.IProbeNames.Length == 1 ? 0 : -1)
               : Array.FindIndex(r.IProbeNames, n => n.Equals(output, StringComparison.OrdinalIgnoreCase) || n.EndsWith("." + output, StringComparison.OrdinalIgnoreCase));
        if (ip >= 0)
            return ([.. Enumerable.Range(0, nt).Select(t => r.IProbeVoltage[t][ip][k])], [.. Enumerable.Range(0, nt).Select(t => r.IProbeCurrent[t][ip][k])]);
        int np = output.Length == 0 ? -1 : Array.FindIndex(r.ProbeNames, n => n.Equals(output, StringComparison.OrdinalIgnoreCase));
        if (np >= 0) return ([.. Enumerable.Range(0, nt).Select(t => r.Probe[t][np][k])], null);
        throw new DpdRefusalException(output.Length == 0
            ? DpdDiagnostics.OutputUnnamed(analysis, r.IProbeNames.Length == 0 ? "no IProbe" : "several IProbes")
            : DpdDiagnostics.OutputNotFound(analysis, output));
    }
}
