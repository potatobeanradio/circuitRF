using System.Globalization;
using CircuitRF.Core.Design;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.PCells;

namespace CircuitRF.Design.Schematic;

/// <summary>
/// The stackup binding for CPWG and SLIN (brief-artsch-1 R-as1-3) — <see cref="MicrostripSubstrateInjection"/>'s
/// rule for the two new line kinds. At extraction (and for a hand-written <c>.cnl</c>, in
/// <see cref="CnlTechnologyBinding"/>) the instance's substrate is resolved from the schematic's technology and
/// injected as plain-number overrides; none of it is a declared parameter.
///
/// <list type="bullet">
/// <item><b>CPWG</b> binds exactly as MLIN does — the signal layer and the nearest reference conductor below
/// it (above when there is none below) — and takes the same five numbers, H/T/Er/Sigma/TanD. G is the
/// instance's own; a technology has no gap.</item>
/// <item><b>SLIN</b> binds the nearest reference conductors above AND below the signal layer
/// (<see cref="SubstrateResolver.ResolveStripline"/>): H1, H2, T, Er, Sigma, TanD. A layer with one plane is
/// a REFUSAL naming the missing one, never a silent MLIN.</item>
/// <item><b>CPWGCLIN</b> and <b>SCLIN</b>, the pairs side by side, bind as CPWG and SLIN do; <b>GSLIN</b> and
/// <b>GSCLIN</b>, the striplines with coplanar grounds, as SLIN.</item>
/// <item><b>CPW</b> and its pair <b>CPWCLIN</b> take every dielectric below its layer as its board (<see cref="SubstrateResolver.ResolveOpenCoplanar"/>),
/// and says so when a plane is in it.</item>
/// </list>
/// </summary>
public static class PlanarLineSubstrateInjection
{
    /// <summary>The overrides each kind is given — what a line stating all of them has stated its substrate as.</summary>
    public static IReadOnlyList<string> InjectedNames(SymbolKind kind) => kind switch
    {
        SymbolKind.Cpwg or SymbolKind.Cpw or SymbolKind.Cpwgclin or SymbolKind.Cpwclin => ["H", "T", "Er", "Sigma", "TanD"],
        _ when IsStripline(kind) => ["H1", "H2", "T", "Er", "Sigma", "TanD"],
        _ => [],
    };

    /// <summary>The layer-choice parameters each kind takes: resolution inputs, never engine parameters.</summary>
    public static IReadOnlyList<string> LayerParams(SymbolKind kind) => kind switch
    {
        SymbolKind.Cpwg or SymbolKind.Cpwgclin => ["SignalLayer", "GroundReference"],
        SymbolKind.Cpw or SymbolKind.Cpwclin => ["SignalLayer"],
        _ when IsStripline(kind) => ["SignalLayer"],
        _ => [],
    };

    public static bool IsPlanarLineKind(SymbolKind kind) =>
        kind is SymbolKind.Cpwg or SymbolKind.Cpw or SymbolKind.Cpwgclin or SymbolKind.Cpwclin || IsStripline(kind);

    /// <summary>The lines between two planes.</summary>
    public static bool IsStripline(SymbolKind kind) =>
        kind is SymbolKind.Slin or SymbolKind.Sclin or SymbolKind.Gslin or SymbolKind.Gsclin;

    /// <summary>The kinds backed by one plane the instance may name.</summary>
    public static bool TakesGroundReference(SymbolKind kind) => LayerParams(kind).Contains("GroundReference");

    /// <summary>Every component whose substrate is injected from a stackup layer pair: the microstrip family,
    /// CPWG and SLIN. Where a site means "a line on the technology's stackup" rather than "the microstrip
    /// closed forms", this is its test (the audit is in src/Design/RESOLVED.md, AS-1).</summary>
    public static bool IsStackupLineKind(SymbolKind kind)
        => MicrostripSubstrateInjection.IsMicrostripKind(kind) || IsPlanarLineKind(kind);

    /// <summary>What <see cref="Build"/> resolved.</summary>
    /// <param name="Overrides">The injected substrate; empty when nothing resolved.</param>
    /// <param name="Warnings">Said, and the line still simulates.</param>
    /// <param name="Refusal">Set when the technology resolves but cannot carry this line — a SLIN on a layer
    /// with one plane. The line must not simulate on a fallback substrate.</param>
    public sealed record Binding(IReadOnlyList<ParameterAssignment> Overrides, IReadOnlyList<string> Warnings, string? Refusal);

    /// <summary>
    /// The substrate for one CPWG or SLIN. No technology at all is not a refusal — the model's standalone
    /// fallback stands, with the reason as a warning, exactly as MLIN's does — but a technology that HAS a
    /// stackup and cannot give a SLIN two planes is.
    /// </summary>
    public static Binding Build(Technology? technology, SymbolKind kind, string? signalLayer, string? groundReference)
    {
        if (kind is SymbolKind.Cpwg or SymbolKind.Cpwgclin)
        {
            var (s, failure, warnings) = SubstrateResolver.ResolveElectrical(
                technology, new PCellLayerSelection(signalLayer, groundReference));
            if (s is null) return new Binding([], [failure?.Reason ?? "no substrate resolved"], null);

            // The resolver's own stripline sentence names the microstrip model; a coplanar line with a plane on
            // both sides is GSLIN's or GSCLIN's, and CPWG models only one.
            var said = warnings.Where(w => !w.Contains("this is a stripline", StringComparison.Ordinal)).ToList();
            if (s.IsStripline)
                said.Add($"'{s.SignalConductorName}' has a ground-designated conductor both above and below it; {ComponentTypeRegistry.EngineReference(kind)} " +
                         $"models the backing plane '{s.GroundConductorName}' only, and the other plane is not in the answer. {(kind == SymbolKind.Cpwg ? "GSLIN" : "GSCLIN")} models both.");
            return new Binding(Board(s), said, null);
        }

        if (kind is SymbolKind.Cpw or SymbolKind.Cpwclin)
        {
            var (s, failure, warnings) = SubstrateResolver.ResolveOpenCoplanar(technology, signalLayer);
            return s is null ? new Binding([], [failure?.Reason ?? "no substrate resolved"], null) : new Binding(Board(s), warnings, null);
        }

        if (IsStripline(kind))
        {
            var (sl, failure, warnings) = SubstrateResolver.ResolveStripline(technology, signalLayer);
            if (sl is null)
                return technology is null
                    ? new Binding([], [failure?.Reason ?? "no technology resolved"], null)
                    : new Binding([], warnings, failure?.Reason ?? "the technology cannot carry a stripline");
            return new Binding(
            [
                new("H1", Fmt(sl.H1Meters)), new("H2", Fmt(sl.H2Meters)), new("T", Fmt(sl.ThicknessMeters)),
                new("Er", Fmt(sl.RelativePermittivity)), new("Sigma", Fmt(sl.ConductivitySPerM)),
                new("TanD", Fmt(sl.LossTangent)),
            ], warnings, null);
        }

        return new Binding([], [], null);
    }

    private static IReadOnlyList<ParameterAssignment> Board(ResolvedSubstrate s) =>
    [
        new("H", Fmt(s.HeightMeters)), new("T", Fmt(s.ThicknessMeters)), new("Er", Fmt(s.RelativePermittivity)),
        new("Sigma", Fmt(s.ConductivitySPerM)), new("TanD", Fmt(s.LossTangent)),
    ];

    private static string Fmt(double v) => v.ToString("R", CultureInfo.InvariantCulture);
}
