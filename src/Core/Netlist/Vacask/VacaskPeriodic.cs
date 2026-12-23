using System.Globalization;
using CircuitRF.Core.Design;
using CircuitRF.Core.Devices;
using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Expressions;

namespace CircuitRF.Core.Netlist.Vacask;

/// <summary>
/// What a VACASK periodic steady-state deck needs from an HB or oscillator analysis (brief VCK-5), resolved against the elaborated bench:
/// the tones, the harmonic counts, the period of a shooting run and its stabilisation time, and for an oscillator the node it is kicked at.
/// The deck writer and the runner both read it, so the deck the user is shown and the deck that runs are one.
/// </summary>
public sealed record VacaskPeriodic
{
    public required string Name { get; init; }
    /// <summary>True for a free-running circuit (<c>pss</c> with an unknown period).</summary>
    public bool Oscillator { get; init; }
    /// <summary>True for <c>pss</c> (an oscillator always is); false for <c>hb</c>.</summary>
    public bool Shooting { get; init; }
    /// <summary>The tones, Hz. One for a single-tone run and an oscillator (its guess).</summary>
    public double[] ToneHz { get; init; } = [];
    /// <summary>The highest harmonic of each tone (single tone), and the diamond bound of a lattice (two or more).</summary>
    public int MaxHarm { get; init; }
    public int MaxMix { get; init; }
    /// <summary>A shooting run's fundamental, 1/period, Hz: the one tone, or the common fundamental of commensurate tones.</summary>
    public double FundamentalHz { get; init; }
    /// <summary>The harmonics of <see cref="FundamentalHz"/> a shooting run reports: <see cref="MaxHarm"/>, or the highest retained
    /// product's for several tones.</summary>
    public int Harmonics { get; init; }
    /// <summary>The stabilisation transient, s (shooting only).</summary>
    public double TStabS { get; init; }
    /// <summary>S-parameters under drive (brief VCK-6, <c>hbac</c> under <c>Method=hb</c>): the small-signal offset frequencies, Hz, and the highest
    /// sideband kept (<c>maxharm</c>, or -1 for all). Empty <see cref="SsHz"/> is none.</summary>
    public double[] SsHz { get; init; } = [];
    public int SsMaxHarm { get; init; } = -1;
    /// <summary>An oscillator's kick: the net, the volts added to its operating point, and the sign to add them with.</summary>
    public string? KickNet { get; init; }
    public double KickV { get; init; }
    /// <summary>The OscProbe, and whether it is a shunt one (voltage across it) or a series one (the current through its short).</summary>
    public string? Probe { get; init; }
    public bool Shunt { get; init; }

    /// <summary>The tolerance within which two frequencies are one: the HB engine's own.</summary>
    public const double CoincidenceHz = 1.0;
    /// <summary>The most harmonics a shooting period may hold, the HB engine's common-fundamental limit.</summary>
    public const int MaxShootingHarmonics = 1000;

    /// <summary>Whether a tone at <paramref name="hz"/> is on the analysis's grid: a harmonic up to <see cref="Harmonics"/> of one tone or of a shooting
    /// period, a product within <see cref="MaxMix"/> of several.</summary>
    public bool Holds(double hz)
    {
        hz = Math.Abs(hz);
        bool Near(double f) => Math.Abs(f - hz) <= CoincidenceHz;
        if (Shooting || ToneHz.Length == 1)
        {
            double k = Math.Round(hz / FundamentalHz);
            return k <= Math.Max(Harmonics, Shooting ? 1 : MaxHarm) && Near(k * FundamentalHz);
        }
        bool Any(int tone, double at, int left)
        {
            if (tone == ToneHz.Length) return Near(Math.Abs(at));
            for (int k = -left; k <= left; k++)
                if (Any(tone + 1, at + k * ToneHz[tone], left - Math.Abs(k))) return true;
            return false;
        }
        return Any(0, 0, MaxMix);
    }

    private static double Num(string expr, IReadOnlyDictionary<string, Value> globals, double def)
    {
        if (string.IsNullOrWhiteSpace(expr)) return def;
        string t = expr.Trim().Trim('"').Trim();
        if (double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out double d)) return d;
        var ev = new Evaluator();
        var scope = new Scope("vacask-periodic");
        foreach (var (k, v) in globals) { scope.Bind(k, v.ToString()!); ev.InjectResolved("vacask-periodic", k, v); }
        var val = ev.Eval(t, scope);
        return val.Kind == ValueKind.Real ? val.AsReal() : val.Kind == ValueKind.Complex ? val.AsComplex().Real : double.NaN;
    }

    /// <summary>The setup of an HB analysis: its tones, harmonics and, for shooting, the period. Throws <see cref="InvalidOperationException"/>
    /// with the run's own refusal: a key the deck cannot say, or tones one period cannot hold.</summary>
    public static VacaskPeriodic Resolve(HarmonicBalanceAnalysis a, ElaboratedNetlist nl)
    {
        string who = $"HB '{a.Name}'";
        var g = nl.ResolvedGlobals;
        if (Analysis.PeriodicKeysRefusal(a) is { } keys) throw new InvalidOperationException(keys);
        bool shootingRun = Analysis.PeriodicMethodOf(a) == Analysis.MethodShooting;
        if (a.Noise) throw new InvalidOperationException(PeriodicDiagnostics.NoiseMissing(who, shootingRun).Render());
        if ((a.HasSsSweep || a.SParams) && shootingRun) throw new InvalidOperationException(PeriodicDiagnostics.SmallSignalShooting(who).Render());
        if (a.HasSsSweep && !a.SParams) throw new InvalidOperationException(PeriodicDiagnostics.SweepNeedsSParams(who).Render());
        if (a.SParams && !a.HasSsSweep) throw new InvalidOperationException(PeriodicDiagnostics.SParamsNoSweep(who).Render());
        if (a.ThermalDevices.Trim().Length > 0)
            throw new InvalidOperationException(PeriodicDiagnostics.Thermal(who).Render());

        double Hz(string what, string expr, string unit)
        {
            try { return FreqUnit.ResolveHz(expr, unit, g, nl.GlobalsWithExplicitUnit); }
            catch (ExpressionException ex) { throw new InvalidOperationException("HB " + FreqUnit.UnresolvedFieldMessage(what, a.Name, expr, ex), ex); }
        }
        int numFreqs = Math.Max(1, (int)Num(a.NumFreqsExpr, g, 1));
        double[] tones;
        if (numFreqs > 1 && a.ToneExprs.Length >= numFreqs)
        {
            tones = new double[numFreqs];
            for (int i = 0; i < numFreqs; i++) tones[i] = Hz($"Tone[{i + 1}]", a.ToneExprs[i], i < a.ToneUnits.Length ? a.ToneUnits[i] : "Hz");
        }
        else tones = [Hz("Tone", a.ToneExpr, a.ToneUnit)];
        if (tones.Any(f => !(f > 0) || !double.IsFinite(f)))
            throw new InvalidOperationException(PeriodicDiagnostics.Tone(who).Render());
        int maxHarm = Math.Max(1, (int)Num(a.MaxHarmonicExpr, g, 7));
        int maxMix = Math.Max(1, (int)Num(a.MaxMixOrderExpr, g, 5));
        bool shooting = shootingRun;

        if (!shooting)
        {
            double[] ss = [];
            int ssMax = -1;
            if (a.SParams)
            {
                if (tones.Length >= 3) throw new InvalidOperationException(PeriodicDiagnostics.SmallSignalTones(who).Render());
                try { ss = a.SsSweep()!.Expand(g, nl.GlobalsWithExplicitUnit); }
                catch (ExpressionException ex) { throw new InvalidOperationException(PeriodicDiagnostics.SmallSignalSweep(who, ex.Message).Render(), ex); }
                if (ss.Length == 0) throw new InvalidOperationException(PeriodicDiagnostics.SParamsNoSweep(who).Render());
                if (a.SsMaxHarmExpr.Trim().Length > 0) ssMax = Math.Max(0, (int)Num(a.SsMaxHarmExpr, g, maxHarm));
            }
            return new VacaskPeriodic { Name = a.Name, ToneHz = tones, MaxHarm = maxHarm, MaxMix = maxMix, FundamentalHz = tones.Min(), SsHz = ss, SsMaxHarm = ssMax };
        }

        // One period has to contain the drive: every tone a whole multiple of the common fundamental
        double f0 = tones.Length == 1 ? tones[0] : Fundamental(tones);
        int harmonics = tones.Length == 1 ? maxHarm : (int)Math.Round(maxMix * tones.Max() / f0);
        if (tones.Length > 1 && (!(f0 >= CoincidenceHz) || tones.Any(f => Math.Abs(f - Math.Round(f / f0) * f0) > CoincidenceHz)))
            throw new InvalidOperationException(PeriodicDiagnostics.NotMultiples(who,
                string.Join(", ", tones.Select(f => (f / 1e9).ToString("G6", CultureInfo.InvariantCulture) + " GHz"))).Render());
        if (harmonics > MaxShootingHarmonics)
            throw new InvalidOperationException(PeriodicDiagnostics.TooManyHarmonics(who,
                (f0 / 1e6).ToString("G6", CultureInfo.InvariantCulture), harmonics, MaxShootingHarmonics).Render());
        double tstab = a.TStab.Trim().Length > 0 ? Num(a.TStab, g, double.NaN) : 10 / f0;
        if (!(tstab >= 0) || !double.IsFinite(tstab))
            throw new InvalidOperationException(PeriodicDiagnostics.TStab(who, a.TStab.Trim()).Render());
        return new VacaskPeriodic
        {
            Name = a.Name, Shooting = true, ToneHz = tones, MaxHarm = maxHarm, MaxMix = maxMix,
            FundamentalHz = f0, Harmonics = Math.Max(harmonics, 1), TStabS = tstab,
        };
    }

    /// <summary>The greatest common divisor of <paramref name="tones"/> to within <see cref="CoincidenceHz"/>.</summary>
    public static double Fundamental(double[] tones)
    {
        double f0 = tones[0];
        foreach (double f in tones.Skip(1))
        {
            double x = Math.Abs(f0), y = Math.Abs(f);
            while (y > CoincidenceHz) (x, y) = (y, x % y);
            f0 = x;
        }
        return f0;
    }

    /// <summary>The setup of an oscillator analysis: the period guess, the stabilisation and the kick at the OscProbe's node.</summary>
    public static VacaskPeriodic Resolve(OscillatorAnalysis a, ElaboratedNetlist nl)
    {
        string who = $"Oscillator '{a.Name}'";
        var g = nl.ResolvedGlobals;
        if (Analysis.PeriodicKeysRefusal(a) is { } keys) throw new InvalidOperationException(keys);
        if (a.PhaseNoise) throw new InvalidOperationException(PeriodicDiagnostics.PhaseNoise(who).Render());
        if (!Analysis.IsDcStart(a.InitialGuess))
            throw new InvalidOperationException(PeriodicDiagnostics.InitialGuess(who).Render());
        if (string.IsNullOrWhiteSpace(a.FguessExpr))
            throw new InvalidOperationException(PeriodicDiagnostics.NoFguess(who).Render());
        double fguess;
        try { fguess = FreqUnit.ResolveHz(a.FguessExpr, a.Unit, g, nl.GlobalsWithExplicitUnit); }
        catch (ExpressionException ex) { throw new InvalidOperationException("Oscillator " + FreqUnit.UnresolvedFieldMessage("Fguess", a.Name, a.FguessExpr, ex), ex); }
        if (!(fguess > 0) || !double.IsFinite(fguess))
            throw new InvalidOperationException(PeriodicDiagnostics.BadFguess(who).Render());
        int maxHarm = Math.Max(1, (int)Num(a.MaxHarmonicExpr, g, 7));

        var probes = nl.Components.Where(c => c.Model is OscProbeModel && c.Nodes.Length >= 2).ToList();
        var probe = a.Probe.Trim().Length > 0
            ? probes.FirstOrDefault(c => c.InstancePath.Equals(a.Probe.Trim(), StringComparison.Ordinal))
            : probes.Count == 1 ? probes[0] : null;
        if (probe is null)
            throw new InvalidOperationException(a.Probe.Trim().Length > 0
                ? $"{who}: the circuit has no OscProbe '{a.Probe.Trim()}'."
                : $"{who}: the circuit has {(probes.Count == 0 ? "no OscProbe" : "several OscProbes; Probe= says which")}.");

        double kick = a.KickVExpr.Trim().Length > 0 && !a.KickVExpr.Trim().Equals(Analysis.KickVDefault, StringComparison.OrdinalIgnoreCase)
            ? Num(a.KickVExpr, g, double.NaN) : DefaultKick(nl);
        if (!(Math.Abs(kick) > 0) || !double.IsFinite(kick))
            throw new InvalidOperationException(PeriodicDiagnostics.KickV(who).Render());
        int node = probe.Nodes[0] > 0 ? probe.Nodes[0] : probe.Nodes[1];
        if (node <= 0) throw new InvalidOperationException(PeriodicDiagnostics.KickNode(who, probe.InstancePath).Render());
        double sign = probe.Nodes[0] > 0 ? 1 : -1;
        double tstab = a.TStab.Trim().Length > 0 ? Num(a.TStab, g, double.NaN) : 100 / fguess;
        if (!(tstab >= 0) || !double.IsFinite(tstab))
            throw new InvalidOperationException(PeriodicDiagnostics.TStab(who, a.TStab.Trim()).Render());
        return new VacaskPeriodic
        {
            Name = a.Name, Oscillator = true, Shooting = true, ToneHz = [fguess], MaxHarm = maxHarm, MaxMix = 1,
            FundamentalHz = fguess, Harmonics = maxHarm, TStabS = tstab,
            KickNet = nl.Nodes.NameOf(node), KickV = sign * kick,
            Probe = probe.InstancePath, Shunt = OscProbeModel.IsShunt(probe),
        };
    }

    /// <summary>The kick when <c>KickV</c> is auto: 1 % of the largest DC supply, or 10 mV with none (the native seed's own rule).</summary>
    public static double DefaultKick(ElaboratedNetlist nl)
    {
        double big = 0;
        foreach (var ec in nl.Components)
        {
            if (ec.Model is not VdcModel) continue;
            if ((ec.Parameters.TryGetValue("Vdc", out var v) || ec.Parameters.TryGetValue("V", out v)) && v.Kind == ValueKind.Real)
                big = Math.Max(big, Math.Abs(v.AsReal()));
        }
        return big > 0 ? 0.01 * big : 0.01;
    }
}
