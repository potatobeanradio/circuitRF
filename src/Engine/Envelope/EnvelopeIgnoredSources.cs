using CircuitRF.Core.Design;
using CircuitRF.Core.Devices;
using CircuitRF.Core.Elaboration;
using CircuitRF.Diagnostics;

namespace CircuitRF.Engine.Envelope;

/// <summary>
/// The sources an envelope run accepts and does not play: a waveform source (V_Pulse … I_Expr), which is a constant in every
/// analysis but transient, and a tone on none of the run's frequencies, which is stamped nowhere. Read by the run and by
/// <c>circuitrf check</c>, so both say the same thing.
/// </summary>
public static class EnvelopeIgnoredSources
{
    /// <summary>The warnings for <paramref name="nl"/> under <paramref name="plan"/>, each with the key it is raised once under.</summary>
    public static IReadOnlyList<(string Key, Diagnostic Warning)> Find(EnvelopeRunner.Plan plan, ElaboratedNetlist nl)
    {
        var found = new List<(string, Diagnostic)>();
        foreach (var ec in nl.Components)
            if (ec.Model is WaveformSourceModel w && Varies(w, plan.Params.StopS))
                found.Add(("envelope-waveform-held:" + ec.InstancePath,
                           EnvelopeToneDiagnostics.WaveformHeld(plan.Name, w.TypeName, ec.InstancePath, w.SteadyValue, w.IsCurrent)));

        var tones = new List<(ElaboratedComponent Ec, double Hz)>();
        foreach (var ec in nl.Components)
        {
            IEnumerable<double> hz = ec.Model switch
            {
                // A tone at 0 Hz is stamped at DC, and one of no amplitude is missed by nobody.
                ToneSourceModelBase t => t.Tones.Where(x => x.Phasor.Magnitude > 0).Select(x => x.FreqHz),
                PnToneModel pn => pn.ToneFreqsHz,
                P1ToneModel when plan.Mode == "single" => [EnvelopeEngineMt.ToneHz(ec)],   // else a fundamental of its own
                _ => [],
            };
            tones.AddRange(hz.Where(f => f >= 1.0).Distinct().Select(f => (ec, f)));
        }
        var sources = nl.Components.Select(c => c.Model).OfType<ModSourceModel>().ToArray();
        if (tones.Count == 0 || sources.Length == 0) return found;      // the signals are generated only when a tone asks

        double[] centres = plan.Mode == "single"
            ? [sources[0].FcHz]
            : [.. EnvelopeEngineMt.Plan(sources, EnvelopeEngineMt.ToneSources(nl), sources[0].FcHz, plan.Params.MaxHarm, plan.MaxMixOrder)
                                  .Select(g => g.centreHz)];
        if (centres.Length > 2) return found;                            // refused by the run itself
        double nearCarrier = sources.SelectMany(s => s.Signal.Carriers).Max(c => 3 * Math.Max(c.Spec.BandwidthHz, 1e6));
        foreach (var (ec, f) in tones)
        {
            if (EnvelopeEngineMt.Reaches(centres, sources[0].FcHz, plan.Params.MaxHarm, plan.MaxMixOrder, f)) continue;
            found.Add(ec.Model is P1ToneModel
                ? ("envelope-tone-off:" + ec.InstancePath,
                   EnvelopeToneDiagnostics.OffSingleEnvelope(plan.Name, ec.InstancePath, f, sources[0].FcHz))
                : ($"envelope-tone-ignored:{ec.InstancePath}:{f:R}",
                   EnvelopeToneDiagnostics.ToneIgnored(plan.Name, ec.ComponentType, ec.InstancePath, f, slow: f <= nearCarrier)));
        }
        return found;
    }

    /// <summary>True when the waveform leaves the value the run holds it at, anywhere in the run. The samples are spread by the
    /// golden ratio, so a repeating waveform cannot fall in step with them; the corners catch a pulse between two samples.</summary>
    private static bool Varies(WaveformSourceModel w, double stopS)
    {
        const int samples = 512;
        const double golden = 0.6180339887498949;
        double held = w.SteadyValue;
        bool Differs(double t) => Math.Abs(w.ValueAt(t) - held) is var d && !(d <= 1e-9 * Math.Max(1e-3, Math.Abs(held)));
        for (int i = 0; i <= samples; i++)
            if (Differs(stopS * (i * golden % 1.0))) return true;
        return w.Breakpoints(0, stopS).Take(samples).Any(Differs);
    }
}
