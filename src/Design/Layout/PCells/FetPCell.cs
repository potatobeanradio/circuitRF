namespace CircuitRF.Design.Layout.PCells;

// The multi-finger FET (brief-pk-6 R-pk6-3), drawn entirely from the technology: the layers a process device's Artwork
// names, its dimensions from that record or from the design rules, the metals and the post from MmicStackResolver (the
// resolution the MMIC passives draw with), and a substrate via where the process has one.
//
//                     S pad (+ via)
//                ┌────────┴─────────────────────┐
//     G pad ─ bus│  S ═══════════════════════   │
//              ├─┼── gate finger ─────────────  │ ┐
//              │ │  D ═══════════════════════ ──┼─┤ drain manifold ─ D pad
//              ├─┼── gate finger ─────────────  │ ┘
//                │  S ═══════════════════════   │
//                └────────┬─────────────────────┘
//                     S pad (+ via)
//
// N horizontal fingers of length W cross ONE active island between N+1 ohmic contacts, source and drain alternating from
// the bottom, which is a source. Every finger is fed from the gate bus on the LEFT only — the one-sided feed and the
// fixed finger shape a manual states in prose are what this draws by construction, not what a rule checks. Each contact
// carries base metal inside the ohmic (no base metal crosses the active island elsewhere). The drains rise through a post
// at their right ends onto the bridge metal and run right to the drain manifold; the sources rise at their left ends onto
// one bridge-metal strap that crosses the fingers and the drains as an air bridge and lands on a source pad above and
// below the island. In the Via variant each source pad carries a substrate via, the via exactly its rules' size.
//
// Pins, on base metal at an edge (the MMIC passives' rule, so an EM port may stand on each): 1 the gate pad's left edge at
// the origin, 2 the drain pad's right edge, 3 the lower source pad's bottom edge — g, d, s, as a ComposedFET numbers them.
// The reference plane the model was fitted at is the pad edges.

/// <summary>The FET layout generator.</summary>
public static class FetPCell
{
    public const string GeneratorId = "FET";

    /// <summary>The parameter naming the process device whose artwork is drawn.</summary>
    public const string DeviceParam = "Device";

    /// <summary>The generator's interface: <c>N</c> fingers of unit width <c>W</c> (metres), the source connection, and
    /// the process device whose artwork it draws (blank: the first transistor with artwork).</summary>
    public static readonly IReadOnlyDictionary<string, PCellValue> Declared = new Dictionary<string, PCellValue>(StringComparer.Ordinal)
    {
        ["N"]      = PCellValue.Int(2),
        ["W"]      = PCellValue.Real(50e-6),
        ["Source"] = PCellValue.Text(""),
        ["Device"] = PCellValue.Text(""),
    };

    public static PCellResult Generate(IReadOnlyDictionary<string, PCellValue> parameters, Technology? technology,
                                       PCellLayerSelection layerSelection)
    {
        var notes = new List<string>();
        var stack = MmicStackResolver.Resolve(technology);
        var baseLayer = ResolvedMmicStack.Key(stack.BaseMetal, MmicStackResolver.FallbackLayers.Base);
        var bridge    = ResolvedMmicStack.Key(stack.BridgeMetal, MmicStackResolver.FallbackLayers.Bridge);
        var post      = ResolvedMmicStack.Key(stack.BridgeVia, MmicStackResolver.FallbackLayers.BridgeVia);
        if (technology is null) notes.Add("no technology resolved; only the pads and manifolds are drawn");
        // brief-pk-7: the drain manifold and the source bridge run on the bridge metal; without one they fall back, and say so.
        else if (MmicStackResolver.Why(stack, MmicPart.Airbridge, technology.Name) is { } noBridge)
            notes.Add($"{noBridge}; the bridges are drawn on the shipped GaAs process's layer numbers");

        // The device: the one named, else the first transistor whose artwork is recorded.
        string deviceName = parameters.Text("Device").Trim();
        var devices = technology?.Devices ?? [];
        var device = deviceName.Length > 0
            ? devices.FirstOrDefault(d => string.Equals(d.Name, deviceName, StringComparison.OrdinalIgnoreCase))
            : devices.FirstOrDefault(d => d.Kind is "Fet" or "SwitchFet" && d.Artwork is not null);
        if (deviceName.Length > 0 && device is null && technology is not null)
            notes.Add($"the technology has no device '{deviceName}'");
        var art = device?.Artwork;
        LayerKey? Layer(string? name) => name is { Length: > 0 } && technology?.Layers.FirstOrDefault(
            l => string.Equals(l.Name, name, StringComparison.OrdinalIgnoreCase)) is { } d ? d.Key : null;
        LayerKey? gate = Layer(art?.Gate), ohmic = Layer(art?.Ohmic), active = Layer(art?.Active), marker = Layer(art?.Marker);
        bool device3 = gate is not null && ohmic is not null && active is not null;
        if (technology is not null && !device3)
            notes.Add(art is null
                ? "the technology records no transistor artwork (Devices[].Artwork: its gate, ohmic and active layers); only the pads and manifolds are drawn"
                : "the device's artwork names a layer the layer table does not have; only the pads and manifolds are drawn");

        // ── Dimensions ────────────────────────────────────────────────────────────────────────────
        long f = MmicArt.MinFeature(technology, baseLayer);
        int n = (int)Math.Clamp(parameters.Int("N", 2), 1, 1000);
        long w = Math.Max(MmicArt.Dbu(parameters.Real("W", 50e-6)), f);
        long lg = art?.GateLength is { } gl ? Um(gl) : gate is { } g0 ? Rule(technology, DrcRuleKind.MinWidth, g0) ?? f / 4 : f / 4;
        lg = Math.Max(lg, 1);
        long cw = art?.ContactWidth is { } cwu ? Um(cwu) : ohmic is { } o0 ? Rule(technology, DrcRuleKind.MinWidth, o0) ?? 3 * f : 3 * f;
        long gap = art?.ContactGap is { } cg ? Um(cg)
                 : gate is { } g1 && ohmic is { } o1 && Separation(technology, g1, o1) is { } sgo ? lg + 2 * sgo : lg + 2 * f;
        // brief-pk-7 follow-up: a process whose outer sources are the pads, each finger on its own tab (FetPadsPCell).
        if (device3 && art!.IsPads)
            return FetPadsPCell.Generate(new FetPadsPCell.Inputs(technology!, stack, art, baseLayer, bridge, post, gate!.Value, ohmic!.Value,
                active!.Value, marker, n, w, lg, gap, ResolveSource(parameters, art, SubstrateVia(technology, stack), notes),
                SubstrateVia(technology, stack), f), notes);

        // The active island's margin round the contacts, the base metal's inset inside them, the post and its enclosures.
        long margin = active is { } a0 && ohmic is { } o2 ? MmicArt.Enclosure(technology, a0, o2, f / 2) : f / 2;
        long inset  = ohmic is { } o3 ? MmicArt.Enclosure(technology, o3, baseLayer, margin) : margin;
        long ps = Rule(technology, DrcRuleKind.MinWidth, post) ?? f;
        long pe1 = MmicArt.Enclosure(technology, baseLayer, post, f / 2), pe2 = MmicArt.Enclosure(technology, bridge, post, f / 2);
        long pe = Math.Max(pe1, pe2);
        long bm = Math.Max(Rule(technology, DrcRuleKind.MinWidth, bridge) ?? f, ps + 2 * pe2);   // a bridge-metal strip's width
        // A contact's base metal must hold a post with its enclosure; a contact too narrow for it is widened, and said.
        long m1 = cw - 2 * inset;
        if (m1 < ps + 2 * pe1)
        {
            long need = ps + 2 * pe1 + 2 * inset;
            notes.Add($"the contacts are widened from {UmText(cw)} to {UmText(need)} µm to hold a post");
            cw = need;
            m1 = cw - 2 * inset;
        }
        long ext = margin;                                        // the fingers run past the island's far edge by this

        // Every finger shorter than the island would leave the channel ungated; the island's x extent is W.
        // x: the gate pad [0, padG], a spacing, the bus [xb, xb + busW], a spacing, the island [x0, x0 + W].
        long padG = Math.Max(2 * f, ps + 2 * pe);
        long busW = Math.Max(f, lg);
        long xb = padG;                                           // the bus abuts the pad
        long x0 = xb + busW + f;                                  // the island
        long x1 = x0 + w;
        long ci0 = x0 + margin, ci1 = x1 - margin;                // the contacts' x span
        if (ci1 - ci0 < 2 * (ps + 2 * pe1) + f)
            notes.Add("the unit width is too short to hold a source post and a drain post apart on one contact");

        // y: from the island's bottom edge at 0. Contact k (0 … N) at yk; the gap above it holds finger k.
        long height = 2 * margin + (n + 1) * cw + n * gap;
        long yOff = -height / 2;                                  // centred on y = 0, where the gate pin is
        long Y(long y) => y + yOff;
        long ContactY(int k) => margin + k * (cw + gap);

        var shapes = new List<LayoutShape>();
        void R(LayerKey layer, long ax, long ay, long bx, long by) => shapes.Add(MmicArt.Rect(layer, ax, ay, bx, by));

        if (device3)
        {
            R(active!.Value, x0, Y(0), x1, Y(height));
            if (marker is { } mk) R(mk, x0 - margin, Y(-margin), x1 + margin, Y(height + margin));
        }

        // Contacts: ohmic, base metal inside it, and the post at the left end (a source) or the right end (a drain).
        long sourcePostX0 = ci0 + inset + pe1, drainPostX1 = ci1 - inset - pe1;
        for (int k = 0; k <= n; k++)
        {
            long cy0 = ContactY(k), cy1 = cy0 + cw;
            if (device3) R(ohmic!.Value, ci0, Y(cy0), ci1, Y(cy1));
            R(baseLayer, ci0 + inset, Y(cy0 + inset), ci1 - inset, Y(cy1 - inset));
            long pyc = (cy0 + cy1) / 2;
            bool source = k % 2 == 0;
            if (source) R(post, sourcePostX0, Y(pyc - ps / 2), sourcePostX0 + ps, Y(pyc - ps / 2 + ps));
            else R(post, drainPostX1 - ps, Y(pyc - ps / 2), drainPostX1, Y(pyc - ps / 2 + ps));
        }

        // Fingers and the bus, on the gate layer.
        long fy0 = ContactY(0) + cw + (gap - lg) / 2;            // finger 0's lower edge
        long fyN = ContactY(n - 1) + cw + (gap - lg) / 2;         // the last finger's lower edge
        if (device3)
        {
            for (int k = 0; k < n; k++)
            {
                long fy = ContactY(k) + cw + (gap - lg) / 2;
                R(gate!.Value, xb, Y(fy), x1 + ext, Y(fy + lg));
            }
            R(gate!.Value, xb, Y(fy0), xb + busW, Y(fyN + lg));
        }
        // The gate manifold on base metal over the bus, and the gate pad (pin 1 at its left edge, y = 0).
        long gy0 = Math.Min(fy0, (height - padG) / 2), gy1 = Math.Max(fyN + lg, (height + padG) / 2);
        R(baseLayer, xb, Y(gy0), xb + busW, Y(gy1));
        R(baseLayer, 0, -padG / 2, xb + busW, padG - padG / 2);

        // Drains: bridge metal from each drain post to the manifold right of the fingers' ends, then a post down onto the
        // drain pad (pin 2 at its right edge).
        // Where the process states its currents, the strips, the manifold and the pad are as wide as what they carry asks for:
        // a contact serves two fingers, and each half of the manifold and of the source strap half the device.
        long stripW = Math.Max(bm, CurrentWidth(technology, 2.0 * w)), halfW = Math.Max(bm, CurrentWidth(technology, n * w / 2.0));
        long most = Math.Max(bm, m1);                             // a strip stays over its own contact
        if (stripW > most)
        {
            notes.Add($"a drain strip needs {UmText(stripW)} µm for its current and has {UmText(most)}: use shorter fingers");
            stripW = most;
        }
        long xm0 = x1 + ext + f, xm1 = xm0 + halfW;
        long dyLo = long.MaxValue, dyHi = long.MinValue;
        for (int k = 1; k <= n; k += 2)
        {
            long pyc = ContactY(k) + cw / 2;
            R(bridge, drainPostX1 - ps - pe2, Y(pyc - stripW / 2), xm1, Y(pyc - stripW / 2 + stripW));
            dyLo = Math.Min(dyLo, pyc - stripW / 2);
            dyHi = Math.Max(dyHi, pyc - stripW / 2 + stripW);
        }
        long padX = Math.Max(2 * f, ps + 2 * pe), padD = Math.Max(padX, CurrentWidth(technology, (double)n * w));
        long dpc = height / 2;                                    // the drain pad centred on y = 0
        dyLo = Math.Min(dyLo, dpc - padD / 2);
        dyHi = Math.Max(dyHi, dpc - padD / 2 + padD);
        R(bridge, xm0, Y(dyLo), xm1, Y(dyHi));
        long xdp0 = xm1 + f;                                      // the drain pad, clear of the manifold's own base metal
        R(bridge, xm0, Y(dpc - padD / 2), xdp0 + padX, Y(dpc - padD / 2 + padD));
        long postD = Math.Max(ps, padD - 2 * pe);                 // the post is as wide as the pad lets it be
        if (padD == padX) postD = ps;
        R(post, xdp0 + pe, Y(dpc - postD / 2), xdp0 + pe + ps, Y(dpc - postD / 2 + postD));
        R(baseLayer, xdp0, Y(dpc - padD / 2), xdp0 + padX, Y(dpc - padD / 2 + padD));
        long xEnd = xdp0 + padX;

        // Sources: one bridge-metal strap over every source post, out past the island to a source pad above and below.
        // At least the bridge metal's width (brief-pk-7: the post's own enclosure alone was narrower than a process's rule).
        // Wider for its current, it grows toward the drains and stops a spacing short of their strips.
        long sx0 = sourcePostX0 + ps / 2 - bm / 2, sRoom = drainPostX1 - ps - pe2 - f - sx0;
        long strapW = halfW <= bm ? bm : Math.Max(bm, Math.Min(halfW, sRoom)), sx1 = sx0 + strapW;
        if (strapW < halfW) notes.Add($"the source strap needs {UmText(halfW)} µm for its current and has {UmText(strapW)}: use longer or fewer fingers");
        var via = SubstrateVia(technology, stack);
        bool withVia = ResolveSource(parameters, art, via, notes);

        // The source pad: a via exactly its rules' size with the base metal's enclosure round it, else a plain pad.
        long vw = 0, vl = 0, ve = 0, spW, spH;
        if (withVia)
        {
            var vk = via!.Value;
            vw = Rule(technology, DrcRuleKind.MinWidth, vk) ?? 4 * f;
            vl = Math.Max(Rule(technology, DrcRuleKind.MinLength, vk) ?? vw, vw);
            ve = MmicArt.Enclosure(technology, baseLayer, vk, f);
            spW = vl + 2 * ve;                                    // the via's long side along x
            spH = vw + 2 * ve;
        }
        else { spW = Math.Max(3 * f, sx1 - sx0 + 2 * pe1); spH = spW; }
        long padGap = f;
        long scx = (sx0 + sx1) / 2;
        long spx0 = Math.Max(scx - spW / 2, xb + busW + f), spx1 = spx0 + spW;
        long lowTop = -padGap, lowBot = lowTop - spH;             // below the island (island y from 0)
        long upBot = height + padGap, upTop = upBot + spH;
        R(bridge, sx0, Y(lowTop - Math.Max(ps + 2 * pe, bm)), sx1, Y(upBot + Math.Max(ps + 2 * pe, bm)));
        foreach (var (pb, pt) in new[] { (lowBot, lowTop), (upBot, upTop) })
        {
            R(baseLayer, spx0, Y(pb), spx1, Y(pt));
            long pyc = pt == lowTop ? lowTop - Math.Max(ps + 2 * pe, bm) / 2 : upBot + Math.Max(ps + 2 * pe, bm) / 2;
            long postS = strapW == bm ? ps : Math.Max(ps, strapW - 2 * pe);
            R(post, scx - postS / 2, Y(pyc - ps / 2), scx - postS / 2 + postS, Y(pyc - ps / 2 + ps));
            if (withVia)
            {
                long vcx = (spx0 + spx1) / 2, vcy = (pb + pt) / 2;
                R(via!.Value, vcx - vl / 2, Y(vcy - vw / 2), vcx - vl / 2 + vl, Y(vcy - vw / 2 + vw));
            }
        }

        var pins = new[]
        {
            new PCellPin("1", 0,    0,           baseLayer, padG, 180.0),
            new PCellPin("2", xEnd, 0,           baseLayer, padD,   0.0),
            new PCellPin("3", (spx0 + spx1) / 2, Y(lowBot), baseLayer, spW, 270.0),
        };
        return new PCellResult(shapes, pins, Diagnostics: notes.Count > 0 ? notes : null);
    }

    /// <summary>Whether the sources are drawn with substrate vias: the instance's Source, else the artwork's, else whether the
    /// process has one; a word that is neither, or a via the process lacks, is drawn the other way and said.</summary>
    internal static bool ResolveSource(IReadOnlyDictionary<string, PCellValue> parameters, ProcessDeviceArtwork? art, LayerKey? via, List<string> notes)
    {
        string sourceWord = parameters.Text("Source").Trim();
        if (sourceWord.Length == 0) sourceWord = art?.Source ?? "";
        bool withVia = sourceWord.Length == 0 ? via is not null : sourceWord.Equals("Via", StringComparison.OrdinalIgnoreCase);
        if (sourceWord.Length > 0 && !ProcessDeviceArtwork.SourceKinds.Contains(sourceWord, StringComparer.OrdinalIgnoreCase))
            notes.Add($"Source '{sourceWord}' is not Via or Airbridge; drawn as {(withVia ? "Via" : "Airbridge")}");
        if (withVia && via is null)
        {
            notes.Add("the process has no substrate via, so the sources are drawn with plain pads (Airbridge)");
            withVia = false;
        }
        return withVia;
    }

    /// <summary>The bridge metal's width for the current <paramref name="gate"/> of gate width (dbu) puts in it, from the process's
    /// <c>DrainCurrent</c> (A per m of gate) and <c>Metal2CurrentLimit</c> (A per m of metal); 0 where it states neither.</summary>
    private static long CurrentWidth(Technology? technology, double gate)
    {
        double? Of(string name) => technology?.Constants.FirstOrDefault(c => c.Name == name) is { } c
            && double.TryParse(c.Expression, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double v) && v > 0 ? v : null;
        return Of("DrainCurrent") is { } drain && Of("Metal2CurrentLimit") is { } limit
            ? (long)Math.Ceiling(gate * drain / limit / MmicArt.DbuPerMicron) * MmicArt.DbuPerMicron : 0;
    }

    internal static long Um(double micrometres) => (long)Math.Round(micrometres * MmicArt.DbuPerMicron);
    /// <summary>A length in database units, written in µm for a note.</summary>
    internal static string UmText(long dbu) => (dbu / (double)MmicArt.DbuPerMicron).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The largest value of a rule of <paramref name="kind"/> on <paramref name="layer"/>, or null.</summary>
    internal static long? Rule(Technology? technology, DrcRuleKind kind, LayerKey layer)
    {
        long best = 0;
        foreach (var r in technology?.DrcRules ?? [])
            if (r.Layer == layer && r.Kind == kind) best = Math.Max(best, r.ValueDbu);
        return best > 0 ? best : null;
    }

    /// <summary>A minimum separation between <paramref name="a"/> and <paramref name="b"/>, or null.</summary>
    private static long? Separation(Technology? technology, LayerKey a, LayerKey b)
    {
        static HashSet<LayerKey> LayersOf(string? text)
            => text is { Length: > 0 } && Drc.DrcLayerExprParser.TryParse(text, out var e, out _) && e is not null
                ? [.. e.ReferencedLayers()] : [];
        long best = 0;
        foreach (var r in technology?.DrcRules ?? [])
        {
            if (r.Kind != DrcRuleKind.MinSeparation) continue;
            var ra = r.RegionA is { Length: > 0 } ? LayersOf(r.RegionA) : [r.Layer];
            var rb = LayersOf(r.RegionB);
            if ((ra.Contains(a) && rb.Contains(b)) || (ra.Contains(b) && rb.Contains(a))) best = Math.Max(best, r.ValueDbu);
        }
        return best > 0 ? best : null;
    }

    /// <summary>The drawing layer of a via from the base metal to a ground reference, or null.</summary>
    internal static LayerKey? SubstrateVia(Technology? technology, ResolvedMmicStack stack)
    {
        if (technology is null || stack.BaseMetal is not { } b) return null;
        var layers = technology.Stackup.Layers;
        bool Ground(string? name) => layers.Any(l => l.Kind == StackupKind.Conductor && l.IsGroundReference
                                                     && string.Equals(l.Name, name, StringComparison.OrdinalIgnoreCase));
        bool Is(string? name) => string.Equals(name, b.Name, StringComparison.OrdinalIgnoreCase);
        var via = layers.FirstOrDefault(l => l.Kind == StackupKind.Via && l.DrawingLayers.Count > 0
                                            && ((Is(l.SpanFromLayer) && Ground(l.SpanToLayer)) || (Is(l.SpanToLayer) && Ground(l.SpanFromLayer))));
        return via?.DrawingLayers[0];
    }
}
