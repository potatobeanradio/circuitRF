using CircuitRF.Core.Synthesis.Filters;
using CircuitRF.Core.Systems;

namespace CircuitRF.Design.Filters;

/// <summary>
/// Each realiser's examples: specifications a designer would ask of that topology, which it builds within a board's 6 mil
/// rules and, polished, to every check — the first on the shipped 20 mil RO4350B board, a later one where 1.6 mm FR-4
/// (the board with no technology) needs another. The Filter Designer loads the first one the board builds when a realiser
/// is picked while the specification is still its own.
/// </summary>
public static class FilterExamples
{
    private static FilterSpec Bandpass(int order, double f1Ghz, double f2Ghz)
        => new(FilterResponse.Chebyshev, FilterBand.Bandpass, order, f1Ghz * 1e9, f2Ghz * 1e9, 0.1);

    private static FilterSpec Lowpass(FilterResponse response, int order, double fcGhz, double rippleDb)
        => new(response, FilterBand.Lowpass, order, fcGhz * 1e9, fcGhz * 1e9, rippleDb);

    // Each measured on both shipped boards (RO4350B 20 mil and 1.6 mm FR-4, 6 mil rules) when chosen. The insertion loss is
    // the board's: a 3 % hairpin loses 5 dB on the laminate and twice that on FR-4.
    private static readonly Dictionary<string, FilterSpec[]> ByName = new(StringComparer.Ordinal)
    {
        // 2.4 GHz ISM. On the laminate the coupled feed's gap reaches the 6 mil rule only for a band of 2.5 %.
        ["Hairpin bandpass, coupled feed (MCRC)"] = [Bandpass(3, 2.35, 2.45), Bandpass(3, 2.37, 2.43)],
        // 8 % at 2.4 GHz; FR-4's wide 50 Ω line cannot tap a hairpin that loosely, and says so.
        ["Hairpin bandpass, tapped feed (MCRC)"] = [Bandpass(3, 2.3, 2.5)],
        // The 2.4 GHz ISM band; on FR-4 the tap would land on a corner, and it says so.
        ["Open-loop bandpass, inline (MCRC)"] = [Bandpass(3, 2.35, 2.45)],
        // The 5.8 GHz ISM band: half-wave lines a 6 mil gap couples at 3.4 %.
        ["Edge-coupled bandpass (MCRC)"] = [Bandpass(3, 5.7, 5.9)],
        ["Zig-zag bandpass (MCRC)"] = [Bandpass(3, 5.7, 5.9)],
        // 8 % at 2.4 GHz: about 1 dB of loss on either board.
        ["Combline bandpass (MCLA)"] = [Bandpass(3, 2.3, 2.5)],
        // A third of an octave: quarter-wave stubs. On FR-4 they come out wider than long, and it says so.
        ["Shorted-stub bandpass (MLAD)"] = [Bandpass(3, 2.0, 2.8)],
        // VHF, where chip parts hold their values against their pads and vias.
        ["Lumped LC ladder (MLAD sites)"] = [Bandpass(3, 0.1, 0.15)],
        // Lowpass and bandstop filters are judged by the plot: the checks read a bandpass coupling matrix.
        ["Stepped-impedance lowpass (MLAD)"] = [Lowpass(FilterResponse.Chebyshev, 5, 2.0, 0.1)],
        // The laminate's 6 mil rule cannot draw a 0.5 dB Chebyshev's high-impedance line; a Butterworth stays in reach.
        ["Open-stub lowpass, Richards-Kuroda (MLAD)"] =
            [Lowpass(FilterResponse.Chebyshev, 3, 2.0, 0.5), Lowpass(FilterResponse.Butterworth, 3, 2.0, 0.1)],
        ["Quarter-wave stub bandstop (MLAD)"] =
            [new(FilterResponse.Chebyshev, FilterBand.Bandstop, 3, 1.7e9, 3.1e9, 0.1)],
    };

    /// <summary>The examples of the realiser named <paramref name="realiser"/>, best first (empty when it has none): the
    /// Designer loads the first it builds on the board in use.</summary>
    public static IReadOnlyList<FilterSpec> For(string realiser) => ByName.GetValueOrDefault(realiser) ?? [];
}
