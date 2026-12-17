using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using CircuitRF.Core.Devices;
using CircuitRF.Core.Devices.Microstrip;
using CircuitRF.Core.Expressions;
using CircuitRF.Design.Schematic;

namespace CircuitRF.Ui.ViewModels;

// ──────────────────────────────────────────────────────────────────────────────
//  What a planned passive's specs come out to — SHOWN, not entered (docs/design/rf-passives.md).
//
//  The part stores its specs (Z0, F) and the resistor's pin span (Gap); the widths, the quarter-wave
//  length and the ring radius are the plan's, built by the very function the model and the PCell call
//  (WilkinsonPlan.Build) on the substrate a run injects (ResolveMlinSubstrate), so the numbers here are
//  the ones simulated and drawn. A closed form plus two bisections: computed on the UI thread on every
//  refresh, as the MMIC readout is. A note replaces the numbers when a spec is an expression (known
//  only at run time) or the plan refuses it.
// ──────────────────────────────────────────────────────────────────────────────

public partial class ParameterEditorViewModel
{
    /// <summary>True for a planned passive with a readout: MWPD, the hybrids, the coupled-line parts and the other
    /// dividers.</summary>
    public bool IsDividerReadoutTarget => _target?.Symbol is SymbolKind.Mwpd or SymbolKind.Mblc or SymbolKind.Mrrc
                                          or SymbolKind.Mclc or SymbolKind.Midc or SymbolKind.Mcbl
                                          or SymbolKind.Mgpd or SymbolKind.Mbpd or SymbolKind.Mtpd or SymbolKind.Mlad
                                          or SymbolKind.Msps or SymbolKind.Mdly or SymbolKind.Mcla or SymbolKind.Mrpad or SymbolKind.Package;

    /// <summary>What the readout's numbers come from.</summary>
    public string DividerReadoutTip => _target?.Symbol == SymbolKind.Package
        ? "Estimated from the package's typical dimensions."
        : "Derived from the specs on the technology's substrate — a readout, not an input.";

    /// <summary>The derived numbers, one per line, or empty.</summary>
    public string DividerReadoutText { get; private set; } = "";

    /// <summary>Why no numbers are shown. Empty whenever there are some.</summary>
    public string DividerReadoutNote { get; private set; } = "";

    public bool HasDividerReadoutNote => DividerReadoutNote.Length > 0;

    private void RefreshDividerReadout()
    {
        string text = "", note = "";
        if (_target?.PackageType() is { } package)
            text = PackageReadout(package);
        else if (_target?.LumpedLayout() is not null)
            (text, note) = LumpedReadout(_target.Symbol);
        else if (_target?.Symbol is SymbolKind.Mblc or SymbolKind.Mrrc)
            (text, note) = HybridReadout(_target.Symbol);
        else if (_target?.Symbol is SymbolKind.Mclc or SymbolKind.Midc or SymbolKind.Mcbl or SymbolKind.Msps)
            (text, note) = CoupledLineReadout(_target.Symbol);
        else if (_target?.Symbol is SymbolKind.Mgpd or SymbolKind.Mbpd or SymbolKind.Mtpd)
            (text, note) = SplitterReadout(_target.Symbol);
        else if (_target?.Symbol is SymbolKind.Mlad)
            (text, note) = LadderReadout();
        else if (_target?.Symbol is SymbolKind.Mdly)
            (text, note) = DelayLineReadout();
        else if (_target?.Symbol is SymbolKind.Mcla)
            (text, note) = CoupledArrayReadout();
        else if (IsDividerReadoutTarget)
        {
            if (Spec("Z0") is not { } z0 || Spec("F") is not { } f || SiteGap(ref note) is not { } gap
                || Spec("K", 1.0) is not { } k || Spec("N", 1.0) is not { } n || Spec("Band", WilkinsonPlan.DefaultBand) is not { } band)
                note = "Z0, F, Gap, K, N or Band is an expression, so the divider's dimensions are known only at run time.";
            else
            {
                var (h, t, er) = ResolveMlinSubstrate();
                try
                {
                    var d = WilkinsonPlan.Build(z0, f, gap, new MicrostripSubstrate(h, t, er, 0.0, 0.0), k, n, band, Corner());
                    // Widths to the plan's own 2 nm grid, so a line drawn to meet a pin can be typed exactly: a
                    // rounded width leaves a sliver step at the joint that DRC reports.
                    if (d.K == 1.0 && d.Sections == 1)
                        text = $"W {Mm(d.W0Meters, "0.#####")} (Z0), arms {Mm(d.ArmWMeters, "0.#####")} ({Ohm(d.ArmZ0)})\n"
                             + $"L {Mm(d.QuarterWaveMeters)} (λg/4 at F, εeff {d.ArmEeff.ToString("0.###", CultureInfo.InvariantCulture)})\n"
                             + Ring(d)
                             + $"Isolation R = 2·Z0 = {Ohm(d.IsolationOhms)}, across R2-R3";
                    else
                        // A variant: every quarter-wave line (λg/4 at F) and every resistor, as the plan has them.
                        text = $"W {Mm(d.W0Meters, "0.#####")} (Z0)\n"
                             + string.Concat(d.Lines.Select(l =>
                                   $"{l.Name}: {Ohm(l.Z)}, W {Mm(l.WMeters, "0.#####")}, L {Mm(l.QuarterWaveMeters)}\n"))
                             + Ring(d)
                             + string.Join("\n", d.Resistors.Select((r, i) =>
                                   $"R{(d.Sections > 1 ? (i + 1).ToString(CultureInfo.InvariantCulture) : "")} = {Ohm(r.Ohms)}, across {r.PinA}-{r.PinB}"));
                    text += Sites(d.Plan);
                }
                catch (ParameterRefusalException ex)
                {
                    note = ex.Message;
                }
            }
        }
        DividerReadoutText = text;
        DividerReadoutNote = note;
        OnPropertyChanged(nameof(IsDividerReadoutTarget));
        OnPropertyChanged(nameof(IsFilterSynthesisTarget));
        OnPropertyChanged(nameof(HasSites));
        OnPropertyChanged(nameof(DividerReadoutTip));
        OnPropertyChanged(nameof(DividerReadoutText));
        OnPropertyChanged(nameof(DividerReadoutNote));
        OnPropertyChanged(nameof(HasDividerReadoutNote));
    }

    /// <summary>A package's size and its leads' estimates, a line for each lead size there is.</summary>
    internal static string PackageReadout(PackageType p)
    {
        static string N(double v, string f) => v.ToString(f, CultureInfo.InvariantCulture);
        string text = $"Body {N(p.BodyXMm, "0.##")} × {N(p.BodyYMm, "0.##")} × {N(p.HeightMm, "0.##")} mm"
                    + (p.FlangeMm > 0 ? $", flange {N(p.FlangeMm, "0.##")} mm" : "");
        foreach (var same in p.Leads.Select((l, i) => (Lead: l, Number: i + 1))
                                    .GroupBy(x => (N(x.Lead.Inductance * 1e9, "0.##"), N(x.Lead.Capacitance * 1e12, "0.##"))))
        {
            var names = same.Select(x => x.Lead.Name).ToList();
            string which = names.Count == p.Leads.Count ? "Each lead" : names.Count > 4 ? $"{names.Count} leads" : string.Join(", ", names);
            text += $"\n{which}: {same.Key.Item1} nH" + (same.First().Lead.Capacitance > 0 ? $", {same.Key.Item2} pF" : "") + " (estimated)";
        }
        return text + (p.Surface is null ? "\nApproximate. Check your part's drawing."
                                         : "\nTypical size. Check your part's drawing.");
    }

    /// <summary>A planned passive with sites, so the readout offers Place Site Parts.</summary>
    public bool HasSites => SchematicViewModel.HasSites(_target);

    /// <summary>Place Site Parts, the context menu's own command (<see cref="SchematicViewModel.PlaceSiteParts"/>).</summary>
    [RelayCommand]
    private void PlaceSiteParts()
    {
        if (_target is not null) _schematicVm?.PlaceSiteParts(_target.Id);
    }

    /// <summary>The site span the plan is built with, as the run and the layout resolve it: the Footprint's land span when
    /// the part states one (<see cref="MicrostripSubstrateInjection.SiteSpanMeters"/>), else Gap. A footprint that does not
    /// resolve leaves Gap and says why in <paramref name="note"/>.</summary>
    private double? SiteGap(ref string note)
    {
        if (_target is null || PassiveSites.FootprintOf(_target) is not { } footprint) return Spec("Gap");
        var model = _schematicVm?.EditModel;
        if (MicrostripSubstrateInjection.SiteSpanMeters(footprint, model?.SchematicDirectory,
                model is null ? null : SchematicTechnology.Of(model), out string? refusal) is { } span)
            return span;
        note = $"Footprint: {refusal}; Gap is used as stated.";
        return Spec("Gap");
    }

    /// <summary>The plan's sites, a line each: what goes there, the value the design wants and, where the plan sets it,
    /// the span between the pins (rf-passives.md, "Sites"). Place Site Parts fills the empty ones.</summary>
    private static string Sites(PassivePlan plan)
        => string.Concat(plan.Sites.Select(site =>
            $"\nSite {site.Name}: " + (site.Role switch
            {
                PlanSiteRole.Via => "a via to ground",
                PlanSiteRole.Jumper => "a jumper (bond wire or air bridge)",
                PlanSiteRole.Load => "the load",
                PlanSiteRole.L => "L",
                PlanSiteRole.C => "C",
                _ => "R",
            })
            + (site.Value is { } v ? " " + SiteValue(site.Role, v) : "")
            + (site.SpanMeters is { } span ? $", span {Mm(span, "0.####")}" : "")));

    /// <summary>A site's value in the unit its part states: nH, pF or Ω.</summary>
    private static string SiteValue(PlanSiteRole role, double v) => role switch
    {
        PlanSiteRole.L => (v * 1e9).ToString("0.###", CultureInfo.InvariantCulture) + " nH",
        PlanSiteRole.C => (v * 1e12).ToString("0.###", CultureInfo.InvariantCulture) + " pF",
        _ => Ohm(v),
    };

    /// <summary>A spec row's SI value when it is a plain number; <paramref name="absent"/> when the part has no such row
    /// (a divider placed before the row existed).</summary>
    private double? Spec(string name, double? absent = null)
        => _target?.Parameters.FirstOrDefault(p => p.Name == name) is not { } row ? absent
         : NumericText.TryParseDouble(row.Expression, out double raw)
            ? raw * (Units.Scale(UnitNormalizer.ToEngineUnit(row.Unit)) ?? 1.0)
            : null;

    /// <summary>A ring's <c>Corner</c>, a name; Curve when the row is absent or names none (the picker offers only the names).</summary>
    private PlanCorner Corner() => Word("Corner", PlanCorner.Curve);

    /// <summary>A word-valued row; <paramref name="fallback"/> when it is absent or names none.</summary>
    private T Word<T>(string name, T fallback) where T : struct, Enum
        => Enum.TryParse(_target?.Parameters.FirstOrDefault(p => p.Name == name)?.Expression?.Trim(), ignoreCase: true,
               out T c) && Enum.IsDefined(c) ? c : fallback;

    /// <summary>A lumped realisation's or a resistive pad's readout (<see cref="LumpedPlan"/>): what it is, its interconnect,
    /// and each site's value from the closed forms at F, at the span its pins are apart.</summary>
    private (string Text, string Note) LumpedReadout(SymbolKind kind)
    {
        string note = "";
        double? f = kind == SymbolKind.Mrpad ? 0.0 : Spec("F"), db = kind == SymbolKind.Mrpad ? Spec("Attenuation", 6.0) : 0.0;
        if (Spec("Z0") is not { } z0 || f is not { } fHz || db is not { } loss || SiteGap(ref note) is not { } gap
            || Spec("K", 1.0) is not { } k || Spec("N", 1.0) is not { } n || (kind == SymbolKind.Mcbl ? Spec("ZL") : 0.0) is not { } zl)
            return ("", "A spec is an expression, so the part's values are known only at run time.");
        var (h, t, er) = ResolveMlinSubstrate();
        var s = new MicrostripSubstrate(h, t, er, 0.0, 0.0);
        try
        {
            var form = Word("Form", ResistivePadForm.Pi);
            var d = kind switch
            {
                SymbolKind.Mrpad => LumpedPlan.ResistivePad(form, z0, loss, gap, s),
                SymbolKind.Mwpd => LumpedPlan.Wilkinson(z0, fHz, gap, s, Word("Arm", LumpedArm.Pi), k, n),
                SymbolKind.Mblc => LumpedPlan.BranchLine(z0, fHz, gap, s, n),
                SymbolKind.Mrrc => LumpedPlan.RatRace(z0, fHz, gap, s),
                _ => LumpedPlan.LatticeBalun(z0, zl, fHz, gap, s),
            };
            string what = kind != SymbolKind.Mrpad ? $"Lumped ({d.Topology.Label}), the values at F"
                : form is ResistivePadForm.Wye or ResistivePadForm.Delta ? $"{form} splitter, 6.02 dB between any two ports"
                : $"{form} attenuator, {loss.ToString("0.###", CultureInfo.InvariantCulture)} dB";
            return ($"{what}\nInterconnect W {Mm(d.WMeters, "0.#####")} (Z0), each arm {Mm(d.ArmMeters, "0.#####")} from its junction"
                  + Sites(d.Plan), note);
        }
        catch (ParameterRefusalException ex)
        {
            return ("", ex.Message);
        }
    }

    /// <summary>The ring's radius, or with corners each arm's straight runs: shortened by the corners' own length at F.</summary>
    private static string Ring(WilkinsonDesign d)
        => d.Corner == PlanCorner.Curve
            ? $"Ring radius {Mm(d.RingRadiusMeters)}\n"
            : string.Concat(d.Arms.Select(a =>
                $"{(d.Arms.Count > 1 || d.Sections > 1 ? a.Name : "Each arm")}: {Mm(a.AcrossMeters)} across, "
              + $"{Mm(a.RiseMeters)} up and down; each {(d.Corner == PlanCorner.Miter ? "mitred" : "square")} corner stands for "
              + $"{Mm(a.CornerMeters)} of it at F\n"));

    private static string Mm(double m, string format = "0.###") => (m * 1e3).ToString(format, CultureInfo.InvariantCulture) + " mm";
    private static string Ohm(double r) => r.ToString("0.#", CultureInfo.InvariantCulture) + " Ω";
}
