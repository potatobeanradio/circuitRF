// The two checks (docs/design/layout-view.md §9A). Framework-free and side-effect-free: hand it flat
// geometry and a technology, get violations back. It posts nothing, opens nothing, and knows nothing
// about a canvas — R16b's "DRC never blocks editing" is trivially true of a function that cannot
// touch the editor.
//
// ── Why minimum width is an OPENING, and the two things that get it wrong ────────────────────────
//
// A region is at least w wide exactly where a disc of diameter w fits inside it, so the parts that
// are too narrow are (region − opening(region, w/2)) — erode by w/2, dilate back by w/2, subtract.
// Two details decide whether that reports the truth:
//
//   1. MITER joins, not round. Opening with ROUND joins rounds every convex corner by w/2 and the
//      subtraction then reports four corner slivers on a plain rectangle that passes the rule — a
//      false positive on literally every shape. With miter joins the erode/dilate pair is an exact
//      identity for anything wide enough, so a clean layout produces an EMPTY difference rather than
//      a small one that has to be thresholded away.
//   2. Erode by w/2 − 1 DBU, not w/2. A region exactly w wide erodes to zero width, which Clipper2
//      drops as degenerate — so the dilate has nothing to restore and the whole region is reported.
//      A trace drawn exactly AT the minimum is the commonest thing on a board, and reporting it is
//      the one failure that would make people stop running the check. Backing the radius off by one
//      DBU leaves a 2-DBU sliver to dilate from, restores the region exactly, and moves the detection
//      threshold to "narrower than w by more than 1 DBU" — 1 nm on a default technology.
//   3. DILATE BY SLIGHTLY MORE THAN THE ERODE. This one is not obvious and it is the difference
//      between a check that is usable on curved artwork and one that is not. Clipper2 offsets onto
//      the integer DBU grid, so erode-then-dilate is NOT an exact identity: every vertex lands back
//      within a DBU or so of where it started, never exactly on it. On an axis-aligned rectangle the
//      rounding is exact and nothing shows. On a FLATTENED CURVE — a circle, a rounded corner, an
//      arc edge, a round-capped trace — every one of its many oblique vertices is off by a fraction
//      of a DBU, and the difference comes back as a rash of sub-DBU slivers around the whole
//      perimeter. Measured before the fix: a plain circle comfortably wider than the rule reported
//      3-4 violations, and the count SCALED WITH VERTEX COUNT (a larger circle reported 20). Dilating
//      back by radius + 2 DBU makes the opening cover the original wherever the erosion left
//      anything, so clean geometry differences to nothing by construction. It cannot hide a
//      violation: the extra dilation only ever REMOVES from `union − opened`, and a genuinely narrow
//      neck is erased by the erosion entirely, so it has no opened region to be covered by.
//   4. CONFIRM EVERY CANDIDATE AGAINST TWO EDGES THAT FACE EACH OTHER. Point 1's "exact identity"
//      is not exact at a convex corner whose next edge is shorter than the erosion radius and then
//      turns: the erosion deletes that short edge, so the dilation rebuilds the corner from the edge
//      AFTER it — on a curve, a slightly tilted one — and the gap between the rebuilt corner and the
//      drawn one comes back as a thin sliver. Measured on an imported 60 GHz bend 0.347 mm wide
//      (GitHub discussion 23): a 31.5 µm straight between a 90° corner and an inside arc reported a
//      7.1 × 64 µm sliver against a 0.1524 mm rule, and a tighter arc makes the sliver FATTER, so no
//      thickness threshold separates it from a real finding. So the opening only nominates; a
//      candidate is reported when two boundary edges inside it face each other through the metal
//      closer than the rule — the definition a width rule states. A corner's two edges are
//      perpendicular, never facing, so it passes; a neck or a spike sharper than 90° does not. The
//      confirmation can only remove a candidate, never add one.
//
// ── Why spacing inflates BOTH sides by s/2 ───────────────────────────────────────────────────────
//
// Two regions are closer than s exactly where their s/2 inflations overlap, and the overlap IS the
// gap that has to be opened — which is the marker a user can act on, rather than a highlight on
// metal that is not itself wrong. Round joins here, because spacing is a euclidean distance and a
// mitered corner would measure the diagonal.

using Clipper2Lib;

namespace CircuitRF.Design.Layout.Drc;

public static class DrcEngine
{
    /// <summary>v1 runs flat (§9A.1's hierarchy answer), so the ceiling that guards a flatten guards
    /// this too. Reused, not re-derived — same risk, same number.</summary>
    public const int DefaultMaxShapes = 500_000;

    /// <summary>
    /// The wire ceiling for the assembly half. Set an order of magnitude above the owner's stated
    /// worst case of 600 wires (wbond.md §4), which the broad phase measures at ~2 ms — so this is a
    /// runaway backstop, not a working limit anyone should meet.
    /// </summary>
    public const int DefaultMaxWires = 10_000;

    /// <summary>See this file's header, "erode by w/2 − 1 DBU".</summary>
    private const double WidthRadiusBackoffDbu = 1.0;

    /// <summary>
    /// See this file's header, point 3 — how much further the dilate goes than the erode, to absorb
    /// integer-grid rounding around a flattened curve. Two DBU: the round trip displaces a vertex by
    /// well under one DBU per offset and there are two offsets, so this covers it with margin while
    /// costing only that much off the edge of a reported marker.
    /// </summary>
    private const double WidthDilateOvershootDbu = 2.0;

    /// <summary>
    /// Clipper2's default. Stated explicitly because it is load-bearing rather than incidental: it is
    /// what squares off a spike sharper than ~60°, so a needle-thin tip is REPORTED as too narrow
    /// instead of being restored exactly by the dilate and passing silently.
    /// </summary>
    private const double MiterLimit = 2.0;

    /// <summary>
    /// Runs every rule the technology states, over already-flattened world-space geometry.
    /// </summary>
    /// <param name="shapes">Elaborated, flat artwork — see <c>LayoutDesignFlatten</c>.</param>
    /// <param name="tech">The resolved technology. Its <see cref="Technology.DrcRules"/> ARE the rule
    /// set; there is no second place rules can come from, which is what makes "which rules did this
    /// check?" answerable with one file name.</param>
    /// <param name="waivers">Persisted per-violation exceptions; matched by <see cref="DrcViolation.Key"/>.</param>
    /// <param name="settings">How far the run is allowed to go. Null means the defaults.</param>
    /// <param name="wires">
    /// The wBond design and its resolved assembly rules, or null when there are none
    /// (brief-wbond-wbd §M4).
    ///
    /// <para><b>Additive on purpose.</b> Every pre-WB-D caller passes neither of the last two
    /// arguments and gets a byte-identical result — the wire half is reached only when a caller hands
    /// it a design, so "the 2D check is unchanged" is true by construction rather than by a test that
    /// happens to pass. The gate pins it anyway.</para>
    /// </param>
    public static DrcRunResult Run(
        IReadOnlyList<LayoutShape> shapes,
        Technology?                tech,
        IEnumerable<DrcWaiver>?    waivers = null,
        DrcRunSettings?            settings = null,
        WBondCheckContext?         wires = null,
        BumpCheckContext?          bumps = null)
    {
        // brief-pk-3 R-pk3-3: whatever the run did, the rules it could not check ride on its result, so
        // every surface that reports it can say so — including the early returns below.
        var result = RunRules(shapes, tech, waivers, settings, wires);
        if (tech is not null && CopperInOpenings(shapes, tech) is { Count: > 0 } milled)
            result = result with { Violations = Sorted([.. result.Violations, .. ApplyWaivers(milled, waivers)]) };
        if (bumps is not null)
        {
            var made = DrcBumpCheck.Run(bumps);
            result = result with { Violations = Sorted([.. result.Violations, .. ApplyWaivers([.. made.Violations], waivers)]),
                                   RulesEvaluated = result.RulesEvaluated + made.RulesEvaluated, Diagnostics = [.. result.Diagnostics, .. made.Diagnostics] };
        }
        return tech?.UncheckedRules is { Count: > 0 } notChecked ? result with { Unchecked = notChecked } : result;
    }

    /// <summary>The name the built-in check of copper against the board's openings reports under.</summary>
    public const string CopperInOpeningRule = "Copper in a board opening";

    /// <summary>
    /// Copper over an opening in the board (<see cref="BoardShape"/>): milled away with it. Checked whether or not the technology states
    /// a rule, as overlapping wires are, because no process can keep it.
    /// </summary>
    private static List<DrcViolation> CopperInOpenings(IReadOnlyList<LayoutShape> shapes, Technology tech)
    {
        var keys = Em3d.Em3dGenerator.BoardOutlineLayers(tech);
        var outline = shapes.Where(s => BoardShape.IsPackageOpening(s) || keys.Contains(s.Layer)).ToList();
        if (outline.Count == 0) return [];
        var drills = shapes.OfType<ViaShape>().Where(v => v.DrillSize > 0).Select(v => ((double)v.X, (double)v.Y, v.DrillSize / 2.0)).ToList();
        var openings = BoardShape.Read(outline, tech, 1.0, notBoard: r => drills.Any(d => Em3d.Em3dLayoutSolids.Builder.WithinDrill(r, d))).Openings;
        if (openings.Count == 0) return [];

        var into = new List<DrcViolation>();
        var holes = BoardShape.Grown(openings, 0);
        var copper = tech.Stackup.Layers.Where(l => l.Kind == StackupKind.Conductor).SelectMany(l => l.DrawingLayers).ToHashSet();
        var onCopper = shapes.Where(s => copper.Contains(s.Layer) && DrcRegions.IsCheckable(s) && openings.Any(o => Near(LayoutGeometry.BboxOf(s), o)));
        foreach (var (layer, region) in DrcLayerGeometry.Build(onCopper, tech, _ => long.MaxValue, []).Regions.OrderBy(kv => kv.Key.Layer).ThenBy(kv => kv.Key.Datatype))
            foreach (var piece in ConductorsOf(Clipper.Intersect(region, holes, FillRule.NonZero)))
                into.Add(Make(new DrcRule { Name = CopperInOpeningRule, Kind = DrcRuleKind.MustBeEmpty, Severity = DrcSeverity.Error, Layer = layer }, piece.Paths, null, null));
        return into;

        static bool Near(Bbox b, Engine.Mom.PlanarPolygon o)
        {
            var (x0, y0, x1, y1) = o.Bounds();
            return b.MinX < x1 && b.MaxX > x0 && b.MinY < y1 && b.MaxY > y0;
        }
    }

    private static DrcRunResult RunRules(
        IReadOnlyList<LayoutShape> shapes,
        Technology?                tech,
        IEnumerable<DrcWaiver>?    waivers,
        DrcRunSettings?            settings,
        WBondCheckContext?         wires)
    {
        settings ??= DrcRunSettings.Default;

        // A design with wires but no technology still has assembly rules worth checking — the wires
        // are not on a drawing layer, so nothing about them depends on the process. Returning early
        // here (as the pre-WB-D code did unconditionally) would have made "no technology" silently
        // mean "no wire check either".
        if (tech is null || tech.DrcRules.Count == 0)
        {
            string why = tech is null
                ? "No technology resolved for this layout, so there are no design rules to check against."
                : $"\"{tech.Name}\" states no design rules. Add them in the Technology Editor.";

            if (wires is null) return DrcRunResult.Empty(tech?.Name, [why]);

            var wireOnly = DrcWireCheck.Run(wires with { Tech = tech }, settings);
            var wireOnlyViolations = ApplyWaivers(Sorted(wireOnly.Violations), waivers);

            return new DrcRunResult(
                wireOnlyViolations, wireOnly.RulesEvaluated, 0, 0, tech?.Name,
                [why, .. wireOnly.Diagnostics]);
        }

        var diagnostics = new List<string>();

        var checkable = shapes.Where(DrcRegions.IsCheckable).ToList();
        if (checkable.Count > settings.MaxShapes)
            return DrcRunResult.Empty(tech.Name,
                [$"This design flattens to {checkable.Count:N0} shapes, above the {settings.MaxShapes:N0} " +
                 "checking ceiling. Nothing was checked."]);

        int skipped = shapes.Count - checkable.Count;
        if (skipped > 0)
            diagnostics.Add(SkippedAnnotation(skipped));

        // ── How finely each layer's curves must be flattened, BEFORE any is flattened ────────────
        // A curve has to be polygonised finely enough that the approximation cannot be mistaken for
        // the thing being measured — see DrcRegions.ResolveCheckingTol for the measurement that made
        // this necessary rather than merely tidy. Keyed on the SMALLEST rule the layer carries, since
        // that is the one with the least room for error.
        //
        // A rule that measures a DERIVED region caps every layer that region READS, not just the one
        // its marker is attributed to: `and(1/0, 2/0)` measured at 100 DBU constrains both operands,
        // and flattening either coarsely would put the error into the derived region before the check
        // ever sees it.
        var tolCap = new Dictionary<LayerKey, long>();
        foreach (var r in tech.DrcRules)
        {
            if (r.ValueDbu <= 0) continue;
            long cap = Math.Max(1, r.ValueDbu / DrcRegions.ToleranceFractionOfRule);
            foreach (var key in LayersTouchedBy(r))
                tolCap[key] = tolCap.TryGetValue(key, out long existing) ? Math.Min(existing, cap) : cap;
        }
        long CapFor(LayerKey k) => tolCap.TryGetValue(k, out long c) ? c : long.MaxValue;

        // ── Geometry, once, grouped by layer, and one unioned region per layer ─────────────────
        // DrcLayerGeometry, shared with the layout review (brief-review-2 R-rev2-1), so the two read
        // the same flattened copper rather than two copies of one loop.
        var (byLayer, layerRegions) = DrcLayerGeometry.Build(checkable, tech, CapFor, diagnostics);

        // The technology's own layer table, so the evaluator can tell "this layer does not exist"
        // from "this design has nothing on it" — two very different things to tell a user.
        var definedLayers = tech.Layers.Select(l => l.Key).ToHashSet();

        // ── Net identity, once, and only when a rule actually asks for it ───────────────────────
        // Extraction walks every via in the stackup against every piece of metal, so it is not free.
        // A technology whose rules never mention nets must not pay for it — which is most of them,
        // and all of the starter technologies. A region that SELECTS by net (same_net, on_ground)
        // asks for it too, and is handed the same partition (brief-review-1 R-rev1-4).
        bool needsNets = tech.DrcRules.Any(r =>
            r.NetScope != DrcNetScope.Any || r.Kind == DrcRuleKind.AntennaRatio ||
            RegionNeedsConnectivity(r.RegionA) || RegionNeedsConnectivity(r.RegionB));

        var partition = needsNets ? ConnectivityCache.Get(layerRegions, tech) : null;
        IReadOnlyList<DrcNetPiece> netPieces = partition?.Pieces ?? [];

        var eval = new DrcRegionEval(layerRegions, definedLayers, partition);

        if (needsNets)
        {
            int netCount = netPieces.Count == 0 ? 0 : netPieces.Max(p => p.Net) + 1;
            diagnostics.Add($"Net extraction found {netCount:N0} net(s) across {netPieces.Count:N0}" + NetCountTail);
        }

        // ── Rules, in the technology's own stated order ─────────────────────────────────────────
        var violations = new List<DrcViolation>();
        var checkedLayers = new HashSet<LayerKey>();
        int rulesEvaluated = 0;
        int unusable = 0;

        foreach (var rule in tech.DrcRules)
        {
            // An unset rule checks nothing — but Density and AntennaRatio do not use ValueDbu at
            // all (a density is a fraction, an antenna limit is a ratio), so gating them on it
            // would silently skip every one of them.
            bool usesValue = rule.Kind is not (DrcRuleKind.Density or DrcRuleKind.AntennaRatio
                                               or DrcRuleKind.MustBeEmpty);
            if (usesValue && rule.ValueDbu <= 0) continue;

            if (!TryResolveRegion(rule, rule.RegionA, isSecond: false, eval, out var regionA, out string? whyA))
            {
                diagnostics.Add($"Rule \"{rule.Name}\" was not checked: {whyA}");
                unusable++;
                continue;
            }

            Paths64 regionB = [];
            if (rule.NeedsSecondRegion &&
                !TryResolveRegion(rule, rule.RegionB, isSecond: true, eval, out regionB, out string? whyB))
            {
                diagnostics.Add($"Rule \"{rule.Name}\" was not checked: {whyB}");
                unusable++;
                continue;
            }

            // Nothing on the layer (or the derived region came out empty) is not a rule failure —
            // there is simply nothing to measure. Not counted as evaluated, so "N rules checked"
            // means N rules that actually looked at geometry.
            if (regionA.Count == 0) continue;

            rulesEvaluated++;
            checkedLayers.Add(rule.Layer);

            switch (rule.Kind)
            {
                case DrcRuleKind.MinWidth:
                    CheckMinWidth(rule, regionA, violations);
                    break;

                case DrcRuleKind.MinSpacing:
                    // Net attribution survives only for a rule measuring a bare layer. A derived
                    // region is built by boolean algebra over several layers and no longer has one
                    // net per polygon to report, so its conductors are the connected components —
                    // §9A.1's own fallback for unnamed geometry, reached here for the same reason.
                    if (rule.NetScope != DrcNetScope.Any)
                        CheckMinSpacing(rule, ConductorsByNet(regionA, netPieces), violations);
                    else if (rule.RegionA is null && byLayer.TryGetValue(rule.Layer, out var onLayer))
                        CheckMinSpacing(rule, DrcRegions.BuildConductors(onLayer), violations);
                    else
                        CheckMinSpacing(rule, ConductorsOf(regionA), violations);
                    break;

                case DrcRuleKind.MinSeparation: CheckMinSeparation(rule, regionA, regionB, violations); break;
                case DrcRuleKind.MinEnclosure:  CheckMinEnclosure(rule, regionA, regionB, violations);  break;
                case DrcRuleKind.MinOverlap:    CheckMinOverlap(rule, regionA, regionB, violations);    break;
                case DrcRuleKind.MinNotch:      CheckMinNotch(rule, regionA, violations);               break;
                case DrcRuleKind.MinArea:       CheckMinArea(rule, regionA, violations);                break;
                case DrcRuleKind.MinPerimeter:  CheckMinPerimeter(rule, regionA, violations);           break;
                case DrcRuleKind.Density:       CheckDensity(rule, regionA, violations);                break;
                case DrcRuleKind.AntennaRatio:  CheckAntennaRatio(rule, regionA, regionB, netPieces, violations); break;
                case DrcRuleKind.MustBeEmpty:   CheckMustBeEmpty(rule, regionA, violations);            break;
                case DrcRuleKind.MaxWidth:      CheckMaxWidth(rule, regionA, violations);               break;
                case DrcRuleKind.MinLength:
                case DrcRuleKind.MaxLength:     CheckLength(rule, regionA, violations);                 break;
                case DrcRuleKind.MaxEnclosure:  CheckMaxEnclosure(rule, regionA, regionB, violations);  break;
            }
        }

        if (unusable > 0)
            diagnostics.Add($"{unusable:N0} rule(s) could not be checked and are listed above. " +
                            "Every other rule was checked normally.");

        diagnostics.AddRange(eval.Diagnostics);

        if (eval.MissingLayers.Count > 0)
            diagnostics.Add(
                $"{eval.MissingLayers.Count:N0} layer(s) named by a rule do not exist in " +
                $"\"{tech.Name}\", so those rules measured nothing: " +
                string.Join(", ", eval.MissingLayers
                    .OrderBy(k => k.Layer).ThenBy(k => k.Datatype)
                    .Take(8).Select(k => $"{k.Layer}/{k.Datatype}")) +
                (eval.MissingLayers.Count > 8 ? ", …" : "") + ".");

        // ── The assembly half, into the SAME result ─────────────────────────────────────────────
        // One run, one panel, one waiver store — §8.1's "a new rule vocabulary over an existing DRC,
        // not a second DRC". The wire check gets the same region evaluator the die-side rules used,
        // so `wire_to_layer(G1, and(8/0, 9/0))` means exactly what that expression means in a
        // `.ctech` rule rather than being resolved a second, subtly different way.
        if (wires is not null)
        {
            var wireResult = DrcWireCheck.Run(
                wires with { Tech = tech, RegionOf = eval.Evaluate }, settings);

            violations.AddRange(wireResult.Violations);
            rulesEvaluated += wireResult.RulesEvaluated;
            diagnostics.AddRange(wireResult.Diagnostics);
        }

        // Deterministic order: layer, then rule, then position. Two runs over unchanged geometry must
        // produce identical lists — the panel's selection, the markers and every test depend on it.
        var final = ApplyWaivers(Sorted(violations), waivers);

        return new DrcRunResult(final, rulesEvaluated, checkedLayers.Count, checkable.Count, tech.Name, diagnostics);
    }

    /// <summary>True when a rule's region text parses to an expression that selects by net. A text
    /// that does not parse asks for nothing; the rule loop reports it as unusable.</summary>
    private static bool RegionNeedsConnectivity(string? text) =>
        !string.IsNullOrWhiteSpace(text) &&
        DrcLayerExprParser.TryParse(text, out var expr, out _) && expr is not null &&
        expr.NeedsConnectivity();

    private static List<DrcViolation> Sorted(IEnumerable<DrcViolation> violations)
    {
        var list = violations.ToList();
        list.Sort(Compare);
        return list;
    }

    private static IReadOnlyList<DrcViolation> ApplyWaivers(
        List<DrcViolation> violations, IEnumerable<DrcWaiver>? waivers)
    {
        var byKey = (waivers ?? []).GroupBy(w => w.Key, StringComparer.Ordinal)
                                   .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        var final = new List<DrcViolation>(violations.Count);
        foreach (var v in violations)
            final.Add(byKey.TryGetValue(v.Key, out var w)
                ? v with { Waived = true, WaiverReason = w.Reason }
                : v);
        return final;
    }

    // ── Region resolution ───────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Every drawing layer a rule reads — its expressions' operands, or just its own layer.
    /// A malformed expression contributes the rule's own layer rather than nothing, so the
    /// tolerance cap stays conservative even for a rule that will later be reported as unusable.
    /// </summary>
    private static IEnumerable<LayerKey> LayersTouchedBy(DrcRule rule)
    {
        var acc = new HashSet<LayerKey> { rule.Layer };

        foreach (string? text in new[] { rule.RegionA, rule.RegionB })
        {
            if (string.IsNullOrWhiteSpace(text)) continue;
            if (DrcLayerExprParser.TryParse(text, out var expr, out _) && expr is not null)
                foreach (var k in expr.ReferencedLayers()) acc.Add(k);
        }

        return acc;
    }

    /// <summary>
    /// Turns a rule's region text into geometry. A null/blank expression means "the rule's own
    /// layer", which is what every pre-v2 rule says.
    ///
    /// <para>Returns false — with a reason naming the rule's problem in the user's own terms —
    /// rather than throwing or silently checking nothing. A rule that cannot be read is a fact the
    /// user needs; a rule that silently passes is the failure this whole feature exists to
    /// avoid.</para>
    /// </summary>
    private static bool TryResolveRegion(
        DrcRule rule, string? text, bool isSecond, DrcRegionEval eval,
        out Paths64 region, out string? error)
    {
        region = [];
        error = null;

        if (string.IsNullOrWhiteSpace(text))
        {
            if (isSecond)
            {
                error = $"a {rule.Kind} rule measures two regions, but no second region is set.";
                return false;
            }

            region = eval.Evaluate(new DrcLayerExpr.Layer(rule.Layer));
            return true;
        }

        if (!DrcLayerExprParser.TryParse(text, out var expr, out string? parseError) || expr is null)
        {
            error = $"the {(isSecond ? "second" : "first")} region \"{text}\" is not a valid " +
                    $"layer expression — {parseError}";
            return false;
        }

        region = eval.Evaluate(expr);
        return true;
    }

    /// <summary>
    /// A region's components, each carrying the EXTRACTED net it belongs to as its conductor name.
    ///
    /// <para>Reusing <see cref="DrcConductor.Net"/> to carry an extracted net index is deliberate:
    /// the spacing check already compares conductor names to decide whether a pair is worth
    /// reporting, so a net-scoped rule needs no second comparison path — only a different source
    /// for the name. A component the extraction does not cover keeps a null name, which reads as
    /// "unknown net" and is never equal to any other.</para>
    /// </summary>
    private static List<DrcConductor> ConductorsByNet(
        Paths64 region, IReadOnlyList<DrcNetPiece> netPieces)
    {
        var result = new List<DrcConductor>();

        foreach (var component in DrcRegions.Components(region))
        {
            var bounds = DrcRegions.BoundsOf(component);
            string? net = null;

            foreach (var piece in netPieces)
            {
                if (!piece.Bounds.Intersects(bounds)) continue;
                var meet = Clipper.BooleanOp(ClipType.Intersection, piece.Paths, component, LayoutClipper.Rule);
                if (meet.Count == 0) continue;
                net = $"net{piece.Net}";
                break;
            }

            result.Add(new DrcConductor(net, component, bounds));
        }

        return result;
    }

    // ── Antenna ratio ───────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Per net: the connected metal area against the gate area attached to it.
    ///
    /// <para>The marker is the METAL of the offending net, not the gate — the metal is what has to
    /// be cut back or jumpered to another layer, and a highlight on the gate would point at the
    /// thing the designer cannot change.</para>
    /// </summary>
    private static void CheckAntennaRatio(
        DrcRule rule, Paths64 metal, Paths64 gate,
        IReadOnlyList<DrcNetPiece> netPieces, List<DrcViolation> into)
    {
        if (rule.MaxRatio is not { } limit || limit <= 0) return;
        if (metal.Count == 0 || gate.Count == 0) return;

        // Group the metal by extracted net, so the ratio is asked of a whole net rather than of one
        // shape — which is the entire point of the rule.
        var metalByNet = new Dictionary<int, Paths64>();

        foreach (var component in DrcRegions.Components(metal))
        {
            var bounds = DrcRegions.BoundsOf(component);

            foreach (var piece in netPieces)
            {
                if (!piece.Bounds.Intersects(bounds)) continue;
                var meet = Clipper.BooleanOp(ClipType.Intersection, piece.Paths, component, LayoutClipper.Rule);
                if (meet.Count == 0) continue;

                if (!metalByNet.TryGetValue(piece.Net, out var acc)) metalByNet[piece.Net] = acc = [];
                acc.AddRange(component);
                break;
            }
        }

        foreach (var (net, netMetal) in metalByNet)
        {
            var attachedGate = Clipper.BooleanOp(ClipType.Intersection, gate, netMetal, LayoutClipper.Rule);
            double gateArea = DrcRegionEval.AreaOfComponent(attachedGate);

            // A net attached to no gate has no antenna to discharge through and no rule to break —
            // reporting it would flag every routing net on the design.
            if (gateArea <= 0) continue;

            double ratio = DrcRegionEval.AreaOfComponent(netMetal) / gateArea;
            if (ratio <= limit) continue;

            into.Add(Make(rule, DrcRegions.Union(netMetal), netA: $"net{net}", netB: null));
        }
    }

    /// <summary>A derived region's connected components, as net-less conductors.</summary>
    private static List<DrcConductor> ConductorsOf(Paths64 region)
    {
        var result = new List<DrcConductor>();
        foreach (var component in DrcRegions.Components(region))
            result.Add(new DrcConductor(null, component, DrcRegions.BoundsOf(component)));
        return result;
    }

    // ── Minimum width ───────────────────────────────────────────────────────────────────────────

    private static void CheckMinWidth(DrcRule rule, Paths64 union, List<DrcViolation> into)
    {
        // Width is a property of the METAL, not of a net: two overlapping shapes are one conductor
        // whatever their net attributes say, and a rule that measured them separately would report a
        // violation at every overlap. (Two DIFFERENT nets overlapping is a short — an LVS finding,
        // §9A.3, not a width one.)
        foreach (var region in NarrowerThan(union, rule.ValueDbu, rule.ParallelEdgesOnly))
            into.Add(Make(rule, region, netA: null, netB: null));
    }

    /// <summary>
    /// The parts of <paramref name="union"/> narrower than <paramref name="widthDbu"/>, as separate
    /// regions. Shared by the width check and the overlap check — an overlap that must be at least
    /// <c>o</c> wide is the width question asked of the intersection, and answering it twice would
    /// be two chances to get the opening wrong.
    /// </summary>
    private static List<Paths64> NarrowerThan(Paths64 union, long widthDbu, bool parallelOnly = false)
    {
        var found = new List<Paths64>();
        if (union.Count == 0) return found;

        double radius = widthDbu / 2.0 - WidthRadiusBackoffDbu;
        if (radius <= 0) return found;   // a rule at or below 2 DBU cannot be checked by opening

        var eroded = Clipper.InflatePaths(union, -radius, JoinType.Miter, EndType.Polygon, MiterLimit);
        var opened = eroded.Count == 0
            ? []
            : Clipper.InflatePaths(eroded, radius + WidthDilateOvershootDbu, JoinType.Miter, EndType.Polygon, MiterLimit);

        var narrow = opened.Count == 0
            ? union
            : Clipper.BooleanOp(ClipType.Difference, union, opened, LayoutClipper.Rule);

        // Header point 4: the opening nominates, two facing edges confirm. The outline is re-unioned
        // only when there is something to confirm, so a clean layer pays nothing, and it is unioned at
        // all because the edge test reads the metal's side off each ring's winding.
        List<WidthEdge>? edges = null;
        foreach (var region in DrcRegions.Components(narrow))
        {
            if (Math.Abs(Clipper.Area(region)) <= 0) continue;
            edges ??= WidthEdges(Clipper.Union(union, LayoutClipper.Rule));
            if (HasFacingEdgesWithin(edges, DrcRegions.BoundsOf(region), widthDbu, parallelOnly))
                found.Add(region);
        }

        return found;
    }

    /// <summary>One boundary edge with the metal on its LEFT, and whether the vertex it ends on is a
    /// convex corner of the metal.</summary>
    private readonly record struct WidthEdge(double Ax, double Ay, double Bx, double By, bool ConvexEnd, int Ring, int Index, int RingLength);

    /// <summary>
    /// Every edge of <paramref name="outline"/>, directed so the metal is on its left. Clipper2's union
    /// output winds outer rings positive and holes negative, which is exactly "metal on the left" for
    /// both — so the winding is read once here rather than re-derived per pair.
    /// </summary>
    private static List<WidthEdge> WidthEdges(Paths64 outline)
    {
        var edges = new List<WidthEdge>();
        for (int r = 0; r < outline.Count; r++)
        {
            var ring = outline[r];
            int n = ring.Count;
            if (n < 3) continue;
            for (int i = 0; i < n; i++)
            {
                var a = ring[i];
                var b = ring[(i + 1) % n];
                var c = ring[(i + 2) % n];
                double cross = (double)(b.X - a.X) * (c.Y - b.Y) - (double)(b.Y - a.Y) * (c.X - b.X);
                edges.Add(new WidthEdge(a.X, a.Y, b.X, b.Y, ConvexEnd: cross > 0, r, i, n));
            }
        }
        return edges;
    }

    /// <summary>
    /// Whether two edges near <paramref name="box"/> face each other through the metal closer than
    /// <paramref name="widthDbu"/>, at a place inside that box. "Face" means their outward normals
    /// point more than 90° apart AND each lies on the other's metal side — so a corner's two
    /// perpendicular edges never qualify, and neither do two edges facing each other across a GAP
    /// (that is spacing, or a notch). Two edges meeting at a vertex face each other only when that
    /// vertex is a convex corner sharper than 90°: a spike, which is narrow at its tip.
    /// With <paramref name="parallelOnly"/> the two must also be nearly parallel and run side by side,
    /// so no spike and no chamfered corner qualifies.
    /// </summary>
    private static bool HasFacingEdgesWithin(List<WidthEdge> edges, Bbox box, long widthDbu, bool parallelOnly)
    {
        var near = DrcRegions.Grow(box, widthDbu);
        var slack = DrcRegions.Grow(box, (long)WidthDilateOvershootDbu + 1);

        var local = new List<WidthEdge>();
        foreach (var e in edges)
            if (Math.Max(e.Ax, e.Bx) >= near.MinX && Math.Min(e.Ax, e.Bx) <= near.MaxX
             && Math.Max(e.Ay, e.By) >= near.MinY && Math.Min(e.Ay, e.By) <= near.MaxY)
                local.Add(e);

        for (int i = 0; i < local.Count; i++)
        {
            var e1 = local[i];
            double n1x = e1.By - e1.Ay, n1y = -(e1.Bx - e1.Ax);   // outward (right-hand) normal

            for (int j = i + 1; j < local.Count; j++)
            {
                var e2 = local[j];
                double n2x = e2.By - e2.Ay, n2y = -(e2.Bx - e2.Ax);
                if (n1x * n2x + n1y * n2y >= 0) continue;           // not facing: a corner, or parallel
                if (parallelOnly && !RunSideBySide(e1, e2)) continue;

                // Neighbours on one ring meet at a vertex, distance zero: narrow only at a convex tip.
                if (e1.Ring == e2.Ring)
                {
                    if ((e1.Index + 1) % e1.RingLength == e2.Index)
                    {
                        if (e1.ConvexEnd && Inside(slack, e1.Bx, e1.By)) return true;
                        continue;
                    }
                    if ((e2.Index + 1) % e2.RingLength == e1.Index)
                    {
                        if (e2.ConvexEnd && Inside(slack, e2.Bx, e2.By)) return true;
                        continue;
                    }
                }

                var (p1x, p1y, p2x, p2y, dist) = ClosestPoints(e1, e2);
                if (!(dist < widthDbu)) continue;

                // Each must lie on the other's metal side — otherwise they face each other across air.
                double dx = p2x - p1x, dy = p2y - p1y;
                if (dx * n1x + dy * n1y > 0 || -(dx * n2x + dy * n2y) > 0) continue;

                if (Inside(slack, 0.5 * (p1x + p2x), 0.5 * (p1y + p2y))) return true;
            }
        }
        return false;

        static bool Inside(Bbox b, double x, double y) => x >= b.MinX && x <= b.MaxX && y >= b.MinY && y <= b.MaxY;
    }

    /// <summary>The cosine of the largest angle between two edges that still count as parallel, 15°: the
    /// two sides of a curved line drawn with facets are rarely exactly parallel.</summary>
    private const double ParallelCosine = 0.9659;

    /// <summary>Whether two edges are nearly parallel and overlap along their common direction.</summary>
    private static bool RunSideBySide(WidthEdge e1, WidthEdge e2)
    {
        double ux = e1.Bx - e1.Ax, uy = e1.By - e1.Ay, vx = e2.Bx - e2.Ax, vy = e2.By - e2.Ay;
        double lu = Math.Sqrt(ux * ux + uy * uy), lv = Math.Sqrt(vx * vx + vy * vy);
        if (lu <= 0 || lv <= 0 || Math.Abs(ux * vx + uy * vy) < ParallelCosine * lu * lv) return false;
        double s0 = ((e2.Ax - e1.Ax) * ux + (e2.Ay - e1.Ay) * uy) / lu, s1 = ((e2.Bx - e1.Ax) * ux + (e2.By - e1.Ay) * uy) / lu;
        return Math.Min(lu, Math.Max(s0, s1)) - Math.Max(0, Math.Min(s0, s1)) > 1;   // more than one DBU of common run
    }

    /// <summary>The closest pair of points between two segments, and their distance. Two segments
    /// that do not cross are closest at an endpoint of one of them, so four point-to-segment
    /// projections cover it; a crossing cannot happen between edges of one valid outline.</summary>
    private static (double P1x, double P1y, double P2x, double P2y, double Dist) ClosestPoints(WidthEdge e1, WidthEdge e2)
    {
        var best = (P1x: 0.0, P1y: 0.0, P2x: 0.0, P2y: 0.0, Dist: double.PositiveInfinity);

        void Try(double px, double py, double ax, double ay, double bx, double by, bool pointOnFirst)
        {
            double ex = bx - ax, ey = by - ay;
            double len2 = ex * ex + ey * ey;
            double t = len2 > 0 ? Math.Clamp(((px - ax) * ex + (py - ay) * ey) / len2, 0, 1) : 0;
            double qx = ax + t * ex, qy = ay + t * ey;
            double d = Math.Sqrt((px - qx) * (px - qx) + (py - qy) * (py - qy));
            if (d < best.Dist)
                best = pointOnFirst ? (px, py, qx, qy, d) : (qx, qy, px, py, d);
        }

        Try(e1.Ax, e1.Ay, e2.Ax, e2.Ay, e2.Bx, e2.By, pointOnFirst: true);
        Try(e1.Bx, e1.By, e2.Ax, e2.Ay, e2.Bx, e2.By, pointOnFirst: true);
        Try(e2.Ax, e2.Ay, e1.Ax, e1.Ay, e1.Bx, e1.By, pointOnFirst: false);
        Try(e2.Bx, e2.By, e1.Ax, e1.Ay, e1.Bx, e1.By, pointOnFirst: false);
        return best;
    }

    // ── Minimum spacing ─────────────────────────────────────────────────────────────────────────

    private static void CheckMinSpacing(
        DrcRule rule, List<DrcConductor> conductors, List<DrcViolation> into)
    {
        if (conductors.Count < 2) return;

        // A net-scoped rule reports only the pairs it is about. `Any` (the default, and every
        // pre-v2 rule) keeps the old behaviour exactly: every pair is a candidate.
        bool Wanted(string? netA, string? netB) => rule.NetScope switch
        {
            DrcNetScope.SameNet      => netA is not null && netA == netB,

            // An unknown net is never assumed to be different — that would report a pair the
            // extraction simply could not resolve as a potential short, which is the false positive
            // most likely to make people stop trusting the check.
            DrcNetScope.DifferentNet => netA is not null && netB is not null && netA != netB,

            _                        => true,
        };

        double half = rule.ValueDbu / 2.0;

        // Inflate once per conductor, not once per pair — the pairwise loop is quadratic and the
        // inflate is the expensive part of it.
        var grown = new Paths64[conductors.Count];
        for (int i = 0; i < conductors.Count; i++)
            grown[i] = Clipper.InflatePaths(conductors[i].Paths, half, JoinType.Round, EndType.Polygon);

        for (int i = 0; i < conductors.Count; i++)
        {
            var boundsI = DrcRegions.Grow(conductors[i].Bounds, rule.ValueDbu);
            for (int j = i + 1; j < conductors.Count; j++)
            {
                if (!boundsI.Intersects(conductors[j].Bounds)) continue;   // cheap rejection first
                if (!Wanted(conductors[i].Net, conductors[j].Net)) continue;

                var overlap = Clipper.BooleanOp(ClipType.Intersection, grown[i], grown[j], LayoutClipper.Rule);
                if (overlap.Count == 0) continue;

                long? gap = null;   // measured once per violating pair, never for a passing one
                foreach (var region in DrcRegions.Components(overlap))
                {
                    // A gap of exactly the rule value inflates to a zero-area contact, which Clipper2
                    // drops; anything that survives with area is genuinely closer than the rule.
                    if (Math.Abs(Clipper.Area(region)) <= 0) continue;
                    gap ??= DrcRegions.MinDistance(conductors[i].Paths, conductors[j].Paths);
                    into.Add(Make(rule, region, conductors[i].Net, conductors[j].Net) with { MeasuredDbu = gap });
                }
            }
        }
    }

    // ── Minimum separation (two regions) ────────────────────────────────────────────────────────

    private static void CheckMinSeparation(
        DrcRule rule, Paths64 a, Paths64 b, List<DrcViolation> into)
    {
        if (a.Count == 0 || b.Count == 0) return;

        // Pairwise over components, exactly like the spacing check — not region-against-region.
        //
        // <b>The reason is semantic, not performance.</b> Separation is the gap between two things
        // standing APART. Where a polygon of B sits inside a polygon of A there is no gap: the
        // distance from A's boundary in to B is an ENCLOSURE, which has its own rule kind and its
        // own marker. Measured region-against-region, a contact correctly enclosed by metal reports
        // a separation violation as a ring all the way around it — one false finding per contact on
        // a real design, which is most of them. Skipping overlapping PAIRS is what draws that line;
        // subtracting the overlap afterwards does not, because the ring survives the subtraction.
        double half = rule.ValueDbu / 2.0;

        var aComponents = DrcRegions.Components(a);
        var bComponents = DrcRegions.Components(b);

        var grownA = new Paths64[aComponents.Count];
        for (int i = 0; i < aComponents.Count; i++)
            grownA[i] = Clipper.InflatePaths(aComponents[i], half, JoinType.Round, EndType.Polygon);

        var grownB = new Paths64[bComponents.Count];
        for (int j = 0; j < bComponents.Count; j++)
            grownB[j] = Clipper.InflatePaths(bComponents[j], half, JoinType.Round, EndType.Polygon);

        for (int i = 0; i < aComponents.Count; i++)
        {
            var boundsI = DrcRegions.Grow(DrcRegions.BoundsOf(aComponents[i]), rule.ValueDbu);

            for (int j = 0; j < bComponents.Count; j++)
            {
                if (!boundsI.Intersects(DrcRegions.BoundsOf(bComponents[j]))) continue;   // cheap first

                // Overlapping pair → enclosure or overlap territory, not separation.
                var meet = Clipper.BooleanOp(ClipType.Intersection, aComponents[i], bComponents[j], LayoutClipper.Rule);
                if (meet.Count > 0 && Math.Abs(AreaOf(meet)) > 0) continue;

                var close = Clipper.BooleanOp(ClipType.Intersection, grownA[i], grownB[j], LayoutClipper.Rule);
                if (close.Count == 0) continue;

                foreach (var region in DrcRegions.Components(close))
                    if (Math.Abs(Clipper.Area(region)) > 0)
                        into.Add(Make(rule, region, netA: null, netB: null));
            }
        }
    }

    // ── Minimum enclosure (A must surround B) ───────────────────────────────────────────────────

    private static void CheckMinEnclosure(
        DrcRule rule, Paths64 enclosing, Paths64 enclosed, List<DrcViolation> into)
    {
        if (enclosed.Count == 0) return;

        // Enclosure is only a question where the two regions actually meet. A B-polygon nowhere near
        // A is not "enclosed by zero" — it is a different rule's problem (usually a presence or
        // separation rule), and reporting it here would bury the real findings under one violation
        // per unrelated shape on the layer.
        var relevant = enclosing.Count == 0
            ? []
            : Clipper.BooleanOp(ClipType.Intersection, enclosed, enclosing, LayoutClipper.Rule);
        if (relevant.Count == 0) return;

        // A extends at least `e` beyond B exactly where B fits inside A shrunk by `e`. Whatever of B
        // falls outside that shrunk region is enclosed by less — which is both the test and the
        // marker. The one-DBU backoff matches the width check's, and for the same reason: an
        // enclosure drawn exactly AT the rule must pass.
        double margin = rule.ValueDbu - WidthRadiusBackoffDbu;
        var shrunk = margin <= 0
            ? enclosing
            : Clipper.InflatePaths(enclosing, -margin, JoinType.Miter, EndType.Polygon, MiterLimit);

        var short_ = shrunk.Count == 0
            ? relevant
            : Clipper.BooleanOp(ClipType.Difference, relevant, shrunk, LayoutClipper.Rule);

        foreach (var region in DrcRegions.Components(short_))
            if (Math.Abs(Clipper.Area(region)) > 0)
                into.Add(Make(rule, region, netA: null, netB: null));
    }

    // ── Maximum enclosure (A may reach no further than e beyond B) ─────────────────────────────

    /// <summary>
    /// Each polygon of A that meets B must lie inside B grown by the value; what lies outside is the
    /// marker. Grown SQUARE (mitred), because a drawn enclosure is a rectangle around a rectangle: grown
    /// round, B would lose its corners and every correct enclosure would report four corner slivers. One
    /// DBU of backoff, so an enclosure drawn exactly at the value passes — the width check's convention.
    /// </summary>
    private static void CheckMaxEnclosure(
        DrcRule rule, Paths64 enclosing, Paths64 enclosed, List<DrcViolation> into)
    {
        if (enclosing.Count == 0 || enclosed.Count == 0) return;

        var allowed = Clipper.InflatePaths(enclosed, rule.ValueDbu + WidthRadiusBackoffDbu, JoinType.Miter, EndType.Polygon, MiterLimit);
        var enclosedBounds = DrcRegions.BoundsOf(enclosed);

        foreach (var component in DrcRegions.Components(enclosing))
        {
            if (!DrcRegions.BoundsOf(component).Intersects(enclosedBounds)) continue;
            if (Clipper.BooleanOp(ClipType.Intersection, component, enclosed, LayoutClipper.Rule).Count == 0) continue;

            var beyond = Clipper.BooleanOp(ClipType.Difference, component, allowed, LayoutClipper.Rule);
            foreach (var region in DrcRegions.Components(beyond))
                if (Math.Abs(Clipper.Area(region)) > 0)
                    into.Add(Make(rule, region, netA: null, netB: null));
        }
    }

    // ── Maximum width ──────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The parts of the region wider than the value: what survives an erosion by half the value (plus the
    /// backoff, so a shape drawn exactly at the value erodes to nothing), grown back and clipped to the
    /// region so the marker is the too-wide part and not more.
    /// </summary>
    private static void CheckMaxWidth(DrcRule rule, Paths64 union, List<DrcViolation> into)
    {
        double radius = rule.ValueDbu / 2.0 + WidthRadiusBackoffDbu;
        var eroded = Clipper.InflatePaths(union, -radius, JoinType.Miter, EndType.Polygon, MiterLimit);
        if (eroded.Count == 0) return;

        var grown = Clipper.InflatePaths(eroded, radius + WidthDilateOvershootDbu, JoinType.Miter, EndType.Polygon, MiterLimit);
        var wide = Clipper.BooleanOp(ClipType.Intersection, grown, union, LayoutClipper.Rule);
        foreach (var region in DrcRegions.Components(wide))
            if (Math.Abs(Clipper.Area(region)) > 0)
                into.Add(Make(rule, region, netA: null, netB: null));
    }

    // ── Minimum and maximum length ─────────────────────────────────────────────────────────────

    /// <summary>
    /// Each polygon's length — the longer side of its smallest enclosing rectangle, the measurement LVS
    /// recognition takes of a device body — against the value. The whole polygon is the marker, and the
    /// length is reported as measured.
    /// </summary>
    private static void CheckLength(DrcRule rule, Paths64 region, List<DrcViolation> into)
    {
        bool max = rule.Kind == DrcRuleKind.MaxLength;
        foreach (var component in DrcRegions.Components(region))
        {
            double length = Extraction.DeviceCandidates.MinimumAreaRectangle(component).Length;
            // Half a DBU each way: a flattened or rotated rectangle drawn at the value must pass.
            bool fails = max ? length > rule.ValueDbu + 0.5 : length < rule.ValueDbu - 0.5;
            if (fails)
                into.Add(Make(rule, component, netA: null, netB: null) with { MeasuredDbu = (long)Math.Round(length) });
        }
    }

    // ── Minimum overlap ─────────────────────────────────────────────────────────────────────────

    private static void CheckMinOverlap(
        DrcRule rule, Paths64 a, Paths64 b, List<DrcViolation> into)
    {
        if (a.Count == 0 || b.Count == 0) return;

        var overlap = Clipper.BooleanOp(ClipType.Intersection, a, b, LayoutClipper.Rule);
        if (overlap.Count == 0) return;   // no overlap at all is a presence question, not a width one

        // "The overlap must be at least o wide" IS the width question asked of the intersection.
        foreach (var region in NarrowerThan(overlap, rule.ValueDbu, rule.ParallelEdgesOnly))
            into.Add(Make(rule, region, netA: null, netB: null));
    }

    // ── Minimum notch ───────────────────────────────────────────────────────────────────────────

    private static void CheckMinNotch(DrcRule rule, Paths64 region, List<DrcViolation> into)
    {
        if (region.Count == 0) return;

        double radius = rule.ValueDbu / 2.0 - WidthRadiusBackoffDbu;
        if (radius <= 0) return;

        // A notch is a gap whose two sides belong to the SAME conductor, so the closing has to be
        // done per connected component. Closing the whole layer at once would also bridge the gaps
        // BETWEEN separate conductors and report every one of them — which is the spacing check's
        // job, answered there with net attribution this check does not have.
        foreach (var component in DrcRegions.Components(region))
        {
            // Morphological closing: dilate then erode. A gap narrower than the rule is bridged by
            // the dilation and does not come back, so it survives the subtraction as a filled notch.
            var dilated = Clipper.InflatePaths(component, radius, JoinType.Miter, EndType.Polygon, MiterLimit);
            if (dilated.Count == 0) continue;

            var closed = Clipper.InflatePaths(dilated, -radius, JoinType.Miter, EndType.Polygon, MiterLimit);
            if (closed.Count == 0) continue;

            // Subtract the component GROWN by the overshoot, not the component itself — the same
            // integer-grid rounding that made the width check shed slivers on curves applies to this
            // dilate/erode pair too, and the overshoot absorbs it identically.
            var grown = Clipper.InflatePaths(component, WidthDilateOvershootDbu, JoinType.Miter, EndType.Polygon, MiterLimit);
            var notches = Clipper.BooleanOp(ClipType.Difference, closed, grown.Count == 0 ? component : grown,
                                            LayoutClipper.Rule);

            foreach (var notch in DrcRegions.Components(notches))
                if (Math.Abs(Clipper.Area(notch)) > 0)
                    into.Add(Make(rule, notch, netA: null, netB: null));
        }
    }

    // ── Minimum area and perimeter ──────────────────────────────────────────────────────────────

    private static void CheckMinArea(DrcRule rule, Paths64 region, List<DrcViolation> into)
    {
        // ValueDbu is SQUARE DBU for this kind — see DrcRuleKind.MinArea. The whole polygon is the
        // marker: unlike a width violation there is no narrow SUB-region to point at, the shape
        // itself is what is too small.
        foreach (var component in DrcRegions.Components(region))
            if (DrcRegionEval.AreaOfComponent(component) < rule.ValueDbu)
                into.Add(Make(rule, component, netA: null, netB: null));
    }

    // ── Must be empty ───────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Every polygon of the region is a violation, marked by itself (brief-review-1 R-rev1-1). There
    /// is nothing to measure: the rule's own name is the sentence, which is why it is not
    /// <see cref="DrcRuleKind.MinArea"/> at a huge value, whose "area below" would be wrong.
    /// </summary>
    private static void CheckMustBeEmpty(DrcRule rule, Paths64 region, List<DrcViolation> into)
    {
        foreach (var component in DrcRegions.Components(region))
            into.Add(Make(rule, component, netA: null, netB: null));
    }

    private static void CheckMinPerimeter(DrcRule rule, Paths64 region, List<DrcViolation> into)
    {
        foreach (var component in DrcRegions.Components(region))
            if (DrcRegionEval.PerimeterOfComponent(component) < rule.ValueDbu)
                into.Add(Make(rule, component, netA: null, netB: null));
    }

    // ── Density ─────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// How far the window advances between samples, as a fraction of its own side.
    ///
    /// <para>Half a window. A fab states density over a window at a stated STEP, and stepping by a
    /// full window would miss a violating region straddling two window boundaries — the classic way
    /// a density check passes a design the fab then rejects. Half-window overlap is the usual
    /// convention and costs 4× the samples, which is the trade a correctness-critical check should
    /// make.</para>
    /// </summary>
    private const double DensityStepFraction = 0.5;

    /// <summary>
    /// Guard against a pathological window/design combination producing an unbounded sample grid.
    /// Exceeded, the check refuses and says so rather than hanging — the same "a pathological design
    /// costs a message, not a freeze" rule the shape ceiling already follows.
    /// </summary>
    private const int MaxDensityWindows = 250_000;

    private static void CheckDensity(DrcRule rule, Paths64 region, List<DrcViolation> into)
    {
        if (rule.WindowDbu is not > 0) return;                 // validation reports this
        if (rule.MinRatio is null && rule.MaxRatio is null) return;

        var seen = DensityWindows(region, rule.WindowDbu.Value).ToList();
        Judge([.. seen.Where(q => rule.MinRatio is { } lo && q.Ratio < lo)], rule.MinRatio, "at least");
        Judge([.. seen.Where(q => rule.MaxRatio is { } hi && q.Ratio > hi)], rule.MaxRatio, "at most");

        // The marker is the WINDOW, not the metal in it — the user has to add or remove fill
        // across that whole area, and highlighting the existing metal would point at the
        // shapes that are already correct. Windows that overlap or meet are one place to
        // work on, so they are one finding with its range; half-overlapping windows would
        // otherwise report every such place several times.
        void Judge(List<(Paths64 Box, double Ratio)> wrong, double? limit, string word)
        {
            if (wrong.Count == 0) return;
            foreach (var place in Clipper.Union([.. wrong.SelectMany(q => q.Box)], FillRule.NonZero).Where(p => Clipper.Area(p) > 0))
            {
                var here = wrong.Where(q => Clipper.PointInPolygon(new Point64((q.Box[0][0].X + q.Box[0][2].X) / 2, (q.Box[0][0].Y + q.Box[0][2].Y) / 2), place) != PointInPolygonResult.IsOutside).Select(q => q.Ratio).ToList();
                string from = Percent(here.Min()), to = Percent(here.Max());
                into.Add(Make(rule, [place], netA: null, netB: null) with { MeasuredText = $"{(from == to ? from : $"{from} to {to}")} % metal, {word} {Percent(limit!.Value)} %" });
            }
        }
        static string Percent(double ratio) => (100 * ratio).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// The covered fraction of every window over <paramref name="region"/>'s own extent, a window half a side on from the last and the last one flush
    /// with the far edge. What the rule judges and what the metal-density sheet shows, so the two cannot differ. Empty past the ceiling on samples.
    /// </summary>
    internal static IEnumerable<(Paths64 Box, double Ratio)> DensityWindows(Paths64 region, long window)
    {
        // The design's own extent, not the window's: density is asked of the area a design occupies.
        var extent = DrcRegions.BoundsOf(region);
        if (extent.IsEmpty || window <= 0) yield break;

        // A window is never sampled past the edge of the artwork. Letting the grid run off the end
        // measures blank space beyond the design as low density and reports a violation all the way
        // around the boundary — which is not a density problem, it is the absence of a die outline.
        // Where the design is smaller than one window, one window covering it is the honest answer.
        long step = Math.Max(1, (long)(window * DensityStepFraction));
        long Count(long span) => span <= window ? 1 : (span - window + step - 1) / step + 1;
        long cols = Count(extent.MaxX - extent.MinX), rows = Count(extent.MaxY - extent.MinY);
        if (cols * rows > MaxDensityWindows) yield break;

        for (long iy = 0; iy < rows; iy++)
            for (long ix = 0; ix < cols; ix++)
            {
                long x0 = Math.Max(extent.MinX, Math.Min(extent.MinX + ix * step, extent.MaxX - window));
                long y0 = Math.Max(extent.MinY, Math.Min(extent.MinY + iy * step, extent.MaxY - window));
                Paths64 box = [[new Point64(x0, y0), new Point64(x0 + window, y0), new Point64(x0 + window, y0 + window), new Point64(x0, y0 + window)]];
                var inside = Clipper.BooleanOp(ClipType.Intersection, region, box, LayoutClipper.Rule);
                yield return (box, DrcRegionEval.AreaOfComponent(inside) / ((double)window * window));
            }
    }

    /// <summary>Total signed area of a path set.</summary>
    private static double AreaOf(Paths64 paths)
    {
        double sum = 0;
        foreach (var p in paths) sum += Clipper.Area(p);
        return sum;
    }

    // ── Violation construction ──────────────────────────────────────────────────────────────────

    private static DrcViolation Make(DrcRule rule, Paths64 region, string? netA, string? netB)
    {
        var rings  = DrcRegions.ToRings(region);
        var bounds = DrcRegions.BoundsOf(region);
        return new DrcViolation(
            rule.Name, rule.Kind, rule.Severity, rule.Layer, rule.ValueDbu,
            rings, bounds, netA, netB, KeyFor(rule, bounds));
    }

    /// <summary>
    /// The identity a waiver names. Rule + layer + the marker's exact bounding box: exact rather than
    /// quantised because DBU are integers and both Clipper2 and the flattener are deterministic, so
    /// re-running on unchanged geometry reproduces the key bit-for-bit. Editing the offending shape
    /// changes it, which un-waives the violation — the correct outcome, since the waiver was granted
    /// for geometry that no longer exists.
    /// </summary>
    public static string KeyFor(DrcRule rule, Bbox marker) =>
        $"{rule.Kind}|{rule.Name}|{rule.Layer.Layer}/{rule.Layer.Datatype}|" +
        $"{marker.MinX},{marker.MinY},{marker.MaxX},{marker.MaxY}";

    /// <summary>
    /// Deterministic order: layer, then rule, then position — with LAYER-LESS violations (the wire
    /// ones) sorted last as a block. Grouping them at the end rather than interleaving them by
    /// coordinate is deliberate: they are about a different kind of object, they are attributed to a
    /// different rule file, and a user scanning the panel for "what is wrong with my artwork" should
    /// not have wire findings threaded through it.
    /// </summary>
    private static int Compare(DrcViolation a, DrcViolation b)
    {
        if (a.Layer is null != b.Layer is null) return a.Layer is null ? 1 : -1;

        if (a.Layer is { } la && b.Layer is { } lb)
        {
            int lc = la.Layer.CompareTo(lb.Layer);               if (lc != 0) return lc;
            lc = la.Datatype.CompareTo(lb.Datatype);             if (lc != 0) return lc;
        }

        int c = string.CompareOrdinal(a.RuleName, b.RuleName);   if (c != 0) return c;
        c = a.Marker.MinX.CompareTo(b.Marker.MinX);              if (c != 0) return c;
        c = a.Marker.MinY.CompareTo(b.Marker.MinY);              if (c != 0) return c;
        c = a.Marker.MaxX.CompareTo(b.Marker.MaxX);              if (c != 0) return c;
        return a.Marker.MaxY.CompareTo(b.Marker.MaxY);
    }

    private const string SkippedAnnotationTail = " label/reference-image shape(s) carry no manufacturable area and were not checked.";

    /// <summary>What a run says about the labels and reference images it skips: information about what was checked, never a
    /// finding, since every layout with a designator carries some.</summary>
    public static string SkippedAnnotation(int count) => count.ToString("N0", System.Globalization.CultureInfo.CurrentCulture) + SkippedAnnotationTail;

    /// <summary>Whether a run's diagnostic is information (<see cref="SkippedAnnotation"/>) rather than something to look at.</summary>
    public static bool IsInformational(string diagnostic)
        => diagnostic.EndsWith(SkippedAnnotationTail, StringComparison.Ordinal) || diagnostic.EndsWith(NetCountTail, StringComparison.Ordinal)
        || diagnostic.EndsWith(DrcWireCheck.NoHouseRulesTail, StringComparison.Ordinal) || diagnostic.EndsWith(DrcBumpCheck.NotNeededTail, StringComparison.Ordinal) || diagnostic.EndsWith(DrcBumpCheck.NoRulesTail, StringComparison.Ordinal);

    /// <summary>The tail of the net count a run with net-scoped rules reports: what was read, never a finding (brief-pk-7:
    /// `check` reported it as a warning on every such layout).</summary>
    private const string NetCountTail = " connected piece(s) of metal.";
}
