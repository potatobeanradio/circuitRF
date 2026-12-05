using System.Globalization;

namespace CircuitRF.Design.Layout.PCells;

/// <summary>
/// What an MMIC process offers its passives, read off a technology's stackup and layer table
/// (brief-agent-authoring-overview.md AA-1) — the ONE resolution both halves of the four parts use:
/// the electrical models' injected numbers (<c>MmicPassiveInjection</c>) and the artwork the PCells
/// draw. Two resolutions would be two answers to "which metal is the capacitor's bottom plate", and
/// the schematic and the layout would then describe different parts.
///
/// <para>Every member is nullable on its own: a process with a MIM module but no resistor film can
/// still draw a capacitor. <see cref="MmicStackResolver.Why"/> words what is missing, per part.</para>
/// </summary>
/// <param name="BaseMetal">The metal that lies on the substrate and carries the lines — the bottom
/// plate's metal and the coil's.</param>
/// <param name="BridgeMetal">The metal an air bridge, a coil's escape and a top-plate strap run on.</param>
/// <param name="BridgeVia">The via entry joining <paramref name="BaseMetal"/> to <paramref name="BridgeMetal"/>.</param>
/// <param name="BridgeHeightMeters">The clear height from the top of the base metal to the bottom of the
/// bridge metal.</param>
/// <param name="BridgeEpsR">The permittivity of that gap where nothing is drawn: a patterned film (one
/// tied to a mask by <c>PresentWithLayer</c>) and a conductor band both count as air, because neither
/// is there under an unrelated bridge.</param>
/// <param name="CapDielectric">The capacitor dielectric: a patterned film between two conductors.</param>
/// <param name="TopPlate">The conductor directly above <paramref name="CapDielectric"/>.</param>
/// <param name="CapMask">The drawing layer whose shapes put <paramref name="CapDielectric"/> in place.</param>
/// <param name="TopPlateVia">The via entry that carries the top plate up to the bridge metal.</param>
/// <param name="ResistorLayer">The drawing layer patterning the chosen resistive film: the one named, else the first in
/// stackup order.</param>
/// <param name="ResistorFilm">That film's entry.</param>
/// <param name="ResistorLevel">The conductor entry it is on. With metal, it is also the metal a <c>TFR</c>'s contacts are
/// drawn on. Without, the film is via-contacted (<see cref="ResistiveFilms.IsFilmLevel"/>).</param>
/// <param name="Substrate">The substrate under <paramref name="BaseMetal"/>, to its ground.</param>
public sealed record ResolvedMmicStack(
    StackupLayer? BaseMetal,
    StackupLayer? BridgeMetal,
    StackupLayer? BridgeVia,
    double BridgeHeightMeters,
    double BridgeEpsR,
    StackupLayer? CapDielectric,
    StackupLayer? TopPlate,
    LayerDef? CapMask,
    StackupLayer? TopPlateVia,
    LayerDef? ResistorLayer,
    StackupFilm? ResistorFilm,
    StackupLayer? ResistorLevel,
    ResolvedSubstrate? Substrate,
    string? SubstrateFailure)
{
    /// <summary>The via spanning to a film level from a metal, or null for an overlap film or a level no via reaches.</summary>
    public StackupLayer? ResistorContactVia { get; init; }

    /// <summary>The metal at that via's other end: a via-contacted <c>TFR</c>'s heads and its pins.</summary>
    public StackupLayer? ResistorContactMetal { get; init; }

    /// <summary>The substrate a <c>TFR</c> reads: under the chosen film's level.</summary>
    public ResolvedSubstrate? ResistorSubstrate { get; init; }

    /// <summary>The sentence refusing a <c>Film</c> that names no film. It is never answered by another film.</summary>
    public string? FilmRefusal { get; init; }

    /// <summary>
    /// The drawing layer that lifts <see cref="BridgeMetal"/> into an air bridge (<see cref="StackupLayer.BridgeWithLayer"/>),
    /// or null when the bridge metal stands on its own level. With one, the generators draw it under every span, keep it
    /// clear of the posts, and start it at a capacitor's top-plate edge so the plate is exactly the drawn W×L.
    /// </summary>
    public LayerDef? BridgeLift { get; init; }

    /// <summary>True when the capacitor's top plate is also the bridge metal: one via joins the two plates' metals, and the
    /// top plate leaves the capacitor on the lift rather than through a via of its own.</summary>
    public bool TopPlateIsBridge => TopPlate is not null && ReferenceEquals(TopPlate, BridgeMetal);

    /// <summary>True when the chosen film is contacted through vias, not by the metal's overlap.</summary>
    public bool ResistorIsViaContacted => ResistorLevel is { } level && ResistiveFilms.IsFilmLevel(level);

    public static LayerKey Key(StackupLayer? layer, LayerKey fallback)
        => layer is { DrawingLayers.Count: > 0 } ? layer.DrawingLayers[0] : fallback;
}

/// <summary>Which of the four parts is asking — <see cref="MmicStackResolver.Why"/> names what that
/// part needs and the process does not have.</summary>
public enum MmicPart { MimCap, Spiral, Tfr, Airbridge }

public static class MmicStackResolver
{
    private const long DbuPerMicron = LayoutUnits.DefaultDbuPerMicron;

    /// <summary>The shipped GaAs process's layer numbers, which the artwork falls back to when no
    /// technology resolves — a layout with no technology still generates geometry, and without these
    /// every piece of a capacitor would collapse onto one layer and short itself.</summary>
    public static class FallbackLayers
    {
        public static readonly LayerKey Base       = new(1, 0);
        public static readonly LayerKey Bridge     = new(2, 0);
        public static readonly LayerKey BridgeVia  = new(3, 0);
        public static readonly LayerKey Resistor   = new(4, 0);
        public static readonly LayerKey CapMask    = new(6, 0);
        public static readonly LayerKey TopPlate   = new(9, 0);
        public static readonly LayerKey TopPlateVia = new(10, 0);
    }

    /// <param name="technology">The technology, or null when none resolves.</param>
    /// <param name="film">A <c>TFR</c>'s <c>Film</c>: a drawing layer's name. Null or empty takes the first film in stackup
    /// order, which is what a part stating none has always read.</param>
    public static ResolvedMmicStack Resolve(Technology? technology, string? film = null)
    {
        if (technology is null)
            return new(null, null, null, 0, 1, null, null, null, null, null, null, null, null, "no technology resolved for this document");

        var layers = technology.Stackup.Layers;
        bool IsConductor(int i) => i >= 0 && i < layers.Count && layers[i].Kind == StackupKind.Conductor;

        // The capacitor dielectric: a PATTERNED film (PresentWithLayer names its mask) sandwiched
        // directly between two conductors. Requiring the mask is what keeps a board's whole core —
        // also a dielectric between two coppers — from being read as a capacitor film. Where there are
        // several, the one with the most capacitance per area is the MIM film.
        StackupLayer? capDielectric = null;
        int capIndex = -1;
        for (int i = 1; i + 1 < layers.Count; i++)
        {
            var l = layers[i];
            if (l.Kind != StackupKind.Dielectric || l.PresentWithLayer is not { Length: > 0 } || l.ThicknessDbu <= 0) continue;
            if (!IsConductor(i - 1) || !IsConductor(i + 1)) continue;
            if (capDielectric is null || l.Epsr / l.ThicknessDbu > capDielectric.Epsr / capDielectric.ThicknessDbu)
                (capDielectric, capIndex) = (l, i);
        }
        var topPlate = capIndex > 0 ? layers[capIndex - 1] : null;
        var bottomPlate = capIndex > 0 ? layers[capIndex + 1] : null;
        var capMask = capDielectric?.PresentWithLayer is { } maskName
            ? technology.Layers.FirstOrDefault(d => string.Equals(d.Name, maskName, StringComparison.OrdinalIgnoreCase))
            : null;

        bool Spans(StackupLayer via, string name)
            => string.Equals(via.SpanFromLayer, name, StringComparison.OrdinalIgnoreCase)
            || string.Equals(via.SpanToLayer, name, StringComparison.OrdinalIgnoreCase);
        StackupLayer? Conductor(string? name)
            => name is null ? null : layers.FirstOrDefault(l => l.Kind == StackupKind.Conductor
                                                             && string.Equals(l.Name, name, StringComparison.OrdinalIgnoreCase));

        var topPlateVia = topPlate is null ? null
            : layers.FirstOrDefault(l => l.Kind == StackupKind.Via && Spans(l, topPlate.Name));

        // The bridge via: one joining two signal conductors (neither a ground plane) that is not the
        // top plate's own. When there is a capacitor, the one landing on its bottom plate.
        var bridgeCandidates = layers
            .Where(l => l.Kind == StackupKind.Via
                        && Conductor(l.SpanFromLayer) is { IsGroundReference: false }
                        && Conductor(l.SpanToLayer) is { IsGroundReference: false }
                        && !ResistiveFilms.IsFilmLevel(Conductor(l.SpanFromLayer)!) && !ResistiveFilms.IsFilmLevel(Conductor(l.SpanToLayer)!)
                        && (topPlate is null || !Spans(l, topPlate.Name)))
            .ToList();
        // brief-pk-7: the one going UP from the bottom plate. A via reaching it from below (an ohmic or gate level under the
        // first metal) joins it to a lower conductor, which is no bridge, and taking it left the process with none.
        bool Upward(StackupLayer via, StackupLayer from)
        {
            var other = Conductor(string.Equals(via.SpanFromLayer, from.Name, StringComparison.OrdinalIgnoreCase) ? via.SpanToLayer : via.SpanFromLayer);
            return other is not null && layers.IndexOf(other) < layers.IndexOf(from);   // top to bottom: above has the smaller index
        }
        var bridgeVia = bottomPlate is not null
            ? bridgeCandidates.FirstOrDefault(v => Spans(v, bottomPlate.Name) && Upward(v, bottomPlate))
              ?? bridgeCandidates.FirstOrDefault(v => Spans(v, bottomPlate.Name)) ?? bridgeCandidates.FirstOrDefault()
            : bridgeCandidates.FirstOrDefault();

        StackupLayer? baseMetal = bottomPlate, bridgeMetal = null;
        double hb = 0, erb = 1;
        if (bridgeVia is not null)
        {
            var a = Conductor(bridgeVia.SpanFromLayer)!;
            var b = Conductor(bridgeVia.SpanToLayer)!;
            int ia = layers.IndexOf(a), ib = layers.IndexOf(b);
            // Stackup layers run top to bottom, so the LOWER conductor has the larger index.
            var (lower, upper) = ia > ib ? (a, b) : (b, a);
            baseMetal ??= lower;
            bridgeMetal = ReferenceEquals(lower, baseMetal) ? upper : null;
            if (bridgeMetal is not null)
                (hb, erb) = Gap(layers, layers.IndexOf(bridgeMetal), layers.IndexOf(baseMetal));
        }
        if (bridgeMetal is null) bridgeVia = null;

        // No separate bridge metal: a conductor the stackup says is LIFTED into a bridge (BridgeWithLayer) and joined to the base
        // metal by a via is one — the capacitor's top plate, on a process whose top-plate metal is also its bridge metal.
        LayerDef? lift = null;
        if (bridgeMetal is null)
        {
            var under = baseMetal ?? layers.LastOrDefault(l => l.Kind == StackupKind.Conductor && !l.IsGroundReference);
            foreach (var v in layers.Where(l => l.Kind == StackupKind.Via))
            {
                if (under is null || !Spans(v, under.Name)) continue;
                var other = Conductor(string.Equals(v.SpanFromLayer, under.Name, StringComparison.OrdinalIgnoreCase) ? v.SpanToLayer : v.SpanFromLayer);
                if (other is not { IsGroundReference: false, BridgeWithLayer: { Length: > 0 } } || !Upward(v, under)) continue;
                (bridgeMetal, bridgeVia, baseMetal) = (other, v, under);
                (hb, erb) = Gap(layers, layers.IndexOf(other), layers.IndexOf(under));
                break;
            }
        }
        if (bridgeMetal?.BridgeWithLayer is { Length: > 0 } liftName)
        {
            lift = technology.Layers.FirstOrDefault(d => string.Equals(d.Name, liftName, StringComparison.OrdinalIgnoreCase));
            // A lifted bridge stands in air at the height the stackup states for it.
            if (lift is not null && bridgeMetal.BridgeHeightDbu is long h && h > 0) (hb, erb) = (Metres(h), 1.0);
            else if (lift is not null) erb = 1.0;
        }
        baseMetal ??= layers.FirstOrDefault(l => l.Kind == StackupKind.Conductor);

        ResolvedSubstrate? substrate = null;
        string? substrateFailure = null;
        if (baseMetal is not null)
        {
            var (s, failure, _) = SubstrateResolver.ResolveElectrical(technology, new PCellLayerSelection(baseMetal.Name, null));
            substrate = s;
            substrateFailure = failure?.Reason;
        }
        else substrateFailure = $"technology '{technology.Name}' stackup has no conductor layer";

        bool named = !string.IsNullOrWhiteSpace(film);
        var usable = ResistiveFilms.All(technology)
            .Where(f => f.Film.SheetResistanceOhmPerSq > 0 && technology.Layers.Any(d => d.Key == f.Film.Layer));
        var (resistorLevel, resistorFilm) = named
            ? usable.FirstOrDefault(f => string.Equals(technology.Layers.First(d => d.Key == f.Film.Layer).Name, film!.Trim(), StringComparison.OrdinalIgnoreCase))
            : usable.FirstOrDefault();
        var resistor = resistorFilm is null ? null : technology.Layers.First(d => d.Key == resistorFilm.Layer);

        // A film level has one via reaching it from a metal. A film on a level with metal has none: its metal is its contact.
        StackupLayer? contactVia = null, contactMetal = null;
        if (resistorLevel is not null && ResistiveFilms.IsFilmLevel(resistorLevel))
        {
            StackupLayer? OtherEnd(StackupLayer via)
            {
                string? other = string.Equals(via.SpanToLayer, resistorLevel.Name, StringComparison.OrdinalIgnoreCase) ? via.SpanFromLayer
                              : string.Equals(via.SpanFromLayer, resistorLevel.Name, StringComparison.OrdinalIgnoreCase) ? via.SpanToLayer : null;
                return Conductor(other) is { DrawingLayers.Count: > 0, IsGroundReference: false } metal ? metal : null;
            }
            contactVia = layers.FirstOrDefault(l => l.Kind == StackupKind.Via && OtherEnd(l) is not null);
            contactMetal = contactVia is null ? null : OtherEnd(contactVia);
        }

        // Under the chosen film's level. A part stating no Film on a level with metal keeps what it has always read.
        var resistorSubstrate = substrate;
        if (resistorLevel is not null && !ReferenceEquals(resistorLevel, baseMetal) && (named || ResistiveFilms.IsFilmLevel(resistorLevel)))
            resistorSubstrate = SubstrateResolver.ResolveElectrical(technology, new PCellLayerSelection(resistorLevel.Name, null)).Substrate;

        string? filmRefusal = named && resistorFilm is null
            ? $"technology '{technology.Name}' has no resistor film '{film!.Trim()}'; {DescribeFilms(technology)}"
            : null;

        return new ResolvedMmicStack(baseMetal, bridgeMetal, bridgeVia, hb, erb, capDielectric, topPlate, capMask,
                                     topPlateVia, resistor, resistorFilm, resistorLevel, substrate, substrateFailure)
        {
            BridgeLift = lift,
            ResistorContactVia = contactVia,
            ResistorContactMetal = contactMetal,
            ResistorSubstrate = resistorSubstrate,
            FilmRefusal = filmRefusal,
        };
    }

    /// <summary>The names a <c>Film</c> may take, in stackup order.</summary>
    public static IReadOnlyList<string> FilmNames(Technology technology)
    {
        ArgumentNullException.ThrowIfNull(technology);
        return [.. ResistiveFilms.All(technology)
            .Where(f => f.Film.SheetResistanceOhmPerSq > 0)
            .Select(f => technology.Layers.FirstOrDefault(d => d.Key == f.Film.Layer)?.Name)
            .OfType<string>()];
    }

    /// <summary>The second half of a refused <c>Film</c>: the films there are.</summary>
    private static string DescribeFilms(Technology technology)
        => FilmNames(technology) is { Count: > 0 } names
            ? $"its films are {string.Join(", ", names.Select(n => $"'{n}'"))}"
            : "it states no film";

    /// <summary>The clear gap between two stackup entries (upper index < lower index) and its
    /// permittivity, where a patterned film and a conductor band count as air.</summary>
    private static (double H, double EpsR) Gap(IReadOnlyList<StackupLayer> layers, int upper, int lower)
    {
        double sumT = 0, sumTOverEr = 0;
        for (int i = upper + 1; i < lower; i++)
        {
            var l = layers[i];
            if (l.Kind == StackupKind.Via || l.ThicknessDbu <= 0) continue;
            double t = l.ThicknessDbu / (double)DbuPerMicron * 1e-6;
            double er = l.Kind == StackupKind.Dielectric && l.PresentWithLayer is null && l.Epsr >= 1 ? l.Epsr : 1.0;
            sumT += t;
            sumTOverEr += t / er;
        }
        return sumT > 0 ? (sumT, sumT / sumTOverEr) : (0, 1);
    }

    /// <summary>The names a device-recognition formula may use without the technology declaring them (see
    /// <c>DeviceRecognition.ConstantsOf</c>), for a caller that
    /// lists what a formula may use. Absent where the process does not state the number.</summary>
    public static IReadOnlyList<(string Name, string Expression, string? Unit)> DeckConstants(Technology tech, LayerKey? filmLayer = null)
    {
        var list = new List<(string, string, string?)>();
        var stack = Resolve(tech);

        // A rule's body names its own film: DeviceRecognition reads this with that film's R_s, so a two-film technology
        // compares each resistor against its own.
        double? ownRs = filmLayer is { } key ? ResistiveFilms.SheetResistanceOf(tech, key) : null;
        if ((ownRs ?? stack.ResistorFilm?.SheetResistanceOhmPerSq) is { } rs)
            list.Add(("TfrSheetResistance", rs.ToString("R", CultureInfo.InvariantCulture), "Ohm"));

        if (stack.CapDielectric is { ThicknessDbu: > 0, Epsr: > 0 } film)
        {
            double density = 8.8541878128e-12 * film.Epsr / Metres(film.ThicknessDbu);
            list.Add(("MimCapDensity", density.ToString("R", CultureInfo.InvariantCulture), null));
        }
        return list;
    }

    /// <summary>Metres from a stackup thickness.</summary>
    public static double Metres(long dbu) => dbu / (double)DbuPerMicron * 1e-6;

    /// <summary>
    /// Why <paramref name="part"/> cannot be resolved on this process, or null when it can. One
    /// sentence naming the missing piece of the technology, the convention every other
    /// technology-resolution failure here follows.
    /// </summary>
    public static string? Why(ResolvedMmicStack stack, MmicPart part, string technologyName)
    {
        if (stack.Substrate is null) return stack.SubstrateFailure ?? "no substrate resolved";
        return part switch
        {
            MmicPart.MimCap when stack.CapDielectric is null =>
                $"technology '{technologyName}' has no capacitor dielectric — a dielectric directly between two " +
                "conductors and tied to a mask by PresentWithLayer",
            MmicPart.Tfr when stack.FilmRefusal is { } refused => refused,
            MmicPart.Tfr when stack.ResistorLayer is null =>
                $"technology '{technologyName}' has no resistor film — no conductor in its stackup states one",
            MmicPart.Tfr when stack.ResistorIsViaContacted && stack.ResistorContactVia is null =>
                $"technology '{technologyName}' has no contact for resistor film '{stack.ResistorLayer.Name}' — no via joins " +
                $"'{stack.ResistorLevel!.Name}' to a metal",
            MmicPart.Tfr when stack.ResistorSubstrate is null =>
                $"technology '{technologyName}' has no substrate under resistor film '{stack.ResistorLayer.Name}'",
            MmicPart.Spiral or MmicPart.Airbridge when stack.BridgeMetal is null =>
                $"technology '{technologyName}' has no bridge metal — no via joins '{stack.BaseMetal?.Name}' to a " +
                "second, non-ground conductor above it",
            _ => null,
        };
    }
}
