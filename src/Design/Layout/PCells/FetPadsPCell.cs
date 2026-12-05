namespace CircuitRF.Design.Layout.PCells;

// The FET generator's second topology (ProcessDeviceArtwork.Topology = "Pads"): the one a process draws when its outer sources
// are themselves the pads and every finger has a pad of its own.
//
//                         ┌──────────── source pad (+ substrate via) ─────────────┐
//       tab ▣━━━━━━━━━━━━━│━━━━━━━━━━━━━━━━ finger ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━│━━━━━▪ anchor
//   bus ┃                 │ drain ══════════════════════════════════════════════════│═══════════┃ drain manifold
//       tab ▣━━━━━━━━━━━━━│━━━━━━━━━━━━━━━━ finger ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━│━━━━━▪     ┃
//                         └──────────── source pad (+ substrate via) ─────────────┘
//
// Contacts 0 … N from the bottom, sources at the even ones. Each finger runs in the gap between two contacts, from its own tab
// on the left — under the base metal, which joins every tab into the gate bus — across the active island to a small anchor past
// its right edge. Each drain leaves on the base metal to the right, under no finger, to the drain manifold.
//
// The Via variant gives every source a substrate via, its pad the nested enclosures the rules ask of it. The Airbridge variant
// gives the outer sources the same pads without the via and the inner sources a strip, and joins them with bridge-metal air
// bridges across the drains: the gate cover (Artwork.GateCover, the lift the bridge metal crosses on) lies over every
// source-gate-drain-gate-source cell, so a bridge is on its lift over the drains and on the base metal over each source.
//
// Every dimension is a rule's or follows from one: the via and its enclosures, the drain's height from the gate-to-gate and
// tab-to-tab spacings, the tabs' separation from the island, the cover's overlap into the sources from the bridge metal's
// enclosure by the base metal. A process too tight for one of them says so on the cell.
//
// Pins, on base metal at an edge, as the Bus topology's: 1 the gate bus's left edge at y = 0, 2 the drain manifold's right edge,
// 3 the lower source pad's bottom edge.

/// <summary>The FET generator's <c>Pads</c> topology (see <see cref="ProcessDeviceArtwork.Topology"/>).</summary>
internal static class FetPadsPCell
{
    /// <summary>What <see cref="FetPCell"/> resolved before handing over: the layers, the finger count and width, the gate
    /// length, the source-to-drain gap, and whether the sources take substrate vias.</summary>
    internal sealed record Inputs(Technology Tech, ResolvedMmicStack Stack, ProcessDeviceArtwork Art, LayerKey Base, LayerKey Bridge,
                                  LayerKey Post, LayerKey Gate, LayerKey Ohmic, LayerKey Active, LayerKey? Marker, int N, long W,
                                  long Lg, long Gap, bool WithVia, LayerKey? Via, long F);

    public static PCellResult Generate(Inputs p, List<string> notes)
    {
        var t = p.Tech;
        LayerKey? Named(string? name) => name is { Length: > 0 } && t.Layers.FirstOrDefault(
            l => string.Equals(l.Name, name, StringComparison.OrdinalIgnoreCase)) is { } d ? d.Key : null;
        var tab = Named(p.Art.GateTab) ?? p.Gate;
        bool ownTab = tab != p.Gate;
        var cover = Named(p.Art.GateCover);
        var via = p.WithVia ? p.Via : null;

        int n = p.N;
        if (n % 2 != 0)
        {
            notes.Add($"this layout puts a source on both sides, so it takes an even finger count; drawn with {n + 1}");
            n++;
        }
        long w = p.W, lg = p.Lg, gap = p.Gap, f = p.F;

        // ── The rules ────────────────────────────────────────────────────────────────────────────
        long margin = MmicArt.Enclosure(t, p.Active, p.Ohmic, f / 2);                       // island round each contact
        long inset  = MmicArt.Enclosure(t, p.Ohmic, p.Base, margin);                        // base metal inside a contact
        long m1W    = Plain(t, DrcRuleKind.MinWidth, p.Base) ?? f;
        long m1S    = Plain(t, DrcRuleKind.MinSpacing, p.Base) ?? f;
        long ohW    = Plain(t, DrcRuleKind.MinWidth, p.Ohmic) ?? f;
        long v2W    = Plain(t, DrcRuleKind.MinWidth, p.Post) ?? f;
        long eM1V2  = MmicArt.Enclosure(t, p.Base, p.Post, f / 2);
        long eM2V2  = MmicArt.Enclosure(t, p.Bridge, p.Post, f / 4);
        // Where a source's bridge metal lies on its base metal there is always a VIA2 between them, so a rule that only
        // reads the two metals where no via is (a capacitor's plate) does not apply here.
        long eM1M2  = EnclosureWithPost(t, p.Base, p.Bridge, p.Post, f / 4);
        // The drain's metal keeps the base-metal-to-ohmic separation from the sources on either side of it.
        long dIn    = Math.Max(inset, MmicArt.Separation(t, p.Base, p.Ohmic, 0) - gap);
        // A tab is the base metal's minimum width less its enclosure of the tab; the anchor at the far end is thinner than it.
        long tabEnc = MmicArt.Enclosure(t, p.Base, tab, f / 8);
        long ts     = Math.Max(m1W - 2 * tabEnc, 2 * lg);
        long anchor = ownTab ? Math.Max(ts / 4, lg) : 0;
        long tabSep = MmicArt.Separation(t, tab, p.Active, f);
        long gSp    = Math.Max(FetPCell.Rule(t, DrcRuleKind.MinSpacing, p.Gate) ?? 0, FetPCell.Rule(t, DrcRuleKind.MinSpacing, tab) ?? 0);
        long cvW    = cover is { } c0 ? Plain(t, DrcRuleKind.MinWidth, c0) ?? 0 : 0;
        long cvS    = cover is { } c1 ? Plain(t, DrcRuleKind.MinSpacing, c1) ?? 0 : 0;
        long cvV2   = cover is { } c2 ? MmicArt.Separation(t, c2, p.Post, 0) : 0;
        long cvM    = 2 * tabEnc;                                                            // the cover past the tabs and anchors

        // The drain: an ohmic contact holding its metal, tall enough to keep the two fingers' tabs apart.
        long hd = Math.Max(Math.Max(ohW, m1W + 2 * dIn), gSp + ts - gap);

        // How far the cover runs into a source: over a tab's overhang of its gap, and, where bridges cross, until the bridge
        // metal off it lies on the base metal by that metal's enclosure.
        long o = cover is null ? 0 : Math.Max((ts - gap + 1) / 2, 0);
        if (!p.WithVia && cover is not null) o = Math.Max(o, inset + eM1M2);

        // ── The source pad: a via's enclosures nested round it, or (Airbridge) the same pad with no via ────────────────────
        long vl = 0, vw = 0;
        long v2x, v2y, m2x, m2y, m1x, m1y, ohx, ohy;
        if (p.Via is { } vk)
        {
            vw = Plain(t, DrcRuleKind.MinWidth, vk) ?? 4 * f;
            vl = Math.Max(Plain(t, DrcRuleKind.MinLength, vk) ?? vw, vw);
            long eV2 = MmicArt.Enclosure(t, p.Post, vk, 0), eM2 = MmicArt.Enclosure(t, p.Bridge, vk, 0);
            long eM1 = MmicArt.Enclosure(t, p.Base, vk, f), eO = MmicArt.Enclosure(t, p.Ohmic, vk, f);
            (v2x, v2y) = (vl + 2 * eV2, vw + 2 * eV2);
            (m2x, m2y) = (Math.Max(vl + 2 * eM2, v2x + 2 * eM2V2), Math.Max(vw + 2 * eM2, v2y + 2 * eM2V2));
            (m1x, m1y) = (Max(vl + 2 * eM1, v2x + 2 * eM1V2, m2x + 2 * eM1M2), Max(vw + 2 * eM1, v2y + 2 * eM1V2, m2y + 2 * eM1M2));
            (ohx, ohy) = (Math.Max(vl + 2 * eO, m1x + 2 * inset), Math.Max(vw + 2 * eO, m1y + 2 * inset));
        }
        else
        {
            v2x = v2y = v2W;
            (m2x, m2y) = (v2x + 2 * eM2V2, v2y + 2 * eM2V2);
            (m1x, m1y) = (Math.Max(v2x + 2 * eM1V2, m2x + 2 * eM1M2), Math.Max(v2y + 2 * eM1V2, m2y + 2 * eM1M2));
            (ohx, ohy) = (Math.Max(ohW, m1x + 2 * inset), Math.Max(ohW, m1y + 2 * inset));
        }
        // Without its via (the Airbridge variant) a pad keeps the via pad's height, as the process draws it, but needs no more
        // length than the channel's.
        if (!p.WithVia && p.Via is not null)
        {
            long nx2 = v2W + 2 * eM2V2;
            long nx1 = Math.Max(v2W + 2 * eM1V2, nx2 + 2 * eM1M2);
            (v2x, m2x, m1x, ohx) = (v2W, nx2, nx1, Math.Max(ohW, nx1 + 2 * inset));
        }
        // The cover keeps off the pad's VIA2 by its separation and off its bridge metal: the pad's ohmic grows round its
        // metals until it does (so does the base metal's margin inside it, which only a minimum bounds).
        if (cover is not null) ohy = Max(ohy, v2y + 2 * (o + cvV2), m2y + 2 * o);
        long cellH = 2 * gap + hd;                                                            // one drain and its two gaps
        // Neighbouring vias keep their spacing across a drain.
        if (via is { } vs && Plain(t, DrcRuleKind.MinSpacing, vs) is long viaSp)
            ohy = Math.Max(ohy, viaSp + vw - cellH);
        // Grow every pad layer with the ohmic, so each enclosure stays at least its rule.
        // W is the finger's length over the island (as the Bus topology draws it, and as recognition measures it); the
        // contacts sit inside the island by its margin.
        long chan = w - 2 * margin;
        long padW = Math.Max(chan, ohx), grow = padW - ohx;
        (v2x, m2x, m1x, ohx) = (v2x + grow, m2x + grow, m1x + grow, padW);
        if (padW > chan && p.WithVia)
            notes.Add($"the unit width {FetPCell.UmText(w)} µm is narrower than the via's source pad ({FetPCell.UmText(padW + 2 * margin)} µm " +
                      "with its island), so the pads overhang the channel and the fingers run along them");

        // The inner source of the Airbridge variant: a strip holding a VIA2 for the bridges, its cover clearances kept.
        // Its VIA2 sits inside the base metal by that metal's enclosure, inside the bridge metal, and clear of the cover; the
        // bridge metal round it stays off the cover and inside the base metal.
        long eSx = Math.Max(inset + eM1V2, inset + eM1M2 + eM2V2);
        long eSy = Max(eSx, o + eM2V2, o + cvV2);
        long hs = Math.Max(Math.Max(ohW, v2W + 2 * eSy), cvS + 2 * o);

        // ── y: contacts from the bottom, centred on y = 0 ────────────────────────────────────────
        var c = new (long Y0, long Y1, bool Source, bool Pad)[n + 1];
        long y = 0;
        for (int k = 0; k <= n; k++)
        {
            bool source = k % 2 == 0, pad = source && (k == 0 || k == n || p.WithVia);
            long h = !source ? hd : pad ? ohy : hs;
            c[k] = (y, y + h, source, pad);
            y += h + gap;
        }
        long yOff = -(c[n].Y1 / 2);
        for (int k = 0; k <= n; k++) c[k] = (c[k].Y0 + yOff, c[k].Y1 + yOff, c[k].Source, c[k].Pad);
        long Finger(int i) => c[i].Y1 + gap / 2;                                              // finger i between contacts i, i+1

        // ── x: the channel, the pads centred on it ───────────────────────────────────────────────
        long cx0 = margin, cx1 = w - margin, pcx = w / 2;
        long px0 = pcx - padW / 2, px1 = px0 + padW;
        long mesaL = Math.Min(cx0, px0) - margin, mesaR = Math.Max(cx1, px1) + margin;
        long tabX1 = mesaL - tabSep, tabX0 = tabX1 - ts;
        long ancX0 = mesaR + tabSep, ancX1 = ancX0 + anchor;
        long fingerX1 = ownTab ? ancX0 + anchor / 2 : mesaR + tabSep;
        long busX1 = tabX0 - tabEnc, busX0 = busX1 - m1W;
        long dmX0 = Math.Max(Math.Max(ancX1, fingerX1) + m1S, mesaR + MmicArt.Separation(t, p.Base, p.Active, f)), dmX1 = dmX0 + m1W;

        var shapes = new List<LayoutShape>();
        void R(LayerKey layer, long ax, long ay, long bx, long by) => shapes.Add(MmicArt.Rect(layer, ax, ay, bx, by));
        void Box(LayerKey layer, long cx, long cy, long sx, long sy) => R(layer, cx - sx / 2, cy - sy / 2, cx - sx / 2 + sx, cy - sy / 2 + sy);

        // The island: the channel block, and each pad with its margin.
        R(p.Active, cx0 - margin, c[0].Y0 - margin, cx1 + margin, c[n].Y1 + margin);
        if (padW > chan)
            foreach (var k in new[] { 0, n })
                R(p.Active, px0 - margin, c[k].Y0 - margin, px1 + margin, c[k].Y1 + margin);
        if (p.WithVia && padW > chan)
            for (int k = 2; k < n; k += 2) R(p.Active, px0 - margin, c[k].Y0 - margin, px1 + margin, c[k].Y1 + margin);
        if (p.Marker is { } mk) R(mk, mesaL - margin, c[0].Y0 - 2 * margin, mesaR + margin, c[n].Y1 + 2 * margin);

        // Contacts.
        for (int k = 0; k <= n; k++)
        {
            var (y0, y1, source, pad) = c[k];
            long cy = (y0 + y1) / 2;
            if (pad)
            {
                Box(p.Ohmic, pcx, cy, ohx, ohy);
                Box(p.Base, pcx, cy, m1x, m1y);
                Box(p.Post, pcx, cy, v2x, v2y);
                Box(p.Bridge, pcx, cy, m2x, m2y);
                if (via is { } v) Box(v, pcx, cy, vl, vw);
            }
            else if (source)
            {
                R(p.Ohmic, cx0, y0, cx1, y1);
                R(p.Base, cx0 + inset, y0 + inset, cx1 - inset, y1 - inset);
                R(p.Post, cx0 + eSx, y0 + eSy, cx1 - eSx, y1 - eSy);
                R(p.Bridge, cx0 + eSx - eM2V2, y0 + eSy - eM2V2, cx1 - eSx + eM2V2, y1 - eSy + eM2V2);
            }
            else
            {
                R(p.Ohmic, cx0, y0, cx1, y1);
                R(p.Base, cx0 + inset, y0 + dIn, dmX1, y1 - dIn);                          // out to the manifold
            }
        }

        // Fingers, each with its own tab (under the base metal) and its anchor; the gate bus joins the tabs' metal.
        long busY0 = long.MaxValue, busY1 = long.MinValue;
        for (int i = 0; i < n; i++)
        {
            long fy = Finger(i);
            R(p.Gate, (tabX0 + tabX1) / 2, fy - lg / 2, fingerX1, fy - lg / 2 + lg);
            Box(tab, (tabX0 + tabX1) / 2, fy, ts, ts);
            if (ownTab) Box(tab, (ancX0 + ancX1) / 2, fy, anchor, anchor);
            R(p.Base, tabX0 - tabEnc, fy - ts / 2 - tabEnc, tabX1 + tabEnc, fy - ts / 2 + ts + tabEnc);
            busY0 = Math.Min(busY0, fy - ts / 2 - tabEnc);
            busY1 = Math.Max(busY1, fy - ts / 2 + ts + tabEnc);
        }
        R(p.Base, busX0, Math.Min(busY0, -m1W / 2), busX1, Math.Max(busY1, m1W - m1W / 2));

        // The drain manifold.
        long dY0 = long.MaxValue, dY1 = long.MinValue;
        for (int k = 1; k < n; k += 2) { dY0 = Math.Min(dY0, c[k].Y0 + dIn); dY1 = Math.Max(dY1, c[k].Y1 - dIn); }
        R(p.Base, dmX0, Math.Min(dY0, -m1W / 2), dmX1, Math.Max(dY1, m1W - m1W / 2));

        // The cover over each source-gate-drain-gate-source cell, tabs and anchors included.
        if (cover is { } cv)
        {
            long cxa = Math.Min(tabX0, busX1) - cvM, cxb = Math.Max(ancX1, fingerX1) + cvM;
            for (int k = 1; k < n; k += 2)
            {
                long cy0 = c[k - 1].Y1 - o, cy1 = c[k + 1].Y0 + o;
                R(cv, cxa, cy0, cxb, cy1);
                if (cy1 - cy0 < cvW) notes.Add($"the gate cover is {FetPCell.UmText(cy1 - cy0)} µm wide, under the rule's {FetPCell.UmText(cvW)} µm");
            }
        }
        else if (!p.WithVia)
            notes.Add("the artwork names no GateCover, so the air bridges are drawn with nothing under them to lift them");

        // Airbridge: bridge-metal strips from the lower pad to the upper one, on the base metal of every source between.
        if (!p.WithVia)
        {
            long ux0 = cx0 + inset + eM1M2, ux1 = cx1 - inset - eM1M2, usable = ux1 - ux0;
            long bS = Plain(t, DrcRuleKind.MinSpacing, p.Bridge) ?? f;
            long bMin = cover is { } l0 ? MmicArt.OnOverlap(t, DrcRuleKind.MinWidth, p.Bridge, l0) ?? m1W : m1W;
            long bMax = cover is { } l1 ? MmicArt.OnOverlap(t, DrcRuleKind.MaxWidth, p.Bridge, l1) ?? usable : usable;
            int nb = (int)Math.Max(1, (usable + bS + bMax - 1) / (bMax + bS));
            long bw = (usable - (nb - 1) * bS) / nb;
            while (bw < bMin && nb > 1) { nb--; bw = Math.Min(bMax, (usable - (nb - 1) * bS) / nb); }
            if (bw < bMin) notes.Add($"the unit width leaves {FetPCell.UmText(bw)} µm for the source bridge, under the rule's {FetPCell.UmText(bMin)} µm");
            long by0 = (c[0].Y0 + c[0].Y1) / 2, by1 = (c[n].Y0 + c[n].Y1) / 2;
            long pitch = nb > 1 ? (usable - bw) / (nb - 1) : 0;
            for (int b = 0; b < nb; b++)
            {
                long bx = nb == 1 ? (ux0 + ux1 - bw) / 2 : ux0 + b * pitch;
                R(p.Bridge, bx, by0, bx + bw, by1);
            }
            if (cover is { } l2)
            {
                long span = cellH + 2 * o;
                if (MmicArt.OnOverlap(t, DrcRuleKind.MaxLength, p.Bridge, l2) is long maxL && span > maxL)
                    notes.Add($"each bridge is {FetPCell.UmText(span)} µm over its lift, longer than the process's {FetPCell.UmText(maxL)} µm");
                if (MmicArt.OnOverlap(t, DrcRuleKind.MinLength, p.Bridge, l2) is long minL && span < minL)
                    notes.Add($"each bridge is {FetPCell.UmText(span)} µm over its lift, shorter than the process's {FetPCell.UmText(minL)} µm");
            }
        }

        var pins = new[]
        {
            new PCellPin("1", busX0, 0, p.Base, m1W, 180.0),
            new PCellPin("2", dmX1,  0, p.Base, m1W,   0.0),
            new PCellPin("3", pcx, (c[0].Y0 + c[0].Y1) / 2 - m1y / 2, p.Base, m1x, 270.0),
        };
        return new PCellResult(shapes, pins, Diagnostics: notes.Count > 0 ? notes : null);
    }

    private static long Max(params long[] v) => v.Max();

    /// <summary><see cref="MmicArt.Enclosure"/> without the rules whose enclosed region names <paramref name="post"/> — those
    /// select the overlap of two metals with no via in it, and the overlaps drawn here all hold one.</summary>
    private static long EnclosureWithPost(Technology t, LayerKey enclosing, LayerKey enclosed, LayerKey post, long fallback)
    {
        long best = 0;
        foreach (var r in t.DrcRules)
        {
            if (r.Kind != DrcRuleKind.MinEnclosure || r.RegionB is not { Length: > 0 } rb) continue;
            if (!Drc.DrcLayerExprParser.TryParse(rb, out var e, out _) || e is null || e.ReferencedLayers().Contains(post)) continue;
            if (MmicArt.KeptLayers(r.RegionA) is { Count: 1 } a && a.Contains(enclosing)
                && MmicArt.KeptLayers(rb) is { } b && b.Contains(enclosed) && b.All(k => k == enclosed || k == enclosing))
                best = Math.Max(best, r.ValueDbu);
        }
        return best > 0 ? best : fallback;
    }

    /// <summary>A rule on <paramref name="layer"/> alone — no region, or one that reads only that layer — so a bridge's width
    /// rule (the metal over its lift) is not taken for the metal's own. The largest minimum, the smallest maximum, else null.</summary>
    private static long? Plain(Technology t, DrcRuleKind kind, LayerKey layer)
    {
        bool max = kind is DrcRuleKind.MaxWidth or DrcRuleKind.MaxLength;
        long? best = null;
        foreach (var r in t.DrcRules)
        {
            if (r.Kind != kind || r.Layer != layer) continue;
            if (r.RegionA is { Length: > 0 } ra && !(MmicArt.KeptLayers(ra) is { Count: 1 } k && k.Contains(layer))) continue;
            best = best is { } v ? (max ? Math.Min(v, r.ValueDbu) : Math.Max(v, r.ValueDbu)) : r.ValueDbu;
        }
        return best;
    }
}
