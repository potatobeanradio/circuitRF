using System;
using System.Collections.Generic;
using System.Linq;

namespace CircuitRF.Core.Design;

/// <summary>
/// Digital predistortion analysis directive (<c>type=dpd</c>, docs/design/dpd.md). It wraps an envelope analysis of the same
/// bench: the envelope run is the "measurement", the circuit between the MOD_Source (node A, the predistorted input) and the
/// output (node B) is the plant, and the analysis identifies a behavioural predistorter, re-runs with the predistorted input
/// and reports both states at the same output power.
/// <para>Every key is the directive's raw text, resolved at run time. <see cref="Keys"/> is the one table the directive schema,
/// the netlist reader and writer and the .csch serialization are all built from, so a key cannot exist in one and not the
/// others.</para>
/// </summary>
public sealed class DpdAnalysis(string name) : Analysis(name)
{
    /// <summary>One directive key: name, default (written only when a value differs) and the reference text.</summary>
    public sealed record Key(string Name, string Default, string Summary);

    public static readonly IReadOnlyList<Key> Keys =
    [
        new("Envelope", "", "The envelope analysis that is the measurement (its name); blank is the bench's only envelope analysis. Its Stop, Accuracy, Warmup and Segments are used; its Stop is set to one signal record."),
        new("Source", "", "The MOD_Source whose signal is predistorted (node A); blank is the bench's only MOD_Source."),
        new("Output", "", "Node B: a labeled net (its voltage) or an IProbe instance (its voltage, with power from V and I); blank is the bench's only IProbe."),
        new("NodeA", "", "The DPD plane A: blank = the source (Case 1); an IProbe or labeled net inside the circuit (Case 2, e.g. the final stage's gate) - the source drive is then compensated so node A sees the DPD output."),
        new("NodeAComp", "fir", "Case 2 source -> A compensator: fir (linear, fitted on a low-drive wideband multisine run) or mp (the FIR plus a memory polynomial fitted at the drive, for a mildly nonlinear upstream path)."),
        new("NodeATaps", "32", "Case 2: taps of the source -> A FIR (lags -taps/4 .. 3 taps/4)."),
        new("NodeAProbe", "-20", "Case 2: the low-drive characterisation run, dB relative to the MOD_Source Pavg."),
        new("MultiBand", "no", "yes: concurrent multi-band DPD (2-4 MOD_Source carriers, one band each, on one wide envelope): each band gets its own N-band DPD whose terms see every band's envelope (2-D DPD, Bassam, Helaoui & Ghannouchi 2011); K and M set its order and memory; ILA learning. Set Rate to hold the IM bands (e.g. 491.52e6 for two NR20 carriers 80 MHz apart)."),
        new("SubBand", "no", "MultiBand with 2 bands: yes adds sub-band DPD on the two IM3 bands 2f1-f2 and 2f2-f1 (Abdelaziz et al. 2016)."),
        new("SubBandK", "2", "SubBand: envelope order of the IM3 basis (exponent sum)."),
        new("BandRate", "auto", "MultiBand: each band's DPD sample rate (Hz), or auto: the smallest 1.92 MHz x 2^k rate holding the band's window (491.52 MHz for NR20 carriers far apart at BandWindow=7, 245.76 MHz at 5); the band's memory taps M are counted at this rate. full = the composite DPD rate."),
        new("Bands", "auto", "MultiBand / lattice: the bands, auto (one per carrier, or per carrier group on the lattice) or a list 'centre:half-width' in Hz relative to Fc, comma separated (e.g. -190e6:100e6, 190e6:100e6). Each carrier must lie inside one band; windows must not overlap. The DPD corrects inside each window and the lattice plays exactly these bands (two on the lattice)."),
        new("BandWindow", "7", "Bands=auto: each band's window half-width in carrier bandwidths (capped at half the distance to the next band; with 3 or 4 bands every band takes the narrowest window). Narrower runs faster but leaves a hump in the skirt where the correction ends; wider raises the band rate, so the same M reaches less far in time."),
        new("BandMix", "auto", "MultiBand: in-band mixing terms up to this order (3, 5, 7, at most K) for the products of several carriers that land on or next to a carrier; auto = K with 3 or 4 bands, off with 2; off = none."),
        new("MixOrder", "env", "Lattice plant: the highest mixing order the lattice carries and the output is rebuilt from (3 keeps IM3, 5 adds IM5, ...), or env (the envelope analysis's MaxMixOrder)."),
        new("BandTaper", "0.3", "MultiBand: each band's correction fades out with a raised cosine over this fraction of the band's window (full inside, zero at the edge), so the corrected skirt meets the uncorrected regrowth without a step; 0 = none."),
        new("Plant", "auto", "How the PA is simulated: single (one envelope spanning every carrier, at the DPD rate), lattice (two widely spaced carrier groups each on its own fundamental: for bands too far apart for one envelope; the predistorted signal is played as one band per group, the output rebuilt from every lattice product around the carrier), or auto (single, the faster one, unless two bands are so far apart that one envelope over them would not fit in memory: then lattice)."),
        new("RfPoints", "auto", "Time points per RF cycle the device equations are evaluated on in every PA run on the single envelope: auto (64), 32, 16, or any power of two from 16 up. A device that turns on sharply inside the cycle (a Doherty peaking stage, deep class C) needs 64; 16 leaves an error that changes with the carrier phase, which no DPD can correct. Fewer points run faster and use less memory. Never below 4 x the envelope's MaxHarm; the lattice plant has its own sampling."),
        new("Model", "MP", "Memoryless, MP (memory polynomial, Kim & Konstantinou 2001), GMP (generalized memory polynomial, Morgan et al. 2006), Volterra (baseband Volterra series, odd orders up to K, memory M, Eun & Powers 1997), DDR (dynamic deviation reduction Volterra, at most R delayed factors per term, Zhu, Pedro & Brazil 2006), MVolterra and MDDR (the same two with the even orders up to K as well), DVR (decomposed vector rotation, K magnitude zones x M taps, Zhu 2015), or a neural network: RVTDNN, ARVTDNN (Wang et al. 2019) or R2TDNN (residual, Wu et al. 2020), M taps, NnHidden layers."),
        new("K", "9", "Nonlinear order: MP / GMP aligned terms x|x|^k, k = 0..K-1; Volterra / DDR the highest odd order; MVolterra / MDDR the highest order, odd or even; DVR the number of magnitude zones (thresholds)."),
        new("M", "4", "Memory depth (taps, lags 0..M-1); 1 for a memoryless model."),
        new("NnHidden", "24,24", "Neural models: hidden layer sizes (tanh), comma separated."),
        new("NnEpochs", "100", "Neural models: training epochs per learning iteration (Adam, cosine rate decay)."),
        new("NnRate", "2e-3", "Neural models: Adam learning rate."),
        new("NnSeed", "1", "Neural models: seed of the initial weights and the batch shuffle."),
        new("R", "1", "DDR / MDDR: dynamic order, the most factors of non-zero lag in one term (R >= K is the full Volterra series)."),
        new("Kb", "3", "GMP lagging cross terms: order."),
        new("Lb", "2", "GMP lagging cross terms: memory depth."),
        new("Mb", "2", "GMP lagging cross terms: lag of the envelope."),
        new("Kc", "3", "GMP leading cross terms: order."),
        new("Lc", "2", "GMP leading cross terms: memory depth."),
        new("Mc", "2", "GMP leading cross terms: lead of the envelope."),
        new("OddOnly", "no", "yes keeps only the odd orders x|x|^k, k even."),
        new("Learning", "ILA", "ILA (indirect learning, Eun & Powers 1997), DLA (direct learning by damped Gauss-Newton on the true error, Zhou & DeBrunner 2007) or ILC (iterative learning control: the best input found sample by sample, Chani-Cahuana et al. 2016 - the upper bound - then a model fitted to it when IlcFit=yes)."),
        new("IlcFit", "yes", "Learning=ILC: yes fits the model to the ILC input (x -> u_opt) and runs it as the DPD state (the ILC result is kept as the bound); no makes the ILC input itself the DPD state."),
        new("Iterations", "6", "Most learning iterations (one envelope run each, plus the no-DPD run)."),
        new("Step", "1", "Learning step: ILA copies c + Step x (c_fit - c), 1 the classic copy; DLA moves c + Step x (Gauss-Newton step); ILC updates u + Step x (x - y/G)."),
        new("StopNmse", "0.05", "Stop when the validation NMSE changes by less than this (dB)."),
        new("Rollback", "0.5", "Stop when the validation NMSE is this much (dB) worse than the best iteration, and return the best iteration."),
        new("Train", "0.5", "Leading fraction of the record the model is trained on; the rest is the validation set."),
        new("Solver", "ls", "ls (least squares, QR), ridge (Tikhonov, with Lambda), rls (recursive least squares, sample by sample, with Forgetting) or lms (normalised LMS, LmsStep, Epochs passes)."),
        new("Lambda", "auto", "Ridge: lambda relative to unit column energy, or auto (generalized cross-validation)."),
        new("Forgetting", "1", "rls: forgetting factor (0 < f <= 1; 1 = the least-squares answer)."),
        new("LmsStep", "0.5", "lms: normalised step (0 < mu < 2)."),
        new("Epochs", "5", "lms: passes over the training rows."),
        new("Prune", "none", "Term selection before learning: none, omp (orthogonal matching pursuit) or lasso (l1 path); keeps PruneTerms terms of the model, the linear term always kept."),
        new("PruneTerms", "16", "Prune: number of terms kept."),
        new("Gain", "target_pout", "Normalisation gain G: target_pout (the average gain at the drive, so the linearised output keeps the no-DPD output power), small_signal or peak."),
        new("Drive", "compression", "How the input drive is set: compression (output power at Comp dB of gain compression, read off the PA's AM-AM, minus the signal's PAPR), pin (Pin) or pout (Pout)."),
        new("DriveBy", "cw", "Drive=compression or pout: where the PA's AM-AM comes from. cw = a harmonic-balance power sweep at Fc (seconds); the no-DPD run then checks the output power and corrects the drive once when it is off by more than PoutTol. signal = one full envelope run with the signal at Probe (as long as a learning iteration); also used when the sweep cannot reach the drive."),
        new("KnownGain", "", "Drive=pout: the PA's average gain (dB) from an earlier run of the same design, in place of the sweep: the input is Pout - KnownGain, checked by the no-DPD run."),
        new("PoutTol", "0.5", "DriveBy=cw or KnownGain: the output-power error (dB) of the no-DPD run above which the drive is corrected, once, from that run's own AM-AM."),
        new("Comp", "4", "Drive=compression: gain compression (dB) of the output power the drive backs off from."),
        new("CompRef", "small_signal", "Drive=compression: the gain the compression is read against, small_signal or peak (for a PA with gain expansion)."),
        new("PaprRef", "original", "Drive=compression: back off by the PAPR (0.01 %) of the original signal (keeps the output power; CFR then buys peak headroom) or of the CFR signal (cfr: the peaks sit at the compression point)."),
        new("Probe", "auto", "DriveBy=signal: the probe run's available input power (dBm), or auto: the MOD_Source's Pavg plus 6 dB."),
        new("Pin", "", "Drive=pin: available input power of the original signal (dBm); blank is the MOD_Source's Pavg."),
        new("Pout", "", "Drive=pout: target average output power (dBm), reached from the PA's AM-AM (DriveBy)."),
        new("Cfr", "8", "Crest-factor reduction of the reference before the DPD: target PAPR (dB, the Signal Designer's peak-cancellation clip), or off."),
        new("RefBandLimit", "yes", "yes gives the reference a smooth raised-cosine band limit just outside the occupied band (no spectral-shaping shelf, no step at the native band edge)."),
        new("PeakLimit", "auto", "The most input power (dBm) the DPD may ask for at a peak: what is above is clipped, as a transmitter does; auto (1 dB over the input at which the power sweep reaches the signal's peak output; without a sweep, 8 dB over the signal's own peak), or off."),
        new("Rate", "auto", "DPD sample rate (Hz), or auto: the smallest 1.92 MHz x 2^k rate of at least 12 x the signal bandwidth (245.76 MHz for a 20 MHz carrier); for MultiBand over two carrier groups, and on the lattice plant, the smallest such rate holding the IM3 bands."),
        new("CorrectionBW", "full", "Correction bandwidth: full (the whole DPD rate, the smooth default), or a bandwidth (Hz) - fully corrected inside, tapered beyond, the distortion outside left as the PA makes it."),
        new("Rolloff", "0.5", "CorrectionBW: the raised-cosine taper beyond the band, as a fraction of the half-width."),
        new("ConjK", "0", "IQ-imbalance-aware DPD: conjugate (widely linear) terms x*(n-l)|x(n-l)|^k, k = 0..ConjK-1 (0 = none; Anttila, Handel & Valkama 2010)."),
        new("ConjM", "0", "Conjugate terms: memory depth (lags 0..ConjM-1); 0 takes M when ConjK is set."),
        new("IqCorrector", "no", "yes adds a separate widely linear IQ corrector between the DPD and the modulator, fitted on the no-DPD run (IqTaps taps)."),
        new("IqTaps", "3", "IqCorrector: taps of each widely linear branch."),
        new("TxDacBits", "off", "TX impairment: DAC resolution (bits), or off."),
        new("TxDacFs", "12", "TX DAC full scale above the signal rms (dB): clips beyond it."),
        new("TxZoh", "no", "TX DAC zero-order-hold droop sinc(f/fs) at the DPD rate."),
        new("TxDacFilterBW", "off", "TX DAC reconstruction filter bandwidth (Hz, Butterworth), or off."),
        new("TxDacFilterOrder", "5", "TX DAC reconstruction filter order."),
        new("TxIqGain", "0", "TX IQ modulator gain imbalance (dB)."),
        new("TxIqPhase", "0", "TX IQ modulator phase imbalance (deg)."),
        new("TxIqSkew", "0", "TX I/Q timing skew (s): the Q branch delayed, a frequency-dependent imbalance."),
        new("TxLoLeak", "off", "TX LO leakage / DC offset (dBc of the signal rms), or off."),
        new("TxPhaseNoise", "off", "TX LO phase noise profile 'f1:L1,f2:L2,...' (Hz : dBc/Hz), or off."),
        new("TxCfo", "0", "TX carrier frequency offset (Hz)."),
        new("TxBbBW", "off", "TX baseband filter bandwidth (Hz, Butterworth), or off."),
        new("TxBbOrder", "5", "TX baseband filter order."),
        new("LoShared", "yes", "yes: the observation receiver shares the TX LO, so the LO phase noise and CFO leave the observation (they stay on the PA output)."),
        new("OrxBW", "off", "Observation receiver bandwidth (Hz, Butterworth), or off."),
        new("OrxOrder", "5", "Observation receiver filter order."),
        new("OrxAdcBits", "off", "ORx ADC resolution (bits), or off."),
        new("OrxAdcFs", "12", "ORx ADC full scale above the signal rms (dB)."),
        new("OrxIqGain", "0", "ORx IQ gain imbalance (dB)."),
        new("OrxIqPhase", "0", "ORx IQ phase imbalance (deg)."),
        new("OrxDc", "off", "ORx DC offset (dBc of the signal rms), or off."),
        new("OrxPhaseNoise", "off", "ORx own LO phase noise profile 'f1:L1,...', or off."),
        new("OrxSnr", "off", "ORx AWGN: signal-to-noise ratio (dB) over the DPD rate, or off."),
        new("OrxGainError", "0", "Coupler / ORx gain error (dB)."),
        new("ImpSeed", "1", "Seed of the impairment noise (phase noise, AWGN); runs differ by call, repeat by seed."),
        new("Sweep", "none", "Model sweep after learning: none, or models - every SweepModels x SweepK x SweepM candidate (and OMP prunings of the largest GMP) fitted offline on the DPD state's run, scored by validation NMSE against its coefficient count (Pareto front); no extra circuit runs."),
        new("SweepModels", "MP,GMP,DDR", "Sweep: model families, comma separated (MP, GMP, DDR, MDDR, DVR, Volterra, MVolterra, Memoryless)."),
        new("SweepK", "3,5,7,9", "Sweep: orders K, comma separated."),
        new("SweepM", "1,2,3,4", "Sweep: memory depths M, comma separated."),
        new("Baseband", "", "IProbes in series with a device's pads, first node at the circuit, separated by commas (a + joins one device's several pads): the impedance round DC the signal meets there, V/I, as Zbb."),
        new("Verify", "0", "Sweep: the best N Pareto-front candidates are each learned again in the loop (circuit runs) for their ACPR, EVM and NMSE."),
    ];

    private static readonly Dictionary<string, Key> ByName = Keys.ToDictionary(k => k.Name, StringComparer.OrdinalIgnoreCase);

    /// <summary>The directive's values, only the keys that were written; <see cref="Get"/> falls back to the default.</summary>
    public IReadOnlyDictionary<string, string> Values { get; init; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>The value of <paramref name="key"/>, or its default.</summary>
    public string Get(string key)
    {
        if (Values.TryGetValue(key, out var v) && v.Trim().Length > 0) return v.Trim();
        return ByName.TryGetValue(key, out var k) ? k.Default : throw new ArgumentException($"dpd has no key {key}");
    }

    /// <summary>The keys whose value is a word, a name or a list; every other key is a number, so it may be written as an
    /// expression of the bench's variables (which is how a parametric sweep reaches it).</summary>
    private static readonly HashSet<string> TextKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "Envelope", "Source", "Output", "NodeA", "NodeAComp", "MultiBand", "SubBand", "Bands", "Plant", "Model", "NnHidden", "OddOnly", "Learning",
        "IlcFit", "Solver", "Prune", "Gain", "Drive", "DriveBy", "CompRef", "PaprRef", "RefBandLimit", "IqCorrector", "TxZoh", "TxPhaseNoise", "LoShared",
        "OrxPhaseNoise", "Sweep", "SweepModels", "SweepK", "SweepM", "Baseband",
    };

    private static readonly string[] Words = ["auto", "off", "full", "env"];

    /// <summary>The written values that are expressions: a numeric key whose text is neither a number nor one of its words.</summary>
    public IEnumerable<KeyValuePair<string, string>> Expressions() =>
        Values.Where(kv => ByName.ContainsKey(kv.Key) && !TextKeys.Contains(kv.Key) && kv.Value.Trim().Length > 0
                           && !Words.Contains(kv.Value.Trim(), StringComparer.OrdinalIgnoreCase)
                           && !double.TryParse(kv.Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _));

    /// <summary>Whether <paramref name="key"/> is a directive key.</summary>
    public static bool IsKey(string key) => ByName.ContainsKey(key);

    /// <summary>The keys whose value differs from the default, in table order: what the writer and the .csch keep.</summary>
    public IEnumerable<KeyValuePair<string, string>> NonDefault() =>
        Keys.Where(k => Values.TryGetValue(k.Name, out var v) && !string.Equals(v.Trim(), k.Default, StringComparison.OrdinalIgnoreCase))
            .Select(k => new KeyValuePair<string, string>(k.Name, Values[k.Name].Trim()));

    /// <summary>A copy with <paramref name="changes"/> applied (a blank value restores the default).</summary>
    public DpdAnalysis With(IEnumerable<KeyValuePair<string, string>> changes)
    {
        var d = new Dictionary<string, string>(Values, StringComparer.OrdinalIgnoreCase);
        foreach (var kv in changes)
        {
            var name = ByName.TryGetValue(kv.Key, out var k) ? k.Name : throw new ArgumentException($"dpd has no key {kv.Key}");
            if (string.IsNullOrWhiteSpace(kv.Value)) d.Remove(name); else d[name] = kv.Value.Trim();
        }
        return new DpdAnalysis(Name) { Values = d, Enabled = Enabled, Model = Model, EmSetup = EmSetup };
    }
}
