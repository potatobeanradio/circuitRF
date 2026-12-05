using CircuitRF.Core.Devices;

namespace CircuitRF.Design.Layout.PCells;

// The MMIC passives' artwork (brief-agent-authoring-overview.md AA-1): MIMCAP, SPIRAL, TFR and
// AIRBRIDGE, each keyed by its component's own token as MLIN is, drawn from the same parameters the
// model reads and on the layers MmicStackResolver resolves — the resolution the model's injected
// numbers come from, so the drawn part and the simulated part are the same part.
//
// Four rules every one of them keeps, learnt by the kit example's generators before them:
//   - Pin 1 sits at the cell origin, and a pin sits on its metal's own EDGE, never inside it.
//   - Every terminal is on the BASE metal (the one on the substrate), with clean single-level metal
//     beyond any via, so an EM port may stand on it: a port on a point carrying two conductor levels
//     is refused by name.
//   - A masked film is drawn (the capacitor's mask), because a layout without it is not manufacturable;
//     the stackup band it puts in place is not, because that would stack a second insulator.
//   - The smallest feature is the technology's own base-metal width/spacing rule, else 4 µm.

/// <summary>Shared arithmetic for the four MMIC generators.</summary>
internal static class MmicArt
{
    public const int DbuPerMicron = LayoutUnits.DefaultDbuPerMicron;

    public static long Dbu(double metres) => PCellUnits.MetresToDbu(metres, DbuPerMicron);

    /// <summary>The smallest feature: the larger of the base metal's min-width and min-spacing rules,
    /// else 4 µm (the shipped GaAs process's).</summary>
    public static long MinFeature(Technology? technology, LayerKey baseLayer)
    {
        long best = 0;
        if (technology is not null)
            foreach (var r in technology.DrcRules)
                if (r.Layer == baseLayer && r.Kind is DrcRuleKind.MinWidth or DrcRuleKind.MinSpacing)
                    best = Math.Max(best, r.ValueDbu);
        return best > 0 ? best : 4 * DbuPerMicron;
    }

    /// <summary>The technology's enclosure of <paramref name="enclosed"/> by <paramref name="enclosing"/>: its MinEnclosure rule
    /// over those two layers, else <paramref name="fallback"/>. A rule whose enclosed region is also narrowed by a
    /// <paramref name="context"/> layer (a via where it meets the capacitor's top plate) counts as well.</summary>
    public static long Enclosure(Technology? technology, LayerKey enclosing, LayerKey enclosed, long fallback, params LayerKey[] context)
    {
        if (technology is null) return fallback;
        long best = 0;
        foreach (var r in technology.DrcRules)
        {
            if (r.Kind != DrcRuleKind.MinEnclosure) continue;
            // The enclosed region may be narrowed to where it meets the enclosing one, and(via, film), so that a rule about one
            // film of a level does not read a via in its neighbour.
            if (KeptLayers(r.RegionA) is { Count: 1 } a && a.Contains(enclosing)
                && KeptLayers(r.RegionB) is { } b && b.Contains(enclosed) && b.All(k => k == enclosed || k == enclosing || context.Contains(k)))
                best = Math.Max(best, r.ValueDbu);
        }
        return best > 0 ? best : fallback;
    }

    /// <summary>
    /// The layers a region's shapes are taken FROM: every layer it reads except those it only subtracts — the second operand of
    /// <c>not</c> and of <c>not_interacting</c>. A rule on "the via, except where it meets a diode's layer" is a rule on the via,
    /// so a generator drawing no diode honours it; a positive narrowing (<c>and</c>, <c>interacting</c>) keeps its layers.
    /// </summary>
    internal static HashSet<LayerKey>? KeptLayers(string? text)
    {
        if (text is not { Length: > 0 } || !Drc.DrcLayerExprParser.TryParse(text, out var e, out _) || e is null) return null;
        var into = new HashSet<LayerKey>();
        Walk(e);
        return into;

        void Walk(Drc.DrcLayerExpr x)
        {
            switch (x)
            {
                case Drc.DrcLayerExpr.Layer l: into.Add(l.Key); break;
                case Drc.DrcLayerExpr.Not n: Walk(n.A); break;
                case Drc.DrcLayerExpr.Select { Op: Drc.DrcSelectOp.NotInteracting } sel: Walk(sel.A); break;
                case Drc.DrcLayerExpr.Select sel: Walk(sel.A); Walk(sel.B); break;
                case Drc.DrcLayerExpr.And a: Walk(a.A); Walk(a.B); break;
                case Drc.DrcLayerExpr.Or o: Walk(o.A); Walk(o.B); break;
                default: foreach (var k in x.ReferencedLayers()) into.Add(k); break;
            }
        }
    }

    /// <summary>The largest minimum separation between <paramref name="a"/> and <paramref name="b"/>, else
    /// <paramref name="fallback"/>.</summary>
    public static long Separation(Technology? technology, LayerKey a, LayerKey b, long fallback)
    {
        long best = 0;
        foreach (var r in technology?.DrcRules ?? [])
        {
            if (r.Kind != DrcRuleKind.MinSeparation) continue;
            var ra = r.RegionA is { Length: > 0 } ? KeptLayers(r.RegionA) ?? [] : [r.Layer];
            var rb = KeptLayers(r.RegionB) ?? [];
            if ((ra.Contains(a) && rb.Contains(b)) || (ra.Contains(b) && rb.Contains(a))) best = Math.Max(best, r.ValueDbu);
        }
        return best > 0 ? best : fallback;
    }

    /// <summary>A width or length rule measured on where <paramref name="a"/> and <paramref name="b"/> overlap —
    /// <c>and(a, b)</c>, a bridge metal over its lift. The largest of a minimum, the smallest of a maximum, else null.</summary>
    public static long? OnOverlap(Technology? technology, DrcRuleKind kind, LayerKey a, LayerKey b)
    {
        bool max = kind is DrcRuleKind.MaxWidth or DrcRuleKind.MaxLength;
        long? best = null;
        foreach (var r in technology?.DrcRules ?? [])
        {
            if (r.Kind != kind || KeptLayers(r.RegionA) is not { Count: 2 } k || !k.Contains(a) || !k.Contains(b)) continue;
            best = best is { } v ? (max ? Math.Min(v, r.ValueDbu) : Math.Max(v, r.ValueDbu)) : r.ValueDbu;
        }
        return best;
    }

    /// <summary>
    /// A span on a LIFTED bridge metal (<see cref="ResolvedMmicStack.BridgeLift"/>): the post at each end, the base-metal pad
    /// holding it, the bridge metal's neck round the post, and the lift. Off the lift the bridge metal lies on the base metal
    /// and the pad encloses it; on the lift it is <see cref="Width"/> wide, within the lift's own width rules; the lift stops
    /// <see cref="PostToLift"/> short of each post, which keeps it off the via and lands the bridge on its pad.
    /// </summary>
    /// <param name="Post">The post's side.</param>
    /// <param name="PadHalf">Half the base-metal pad's width round the post (its extent past the post on every side but the
    /// lift's is <c>PadHalf − Post/2</c>).</param>
    /// <param name="PadPastLift">How far the pad runs past the lift's edge, the bridge metal's enclosure by the pad.</param>
    /// <param name="Neck">The bridge metal's width round the post, off the lift.</param>
    /// <param name="PostToLift">The clear distance from a post to the lift.</param>
    /// <param name="Width">The bridge metal's width on the lift.</param>
    /// <param name="Margin">The lift's margin beyond the bridge metal on each side.</param>
    /// <param name="MinLength">The shortest span the lift may be, or 0.</param>
    internal sealed record LiftedSpan(long Post, long PadHalf, long PadPastLift, long Neck, long PostToLift, long Width,
                                      long Margin, long MinLength);

    /// <summary>The <see cref="LiftedSpan"/> for a run <paramref name="w"/> wide on base metal, the bridge as wide as it may be up
    /// to <paramref name="bridgeWidth"/>.</summary>
    internal static LiftedSpan Lifted(Technology? technology, LayerKey baseLayer, LayerKey bridge, LayerKey post, LayerKey lift,
                                      long f, long w, long bridgeWidth)
    {
        long pe1 = Enclosure(technology, baseLayer, post, f / 2);       // the pad round the post
        long pe2 = Enclosure(technology, bridge, post, f / 2);          // the bridge metal round the post
        long eB  = Enclosure(technology, baseLayer, bridge, 0);         // the pad round the bridge metal, off the lift
        long gap = Math.Max(Separation(technology, lift, post, 0), pe2);
        long side = Math.Max(pe1, Math.Max(pe2 + eB, gap + eB));        // the pad past the post, on its widest-needing side
        long psMin = Math.Max(MinWidth(technology, post) ?? f, (MinWidth(technology, bridge) ?? 0) - 2 * pe2);
        long ps = Math.Max(psMin, w - 2 * side);
        long wb = Math.Max(bridgeWidth, OnOverlap(technology, DrcRuleKind.MinWidth, bridge, lift) ?? 0);
        wb = Math.Max(Math.Min(wb, OnOverlap(technology, DrcRuleKind.MaxWidth, bridge, lift) ?? long.MaxValue), ps + 2 * pe2);
        long margin = Enclosure(technology, lift, bridge, f);
        long minLen = OnOverlap(technology, DrcRuleKind.MinLength, bridge, lift) ?? 0;
        return new LiftedSpan(ps, ps / 2 + side, eB, ps + 2 * pe2, gap, wb, margin, minLen);
    }

    /// <summary>The largest MinWidth rule on <paramref name="layer"/>, or null.</summary>
    public static long? MinWidth(Technology? technology, LayerKey layer)
    {
        long best = 0;
        foreach (var r in technology?.DrcRules ?? [])
            if (r.Layer == layer && r.RegionA is null && r.Kind == DrcRuleKind.MinWidth) best = Math.Max(best, r.ValueDbu);
        return best > 0 ? best : null;
    }

    public static RectShape Rect(LayerKey layer, long x1, long y1, long x2, long y2)
        => new() { Layer = layer, X1 = Math.Min(x1, x2), Y1 = Math.Min(y1, y2), X2 = Math.Max(x1, x2), Y2 = Math.Max(y1, y2) };

    /// <summary>One sentence when the technology cannot supply <paramref name="part"/>, so the cell
    /// says it was drawn on the fallback layers rather than looking right and being wrong.</summary>
    public static List<string> Notes(Technology? technology, ResolvedMmicStack stack, MmicPart part)
    {
        var notes = new List<string>();
        if (technology is null)
            notes.Add("no technology resolved; drawn on the shipped GaAs process's layer numbers");
        else if (MmicStackResolver.Why(stack, part, technology.Name) is { } why)
            notes.Add($"{why}; drawn on the shipped GaAs process's layer numbers where the technology has none");
        return notes;
    }
}

/// <summary>
/// MIMCAP artwork. W×L is the TOP plate (the plate that sets C); the bottom plate and the capacitor
/// mask enclose it by one minimum feature. The top plate is carried up through a MIM via onto a strap
/// on the bridge metal, which comes back down through a bridge via onto a base-metal landing pad —
/// pin 1, at the origin. Pin 2 is the bottom plate's far edge.
/// </summary>
public static class MimCapPCell
{
    public const string GeneratorId = "MIMCAP";

    public static PCellResult Generate(IReadOnlyDictionary<string, PCellValue> parameters, Technology? technology,
                                       PCellLayerSelection layerSelection)
    {
        var stack = MmicStackResolver.Resolve(technology);
        var fb = MmicStackResolver.FallbackLayers.Base;
        var baseLayer = ResolvedMmicStack.Key(stack.BaseMetal, fb);
        var top       = ResolvedMmicStack.Key(stack.TopPlate, MmicStackResolver.FallbackLayers.TopPlate);
        var strap     = ResolvedMmicStack.Key(stack.BridgeMetal, MmicStackResolver.FallbackLayers.Bridge);
        var post      = ResolvedMmicStack.Key(stack.BridgeVia, MmicStackResolver.FallbackLayers.BridgeVia);
        var mimVia    = ResolvedMmicStack.Key(stack.TopPlateVia, MmicStackResolver.FallbackLayers.TopPlateVia);
        var mask      = stack.CapMask?.Key ?? MmicStackResolver.FallbackLayers.CapMask;

        long f = MmicArt.MinFeature(technology, baseLayer);
        long w = Math.Max(MmicArt.Dbu(parameters.Real("W", 50e-6)), f);
        long l = Math.Max(MmicArt.Dbu(parameters.Real("L", 50e-6)), f);
        if (stack.TopPlateIsBridge && stack.BridgeLift is { } lift)
            return TwoMetal(technology, stack, baseLayer, top, post, lift.Key, f, w, l);
        // Every enclosure is the technology's MinEnclosure rule for that pair, else the fallback the drawing always used
        // (brief-pk-7: one minimum feature, and the posts flush with their metals, broke a process's enclosure rules).
        long e   = MmicArt.Enclosure(technology, baseLayer, top, f);                // the bottom plate round the top plate
        long eTv = MmicArt.Enclosure(technology, top, mimVia, e);                   // the top plate round the MIM via
        long eSv = MmicArt.Enclosure(technology, strap, mimVia, 0, top);            // the strap round the MIM via
        long pe1 = MmicArt.Enclosure(technology, baseLayer, post, 0);              // the landing pad round the post
        long pe2 = MmicArt.Enclosure(technology, strap, post, 0);                  // the strap round the post
        long half = w / 2;

        long topX1, topX2, xEnd, xb;
        long lead = 2 * f, postLen = f;
        long a1 = lead + postLen + pe1;                 // the landing pad's inner end
        xb = a1 + 2 * f;                                // the bottom plate, clear of the pad by 2 spacings
        topX1 = xb + e; topX2 = topX1 + l;
        xEnd = topX2 + e;

        // The MIM via: the top plate inset by its enclosure, or one minimum feature centred on a plate too small for that.
        long vx1 = topX1 + eTv, vx2 = topX2 - eTv;
        if (vx2 - vx1 < f) { long c = (topX1 + topX2) / 2; vx1 = c - f / 2; vx2 = vx1 + f; }
        long vh = Math.Max(w - 2 * eTv, f), vHalf = vh / 2;
        // The strap holds the MIM via with its enclosure, and is at least the bridge metal's minimum width.
        long sw = Math.Max(vh + 2 * eSv, MmicArt.MinWidth(technology, strap) ?? 0), sHalf = sw / 2;
        long pHalf = sHalf - Math.Max(pe1, pe2);        // the post, inside both the strap and the pad
        if (pHalf * 2 < f) { pHalf = f / 2; sHalf = Math.Max(sHalf, pHalf + Math.Max(pe1, pe2)); sw = 2 * sHalf; }
        long padHalf = pHalf + pe1;

        var shapes = new List<LayoutShape>
        {
            MmicArt.Rect(baseLayer, xb, -half - e, xEnd, w - half + e),                          // bottom plate
            MmicArt.Rect(top,       topX1, -half, topX2, w - half),                              // top plate
            MmicArt.Rect(mimVia,    vx1, -vHalf, vx2, vh - vHalf),
            MmicArt.Rect(strap,     lead - pe2, -sHalf, vx2 + eSv, sw - sHalf),
            MmicArt.Rect(post,      lead, -pHalf, lead + postLen, pHalf),
            MmicArt.Rect(baseLayer, 0, -padHalf, a1, padHalf),                                   // landing pad
        };
        // A capacitor mask that is a layer of its own encloses the top plate by its own enclosure rule, else as the bottom plate
        // does (brief-pk-8: a process that fixes the mask's margin failed its maximum at the bottom plate's); when the top plate
        // IS the mask, drawing it again over the bottom plate would make the top plate the bottom plate's size.
        long em = MmicArt.Enclosure(technology, mask, top, e);
        if (mask != top) shapes.Insert(1, MmicArt.Rect(mask, topX1 - em, -half - em, topX2 + em, w - half + em));

        var pins = new[]
        {
            new PCellPin("1", 0,    0, baseLayer, 2 * padHalf, 180.0),
            new PCellPin("2", xEnd, 0, baseLayer, w + 2 * e,   0.0),
        };
        var notes = MmicArt.Notes(technology, stack, MmicPart.MimCap);
        // The top plate's strap runs on the bridge metal: without one it falls back, and says so (brief-pk-7). The capacitor's
        // electrical model needs no bridge, so this is the artwork's note, not MmicStackResolver.Why's.
        if (technology is not null && notes.Count == 0 && MmicStackResolver.Why(stack, MmicPart.Airbridge, technology.Name) is { } noBridge)
            notes.Add($"{noBridge}; the top plate's strap is drawn on the shipped GaAs process's layer numbers");
        return new PCellResult(shapes, pins, Diagnostics: notes.Count > 0 ? notes : null);
    }

    /// <summary>
    /// The capacitor of a process whose top-plate metal is also its bridge metal: the W×L top plate on the bottom plate, and
    /// the top plate's exit on that metal over the lift, from the plate's own edge across the bottom plate's edge to a post on
    /// a base-metal landing pad (pin 1). The lift starts AT the top plate's edge, so the metal over the bottom plate and off
    /// the lift is exactly W×L and the exit adds no capacitance.
    /// </summary>
    private static PCellResult TwoMetal(Technology? technology, ResolvedMmicStack stack, LayerKey baseLayer, LayerKey top,
                                        LayerKey post, LayerKey lift, long f, long w, long l)
    {
        long e = MmicArt.Enclosure(technology, baseLayer, top, f);       // the bottom plate round the top plate
        var span = MmicArt.Lifted(technology, baseLayer, top, post, lift, f, 0, w);
        long ps = span.Post, ph = span.PadHalf, half = w / 2;
        long lead = Math.Max(2 * f, ph - ps / 2);                        // the pad's run-in before the post
        long px0 = lead, px1 = lead + ps;                                // the post
        long xL0 = px1 + span.PostToLift;                                // the lift's start
        long padX1 = xL0 + span.PadPastLift;                             // the pad's far edge
        long xb = padX1 + 2 * f;                                         // the bottom plate, clear of the pad by 2 spacings
        long topX1 = xb + e;
        if (topX1 - xL0 < span.MinLength) { topX1 = xL0 + span.MinLength; xb = topX1 - e; }
        long topX2 = topX1 + l, xEnd = topX2 + e;
        long wb = Math.Min(span.Width, w), bh = wb / 2, nh = span.Neck / 2;

        var shapes = new List<LayoutShape>
        {
            MmicArt.Rect(baseLayer, xb, -half - e, xEnd, w - half + e),                         // bottom plate
            MmicArt.Rect(top,       topX1, -half, topX2, w - half),                             // top plate
            MmicArt.Rect(lift,      xL0, -bh - span.Margin, topX1, wb - bh + span.Margin),      // the lift, ending at the plate
            MmicArt.Rect(top,       xL0, -bh, topX1, wb - bh),                                  // the exit on the lift
            MmicArt.Rect(top,       px0 - (span.Neck - ps) / 2, -nh, xL0, span.Neck - nh),      // the neck round the post
            MmicArt.Rect(post,      px0, -ps / 2, px1, ps - ps / 2),
            MmicArt.Rect(baseLayer, 0, -ph, padX1, 2 * ph - ph),                                // landing pad
        };
        var pins = new[]
        {
            new PCellPin("1", 0,    0, baseLayer, 2 * ph,    180.0),
            new PCellPin("2", xEnd, 0, baseLayer, w + 2 * e, 0.0),
        };
        var notes = MmicArt.Notes(technology, stack, MmicPart.MimCap);
        if (wb < span.Width)
            notes.Add("the top plate is narrower than the bridge metal's minimum width over its lift; its exit is the plate's width");
        return new PCellResult(shapes, pins, Diagnostics: notes.Count > 0 ? notes : null);
    }
}

/// <summary>
/// TFR artwork: the resistor film, W wide, with a contact at each end. The film decides the contact. On a level with metal it
/// is that metal lapping the film's end by half a minimum feature. On a film level it is a via inside the film, under a head of
/// the metal at the via's other end. N = 1 is a straight film whose contacts' inner edges are exactly L apart, so what lies
/// between them is the L×W the model counts.
///
/// <para>N &gt; 1 is the classic serpentine: N parallel runs of length L between bend centres, stepped in
/// +Y and joined by square-cornered links whose clear length between the runs' edges is Lc, as one polygon
/// (overlapping rectangles would leave seams a width check measures and an extraction meshes). An odd N
/// leaves pin 2 on the side opposite pin 1, and an even N on the same side, above it.</para>
/// </summary>
public static class TfrPCell
{
    public const string GeneratorId = "TFR";

    public static PCellResult Generate(IReadOnlyDictionary<string, PCellValue> parameters, Technology? technology,
                                       PCellLayerSelection layerSelection)
    {
        var stack = MmicStackResolver.Resolve(technology, parameters.Text(MmicFilm));
        bool viaContact = stack.ResistorIsViaContacted && stack.ResistorContactVia is not null;
        var metal = viaContact ? stack.ResistorContactMetal
                  : stack.ResistorIsViaContacted ? stack.BaseMetal
                  : stack.ResistorLevel ?? stack.BaseMetal;
        var baseLayer = ResolvedMmicStack.Key(metal, MmicStackResolver.FallbackLayers.Base);
        var film = stack.ResistorLayer?.Key ?? MmicStackResolver.FallbackLayers.Resistor;

        long f = MmicArt.MinFeature(technology, baseLayer);
        long w = Math.Max(MmicArt.Dbu(parameters.Real("W", 10e-6)), 1);
        long l = Math.Max(MmicArt.Dbu(parameters.Real("L", 20e-6)), 1);
        int n = Math.Max((int)Math.Round(parameters.Real("N", 1.0)), 1);
        long link = Math.Max(MmicArt.Dbu(parameters.Real("Lc", 10e-6)), 1);

        // Overlap: the contact is the metal lapping the film's end, and L runs between the contacts' edges. Via: the contact is
        // the via, and L runs between the vias' inner edges, with the film and the head enclosing it by the technology's rules.
        long ov = Math.Max(f / 2, 1), c = 2 * f, headIn = 0, wc = w + f;
        long viaLength = 0, viaWidth = 0;
        var viaLayer = viaContact ? ResolvedMmicStack.Key(stack.ResistorContactVia, MmicStackResolver.FallbackLayers.BridgeVia) : default;
        if (viaContact)
        {
            long inFilm = MmicArt.Enclosure(technology, film, viaLayer, ov);
            headIn = MmicArt.Enclosure(technology, baseLayer, viaLayer, ov);
            viaLength = MmicArt.MinFeature(technology, viaLayer);
            viaWidth = Math.Max(w - 2 * inFilm, 1);
            ov = viaLength + inFilm;
            c = viaLength + Math.Max(inFilm, headIn);
            wc = Math.Max(w + f, viaWidth + 2 * headIn);
        }
        long half = w / 2;
        long cHalf = wc / 2;
        long xEnd = 2 * c + l;

        // A serpentine's run is at least as long as it is wide: shorter, its two bends would overlap.
        if (n > 1) l = Math.Max(l, w);
        xEnd = 2 * c + l;

        var notes = MmicArt.Notes(technology, stack, MmicPart.Tfr);
        long pitch = w + link;
        long yLast = (n - 1) * pitch;
        bool sameSide = n % 2 == 0;
        long x2 = sameSide ? 0 : c + l;

        var pins = new[]
        {
            new PCellPin("1", 0, 0, baseLayer, wc, 180.0),
            sameSide ? new PCellPin("2", 0, yLast, baseLayer, wc, 180.0)
                     : new PCellPin("2", xEnd, yLast, baseLayer, wc, 0.0),
        };

        // A film the technology does not have draws nothing: another film's artwork would look right and be a different part.
        if (stack.FilmRefusal is not null) return new PCellResult([], pins, Diagnostics: notes.Count > 0 ? notes : null);

        var shapes = new List<LayoutShape>();
        if (n == 1) shapes.Add(MmicArt.Rect(film, c - ov, -half, c + l + ov, w - half));
        else
        {
            // The centreline. ThickPath carries each free end half a width past its point, so each end's
            // point is pulled in by that half, and the film still ends one overlap under its contact.
            long h = w / 2;
            var pts = new List<(long X, long Y)> { (c - ov + h, 0) };
            bool atFar = false;
            for (int i = 0; i < n - 1; i++)
            {
                long x = atFar ? c : c + l;
                pts.Add((x, i * pitch));
                pts.Add((x, (i + 1) * pitch));
                atFar = !atFar;
            }
            pts.Add(sameSide ? (c - ov + h, yLast) : (c + l + ov - h, yLast));
            shapes.Add(SpiralPCell.ThickPath(film, pts, w));
            if (link < f)
                notes.Add($"Lc = {link / (double)LayoutUnits.DefaultDbuPerMicron:G4} µm is under the metal's minimum feature, so a contact sits against the film's next run.");
        }

        shapes.Add(MmicArt.Rect(baseLayer, 0, -cHalf, c + headIn, wc - cHalf));
        if (sameSide) shapes.Add(MmicArt.Rect(baseLayer, 0, yLast - cHalf, c + headIn, yLast + wc - cHalf));
        else shapes.Add(MmicArt.Rect(baseLayer, x2 - headIn, yLast - cHalf, xEnd, yLast + wc - cHalf));

        if (viaContact)
        {
            long viaHalf = viaWidth / 2;
            shapes.Add(MmicArt.Rect(viaLayer, c - viaLength, -viaHalf, c, viaWidth - viaHalf));
            if (sameSide) shapes.Add(MmicArt.Rect(viaLayer, c - viaLength, yLast - viaHalf, c, yLast + viaWidth - viaHalf));
            else shapes.Add(MmicArt.Rect(viaLayer, c + l, yLast - viaHalf, c + l + viaLength, yLast + viaWidth - viaHalf));
            if (!sameSide && n == 1 && l < 2 * headIn + f)
                notes.Add($"L = {l / (double)LayoutUnits.DefaultDbuPerMicron:G4} µm leaves the two metal heads closer than the metal's minimum feature.");
        }

        return new PCellResult(shapes, pins, Diagnostics: notes.Count > 0 ? notes : null);
    }

    private const string MmicFilm = "Film";
}

/// <summary>
/// SPIRAL artwork: a square coil on the base metal, walked outward from its inner end — sides
/// +X, +Y, −X, −Y, each pair a pitch longer than the last — for <c>4·N</c> sides rounded to whole
/// quarter turns. The inner end escapes straight across the coil's first side's counterparts on the
/// bridge metal, between two bridge-via posts, onto a base-metal landing pad (pin 2). Pin 1 is the
/// outer end's metal edge, and the cell is translated so pin 1 sits at the origin.
///
/// <para>The escape crosses exactly <see cref="SpiralInductorModel.Crossings"/> turns, which is the
/// count the model's crossing capacitance uses: both are read from one function.</para>
/// </summary>
public static class SpiralPCell
{
    public const string GeneratorId = "SPIRAL";

    public static PCellResult Generate(IReadOnlyDictionary<string, PCellValue> parameters, Technology? technology,
                                       PCellLayerSelection layerSelection)
    {
        var stack = MmicStackResolver.Resolve(technology);
        var coil   = ResolvedMmicStack.Key(stack.BaseMetal, MmicStackResolver.FallbackLayers.Base);
        var bridge = ResolvedMmicStack.Key(stack.BridgeMetal, MmicStackResolver.FallbackLayers.Bridge);
        var post   = ResolvedMmicStack.Key(stack.BridgeVia, MmicStackResolver.FallbackLayers.BridgeVia);

        long f = MmicArt.MinFeature(technology, coil);
        double turns = parameters.Real("N", 2.5);
        long w   = Math.Max(MmicArt.Dbu(parameters.Real("W", 10e-6)), f);
        long s   = Math.Max(MmicArt.Dbu(parameters.Real("S", 10e-6)), f);
        long din = Math.Max(MmicArt.Dbu(parameters.Real("Din", 100e-6)), f);
        int sides = SpiralInductorModel.Sides(turns);
        int crossings = SpiralInductorModel.Crossings(turns);

        long p = w + s, half = w / 2;
        long a0 = din / 2 + half;                       // the innermost centreline's half-size

        // The centreline: the walk the model's inductance is summed over (SpiralWalk), in DBU. Every
        // input is a whole number of DBU, so every point is exact.
        var pts = SpiralWalk.Centreline(a0, p, sides, octagonal: false)
            .Select(q => ((long)Math.Round(q.X), (long)Math.Round(q.Y))).ToList();
        (long Dx, long Dy)[] dirs = [(1, 0), (0, 1), (-1, 0), (0, -1)];

        var shapes = new List<LayoutShape> { ThickPath(coil, pts, w) };

        // The escape: a post on the inner end, the bridge metal straight down (−Y) across every later
        // lap's bottom side, a second post clear of the lowest one by a spacing, and the landing pad.
        long ix = -a0;
        long yE = -a0 - crossings * p - w - s;          // the second post's centre
        var notes = MmicArt.Notes(technology, stack, MmicPart.Spiral);
        var (p2x, p2y, p2w) = Escape(shapes, notes, technology, stack, coil, bridge, post, f, ix, -a0, yE, w);

        // Pin 1 on the outer end's metal edge, facing along the last side.
        var last = dirs[(sides - 1) % 4];
        var (ex, ey) = pts[^1];
        long p1x = ex + last.Dx * half, p1y = ey + last.Dy * half;
        double p1deg = (sides - 1) % 4 * 90.0;

        // Translate so pin 1 is the origin.
        foreach (var shape in shapes) Translate(shape, -p1x, -p1y);
        var pins = new[]
        {
            new PCellPin("1", 0, 0, coil, w, p1deg),
            new PCellPin("2", p2x - p1x, p2y - p1y, coil, p2w, 270.0),
        };

        if (Math.Abs(4 * turns - sides) > 1e-9)
            notes.Add($"N = {turns:G6} is drawn as {sides / 4.0:G6} turns: the coil is drawn in whole quarter turns");
        return new PCellResult(shapes, pins, Diagnostics: notes.Count > 0 ? notes : null);
    }

    /// <summary>
    /// The coil's escape: a post on the inner end at (<paramref name="ix"/>, <paramref name="yTop"/>), the bridge metal straight
    /// down (−Y) across every later lap, a second post at <paramref name="yE"/> clear of the lowest lap by a spacing, and the
    /// base-metal landing pad below it. Returns pin 2: the landing pad's bottom edge and its width. On a lifted bridge metal
    /// (<see cref="ResolvedMmicStack.BridgeLift"/>) the posts sit inside pads their enclosures fit, and the lift runs from
    /// post to post under the bridge.
    /// </summary>
    internal static (long X, long Y, long W) Escape(List<LayoutShape> shapes, List<string> notes, Technology? technology,
        ResolvedMmicStack stack, LayerKey coil, LayerKey bridge, LayerKey post, long f, long ix, long yTop, long yE, long w)
    {
        long half = w / 2, lead = 2 * w;
        if (stack.BridgeLift is not { } lift)
        {
            shapes.Add(MmicArt.Rect(post,   ix - half, yTop - half, ix - half + w, yTop - half + w));
            shapes.Add(MmicArt.Rect(bridge, ix - half, yE - half,   ix - half + w, yTop - half + w));
            shapes.Add(MmicArt.Rect(post,   ix - half, yE - half,   ix - half + w, yE - half + w));
            shapes.Add(MmicArt.Rect(coil,   ix - half, yE - half - lead, ix - half + w, yE - half + w));
            return (ix, yE - half - lead, w);
        }

        var sp = MmicArt.Lifted(technology, coil, bridge, post, lift.Key, f, w, w);
        long ps = sp.Post, pq = ps / 2, pe2 = (sp.Neck - ps) / 2;
        foreach (long yc in new[] { yTop, yE })
            shapes.Add(MmicArt.Rect(post, ix - pq, yc - pq, ix - pq + ps, yc - pq + ps));
        long l1 = yTop - pq - sp.PostToLift, l0 = yE - pq + ps + sp.PostToLift;
        long nx = ix - pq - pe2, bx = ix - sp.Width / 2;
        shapes.Add(MmicArt.Rect(bridge, nx, yE - pq - pe2, nx + sp.Neck, yTop - pq + ps + pe2));               // the neck, end to end
        shapes.Add(MmicArt.Rect(bridge, bx, l0, bx + sp.Width, l1));                                            // the bridge on the lift
        shapes.Add(MmicArt.Rect(lift.Key, bx - sp.Margin, l0, bx + sp.Width + sp.Margin, l1));
        // The pads: the coil's own width where it holds the post, else widened round it.
        bool wide = sp.PadHalf > half;
        long padX = wide ? ix - sp.PadHalf : ix - half, padW = wide ? 2 * sp.PadHalf : w, ph = padW / 2;
        if (wide) shapes.Add(MmicArt.Rect(coil, padX, yTop - ph, padX + padW, yTop - ph + padW));
        shapes.Add(MmicArt.Rect(coil, padX, yE - ph - lead, padX + padW, yE - ph + padW));
        if (OverLength(technology, bridge, lift.Key, l1 - l0) is { } over) notes.Add(over);
        return (ix, yE - ph - lead, padW);
    }

    /// <summary>A note when a lifted bridge is longer than the process allows over its lift, else null.</summary>
    internal static string? OverLength(Technology? technology, LayerKey bridge, LayerKey lift, long length)
        => MmicArt.OnOverlap(technology, DrcRuleKind.MaxLength, bridge, lift) is { } max && length > max
            ? $"the escape's bridge is {length / (double)MmicArt.DbuPerMicron:0.##} µm long over its lift, longer than the " +
              $"process's {max / (double)MmicArt.DbuPerMicron:0.##} µm: fewer turns, a narrower W or S, or a smaller Din"
            : null;

    /// <summary>
    /// A rectilinear centreline of width <paramref name="w"/> as ONE polygon — the coil is one
    /// conductor, and overlapping rectangles would leave seams a width check measures and an extraction
    /// meshes. Each corner's offset is the sum of the two segments' half-width normals (the miter of a
    /// right angle); each free end is carried half a width past its point, so the inner end's post and
    /// the outer end's pin both sit inside metal / on its edge.
    /// </summary>
    internal static PolygonShape ThickPath(LayerKey layer, IReadOnlyList<(long X, long Y)> pts, long w)
    {
        long h = w / 2, h2 = w - h;
        int n = pts.Count;
        (long Dx, long Dy) Dir(int i)
        {
            long dx = Math.Sign(pts[i + 1].X - pts[i].X), dy = Math.Sign(pts[i + 1].Y - pts[i].Y);
            return (dx, dy);
        }
        var left = new List<long>();
        var right = new List<(long, long)>();
        for (int i = 0; i < n; i++)
        {
            var din = i > 0 ? Dir(i - 1) : Dir(0);
            var dout = i < n - 1 ? Dir(i) : Dir(n - 2);
            // Left normal of (dx, dy) is (−dy, dx).
            long lx = -din.Dy * h + -dout.Dy * h, ly = din.Dx * h + dout.Dx * h;
            long rx = din.Dy * h2 + dout.Dy * h2, ry = -din.Dx * h2 + -dout.Dx * h2;
            long px = pts[i].X, py = pts[i].Y;
            if (i == 0 || i == n - 1)
            {
                // A free end: one normal only, carried half a width past the point.
                var d = i == 0 ? dout : din;
                long sign = i == 0 ? -1 : 1;
                px += sign * d.Dx * h; py += sign * d.Dy * h;
                lx = -d.Dy * h; ly = d.Dx * h;
                rx = d.Dy * h2; ry = -d.Dx * h2;
            }
            left.Add(px + lx); left.Add(py + ly);
            right.Add((px + rx, py + ry));
        }
        for (int i = right.Count - 1; i >= 0; i--) { left.Add(right[i].Item1); left.Add(right[i].Item2); }
        return new PolygonShape { Layer = layer, Xy = [.. left] };
    }

    internal static void Translate(LayoutShape shape, long dx, long dy)
    {
        switch (shape)
        {
            case RectShape r: r.X1 += dx; r.X2 += dx; r.Y1 += dy; r.Y2 += dy; break;
            case PolygonShape poly:
                for (int i = 0; i + 1 < poly.Xy.Length; i += 2) { poly.Xy[i] += dx; poly.Xy[i + 1] += dy; }
                break;
        }
    }
}

/// <summary>
/// OSPIRAL artwork: <see cref="SpiralPCell"/>'s coil with its corners cut — the same stack, the same
/// escape, the same pins, and only the walk different (<see cref="SpiralWalk.Centreline"/>, which keeps
/// the spacing S exact on the diagonals as well as the flats — the walk the PDK example kit's octagonal
/// spiral makes). N is drawn in whole eighth turns.
///
/// <para><b>The inner end is the MIDDLE of the innermost flat, not its corner.</b> The escape leaves it
/// straight outward across every later lap's matching flat. From the corner, the escape lands within
/// a width of where the next lap's diagonal side meets its flat, and an outer lap ending on that
/// diagonal clips it; from the middle, it crosses each flat squarely, far from both ends. So N counts
/// from the middle of the innermost flat.</para>
/// </summary>
public static class OctSpiralPCell
{
    public const string GeneratorId = "OSPIRAL";

    public static PCellResult Generate(IReadOnlyDictionary<string, PCellValue> parameters, Technology? technology,
                                       PCellLayerSelection layerSelection)
    {
        var stack = MmicStackResolver.Resolve(technology);
        var coil   = ResolvedMmicStack.Key(stack.BaseMetal, MmicStackResolver.FallbackLayers.Base);
        var bridge = ResolvedMmicStack.Key(stack.BridgeMetal, MmicStackResolver.FallbackLayers.Bridge);
        var post   = ResolvedMmicStack.Key(stack.BridgeVia, MmicStackResolver.FallbackLayers.BridgeVia);

        long f = MmicArt.MinFeature(technology, coil);
        double turns = parameters.Real("N", 2.5);
        long w   = Math.Max(MmicArt.Dbu(parameters.Real("W", 10e-6)), f);
        long s   = Math.Max(MmicArt.Dbu(parameters.Real("S", 10e-6)), f);
        long din = Math.Max(MmicArt.Dbu(parameters.Real("Din", 100e-6)), f);
        int sides = SpiralInductorModel.OctagonalSides(turns);
        int crossings = SpiralInductorModel.OctagonalCrossings(turns);

        long p = w + s, half = w / 2;
        double a = din / 2 + half;                      // the innermost side's centreline from the centre

        // The walk the model's inductance is summed over (SpiralWalk), in DBU; its first point is the
        // middle of the innermost flat, rounded onto the grid for the escape that leaves it.
        var pts = SpiralWalk.Centreline(a, p, sides, octagonal: true);
        long ix = (long)Math.Round(pts[0].X);
        long a0 = (long)Math.Round(a);
        pts[0] = (ix, -a0);

        var shapes = new List<LayoutShape> { MiteredPath(coil, pts, w) };

        // The escape, exactly SpiralPCell's: a post on the inner end, the bridge metal straight down (−Y)
        // across every later lap's bottom flat, a second post clear of the lowest one by a spacing, and
        // the landing pad.
        long yE = -a0 - crossings * p - w - s;
        var notes = MmicArt.Notes(technology, stack, MmicPart.Spiral);
        var (p2x, p2y, p2w) = SpiralPCell.Escape(shapes, notes, technology, stack, coil, bridge, post, f, ix, -a0, yE, w);

        // Pin 1 on the outer end's metal edge, facing along the last side — axial or diagonal.
        var (qx, qy) = pts[^1];
        var (px, py) = pts[^2];
        double len = Math.Sqrt((qx - px) * (qx - px) + (qy - py) * (qy - py));
        double ux = (qx - px) / len, uy = (qy - py) / len;
        long p1x = (long)Math.Round(qx + ux * w / 2.0), p1y = (long)Math.Round(qy + uy * w / 2.0);
        double p1deg = (Math.Atan2(uy, ux) * 180 / Math.PI + 360) % 360;
        p1deg = Math.Round(p1deg / 45) * 45 % 360;

        foreach (var shape in shapes) SpiralPCell.Translate(shape, -p1x, -p1y);
        var pins = new[]
        {
            new PCellPin("1", 0, 0, coil, w, p1deg),
            new PCellPin("2", p2x - p1x, p2y - p1y, coil, p2w, 270.0),
        };

        if (Math.Abs(8 * turns - sides) > 1e-9)
            notes.Add($"N = {turns:G6} is drawn as {sides / 8.0:G6} turns: the coil is drawn in whole eighth turns");
        return new PCellResult(shapes, pins, Diagnostics: notes.Count > 0 ? notes : null);
    }

    /// <summary>
    /// A centreline of any directions, <paramref name="w"/> wide, as ONE polygon (the coil is one
    /// conductor; see <see cref="SpiralPCell.ThickPath"/>). Each corner's offset is the miter of its two
    /// segments' half-width normals, <c>(n₁ + n₂)/(1 + n₁·n₂)</c> — at 45° that reaches 1.08 half-widths,
    /// so the two pieces meet on the miter with nothing left over. Each free end is carried half a width
    /// past its point and cut square.
    /// </summary>
    internal static PolygonShape MiteredPath(LayerKey layer, IReadOnlyList<(double X, double Y)> pts, long w)
    {
        double h = w / 2.0;
        int n = pts.Count;
        (double X, double Y) Dir(int i)
        {
            double dx = pts[i + 1].X - pts[i].X, dy = pts[i + 1].Y - pts[i].Y, l = Math.Sqrt(dx * dx + dy * dy);
            return (dx / l, dy / l);
        }
        var left = new List<long>();
        var right = new List<(long, long)>();
        for (int i = 0; i < n; i++)
        {
            var din = i > 0 ? Dir(i - 1) : Dir(0);
            var dout = i < n - 1 ? Dir(i) : Dir(n - 2);
            double px = pts[i].X, py = pts[i].Y, ox, oy;
            if (i == 0 || i == n - 1)
            {
                var d = i == 0 ? dout : din;
                double sign = i == 0 ? -1 : 1;
                px += sign * d.X * h; py += sign * d.Y * h;
                ox = -d.Y * h; oy = d.X * h;            // the left normal, half a width
            }
            else
            {
                double n1x = -din.Y, n1y = din.X, n2x = -dout.Y, n2y = dout.X;
                double k = h / (1 + n1x * n2x + n1y * n2y);
                ox = (n1x + n2x) * k; oy = (n1y + n2y) * k;
            }
            left.Add((long)Math.Round(px + ox)); left.Add((long)Math.Round(py + oy));
            right.Add(((long)Math.Round(px - ox), (long)Math.Round(py - oy)));
        }
        for (int i = right.Count - 1; i >= 0; i--) { left.Add(right[i].Item1); left.Add(right[i].Item2); }
        return new PolygonShape { Layer = layer, Xy = [.. left] };
    }
}

/// <summary>
/// AIRBRIDGE artwork: a base-metal landing at each end, a bridge-via post on each, and the bridge
/// metal spanning between them, the clear span between the posts being L. Under the middle of the span
/// the crossed line is drawn as a base-metal segment Wu wide and two bridge widths long — the length the
/// model's crossed segment is — with pin 3 on its lower end and pin 4 on its upper end; the rest of
/// that line is the user's. Pins 1 and 2 are the landings' outer edges.
/// </summary>
public static class AirbridgePCell
{
    public const string GeneratorId = "AIRBRIDGE";

    public static PCellResult Generate(IReadOnlyDictionary<string, PCellValue> parameters, Technology? technology,
                                       PCellLayerSelection layerSelection)
    {
        var stack = MmicStackResolver.Resolve(technology);
        var baseLayer = ResolvedMmicStack.Key(stack.BaseMetal, MmicStackResolver.FallbackLayers.Base);
        var bridge    = ResolvedMmicStack.Key(stack.BridgeMetal, MmicStackResolver.FallbackLayers.Bridge);
        var post      = ResolvedMmicStack.Key(stack.BridgeVia, MmicStackResolver.FallbackLayers.BridgeVia);

        long f  = MmicArt.MinFeature(technology, baseLayer);
        long span = Math.Max(MmicArt.Dbu(parameters.Real("L", 30e-6)), f);
        long w  = Math.Max(MmicArt.Dbu(parameters.Real("W", 10e-6)), f);
        long wu = Math.Max(MmicArt.Dbu(parameters.Real("Wu", 10e-6)), f);
        if (stack.BridgeLift is { } lift)
            return Lifted(technology, stack, baseLayer, bridge, post, lift.Key, f, span, w, wu);
        long lead = 2 * f, pl = Math.Max(f, w / 2);
        long half = w / 2;
        long xA = lead + pl, xB = xA + span;            // the posts' inner edges
        long xEnd = xB + pl + lead;
        long cx = (xA + xB) / 2, uHalf = wu / 2;
        long ext = w;                                   // the crossed segment: ±W about the bridge's centreline

        var shapes = new List<LayoutShape>
        {
            MmicArt.Rect(baseLayer, 0,       -half, xA,      w - half),
            MmicArt.Rect(post,      lead,    -half, xA,      w - half),
            MmicArt.Rect(bridge,    lead,    -half, xB + pl, w - half),
            MmicArt.Rect(post,      xB,      -half, xB + pl, w - half),
            MmicArt.Rect(baseLayer, xB,      -half, xEnd,    w - half),
            MmicArt.Rect(baseLayer, cx - uHalf, -ext, cx - uHalf + wu, ext),     // the line crossed
        };
        var pins = new[]
        {
            new PCellPin("1", 0,    0,    baseLayer, w,  180.0),
            new PCellPin("2", xEnd, 0,    baseLayer, w,    0.0),
            new PCellPin("3", cx,   -ext, baseLayer, wu, 270.0),
            new PCellPin("4", cx,    ext, baseLayer, wu,  90.0),
        };
        var notes = MmicArt.Notes(technology, stack, MmicPart.Airbridge);
        if (span < wu + 2 * f)
            notes.Add("the span is too short to clear the crossed line by a minimum spacing on each side");
        return new PCellResult(shapes, pins, Diagnostics: notes.Count > 0 ? notes : null);
    }

    /// <summary>
    /// The air bridge on a LIFTED bridge metal: each post in a base-metal pad its enclosures fit, the bridge metal's neck
    /// round the posts, and the lift between them, short of each post by its clearance. The clear span between the posts is
    /// still L; the bridge over the lift is W wide within the process's width rules.
    /// </summary>
    private static PCellResult Lifted(Technology? technology, ResolvedMmicStack stack, LayerKey baseLayer, LayerKey bridge,
                                      LayerKey post, LayerKey lift, long f, long span, long w, long wu)
    {
        var sp = MmicArt.Lifted(technology, baseLayer, bridge, post, lift, f, 0, w);
        long ps = sp.Post, ph = sp.PadHalf, pq = ps / 2, pe2 = (sp.Neck - ps) / 2;
        long lead = Math.Max(2 * f, ph - pq);
        long xA = lead + ps, xB = xA + span;                         // the posts' inner edges
        long xEnd = xB + ps + lead;
        long l0 = xA + sp.PostToLift, l1 = xB - sp.PostToLift;       // the lift
        long bh = sp.Width / 2, nh = sp.Neck / 2;
        long cx = (xA + xB) / 2, uHalf = wu / 2;
        long ext = Math.Max(w, bh + sp.Margin);                      // the crossed segment reaches past the lift

        var shapes = new List<LayoutShape>
        {
            MmicArt.Rect(baseLayer, 0,              -ph, l0 + sp.PadPastLift, 2 * ph - ph),
            MmicArt.Rect(post,      lead,           -pq, xA,               ps - pq),
            MmicArt.Rect(bridge,    lead - pe2,     -nh, xB + ps + pe2,    sp.Neck - nh),
            MmicArt.Rect(bridge,    l0,             -bh, l1,               sp.Width - bh),
            MmicArt.Rect(lift,      l0, -bh - sp.Margin, l1,               sp.Width - bh + sp.Margin),
            MmicArt.Rect(post,      xB,             -pq, xB + ps,          ps - pq),
            MmicArt.Rect(baseLayer, l1 - sp.PadPastLift, -ph, xEnd,        2 * ph - ph),
            MmicArt.Rect(baseLayer, cx - uHalf, -ext, cx - uHalf + wu, ext),     // the line crossed
        };
        var pins = new[]
        {
            new PCellPin("1", 0,    0,    baseLayer, 2 * ph, 180.0),
            new PCellPin("2", xEnd, 0,    baseLayer, 2 * ph,   0.0),
            new PCellPin("3", cx,   -ext, baseLayer, wu,     270.0),
            new PCellPin("4", cx,    ext, baseLayer, wu,      90.0),
        };
        var notes = MmicArt.Notes(technology, stack, MmicPart.Airbridge);
        if (l1 - l0 - 2 * sp.PadPastLift < wu + 2 * f)
            notes.Add("the span is too short to clear the crossed line by a minimum spacing on each side");
        if (l1 - l0 < sp.MinLength || MmicArt.OnOverlap(technology, DrcRuleKind.MaxLength, bridge, lift) is { } max && l1 - l0 > max)
            notes.Add($"the bridge is {(l1 - l0) / (double)MmicArt.DbuPerMicron:0.##} µm long over its lift, outside the process's length rules");
        return new PCellResult(shapes, pins, Diagnostics: notes.Count > 0 ? notes : null);
    }
}
