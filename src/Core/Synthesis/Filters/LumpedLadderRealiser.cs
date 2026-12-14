using System.Globalization;
using CircuitRF.Core.Devices;
using CircuitRF.Core.Devices.Microstrip;
using CircuitRF.Core.Systems;
using CircuitRF.Diagnostics;

namespace CircuitRF.Core.Synthesis.Filters;

/// <summary>
/// A lumped LC ladder as an MLAD of sites alone (docs/design/filter-synthesis.md §1): each arm of
/// <see cref="LumpedLadder"/> a series or shunt site of its part's value, a second part in series another series site,
/// and a second part in parallel a <c>type=parallel</c> site on the same pins. The copper is the sites' pads; the parts
/// are ordinary ones placed on them. A lowpass starts on a shunt C and a highpass on a series C, the fewer inductors; a
/// ladder with finite zeros starts shunt, so its resonators are tanks in the line rather than traps to ground, which a
/// site cannot hold (one part from a pin to ground), and so neither can a bandstop's.
/// </summary>
public sealed class LumpedLadderRealiser : IFilterRealiser
{
    public string Name => "Lumped LC ladder (MLAD sites)";

    public bool Supports(FilterSpec spec, out string? why)
    {
        why = Try(spec).Why?.Render();
        return why is null;
    }

    public FilterRealisation Realise(FilterSpec spec, MicrostripSubstrate? substrate)
    {
        var (ladder, why) = Try(spec);
        if (why is not null) throw new ParameterRefusalException(why);

        var sections = new List<LadderSection>();
        var sites = new List<SiteValue>();
        foreach (var arm in ladder!.Arms)
            for (int i = 0; i < arm.Parts.Count; i++)
            {
                var (role, value) = (arm.Parts[i].Role, arm.Parts[i].Value);
                bool parallel = i > 0 && arm.Parallel;
                int a = LadderPlan.Grounds(sections) + 1;
                sites.Add(parallel ? sites[^1] with { Role = role.ToString(), Value = value }
                    : new SiteValue(role.ToString(), $"G{a}", arm.Shunt ? null : $"G{a + 1}", value));
                sections.Add(new LadderSite(role, value, arm.Shunt ? PlanSiteKind.Shunt : PlanSiteKind.Series,
                    Parallel: parallel));
            }

        var parameters = new Dictionary<string, string>
        {
            ["Sections"] = LadderPlan.Format(sections),
            ["Z0"] = string.Create(CultureInfo.InvariantCulture, $"{spec.Z0} Ohm"),
            ["F"] = string.Create(CultureInfo.InvariantCulture, $"{spec.CentreHz / 1e9:0.#########} GHz"),
        };
        List<string> notes =
        [
            $"{(ladder.Arms[0].Shunt ? "Shunt" : "Series")}-first, {sites.Count} parts at their ideal values; the sites' "
            + "pads are not in them and lower a 1 GHz cutoff about 5 % on a 20 mil board (docs/design/rf-passives.md §3.16).",
        ];
        if (Math.Abs(ladder.LoadOhms - spec.Z0) > 1e-6 * spec.Z0)
            notes.Add(string.Create(CultureInfo.InvariantCulture,
                $"The ladder is designed into {ladder.LoadOhms:0.###} Ω at pin 2 (g(N+1) ≠ 1); into {spec.Z0} Ω its passband ripple grows."));
        return new FilterRealisation(ComponentModelFactory.LadderTypeName, parameters, sites, notes);
    }

    /// <summary>A chip inductor's own capacitance across it, and a chip capacitor's own inductance: what sets each one's
    /// self-resonance. Typical of 0402 and 0603 parts.</summary>
    public const double PartCapacitance = 0.15e-12, PartInductance = 0.5e-9;

    /// <summary>The smallest parts that hold their values against their own pads: an inductor about twice its pads'
    /// inductance, a capacitor about three times their capacitance.</summary>
    public const double SmallestL = 1e-9, SmallestC = 0.3e-12;

    /// <summary>
    /// The first part out of a chip part's reach at the band's centre (a lowpass's or highpass's cutoff), as a refusal; null
    /// when every part is in reach. A part is in reach when it is no smaller than <see cref="SmallestL"/> or
    /// <see cref="SmallestC"/> and the band is under half its self-resonance (<see cref="PartCapacitance"/>,
    /// <see cref="PartInductance"/>), where it is still within a third of its value.
    /// </summary>
    private static Diagnostic? OutOfReach(LumpedLadder ladder, FilterSpec spec)
    {
        double w = 2.0 * Math.PI * spec.CentreHz;
        string advice = spec.Band == FilterBand.Bandpass
            ? "A wider band, or a lower one, gives values in reach; a narrow one wants a coupled-resonator filter."
            : "A lower cutoff gives values in reach.";
        static string F(double v, string format) => v.ToString(format, CultureInfo.InvariantCulture);
        foreach (var part in ladder.Arms.SelectMany(a => a.Parts))
        {
            bool l = part.Role == PlanSiteRole.L;
            string value = l ? $"{F(part.Value * 1e9, "0.###")} nH inductor" : $"{F(part.Value * 1e12, "0.###")} pF capacitor";
            double smallest = l ? SmallestL : SmallestC;
            if (part.Value < smallest)
                return Diagnostic.Create("synthesis.proto.out-of-reach", DiagnosticSeverity.Error,
                    "Lumped ladder: a {value} is under the {min} a chip part holds its value to against its own pads. {advice}",
                    ("value", value), ("min", l ? $"{F(SmallestL * 1e9, "0.#")} nH" : $"{F(SmallestC * 1e12, "0.#")} pF"),
                    ("advice", advice));
            double srf = 1.0 / (2.0 * Math.PI * Math.Sqrt(part.Value * (l ? PartCapacitance : PartInductance)));
            if (spec.CentreHz <= srf / 2.0) continue;
            return Diagnostic.Create("synthesis.proto.out-of-reach", DiagnosticSeverity.Error,
                "Lumped ladder: a chip {value} resonates by itself near {srf} GHz, so at {f} GHz it is no longer the part "
              + "its value says. {advice}",
                ("value", value), ("srf", F(srf / 1e9, "0.##")), ("f", F(spec.CentreHz / 1e9, "0.###")), ("advice", advice));
        }
        return null;
    }

    private static (LumpedLadder? Ladder, Diagnostic? Why) Try(FilterSpec spec)
    {
        if (spec.Band == FilterBand.Bandstop)
            return (null, Diagnostic.Create("synthesis.proto.bandstop", DiagnosticSeverity.Error,
                "Lumped ladder: a bandstop needs LC traps to ground, and a site holds one part from a pin to ground."));
        try
        {
            bool zeros = spec.Response is FilterResponse.Elliptic or FilterResponse.InvChebyshev;
            var ladder = LumpedLadder.For(spec, seriesFirst: spec.Band == FilterBand.Highpass && !zeros);
            return (ladder, OutOfReach(ladder, spec));
        }
        catch (ParameterRefusalException e) when (e.Diagnostic is not null)
        {
            return (null, e.Diagnostic);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException)
        {
            return (null, Diagnostic.Create("synthesis.proto.spec", DiagnosticSeverity.Error, "Lumped ladder: {why}",
                ("why", e.Message)));
        }
    }
}
