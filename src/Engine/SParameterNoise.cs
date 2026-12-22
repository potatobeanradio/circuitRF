using System.Numerics;
using CircuitRF.Core;
using CircuitRF.Core.Devices;
using CircuitRF.Core.Devices.Composed;
using CircuitRF.Core.Devices.External;
using CircuitRF.Core.Elaboration;
using CircuitRF.Engine.Envelope;
using CSparse.Complex.Factorization;
using NumFlat;
using RfCore;
using RfCore.Data;

namespace CircuitRF.Engine;

/// <summary>
/// One part's small-signal noise at one frequency: the correlation of the noise currents it injects INTO
/// <paramref name="Nodes"/> (circuit node indices, ground excluded), single-sided and absolute, A²/Hz, with
/// <c>C[a, b] = ⟨j_a·conj(j_b)⟩</c> for <c>Nodes[a]</c>, <c>Nodes[b]</c>. A default value contributes nothing.
/// </summary>
public readonly record struct NoiseCurrents(int[] Nodes, Mat<Complex> C)
{
    /// <summary>brief-paa-7 — the same correlation held sparse, in place of <see cref="C"/>: a Phased Antenna Array's, whose N can be thousands.
    /// Only the S-parameter noise asks for it (<see cref="SParameterNoise.Sources"/>' <c>structured</c>); every other consumer gets it dense.</summary>
    public CircuitRF.Core.Devices.Arrays.ArrayCorrelation? Structured { get; init; }
}

/// <summary>One noisy entry of the S-parameter noise analysis: its label on the part axis and its noise currents at ω.</summary>
internal sealed record NoiseSource(string Label, Func<double, NoiseCurrents> At);

/// <summary>What the S-parameter noise analysis does with one part (<see cref="SParameterNoise.Table"/>).</summary>
public enum NoiseModelKind
{
    /// <summary>Thermal, by Bosma's theorem, at <see cref="NoiseModelRow.Kelvin"/>: a passive linear part.</summary>
    Thermal,
    /// <summary>The noise parameters in an S-parameter block's file.</summary>
    FileData,
    /// <summary>The noise sources an external device's model declares, at the DC operating point.</summary>
    DeviceSources,
    /// <summary>A noise figure stated on the part (<c>NF=</c> on the system amplifier): its four noise parameters.</summary>
    Specified,
    /// <summary><c>Noise=no</c> on the part.</summary>
    SwitchedOff,
    /// <summary>No noise, for <see cref="NoiseModelRow.Reason"/>.</summary>
    Noiseless,
    /// <summary>brief-paa-7 — a Phased Antenna Array: what its elements see through their patterns (its sky) and the rest at
    /// <see cref="NoiseModelRow.Kelvin"/>, its physical temperature.</summary>
    Antenna,
}

/// <summary>
/// One row of the noise model table: a part, or a coupled group whose <paramref name="Label"/> joins its members' paths with
/// <c>+</c> (the label it carries on the noise cubes' part axis), its component types joined the same way, and what the
/// noise analysis makes of it. <paramref name="Kelvin"/> is set for <see cref="NoiseModelKind.Thermal"/>; the file and
/// the band of its noise rows (Hz) for <see cref="NoiseModelKind.FileData"/>; the source names for
/// <see cref="NoiseModelKind.DeviceSources"/>; the stated NF (dB, NaN when only NFopt was stated) and the four noise
/// parameters for <see cref="NoiseModelKind.Specified"/>; a reason for the other two. <paramref name="ByDefinition"/> marks a port or an
/// independent source, which the noiseless warning does not name.
/// </summary>
public sealed record NoiseModelRow(string Label, string Types, NoiseModelKind Kind)
{
    public double Kelvin { get; init; } = double.NaN;
    public string? File { get; init; }
    public double BandLoHz { get; init; } = double.NaN;
    public double BandHiHz { get; init; } = double.NaN;
    public IReadOnlyList<string>? SourceNames { get; init; }
    public double NfDb { get; init; } = double.NaN;
    /// <summary>For a thermal part inside a composed FET: that FET's core, whose state sets the temperature — the device's,
    /// self-heating included, or <c>Tg</c> for its <c>Ri</c> (<see cref="AtGateTemperature"/>).</summary>
    public string? DeviceOf { get; init; }
    public bool AtGateTemperature { get; init; }
    public TwoPortNoise? Specified { get; init; }
    public string? Reason { get; init; }
    public bool ByDefinition { get; init; }
}

/// <summary>
/// The noise half of an S-parameter run (<c>Noise=yes</c>): the noise-wave correlation <c>Cs = ⟨b·bᴴ⟩</c> (W/Hz) of the
/// outgoing waves with every port terminated in its own noiseless Z0 — the network the wave path already factorises.
///
/// <para><b>Port waves.</b> With no drive, port k's current is <c>−V_k/Z0_k</c>, so the Kurokawa wave the S extraction
/// reads is <c>b_k = (V_k − Z0_k*·I_k)/(2√Re Z0_k) = (√Re Z0_k / Z0_k)·V_k</c>. The port-voltage row of <c>M⁻¹</c> is one
/// TRANSPOSED solve per port on the same factorisation, and CSparse's <c>SolveTranspose</c> is Hermitian (Mᴴy = u), so
/// the row is <c>conj(y)</c> (src/Engine/RESOLVED.md). Then <c>Cs = D·Σ H·C·Hᴴ·Dᴴ</c> over the parts' noise currents,
/// <c>H[k, a] = conj(y_k[node_a − 1])</c>, <c>D = diag(√Re Z0/Z0)</c>: N extra back-substitutions per frequency.</para>
///
/// <para><b>Passive parts</b> (<see cref="Bosma"/>) are thermal at their own temperature, a passive S-parameter block
/// included. A two-port S-parameter block with noise data uses that data instead, passive or not, and an external device
/// the noise sources its model declares, at the DC operating point. Everything else — built-in nonlinear devices, active
/// or black-box linear parts, S-parameter blocks with gain and no noise data, external devices that declare no sources —
/// is noiseless and named in one warning; ports and independent sources are noiseless by definition.</para>
/// </summary>
public static class SParameterNoise
{
    /// <summary>The pseudo-inverse's singular-value cut, relative to the largest: what reads as an ideal tie.</summary>
    private const double TieCut = 1e-10;

    /// <summary>
    /// THE SEAM: every noisy part of <paramref name="nl"/> as a labelled function of ω giving its <see cref="NoiseCurrents"/>,
    /// in the order <see cref="Classify"/> lists them. Built once per netlist; a later noise model (a device's own noise
    /// sources, a system block's NF) is one more entry here. Every entry is evaluated BEFORE the frequency's assembly: a
    /// recorded stamp writes the model's branch index, and the assembly then writes the real one back.
    /// </summary>
    /// <param name="claim">A row the caller models itself (harmonic-balance noise claims every device with its own sources,
    /// to evaluate them over the large-signal waveform, and a Mixer with an NF): neither added here nor warned about.</param>
    /// <param name="structured">brief-paa-7 — hand a Phased Antenna Array's correlation over sparse (<see cref="NoiseCurrents.Structured"/>),
    /// which the S-parameter noise reads; false makes it dense for the analyses that read every part's noise as a dense block.</param>
    internal static List<NoiseSource> Sources(ElaboratedNetlist nl, double[] freqsHz, double[]? dcNodeVoltages,
                                              Func<NoiseModelRow, List<ElaboratedComponent>, bool>? claim = null, bool structured = false)
    {
        var entries = Classify(nl, freqsHz);
        var sources = new List<NoiseSource>();
        var silent  = new List<string>();
        foreach (var (row, parts) in entries)
        {
            // A device noisy in part (a FET's Ri with no drain source) is named whoever models the rest of it.
            if (row is { Kind: NoiseModelKind.DeviceSources, Reason: DrainNoiselessReason })
                silent.Add($"{parts[0].ComponentType}:{parts[0].InstancePath} (its drain)");
            if (claim?.Invoke(row, parts) == true) continue;
            switch (row.Kind)
            {
                case NoiseModelKind.FileData:
                    sources.Add(new(row.Label, DataFile(parts[0], (SnpModel)parts[0].Model, nl, freqsHz)));
                    break;
                case NoiseModelKind.DeviceSources:
                    sources.Add(new(row.Label, DeviceSources(parts[0], row.Kelvin, freqsHz, dcNodeVoltages, nl)));
                    break;
                case NoiseModelKind.Specified:
                    sources.Add(new(row.Label, Amplifier(parts[0], (AmplifierModel)parts[0].Model)));
                    break;
                case NoiseModelKind.Antenna:
                    sources.Add(new(row.Label, Antenna(parts[0], (PhasedArrayModel)parts[0].Model, row.Kelvin, nl, structured)));
                    break;
                case NoiseModelKind.Thermal when parts is [{ Model: PhasedArrayFeedModel feed } split] && feed.SourceNode(split, 0) > 0:
                    sources.Add(new(row.Label, Split(split, feed, row.Kelvin, structured)));
                    break;
                case NoiseModelKind.Thermal:
                    // Non-mutual first, so a Mutual reads its inductors' branches of THIS recording.
                    ElaboratedComponent[] seq = [.. parts.Where(ec => ec.Model is not MutualInductanceModel),
                                                 .. parts.Where(ec => ec.Model is MutualInductanceModel)];
                    double kelvin = row.Kelvin;
                    if (row.DeviceOf is { } corePath)
                    {
                        // A composed FET's parasitic: at the device's temperature at the operating point — the heated one
                        // when it heats itself — or, for its Ri, at the model's gate temperature Tg there.
                        var coreEc = nl.Components.First(c => c.InstancePath == corePath);
                        var core   = (ComposedCoreModel)coreEc.Model;
                        var bias   = SParameterEngine.BuildBias(coreEc, dcNodeVoltages);
                        kelvin = row.AtGateTemperature ? core.GateNoiseKelvin(bias)!.Value : core.DeviceKelvin(bias);
                    }
                    // A file a hair over passive has a direction of slightly negative noise power: none, in truth.
                    bool rounded = seq is [{ Model: SnpModel } one] && one.ActivityFor(freqsHz) != Activity.Passive;
                    sources.Add(new(row.Label, w =>
                    {
                        var c = Bosma(EnvelopeTangentCheck.Recorded(r => { foreach (var ec in seq) StampLinear(ec, r, w); }), kelvin);
                        return rounded && c.Nodes is { Length: > 0 } ? c with { C = NonNegative(c.C) } : c;
                    }));
                    break;
                case NoiseModelKind.Noiseless when !row.ByDefinition:
                    silent.AddRange(parts.Select(ec => $"{ec.ComponentType}:{ec.InstancePath}"));
                    break;
            }
        }

        if (silent.Count > 0)
            nl.AddWarningOnce(NoiseDiagnostics.NoiselessKey, NoiseDiagnostics.Noiseless(silent).Render());
        return sources;
    }

    /// <summary>
    /// What the noise analysis makes of every part of <paramref name="nl"/>, each listed once, in netlist order: the one
    /// classification <see cref="Sources"/> builds the noise from and <c>explain --analysis</c> reports, so the two cannot
    /// disagree. A <c>Mutual</c> and the inductors it couples are one entry, labelled with their paths joined by <c>+</c>:
    /// the coupled branches are one lossy network, and <c>Noise=no</c> on any member quiets all of it. Reads no file it does
    /// not have to and starts no device: a device's sources are counted from its descriptor.
    /// </summary>
    public static IReadOnlyList<NoiseModelRow> Table(ElaboratedNetlist nl, double[] freqsHz)
        => [.. Classify(nl, freqsHz).Select(e => e.Row)];

    private static List<(NoiseModelRow Row, List<ElaboratedComponent> Parts)> Classify(ElaboratedNetlist nl, double[] freqsHz)
    {
        var comps = nl.Components;
        int n = comps.Count;

        // A Mutual and the inductors it couples are one lossy network: one recording, in StampAll's two-phase order.
        var group = Enumerable.Range(0, n).ToArray();
        int Find(int i) => group[i] == i ? i : group[i] = Find(group[i]);
        var at = new Dictionary<ComponentModel, int>(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < n; i++) at[comps[i].Model] = i;
        for (int i = 0; i < n; i++)
            if (comps[i].Model is MutualInductanceModel k)
                foreach (var l in new[] { k.Coupled.First, k.Coupled.Second })
                    if (l is ComponentModel m && at.TryGetValue(m, out int j)) group[Find(j)] = Find(i);

        // Entries in the order their first member appears; a part noiseless by definition is never grouped.
        var members = new Dictionary<int, List<ElaboratedComponent>>();
        var order   = new List<int>();
        for (int i = 0; i < n; i++)
        {
            int g = IsNoiselessByDefinition(comps[i]) ? -1 - i : Find(i);
            if (!members.TryGetValue(g, out var list)) { members[g] = list = []; order.Add(g); }
            list.Add(comps[i]);
        }

        // Composed FETs (brief NZ-4): each core by the prefix its cell's elements share, "X1." for "X1.core".
        string coreSuffix = "." + ComposedNetworkTemplate.CoreInstanceName;
        var cores = comps.Where(ec => ec.Model is ComposedCoreModel && ec.InstancePath.EndsWith(coreSuffix, StringComparison.Ordinal))
                         .ToDictionary(ec => ec.InstancePath[..^(coreSuffix.Length - 1)], ec => ec, StringComparer.Ordinal);
        ElaboratedComponent? CoreOf(ElaboratedComponent ec)
        {
            foreach (var (prefix, core) in cores)
                if (!ReferenceEquals(core, ec) && ec.InstancePath.StartsWith(prefix, StringComparison.Ordinal)
                    && ec.InstancePath.IndexOf('.', prefix.Length) < 0)
                    return core;
            return null;
        }

        var result = new List<(NoiseModelRow, List<ElaboratedComponent>)>(order.Count);
        foreach (int g in order)
        {
            var parts = members[g];
            string label = string.Join("+", parts.Select(ec => ec.InstancePath));
            string types = string.Join("+", parts.Select(ec => ec.ComponentType));
            NoiseModelRow Row(NoiseModelKind kind) => new(label, types, kind);

            if (g < 0)
            {
                result.Add((Row(NoiseModelKind.Noiseless) with { ByDefinition = true, Reason = WhyNoiselessByDefinition(parts[0]) }, parts));
                continue;
            }
            // A self-heating composed FET's thermal network: its R and C carry heat, not current, and have no Johnson noise.
            if (parts is [var heat] && CoreOf(heat) is { Model: ComposedCoreModel { Loaded.Model.Thermal: { } thermal } } owner
                && ComposedNetworkTemplate.ThermalElementNames(thermal).Any(n => heat.InstancePath.EndsWith("." + n, StringComparison.Ordinal)))
            {
                result.Add((Row(NoiseModelKind.Noiseless) with
                {
                    ByDefinition = true,
                    Reason = $"the thermal network of {owner.InstancePath[..^coreSuffix.Length]}: it carries heat, not current",
                }, parts));
                continue;
            }
            // The user's statement, not a gap: listed, never warned about.
            if (parts.FirstOrDefault(ec => ec.NoiseOff) is { } off)
            {
                result.Add((Row(NoiseModelKind.SwitchedOff) with
                {
                    Reason = parts.Count == 1 ? "Noise=no" : $"Noise=no on {off.InstancePath}, which quiets the coupled group",
                }, parts));
                continue;
            }
            // An S-parameter block with noise data is noisy by its own statement, passive or not.
            if (parts is [{ Model: SnpModel snp } block] && snp.NoiseData(block) is { Count: > 0 } rows)
            {
                result.Add((Row(NoiseModelKind.FileData) with
                {
                    File = snp.FilePath, BandLoHz = rows[0].Hz, BandHiHz = rows[^1].Hz,
                }, parts));
                continue;
            }
            // A system amplifier with a stated noise figure: its four noise parameters, through its own Y.
            if (parts is [{ Model: AmplifierModel { NoiseParameters: { } spec, HasAdmittance: true } amp }])
            {
                result.Add((Row(NoiseModelKind.Specified) with
                {
                    NfDb = amp.NoiseSpec!.NfDb ?? double.NaN, Specified = spec,
                }, parts));
                continue;
            }
            // brief-paa-7 — a Phased Antenna Array: its elements' noise is what their patterns see, and its own temperature for the rest.
            if (parts is [{ Model: PhasedArrayModel array } antenna] && PhasedArrayModel.SourceNode(antenna, 0, array.PortCount) > 0)
            {
                double physical = Temperature.ResolveDeviceC(antenna.Parameters, nl.AmbientC) + Temperature.KelvinOffset;
                result.Add((Row(NoiseModelKind.Antenna) with
                {
                    Kelvin = physical,
                    Reason = array.Sky is { } sky ? sky.Description : $"its own temperature, {physical:G5} K, in every direction (no Tsky or Tground)",
                }, parts));
                continue;
            }
            // A model that declares noise sources — a built-in device whose noise parameters turn some on, or an external
            // device whose model declares them — on the one seam (brief NZ-4); one that declares none is named below.
            if (parts is [{ Model: { NoiseSources.Count: > 0 } noisy } one])
            {
                result.Add((Row(NoiseModelKind.DeviceSources) with
                {
                    SourceNames = [.. noisy.NoiseSources.Select(x => x.Name)],
                    Kelvin = Temperature.ResolveDeviceC(one.Parameters, nl.AmbientC) + Temperature.KelvinOffset,
                    // A FET with Ri and no drain source is noisy at its gate only: the drain is a gap, and warned about (D4).
                    Reason = noisy is Core.Devices.Fet.FetModelBase { HasDrainNoise: false } ? DrainNoiselessReason : null,
                }, parts));
                continue;
            }
            if (parts.FirstOrDefault(ec => !IsThermal(ec, freqsHz)) is { } loud)
            {
                result.Add((Row(NoiseModelKind.Noiseless) with { Reason = WhyNoNoiseModel(loud, freqsHz) }, parts));
                continue;
            }
            // A coupled group with members at different temperatures is taken at the hottest one; exact would need
            // each inductor's loss separated from the coupling, which the stamp does not expose.
            double kelvin = parts.Max(ec => Temperature.ResolveDeviceC(ec.Parameters, nl.AmbientC)) + Temperature.KelvinOffset;
            // A composed FET's parasitic — one element, or a coupled group whose members all belong to the one device.
            if (CoreOf(parts[0]) is { Model: ComposedCoreModel cc } coreEc
                && parts.All(ec => ReferenceEquals(CoreOf(ec), coreEc)))
            {
                string device = coreEc.InstancePath[..^coreSuffix.Length];
                bool gate = parts is [var member] && cc.Loaded.Model.Core.Noise?.Tg is not null
                            && member.InstancePath.EndsWith("." + ModelNoise.GateResistorName, StringComparison.Ordinal);
                result.Add((Row(NoiseModelKind.Thermal) with
                {
                    Kelvin = Temperature.ToKelvin(cc.RequestedC),
                    DeviceOf = coreEc.InstancePath,
                    AtGateTemperature = gate,
                    Reason = gate ? $"at {device}'s gate temperature Tg"
                         : cc.HasThermalNode ? $"{device}'s temperature, plus its self-heating at the operating point"
                         : $"{device}'s temperature",
                }, parts));
                continue;
            }
            result.Add((Row(NoiseModelKind.Thermal) with { Kelvin = kelvin }, parts));
        }
        return result;
    }

    /// <summary>The reason on a FET's device-sources row when only its Ri is noisy.</summary>
    internal const string DrainNoiselessReason = "its drain is noiseless: Ri is set, and neither Td nor Kf";

    /// <summary>Why a part that is noiseless by definition is, in a few words.</summary>
    private static string WhyNoiselessByDefinition(ElaboratedComponent ec) => ec.Model switch
    {
        PortModel or TermModel => "a port: the run's own noiseless termination",
        TunerModel             => "a tuner: the loadpull's own noiseless termination",
        PropagationChannelModel => "a Propagation Channel into an array: the channel adds no noise, and the array's is its elements' own",
        _                      => "an independent source, zeroed in a small-signal run",
    };

    /// <summary>Why a part the analysis would like to give noise to has none.</summary>
    private static string WhyNoNoiseModel(ElaboratedComponent ec, double[] freqsHz) => ec.Model switch
    {
        ExternalDeviceModel => "its model declares no noise sources",
        AmplifierModel { NoiseParameters: not null } =>
            "an amplifier whose reverse loop gain is unity has no admittance to write its noise through",
        AmplifierModel => "a system amplifier with no NF=",
        MixerModel mx => "a mixer has no conversion path without an LO, so it stays out of the small-signal noise as it does " +
                         "out of the small-signal S" + (mx.NoiseFigureDb is { } nf
                             ? $"; its NF={nf.ToString("G6", System.Globalization.CultureInfo.InvariantCulture)} dB " +
                               $"({(mx.NoiseFigureType == MixerNoiseFigureType.Dsb ? "DSB" : "SSB")}) is for harmonic-balance and envelope noise"
                             : ""),
        IdealSBlockModel when ec.ActivityFor(freqsHz) == Activity.BlackBox =>
            $"a system block whose S-matrix is not passive ({ec.Model.PassivationNote})",
        SnpModel            => "an S-parameter block that is not passive and has no noise data in its file",
        Core.Devices.Fet.FetModelBase => "a FET with none of Ri, Td or Kf set",
        SddModel => "an SDD, whose equations describe no noise sources",
        ComposedCoreModel { Loaded.Model.Core.Noise: null } => "a composed FET whose .cmodel has no Noise block",
        ComposedCoreModel => "a composed FET whose Noise block states no drain noise (Td or Kf)",
        _ when ec.Model.Kind != ModelKind.Linear => "a built-in nonlinear model, which has no noise sources",
        _ => ec.ActivityFor(freqsHz) switch
        {
            Activity.ActiveExact or Activity.ActiveUserScaled => "a linear part with a dependent source or a negative resistance",
            _                                                 => "a linear part whose activity cannot be measured",
        },
    };

    /// <summary>
    /// Whether <see cref="Elaborator.NoiseParamName"/> on this part can ever do anything: false for a port, an independent
    /// source and an ideal element (a probe, a short), which have no noise to switch off — what <c>check</c> reports as INFO.
    /// </summary>
    public static bool CanBeNoisy(ElaboratedComponent ec) =>
        !IsNoiselessByDefinition(ec) && ec.Model is not (IProbeModel or ShortModel or WSProbeModel);

    /// <summary>Ports (the run's noiseless terminations, or inert when buried), tuners (a loadpull's terminations: noiseless
    /// by definition, as a port is — brief NZ-6) and independent sources (zeroed).</summary>
    private static bool IsNoiselessByDefinition(ElaboratedComponent ec) =>
        ec.Model is PortModel or TermModel or TunerModel or VdcModel or IdcModel or WaveformSourceModel or IDriveScalable   // IDriveScalable: P1Tone, ModSource, PnTone, tones
        // brief PCH-12: a channel whose receive end is an array has no receive pin to be thermal at RxTant, and the array's
        // elements carry their own noise (PAA-7). Classed as thermal on its stamp, it injected noise on the arrays' element
        // nodes, the ray unknowns and an absent pin's placeholder node, which ran past an envelope's right-hand side.
        || ec.Model is PropagationChannelModel { RxPin: < 0 };

    /// <summary>A linear part with no dependent source: thermal noise at its own temperature. A passive S-parameter block
    /// with no noise data is one (its activity is measured on its file, with room for its rounding), and so is a passive system block carrying a
    /// passive intermod: the overlay is a nonlinearity and adds no noise, so the block is thermal on its linear S.</summary>
    private static bool IsThermal(ElaboratedComponent ec, double[] freqsHz) =>
        (ec.Model.Kind == ModelKind.Linear || ec.Model is IdealSBlockModel)
        && (ec.ActivityFor(freqsHz) == Activity.Passive || ec.Model is ZPortModel z && z.IsPassiveOver(freqsHz)
            || ec.Model is SnpModel f && f.IsThermalOver(ec, freqsHz));

    /// <summary>The linear stamp a thermal part's noise is recorded from: the part's own, or a system block's linear S when
    /// a passive intermod makes it nonlinear (its <c>Stamp</c> then stands down). A system block allocates branch unknowns,
    /// so it carries no multiplier, and calling the model directly loses none.</summary>
    private static void StampLinear(ElaboratedComponent ec, IMnaContext r, double w)
    {
        if (ec.Model is IdealSBlockModel { Kind: ModelKind.Nonlinear } block) block.StampLinearS(r, ec, w);
        else ec.Stamp(r, w);
    }

    /// <summary>
    /// brief-paa-7 — a Phased Antenna Array's noise: the wave each element emits, b = S·a + c, read off its source node's 1 S conductance, so
    /// the correlation of c is the correlation of the currents injected there (PhasedArrayModel.NoiseCorrelation). Its run note is said once.
    /// </summary>
    private static Func<double, NoiseCurrents> Antenna(ElaboratedComponent ec, PhasedArrayModel array, double kelvin, ElaboratedNetlist nl, bool structured)
    {
        int n = array.PortCount;
        int[] nodes = [.. Enumerable.Range(0, n).Select(e => PhasedArrayModel.SourceNode(ec, e, n))];
        return w =>
        {
            var r = array.NoiseCorrelation(w / (2 * Math.PI), kelvin);
            if (r.Note is { } note) nl.AddNoteOnce($"phased-array-noise:{ec.InstancePath}", $"{PhasedArrayModel.Describe(ec.InstancePath)}: {note}");
            return Currents(nodes, r.Correlation, structured);
        };
    }

    /// <summary>brief-paa-7 — a Feed-mode beamformer's thermal noise in closed form (PhasedArrayFeedModel.NoiseCorrelation): the Bosma noise of its S,
    /// on its ports' source nodes, with no dense matrix at any size.</summary>
    private static Func<double, NoiseCurrents> Split(ElaboratedComponent ec, PhasedArrayFeedModel feed, double kelvin, bool structured)
    {
        int[] nodes = [.. Enumerable.Range(0, feed.Elements + 1).Select(p => feed.SourceNode(ec, p))];
        return w => feed.NoiseCorrelation(w / (2 * Math.PI), kelvin) is { } c ? Currents(nodes, c, structured) : default;
    }

    private static NoiseCurrents Currents(int[] nodes, CircuitRF.Core.Devices.Arrays.ArrayCorrelation c, bool structured)
    {
        if (structured) return new NoiseCurrents(nodes, default) { Structured = c };
        var d = c.Dense();
        int n = nodes.Length;
        var m = new Mat<Complex>(n, n);
        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++) m[i, j] = d[i, j];
        return new NoiseCurrents(nodes, m);
    }

    /// <summary>
    /// A system amplifier's stated noise (<see cref="AmplifierModel.NoiseParameters"/>): the chain correlation of its four
    /// noise parameters as port currents, <c>C_Y = T⁻¹·C_A·T⁻ᴴ</c>, with Y the power-wave admittance of the S it stamps at
    /// its own reference impedances — the same route an S-parameter block's file noise takes (<see cref="DataFile"/>), so
    /// the block is exactly a two-port with noise data. Each port's current is across its own ± pair (the family's 2N-net
    /// convention). Frequency-flat, as the block is: computed once.
    /// </summary>
    private static Func<double, NoiseCurrents> Amplifier(ElaboratedComponent ec, AmplifierModel amp)
    {
        var s = new Mat<Complex>(2, 2);
        var sAt = amp.SAt(0.0);
        for (int i = 0; i < 2; i++)
            for (int j = 0; j < 2; j++)
                s[i, j] = sAt[i, j];
        var y  = NoiseMetrics.PowerWaveAdmittance(s, [.. amp.Z0At(0.0)]);
        var cy = NoiseMetrics.AdmittanceFromChain(NoiseMetrics.ChainCorrelation(amp.NoiseParameters!.Value), y);
        var currents = AcrossPairs(new Complex(ec.Multiplicity, 0) * cy, [(ec.Nodes[0], ec.Nodes[1]), (ec.Nodes[2], ec.Nodes[3])]);
        return _ => currents;
    }

    /// <summary>
    /// Port currents' correlation <paramref name="cy"/> as node injections when each port has its own reference: port k's
    /// current enters at <c>Plus</c> and leaves at <c>Minus</c>. Ground rows are dropped.
    /// </summary>
    private static NoiseCurrents AcrossPairs(Mat<Complex> cy, (int Plus, int Minus)[] ports)
    {
        int n = ports.Length;
        var nodes = ports.SelectMany(p => new[] { p.Plus, p.Minus }).Where(x => x > 0).Distinct().ToArray();
        if (nodes.Length == 0) return default;
        var t = new Mat<Complex>(nodes.Length, n);
        for (int k = 0; k < n; k++)
        {
            int a = Array.IndexOf(nodes, ports[k].Plus), b = Array.IndexOf(nodes, ports[k].Minus);
            if (a >= 0) t[a, k] += 1;
            if (b >= 0) t[b, k] -= 1;
        }
        return new NoiseCurrents(nodes, t * cy * t.ConjugateTranspose());
    }

    /// <summary>
    /// A model's own noise sources (<see cref="ComponentModel.NoiseSources"/>), read once, here, at the DC operating point
    /// the run linearises the device about (<see cref="SParameterEngine.BuildBias"/>) and the device temperature
    /// <paramref name="kelvin"/>, for every sweep frequency (<see cref="ComponentModel.NoiseDensitiesAt"/>). Source s from
    /// terminal a to terminal b with density p is a current noise source: on circuit nodes (na, nb) it adds
    /// <c>p·[[1, −1], [−1, 1]]</c>, or p on na alone when b is ground; a correlated pair adds <c>ρ·√(p_s·p_t)</c> between
    /// their incidences. A terminal on ground drops out, and a pair collapsed onto one node cancels. Times the multiplicity,
    /// m independent copies; the model never applies it. One branch for a built-in device and an external one alike.
    /// </summary>
    private static Func<double, NoiseCurrents> DeviceSources(
        ElaboratedComponent ec, double kelvin, double[] freqsHz, double[]? dcNodeVoltages, ElaboratedNetlist nl)
    {
        var decl = ec.Model.NoiseSources;
        var psd  = ec.Model.NoiseDensitiesAt(ec, SParameterEngine.BuildBias(ec, dcNodeVoltages), kelvin, freqsHz)!;
        // A flicker source has no density at 0 Hz: that point's noise answers are NaN, and the run says why.
        for (int k = 0; k < freqsHz.Length; k++)
            for (int s = 0; s < decl.Count; s++)
                if (!double.IsFinite(psd[k, s]))
                {
                    nl.AddWarningOnce($"{NoiseDiagnostics.NonFiniteDensityKey}:{ec.InstancePath}",
                        NoiseDiagnostics.NonFiniteDensity($"{ec.ComponentType}:{ec.InstancePath}", decl[s].Name, freqsHz[k]).Render());
                    k = freqsHz.Length; break;
                }
        int Circuit(int t) => t < 0 || t >= ec.Nodes.Length ? 0 : ec.Nodes[t];
        var pairs = decl.Select(s => (A: Circuit(s.TerminalA), B: Circuit(s.TerminalB))).ToArray();
        int[] nodes = [.. pairs.SelectMany(p => new[] { p.A, p.B }).Where(n => n > 0).Distinct()];
        if (nodes.Length == 0) return _ => default;

        // Keyed by ω exactly as RunRange computes it (2π·f), so the lookup is an equality of the same double.
        var at = new Dictionary<double, NoiseCurrents>();
        for (int k = 0; k < freqsHz.Length; k++)
        {
            var c = new Mat<Complex>(nodes.Length, nodes.Length);
            for (int s = 0; s < pairs.Length; s++)
            {
                double p = ec.Multiplicity * psd[k, s];
                int a = Array.IndexOf(nodes, pairs[s].A), b = Array.IndexOf(nodes, pairs[s].B);
                if (a >= 0) c[a, a] += p;
                if (b >= 0) c[b, b] += p;
                if (a >= 0 && b >= 0) { c[a, b] -= p; c[b, a] -= p; }

                if (decl[s].CorrelatedWith is int t and >= 0 && t < s)
                {
                    Complex x = decl[s].Correlation * ec.Multiplicity * Math.Sqrt(psd[k, s] * psd[k, t]);
                    int ta = Array.IndexOf(nodes, pairs[t].A), tb = Array.IndexOf(nodes, pairs[t].B);
                    // ⟨j_s·conj(j_t)⟩ = x on the incidences e_s·e_tᵀ, and its conjugate on e_t·e_sᵀ.
                    foreach (var (i, si) in new[] { (a, 1.0), (b, -1.0) })
                        foreach (var (j, tj) in new[] { (ta, 1.0), (tb, -1.0) })
                        {
                            if (i < 0 || j < 0) continue;
                            c[i, j] += si * tj * x;
                            c[j, i] += si * tj * Complex.Conjugate(x);
                        }
                }
            }
            at[2.0 * Math.PI * freqsHz[k]] = new NoiseCurrents(nodes, c);
        }
        return w => at[w];
    }

    /// <summary>
    /// A two-port S-parameter block's own noise data (<see cref="SnpModel.NoiseAt"/>): the chain correlation of its noise
    /// parameters, as absolute densities at T0 whatever the ambient, turned into the short-circuit currents across its
    /// ports, <c>C_Y = T⁻¹·C_A·T⁻ᴴ</c>, with Y the power-wave admittance of the S it stamps at the file's R, times its
    /// multiplicity (m independent copies in parallel). Rows outside the sweep's band and data that is not physical are
    /// each reported once, here, and the data is used as given.
    /// </summary>
    private static Func<double, NoiseCurrents> DataFile(
        ElaboratedComponent ec, SnpModel snp, ElaboratedNetlist nl, double[] freqsHz)
    {
        var rows = snp.NoiseData(ec);
        string who = $"{ec.ComponentType}:{ec.InstancePath}";
        double lo = rows[0].Hz, hi = rows[^1].Hz;
        if (freqsHz.Length > 0 && (freqsHz.Min() < lo || freqsHz.Max() > hi))
            nl.AddWarningOnce($"{NoiseDiagnostics.DataBandKey}:{ec.InstancePath}",
                              NoiseDiagnostics.DataOutsideBand(who, lo, hi, freqsHz.Min(), freqsHz.Max()).Render());
        // Measured data rounded to 0.01 dB misses the bound by up to ~1e-3 in the factor; that is not worth a warning.
        var bad = rows.Where(r => !NoiseMetrics.IsRealizable(r.Noise, 1e-3)).ToList();
        if (bad.Count > 0)
            nl.AddWarningOnce($"{NoiseDiagnostics.DataUnphysicalKey}:{ec.InstancePath}",
                              NoiseDiagnostics.DataUnphysical(who, bad[0].Hz, bad.Count, rows.Count).Render());

        int[] ports = [ec.Nodes[0], ec.Nodes[1]];
        return w =>
        {
            double hz = w / (2 * Math.PI);
            var p  = snp.NoiseAt(ec, hz)!.Value;
            var y  = RFNetwork.SToY(snp.SAt(ec, hz), new Complex(p.R, 0));
            var cy = NoiseMetrics.AdmittanceFromChain(NoiseMetrics.ChainCorrelation(p), y);
            return AcrossPorts(new Complex(ec.Multiplicity, 0) * cy, ports, ec.ReferenceNode);
        };
    }

    /// <summary>
    /// Port currents' correlation <paramref name="cy"/> as node injections: port k's current enters at
    /// <paramref name="ports"/>[k] and leaves at <paramref name="reference"/>, so the reference carries minus their sum.
    /// Ground rows are dropped (<see cref="NoiseCurrents"/> excludes ground).
    /// </summary>
    private static NoiseCurrents AcrossPorts(Mat<Complex> cy, int[] ports, int reference)
    {
        int n = ports.Length;
        int[] nodes = [.. ports, reference];
        int[] kept = [.. Enumerable.Range(0, n + 1).Where(i => nodes[i] > 0)];
        if (kept.Length == 0) return default;
        var t = new Mat<Complex>(kept.Length, n);
        for (int r = 0; r < kept.Length; r++)
            for (int k = 0; k < n; k++)
                t[r, k] = kept[r] == n ? -1 : kept[r] == k ? 1 : 0;
        return new NoiseCurrents([.. kept.Select(i => nodes[i])], t * cy * t.ConjugateTranspose());
    }

    /// <summary>
    /// Bosma/Twiss for one recorded stamp at <paramref name="kelvin"/>. Every node is tied to ground through R
    /// (<see cref="EnvelopeTangentCheck.NodeSReference"/>); the terminated node impedances <c>Z_t</c> come from the whole
    /// recorded system, so internal branches are eliminated. The terminated network at T has open-circuit noise
    /// <c>2kT(Z_t + Z_tᴴ)</c>, of which the terminations' own <c>4kT/R</c> currents give <c>(4kT/R)·Z_t·Z_tᴴ</c>; the rest
    /// is the part's, <c>C_V = kT[2(Z_t + Z_tᴴ) − (4/R)·Z_t·Z_tᴴ]</c>, and its node currents are
    /// <c>C_j = Z_t⁺·C_V·Z_t⁺ᴴ</c>. Where the part has an admittance this is <c>2kT(Y + Yᴴ)</c>; where an ideal tie
    /// (a short, an ideal transformer) leaves <c>Z_t</c> singular, the pseudo-inverse drops only injections that drive no
    /// node voltage, which the network cannot see either.
    /// <para>A stamp that is an admittance takes <c>2kT(Y + Yᴴ)</c> directly (<see cref="NodeAdmittance"/>). It is the same
    /// answer, and exactly zero for an ideal L or C: the route through <c>Z_t</c> leaves a lossless part a round-off
    /// conductance near 1e-16/R, which across a choke of gigohms reads as more noise than the circuit has.</para>
    /// </summary>
    internal static NoiseCurrents Bosma(Dictionary<long, Complex> stamp, double kelvin)
    {
        var ids = EnvelopeTangentCheck.Ids(stamp.Keys);
        int[] rows = [.. Enumerable.Range(0, ids.Count).Where(i => ids[i] < EnvelopeTangentCheck.Recorder.B)];
        if (rows.Length == 0) return default;
        int m = rows.Length;
        if (NodeAdmittance(stamp, ids, m) is { } y)
            return new NoiseCurrents([.. rows.Select(i => (int)ids[i])],
                                     new Complex(2 * NoiseMetrics.Boltzmann * kelvin, 0) * (y + y.ConjugateTranspose()));

        var zFull = EnvelopeTangentCheck.Terminated(stamp, ids);
        var zt = new Mat<Complex>(m, m);
        for (int i = 0; i < m; i++)
            for (int j = 0; j < m; j++)
                zt[i, j] = zFull[rows[i], rows[j]];

        double r  = EnvelopeTangentCheck.NodeSReference;
        double kt = NoiseMetrics.Boltzmann * kelvin;
        var zh = zt.ConjugateTranspose();
        var cv = new Complex(2 * kt, 0) * (zt + zh) - new Complex(4 * kt / r, 0) * (zt * zh);
        var p  = PseudoInverse(zt);
        return new NoiseCurrents([.. rows.Select(i => (int)ids[i])], p * cv * p.ConjugateTranspose());
    }

    /// <summary>A recorded stamp's node admittance when it has one with no inversion: no branch unknown, or one whose own
    /// coefficient is not zero, eliminated exactly. Null otherwise (a short, an ideal transformer, several branches).
    /// <paramref name="ids"/> holds the <paramref name="m"/> nodes first, then the branches.</summary>
    private static Mat<Complex>? NodeAdmittance(Dictionary<long, Complex> stamp, List<long> ids, int m)
    {
        if (ids.Count > m + 1) return null;
        Complex Of(int r, int c) => stamp.GetValueOrDefault((ids[r] << 32) | ids[c]);
        Complex d = ids.Count > m ? Of(m, m) : Complex.One;
        if (d == Complex.Zero) return null;
        var y = new Mat<Complex>(m, m);
        for (int i = 0; i < m; i++)
            for (int j = 0; j < m; j++)
                y[i, j] = ids.Count > m ? Of(i, j) - Of(i, m) * (Of(m, j) / d) : Of(i, j);
        return y;
    }

    /// <summary>The Hermitian <paramref name="c"/> with its negative eigenvalues set to zero. They are read off the SVD of
    /// <c>C + tI</c>, positive definite at t = its Frobenius norm, where singular and eigenvalues are the same.</summary>
    private static Mat<Complex> NonNegative(Mat<Complex> c)
    {
        int n = c.RowCount;
        double t = 0;
        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++) t += c[i, j].Real * c[i, j].Real + c[i, j].Imaginary * c[i, j].Imaginary;
        if (!(t > 0)) return c;
        t = Math.Sqrt(t);
        var a = new Mat<Complex>(n, n);
        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++) a[i, j] = i == j ? c[i, j] + t : c[i, j];
        var svd = a.Svd();
        var r = new Mat<Complex>(n, n);
        for (int k = 0; k < n; k++)
        {
            double d = svd.S[k] - t;
            if (!(d > 0)) continue;
            for (int i = 0; i < n; i++)
                for (int j = 0; j < n; j++)
                    r[i, j] += d * svd.U[i, k] * Complex.Conjugate(svd.U[j, k]);
        }
        return r;
    }

    /// <summary>Moore–Penrose inverse through the SVD, singular values below <see cref="TieCut"/> of the largest dropped.</summary>
    private static Mat<Complex> PseudoInverse(Mat<Complex> a)
    {
        var svd = a.Svd();
        int n = a.RowCount;
        double cut = TieCut * svd.S[0];
        var p = new Mat<Complex>(n, n);
        for (int k = 0; k < n; k++)
        {
            double s = svd.S[k];
            if (!(s > cut)) continue;
            for (int i = 0; i < n; i++)
                for (int j = 0; j < n; j++)
                    p[i, j] += Complex.Conjugate(svd.VT[k, i]) * Complex.Conjugate(svd.U[j, k]) / s;
        }
        return p;
    }

    /// <summary>
    /// <c>Cs</c> (W/Hz) against the wave path's own factorisation <paramref name="lu"/> of the terminated network:
    /// one transposed solve per port, then every part's currents mapped onto the port waves. With <paramref name="parts"/>,
    /// each entry's own share <c>D·H·C_part·Hᴴ·Dᴴ</c> is kept there too, in <paramref name="currents"/>' order: the very
    /// terms <c>Cs</c> sums, so their sum is <c>Cs</c> bit for bit, at no extra solve.
    /// </summary>
    internal static Mat<Complex> Waves(
        SparseLU lu, int size, IReadOnlyList<(int Node0, int Node1, Complex Z0)> ports, NoiseCurrents[] currents,
        Mat<Complex>[]? parts = null)
    {
        int nPorts = ports.Count;
        var rows = new Complex[nPorts][];
        var u = new Complex[size];
        for (int k = 0; k < nPorts; k++)
        {
            Array.Clear(u);
            if (ports[k].Node0 > 0) u[ports[k].Node0 - 1] += 1;
            if (ports[k].Node1 > 0) u[ports[k].Node1 - 1] -= 1;
            rows[k] = new Complex[size];
            lu.SolveTranspose(u, rows[k]);          // Mᴴ·y = u, so row k of M⁻¹ is conj(y)
        }

        var cs = new Mat<Complex>(nPorts, nPorts);
        for (int e = 0; e < currents.Length; e++)
        {
            var c = currents[e];
            if (parts is not null) parts[e] = new Mat<Complex>(nPorts, nPorts);
            if (c.Nodes is not { Length: > 0 } nodes) continue;
            if (c.Structured is { } st)
            {
                // brief-paa-7 — a sparse correlation: each port pair's share is one quadratic form, with no N×N formed.
                var hv = new Complex[nPorts][];
                for (int k = 0; k < nPorts; k++)
                {
                    Complex d = Math.Sqrt(ports[k].Z0.Real) / ports[k].Z0;
                    hv[k] = new Complex[nodes.Length];
                    for (int a = 0; a < nodes.Length; a++) hv[k][a] = d * Complex.Conjugate(rows[k][nodes[a] - 1]);
                }
                var sparseShare = new Mat<Complex>(nPorts, nPorts);
                for (int k = 0; k < nPorts; k++)
                    for (int l = 0; l < nPorts; l++) sparseShare[k, l] = st.Form(hv[k], hv[l]);
                cs += sparseShare;
                if (parts is not null) parts[e] = sparseShare;
                continue;
            }
            var h = new Mat<Complex>(nPorts, nodes.Length);
            for (int k = 0; k < nPorts; k++)
            {
                Complex d = Math.Sqrt(ports[k].Z0.Real) / ports[k].Z0;
                for (int a = 0; a < nodes.Length; a++)
                    h[k, a] = d * Complex.Conjugate(rows[k][nodes[a] - 1]);
            }
            var share = h * c.C * h.ConjugateTranspose();
            cs += share;
            if (parts is not null) parts[e] = share;
        }
        return cs;
    }

    /// <summary>
    /// The noise cubes: <c>Cs</c> [freq, i, j] on the S cube's own axes (W/Hz), and for a two-port, each [freq], with port
    /// 1 the input and the names Qucs and ngspice use where they have one: <c>NF</c> (dB, port 1 driven from its Z0) and
    /// <c>Fn</c>, the same noise factor linear (Qucs's <c>F</c>; <c>SP1.F("probe")</c> is already the WSProbe's return
    /// difference); <c>NFmin</c> (dB) and <c>Fmin</c>; <c>Te</c> and <c>Tmin</c> (K), the equivalent input noise
    /// temperatures T0·(F − 1) and T0·(Fmin − 1); <c>Rn</c> (Ω); <c>Sopt</c>, Γopt on R = Re Z0 of port 1, and
    /// <c>Zopt</c> = R·(1 + Sopt)/(1 − Sopt) (Ω). <see cref="DataSetBuilder.ToSnp(DataSet)"/> reads the Touchstone noise
    /// block from NFmin, Sopt and Rn.
    ///
    /// <para><b>Each part's share</b>, on a <c>part</c> axis labelled by instance path in <see cref="Sources"/>' order (a
    /// coupled group's members joined by <c>+</c>), when any part is noisy: <c>NCs</c> [freq, part, i, j] (W/Hz), each
    /// part's term of <c>Cs</c>, only when <paramref name="o"/> was asked for it (<c>NoiseContrib=yes</c>: it is the
    /// cube whose size grows with parts × frequencies × ports²); and for a two-port always <c>NFc</c> [freq, part], the
    /// part's own output noise at port 2 over the source's, <c>NCs[f, p, 2, 2]/(kT0·|S21|²)</c>, so that
    /// <c>F − 1 = Σ NFc</c>, and <c>NFpct</c>, the same as a percentage of <c>F − 1</c>.</para>
    /// </summary>
    internal static void AddCubes(DataSet ds, double[] freqsHz, Mat<Complex>[] s, NoiseOutput o, Complex[] z0)
    {
        var cs = o.Cs;
        int n = z0.Length, nf = freqsHz.Length;
        var data = new Complex[nf * n * n];
        for (int fi = 0; fi < nf; fi++)
            for (int i = 0; i < n; i++)
                for (int j = 0; j < n; j++)
                    data[(fi * n + i) * n + j] = cs[fi][i, j];
        ds.Add("Cs", new DataCube([.. ds["S"].Axes], data) { Unit = "W/Hz" });

        int np = o.Labels.Length;
        Axis Part() => new("part", [.. Enumerable.Range(1, np).Select(k => (double)k)], "", o.Labels);
        if (o.Parts is { } parts && o.WriteNcs && np > 0)
        {
            var nc = new Complex[nf * np * n * n];
            for (int fi = 0; fi < nf; fi++)
                for (int p = 0; p < np; p++)
                    for (int i = 0; i < n; i++)
                        for (int j = 0; j < n; j++)
                            nc[((fi * np + p) * n + i) * n + j] = parts[fi][p][i, j];
            var axes = ds["S"].Axes;
            ds.Add("NCs", new DataCube([axes[0], Part(), axes[1], axes[2]], nc) { Unit = "W/Hz" });
        }
        if (n != 2) return;

        double r = z0[0].Real;
        double[] nfDb = new double[nf], f = new double[nf], nfMin = new double[nf], fMin = new double[nf],
                 te = new double[nf], tMin = new double[nf], rn = new double[nf];
        Complex[] sOpt = new Complex[nf], zOpt = new Complex[nf];
        for (int fi = 0; fi < nf; fi++)
        {
            var p = NoiseMetrics.FromWaves(s[fi], cs[fi], z0, r);
            f[fi]     = NoiseMetrics.NoiseFactorAtZ0(s[fi], cs[fi]);
            nfDb[fi]  = 10 * Math.Log10(f[fi]);
            te[fi]    = NoiseMetrics.T0 * (f[fi] - 1);
            fMin[fi]  = p.Fmin;
            nfMin[fi] = p.NFminDb;
            tMin[fi]  = NoiseMetrics.T0 * (p.Fmin - 1);
            rn[fi]    = p.Rn;
            sOpt[fi]  = p.GammaOpt;
            zOpt[fi]  = r * (1 + p.GammaOpt) / (1 - p.GammaOpt);
        }
        Axis Freq() => new("freq", (double[])freqsHz.Clone(), "Hz");
        const string One = RfCore.Export.ResultUnits.Dimensionless;
        ds.Add("NF",    new DataCube([Freq()], nfDb)  { Unit = "dB" });
        ds.Add("Fn",    new DataCube([Freq()], f)     { Unit = One });
        ds.Add("NFmin", new DataCube([Freq()], nfMin) { Unit = "dB" });
        ds.Add("Fmin",  new DataCube([Freq()], fMin)  { Unit = One });
        ds.Add("Te",    new DataCube([Freq()], te)    { Unit = "K" });
        ds.Add("Tmin",  new DataCube([Freq()], tMin)  { Unit = "K" });
        ds.Add("Rn",    new DataCube([Freq()], rn)    { Unit = "Ohm" });
        ds.Add("Sopt",  new DataCube([Freq()], sOpt)  { Unit = One });
        ds.Add("Zopt",  new DataCube([Freq()], zOpt)  { Unit = "Ohm" });

        if (o.Parts is not { } shares || np == 0) return;
        var nfc = new double[nf * np];
        var pct = new double[nf * np];
        for (int fi = 0; fi < nf; fi++)
        {
            // The source's available noise kT0 reaches port 2 as kT0·|S21|²: F − 1 is Cs22 over it, and so is each share.
            Complex s21 = s[fi][1, 0];
            double source = NoiseMetrics.KT0 * (s21.Real * s21.Real + s21.Imaginary * s21.Imaginary);
            for (int p = 0; p < np; p++)
            {
                double c = shares[fi][p][1, 1].Real / source;
                nfc[fi * np + p] = c;
                pct[fi * np + p] = f[fi] - 1 > PctFloor ? 100 * c / (f[fi] - 1) : double.NaN;
            }
        }
        ds.Add("NFc",   new DataCube([Freq(), Part()], nfc) { Unit = One });
        ds.Add("NFpct", new DataCube([Freq(), Part()], pct) { Unit = "%" });
    }

    /// <summary>F − 1 below which a circuit is taken as noiseless and has no percentage shares (NaN): the shares are then
    /// round-off, and a percentage of round-off is a number that means nothing.</summary>
    internal const double PctFloor = 1e-12;

    /// <summary>
    /// The size in bytes of <c>NCs</c> for <paramref name="parts"/> noisy parts, <paramref name="ports"/> ports and
    /// <paramref name="freqs"/> frequencies: one complex double per entry. What <c>explain --analysis</c> states before a
    /// <c>NoiseContrib=yes</c> run writes it.
    /// </summary>
    public static long ContributionBytes(int freqs, int parts, int ports) => 16L * freqs * parts * ports * ports;
}

/// <summary>
/// A run's noise result, filled per frequency (each index by exactly one worker): <c>Cs</c>, and each noisy part's share of
/// it when the cubes need them — <c>NCs</c> on request, <c>NFc</c>/<c>NFpct</c> for any two-port.
/// </summary>
internal sealed class NoiseOutput(int freqCount, string[] labels, bool keepParts, bool writeNcs)
{
    public Mat<Complex>[]    Cs     { get; } = new Mat<Complex>[freqCount];
    public Mat<Complex>[][]? Parts  { get; } = keepParts && labels.Length > 0 ? new Mat<Complex>[freqCount][] : null;
    public string[]          Labels { get; } = labels;
    public bool              WriteNcs { get; } = writeNcs;
}
