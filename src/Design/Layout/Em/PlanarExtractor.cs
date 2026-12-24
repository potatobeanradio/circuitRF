// L8b — drawn layout geometry + a Technology -> the neutral PlanarProblem the surface mesher
// consumes (R-mom-1, unchanged: the engine sees metres, never DBU or LayerKey).
//
// R-em-1 — framework-free, and unit-testable without a document, a canvas or a workspace. Do not
// reach for a LayoutDocument, a LayoutEditorViewModel, Avalonia or SkiaSharp from this file.
//
// **This is deliberately NOT bolted onto CrossSectionExtractor, and the reason is worth stating.**
// That file is 939 lines and almost all of it is the hard part of §10.3.3 — detecting that geometry
// REDUCES to straight, mutually parallel, constant-width conductors, and refusing specifically when
// it does not (a bend, a curved edge, a taper, non-parallel conductors). A planar extractor needs
// none of that, because ACCEPTING geometry that does not reduce is the entire point of a full-wave
// kernel. Merging the two would put the refusal logic of one on the acceptance path of the other:
// every bend refusal would have to grow an "unless planar" branch, and the first one forgotten would
// be a silent capability loss. They are a different, much simpler function that happens to read the
// same inputs.
//
// What IS shared is the stackup reading, and it is shared by restating the two rules rather than by
// calling into the other file: the two-DBU-scales rule (shape coordinates use the layout's own
// DbuPerMicron; stackup thicknesses use LayoutUnits.DefaultDbuPerMicron, ALWAYS) and R-em-4's ground
// rule (the ground plane is the TOP SURFACE of the highest ground-designated conductor below the
// signal). Both are load-bearing and both are 2%-scale traps; see src/Ui/Layout/Em/CLAUDE.md.

using System.Globalization;
using CircuitRF.Engine.Mom;

namespace CircuitRF.Design.Layout.Em;

/// <summary>
/// <b>RP-1 — which conductor this run terminates on, and who decided.</b> The <c>PlanarProblem</c>
/// itself cannot say: it is the neutral engine type and knows only a height, so a caller wanting to
/// REPORT the return plane (the panel, <c>circuitrf explain</c>) would otherwise have to re-derive
/// R-em-4 from the technology — a second spelling of the rule, which is the one thing this area
/// keeps refusing to grow.
/// </summary>
/// <param name="ConductorName">The stackup entry, or null when the plane came from
/// <c>Stackup.Bottom = Ground</c> rather than from a conductor.</param>
/// <param name="TopM">The z the medium terminates at, in metres — a conductor's TOP surface.</param>
/// <param name="Overridden">True when the <c>.cem</c> named it, false when R-em-4 inferred it.</param>
/// <param name="Flipped">RP-3: true when this run was solved with the stackup MIRRORED, because the
/// plane lies above the analysis levels in the technology's own orientation. <see cref="TopM"/> is
/// then measured in the flipped frame — downward from the top surface of the stackup — so a caller
/// reporting it must say so rather than print it against the Stackup tab.</param>
public sealed record PlanarReturnPlane(string? ConductorName, double TopM, bool Overridden,
                                       bool Flipped = false);

/// <summary>Either a <see cref="PlanarProblem"/>, or a refusal that names what is missing and where
/// the capability arrives — the same R-mom-17 shape every other refusal in this area uses.</summary>
public sealed record PlanarExtractionResult(
    PlanarProblem?           Problem,
    string?                  Refusal,
    /// <summary>EM-SEV R-emsev-1: every sentence this extraction produced, each carrying the one
    /// thing the reader needs before the words — whether it changed what was solved. This is the
    /// STORED list; <see cref="Notes"/> is a view of it.</summary>
    IReadOnlyList<EmFinding> Findings,
    PlanarReturnPlane?       ReturnPlane = null)
{
    public bool Ok => Problem is not null && Refusal is null;

    /// <summary>Every finding's text, class discarded — the spelling this result carried before
    /// EM-SEV, and the one the panel and the gates read. <b>Derived, never stored</b>: a second
    /// stored list is a list that drifts.</summary>
    public IReadOnlyList<string> Notes => EmFindings.Texts(Findings);

    /// <summary>Just the ones that say the answer is not what was drawn.</summary>
    public IReadOnlyList<string> Warnings => EmFindings.WarningTexts(Findings);

    public static PlanarExtractionResult No(string refusal, IEnumerable<EmFinding>? findings = null)
        => new(null, refusal, findings is null ? [] : [.. findings]);

    public static PlanarExtractionResult Yes(PlanarProblem p, IEnumerable<EmFinding>? findings = null,
                                             PlanarReturnPlane? returnPlane = null)
        => new(p, null, findings is null ? [] : [.. findings], returnPlane);
}

/// <summary>What <see cref="PlanarExtractor.SurveyArtwork"/> found in a layout, by stackup entry
/// NAME — the identity a <c>.cem</c>'s analysis-level list is written in, so the two can be compared
/// without resolving anything.</summary>
/// <param name="ConductorsWithArtwork">Conductor entries this layout draws filled artwork on.</param>
/// <param name="ConductorsDrawnViasSpan">Conductor entries a drawn via's stackup entry names as one
/// of its two ends. A via landing on a level the run excludes is a connection the designer STATED
/// and the answer does not contain.</param>
public sealed record EmArtworkSurvey(
    IReadOnlySet<string> ConductorsWithArtwork,
    IReadOnlySet<string> ConductorsDrawnViasSpan);

public static class PlanarExtractor
{
    /// <summary>See <c>CrossSectionExtractor.StackupDbuPerMicron</c>: a technology's stackup
    /// thicknesses are DBU at the DEFAULT resolution, never at the layout's own, because neither
    /// <c>Technology</c> nor the <c>.ctech</c> file carries a resolution for them to be relative
    /// to. Conflating the two rescales every substrate height by that ratio — a plausible-looking
    /// answer, wrong by 10× on a layout drawn at 100 DBU/µm.</summary>
    private const int StackupDbuPerMicron = LayoutUnits.DefaultDbuPerMicron;

    /// <summary>
    /// R-msh-8a's mapping, in one place: which built-in PCell generators also have a validated
    /// closed-form model, and — <b>as reworded on the owner's instruction, 2026-08-14</b> — what the
    /// full-wave run ADDS over it.
    ///
    /// <para><b>The direction of this note is the whole design, and it used to point the wrong way.</b>
    /// Each `Reason` read as an argument for the cheap model: "a slowly-varying quasi-TEM structure…
    /// effectively free". But the only person who ever sees it has opened an EM setup, pointed it at
    /// this part, and pressed Simulate — they know the analytic model exists, and being told so reads
    /// as being told they are wasting their time. The note is worth having for the opposite reason:
    /// full-wave genuinely does buy something on these parts (radiation and surface-wave loss, the end
    /// discontinuities, coupling to neighbouring metal), and it genuinely does NOT move the quantity
    /// the analytic model already gets right — so a user who knows both halves can tell a confirming
    /// result from a wasted one. **Never reword these back into a recommendation.**</para>
    ///
    /// <para>A mitred bend is deliberately ABSENT: <c>MicrostripBendModel</c> exists, but a bend is
    /// exactly the discontinuity kernel B is for, and R-pc-18 records that mitred and unmitred are
    /// DISTINCT discontinuities — which is the whole reason a bend is interesting to a full-wave
    /// kernel at all.</para>
    /// </summary>
    public static PlanarAnalyticAlternative? AnalyticAlternativeFor(string generatorId, string? instanceName = null)
    {
        string subject = instanceName is { Length: > 0 } n ? $"'{n}'" : generatorId;
        return generatorId.ToUpperInvariant() switch
        {
            "MKLOPF" => new PlanarAnalyticAlternative(subject, "MicrostripKlopfModel",
                "a Klopfenstein taper. What full-wave adds over a cascade of uniform sections is what " +
                "the cascade cannot see: radiation and surface-wave loss along the flare, the " +
                "discontinuity at each end, and coupling to whatever else is on the board. What it " +
                "will not move much is the in-band match, which the taper profile already sets and " +
                "which MicrostripKlopfModel integrates directly (Klopfenstein 1956 plus Kajfez & " +
                "Prewitt's endpoint correction) — so a result close to that one is the two methods " +
                "agreeing, not the solve being wasted."),
            "MTAPER" => new PlanarAnalyticAlternative(subject, "MicrostripTaperModel",
                "a linear taper. What full-wave adds over the uniform-section cascade is radiation " +
                "and surface-wave loss along the flare, the end discontinuities, and coupling to " +
                "nearby metal; the in-band transformation itself is what MicrostripTaperModel already " +
                "computes, so close agreement there is confirmation rather than a wasted run."),
            "MCURVE" => new PlanarAnalyticAlternative(subject, "MicrostripCurveModel",
                "a radiused bend. MicrostripCurveModel treats it as the uniform line it nearly is, over " +
                "the effective length (R - 0.2W) times the turn; what full-wave adds is the curvature " +
                "itself (differential phase across the width, mode conversion), radiation, and coupling " +
                "to nearby metal. Those matter on a tight bend (Radius below about 2W) and little on a " +
                "gentle one, so on a gentle bend agreement is confirmation rather than a wasted run."),
            "MLIN" => new PlanarAnalyticAlternative(subject, "MicrostripLineModel",
                "a uniform line. Its impedance, dispersion and loss are what MicrostripLineModel " +
                "computes (Hammerstad-Jensen plus Kirschning-Jansen); what full-wave adds is the end " +
                "discontinuities and any coupling to neighbouring metal, which a closed form has no " +
                "way to express."),
            _ => null,
        };
    }

    /// <summary>
    /// Builds the planar problem from drawn artwork.
    /// </summary>
    /// <param name="shapes">The layout's own shapes. Labels and bitmaps are annotation, never artwork,
    /// and are ignored rather than allowed to make a whole extraction refuse.</param>
    /// <param name="tech">The resolved technology — supplies the stackup and the layer bindings.</param>
    /// <param name="dbuPerMicron">The LAYOUT's own resolution, for shape coordinates only.</param>
    /// <param name="maxFrequencyHz">The highest frequency of the sweep (D4). Zero means no cap.</param>
    /// <param name="settings">Reuses the cross-section extractor's settings record — the only field
    /// this extractor reads is <c>SignalStackupLayerName</c>, and reusing the record rather than
    /// growing a second one keeps the <c>.cem</c> panel from having two "which layer is the signal"
    /// controls that could disagree.</param>
    /// <param name="generatorIds">Optional PCell generator ids present in the analysed geometry, for
    /// R-msh-8a. The extractor cannot see instances (it is handed flattened shapes), so the caller —
    /// which resolved them — supplies this.</param>
    public static PlanarExtractionResult Extract(
        IReadOnlyList<LayoutShape> shapes,
        Technology                 tech,
        int                        dbuPerMicron,
        double                     maxFrequencyHz     = 0,
        EmExtractionSettings?      settings           = null,
        IReadOnlyList<string>?     generatorIds       = null)
    {
        ArgumentNullException.ThrowIfNull(shapes);
        ArgumentNullException.ThrowIfNull(tech);
        settings ??= EmExtractionSettings.Default;

        var notes = new List<EmFinding>();

        if (dbuPerMicron <= 0)
            return PlanarExtractionResult.No(
                $"The layout's resolution is {dbuPerMicron} DBU per micron, which is not a usable " +
                "scale. Set a positive DbuPerMicron on the layout.");

        var stack = BuildStack(tech.Stackup);
        if (stack.Count == 0)
            return PlanarExtractionResult.No(
                $"Technology '{tech.Name}' has no stackup layers, so there is nothing to say how thick " +
                "the metal is, what is under it, or where the ground plane sits. Add a stackup in the " +
                "technology editor.");

        // GI2 R-gi2-4 — the SKELETON refusal, and it has to come before everything below it.
        //
        // A stackup whose every conductor and dielectric is zero thick puts every band at z = 0, so
        // the first thing that noticed was the slab-height check, which then said "the signal sits at
        // or below the ground plane — mark a conductor as a ground reference or check the stackup
        // order". Every word of that is a wrong diagnosis of a stack whose order is fine and whose
        // thicknesses were simply never entered — which is exactly the document a Gerber import with
        // no job file now produces. Answer the real question here, once, before any geometry
        // reasoning can reach a misleading conclusion about it.
        //
        // Narrow on purpose: EVERY non-via entry zero, not any of them. A partly filled-in stackup is
        // a different state with its own per-layer refusals, and this must not widen into them.
        if (stack.All(b => b.Layer.ThicknessDbu == 0))
            return PlanarExtractionResult.No(
                $"Every conductor and dielectric in technology '{tech.Name}' has zero thickness, so the " +
                "stackup states the layers and their order but nothing about the substrate — there is " +
                "no height for a slab, no separation between levels and no material to solve in. Enter " +
                "a thickness for each layer, and a relative permittivity and loss tangent for each " +
                "dielectric, on the technology editor's Stackup tab. (A Gerber file set with no job " +
                "file carries none of those values, so an import creates this shape deliberately rather " +
                "than inventing a substrate.)");

        // ── Classify shapes against the stackup's DrawingLayers bindings ──────────────────────
        var binding = BuildLayerBinding(stack);
        var viaBinding = BuildViaBinding(tech.Stackup, out int nonPlatedViaEntries);
        if (nonPlatedViaEntries > 0)
            // GI1 R-gi1-2. Reported rather than silent: the shapes on those layers are still in the
            // layout and still drawn, so "my vias disappeared" needs an answer at the point the
            // decision was made.
            notes.Add($"{nonPlatedViaEntries} via stackup entr(y/ies) are marked NON-PLATED and were " +
                      "not extracted as conductors — a non-plated hole is a hole, not metal. Their " +
                      "artwork is unchanged; only the vertical conductor is absent.");
        if (UnboundDrillNote(tech, shapes) is { } unboundDrills)
            notes.Add(unboundDrills.Warning ? EmFinding.Warn(unboundDrills.Text) : EmFinding.Note(unboundDrills.Text));
        var conductorShapes = new List<(LayoutShape Shape, Band Band)>();
        int ignoredAnnotation = 0, ignoredOther = 0;

        // EM-TFR — a resistive film, carried on the level its entry is on, where metal wins. A film on
        // the return plane is a validation error and has no band here, so it falls to the ignored count.
        var filmShapes = new List<(LayoutShape Shape, Band Band)>();
        var filmBinding = new Dictionary<LayerKey, Band>();
        foreach (var b in stack)
            if (b.Layer is { Kind: StackupKind.Conductor, IsGroundReference: false, Films: { } onLevel })
                foreach (var f in onLevel)
                    if (f.SheetResistanceOhmPerSq > 0) filmBinding.TryAdd(f.Layer, b);
        // The layers the ignored count is made of, so the note can name them: a film drawn on a layer with no
        // film entry is an open between its contacts, and must not pass in silence.
        var ignoredLayers = new Dictionary<LayerKey, bool>();
        var unboundFilm = new Dictionary<LayerKey, int>();

        // ANT-11 §2 — artwork on a ground-designated conductor, kept with every ground band its layer
        // binds to so R-fg-2's selection can be made once the return plane is known.
        var groundShapes = new List<(LayoutShape Shape, List<Band> Bands)>();

        var viaShapes = new List<(ViaShape Shape, StackupLayer Entry)>();

        // ── MIM-1 — drawn REGIONS on a via-bound layer, and the silence that used to swallow them ──
        //
        // A MIM capacitor's plate connection is a rectangle or polygon nearly as large as the plate,
        // not a point. Until MIM-1 the only via artwork this loop recognised was a ViaShape, so a
        // region on a via-bound layer missed `binding` (BuildStack skips every Via entry, so a via's
        // drawing layer is never in that map) and fell into `ignoredOther` — counted with everything
        // else and reported by a sentence about Paths and unbound layers, which is exactly the wrong
        // advice for artwork that IS bound. Nothing on a via-bound layer may land there any more:
        // a region becomes a footprint, and whatever still cannot (a Path centreline, a shape that
        // encloses no area) is counted separately and named.
        var regionViaShapes = new List<(LayoutShape Shape, StackupLayer Entry)>();
        int ignoredViaPath = 0;

        // ── MIM-11 — THE MASK THAT DEFINES A PATTERNED FILM IS ARTWORK, NOT CLUTTER ───────────
        //
        // A `PresentWithLayer` tie may name a DRAWING layer rather than a conductor entry, and on
        // this process that is the true statement: the nitride is streamed out as its own mask and
        // the plate is deposited on what it left. Such a layer is bound to no stackup entry, so
        // before MIM-11 its shapes reached `ignoredOther` and were reported as "not metal as far as
        // this technology is concerned" — which is correct about the metal and wrong about the run,
        // because those shapes are exactly what decides whether the film is in the medium at all.
        //
        // Collected here rather than in a second walk so the layout is read ONCE, and recorded
        // NON-EXCLUSIVELY (no `continue`): a mask layer that is also bound to a conductor or a via
        // keeps every classification it had, and only the final catch-all below changes.
        var maskLayers = PatternedDielectric.MaskLayers(tech);
        var maskShapes = new List<(LayoutShape Shape, string Mask)>();
        // PSV-2 — an opening mask is read the same way: not metal, but it says how much of a dielectric
        // the 3D routes would cut away, which the planar medium cannot.
        var openingLayers = OpeningMaskLayers(tech);
        var openingShapes = new List<(LayoutShape Shape, string Mask)>();
        var bridgeMaskLayers = tech.Stackup.Layers.Where(l => BridgeClearM(l, 1) is not null)
                                   .SelectMany(l => tech.Layers.Where(d => d.Name == l.BridgeWithLayer).Select(d => d.Key))
                                   .ToHashSet();

        foreach (var s in WithViaPads(shapes, binding.ContainsKey))
        {
            if (s is LabelShape or BitmapShape) { ignoredAnnotation++; continue; }

            bool onAMask = maskLayers.TryGetValue(s.Layer, out string? maskName);
            if (onAMask) maskShapes.Add((s, maskName!));
            bool onAnOpening = openingLayers.TryGetValue(s.Layer, out string? openingName);
            if (onAnOpening) openingShapes.Add((s, openingName!));

            // L9d/D5 — a ViaShape on a layer bound to a StackupKind.Via entry is now ARTWORK, not
            // annotation. Before L9d it was skipped with everything else that is not a filled region
            // on a conductor layer, which was correct while there was only one level for it to join.
            if (s is ViaShape vs)
            {
                if (viaBinding.TryGetValue(vs.Layer, out var viaEntry))
                    viaShapes.Add((vs, viaEntry));
                else ignoredOther++;
                continue;
            }

            // ── ANT-1 — A WIDTH-BEARING PATH IS METAL ────────────────────────────────────────
            //
            // Every Path used to be discarded here, on the stated premise that a Path "encloses no
            // area". That is true of a ZERO-width one and false of every other: a stroke carries a
            // Width, an end style and optional arcs, and the Gerber and board readers keep an
            // imported track as exactly that, primitive for primitive. So an imported board was
            // EM-simulated with its traces missing, and said nothing — one owner-supplied patch
            // board solved as a pure 1.6 pF capacitor (0.70 - j56.5 Ohm, 2.3 % of the port's power
            // leaving it) whose Zin did not move a digit when the mesh was doubled and conformal
            // cells switched on, which is what excludes mesh coarseness and leaves only "the
            // conductor is not in the model".
            //
            // A stroke therefore falls THROUGH to the ordinary dispatch below and is classified by
            // its layer like any other artwork — conductor binding first, exactly as before — and
            // is outlined into regions where the geometry is built (search ANT-1 there). Doing the
            // width test here rather than ahead of the dispatch is what keeps that order intact.
            //
            // A zero-width Path still IS a centreline: it is what the DXF reader produces for an
            // open polyline, it genuinely encloses no area, and meshing it as a hairline would
            // invent copper. It keeps the branch, and both its sentences now say ZERO-WIDTH.
            if (s is PathShape { Width: <= 0 })
            {
                if (viaBinding.ContainsKey(s.Layer)) ignoredViaPath++;
                else                                 ignoredOther++;
                continue;
            }

            // The conductor binding is asked FIRST, so a layer bound to both a conductor entry and a
            // via entry keeps behaving exactly as it did before MIM-1.
            if (binding.TryGetValue(s.Layer, out var bands))
            {
                var signalBand = bands.FirstOrDefault(b =>
                    b.Layer.Kind == StackupKind.Conductor && !b.Layer.IsGroundReference);
                if (signalBand is not null)
                {
                    conductorShapes.Add((s, signalBand));
                    continue;
                }

                // ── ANT-11 §2 — THE GROUND POUR IS READ NOW, NOT ONLY COUNTED ─────────────
                //
                // This branch used to increment a counter and drop the geometry, and the note it
                // produced said so in a way that read as final: "a finite ground pour is not meshed,
                // and modelling one is not part of L9". The first half is still true and is R-fg-1 —
                // nothing below meshes this. The second half was the whole of it, and it threw away
                // the one thing that lets a run say how big the plane actually is in wavelengths,
                // which is the number that decides whether the infinite-plane assumption is
                // defensible at all. The shapes are kept WITH their bands, because R-fg-2 needs the
                // return plane's OWN pour and not the artwork on any ground layer — which band that
                // is is not known until R-em-4 has run, below.
                var groundBands = bands.Where(b =>
                    b.Layer.Kind == StackupKind.Conductor && b.Layer.IsGroundReference).ToList();
                if (groundBands.Count > 0) { groundShapes.Add((s, groundBands)); continue; }
            }

            if (viaBinding.TryGetValue(s.Layer, out var regionEntry))
            { regionViaShapes.Add((s, regionEntry)); continue; }

            if (filmBinding.TryGetValue(s.Layer, out var filmBand)) { filmShapes.Add((s, filmBand)); continue; }

            // MIM-11 — read, not ignored. It bound to no conductor and no via because a mask is
            // neither; it still decided whether a layer of the medium is present.
            if (onAMask || onAnOpening) continue;
            // BRG — a bridge mask is read the same way: it says where a conductor is lifted (SplitBridges).
            if (bridgeMaskLayers.Contains(s.Layer)) continue;

            ignoredOther++;
            ignoredLayers[s.Layer] = ignoredLayers.GetValueOrDefault(s.Layer) || s is not PathShape { Width: <= 0 };
        }

        // A via on a drawing layer several entries share is the one landing on metal at both its ends with the shortest
        // span (ViaLanding) — the same choice the connectivity behind DRC and LVS makes, read off the same metal.
        var viaMetal = conductorShapes.Select(c => (c.Shape, c.Band.Layer))
            .Concat(groundShapes.SelectMany(g => g.Bands.Select(b => (g.Shape, b.Layer)))).ToList();
        viaShapes = ViaLanding.Rebind(viaShapes, viaMetal, tech, l => l.Plated != false);
        regionViaShapes = ViaLanding.Rebind(regionViaShapes, viaMetal, tech, l => l.Plated != false);

        // EM-TFR — clipped where metal covers it, and joined to its level's outline: every question the
        // run asks about the outline (the mesh's sizing, a port's feed, what is connected) is about both.
        var bandByIndex = filmShapes.Select(f => f.Band).DistinctBy(b => b.Index).ToDictionary(b => b.Index);
        var clipped = ClipFilmsToMetal([.. filmShapes.Select(f => (f.Shape, f.Band.Index))],
                                       [.. conductorShapes.Select(c => (c.Shape, c.Band.Index))], tech, out int filmsCovered);
        if (filmsCovered > 0) notes.Add(FilmsCoveredNote(filmsCovered));
        if (shapes.Count(BoardShape.IsPackageOpening) is > 0 and var milled)
            notes.Add(EmFinding.Warn($"{milled} package opening(s) are milled through this board, and a planar run cannot represent one: its " +
                                     "laminate and planes reach across the hole. Draw the region to leave the package out, or solve it in 3D."));
        var filmPieces = clipped.Select(c => (c.Shape, Band: bandByIndex[c.Level])).ToList();
        foreach (var (shape, band) in filmPieces) conductorShapes.Add((shape, band));

        if (conductorShapes.Count == 0)
            // "Bind the layer to a conductor entry" is exactly wrong when the layer IS bound and the
            // conductor it is bound to is a GROUND-designated one — the advice sends the user to
            // re-do something already done. That case is reachable on any stackup with more than one
            // plane (a 4-layer board where the only artwork so far is an inner pour), so it is named
            // separately. User-reported, 2026-08-30.
            return PlanarExtractionResult.No(
                groundShapes.Count > 0
                    ? $"This EM setup's geometry is entirely on ground-designated conductor layers of " +
                      $"technology '{tech.Name}' ({groundShapes.Count} shape(s)), so there is no " +
                      "signal conductor to solve for. A " +
                      "ground plane is not meshed — it is the laterally infinite return the Green's " +
                      "function handles analytically — so a run needs at least one shape on a " +
                      "conductor that is NOT marked as a ground reference. Draw the trace, or untick " +
                      "\"Ground reference\" on the conductor this artwork belongs to."
                    : $"This EM setup is pointed at geometry with nothing on a layer bound to a signal " +
                      $"conductor entry in technology '{tech.Name}'. Draw the artwork on a conductor " +
                      "layer, or bind the layer it is on to a conductor entry in the technology " +
                      "editor's Stackup tab.",
                notes);

        // ── L9d/D5 — WHICH LEVELS, bottom-to-top, and it is N or a refusal ───────────────────
        //
        // Through L8 this block picked exactly ONE level and refused every other case, because the
        // Green's function had one. It now selects a SET: the names the .cem gives, else the single
        // name R-em-4b's older field gives, else every signal conductor that actually carries
        // artwork — less, in that last case, whatever the incidental-metal check below discards.
        // Ordered bottom-to-top because R-via-5 and R-msh-2 both index by that order.
        var signalBands = conductorShapes.Select(c => c.Band).Distinct().OrderBy(b => b.SheetM).ToList();

        // ── WHICH LEVELS THE PORTS CAN REACH — not the level set, a REACHABILITY oracle ──────
        //
        // A level is reachable when a port sits on it, or when a DRAWN via joins it to one that is.
        // This is deliberately NOT used as the level set, and the reason is worth stating because it
        // is the obvious design and it is wrong: a MIM capacitor's bottom plate is coupled to its top
        // plate by the capacitor dielectric and by nothing else — no port, no via — so seeding the
        // levels from the ports would silently drop half of every capacitor in the acceptance
        // fixtures. A parasitic stacked patch, a broadside-coupled pair and a floating shield are the
        // same shape. Field coupling is exactly what a full-wave kernel is FOR; a rule that can only
        // follow metal cannot be the one that decides what gets meshed.
        //
        // What it IS used for is one narrow question, below: whether the lowest level — the one that
        // sets the return plane for the entire run — is part of the structure or incidental metal.
        var portReach = LevelsThePortsReach(
            shapes, binding, viaShapes.Select(v => v.Entry).Concat(regionViaShapes.Select(v => v.Entry)),
            signalBands, out int portsSeen, out int portsUnresolved);

        List<Band> levels;
        var incidental = new List<Band>();
        if (settings.AnalysisLevelNames is { Length: > 0 } wantedLevels)
        {
            levels = [];
            foreach (string name in wantedLevels)
            {
                var band = stack.FirstOrDefault(b =>
                    b.Layer.Kind == StackupKind.Conductor &&
                    string.Equals(b.Layer.Name, name, StringComparison.Ordinal));
                if (band is null)
                    return PlanarExtractionResult.No(
                        $"This EM setup names '{name}' as one of its analysis levels, but technology " +
                        $"'{tech.Name}' has no conductor stackup layer with that name.", notes);
                if (band.Layer.IsGroundReference)
                    return PlanarExtractionResult.No(
                        $"This EM setup names '{name}' as an analysis level, but that conductor is " +
                        "marked as a GROUND REFERENCE in the technology. The ground plane is the " +
                        "laterally infinite plane the Green's function handles analytically — it is " +
                        "not meshed, and a finite ground pour is not built. Name a signal conductor.",
                        notes);
                if (!levels.Any(b => b.Index == band.Index)) levels.Add(band);
            }
            levels = [.. levels.OrderBy(b => b.SheetM)];
        }
        else if (settings.SignalStackupLayerName is { Length: > 0 } wanted)
        {
            var named = stack.FirstOrDefault(b =>
                b.Layer.Kind == StackupKind.Conductor &&
                string.Equals(b.Layer.Name, wanted, StringComparison.Ordinal));
            if (named is null)
                return PlanarExtractionResult.No(
                    $"This EM setup names '{wanted}' as its signal conductor, but technology " +
                    $"'{tech.Name}' has no conductor stackup layer with that name.", notes);
            levels = [named];
        }
        else
        {
            levels = signalBands;

            // ── INCIDENTAL METAL MUST NOT SET THE RETURN PLANE ────────────────────────────────
            //
            // R-em-4 asks for the highest designated ground below the LOWEST level, so the lowest
            // level alone decides the reference plane for every port in the run. A Gerber import of
            // a 4-layer board brings in the inner-layer annular pads of every through-hole, which is
            // artwork on a signal conductor and therefore a level — and, being the lowest, the one
            // that answers that question. Two 0.485 mm rings nobody drew on purpose then pushed the
            // return plane past the real ground plane to the bottom of the board: a patch antenna
            // was solved over 1.67 mm of FR-4 instead of 0.3 mm, with its actual ground plane
            // absorbed into the dielectric as substrate. Nothing said so. User-reported, 2026-09-10.
            //
            // The test is BOTH halves and neither alone would do. A level no port reaches may be
            // perfectly real (that MIM plate), so unreachability cannot condemn it; and a level that
            // moves the return plane may be exactly what the user drew, so movement cannot either.
            // Only the conjunction — unreachable AND it drags the reference plane below a nearer
            // designated ground — describes metal that is in the way rather than in the structure.
            //
            // Iterative, because an import that left one such layer commonly left two.
            if (portReach.Count > 0)
            {
                while (levels.Count > 1 && !portReach.Contains(levels[0].Index))
                {
                    var asIs    = HighestGroundBelow(stack, levels[0].SheetM);
                    var without = HighestGroundBelow(stack, levels[1].SheetM);
                    if (without is null || (asIs is not null && without.TopM <= asIs.TopM)) break;

                    incidental.Add(levels[0]);
                    levels = [.. levels.Skip(1)];
                }
            }

            // Ports exist but none of them named a signal conductor, so the check above could not
            // run at all. Saying which is the difference between "nothing was wrong" and "your ports
            // could not be read" — a port label whose own drawing layer is not bound to a conductor
            // entry is the shape this takes in practice.
            else if (portsSeen > 0 && portsUnresolved == portsSeen)
                notes.Add($"{portsSeen} port label(s) are present but none of them resolves to a " +
                          "signal conductor layer, so this run could not check whether the conductor " +
                          "setting its return plane is one you are feeding. Place each port on the " +
                          "conductor it feeds, or list the analysis levels explicitly.");
        }

        // R-tfrv-2 — an unanalysed film level is an open circuit, which reaches the solver as a smooth and plausible
        // answer. So a drawn film's level is always in the run, and a list that leaves one out is refused by name.
        foreach (var filmLevel in filmPieces.Select(p => p.Band).Where(b => ResistiveFilms.IsFilmLevel(b.Layer))
                                            .DistinctBy(b => b.Index).ToList())
        {
            if (levels.Any(b => b.Index == filmLevel.Index)) continue;
            if (settings.AnalysisLevelNames is { Length: > 0 })
                return PlanarExtractionResult.No(
                    $"This EM setup's analysis levels leave out '{filmLevel.Layer.Name}', and a resistive film is drawn on " +
                    "that level. Without it the film is an open circuit. Add it to the setup's analysis levels, or " +
                    "clear the list.", notes);
            incidental.RemoveAll(b => b.Index == filmLevel.Index);
            levels = [.. levels.Append(filmLevel).OrderBy(b => b.SheetM)];
            notes.Add($"'{filmLevel.Layer.Name}' joined this run's analysis levels because a resistive film is drawn on " +
                      "it. Without it the film would be an open circuit.");
        }

        if (incidental.Count > 0)
            notes.Add(
                $"{string.Join(", ", incidental.Select(b => $"'{b.Layer.Name}'"))} " +
                $"{(incidental.Count == 1 ? "carries artwork but no port reaches it, and it sits" : "carry artwork but no port reaches them, and they sit")} " +
                $"BELOW everything that is fed — so including " +
                $"{(incidental.Count == 1 ? "it" : "them")} would have put the return plane on a " +
                $"conductor further down the stackup than " +
                $"'{HighestGroundBelow(stack, levels[0].SheetM)?.Layer.Name ?? "the stack's own boundary"}', " +
                $"which is the plane under the metal being fed. " +
                $"{(incidental.Count == 1 ? "It was" : "They were")} left out of this run and " +
                $"{(incidental.Count == 1 ? "its shapes are" : "their shapes are")} not meshed. " +
                "That is what is wanted for the inner-layer pads a board import brings in with every " +
                "through-hole; it is NOT what is wanted for a real conductor on a lower level, which " +
                "you can put back by ticking it in this EM setup's analysis levels.");

        // Artwork on a signal layer the analysis does not include is DROPPED, and said so — a shape
        // that silently vanishes from a full-wave solve is the failure this note exists to prevent.
        //
        // The SENTENCE depends on who chose, and that distinction is the whole point of the note. "…
        // are NOT in this EM setup's analysis levels … add them to the setup's level list" is true
        // and useful when the user typed the list; said of a set the EXTRACTOR derived from the
        // ports, it blames the user for a decision they never made and sends them looking for a
        // setting that is empty. Name the rule that dropped them instead, and the one thing that
        // overrides it.
        var levelIndices = levels.Select(b => b.Index).ToHashSet();
        var incidentalIdx = incidental.Select(b => b.Index).ToHashSet();
        var dropped      = signalBands
            .Where(b => !levelIndices.Contains(b.Index) && !incidentalIdx.Contains(b.Index))
            .ToList();
        string levelList = string.Join(", ", levels.Select(b => $"'{b.Layer.Name}'"));
        //
        // EM-SEV R-emsev-1: a WARNING. Artwork that is drawn and not solved is the definition of
        // "the answer is not what was drawn", and it is the single line that would have told the
        // designer of the MIM capacitor what had happened to it.
        if (dropped.Count > 0)
            notes.Add(EmFinding.Warn(
                      $"{dropped.Count} signal conductor layer(s) carry artwork but are NOT in this " +
                      $"EM setup's analysis levels ({levelList}): " +
                      $"{string.Join(", ", dropped.Select(b => $"'{b.Layer.Name}'"))}. " +
                      "Their shapes are not meshed and contribute nothing to the answer. Add them to " +
                      "the setup's level list if they are part of the structure."));

        // ── MIM-7 — a PATTERNED dielectric enters the medium only when its plate is analysed ──
        //
        // Everything above decided WHICH LEVELS; that is also the honest per-run answer to "does
        // this run contain capacitors?", so it is the first point at which a tie can be resolved.
        // Deactivating one changes z arithmetic (a material becomes air, and the conductor beneath
        // gives its sheet back to the bottom of its band), so the stack is REBUILT rather than
        // patched, and every band already in hand is re-resolved by its stackup index.
        var analysed = levels.Select(b => b.Layer.Name).ToHashSet(StringComparer.Ordinal);
        // EM-SEV R-emsev-3 — the extractor knows BOTH halves, so the finding can be split on the
        // one that matters: `analysed` is what this run solves, `signalBands` is what the layout
        // actually draws on. A plate with no artwork is MIM-7's own case and stays a note; a plate
        // that is drawn and excluded is a capacitor missing from the answer.
        var drawnOn = signalBands.Select(b => b.Layer.Name).ToHashSet(StringComparer.Ordinal);
        // MIM-11 — the second namespace, and the films that came out PRESENT. A mask tie asks a
        // question about DRAWN ARTWORK rather than about this run's level list, which is why it is
        // answered from `maskShapes` and not from `analysed`.
        var maskDrawn = maskShapes.Select(m => m.Mask).ToHashSet(StringComparer.Ordinal);
        var carriedFilms = new List<CarriedFilm>();
        var effectiveStackup = PatternedDielectric.Deactivate(
            tech.Stackup, analysed.Contains, revertSheetSurface: true, notes, drawnOn.Contains,
            new PatternedFilmMask(tech.Layers, maskDrawn.Contains), carriedFilms);
        if (effectiveStackup is not null)
        {
            stack  = BuildStack(effectiveStackup);
            levels = [.. levels.Select(b => stack.First(x => x.Index == b.Index)).OrderBy(b => b.SheetM)];
            // `conductorShapes` keeps its OLD bands on purpose: everything downstream matches them
            // by `Band.Index`, which is the stackup position and is unchanged by the rebuild.
        }

        // ── RP-3 — A RETURN PLANE ABOVE THE LEVELS: SOLVE THE STACK UPSIDE DOWN ──────────────
        //
        // R-em-4 asks for a ground-designated conductor BELOW the lowest level, and that is not a
        // preference — the layered Green's function terminates on ONE laterally infinite plane and
        // every meshed level lives above it. A trace on the BOTTOM conductor of a board whose ground
        // plane is an inner layer breaks that rule while being an entirely ordinary structure, and
        // until this block the only answers were a fallback to `Stackup.Bottom = Ground` (a plane
        // further away than the real one, reported as a note and wrong by the ratio of the two
        // heights) or a refusal when the level sat on that boundary and the slab came out zero.
        //
        // Neither is necessary. Reflecting a structure in a horizontal plane is an EXACT symmetry of
        // an isotropic medium — the artwork's x and y are untouched, every material and every
        // thickness is what it was, and the s-parameters of the mirrored structure are the
        // s-parameters of the original. Flipping the stack puts the plane where the kernel needs it
        // and solves the problem the user actually drew. User-reported, 2026-09-12: the alternative
        // was hand-authoring a second `.ctech` whose stackup is typed in backwards, which is a copy
        // of the process data that nothing keeps in step with the original.
        //
        // WHAT IS FLIPPED, AND WHAT IS NOT. Only the z ARITHMETIC: each band keeps its stackup
        // `Index`, so every downstream match (`conductorShapes`, `groundShapes`, the via spans, which
        // are resolved by NAME) is untouched, and `Stackup.Layers` itself is never rewritten. The
        // one thing that is deliberately NOT a pure geometric reflection is the analysis SHEET: it
        // stays on the bottom of its own band IN THE FLIPPED FRAME, which is the surface facing the
        // plane, so the modelled height comes out as the substrate thickness — exactly the rule
        // `ConductorSheetSurface`'s own documentation states, applied in the frame being solved.
        //
        // WHEN IT FIRES. Only when the flipped frame resolves a usable plane and the stackup's own
        // orientation does not — or resolves only the `Stackup.Bottom` boundary where the flip finds
        // a conductor the technology actually designates. An ordinary microstrip run reaches none of
        // this and is bit-identical. A plane sitting BETWEEN the levels is not helped by a flip and
        // is not one problem: through an unbroken plane the two halves are decoupled, and the note
        // further down says so.
        bool flipped = false;
        double flipDatumM = stack[^1].TopM;
        var bottomBoundary = tech.Stackup.Bottom;

        bool directOk = ResolvesAUsablePlane(
            stack, levels, bottomBoundary, settings, out bool directDesignated);
        if (!directOk || !directDesignated)
        {
            var mirroredStack  = MirrorStack(stack, flipDatumM);
            var mirroredLevels = (List<Band>)
                [.. levels.Select(b => mirroredStack.First(x => x.Index == b.Index)).OrderBy(b => b.SheetM)];

            if (ResolvesAUsablePlane(mirroredStack, mirroredLevels, tech.Stackup.Top, settings,
                                     out bool mirroredDesignated)
                && (!directOk || mirroredDesignated))
            {
                // MIM-6/MIM-7 are the one thing a flip cannot carry, and a silently wrong capacitor
                // is worse than the fallback this block replaces. `SheetAt` names a surface of a
                // band and `PresentWithLayer` ties a film to the plate ABOVE it; both are written in
                // the stackup's own orientation, and reflecting them is a modelling decision this
                // has no measurement to make. Say so rather than flip, and rather than stay silent.
                var blockers = stack
                    .Where(b => b.Layer.SheetAt is not null || b.Layer.PresentWithLayer is { Length: > 0 })
                    .Select(b => $"'{b.Layer.Name}'")
                    .ToList();

                if (blockers.Count > 0)
                    notes.Add(EmFinding.Warn(
                        $"The analysis levels ({levelList}) sit BELOW every plane they could " +
                        "return through, which this run would normally solve by mirroring the whole " +
                        $"stack — but {string.Join(", ", blockers)} " +
                        $"{(blockers.Count == 1 ? "carries a reference-surface or patterned-film tie" : "carry reference-surface or patterned-film ties")} " +
                        "written in the stackup's own orientation, and reflecting those is a " +
                        "modelling decision rather than an arithmetic one. The stack was left as " +
                        "authored, so the note below applies and the plane it names is not the one " +
                        "this structure is referenced to."));
                else
                {
                    string wouldHave = directOk
                        ? "fallen back to the Stackup.Bottom = Ground boundary at the bottom of the " +
                          "stack, which is further away than the plane this structure is actually " +
                          "referenced to and reads as a higher impedance"
                        : "been refused for having no usable plane beneath its levels";

                    stack  = mirroredStack;
                    levels = mirroredLevels;
                    bottomBoundary = tech.Stackup.Top;
                    flipped = true;

                    notes.Insert(0,
                        "THIS RUN IS SOLVED WITH THE STACKUP FLIPPED. The analysis levels " +
                        $"({levelList}) sit BELOW the conductor they return through in technology " +
                        $"'{tech.Name}', and the layered Green's function terminates on one laterally " +
                        "infinite plane BENEATH every meshed level — so in the stackup's own " +
                        $"orientation the run would have {wouldHave}. Reflecting the whole stack in a " +
                        "horizontal plane is an EXACT symmetry of an isotropic medium: the same " +
                        "structure, the same s-parameters, with the plane where the kernel needs it. " +
                        "Nothing was written and nothing else moved — the technology, the layout and " +
                        "the artwork's x/y are untouched, and this applies to this run alone. " +
                        "EVERY HEIGHT BELOW IS MEASURED IN THE FLIPPED STACK: downward from the TOP " +
                        $"surface of the stackup as the technology lists it, over a stack " +
                        $"{flipDatumM * 1e6:G4} µm thick. Subtract a height from that total to read it " +
                        "against the Stackup tab.");
                }
            }
        }

        var signal = levels[0];       // the LOWEST level — the one the slab's top surface is

        // ── R-em-4: ground is the TOP SURFACE of the highest ground-designated conductor below ──
        //
        // MIM-6: this is R-em-4's own rule and is NOT `SheetAt`. A ground plane is not a meshed
        // level with a sheet to place — it is the boundary the Green's function terminates on, and
        // the boundary is the metal's top surface whatever a ground entry's `SheetAt` says. Do not
        // "unify" the two: reading `SheetAt` here would let a stray Bottom on a ground entry drop
        // the reference plane by a metal thickness on every technology that carries one.
        var inferredGround = HighestGroundBelow(stack, signal.SheetM);
        var groundBand     = inferredGround;
        bool overridden    = false;

        // ── RP-1: THE .cem MAY NAME THE RETURN PLANE, AND THEN IT MUST SAY SO ─────────────────
        //
        // R-em-4 above is the right rule and stays the default — every document written before this
        // field, and every one that leaves it empty, takes the inferred path bit for bit. What it
        // cannot express is a per-RUN answer, and there are two ordinary situations that need one:
        // a board with two designated planes below the structure whose trace is genuinely
        // referenced to the LOWER of them (an intentionally-voided inner plane), and the routine
        // "what if" of comparing one structure against two references. The only other way to say
        // either is to un-tick a plane's "Ground reference" in the TECHNOLOGY — which is shared by
        // every design that uses it, and which also turns that plane into meshed signal metal
        // everywhere.
        //
        // **This is not the remedy for a bad level set** and must never be used as one. The
        // 2026-09-10 report that inner-layer via pads dragged the return plane to the bottom of a
        // board was a LEVEL-selection defect and is fixed in the incidental trim above; an override
        // that papered over it would leave the levels just as wrong and hide the evidence.
        //
        // The refusals below are the substance: an override that quietly produces a
        // different-looking answer is exactly the failure this whole area is written against.
        if (settings.GroundStackupLayerName is { Length: > 0 } wantedGround)
        {
            var named = stack.FirstOrDefault(b =>
                b.Layer.Kind == StackupKind.Conductor &&
                string.Equals(b.Layer.Name, wantedGround, StringComparison.Ordinal));

            // R-rp1-2 — the same shape SignalStackupLayerName's own refusal uses: name the setting,
            // name the technology. A missing name is a typo or a technology that has moved on, and
            // silently falling back to R-em-4 would answer a question nobody asked.
            if (named is null)
                return PlanarExtractionResult.No(
                    $"This EM setup names '{wantedGround}' as its return plane, but technology " +
                    $"'{tech.Name}' has no conductor stackup layer with that name. Name one of " +
                    $"{ConductorList(stack)}, or clear the setting to let the run resolve the " +
                    "return plane from the technology's own ground designations.", notes);

            // R-rp1-4, the half that is a REFUSAL rather than a note. A conductor cannot be both the
            // meshed metal and the laterally infinite plane that metal returns to — one is unknowns
            // in the matrix, the other is the boundary the Green's function terminates on, and there
            // is no reading of "both" that the kernel could act on.
            if (levels.Any(b => b.Index == named.Index))
                return PlanarExtractionResult.No(
                    $"This EM setup names '{named.Layer.Name}' as its return plane, but that " +
                    "conductor is also one of its analysis levels. It cannot be both: an analysis " +
                    "level is meshed metal carrying unknowns, and the return plane is the laterally " +
                    "infinite boundary that metal returns to. Either untick it in this setup's " +
                    "analysis levels, or name a different conductor as the return plane.", notes);

            // R-rp1-3 — R-em-4's own physics, not a limitation of the override: a port returns
            // through a plane BENEATH the conductor it feeds, so a plane at or above the lowest
            // level leaves a slab of zero or negative height. Say which level and BOTH heights: the
            // user is looking at a stackup table and cannot see the analysis levels from there.
            if (named.TopM >= signal.SheetM - 1e-15)
                return PlanarExtractionResult.No(
                    $"This EM setup names '{named.Layer.Name}' as its return plane, but its top " +
                    $"surface is at {named.TopM * 1e6:G4} µm, which is NOT below the lowest analysis " +
                    $"level '{signal.Layer.Name}' at {signal.SheetM * 1e6:G4} µm. A " +
                    "return plane must lie BENEATH the conductor it feeds, or there is no dielectric " +
                    $"slab between them to solve on. Name a conductor below {signal.SheetM * 1e6:G4} " +
                    $"µm, or restrict this setup's analysis levels to conductors above " +
                    $"'{named.Layer.Name}'.", notes);

            groundBand = named;
            overridden = true;

            // R-rp1-4, the note. Accepting a conductor the technology does not designate is the
            // POINT of the field — but the `.ctech` and the run then disagree with nothing on screen
            // to say which won, and the run wins. Say so, here, where the answer is stated.
            if (!named.Layer.IsGroundReference)
                notes.Add(
                    $"'{named.Layer.Name}' is NOT marked as a ground reference in technology " +
                    $"'{tech.Name}', but this EM setup names it as the return plane, so this run " +
                    "overrides the technology and terminates on it anyway. It is modelled as a " +
                    "laterally infinite plane and its own artwork, if any, is not meshed — its own " +
                    "metal is carried, and the note below says with what. That override applies to " +
                    "this run only; the technology is unchanged.");
        }

        // CL7 — the medium's floor, decided HERE because this is where the return plane is settled
        // and because the note below has to say what it is. Both medium-building sites read it.
        var floor = FloorFor(groundBand);

        double groundTopM;
        if (groundBand is not null)
        {
            groundTopM = groundBand.TopM;

            // ── SAY WHICH CONDUCTOR THE RETURN PATH IS ──────────────────────────────────────────
            //
            // R-em-4's rule is a 2%-scale trap (this file's own header records it costing the Tier A
            // oracle when the boundary condition was taken literally instead of the designated
            // conductor), and on a stackup with several metal layers "the highest ground-designated
            // conductor BELOW the signal" is not something a user can read off the panel — every
            // port's negative terminal is this one plane and there is no per-port control for it.
            //
            // It was reported only in the FALLBACK case below, which is the case where the answer is
            // least likely to be what anyone wanted. The normal case said nothing at all: the
            // panel's own "Ground reference" row is bound to the CROSS-SECTION readback, which a
            // full-wave run does not produce.
            //
            // R-rp1-5: and it must READ DIFFERENTLY when the `.cem` chose. This note is the only
            // place the return plane is visible at all, so a run whose plane came from the document
            // rather than from R-em-4 has to say so here or the two are indistinguishable — which
            // would make the override precisely the silent-different-answer this note prevents.
            // Both spellings keep naming the HEIGHT, which is the number the 2%-scale trap is in.
            // ── RP-2b/R-rp2b-8 — "EVERY PORT" IS NO LONGER TRUE, AND THE NOTE MAY NOT SAY IT IS ──
            //
            // Both spellings below used to finish "That plane is the negative terminal of every port
            // in this run and is not selectable per port." RP-2a made that sentence false: a port
            // may name a DRAWN conductor as its return, and is then two cuts driven against each
            // other with the plane nowhere in its loop.
            //
            // The plane is still named once, with its height, because it is still the medium's own
            // boundary condition and still the return for every port that did not say otherwise —
            // the 2%-scale trap this note exists for is unchanged. What changes is only the clause
            // that claimed exclusivity, and it changes ONLY when a port actually says otherwise: a
            // run where every port is ground-referenced reads character for character as it did.
            //
            // The differing ports are named from their own LABELS rather than by port number on
            // purpose. Numbering is EmPortExtraction's (a label whose text names no number is
            // auto-numbered in document order), and re-deriving it here would be a second copy of
            // that ordering, free to drift from the one the s-matrix is indexed by. The label text
            // is what the user sees on the canvas, and the CONDUCTOR each return landed on is named
            // by that port's own note, which is the only place it is actually known.
            var referenced = shapes
                .OfType<LabelShape>()
                .Where(l => l is { IsPort: true, PortReference: not null })
                .Select(l => l.Text is { Length: > 0 } t ? $"'{t}'" : "an unnamed port")
                .ToList();

            // The OPENER is scoped too. Leaving "Every port returns through 'X'" standing and
            // correcting it two sentences later would be a note whose first sentence is false, which
            // is the same defect one clause down.
            string opener = referenced.Count == 0
                ? "Every port returns through"
                : "Every port that does not name its own return conductor returns through";

            string planeClause = referenced.Count == 0
                ? "That plane is the negative terminal of every port in this run and is not " +
                  "selectable per port; it is modelled as laterally infinite."
                : "That plane is modelled as laterally infinite. " +
                  $"{string.Join(", ", referenced)} " +
                  $"{(referenced.Count == 1 ? "names its own return conductor" : "name their own return conductors")} " +
                  $"instead, so {(referenced.Count == 1 ? "it returns" : "they return")} through " +
                  "drawn, meshed metal rather than through this plane — each port's own note below " +
                  "says which conductor its return terminal landed on.";

            notes.Add(overridden
                ? $"{opener} '{groundBand.Layer.Name}' at " +
                  $"{groundBand.TopM * 1e6:G4} µm, because THIS EM SETUP names it as the return " +
                  $"plane — {InferredWouldHaveBeen(inferredGround, bottomBoundary, stack)}. The signal level " +
                  $"sits at {signal.SheetM * 1e6:G4} µm. " + planeClause + " Clear this setup's " +
                  "return plane to go back to the automatic choice."
                : $"{opener} '{groundBand.Layer.Name}', the ground-designated " +
                  $"conductor at {groundBand.TopM * 1e6:G4} µm — the highest one below the " +
                  $"signal level at {signal.SheetM * 1e6:G4} µm. " + planeClause + " To return " +
                  "through a different conductor, designate that one as the ground reference in " +
                  "the technology editor, or name it as this EM setup's own return plane to " +
                  "override the choice for this run alone.");

            // ── CL7 — SAY WHAT THE PLANE IS MADE OF, BECAUSE IT IS NOW IN THE ANSWER ─────────
            //
            // Until CL7 the plane was a perfect conductor and there was nothing to report: its metal
            // was not in the physics, and `src/Engine/Mom/CLAUDE.md` carried the omission as a stated
            // limit with its measured size. It IS in the physics now — worth 21.1% of the conductor
            // term on FR-4, ~11% on the MMIC starter and 25.0% on a low-loss laminate — and the two
            // states are not distinguishable from any published number, so this note is the only
            // place a run says which it is in. A layer with no σ is a legitimate thing to have (it is
            // what every technology written before conductivity mattered has) and gets the PERFECT
            // plane, bit for bit; what it must not do is get it silently.
            notes.Add(floor.Kind == TerminationKind.SurfaceImpedance
                ? $"The return plane's own metal is in this solve: '{groundBand.Layer.Name}' is a " +
                  $"laterally infinite conductor of σ = {groundBand.Layer.SigmaSm:G4} S/m and " +
                  $"{(groundBand.TopM - groundBand.BottomM) * 1e6:G4} µm thickness, entered as a " +
                  "surface impedance on the boundary the Green's function terminates on. It is still " +
                  "not meshed and adds no unknowns. On an ordinary microstrip the plane is of order a " +
                  "fifth to a quarter of the total conductor loss, so a run with it and a run without " +
                  "it differ by a real amount in α and in the published |S₂₁|."
                : $"'{groundBand.Layer.Name}' has no conductivity set in technology '{tech.Name}', so " +
                  "the return plane is a PERFECT conductor in this solve and contributes no loss of " +
                  "its own. The signal metal's loss is unaffected. On an ordinary microstrip the " +
                  "plane is worth of order a fifth to a quarter of the total conductor loss, so this " +
                  "run's α is that much low; set that layer's σ in the technology editor's Stackup " +
                  "tab to carry it.");

            // An opening cut in the plane under a line (its Cutout, or one drawn) is not in the medium, and the answer reads as ordinary.
            if (OverAnOpening(shapes, levels, groundBand, tech))
                notes.Add(EmFinding.Warn($"A line runs over an opening in '{groundBand.Layer.Name}', and this run takes that plane as unbroken. " +
                                         "Solve the layout in a 3D view to have the opening in the answer."));

            // ── A GROUND PLANE SKIPPED OVER IS NOT A GROUND PLANE — IT IS SUBSTRATE ───────────
            //
            // R-em-4 asks for the highest designated ground BELOW THE LOWEST LEVEL, so a designated
            // plane sitting between the levels cannot be chosen and is not otherwise mentioned. What
            // then happens to it is worse than being ignored: BuildMediumStack absorbs any conductor
            // band that is not a level into a NEIGHBOURING DIELECTRIC, so the plane leaves the
            // physics entirely — 18 µm of copper becomes 18 µm of FR-4 — and the run reports a
            // perfectly ordinary result for a structure referenced to a plane four times further
            // away than the real one. Every part of that is silent today.
            //
            // A note rather than a refusal, and deliberately: with levels seeded from the ports this
            // is reachable only when someone listed the levels themselves, and a plane with a large
            // enough opening under the structure is a thing a user may legitimately mean to skip.
            // It states what happens to the plane, not merely that it was not used.
            var skipped = stack
                .Where(b => b.Layer.Kind == StackupKind.Conductor && b.Layer.IsGroundReference &&
                            b.TopM > groundBand.TopM + 1e-15 && b.BottomM < levels[^1].SheetM - 1e-15)
                .OrderBy(b => b.TopM)
                .ToList();
            if (skipped.Count > 0)
                notes.Add(EmFinding.Warn(
                    $"{string.Join(", ", skipped.Select(b => $"'{b.Layer.Name}'"))} " +
                    $"{(skipped.Count == 1 ? "is a ground-designated conductor" : "are ground-designated conductors")} " +
                    $"lying BETWEEN the analysis levels and the return plane chosen above. A return " +
                    "plane must sit beneath the conductor it feeds, and this one does not, so it was " +
                    "passed over — and a conductor that is neither a level nor the return plane is " +
                    "absorbed into the surrounding dielectric, which means it is not in this solve at " +
                    "ALL: its metal is modelled as substrate. If the structure is referenced to it, " +
                    "the answer will be wrong by the ratio of the two heights and will not look it. " +
                    "Restrict this EM setup's analysis levels to the conductors above that plane, or " +
                    "untick its \"Ground reference\" in the technology editor so it is meshed as " +
                    "ordinary metal."));
        }
        else if (bottomBoundary == BoundaryCondition.Ground)
        {
            groundTopM = stack[0].BottomM;

            // `groundBand` is null for TWO different reasons, and saying the wrong one is worse than
            // saying nothing: the query above is "the highest ground-designated conductor BELOW this
            // signal level", so it also comes back empty on a stackup that HAS a designated ground
            // sitting ABOVE the signal. On every 2-layer technology the two coincide (the only
            // candidate is the bottom conductor), which is why the message could say "none is marked"
            // unconditionally and be right — until the first technology with an INNER ground plane,
            // where a trace on a lower layer was told its technology designates no ground at all
            // while the Stackup tab plainly showed one ticked. User-reported, 2026-08-30.
            var above = stack
                .Where(b => b.Layer.Kind == StackupKind.Conductor && b.Layer.IsGroundReference)
                .OrderBy(b => b.TopM)
                .ToList();

            // ── RP-3 — SAY WHY THE FLIP DID NOT RESCUE THIS ONE ─────────────────────────────
            //
            // Reaching this note at all now means the mirrored frame could not resolve a plane
            // either, and there is one shape that accounts for nearly every instance of it: the
            // designated plane lies BETWEEN the analysis levels. No orientation of the stack puts a
            // mid-stack plane beneath all of them, and the reason is not a limitation of the
            // kernel — through an unbroken plane the metal above and the metal below are two
            // decoupled structures. The remedy is therefore about the LEVEL SET and not about the
            // technology, and "designate a conductor below this level as a ground reference" (the
            // advice that stood here alone) sends the user to edit a stackup that is already right.
            //
            // A Gerber import is how this arrives in practice: it brings in the artwork of every
            // copper layer, so both outer layers become levels with the plane sandwiched between
            // them, and neither the ports nor the structure asked for that.
            var between = above.Where(b => b.BottomM < levels[^1].SheetM - 1e-15).ToList();
            string betweenLevels = between.Count > 0
                ? $"{string.Join(", ", between.Select(b => $"'{b.Layer.Name}'"))} " +
                  $"{(between.Count == 1 ? "lies" : "lie")} BETWEEN this run's analysis levels " +
                  $"({levelList}), so no orientation of the stack puts " +
                  $"{(between.Count == 1 ? "it" : "them")} beneath all of them — and that is not a " +
                  "limitation of the kernel: through an unbroken plane the metal above and the metal " +
                  "below are two decoupled structures, not one problem. Restrict this EM setup's " +
                  "analysis levels to the conductors on ONE side of it. With only the levels ABOVE " +
                  "it, it becomes this run's return plane; with only the levels BELOW it, the run is " +
                  "solved with the stack mirrored and it becomes the return plane that way."
                : "Either designate a conductor below this level as a ground reference, or run this " +
                  "level's structure against the plane it is actually referenced to.";

            notes.Add(above.Count == 0
                ? $"No conductor layer in technology '{tech.Name}' is marked as a ground reference, so " +
                  "the ground plane was taken from Stackup.Bottom = Ground at the bottom of the stack. " +
                  "Mark the return-path conductor as a ground reference in the technology editor to " +
                  "place it exactly."
                : $"The signal level '{signal.Layer.Name}' is BELOW every ground-designated conductor " +
                  $"in technology '{tech.Name}' ({string.Join(", ", above.Select(b => $"'{b.Layer.Name}'"))}), " +
                  "so none of them can be its return path — a port returns through a plane BENEATH the " +
                  "conductor it feeds. The ground plane was taken from Stackup.Bottom = Ground at the " +
                  "bottom of the stack instead, which is further away than the technology's own plane " +
                  "and will read as a higher impedance. " + betweenLevels);
        }
        else
        {
            return PlanarExtractionResult.No(UngroundedRefusal(tech, signal, stack), notes);
        }

        // ── The slab: the dielectric between ground and the LOWEST level ──────────────────────
        double slabHeight = signal.SheetM - groundTopM;
        if (!(slabHeight > 0))
        {
            // "Check the stackup order" is the right advice only when the order really is wrong. The
            // commoner way to arrive here is a correctly-ordered board whose BOTTOM conductor is
            // being treated as the signal: it sits on the Stackup.Bottom = Ground boundary, so the
            // slab has zero height and nothing is misordered at all.
            bool onTheBottomBoundary = ReferenceEquals(signal, stack[0]);
            return PlanarExtractionResult.No(
                $"The signal conductor '{signal.Layer.Name}' sits at or below the ground plane, so " +
                "there is no dielectric slab between them to solve on. " +
                (onTheBottomBoundary
                    ? "It is the bottom conductor of the stackup, resting directly on the " +
                      "Stackup.Bottom = Ground boundary — there is no dielectric beneath it to be a " +
                      "slab. Artwork on the bottom conductor is a ground pour or a backside feature, " +
                      "not a signal level: either mark that conductor as a ground reference (its " +
                      "shapes are then ignored with a note rather than refused), or move the trace to " +
                      "a conductor that has a ground-designated plane beneath it."
                    : "Check the stackup order in the technology editor."), notes);
        }

        var slabBands = stack
            .Where(b => b.Layer.Kind == StackupKind.Dielectric &&
                        b.BottomM >= groundTopM - 1e-15 && b.TopM <= signal.SheetM + 1e-15)
            .ToList();
        if (slabBands.Count == 0)
            return PlanarExtractionResult.No(
                $"There is no dielectric stackup layer between the ground plane and the signal " +
                $"conductor '{signal.Layer.Name}', so the slab this kernel solves on has no material. " +
                "Add the substrate to the stackup in the technology editor.", notes);

        foreach (var b in slabBands)
            if (!(b.Layer.Epsr >= 1))
                return PlanarExtractionResult.No(
                    $"Stackup layer '{b.Layer.Name}' is under the lowest analysis level but has εr = " +
                    $"{b.Layer.Epsr:G4}. Relative permittivity is ≥ 1 — set it in the technology " +
                    "editor's Stackup tab (FR-4 is 4.4, GaAs 12.9).", notes);

        // ── MIM-4 — the STRATIFIED SUB-FEED REGION IS CARRIED, not refused ────────────────────
        //
        // The refusal that stood here said a stratified region under the feed "would renormalise
        // every published s-parameter by the wrong reference", because C_pul came from an image
        // series over ONE grounded slab, and told the user to "merge the layers under the feed".
        // That merge was a change to the physics dressed as a workaround. The medium built below
        // has always carried the real layers; what could not was the de-embedding, and MIM-4's
        // InteriorStaticImages closes it — PlanarSolve solves D7's electrostatics at the port
        // level's own z, in the real stack.
        //
        // The GroundedSlab below is still built, and is now purely a SIZING object: the calibration
        // standards' geometry, the branch-continuation β seed, the accelerated near-radius floor,
        // and the mesh. None of those is the published reference impedance any more. Where the
        // sub-feed region is stratified it is the SERIES-CAPACITANCE equivalent — h/ε_eff =
        // Σ d_i/ε_i, exactly the electrostatic equivalent of the layers in series, which is the
        // right average for every one of those uses and reduces to the single layer's own εᵣ, bit
        // for bit, when there is only one.
        var slabLayer = slabBands[0];
        EmMaterial slabMaterial;
        if (slabBands.Count == 1)
        {
            slabMaterial = new EmMaterial(slabLayer.Layer.Epsr, slabLayer.Layer.TanD,
                                          slabLayer.Layer.Mur <= 0 ? 1.0 : slabLayer.Layer.Mur)
            { SigmaSm = slabLayer.Layer.SigmaSm };
        }
        else
        {
            double invEps = 0, thickness = 0, tanWeighted = 0, muWeighted = 0;
            foreach (var b in slabBands)
            {
                double d = b.TopM - b.BottomM;
                if (!(d > 0)) continue;
                invEps      += d / b.Layer.Epsr;
                tanWeighted += d * b.Layer.TanD;
                muWeighted  += d * (b.Layer.Mur <= 0 ? 1.0 : b.Layer.Mur);
                thickness   += d;
            }
            double epsEff = thickness > 0 && invEps > 0 ? thickness / invEps : slabLayer.Layer.Epsr;
            slabMaterial = new EmMaterial(epsEff,
                                          thickness > 0 ? tanWeighted / thickness : slabLayer.Layer.TanD,
                                          thickness > 0 ? muWeighted / thickness : 1.0)
            {
                // SI-SIG — equal layers of one material merge into one below and leave only the slab, so
                // the slab must carry their σ. Layers that differ always keep the stack, which carries it.
                SigmaSm = slabBands.All(b => b.Layer.SigmaSm == slabLayer.Layer.SigmaSm) ? slabLayer.Layer.SigmaSm : 0,
            };

            var names = string.Join(", ", slabBands.Select(b => $"'{b.Layer.Name}'"));
            notes.Add(
                $"There are {slabBands.Count} dielectric layers between the ground plane and the " +
                $"lowest analysis level '{signal.Layer.Name}' ({names}); all of them are carried into " +
                "the medium at their stated thicknesses, and the de-embedding's C_pul is solved in " +
                $"that medium at the level's own height. εᵣ = {epsEff:G4} — the series-capacitance " +
                "equivalent of those layers — is used only to SIZE the calibration standards, the " +
                "mesh and the phase seed, never as the published reference impedance.");
        }

        // CL7 — the floor, on BOTH spellings of the medium. CL6 put it on GroundedSlab so that a
        // single-level single-dielectric design keeps Dcim.ValidatedRhoOverLambda's own ≤6e-3 tier
        // instead of being re-based onto the general path's ≤1.6e-2 to gain the term.
        var slab = new GroundedSlab(slabHeight, slabMaterial) { Floor = floor };

        // The metal must be ON the slab's top surface — L8a's own refusal, asked here rather than
        // re-derived, so the two cannot drift.
        var host = GroundedSlab.CanHost(1, slabHeight, slabHeight);
        if (!host.Ok)
            return PlanarExtractionResult.No(host.Reason ?? "This stackup is not one the L8 kernel supports.", notes);

        // ── Geometry: DBU -> metres, with NO translation ───────────────────────────────────────
        // The plan-view overlay maps back with a single scalar precisely because nothing is centred
        // here (unlike the cross-section extractor, which centres so truncation is symmetric — a
        // requirement that has no analogue for a bounded piece of artwork). Do not add one.
        double perDbu = 1.0 / (dbuPerMicron * 1e6);

        // ── Overlapping copper on one level is ONE conductor (round-7 field report, 2026-09-24) ──
        //
        // A placed part's footprint pad lying over an imported board's own pad reached the kernel as
        // two polygons. The mesh fills their union, so the port resolved onto the merged metal's
        // true end face — but the feed-lead decision reads ONE polygon's end face and its uniform run
        // (PlanarFeedExtension.TryEndFace/UniformRun), saw the board pad alone as a uniform feed, and
        // grew no lead. The calibration then described a line that is not there and the published
        // S11 was an open circuit. Merged here, once, every per-polygon question downstream asks
        // about the copper.
        //
        // ── …AND SO IS COPPER THAT ONLY TOUCHES (brief PM-1 R-pm1-2) ─────────────────────────────
        //
        // Shapes that share an EDGE are merged too, as the 3D generator's call already does. Imported
        // artwork routinely arrives as pieces drawn edge to edge, and every per-polygon question the
        // mesher asks — narrowness, edge attractors, feed-lead detection, port end faces — was being
        // asked of the PIECES: a T-junction drawn as two trapezoids measured its wedge tip as the
        // narrowest metal on the part and set the whole mesh's pitch from it. A shared edge between
        // two drawn pieces is not a feature of the metal, so this deliberately moves planar answers on
        // artwork drawn that way. Artwork whose shapes neither overlap nor touch is bit-identical.
        // ── BRG — a conductor LIFTED into an air bridge where its bridge mask is drawn ───────────
        //
        // A technology whose top metal bridges over the metal below it (`BridgeWithLayer`) states it
        // with a mask and a clear height. Without this the extractor put that metal at its band
        // everywhere, so every crossing was a film capacitor between the two metals — about ten times
        // what the bridge carries — and a coil's underpass loaded every turn it crossed. Where the mask is drawn the metal is moved onto a level of its own at the
        // stated height, joined to the rest by a post at each place the bridge comes down. Before the
        // merge below, so a post's lip merges into the metal it lands on.
        var bridgeFeet = new List<EmPoint>();
        if (!flipped)
        {
            (conductorShapes, levels) = SplitBridges(conductorShapes, shapes, tech, stack, levels, regionViaShapes,
                                                     bridgeFeet, perDbu, notes);
        }

        conductorShapes = MergeOverlappingCopper(conductorShapes, tech, out int mergedShapes, out int mergedInto);
        if (mergedShapes > 0)
            notes.Add($"{mergedShapes} overlapping or touching conductor shape(s) were merged into {mergedInto} before meshing — " +
                      "copper that overlaps or shares an edge on one level is one conductor (a placed part's pad over a drawn or " +
                      "imported pad, or imported artwork drawn as abutting pieces, is the usual case), and a port's feed " +
                      "and the mesh's sizing are measured on the merged outline.");

        // ── L9d: one polygon list PER LEVEL, in the level order the stack is built in ─────────
        var polysByLevel = new List<PlanarPolygon>[levels.Count];
        for (int i = 0; i < levels.Count; i++) polysByLevel[i] = [];

        // EM-TFR — the film on each level, by drawing layer in document order.
        var filmsByLevel = new List<PlanarFilmRegion>?[levels.Count];
        foreach (var group in filmPieces.GroupBy(p => (p.Band.Index, p.Shape.Layer)))
        {
            int li = levels.FindIndex(b => b.Index == group.Key.Index);
            if (li < 0) continue;                                   // a level the setup left out
            var def = tech.Layers.First(l => l.Key == group.Key.Layer);
            var polys = new List<PlanarPolygon>();
            foreach (var (shape, _) in group)
                foreach (var region in RegionsToMesh(shape, tech))
                {
                    var rings = LayoutFlattener.Flatten(region, LayoutFlattener.ResolveTolDbu(shape, tech));
                    if (rings.Count == 0 || rings[0].Length < 6) continue;
                    var holes = new List<IReadOnlyList<EmPoint>>();
                    for (int r = 1; r < rings.Count; r++)
                        if (rings[r].Length >= 6) holes.Add(ToPoints(rings[r], perDbu));
                    polys.Add(new PlanarPolygon(ToPoints(rings[0], perDbu), holes.Count == 0 ? null : holes));
                }
            if (polys.Count > 0)
                (filmsByLevel[li] ??= []).Add(new PlanarFilmRegion(def.Name, polys, ResistiveFilms.SheetResistanceOf(tech, group.Key.Layer)!.Value));
        }

        int flattenedCurves = 0;
        int strokesOutlined = 0;
        double strokeAreaM2 = 0.0;
        foreach (var (shape, band) in conductorShapes)
        {
            int li = levels.FindIndex(b => b.Index == band.Index);
            if (li < 0) continue;                                   // a level the setup left out

            long tol = LayoutFlattener.ResolveTolDbu(shape, tech);
            bool isStroke = shape is PathShape;
            bool anyRegion = false;

            foreach (var region in RegionsToMesh(shape, tech))
            {
                IReadOnlyList<long[]> rings;
                try { rings = LayoutFlattener.Flatten(region, tol); }
                catch (ArgumentOutOfRangeException) { ignoredOther++; continue; }

                if (rings.Count == 0 || rings[0].Length < 6) continue;
                anyRegion = true;

                var outer = ToPoints(rings[0], perDbu);
                var holes = new List<IReadOnlyList<EmPoint>>();
                for (int i = 1; i < rings.Count; i++)
                    if (rings[i].Length >= 6) holes.Add(ToPoints(rings[i], perDbu));

                var poly = new PlanarPolygon(outer, holes.Count == 0 ? null : holes);
                polysByLevel[li].Add(poly);
                if (isStroke) strokeAreaM2 += NetArea(poly);
            }

            // Counted ONCE per shape, as before — an outlined stroke may yield several regions (a
            // self-crossing track resolves to one union, a track that doubles back may not) and the
            // flattening note is about the SHAPE whose curves were approximated, not the pieces.
            if (!anyRegion) continue;
            if (LayoutBooleans.IsCurved(shape)) flattenedCurves++;
            if (isStroke) strokesOutlined++;
        }

        // ── MIM-1 — the same shape -> PlanarPolygon conversion, for via-bound regions ─────────
        //
        // Deliberately the conductor path's own conversion rather than a second one: outer ring plus
        // holes, the layout's own flatten tolerance, the same degenerate-ring floor. A via footprint
        // and a conductor footprint are the same kind of artwork resolved onto the same tensor grid,
        // and two conversions that could drift apart would show up as a via that meshes to a slightly
        // different set of cells than the metal it lands on.
        var regionViaPolys = new List<(PlanarPolygon Poly, StackupLayer Entry)>();
        int ignoredViaRegion = 0;
        int viaStrokesOutlined = 0;
        foreach (var (shape, entry) in regionViaShapes)
        {
            long tol = LayoutFlattener.ResolveTolDbu(shape, tech);
            bool isStroke = shape is PathShape;
            bool anyRegion = false;

            // ANT-1 — a width-bearing Path on a VIA-bound layer is outlined by the same rule. A
            // routed, plated slot is drawn as a stroke, and the alternative is that one shape means
            // copper on a conductor layer and nothing one layer down.
            foreach (var region in RegionsToMesh(shape, tech))
            {
                IReadOnlyList<long[]> rings;
                try { rings = LayoutFlattener.Flatten(region, tol); }
                catch (ArgumentOutOfRangeException) { continue; }

                if (rings.Count == 0 || rings[0].Length < 6) continue;
                anyRegion = true;

                var viaOuter = ToPoints(rings[0], perDbu);
                var viaHoles = new List<IReadOnlyList<EmPoint>>();
                for (int i = 1; i < rings.Count; i++)
                    if (rings[i].Length >= 6) viaHoles.Add(ToPoints(rings[i], perDbu));

                regionViaPolys.Add((new PlanarPolygon(viaOuter, viaHoles.Count == 0 ? null : viaHoles), entry));
            }

            if (!anyRegion) { ignoredViaRegion++; continue; }
            if (LayoutBooleans.IsCurved(shape)) flattenedCurves++;
            if (isStroke) viaStrokesOutlined++;
        }

        // ── MIM-11 — the MASK's own polygons, through the same conversion, for one number ─────
        //
        // Not meshed, not stamped, in no matrix: a mask is not metal and nothing here pretends it
        // is. It is converted only so the run can say how much of the layout the film it switched on
        // actually covers — the one quantity that turns "modelled across the whole plane" from a
        // property of the formulation into a size the reader can weigh. Same
        // `RegionsToMesh` -> `Flatten` -> `ToPoints` chain as the conductors, for the reason MIM-1
        // gives above: a second conversion could drift, and a coverage figure that disagreed with the
        // artwork by a few per cent would be invisible.
        //
        // UNIONED FIRST. Two overlapping nitride rectangles are one opening in the mask, and summing
        // their areas would report more film than exists — on a cell array, considerably more.
        Dictionary<string, List<PlanarPolygon>> MaskPolys(List<(LayoutShape Shape, string Mask)> source)
        {
        var byName = new Dictionary<string, List<PlanarPolygon>>(StringComparer.Ordinal);
        foreach (var group in source.GroupBy(m => m.Mask, StringComparer.Ordinal))
        {
            var operands = group.Select(m => m.Shape).ToList();
            IReadOnlyList<LayoutShape> merged;
            try   { merged = LayoutBooleans.Union(operands, tech).Shapes; }
            catch (Exception) { merged = operands; }     // a degenerate operand is not worth a refusal

            var polys = new List<PlanarPolygon>();
            foreach (var shape in merged)
            {
                long mtol = LayoutFlattener.ResolveTolDbu(shape, tech);
                foreach (var region in RegionsToMesh(shape, tech))
                {
                    IReadOnlyList<long[]> rings;
                    try { rings = LayoutFlattener.Flatten(region, mtol); }
                    catch (ArgumentOutOfRangeException) { continue; }
                    if (rings.Count == 0 || rings[0].Length < 6) continue;

                    var mOuter = ToPoints(rings[0], perDbu);
                    var mHoles = new List<IReadOnlyList<EmPoint>>();
                    for (int i = 1; i < rings.Count; i++)
                        if (rings[i].Length >= 6) mHoles.Add(ToPoints(rings[i], perDbu));
                    polys.Add(new PlanarPolygon(mOuter, mHoles.Count == 0 ? null : mHoles));
                }
            }
            byName[group.Key] = polys;
        }
        return byName;
        }
        var maskPolysByName = MaskPolys(maskShapes);
        // PSV-2 — the opening masks, through the same conversion, unioned first for the same reason.
        var openingPolysByName = MaskPolys(openingShapes);

        // ── ANT-11 §2 — the ground pour, through the CONDUCTOR PATH'S OWN conversion ─────────
        //
        // Deliberately the same `RegionsToMesh` -> `LayoutFlattener.Flatten` -> `ToPoints` chain the
        // conductor levels take, and for MIM-1's reason restated: a second conversion could drift,
        // and a pour whose measured area disagreed with the artwork by a few per cent would be
        // invisible. R-fg-2's selection is made HERE and not in the shape loop, because which band is
        // the return plane is R-em-4's answer and is not known until it has run.
        //
        // A width-bearing Path is outlined like any other stroke (ANT-1) — a plane is routinely
        // stitched with thick tracks — and a zero-width one never reached this list at all.
        var groundOutlinePolys = new List<PlanarPolygon>();
        int groundOutlineShapes = 0;
        if (groundBand is not null)
            foreach (var (shape, gbands) in groundShapes)
            {
                if (!gbands.Any(b => b.Index == groundBand.Index)) continue;

                long gtol = LayoutFlattener.ResolveTolDbu(shape, tech);
                bool anyGroundRegion = false;
                foreach (var region in RegionsToMesh(shape, tech))
                {
                    IReadOnlyList<long[]> rings;
                    try { rings = LayoutFlattener.Flatten(region, gtol); }
                    catch (ArgumentOutOfRangeException) { continue; }
                    if (rings.Count == 0 || rings[0].Length < 6) continue;

                    var gOuter = ToPoints(rings[0], perDbu);
                    var gHoles = new List<IReadOnlyList<EmPoint>>();
                    for (int i = 1; i < rings.Count; i++)
                        if (rings[i].Length >= 6) gHoles.Add(ToPoints(rings[i], perDbu));

                    groundOutlinePolys.Add(new PlanarPolygon(gOuter, gHoles.Count == 0 ? null : gHoles));
                    anyGroundRegion = true;
                }
                if (anyGroundRegion) groundOutlineShapes++;
            }

        int totalPolys = polysByLevel.Sum(l => l.Count);
        if (totalPolys == 0)
            return PlanarExtractionResult.No(
                "None of the geometry on the analysis levels encloses an area to mesh — a planar " +
                "solver needs filled regions, not centrelines or markers.", notes);

        // ── ANT-1 — SAY WHAT WAS CONVERTED, not only what was ignored ────────────────────────
        //
        // The reason strokes went missing for as long as they did is that the only sentence about
        // them was an ignored-count among twenty, saying nothing about what had been lost. A user
        // who imports a board and reads this note can now see that the tracks are in, and how much
        // metal they are.
        if (strokesOutlined > 0)
            notes.Add($"{strokesOutlined} width-bearing Path shape(s) were outlined into conductor " +
                      $"artwork, contributing {strokeAreaM2 * 1e6:G4} mm² of metal to the mesh. A " +
                      "stroke with a non-zero width IS copper — it is how an imported track is " +
                      "drawn — and it is outlined by the same routine DRC and the Gerber/DXF writers " +
                      "use, at its own end style and at the layout's flatten tolerance.");
        if (viaStrokesOutlined > 0)
            notes.Add($"{viaStrokesOutlined} width-bearing Path shape(s) on a via-bound drawing layer " +
                      "were outlined into via footprints by the same rule — a routed, plated slot is " +
                      "drawn as a stroke, and one shape cannot mean copper on a conductor layer and " +
                      "nothing one layer down.");

        if (ignoredAnnotation > 0)
            notes.Add($"{ignoredAnnotation} label/bitmap shape(s) ignored — annotation is not artwork.");
        // ── ANT-11 §2 — SAY WHAT WAS READ, AND FROM WHICH PLANE ──────────────────────────────
        //
        // The old sentence here counted the shapes and ended "modelling one is not part of L9",
        // which was accurate about the mesh and wrong about the outline: the geometry is now carried
        // as a DESCRIBED BOUNDARY (R-fg-1 — still not meshed, still not stamped, still changes no
        // matrix entry) so the run can state the plane's size in wavelengths. Two counts, because
        // they mean different things: the pour on the RETURN plane is the one measured (R-fg-2), and
        // artwork on any OTHER ground-designated conductor is metal that is in the way rather than in
        // the structure — reporting them together would put a bottom-layer pour's size on a plane the
        // fields never see.
        if (groundShapes.Count > 0)
        {
            string measured = groundOutlinePolys.Count > 0
                ? $"{groundOutlineShapes} of them are on '{groundBand?.Layer.Name}', THIS run's return " +
                  $"plane, and their outline is read and carried so the run can report how large the " +
                  $"real plane is in wavelengths — see the ground-plane note beside the results. " +
                  $"It is still NOT MESHED: the plane in the analysis is the laterally infinite " +
                  $"boundary the Green's function terminates on, carrying that conductor's own metal, " +
                  $"and reading the outline changed no matrix entry and no published number."
                : "None of them is on this run's own return plane, so there is no outline to measure — " +
                  "a plane's size can only be reported for the conductor the fields actually return " +
                  "through.";
            notes.Add($"{groundShapes.Count} shape(s) are on a ground-designated conductor layer and " +
                      $"none of them is meshed. {measured}" +
                      (groundShapes.Count > groundOutlineShapes
                          ? $" The other {groundShapes.Count - groundOutlineShapes} are on a different " +
                            "ground-designated conductor — metal that is in the way rather than in the " +
                            "structure, and its extent says nothing about this run's return plane."
                          : ""));
        }
        // ANT-1 — this sentence may only ever be about a ZERO-WIDTH Path now. It used to say "a
        // Path is a centreline", full stop, which is the false premise that discarded every
        // imported track; leaving a refusal standing on a reason that has been shown wrong is worse
        // than the count being silent.
        if (ignoredOther > 0)
            notes.Add($"{ignoredOther} shape(s) were ignored — a ZERO-WIDTH Path is a centreline " +
                      "with no area to mesh, and anything not bound to a stackup conductor or via " +
                      "entry is not metal as far as this technology is concerned. (A Path that " +
                      "carries a width is outlined and meshed.)");
        // A layer the technology names as soldermask, paste, silkscreen, courtyard, assembly or the board outline is never metal:
        // every land pattern draws on them, so warning that each might be a resistor sent every board with parts on it four
        // warnings it had no reason to act on. They are named in one note; any other unbound layer keeps its warning.
        var notMetal = NonElectricalLayers(tech);
        var quiet = new List<string>();
        foreach (var (key, hasArea) in ignoredLayers)
            if (hasArea && tech.Layers.FirstOrDefault(l => l.Key == key) is { } ignoredDef)
            {
                if (notMetal.Contains(key)) { quiet.Add($"'{ignoredDef.Name}'"); continue; }
                notes.Add(EmFinding.Warn($"The shapes on '{ignoredDef.Name}' are not in this run: the layer is bound to no conductor or " +
                                         "via and is not a resistor film. If they are a resistor, define the film on its conductor " +
                                         "(Technology ▸ Stackup); as drawn, it is an open between its contacts."));
            }
        if (quiet.Count > 0)
            notes.Add($"The shapes on {string.Join(", ", quiet)} are not in this run: the technology names {(quiet.Count == 1 ? "that layer" : "those layers")} " +
                      "as soldermask, paste, silkscreen, courtyard, assembly or the board outline, none of which is metal.");
        // MIM-1 — the two things still ignorable on a via-bound layer, each named rather than
        // folded into the sentence above, which would send the user to re-bind a layer that is
        // already bound.
        if (ignoredViaPath > 0)
            notes.Add($"{ignoredViaPath} zero-width Path shape(s) on a via-bound drawing layer were " +
                      "ignored. A Path with no width is a centreline enclosing no area, and a via " +
                      "footprint is meshed by the cells it covers — give the path a width, draw the " +
                      "connection as a rectangle or a polygon, or place a via primitive.");
        if (ignoredViaRegion > 0)
            notes.Add($"{ignoredViaRegion} shape(s) on a via-bound drawing layer enclose no area and " +
                      "were ignored. A via footprint is meshed by the cells it covers, so a shape " +
                      "with no interior covers nothing.");
        if (flattenedCurves > 0)
            notes.Add($"{flattenedCurves} curved shape(s) were flattened to polygons at the layout's " +
                      "own flatten tolerance before meshing. That tolerance is an ARTWORK decision and " +
                      "the mesh does not inherit it — cell boundaries come from the analysis, never " +
                      "from a drawing's vertex count.");

        // ── R-msh-8a ──────────────────────────────────────────────────────────────────────────
        var alternatives = new List<PlanarAnalyticAlternative>();
        if (generatorIds is not null)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string id in generatorIds)
                if (seen.Add(id) && AnalyticAlternativeFor(id) is { } alt)
                    alternatives.Add(alt);
        }

        // ── L9d/D5 — the general MEDIUM, and each level's own z on one of its interfaces ───────
        //
        // PSV-1 — the medium continues above the topmost level through every dielectric the
        // technology declares there (passivation, solder mask, a coating, a radome), unless the
        // stack is closed above: a lid (`Stackup.Top = Ground`, in the stackup's own orientation)
        // or a ground-designated conductor above the levels. The planar medium has one return plane,
        // beneath its levels, and represents neither; those runs keep the stack ending at the
        // topmost level, as before, and the warning below says what that leaves out.
        //
        // The flipped frame needs nothing of its own: what lies above its topmost level is what lies
        // below the lowest level in the stackup's orientation, and the mirrored bands already say
        // so. Its far boundary is `Stackup.Bottom`, whose default is Ground and which in a flipped
        // run sits on the face of the board the trace is on — not a lid, and not read as one.
        double topSheetM = levels[^1].SheetM;
        var aboveTop = stack
            .Where(b => b.Layer.Kind == StackupKind.Dielectric &&
                        b.TopM > topSheetM + 1e-15 && b.TopM > b.BottomM)
            .OrderBy(b => b.BottomM)
            .ToList();
        var planeAbove = stack
            .Where(b => b.Layer.Kind == StackupKind.Conductor && b.Layer.IsGroundReference &&
                        b.BottomM >= topSheetM - 1e-15 && b.Index != groundBand?.Index)
            .OrderBy(b => b.BottomM)
            .FirstOrDefault();
        bool lid = !flipped && tech.Stackup.Top == BoundaryCondition.Ground;
        bool continueAbove = !lid && planeAbove is null;

        var (mediumStack, levelZ, stackNote, coverNames, coverM, conformalCovers) =
            BuildMediumStack(stack, levels, groundTopM, floor, continueAbove);
        if (stackNote is not null) notes.Add(stackNote);

        if (coverNames.Count > 0)
            notes.Add(
                $"The medium continues {FormatLength(coverM)} above '{levels[^1].Layer.Name}', the topmost " +
                $"analysis level, through {string.Join(", ", coverNames.Select(n => $"'{n}'"))}." +
                // PSV-1b — a conformal cover's height starts at the metal's top, and the run says where.
                string.Concat(conformalCovers.Select(c =>
                    $" '{c.Name}' is conformal: it starts on top of the metal, {FormatLength(c.StartM)} above " +
                    $"'{levels[^1].Layer.Name}', with free space beside the metal.")));

        // R-msh-8a's offers are open-microstrip closed forms, which answer a different question
        // for a covered line; a wrong reference is worse than none, so a covered run makes none.
        if (coverNames.Count > 0) alternatives.Clear();

        // PSV-2 — an opened dielectric. The planar medium is laterally infinite, so the slab stays
        // everywhere; the run says how much of what it analysed the mask opens, on MIM-11's pattern.
        // Only for a dielectric that is in this medium: one dropped above the top level already has
        // its own warning, and a second sentence about the same band would contradict it.
        foreach (var band in stack.Where(b => b.Layer.Kind == StackupKind.Dielectric &&
                                              b.Layer.OpenWithLayer is { Length: > 0 } &&
                                              b.Layer.PresentWithLayer is not { Length: > 0 }))
        {
            if (!(band.BottomM < levels[^1].SheetM - 1e-15 || coverNames.Contains(band.Layer.Name))) continue;
            string mask = band.Layer.OpenWithLayer!;
            if (!openingPolysByName.TryGetValue(mask, out var openings) || openings.Count == 0) continue;
            double extentM2 = ExtentArea(polysByLevel, regionViaPolys.Select(v => v.Poly),
                                         groundOutlinePolys, maskPolysByName.Values.Concat(openingPolysByName.Values));
            if (extentM2 <= 0) continue;
            notes.Add(
                $"'{band.Layer.Name}' is opened by '{mask}' over " +
                FormatPercent(100.0 * Math.Min(openings.Sum(NetArea) / extentM2, 1.0)) +
                " of this layout's extent. The 2.5D medium has no way to make a dielectric laterally finite, " +
                "so the planar solve keeps it everywhere, openings included; a 3D solve cuts them.");
        }

        if (!continueAbove && aboveTop.Count > 0)
            notes.Add(EmFinding.Warn(
                (lid
                    ? $"Technology '{tech.Name}' closes the stack above '{levels[^1].Layer.Name}' with a " +
                      "ground lid (Stackup.Top = Ground)"
                    : $"'{planeAbove!.Layer.Name}' is a ground plane above '{levels[^1].Layer.Name}', the " +
                      "topmost analysis level") +
                ". The planar medium has one return plane, beneath its levels, so it ends in open air " +
                $"at '{levels[^1].Layer.Name}' and {string.Join(", ", aboveTop.Select(b => $"'{b.Layer.Name}'"))} " +
                $"{(aboveTop.Count == 1 ? "is" : "are")} not in this solve."));

        // GVIA-1 — the plane's own artwork, classified once, is what tells a ground stitch from a
        // signal via passing through. It is built from the SAME polygons R-fg-2 reads above, so the
        // copper a via is tested against is the copper the run reports the size of.
        var planeMetal = new PlaneMetal(groundOutlinePolys);

        // GVIA-2 — the artwork on a conductor that is NOT in this analysis, flattened ON DEMAND.
        //
        // `conductorShapes` already holds every shape on every bound conductor layer, including the
        // bands the level loop above skipped, so nothing new is read from the layout — this is the
        // same RegionsToMesh -> Flatten -> ToPoints chain a level takes, which is the part that must
        // not drift. It runs only when a via actually bypassed the plane, and only for the band that
        // via's own span names, so an ordinary run never enters it.
        var farMetalCache = new Dictionary<int, IReadOnlyList<PlanarPolygon>>();
        IReadOnlyList<PlanarPolygon> FarMetal(int bandIndex)
        {
            if (farMetalCache.TryGetValue(bandIndex, out var cached)) return cached;

            var built = new List<PlanarPolygon>();
            foreach (var (shape, band) in conductorShapes)
            {
                if (band.Index != bandIndex) continue;
                long ftol = LayoutFlattener.ResolveTolDbu(shape, tech);
                foreach (var region in RegionsToMesh(shape, tech))
                {
                    IReadOnlyList<long[]> rings;
                    try { rings = LayoutFlattener.Flatten(region, ftol); }
                    catch (ArgumentOutOfRangeException) { continue; }
                    if (rings.Count == 0 || rings[0].Length < 6) continue;

                    var fOuter = ToPoints(rings[0], perDbu);
                    var fHoles = new List<IReadOnlyList<EmPoint>>();
                    for (int i = 1; i < rings.Count; i++)
                        if (rings[i].Length >= 6) fHoles.Add(ToPoints(rings[i], perDbu));
                    built.Add(new PlanarPolygon(fOuter, fHoles.Count == 0 ? null : fHoles));
                }
            }

            farMetalCache[bandIndex] = built;
            return built;
        }

        var vias = BuildVias(viaShapes, regionViaPolys, levels, perDbu, notes, groundBand,
                             stack, planeMetal, FarMetal, polysByLevel, settings.MergeViaArrays);

        // ── CONDUCTOR THICKNESS — the sheet-equivalent width (opt-in: .cem ConductorThicknessCorrection).
        // After the vias, because a via that spans a level appends that level's metal above, and that
        // copper is as thick as the rest of the level. See PlanarThicknessCorrection.
        // A level solved as thick metal has its side walls, so it is never grown too.
        var thickByLevel = ThickLevels(levels, stack, settings.ThickMetalLayerNames, notes,
                                       settings.AutoThickMetal ? AutoThickLevels(levels, polysByLevel, filmsByLevel, vias) : null);
        if (thickByLevel.Any(x => x)) mediumStack = BuildMediumStack(stack, levels, groundTopM, floor, continueAbove, thickByLevel).Stack;
        var growthByLevel = new double[levels.Count];
        if (settings.ConductorThicknessCorrection)
            ApplyThicknessCorrection(shapes, stack, levels, polysByLevel, filmsByLevel, growthByLevel, thickByLevel, bridgeFeet,
                                     groundTopM, perDbu, notes);

        // The conductor levels are built AFTER the vias, because a via that spans a level builds
        // that level's metal: see BuildVias' chain-through block, which appends the barrel's own
        // cross-section to `polysByLevel` for each level it passes. Nothing else here reorders — a
        // run with no spanning via produces the identical array either way.
        var conductorLayers = new PlanarConductorLayer[levels.Count];
        for (int i = 0; i < levels.Count; i++)
            conductorLayers[i] = new PlanarConductorLayer(
                levels[i].Layer.Name, polysByLevel[i], levels[i].Layer.SigmaSm,
                levels[i].TopM - levels[i].BottomM,
                // A one-level problem keeps ZM UNSET, so it stays on L8's shipped path bit-for-bit
                // (PlanarProblem.RequiresGeneralKernel). Naming the height is what turns the general
                // kernel on, and it must only happen when there is something general to say.
                // PSV-1: a covered level is not on the stack's top surface, and an unset ZM reads as
                // exactly that (PlanarProblem.LevelZ), so a cover names the height too.
                levels.Count > 1 || coverM > 0 ? levelZ[i] : double.NaN,
                levels[i].Layer.RoughnessRmsM ?? 0.0)
            {
                Films = filmsByLevel[i] is { } films ? films : [],
                ThicknessGrowthPerSideM = growthByLevel[i],
                Faces = thickByLevel[i]
                    ? new PlanarThickFaces(levels[i].SheetM - levels[i].BottomM, levels[i].TopM - levels[i].SheetM,
                                           i > 0 && levels[i].Layer.Name == levels[i - 1].Layer.Name + BridgeLevelSuffix) : null,
            };

        // MIM-4 — a STRATIFIED medium turns the general kernel on even at one level. Before this
        // brief that case could not arise: a stratified region under the lowest level was refused at
        // extraction, and with one level there is nothing above it in the stack, so a one-level
        // problem was always one dielectric. Now that the layers are carried, handing L8's one-slab
        // kernel a stack it does not describe would be exactly the plausible-wrong-answer failure
        // L9d's own D5 note guards against. A genuinely single-slab problem still yields
        // LayerCount == 1 here and stays on the shipped path, bit for bit.
        bool generalMedium = levels.Count > 1 || mediumStack.LayerCount > 1;

        var problem = new PlanarProblem(
            conductorLayers,
            slab,
            maxFrequencyHz,
            alternatives,
            generalMedium ? mediumStack : null,
            vias.Count > 0 ? vias : null,
            groundOutlinePolys.Count > 0
                ? new PlanarGroundOutline(groundBand?.Layer.Name, groundOutlinePolys)
                : null);

        // Automatic never turns a run that would solve into one that is refused: what thick metal cannot carry stays sheets.
        if (settings.AutoThickMetal && problem.HasThickMetal)
            try { PlanarThickProblem.For(problem); }
            catch (PlanarThickMetalRefusedException ex)
            {
                var sheets = Extract(shapes, tech, dbuPerMicron, maxFrequencyHz, settings with { AutoThickMetal = false }, generatorIds);
                return sheets with { Findings = [.. sheets.Findings, EmFinding.Note("Automatic did not choose thick metal: " + ex.Message)] };
            }

        SuggestThickMetal(problem, levels, notes);

        // ── LVP-1 D4 — A DRAWN VIA TO THE PLANE MUST NOT PASS THROUGH ANOTHER LEVEL'S METAL ──────────────
        //
        // A via to ground is one attachment from its level to the plane, and nothing joins it to metal on a level it
        // passes: its current would run through that metal without touching it, a structure that was not drawn. In a
        // real process the barrel shorts to that metal. Refused by name rather than chained, for now (LVP-1 D4); the
        // audit at LVP-1 found no shipped example or test fixture that draws one.
        foreach (var via in vias)
        {
            if (!via.ToGround) continue;
            foreach (var poly in via.Polygons)
            {
                if (PlanarGroundPath.LevelsCrossedToGround(problem, poly, via.UpperLayerIndex) is not { Count: > 0 } crossedLv)
                    continue;
                double vx = poly.Outer.Average(q => q.X), vy = poly.Outer.Average(q => q.Y);
                string through = string.Join(" and ", crossedLv.Select(li => $"'{levels[li].Layer.Name}'"));
                return PlanarExtractionResult.No(
                    $"A via from '{levels[via.UpperLayerIndex].Layer.Name}' to the ground plane at " +
                    $"({vx * 1e6:0.#}, {vy * 1e6:0.#}) µm passes through metal on {through}, which this EM setup also meshes. " +
                    "This solver models a via to the plane as one path from its level straight down, so it would pass through " +
                    "that metal without connecting to it, and the answer would be for a structure that was not drawn. Clear the " +
                    "metal around the via on that level, draw the via from that level instead, or take that level out of the " +
                    "analysis if nothing on it is near the via.", notes);
            }
        }

        if (levels.Count > 1)
            // MIM-6 — the z is printed WITH the surface of the band it sits on. A level's z is
            // otherwise unreadable against the process data: 103 µm for a Metal1 whose band runs
            // 100 to 103 is either a mistake or a deliberate reference-surface choice, and the note
            // is the only place a user can tell which.
            notes.Add($"{levels.Count} conductor level(s) at z = " +
                      string.Join(", ", levels.Select((b, i) =>
                          $"{levelZ[i] * 1e6:G4} µm ({SurfaceOf(b.Layer).ToString().ToLowerInvariant()} " +
                          $"of '{b.Layer.Name}')")) +
                      $" above the ground plane, in the medium {mediumStack}. " +
                      (vias.Count > 0
                          ? $"{vias.Count} via(s) carry z-directed current between them."
                          : "No via joins them, so the levels couple only through the medium."));

        // ── MIM-11 — A CARRIED FILM IS LATERALLY INFINITE, AND NOTHING SAID SO ────────────────
        //
        // The medium string above is a correct list of bands — "0.103 mm εᵣ=12.9 | 0.0002 mm εᵣ=6.8
        // | 0.0028 mm εᵣ=1" — and a reader who knows the stackup sees exactly what they expect and
        // no approximation at all. But the 0.2 µm εᵣ = 6.8 band is present across the WHOLE PLANE,
        // over every turn of a spiral and everywhere else, because the layered Green's function is
        // built on laterally infinite strata. That is a property of the formulation and not a
        // setting; MIM-11 explicitly does not try to fix it, and says its size instead.
        //
        // WHY WITH A COVERAGE FRACTION. "This is approximate" is not usable. "The film is modelled
        // everywhere and the artwork that defines it covers 4 % of the layout" tells the reader both
        // that the approximation is crude and that what it is crude ABOUT is small. MIM-11 measured
        // the error on a Metal1 line at +0.108° of S₁₁ phase and −2.68 % of a gap capacitance, which
        // is second order — the sentence says so rather than leaving the reader to fear the worst,
        // because the thing that DOES make a capacitor read wrong is elsewhere.
        //
        // HEIGHTS ARE IN THE STACKUP'S OWN FRAME HERE. A surviving tie is one of RP-3's flip
        // blockers, so a run that carries a film is never a flipped one and these z values may be
        // read straight against the Stackup tab.
        if (carriedFilms.Count > 0)
        {
            double extentM2 = ExtentArea(polysByLevel, regionViaPolys.Select(v => v.Poly),
                                         groundOutlinePolys, maskPolysByName.Values);

            foreach (var carried in carriedFilms)
            {
                // The artwork that DEFINES the film: the mask's own polygons where the tie names a
                // mask, the plate level's where it names a conductor. Both are the honest answer to
                // "how much of this layout has the film on it" in the namespace the tie was written
                // in, and reporting one in place of the other would be a number about a different
                // layer.
                IEnumerable<PlanarPolygon> defining =
                    carried.TieIsMask
                        ? maskPolysByName.TryGetValue(carried.Tie, out var mp) ? mp : []
                        : levels.FindIndex(b => string.Equals(b.Layer.Name, carried.Tie,
                                                              StringComparison.Ordinal)) is var pi && pi >= 0
                            ? polysByLevel[pi] : [];

                // ── AND ONLY IF IT IS ACTUALLY IN THE MEDIUM ────────────────────────────────
                //
                // A film above the topmost level is in the medium when the stack continues above
                // that level (PSV-1), and is not when the stack is closed there by a lid or a plane
                // above — the case the warning above names. Saying "this run CARRIES the film"
                // beside "that film is NOT in this solve" would be two findings contradicting each
                // other about one band.
                //
                // The SHEET note below is deliberately outside this guard. The sheet moved whether
                // or not the film reached the medium — the substrate under this level really is
                // 103 µm in such a run — so that sentence is if anything more useful there, where
                // nothing else explains the height.
                var filmBand = stack.FirstOrDefault(
                    b => string.Equals(b.Layer.Name, carried.Film.Name, StringComparison.Ordinal));
                bool inMedium = filmBand is not null &&
                                (filmBand.BottomM < levels[^1].SheetM - 1e-15 ||
                                 coverNames.Contains(filmBand.Layer.Name));

                double coveredM2 = defining.Sum(NetArea);
                string coverage = extentM2 > 0
                    ? $"'{carried.Tie}' artwork covers " +
                      FormatPercent(100.0 * Math.Min(coveredM2 / extentM2, 1.0)) +
                      " of this layout's extent."
                    : $"'{carried.Tie}' artwork is what defines it.";

                // Deliberately NOT opening "'X' is a patterned thin film …", which is how the
                // DEACTIVATION sentence opens. Two findings that say opposite things about the same
                // band must not share an opening clause: a reader skimming, and every consumer
                // matching on the phrase, would take one for the other.
                if (inMedium) notes.Add(
                    $"This run CARRIES the patterned thin film '{carried.Film.Name}' " +
                    $"({carried.Film.ThicknessDbu / (double)StackupDbuPerMicron:G4} µm, " +
                    $"εᵣ = {carried.Film.Epsr:G4}). The 2.5D medium has no way " +
                    "to make a dielectric laterally finite, so it is modelled ACROSS THE WHOLE PLANE " +
                    $"— including under metal that has none of it. {coverage} " +
                    "On ordinary interconnect the error this introduces is of order a tenth of a " +
                    "degree of phase and a few per cent of a fringing capacitance; it is second " +
                    "order, and it is not the reason a capacitor would read wrong. To model the " +
                    "interconnect without it, run the interconnect and the capacitor as separate " +
                    "EM setups.");

                if (carried.SheetRaisedConductor is { Length: > 0 } raised &&
                    levels.FindIndex(b => string.Equals(b.Layer.Name, raised,
                                                        StringComparison.Ordinal)) is var ri && ri >= 0)
                    notes.Add(
                        $"'{raised}'s analysis sheet is on the TOP of its band because a patterned " +
                        $"film sits above it, so this run's '{raised}' is at z = " +
                        $"{levelZ[ri] * 1e6:G4} µm rather than " +
                        $"{(levelZ[ri] - (levels[ri].TopM - levels[ri].BottomM)) * 1e6:G4} µm. That is " +
                        "what makes a plate gap read as the film alone rather than the film plus the " +
                        "plate's own metal — and it means putting a capacitor anywhere in a layout " +
                        "changes the modelled height of every conductor on that level. A run with no " +
                        "film in it puts the sheet back on the bottom of the band, and is the run to " +
                        "compare against.");
            }
        }

        return PlanarExtractionResult.Yes(problem, notes,
            new PlanarReturnPlane(groundBand?.Layer.Name, groundTopM, overridden, flipped));
    }

    /// <summary>
    /// MIM-11 — the bounding-box area, in m², of every piece of artwork this run read: the meshed
    /// levels, the via footprints, the return plane's own pour and any patterned-film mask.
    ///
    /// <para><b>A bounding box and not a union</b>, because the question the coverage fraction
    /// answers is "how much of the thing you are looking at has this film on it" — the extent of the
    /// drawing, not the area of its copper. A union would put a sparse spiral's coverage near 100 %
    /// and say nothing at all.</para>
    /// </summary>
    private static double ExtentArea(
        IReadOnlyList<List<PlanarPolygon>> byLevel,
        IEnumerable<PlanarPolygon> viaPolys,
        IEnumerable<PlanarPolygon> groundPolys,
        IEnumerable<List<PlanarPolygon>> maskPolys)
    {
        double minX = double.PositiveInfinity, minY = double.PositiveInfinity;
        double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;

        void Grow(PlanarPolygon p)
        {
            foreach (var pt in p.Outer)
            {
                if (pt.X < minX) minX = pt.X;
                if (pt.X > maxX) maxX = pt.X;
                if (pt.Y < minY) minY = pt.Y;
                if (pt.Y > maxY) maxY = pt.Y;
            }
        }

        foreach (var level in byLevel) foreach (var p in level) Grow(p);
        foreach (var p in viaPolys)    Grow(p);
        foreach (var p in groundPolys) Grow(p);
        foreach (var m in maskPolys) foreach (var p in m) Grow(p);

        return maxX > minX && maxY > minY ? (maxX - minX) * (maxY - minY) : 0.0;
    }

    /// <summary>PSV-2 — the drawing layers an opened dielectric (<see cref="StackupLayer.OpenWithLayer"/>)
    /// names, keyed by layer, with the name the tie carries. Empty on every technology without one.</summary>
    private static Dictionary<LayerKey, string> OpeningMaskLayers(Technology tech)
    {
        var result = new Dictionary<LayerKey, string>();
        foreach (var l in tech.Stackup.Layers)
            if (l.Kind == StackupKind.Dielectric && l.OpenWithLayer is { Length: > 0 } name &&
                l.PresentWithLayer is not { Length: > 0 } &&
                tech.Layers.FirstOrDefault(d => d.Name == name) is { } drawn)
                result.TryAdd(drawn.Key, name);
        return result;
    }

    /// <summary>MIM-11 — a percentage a reader can act on. "0 %" for a film that covers a thousandth
    /// of the layout is a rounding that argues the opposite of the truth, so anything below the
    /// first decimal is reported as a bound rather than as zero.</summary>
    private static string FormatLength(double m) =>
        m < 1e-3 ? $"{m * 1e6:G4} µm" : $"{m * 1e3:G4} mm";

    private static string FormatPercent(double pct) => pct switch
    {
        <= 0  => "0 %",
        < 0.1 => "under 0.1 %",
        _     => $"{pct:0.#} %",
    };

    /// <summary>
    /// <b>ANT-1 — the meshable REGIONS of one shape.</b> Everything except a <c>PathShape</c> is its
    /// own region and is returned unchanged, so every existing conversion is bit-for-bit what it was.
    /// A width-bearing stroke is outlined into filled regions here, and only here.
    ///
    /// <para><b>This writes no offsetting of its own.</b> <see cref="LayoutBooleans.Repair"/> is the
    /// one route — <c>LayoutClipper.ToClipperPaths</c> dispatches a Path to <c>InflatePaths</c> on
    /// the flattened centreline at <c>Width/2</c> with the cap taken from its <c>End</c> style (all
    /// four, <c>Extended</c> included), then a NonZero union resolves a self-crossing track into
    /// clean outer rings and holes. DRC, the Gerber writer and the DXF writer all reach the same
    /// routine, which is what makes "what the solver meshes" and "what the fab sees" the same
    /// copper. A second offsetter here would disagree at a mitre and nobody could localise it.</para>
    ///
    /// <para>Only reachable with <c>Width &gt; 0</c>: the classification loop keeps a zero-width Path
    /// out of both shape lists.</para>
    /// </summary>
    private static IReadOnlyList<LayoutShape> RegionsToMesh(LayoutShape shape, Technology tech)
        => shape is PathShape ? LayoutBooleans.Repair(shape, tech).Shapes : [shape];

    /// <summary>ANT-1 — one polygon's own area in m², holes subtracted, for the conversion note. The
    /// polygons are already in metres by the time this is asked, so the note's number is the metal
    /// the mesh actually receives rather than a DBU count converted a second way.</summary>
    private static double NetArea(PlanarPolygon poly)
    {
        double a = Polygon2D.Area(poly.Outer);
        if (poly.Holes is { Count: > 0 } holes)
            foreach (var h in holes) a -= Polygon2D.Area(h);
        return Math.Max(a, 0.0);
    }

    private static EmPoint[] ToPoints(long[] xy, double perDbu)
    {
        var pts = new EmPoint[xy.Length / 2];
        for (int i = 0; i < pts.Length; i++)
            pts[i] = new EmPoint(xy[2 * i] * perDbu, xy[2 * i + 1] * perDbu);
        return pts;
    }

    /// <summary>
    /// <b>L9d/D5 — the ungrounded refusal, NARROWED to what L9b actually measured.</b>
    ///
    /// <para>Through L8 this said "an ungrounded stack needs the general layered stack, which arrives
    /// at L9". L9 has arrived, so the pointer has to be replaced by a reason — and L9b measured that
    /// there are TWO reasons, not one, which is the narrowing:</para>
    ///
    /// <list type="bullet">
    ///   <item><b>A DENSER half-space below than above is refused permanently, on a structural
    ///   obstruction rather than an accuracy budget.</b> It puts a SECOND branch point of the
    ///   spectrum inside the half-plane DCIM's sampling path runs into, and DCIM fits a sum of
    ///   exponentials, which is entire and cannot carry a cut. Measured on a 4 µm oxide over silicon:
    ///   59× the free-space kernel on G_q and 2.3e+4× on G_A. <c>Dcim.CanFit</c> is where that
    ///   refusal lives and this one quotes it rather than restating it.</item>
    ///   <item><b>An equal-or-lighter half-space below is FITTABLE</b> — <c>Dcim.CanFit</c> accepts
    ///   it, and L9b's measurement says so. What still blocks it is not the Green's function: it is
    ///   the DE-EMBEDDING. Z_c is γ/(jωC_pul), C_pul comes from an electrostatic image series over a
    ///   GROUNDED slab, and the calibration standard's end run is measured in substrate heights —
    ///   none of which exists without a ground plane.</item>
    /// </list>
    ///
    /// <para><b>The accepted set did not widen</b>, and saying that plainly is the point: what
    /// narrowed is the CLAIM, from one phase-number pointer to two measured, separately-addressable
    /// reasons with the remaining work named.</para>
    /// </summary>
    private static string UngroundedRefusal(Technology tech, Band lowest, List<Band> stack)
    {
        double belowEps = 1.0;
        var underneath = stack
            .Where(b => b.Layer.Kind == StackupKind.Dielectric && b.TopM <= lowest.SheetM + 1e-15)
            .OrderByDescending(b => b.TopM).FirstOrDefault();
        if (underneath is not null) belowEps = underneath.Layer.Epsr;

        return
            $"Technology '{tech.Name}' has no ground plane below the lowest analysis level " +
            $"'{lowest.Layer.Name}' — no conductor is marked as a ground reference and Stackup.Bottom " +
            "is Open. Two separate things are missing, and only the first is about the Green's " +
            "function:\n" +
            $"(1) The SPECTRUM. An open bottom half-space DENSER than the one above puts a second " +
            $"branch point inside the half-plane DCIM's sampling path runs into, and DCIM fits a sum " +
            $"of exponentials, which cannot carry a cut — measured at 59× the free-space kernel on " +
            $"G_q and 2.3e+4× on G_A. The dielectric under this level reads εᵣ = {belowEps:G4}; that " +
            $"is refused whenever it exceeds the medium above. An equal-or-lighter half-space is " +
            $"fittable and is NOT what blocks this.\n" +
            "(2) The DE-EMBEDDING, which is what actually blocks it here. The published " +
            "s-parameters are referenced to the line's own Z_c = γ/(jωC_pul); C_pul is differenced " +
            "from an electrostatic IMAGE SERIES over a grounded slab, and the calibration standard's " +
            "end run is measured in substrate heights. Neither quantity exists without a ground " +
            "plane. Mark the return-path conductor as a ground reference in the technology editor, " +
            "or set Stackup.Bottom = Ground.";
    }

    /// <summary>Which levels are solved with two faces and side walls, and a note for each: a film, or a level with no thickness,
    /// stays a sheet whatever the setup names.</summary>
    private static bool[] ThickLevels(List<Band> levels, List<Band> stack, string[]? names, List<EmFinding> notes, bool[]? auto)
    {
        var thick = new bool[levels.Count];
        if (names is null && auto is null) return thick;
        names ??= [];
        var metals = stack.Where(b => b.Layer.Kind == StackupKind.Conductor).Select(b => b.Layer.Name).ToList();
        foreach (string unknown in names.Where(n => !metals.Contains(n, StringComparer.Ordinal)))
            notes.Add(EmFinding.Warn($"ThickMetalLayers names '{unknown}', which is not a conductor in the stackup, so it does nothing. " +
                                     $"The conductors are {string.Join(", ", metals.Select(m => $"'{m}'"))}."));
        for (int i = 0; i < levels.Count; i++)
        {
            string name = levels[i].Layer.Name;
            // a lifted bridge is the same metal, so its conductor's name covers it
            string metal = name.EndsWith(BridgeLevelSuffix, StringComparison.Ordinal) ? name[..^BridgeLevelSuffix.Length] : name;
            bool named = names.Contains(name, StringComparer.Ordinal) || names.Contains(metal, StringComparer.Ordinal);
            if (!named && auto?[i] != true) continue;
            double t = levels[i].TopM - levels[i].BottomM;
            if (ResistiveFilms.IsFilmLevel(levels[i].Layer)) notes.Add($"'{name}' is a resistive film and stays a sheet; thick metal does not apply to it.");
            else if (!(t > 0)) notes.Add(EmFinding.Warn($"'{name}' has no thickness in the stackup, so it is solved as a sheet, not as thick metal."));
            else
            {
                thick[i] = true;
                notes.Add($"Thick metal on '{name}' ({t * 1e6:G4} µm): current flows on both faces and the side walls. Its outline is not grown." +
                          (named ? "" : " Automatic chose it, because the lines or gaps here are narrow for the metal's thickness."));
            }
        }
        return thick;
    }

    /// <summary>How many thicknesses wide a line or gap can be before thick metal is no longer suggested for it.</summary>
    private const double ThickMetalWithinThicknesses = 10;

    /// <summary>The levels whose lines or gaps are mostly within a few thicknesses, levels joined by vias over most of their metal together.</summary>
    private static IEnumerable<(int First, int Last, double ThicknessM)> NarrowGroups(
        List<Band> levels, Func<int, bool> metal, Func<int, IReadOnlyList<PlanarPolygon>> drawn, IEnumerable<PlanarVia> vias)
    {
        var posts = vias.Where(v => !v.ToGround).ToList();
        for (int i = 0, last; i < levels.Count; i = last + 1)
        {
            last = i;
            if (!metal(i)) continue;
            while (last + 1 < levels.Count && metal(last + 1) && PlanarThicknessCorrection.CoveredShare(drawn(last),
                       [.. posts.Where(v => v.LowerLayerIndex == last && v.UpperLayerIndex == last + 1).SelectMany(v => v.Polygons)]) > 0.5)
                last++;
            double t = levels[last].TopM - levels[i].BottomM;
            if (PlanarThicknessCorrection.MostlyNarrow(drawn(i), ThickMetalWithinThicknesses * t)) yield return (i, last, t);
        }
    }

    /// <summary>More metal than this, in squares, stays a sheet under Automatic: a coil or a few coupled lines is under it, and a board's
    /// routing is far past it, where two to three times the unknowns is no longer a choice to make for somebody.</summary>
    private const double AutoThickMostSquares = 1000;

    /// <summary>
    /// What <see cref="EmSetup.AutoThickMetal"/> solves as thick metal: every metal level once one of them is narrow for its thickness,
    /// because the coupling between a thick level and a sheet over it reads high; none on artwork too long to pay for it, or where
    /// a via stands on a resistor film, which thick metal refuses.
    /// </summary>
    private static bool[] AutoThickLevels(List<Band> levels, List<PlanarPolygon>[] drawn, List<PlanarFilmRegion>?[] films, IReadOnlyList<PlanarVia> vias)
    {
        bool Metal(int i) => levels[i].TopM > levels[i].BottomM && drawn[i].Count > 0 && !ResistiveFilms.IsFilmLevel(levels[i].Layer);
        var none = new bool[levels.Count];
        if (!NarrowGroups(levels, Metal, i => drawn[i], vias).Any()) return none;
        if (drawn.Sum(PlanarThicknessCorrection.Squares) > AutoThickMostSquares) return none;
        for (int i = 0; i < levels.Count; i++)
            if (films[i] is { Count: > 0 } && vias.Any(v => v.LowerLayerIndex == i || v.UpperLayerIndex == i)) return none;
        return [.. Enumerable.Range(0, levels.Count).Select(Metal)];
    }

    /// <summary>
    /// Names the levels solved as sheets whose lines or gaps are mostly within a few thicknesses. Levels joined by vias over most of
    /// their metal are one conductor, so they are measured against the thickness of the whole stack.
    /// </summary>
    private static void SuggestThickMetal(PlanarProblem problem, List<Band> levels, List<EmFinding> notes)
    {
        bool Sheet(int i) => problem.Layers[i] is { Faces: null, Films.Count: 0, ThicknessM: > 0 } l && l.Polygons.Count > 0
                             && !ResistiveFilms.IsFilmLevel(levels[i].Layer);
        var narrow = NarrowGroups(levels, Sheet, i => problem.Layers[i].Polygons, problem.ViaList)
            .Select(g => (Names: Enumerable.Range(g.First, g.Last - g.First + 1).Select(k => $"'{levels[k].Layer.Name}'").ToArray(), g.ThicknessM));
        foreach (var same in narrow.GroupBy(n => (Joined: n.Names.Length > 1, Um: $"{n.ThicknessM * 1e6:G4}")))
        {
            string[] names = [.. same.SelectMany(n => n.Names)];
            notes.Add($"Most lines or gaps on {string.Join(" and ", names)} are narrower than {ThickMetalWithinThicknesses:0} times the metal's " +
                      $"{same.Key.Um} µm{(same.Key.Joined ? " joined" : "")} thickness. For accurate loss, Q and coupling, tick " +
                      $"{(names.Length > 1 ? "them" : "it")} under Thick metal in Solver options, or its Automatic (ThickMetalLayers or AutoThickMetal in the .cem). It takes 2 to 3 times the unknowns.");
        }
    }

    /// <summary>
    /// Grows each analysis level's outlines by its sheet-equivalent width (see
    /// <see cref="PlanarThicknessCorrection"/>), holding port edges, and says what it did per level —
    /// or, per level, why it did not.
    /// </summary>
    private static void ApplyThicknessCorrection(
        IReadOnlyList<LayoutShape> shapes, List<Band> stack, List<Band> levels,
        List<PlanarPolygon>[] polysByLevel, List<PlanarFilmRegion>?[] filmsByLevel, double[] growthByLevel, bool[] thickByLevel,
        IReadOnlyList<EmPoint> bridgeFeet, double groundTopM, double perDbu, List<EmFinding> notes)
    {
        // Edge ports only: an internal (delta-gap) port names a point mid-conductor, not an edge.
        var portPoints = shapes.OfType<LabelShape>()
            .Where(l => l.IsPort && l.PortKind is null or PlanarPortKind.Edge)
            .Select(l => new EmPoint(l.X * perDbu, l.Y * perDbu))
            .ToList();
        var dielectrics = stack
            .Where(b => b.Layer.Kind == StackupKind.Dielectric)
            .Select(b => (b.BottomM, b.TopM,
                          new EmMaterial(b.Layer.Epsr, b.Layer.TanD, b.Layer.Mur <= 0 ? 1.0 : b.Layer.Mur)))
            .ToList();
        var regions = PlanarThicknessCorrection.RegionsFor(dielectrics, stack[0].BottomM, groundTopM, levels[^1].SheetM);

        var drawn = polysByLevel.Select(p => p.ToArray()).ToArray();
        for (int i = 0; i < levels.Count; i++)
        {
            var band = levels[i];
            double t = band.TopM - band.BottomM;
            if (!(t > 0) || polysByLevel[i].Count == 0 || thickByLevel[i]) continue;
            string name = band.Layer.Name;

            // R-tfrv-2 — a film level holds no metal, so there is nothing to correct on it, and nothing to say.
            if (ResistiveFilms.IsFilmLevel(band.Layer)) continue;

            // A film has no thickness to correct for, and its region is not grown with the outline. The growth
            // would be metal running along both its edges, and that metal shorts the resistor.
            if (filmsByLevel[i] is { Count: > 0 })
            {
                notes.Add(EmFinding.Warn(
                    $"The conductor-thickness correction was NOT applied on '{name}': it carries a resistive film, and " +
                    "metal grown along the film's edges would short it. That level is solved as a zero-thickness sheet " +
                    "of the drawn width, which reads a metal line's Z0 high."));
                continue;
            }

            double w = PlanarThicknessCorrection.ReferenceWidth(polysByLevel[i], portPoints, out bool fromPorts);
            if (!(w > 0)) continue;
            var calibrationRegions = regions;
            if (stack.Any(b => ResistiveFilms.IsFilmLevel(b.Layer)))
            {
                // R-tfrv-2 — the 2-D kernel misreads a layer much thinner than the strip directly under it: over 250 nm
                // it gives a 73 µm line 164 pF/m where 192 is the limit, and a thick strip less than a sheet of its own
                // width. ΔW is the sidewalls' fringe in the air above, which such a layer does not reach, so the layer
                // takes the material below it for this calibration alone. Only here, so no other stack's hash moves.
                var merged = dielectrics.ToList();
                for (int d = 1; d < merged.Count; d++)
                    if (merged[d].TopM - merged[d].BottomM < PlanarThicknessCorrection.ThinLayerFractionOfWidth * w)
                        merged[d] = (merged[d].BottomM, merged[d].TopM, merged[d - 1].Item3);
                calibrationRegions = PlanarThicknessCorrection.RegionsFor(merged, stack[0].BottomM, groundTopM, levels[^1].SheetM);
            }
            var (cal, refusal) = PlanarThicknessCorrection.Calibrate(
                calibrationRegions, band.BottomM - groundTopM, band.TopM - groundTopM, band.SheetM - groundTopM, w);
            if (cal is null)
            {
                notes.Add(EmFinding.Warn(
                    $"The conductor-thickness correction was NOT applied on '{name}': {refusal}. That level " +
                    "is solved as a zero-thickness sheet of the drawn width, which reads Z0 high."));
                continue;
            }

            // BRG — where a bridge comes down, the metal is cut at the foot rather than ending: the edge is where it
            // climbs, not a sidewall, and grown it reaches over the metal it bridges at the film's spacing.
            double deltaW = PlanarThicknessCorrection.HeldToGaps(polysByLevel[i], cal.DeltaWM);
            if (deltaW < PlanarThicknessCorrection.LeastFractionOfDeltaW * cal.DeltaWM) deltaW = cal.DeltaWM;   // declined below, by name
            var (grown, decline, held) = PlanarThicknessCorrection.Grow(
                polysByLevel[i], deltaW, bridgeFeet.Count == 0 ? portPoints : [.. portPoints, .. bridgeFeet]);
            if (grown is null)
            {
                notes.Add(EmFinding.Warn(
                    $"The conductor-thickness correction was NOT applied on '{name}': {decline}. That level " +
                    "is solved as a zero-thickness sheet of the drawn width, which reads Z0 high."));
                continue;
            }
            var overFilm = new List<string>();
            for (int j = 0; j < levels.Count; j++)
            {
                if (j == i || drawn[j].Length == 0 || Math.Abs(levels[j].SheetM - band.SheetM) >= 0.5 * deltaW) continue;
                if (PlanarThicknessCorrection.HeldOver(drawn[i], grown, drawn[j]) is not { } heldOver) continue;
                grown = heldOver;
                overFilm.Add($"'{levels[j].Layer.Name}'");
            }
            polysByLevel[i] = [.. grown];
            growthByLevel[i] = 0.5 * deltaW;

            notes.Add(
                $"Conductor thickness on '{name}' ({t * 1e6:G4} µm): the planar kernel's metal is a " +
                $"zero-thickness sheet, so every outline on this level was grown by {deltaW * 0.5e6:G4} µm " +
                $"per side (ΔW = {deltaW * 1e6:G4} µm){(held > 0 ? $", with the {held} {(bridgeFeet.Count == 0 ? "port" : "port or bridge-foot")} edge(s) held where drawn" : "")}. " +
                $"ΔW is the width at which a sheet has the same Z0 as the real strip, solved with the 2-D " +
                $"cross-section kernel at W = {w * 1e6:G5} µm ({(fromPorts ? "the port width" : "a typical width of the artwork")}): " +
                $"the {t * 1e6:G4} µm strip reads {cal.Z0Thick:F2} Ω (ε_eff {cal.EeffThick:F3}), a sheet of the drawn " +
                $"width {cal.Z0SheetDrawn:F2} Ω, and a sheet ΔW wider {cal.Z0Thick:F2} Ω (ε_eff {cal.EeffSheetCorrected:F3}). " +
                "Gaps between conductors on this level are narrower by ΔW too, which stands in for the " +
                "sidewall coupling of thick metal." +
                (deltaW < cal.DeltaWM
                    ? $" That width is {cal.DeltaWM * 1e6:G4} µm; it was held to half the narrowest gap on this level ({2 * deltaW * 1e6:G4} µm)."
                    : "") +
                (overFilm.Count > 0
                    ? $" Nothing was added where it would face {string.Join(" and ", overFilm)} closer than what is added per side: there it would be plate area."
                    : ""));
        }
    }

    /// <summary>
    /// <b>L9d/D5 — the stackup's dielectric bands as a <see cref="LayerStack"/>, split so that every
    /// analysis level lands exactly on an interface.</b>
    ///
    /// <para>That last clause is the whole job. <c>PlanarProblem.CanSolve</c> refuses a level that is
    /// not on an interface of its own medium (L9c's first earned refusal), and a conductor band sits
    /// BETWEEN dielectric bands rather than inside one — so the layer list is built by walking z
    /// upward from the ground plane and cutting at every level position as well as at every material
    /// change. A conductor band contributes no thickness: a level is a sheet at one z, exactly as
    /// R-em-4a already established for the cross-section extractor.</para>
    /// </summary>
    /// <summary>
    /// <b>CL7 — the ground plane's own metal, as the medium's floor.</b> CL4 built the termination
    /// and CL6 gave the one-slab kernel one; this is the line that makes a run get one, and it is
    /// the whole of the flip. Worth 21.1% of the conductor term on FR-4, ~11% on the MMIC starter
    /// and 25.0% on a low-loss laminate (series overview §2), and on the MMIC starter the conductor
    /// term is itself 92-99% of the line's loss.
    ///
    /// <para><b>Both σ and t come off the band that was CHOSEN as the return plane and off nothing
    /// else.</b> A ground-designated conductor that was skipped over, or a conductor band that is
    /// neither a level nor the return plane, is absorbed into a neighbouring dielectric
    /// (<c>BuildMediumStack</c>, and the warning above says so) — those must not acquire a floor by
    /// accident, which is why this reads one band rather than searching for metal.</para>
    ///
    /// <para><b>A PERFECT floor is still what a stackup with no metal under it gets</b>, and it is
    /// returned as <see cref="Termination.Pec"/> rather than as a perfect SPELLING of a conducting
    /// plane. The two are bit-identical in the kernel (CL4 §1, CL6 §2) and are NOT identical to
    /// <see cref="EmSnpProvenance"/> or to record equality, so spelling "no metal" as
    /// <c>LossyGround(0, t)</c> would invalidate every cached <c>.snp</c> in every workspace to
    /// record a σ nobody supplied.</para>
    ///
    /// <para><b>There is no <c>.cem</c> key and no UI control for this</b>, per the series
    /// overview §5: whether Maxwell's equations include Ohm's law is not a decision to put in front
    /// of a user. The σ is the technology's, exactly as the signal metal's is.</para>
    /// </summary>
    private static Termination FloorFor(Band? groundBand)
    {
        if (groundBand is null) return Termination.Pec;
        double sigma = groundBand.Layer.SigmaSm;
        double t     = groundBand.TopM - groundBand.BottomM;
        return sigma > 0 && !double.IsPositiveInfinity(sigma) && t > 0
            ? Termination.LossyGround(sigma, t, groundBand.Layer.RoughnessRmsM ?? 0.0)
            : Termination.Pec;
    }

    /// <summary>
    /// The medium the planar kernel solves in: the ground plane's top surface up to the topmost
    /// analysis level, and then — PSV-1 — on through every dielectric above that level, terminated
    /// in open air above the highest one. A cover over the metal (passivation, solder mask, a
    /// coating, a radome) is a layer of a layered medium like any other, and the kernel solves a
    /// level with dielectric above it on every buried level of a multi-level stack.
    ///
    /// <para><b>A free-space slab at the top of the stack merges INTO the air termination.</b> It
    /// is not an interface, so a stackup that writes an explicit εᵣ = 1 entry above its top metal
    /// produces the same medium, bit for bit, as one that writes nothing there.</para>
    ///
    /// <para><paramref name="continueAbove"/> false keeps the stack ending at the topmost level,
    /// which is what a stack closed above by a lid or by a ground plane gets: the planar medium has
    /// one return plane, beneath its levels, and a dielectric continued up to (or through) a plane
    /// it cannot represent would describe neither structure.</para>
    ///
    /// <para><c>Covers</c> names the dielectric entries that put material other than free space
    /// above the topmost level, in stack order; <c>CoverM</c> is the medium's height above that
    /// level. Both are empty/zero when nothing is above it.</para>
    ///
    /// <para><c>Conformal</c> (PSV-1b) names each cover above the topmost level that starts on top of
    /// the metal (<see cref="StackupLayer.Conformal"/>), with the height above that level at which it
    /// starts: the band beneath it is free space in the medium.</para>
    ///
    /// <para><paramref name="thick"/> marks the levels solved with their own bottom face. One whose sheet is on top of its band stands on
    /// the layer below, so nothing raises that layer: beside the metal is what lies over the film on it.</para>
    /// </summary>
    private static (LayerStack Stack, double[] LevelZ, string? Note, List<string> Covers, double CoverM,
                    List<(string Name, double StartM)> Conformal)
        BuildMediumStack(List<Band> bands, List<Band> levels, double groundTopM, Termination floor,
                         bool continueAbove, bool[]? thick = null)
    {
        var levelZ = new double[levels.Count];
        for (int i = 0; i < levels.Count; i++) levelZ[i] = levels[i].SheetM - groundTopM;

        double topOfInterest = levels[^1].SheetM;
        var dielectrics = bands
            .Where(b => b.Layer.Kind == StackupKind.Dielectric && b.TopM > groundTopM + 1e-15)
            .OrderBy(b => b.BottomM).ToList();

        // PSV-1 — where the stack stops: the topmost level's sheet, or the top of the highest
        // dielectric above it. A conductor band between the two is absorbed by the rule below, as
        // every conductor band that is not a level is.
        double stackTop = topOfInterest;
        if (continueAbove)
            foreach (var d in dielectrics)
                if (d.TopM > stackTop) stackTop = d.TopM;

        // Every boundary the stack must carry: the ground plane, each level, and each material change
        // up to (and including) the highest dielectric the stack reaches.
        var cuts = new SortedSet<double> { groundTopM };
        foreach (var b in levels) cuts.Add(b.SheetM);
        var standing = levels.Where((b, i) => thick?[i] == true && b.SheetM >= b.TopM - 1e-15 && b.BottomM > groundTopM + 1e-15
                                              && !dielectrics.Any(d => d.BottomM < b.TopM - 1e-15 && d.TopM > b.BottomM + 1e-15)).ToList();
        foreach (var b in standing) cuts.Add(b.BottomM);
        var overFilm = new List<int>();
        foreach (var d in dielectrics)
        {
            if (d.BottomM > groundTopM + 1e-15 && d.BottomM <= stackTop + 1e-15) cuts.Add(d.BottomM);
            if (d.TopM    >  groundTopM + 1e-15 && d.TopM    <= stackTop + 1e-15) cuts.Add(d.TopM);
        }
        cuts.Add(topOfInterest);
        cuts.Add(stackTop);

        var ordered = cuts.Where(z => z <= stackTop + 1e-15).OrderBy(z => z).ToList();
        var built = new List<(double Lo, double Hi, EmMaterial M, string? Name)>();
        var conformal = new List<(string Name, double StartM)>();
        string? note = null;

        for (int i = 0; i + 1 < ordered.Count; i++)
        {
            double lo = ordered[i], hi = ordered[i + 1];
            if (!(hi - lo > 0)) continue;
            double mid = 0.5 * (lo + hi);
            if (standing.Any(b => b.BottomM <= mid && mid <= b.TopM))
            {
                overFilm.Add(built.Count);
                built.Add((lo, hi, EmMaterial.Air, null));
                continue;
            }

            // R-em-4a, restated for the plan view: a CONDUCTOR's own z band is not a dielectric
            // region — it is absorbed into a NEIGHBOURING dielectric. The stackup does not say what
            // fills a metal band where no metal is drawn, and which neighbour takes it is not a free
            // choice: it is the one PAIRED with where that conductor's sheet sits, which is what
            // keeps the sheet on an interface of the medium by construction.
            //
            //   Bottom (the default, and every technology before MIM-6): sheet on the band's bottom,
            //   band absorbed into the dielectric ABOVE — metal deposited on the layer below and
            //   encapsulated by what comes next, which is what the validated cross-section problems
            //   model and what makes a microstrip's height come out as the substrate thickness.
            //
            //   Top (MIM-6): sheet on the band's top, band absorbed into the dielectric BELOW — what
            //   a capacitor's LOWER plate needs, so the gap between the plate sheets is the capacitor
            //   dielectric alone instead of that dielectric plus the plate's own metal.
            //
            // Getting either one backwards inserts a spurious region the thickness of the metal into
            // the medium — and on a plate pair that region IS the answer.
            var host = dielectrics.FirstOrDefault(d => d.BottomM <= mid && mid <= d.TopM);
            if (host is null)
            {
                var metal = bands.FirstOrDefault(b => b.Layer.Kind == StackupKind.Conductor &&
                                                      b.BottomM <= mid && mid <= b.TopM);
                host = metal is not null && SurfaceOf(metal.Layer) == ConductorSheetSurface.Top
                    ? dielectrics.FirstOrDefault(d => Math.Abs(d.TopM    - lo) <= 1e-15)
                    : dielectrics.FirstOrDefault(d => Math.Abs(d.BottomM - hi) <= 1e-15);

                // PSV-1b — a CONFORMAL dielectric starts on top of the metal, so the band it would
                // absorb is air: stated, not assumed, so no "taken as free space" note. Only when the
                // absorbing neighbour is the one directly above in the STACKUP's order (a smaller
                // Index): in a flipped run the band is filled from the stackup's other side, and a
                // conformal cover there was never going to fill it.
                if (metal is not null && host is not null && host.Index < metal.Index &&
                    Stackup.LeavesBandAsAir(metal.Layer, host.Layer))
                {
                    built.Add((lo, hi, EmMaterial.Air, null));
                    if (hi > topOfInterest + 1e-15 && !conformal.Any(c => c.Name == host.Layer.Name))
                        conformal.Add((host.Layer.Name, hi - topOfInterest));
                    continue;
                }
            }

            if (host is null)
            {
                // Above the topmost level a gap is free space by the same token as the termination
                // over it, and the sentence below — about the space BETWEEN the levels — is not
                // about it.
                if (hi <= topOfInterest + 1e-15 &&
                    !levels.Any(l => Math.Abs(l.SheetM - hi) <= 1e-15 && l.Layer.Name.EndsWith(BridgeLevelSuffix, StringComparison.Ordinal)))
                    note = "Part of the space between the analysis levels is not covered by a dielectric " +
                           "stackup entry and was taken as free space. Add the encapsulation or spacer to " +
                           "the stackup so the medium is stated rather than assumed.";
                built.Add((lo, hi, EmMaterial.Air, null));
                continue;
            }
            built.Add((lo, hi, new EmMaterial(host.Layer.Epsr, host.Layer.TanD,
                                              host.Layer.Mur <= 0 ? 1.0 : host.Layer.Mur)
            { SigmaSm = host.Layer.SigmaSm }, host.Layer.Name));
        }

        foreach (int i in overFilm.OrderByDescending(i => i))
            if (i + 2 < built.Count) built[i] = (built[i].Lo, built[i].Hi, built[i + 2].M, built[i + 2].Name);

        // PSV-1 — free space at the top of the stack is the termination, not a layer. Trimmed
        // BEFORE the merge below so a run of free-space regions above the level goes as one, and
        // never below the topmost level's sheet, which must stay on an interface.
        while (built.Count > 0 && built[^1].Lo >= topOfInterest - 1e-15 && IsFreeSpace(built[^1].M))
            built.RemoveAt(built.Count - 1);

        // Merge adjacent same-material slabs — the same rule the cross-section extractor uses, and
        // for the same reason: a boundary between two identical materials is not an interface, and
        // carrying it costs a cascade section per frequency for nothing. NEVER merge across a
        // boundary a LEVEL sits on: PlanarProblem.CanSolve requires every level to be on an interface.
        var levelSet = levelZ.Select(z => z + groundTopM).ToList();
        bool IsLevelBoundary(double z) => levelSet.Any(l => Math.Abs(l - z) <= 1e-15);

        var layers = new List<MediumLayer>();
        for (int i = 0; i < built.Count; i++)
        {
            double lo = built[i].Lo, hi = built[i].Hi;
            var m = built[i].M;
            while (i + 1 < built.Count && !IsLevelBoundary(hi) && SameMaterial(m, built[i + 1].M))
            {
                hi = built[i + 1].Hi;
                i++;
            }
            layers.Add(new MediumLayer(hi - lo, m));
        }

        var covers = new List<string>();
        foreach (var (lo, _, m, name) in built)
            if (lo >= topOfInterest - 1e-15 && name is not null && !IsFreeSpace(m) && !covers.Contains(name))
                covers.Add(name);
        double coverM = built.Count > 0 && built[^1].Hi > topOfInterest ? built[^1].Hi - topOfInterest : 0.0;

        return (new LayerStack(floor, layers, Termination.Air), levelZ, note, covers, coverM, conformal);
    }

    /// <summary>The material of <see cref="Termination.Air"/>: εᵣ = 1, tan δ = 0, µᵣ = 1, σ = 0.</summary>
    private static bool IsFreeSpace(EmMaterial m) =>
        SameMaterial(m, EmMaterial.Air) && m.SigmaSm == 0;

    /// <summary>Is (x, y) on any of these polygons? Box-filtered, then the polygon's own even-odd
    /// test — the same rule everywhere metal is tested for coverage.</summary>
    private static bool Covers(IReadOnlyList<PlanarPolygon> polys, double x, double y)
    {
        foreach (var p in polys)
        {
            var b = p.Bounds();
            if (x < b.MinX || x > b.MaxX || y < b.MinY || y > b.MaxY) continue;
            if (p.Contains(x, y)) return true;
        }
        return false;
    }

    /// <summary>The vertex average of a footprint's outline — a representative point for asking what
    /// is above and below a DRAWN via, which is a small compact shape by construction.</summary>
    private static (double X, double Y) Centroid(PlanarPolygon poly)
    {
        double cx = 0, cy = 0;
        foreach (var p in poly.Outer) { cx += p.X; cy += p.Y; }
        int n = Math.Max(poly.Outer.Count, 1);
        return (cx / n, cy / n);
    }

    private static bool SameMaterial(EmMaterial a, EmMaterial b) =>
        Math.Abs(a.EpsR - b.EpsR) <= 1e-12 &&
        Math.Abs(a.TanD - b.TanD) <= 1e-12 &&
        Math.Abs(a.MuR  - b.MuR)  <= 1e-12;


    /// <summary>What a via entry's declared span resolved to (GVIA-1). Three answers rather than
    /// two because a barrel that crosses the return plane has no per-ENTRY answer at all — the
    /// terminals are known, and whether any given via actually reaches them is a per-SHAPE question
    /// the artwork answers.</summary>
    private enum ViaSpan
    {
        /// <summary>Ignored, and one of BuildVias' counters says why.</summary>
        Rejected,

        /// <summary>Both terminals resolved from the technology, for every via on the entry.</summary>
        Fixed,

        /// <summary>The barrel crosses the return plane: the terminals are the analysis level and
        /// the plane, but only for the footprints that actually land on plane copper.</summary>
        CrossesPlane,
    }


    /// <summary>
    /// <b>GVIA-1 — WHICH COPPER DRAWN ON THE RETURN PLANE IS ACTUALLY THE PLANE.</b>
    ///
    /// <para>A board with an inner ground plane draws that plane as a pour with VOIDS in it, and
    /// every signal via that passes through the plane sits in one — usually with its own annular
    /// pad drawn as a separate island INSIDE the void, because that pad is copper on that layer too.
    /// So "is this via on plane copper?" and "is this via connected to the plane?" are different
    /// questions, and only the second one is the physics. Measured on the reported board: a
    /// containment test against the plane layer's artwork grounds all 327 vias, and 61 of them are
    /// sitting on isolated 0.11 mm² pads inside antipads.</para>
    ///
    /// <para><b>The rule is enclosure, not area.</b> A polygon whose outline lies inside a VOID of
    /// another polygon on the same layer is separated from that polygon by construction — that is
    /// what a void is — so it is an island and not the plane. Everything else is the plane. The
    /// obvious alternative, "the biggest pour wins", is rejected: a board with two genuine ground
    /// pours has two planes and picking one of them by area would silently drop the stitching on the
    /// other. Nesting deeper than one level (an island inside an island's own void) stays an island,
    /// which is the conservative direction — an unclassified via is dropped and reported, exactly as
    /// it is today.</para>
    ///
    /// <para>Not used for R-fg-2's published plane SIZE, deliberately: that number is the outline
    /// this run reads and changing what it measures is a separate question from which vias reach
    /// ground.</para>
    /// </summary>
    private sealed class PlaneMetal
    {
        private readonly record struct Box(double MinX, double MinY, double MaxX, double MaxY)
        {
            public bool Holds(double x, double y) => x >= MinX && x <= MaxX && y >= MinY && y <= MaxY;
            public bool Holds(in Box b) => b.MinX >= MinX && b.MaxX <= MaxX &&
                                           b.MinY >= MinY && b.MaxY <= MaxY;
        }

        private static Box BoundsOf(IReadOnlyList<EmPoint> ring)
        {
            double x0 = double.PositiveInfinity, y0 = double.PositiveInfinity;
            double x1 = double.NegativeInfinity, y1 = double.NegativeInfinity;
            foreach (var p in ring)
            {
                if (p.X < x0) x0 = p.X;
                if (p.Y < y0) y0 = p.Y;
                if (p.X > x1) x1 = p.X;
                if (p.Y > y1) y1 = p.Y;
            }
            return new Box(x0, y0, x1, y1);
        }

        private readonly (PlanarPolygon Poly, Box Outer, Box[] Holes)[] _plane;

        /// <summary>How many of the plane layer's polygons are isolated islands rather than plane.</summary>
        public int Islands { get; }

        /// <summary>True when there is plane copper to test against at all.</summary>
        public bool Any => _plane.Length > 0;

        public PlaneMetal(IReadOnlyList<PlanarPolygon> groundPolys)
        {
            int n = groundPolys.Count;
            var outer = new Box[n];
            var holes = new Box[n][];
            for (int i = 0; i < n; i++)
            {
                outer[i] = BoundsOf(groundPolys[i].Outer);
                var hr = groundPolys[i].HoleRings;
                holes[i] = new Box[hr.Count];
                for (int h = 0; h < hr.Count; h++) holes[i][h] = BoundsOf(hr[h]);
            }

            var keep = new List<(PlanarPolygon, Box, Box[])>(n);
            for (int i = 0; i < n; i++)
            {
                if (groundPolys[i].Outer.Count < 3) continue;
                if (Enclosed(groundPolys, outer, holes, i)) { Islands++; continue; }
                keep.Add((groundPolys[i], outer[i], holes[i]));
            }
            _plane = [.. keep];
        }

        /// <summary>Is polygon <paramref name="i"/>'s outline inside a VOID of some other polygon on
        /// this layer? Tested on one vertex of its outline, which is enough because plane artwork
        /// arrives as non-intersecting rings — a shape is wholly inside a void or wholly outside
        /// it.</summary>
        private static bool Enclosed(
            IReadOnlyList<PlanarPolygon> polys, Box[] outer, Box[][] holes, int i)
        {
            var probe = polys[i].Outer[0];
            for (int q = 0; q < polys.Count; q++)
            {
                if (q == i) continue;
                if (!outer[q].Holds(outer[i])) continue;
                var hr = polys[q].HoleRings;
                for (int h = 0; h < hr.Count; h++)
                {
                    if (!holes[q][h].Holds(outer[i])) continue;
                    if (PlanarPolygon.RingContains(hr[h], probe.X, probe.Y)) return true;
                }
            }
            return false;
        }

        /// <summary>True when (x, y) lands on copper that IS the plane.
        ///
        /// <para>Deliberately not <see cref="PlanarPolygon.Contains"/>, and only for the reason a
        /// bound gives: a plane pour carries a void per through-hole, so Contains walks every hole
        /// ring of a ~15,000-vertex polygon for every via on the board. Each ring is skipped by its
        /// own box here instead, and the ring test itself is the SAME even-odd function Contains
        /// calls — there is no second containment rule, only a cheaper way to reach it. Measured on
        /// the reported board: 200 ms to 24 ms over 327 vias.</para></summary>
        public bool Carries(double x, double y)
        {
            foreach (var (poly, box, holes) in _plane)
            {
                if (!box.Holds(x, y)) continue;
                if (!PlanarPolygon.RingContains(poly.Outer, x, y)) continue;

                bool inVoid = false;
                var hr = poly.HoleRings;
                for (int h = 0; h < hr.Count && !inVoid; h++)
                    inVoid = holes[h].Holds(x, y) && PlanarPolygon.RingContains(hr[h], x, y);

                if (!inVoid) return true;
            }
            return false;
        }

        /// <summary>True when any vertex of <paramref name="poly"/>, or its own centroid, lands on
        /// the plane. A drawn footprint is not a point and its centroid can fall in a void the
        /// footprint straddles, so a touch anywhere counts — a via that reaches plane copper is
        /// connected to it.</summary>
        public bool Touches(PlanarPolygon poly)
        {
            double cx = 0, cy = 0;
            foreach (var p in poly.Outer) { cx += p.X; cy += p.Y; }
            if (poly.Outer.Count > 0 && Carries(cx / poly.Outer.Count, cy / poly.Outer.Count)) return true;
            foreach (var p in poly.Outer)
                if (Carries(p.X, p.Y)) return true;
            return false;
        }
    }


    /// <summary>
    /// <b>L9d/D5 — <see cref="ViaShape"/>s become <see cref="PlanarVia"/>s, and the span comes from
    /// the technology rather than from the artwork.</b>
    ///
    /// <para><c>StackupLayer.SpanFromLayer</c>/<c>SpanToLayer</c> have existed since the via-primitive
    /// brief with the note "unread until L6/L9". This is L9. The artwork says WHERE a via is; the
    /// stackup says WHICH TWO CONDUCTORS it joins — which is the right split, because a board plates
    /// every via of a given kind between the same two layers whatever the drawing says.</para>
    ///
    /// <para><b>The footprint is squared, deliberately, and reported.</b> L9c's own mesher findings
    /// are that a via footprint must contribute hard GRIDLINES or the via silently vanishes, and that
    /// it must NOT get the edge grading a conductor rim gets. A round barrel staircased onto the
    /// shared tensor grid would contribute a gridline per facet and multiply the unknown count for no
    /// physics — so the barrel is replaced by the EQUAL-AREA square, which preserves the conducting
    /// cross-section (the quantity a via's own impedance depends on) and costs two gridlines per
    /// axis.</para>
    ///
    /// <para><b>MIM-1 — a via is also a drawn REGION, and that footprint is NOT squared.</b> The
    /// equal-area substitution above exists so a circle nobody drew does not staircase; a rectangle
    /// or polygon drawn on a via-bound layer already IS the footprint, and it reaches the mesher at
    /// the outline the user drew. A MIM capacitor's plate connection is exactly that: a region
    /// nearly as large as the plate itself. Both kinds share every rule below — the span and the
    /// conductivity come from the stackup entry, and the noSpan / unknownLevels / notAdjacent /
    /// toGround / wrongGround accounting is one accounting.</para>
    ///
    /// <para><b>GVIA-1 — a THROUGH via is the one case where the stackup cannot answer alone, and
    /// the artwork decides PER SHAPE.</b> Everything above rests on "a board plates every via of a
    /// given kind between the same two layers", which is true of the BARREL and says nothing about
    /// what the barrel touches on the way. A plated through-hole on a board with an inner ground
    /// plane spans top copper to bottom copper whatever it is for; whether it is a ground stitch or
    /// a signal via is decided by the plane's own artwork — pour copper at that point, or a void.
    /// Both are ordinary and both are in every such board.</para>
    ///
    /// <para>So when an entry's span CROSSES this run's return plane — one named conductor is an
    /// analysis level, the other is below the plane, and the plane lies between them — each drawn
    /// footprint is classified on its own: landing on plane copper makes it a ground attachment,
    /// and landing in a void (or on an isolated island in one) leaves it a via to a conductor this
    /// analysis does not have, which is dropped and counted exactly as before. That is the physics
    /// as well as the request: an unbroken plane decouples the two halves of the board, so the top
    /// half's model is its own metal plus the stitching that reaches the plane, and a via that
    /// passes through a void ends in mid-dielectric where this kernel has no basis to put it.</para>
    ///
    /// <para><b>This fires only where the previous behaviour dropped EVERY via with the wrongGround
    /// note</b> — it cannot change a span that resolves today, and it needs no technology edit: the
    /// `.ctech` already says the barrel goes top to bottom, which is true.</para>
    /// </summary>
    private static List<PlanarVia> BuildVias(
        List<(ViaShape Shape, StackupLayer Entry)> viaShapes,
        List<(PlanarPolygon Poly, StackupLayer Entry)> regionViaPolys,
        List<Band> levels, double perDbu, List<EmFinding> notes, Band? groundBand = null,
        List<Band>? stack = null, PlaneMetal? planeMetal = null,
        Func<int, IReadOnlyList<PlanarPolygon>>? farMetal = null,
        List<PlanarPolygon>[]? levelPolys = null,
        bool mergeViaArrays = true)
    {
        var vias = new List<PlanarVia>();
        var arrayNotes = new List<string>();
        if (viaShapes.Count == 0 && regionViaPolys.Count == 0) return vias;

        // `toGround` counts only the vias whose ENTRY names the plane. A via that got there by
        // crossing is counted by `stitched` and reported by the crossing note, deliberately: both
        // notes firing said "266 vias go to the plane" twice in a row, which is exactly the noise
        // that makes a run's notes unread (owner, 2026-09-12).
        int noSpan = 0, unknownLevels = 0, notAdjacent = 0, toGround = 0, wrongGround = 0;
        int chained = 0, chainedLevels = 0;
        int pointVias = 0, regionVias = 0, regionPolys = 0;
        int stitched = 0, passedThrough = 0, carriedAway = 0;
        var wrongGroundNames = new List<string>();
        string? crossedName = null;
        int crossedFarIndex = -1, crossedLevel = -1;

        // ── Which two terminals does this stackup entry name? ─────────────────────────────────
        //
        // Shared by both artwork kinds ON PURPOSE (MIM-1): the whole point of "the artwork says
        // WHERE, the stackup says WHICH TWO CONDUCTORS" is that the answer cannot depend on how the
        // via was drawn, and a second copy of this block is exactly how it would come to. `count` is
        // how many SHAPES to charge to whichever counter bites, since a region entry stands for
        // several drawn shapes and a point via for one.
        //
        // ── R-gv-6 — a via to the GROUND the kernel actually models ───────────────────────────
        //
        // A backside via names a conductor that is NOT an analysis level, so before L9's own phase
        // gate it fell into `unknownLevels` and was dropped with a note. That behaviour was correct
        // and reported; what was missing was the basis. It is now built — but ONLY when the named
        // conductor is the one the Green's function terminates on. The ground plane this kernel has
        // is the laterally infinite PEC at z = 0, which R-em-4 resolves to exactly one band; a via
        // to some OTHER ground-designated pour is a finite conductor the kernel does not mesh, and
        // turning it into an attachment would silently model a different structure. The refusal must
        // not simply disappear — that is the failure mode L9's own FINDING 2 is about.
        ViaSpan Terminals(StackupLayer entry, int count, out int lower, out int upper)
        {
            lower = upper = 0;

            string? from = entry.SpanFromLayer, to = entry.SpanToLayer;
            if (from is not { Length: > 0 } || to is not { Length: > 0 })
            { noSpan += count; return ViaSpan.Rejected; }

            int a  = levels.FindIndex(b => string.Equals(b.Layer.Name, from, StringComparison.Ordinal));
            int b2 = levels.FindIndex(b => string.Equals(b.Layer.Name, to,   StringComparison.Ordinal));

            if (a < 0 || b2 < 0)
            {
                string missing = a < 0 ? from : to;
                int meshed     = a < 0 ? b2   : a;

                if (meshed < 0) { unknownLevels += count; return ViaSpan.Rejected; }

                if (groundBand is not null &&
                    string.Equals(groundBand.Layer.Name, missing, StringComparison.Ordinal))
                {
                    lower = PlanarVia.GroundTerminal;
                    upper = meshed;
                    toGround += count;
                    return ViaSpan.Fixed;
                }

                // ── GVIA-1 — the barrel CROSSES the return plane, so the artwork decides ────────
                //
                // Narrow on purpose, and every clause earns its place. The far conductor must be a
                // real conductor in this stackup (a name that matches nothing is a technology
                // error, not a through via); the plane must sit wholly BETWEEN the two, which is
                // what makes "it passes through the plane" a statement about this stack rather
                // than about the two names; and there must be plane artwork to read, because with
                // none of it every via would classify the same way and the classification would be
                // a guess wearing a measurement's clothes. Any of those missing and this is the
                // wrongGround refusal it has always been.
                if (groundBand is not null && stack is not null && planeMetal is { Any: true })
                {
                    var far = stack.FirstOrDefault(b =>
                        b.Layer.Kind == StackupKind.Conductor &&
                        string.Equals(b.Layer.Name, missing, StringComparison.Ordinal));

                    if (far is not null &&
                        far.TopM <= groundBand.BottomM + 1e-15 &&
                        groundBand.TopM <= levels[meshed].SheetM + 1e-15)
                    {
                        lower = PlanarVia.GroundTerminal;
                        upper = meshed;
                        crossedName ??= missing;
                        crossedFarIndex = far.Index;
                        crossedLevel    = meshed;
                        return ViaSpan.CrossesPlane;
                    }
                }

                wrongGround += count;
                if (!wrongGroundNames.Contains(missing)) wrongGroundNames.Add(missing);
                return ViaSpan.Rejected;
            }

            lower = Math.Min(a, b2);
            upper = Math.Max(a, b2);

            // ── A VIA THAT SPANS A LEVEL IS A CHAIN OF VIAS, AND THE EXTRACTOR BUILDS IT ───────
            //
            // The vertical basis pairs a cell with the cell DIRECTLY above it, so a barrel from
            // level i to level i+2 has no single basis to live on. Until now it was dropped, and on
            // the shipped MMIC technology that is not an edge case: ticking 'MIM Metal' to model a
            // capacitor is exactly what puts a level between Metal1 and Metal2, and every
            // Metal1-Metal2 post in the design — a spiral's underpass, the MIM capacitor's own
            // output via — went with it. There was no setting that solved both halves at once.
            //
            // THE INTERVENING LEVEL'S METAL IS THE BARREL ITSELF. A post passing through z is
            // conducting metal at z, of exactly the barrel's cross-section, and `AddChain` below
            // puts that footprint on each level it passes before emitting one via per gap. This
            // invents nothing: it states the cross-section the drawn via already has at a height
            // the analysis happens to sample. If the intervening level carries its own metal there,
            // the post genuinely shorts to it — which is what the artwork says and what a real
            // process would build.
            //
            // It cannot change a span that resolves today: `upper == lower + 1` takes the same
            // single-via path it always has, and every existing gate is on that path.
            if (upper != lower + 1)
            {
                if (levelPolys is null) { notAdjacent += count; return ViaSpan.Rejected; }
                chained += count;
                chainedLevels = Math.Max(chainedLevels, upper - lower - 1);
            }
            return ViaSpan.Fixed;
        }

        // One PlanarVia per GAP, and the barrel's own cross-section on every level it passes
        // through. `lower` may be PlanarVia.GroundTerminal, which is not a level index and never
        // spans — the ground paths above return before the adjacency test, so `upper == lower + 1`
        // holds for them and this degenerates to the single Add it replaced.
        void AddSpan(int lo, int hi, List<PlanarPolygon> footprints, double sigmaSm)
        {
            if (lo == PlanarVia.GroundTerminal || hi == lo + 1)
            {
                vias.Add(new PlanarVia(lo, hi, footprints, sigmaSm));
                return;
            }
            for (int i = lo + 1; i < hi; i++) levelPolys![i].AddRange(footprints);
            for (int i = lo; i < hi; i++)
                vias.Add(new PlanarVia(i, i + 1, footprints, sigmaSm));
        }

        // ── GVIA-2 — a via that bypasses the plane: does it CARRY THE STRUCTURE AWAY? ─────────
        //
        // "Landed in a void" and "joins the two outer conductors" are different sets, and only the
        // second one damages the answer. A drill with nothing on the far side is a hole; a via with
        // metal on the analysis level AND on the conductor beyond the plane is a SIGNAL via, and the
        // structure this run solves continues through it into metal the run does not contain — the
        // s-parameters simply stop there. Measured on the reported board: 61 bypass the plane and 60
        // of them are that second kind, so reporting the first number alone would have described
        // the smaller fact.
        //
        // Both halves are tested, never assumed from the span: the stackup says where the barrel
        // LANDS, and whether there is copper there is a question about the artwork.
        void CountBypass(int level, double x, double y)
        {
            passedThrough++;
            if (farMetal is null || crossedFarIndex < 0 || levelPolys is null) return;
            if (!Covers(levelPolys[level], x, y)) return;
            if (!Covers(farMetal(crossedFarIndex), x, y)) return;
            carriedAway++;
        }

        foreach (var (shape, entry) in viaShapes)
        {
            var span = Terminals(entry, 1, out int lower, out int upper);
            if (span == ViaSpan.Rejected) continue;

            // The equal-area square, centred on the via: side = d·√π/2.
            double d = shape.DrillSize * perDbu;
            if (!(d > 0)) d = shape.PadSize * perDbu;
            if (!(d > 0)) continue;
            double half = 0.5 * d * Math.Sqrt(Math.PI) / 2.0;
            double cx = shape.X * perDbu, cy = shape.Y * perDbu;

            // GVIA-1 — a round barrel is tested at its CENTRE, which is the whole of the question
            // for it: an antipad is drawn larger than the drill it clears, so a via either sits in
            // the void or sits on the pour, and no part of the barrel is on the other side of that
            // answer. The drawn footprints below are not points and are tested as areas.
            if (span == ViaSpan.CrossesPlane)
            {
                if (!planeMetal!.Carries(cx, cy)) { CountBypass(upper, cx, cy); continue; }
                stitched++;
            }

            AddSpan(lower, upper,
                [new PlanarPolygon([new EmPoint(cx - half, cy - half), new EmPoint(cx + half, cy - half),
                                    new EmPoint(cx + half, cy + half), new EmPoint(cx - half, cy + half)])],
                entry.SigmaSm);
            pointVias++;
        }

        // ── MIM-1 — the drawn REGIONS, GROUPED BY THEIR STACKUP ENTRY ─────────────────────────
        //
        // One PlanarVia per via entry carrying every footprint drawn on it, rather than one per
        // shape. Two reasons, and the second is a correctness one:
        //
        //   • the span, the conductivity and the ground rule all come from the ENTRY, so every
        //     region on it resolves to the identical pair of terminals — splitting them would be
        //     one identical record per shape;
        //   • the mesher scans every grid cell against a via's polygon list and stops at the FIRST
        //     one that covers it, so two OVERLAPPING footprints in one PlanarVia contribute one
        //     vertical basis to a shared cell. As separate PlanarVias they would each contribute
        //     one, silently doubling the metal in the overlap. A plate connection drawn as several
        //     touching or overlapping rectangles is an ordinary thing to draw.
        //
        // The counters below stay in SHAPES, because that is what the user drew and can go and look
        // at; only the PlanarVia count is per entry.
        foreach (var group in regionViaPolys.GroupBy(r => r.Entry))
        {
            var entry = group.Key;
            int shapeCount = group.Count();

            var span = Terminals(entry, shapeCount, out int lower, out int upper);
            if (span == ViaSpan.Rejected) continue;

            // GVIA-1 — the group still becomes ONE PlanarVia, for the overlap reason above, but it
            // carries only the footprints that reach the plane. Splitting the survivors into one
            // record each would re-introduce exactly the double-counted metal the grouping exists
            // to prevent; dropping the group because some of it passed through would lose the part
            // that stitches.
            List<PlanarPolygon> footprints;
            if (span == ViaSpan.CrossesPlane)
            {
                // ONE pass: each drawn footprint is either kept or counted, never both and never
                // matched back by value — two identical rectangles drawn on top of each other are
                // equal as records and must still be two shapes in the accounting.
                footprints = [];
                foreach (var (poly, _) in group)
                {
                    if (planeMetal!.Touches(poly)) { footprints.Add(poly); continue; }
                    var c = Centroid(poly);
                    CountBypass(upper, c.X, c.Y);
                }

                stitched += footprints.Count;
                if (footprints.Count == 0) continue;
                shapeCount = footprints.Count;
            }
            else footprints = [.. group.Select(g => g.Poly)];

            // ── ICF-5 R-icf5-3 — an array of identical cuts becomes one region, σ scaled by its fill ───────────
            //
            // Each merged array is a record of its own, because its conductivity is the entry's times ITS fill; the
            // footprints left as drawn stay one record as before. PlanarViaArrayMerge refuses a hull another footprint
            // of this entry reaches into, so no metal is counted twice.
            if (mergeViaArrays && footprints.Count >= PlanarViaArrayMerge.MinCuts)
            {
                var (arrays, rest) = PlanarViaArrayMerge.Split(footprints);
                foreach (var a in arrays)
                {
                    AddSpan(lower, upper, [a.Hull], entry.SigmaSm * a.Fill);
                    arrayNotes.Add(string.Create(CultureInfo.InvariantCulture,
                        $"{entry.Name}: {a.Cuts} cuts merged into one region, fill {a.Fill:0.00}, σ × {a.Fill:0.00}"));
                }
                if (arrays.Count > 0)
                {
                    footprints = rest;
                    if (footprints.Count == 0) { regionVias++; regionPolys += shapeCount; continue; }
                }
            }

            AddSpan(lower, upper, footprints, entry.SigmaSm);
            regionVias++;
            regionPolys += shapeCount;
        }

        if (arrayNotes.Count > 0)
            notes.Add(string.Join("; ", arrayNotes) + ". Each array is meshed as its outline with the via's conductivity " +
                      "scaled by the fraction the cuts fill, so its DC resistance is the cuts' own (Merge via arrays, off " +
                      "in the EM setup to mesh every cut).");

        // SHORT, for the warning's own reason (owner, 2026-09-12): a run whose notes are paragraphs
        // is a run whose notes are skipped, and this one fires on every board of this shape. What
        // survives is the two counts, what decided them, and that the technology is fine — the last
        // because "my `.ctech` must be wrong" is the conclusion a user otherwise reaches. Everything
        // cut was either reference material (what an attachment basis IS — the BACKSIDE note's job)
        // or already in the WARNING beside it (what a pass-through costs, and solving the other
        // side). The island clause stays and is worth its length: "the via IS on my gnd layer, why
        // is it not grounded" is the one question this note exists to pre-empt.
        if (stitched > 0 || passedThrough > 0)
            notes.Add(
                $"{stitched} via(s) on this entry stitch to '{groundBand!.Layer.Name}'; " +
                $"{passedThrough} pass through a void in it and are ignored. The entry spans " +
                $"'{crossedName}' on the far side of the plane, so each via was classified from the " +
                "plane's own artwork — copper under it, or a clearance — not from the technology, " +
                "which needs no change." +
                (planeMetal!.Islands > 0
                    ? $" ({planeMetal.Islands} shape(s) on '{groundBand.Layer.Name}' are isolated " +
                      "islands inside a void rather than the plane, so a via landing on one is not " +
                      "grounded.)"
                    : string.Empty));

        // ── GVIA-2 — the one of those two counts that is a WARNING ───────────────────────────
        //
        // Separate note, deliberately, and it is not folded into the sentence above. That one
        // reports a decision the run made correctly; this one reports that the structure does not
        // END where this analysis does, which is the user's problem rather than the extractor's.
        //
        // THREE SENTENCES, and the brevity is the requirement rather than a style preference
        // (owner, 2026-09-12): a designer does not read a paragraph, and a warning nobody reads
        // warns nobody. So it carries only what cannot be worked out from anywhere else — the
        // count, the two conductors, the plane, that they are NOT modelled, and what to do. The
        // reasoning behind it is in this file and in RESOLVED.md, which is where reasoning belongs;
        // resist restating it here, because every clause added costs the sentence that matters.
        if (carriedAway > 0)
            notes.Add(EmFinding.Warn(
                $"{carriedAway} via(s) join '{levels[crossedLevel].Layer.Name}' to " +
                $"'{crossedName}' without touching '{groundBand!.Layer.Name}'. These are signal " +
                "vias, not stitches: they are NOT modelled, so the structure continues where these " +
                "s-parameters stop. Solve the other side as its own run and join them there, or " +
                "analyse a region these vias do not leave."));

        if (toGround > 0)
            notes.Add($"{toGround} of them are BACKSIDE vias, running from a signal level down to " +
                      $"the ground plane '{groundBand!.Layer.Name}'. That plane is the laterally " +
                      "infinite conductor the Green's function handles analytically rather than a " +
                      "meshed level, so each is a half (attachment) basis whose return charge is the " +
                      "plane's own image.");
        // ── EM-SEV R-emsev-2 — A DISCARDED VIA IS A WARNING, and this is the least ambiguous
        //    finding in the whole area. A designer who DREW a via stated a connection; dropping it
        //    severs that connection, and the answer published is for a structure in more pieces than
        //    the one on screen. On the design that prompted EM-SEV this single line was the
        //    difference between an inductor in series with a capacitor and two disconnected islands
        //    of metal — reported, correctly worded, in the same breath and at the same weight as the
        //    core count.
        //
        //    All three of these say the same thing with different reasons for it, so all three move
        //    together. The legitimate ground-pour case above (`stitched`/`toGround`) stays a note:
        //    there the run made a decision and made it right.
        if (wrongGround > 0)
            notes.Add(EmFinding.Warn(
                      $"{wrongGround} via shape(s) span a conductor ({string.Join(", ", wrongGroundNames)}) " +
                      "that is neither an analysis level nor the ground plane this kernel models, and " +
                      "were ignored — so a connection you drew is NOT in this answer. The only " +
                      "non-meshed conductor a via may terminate on is the " +
                      "ground reference R-em-4 resolves — a different ground pour is a finite " +
                      "conductor this kernel does not mesh, and treating it as the infinite plane " +
                      "would solve a structure you did not draw. Add that conductor to this EM " +
                      "setup's analysis levels to model the connection."));

        if (pointVias > 0)
            notes.Add($"{pointVias} via(s) were extracted. Each round barrel is replaced by the " +
                      "EQUAL-AREA square centred on it (side = 0.886 × the drill diameter), which " +
                      "preserves the conducting cross-section the via's own impedance depends on. A " +
                      "staircased circle would contribute a hard gridline per facet to the shared " +
                      "tensor grid every level uses, multiplying the unknown count for no physics.");
        if (regionVias > 0)
            notes.Add($"{regionPolys} drawn region(s) became the footprints of {regionVias} via " +
                      "connection(s), at the outline you drew. A region via is meshed " +
                      "exactly as a point via is — one vertical basis per cell of the shared tensor " +
                      "grid the footprint covers that carries metal on both levels — so a plate " +
                      "connection nearly as large as its plate is an ordinary via, not a special " +
                      "case. Nothing is squared: the equal-area substitution applies to a round " +
                      "barrel, and a drawn outline already is the footprint.");
        if (noSpan > 0)
            notes.Add(EmFinding.Warn(
                      $"{noSpan} via shape(s) were ignored because their stackup via entry names no " +
                      "SpanFrom/SpanTo conductors. Which two levels a via joins is a property of the " +
                      "process, not of the drawing — set the span in the technology editor's Stackup " +
                      "tab. Ignoring it is safer than guessing: a via joining the wrong pair of " +
                      "levels renders perfectly and solves to a wrong answer."));
        if (unknownLevels > 0)
            notes.Add(EmFinding.Warn(
                      $"{unknownLevels} via shape(s) span conductors that are not among this EM " +
                      "setup's analysis levels, and were ignored — the connection they draw is not " +
                      "in this answer. Add those conductors to the analysis levels."));
        // EM-SEV R-emsev-2, the fourth member its own text did not enumerate. It makes the
        // IDENTICAL claim to the three above — a connection the designer drew is not in the answer —
        // and it is the one that fires on the shipped MMIC technology, because adding 'MIM Metal' to
        // the level list is exactly what puts a level between Metal1 and Metal2 and drops every
        // Metal1-Metal2 post in the structure. A spiral's underpass and the shipped MIM capacitor's
        // own output via are both posts, so on that technology the user is told that half their
        // circuit was deleted at the weight of the core count, in the very run they added the plate
        // level to FIX the other half. Warning, for the reason the other three are.
        if (chained > 0)
            notes.Add($"{chained} via shape(s) span {(chainedLevels == 1 ? "a level" : "levels")} " +
                      "between their two terminals and were built as a CHAIN — one vertical basis " +
                      "per gap, with the barrel's own cross-section carried onto each level it " +
                      "passes through. A vertical basis pairs a cell with the cell directly above " +
                      "it, so a post from Metal1 to Metal2 across an intervening plate level is " +
                      "several vias, not one. The connection you drew IS in this answer.");
        if (notAdjacent > 0)
            notes.Add(EmFinding.Warn(
                      $"{notAdjacent} via shape(s) span two levels that are not ADJACENT in the " +
                      "analysis and were ignored — so a connection you drew is NOT in this answer. " +
                      "A vertical basis pairs a cell with the cell directly above it, so a " +
                      "stacked via is a chain of vias — give one via entry per gap, or REMOVE the " +
                      "intervening level from the analysis. Note that removing it is not always " +
                      "available: a level carrying artwork of its own cannot be dropped without " +
                      "deleting that artwork from the answer too."));

        return vias;
    }

    // ── Stackup -> z bands (restated from CrossSectionExtractor, not shared — see the header) ──

    /// <summary>
    /// <b>The analysis levels the PORTS imply: the levels they sit on, plus everything a drawn via
    /// joins to those, intersected with the levels that actually carry artwork.</b>
    ///
    /// <para>Resolution is by LAYER KEY, not by geometry, and that is the whole of it: a port's
    /// <see cref="LabelShape.PortLayer"/> is the conductor it committed to at placement, and its own
    /// drawing layer is what every port placed before that field existed has. Point-in-polygon would
    /// be more general and is deliberately not done here — it would need the flattened artwork, which
    /// does not exist until the levels are known, and the fallback below is already the safe
    /// direction. <c>EmPortExtraction</c> resolves a port geometrically against the finished mesh and
    /// is unaffected; this is only which levels get built.</para>
    ///
    /// <para><b>Empty means "no opinion", never "no levels".</b> A layout with no port labels — which
    /// is what nearly every extraction test hands <see cref="Extract"/> — returns empty here and
    /// takes the artwork rule unchanged.</para>
    /// </summary>
    private static HashSet<int> LevelsThePortsReach(
        IReadOnlyList<LayoutShape>       shapes,
        Dictionary<LayerKey, List<Band>> binding,
        IEnumerable<StackupLayer>        drawnViaEntries,
        List<Band>                       signalBands,
        out int                          portsSeen,
        out int                          portsUnresolved)
    {
        portsSeen = portsUnresolved = 0;

        var seeded = new HashSet<int>();
        foreach (var s in shapes)
        {
            if (s is not LabelShape { IsPort: true } label) continue;
            portsSeen++;

            var band = SignalBandFor(label.PortLayer, binding) ?? SignalBandFor(label.Layer, binding);
            if (band is null) { portsUnresolved++; continue; }
            seeded.Add(band.Index);
        }

        if (seeded.Count == 0) return [];

        // ── Carry the seed across DRAWN vias, to a fixpoint ──────────────────────────────────
        //
        // The artwork says a via is there; the STACKUP says which two conductors it joins
        // (BuildVias' own rule, restated rather than re-derived). Only entries that some shape
        // actually landed on are considered — a via kind declared in the technology and never drawn
        // joins nothing on this board, and letting it pull in a level would put the technology back
        // in charge of what is being solved.
        //
        // A fixpoint rather than one pass because via kinds chain: L1-L2 then L2-L3 reaches L3 from a
        // port on L1, and the loop cost is bounded by the number of levels.
        var spans = drawnViaEntries
            .Where(e => e.SpanFromLayer is { Length: > 0 } && e.SpanToLayer is { Length: > 0 })
            .Select(e => (From: e.SpanFromLayer!, To: e.SpanToLayer!))
            .Distinct()
            .ToList();

        for (bool grew = true; grew;)
        {
            grew = false;
            foreach (var (from, to) in spans)
            {
                var a = signalBands.FirstOrDefault(b => string.Equals(b.Layer.Name, from, StringComparison.Ordinal));
                var b2 = signalBands.FirstOrDefault(b => string.Equals(b.Layer.Name, to, StringComparison.Ordinal));
                if (a is null || b2 is null) continue;          // an end that is ground, or carries nothing
                if (seeded.Contains(a.Index) && seeded.Add(b2.Index)) grew = true;
                if (seeded.Contains(b2.Index) && seeded.Add(a.Index)) grew = true;
            }
        }

        seeded.IntersectWith(signalBands.Select(b => b.Index));
        return seeded;
    }

    /// <summary>RP-1: the conductor stackup entries a return-plane override may legally name, for the
    /// "no layer by that name" refusal. Every conductor, ground-designated or not — R-rp1-4 permits a
    /// non-designated one, and a list that hid the legal choices would teach the wrong rule in the
    /// one message a user reads when they have already got the name wrong.</summary>
    private static string ConductorList(List<Band> stack)
    {
        var names = stack
            .Where(b => b.Layer.Kind == StackupKind.Conductor)
            .OrderByDescending(b => b.TopM)
            .Select(b => $"'{b.Layer.Name}'")
            .ToList();
        return names.Count == 0 ? "(this technology has no conductor stackup layers)"
                                : string.Join(", ", names);
    }

    /// <summary>RP-1: what R-em-4 WOULD have resolved, for the overridden note. Reported because the
    /// interesting thing about an override is the difference it made, and a user comparing two
    /// references cannot otherwise see which one they moved away from. All three outcomes of the
    /// inferred rule are spelled out, the third included: an override can be the only reason a run
    /// happened at all.</summary>
    private static string InferredWouldHaveBeen(Band? inferred, BoundaryCondition bottom,
                                                List<Band> stack)
        => inferred is not null
            ? $"R-em-4 would otherwise have chosen '{inferred.Layer.Name}' at {inferred.TopM * 1e6:G4} µm"
            : bottom == BoundaryCondition.Ground
                ? "no conductor below that level is designated as a ground reference, so the run " +
                  $"would otherwise have taken Stackup.Bottom = Ground at {stack[0].BottomM * 1e6:G4} µm"
                : "no conductor below that level is designated as a ground reference and " +
                  "Stackup.Bottom is not Ground, so without this setting the run would have been " +
                  "refused for having no ground plane at all";

    /// <summary><b>R-em-4's own query, in one place.</b> The highest ground-designated conductor whose
    /// TOP SURFACE is at or below <paramref name="sheetM"/> — the plane a conductor at that height
    /// returns through. Factored out because the incidental-level check above has to ask it of a
    /// level it is considering DISCARDING, and a second spelling of this query would be a second
    /// chance to get R-em-4 wrong.</summary>
    private static Band? HighestGroundBelow(List<Band> stack, double sheetM) => stack
        .Where(b => b.Layer.Kind == StackupKind.Conductor && b.Layer.IsGroundReference && b.TopM <= sheetM)
        .OrderByDescending(b => b.TopM)
        .FirstOrDefault();

    /// <summary>
    /// <b>RP-3 — does the return-plane resolution below reach a USABLE plane in this frame?</b>
    /// Usable means a positive slab: a plane at or above the lowest level leaves nothing to solve
    /// on, which is the zero-height refusal further down rather than an answer.
    ///
    /// <para>It restates the resolution order deliberately and narrowly — the <c>.cem</c>'s own
    /// name first, then R-em-4, then the stackup boundary — because the flip decision has to be
    /// made BEFORE that block runs and asked of a frame that does not exist yet. It answers only
    /// "is there a plane", never which one: every refusal, every note and the plane itself still
    /// come from the one block below, so a disagreement here can cost a flip that was available
    /// but can never produce a plane the run did not resolve.</para>
    ///
    /// <para><paramref name="designated"/> separates a plane the TECHNOLOGY states (a
    /// ground-designated conductor, or one this setup named) from the <c>Stackup.Bottom</c>
    /// boundary fallback — which is what lets a flip that finds a real conductor win over an
    /// orientation that merely finds the bottom of the stack.</para>
    /// </summary>
    private static bool ResolvesAUsablePlane(
        List<Band> stack, List<Band> levels, BoundaryCondition bottom,
        EmExtractionSettings settings, out bool designated)
    {
        designated = false;
        var lowest = levels[0];

        if (settings.GroundStackupLayerName is { Length: > 0 } wanted)
        {
            var named = stack.FirstOrDefault(b =>
                b.Layer.Kind == StackupKind.Conductor &&
                string.Equals(b.Layer.Name, wanted, StringComparison.Ordinal));

            // A name the technology does not have, and a name that is also an analysis level, are
            // both REFUSALS below and neither is helped by a flip — report no plane in either
            // frame so the refusal is the one the user reads.
            if (named is null || levels.Any(b => b.Index == named.Index)) return false;

            designated = true;
            return named.TopM < lowest.SheetM - 1e-15;
        }

        if (HighestGroundBelow(stack, lowest.SheetM) is { } ground)
        {
            designated = true;
            return ground.TopM < lowest.SheetM - 1e-15;
        }

        return bottom == BoundaryCondition.Ground && stack[0].BottomM < lowest.SheetM - 1e-15;
    }

    /// <summary>
    /// <b>RP-3 — the same stack, reflected in a horizontal plane.</b> Every band's z is measured
    /// from <paramref name="datumM"/> downward instead of from the bottom up, so the stackup's top
    /// surface becomes the new zero and the order reverses.
    ///
    /// <para><b>Two things are deliberately NOT mirrored.</b> <see cref="Band.Index"/> is the
    /// stackup position and is carried through untouched — every downstream match (the classified
    /// shapes, the ground pour, a via's terminals) is made on it, and renumbering would silently
    /// re-point all of them. And the analysis SHEET stays on the same NAMED surface of its own band
    /// — bottom stays bottom — which in the flipped frame is the surface facing the plane, so the
    /// modelled height reads as the substrate thickness exactly as
    /// <see cref="ConductorSheetSurface"/> says it should. A pure geometric reflection would put it
    /// on the far side of the metal and quietly add a conductor thickness to every height.</para>
    /// </summary>
    private static List<Band> MirrorStack(List<Band> stack, double datumM) =>
        [.. stack
            .Select(b => new Band(
                b.Layer, datumM - b.TopM, datumM - b.BottomM, b.Index,
                SurfaceOf(b.Layer) == ConductorSheetSurface.Top ? datumM - b.BottomM
                                                                : datumM - b.TopM))
            .OrderBy(b => b.BottomM)];

    /// <summary>The non-ground conductor band a drawing layer binds to, if any — the same question
    /// the classification loop asks of every artwork shape, asked the same way so a port and the
    /// metal under it cannot land on different levels.</summary>
    private static Band? SignalBandFor(LayerKey? key, Dictionary<LayerKey, List<Band>> binding)
        => key is { } k && binding.TryGetValue(k, out var bands)
            ? bands.FirstOrDefault(b => b.Layer.Kind == StackupKind.Conductor && !b.Layer.IsGroundReference)
            : null;

    /// <summary><see cref="SheetM"/> is where this band's zero-thickness ANALYSIS SHEET sits, which
    /// is not the same question as where the band is. Every level-z, slab-height and medium-cut
    /// decision below reads <see cref="SheetM"/>; <see cref="BottomM"/>/<see cref="TopM"/> stay the
    /// band's own extent and are what the absorption arithmetic and the conductor's reported
    /// thickness are written in (MIM-6).</summary>
    private sealed record Band(StackupLayer Layer, double BottomM, double TopM, int Index, double SheetM);

    /// <summary>
    /// Replaces every group of conductor shapes that overlap or touch on one level with their union;
    /// a shape overlapping and touching nothing is returned as the SAME object, in its original order.
    /// </summary>
    /// <summary>
    /// <b>EM-TFR — metal wins.</b> Each film shape with the metal on its own level taken away: the current
    /// in an overlap runs in the metal, and it is what makes a resistor's length the distance between its
    /// contacts' edges. A film wholly under metal leaves nothing, so its run is the metal's alone, to the bit.
    /// The 3D generator takes the same pieces, so both models agree on where the film is.
    /// </summary>
    internal static List<(LayoutShape Shape, int Level)> ClipFilmsToMetal(
        List<(LayoutShape Shape, int Level)> films, List<(LayoutShape Shape, int Level)> metal,
        Technology tech, out int covered)
    {
        var kept = new List<(LayoutShape Shape, int Level)>();
        covered = 0;
        foreach (var (film, level) in films)
        {
            var box = LayoutGeometry.BboxOf(film);
            var operands = new List<LayoutShape> { film };
            foreach (var (m, l) in metal)
            {
                if (l != level || !LayoutBooleans.IsClipperOperand(m)) continue;
                var mb = LayoutGeometry.BboxOf(m);
                if (mb.MaxX < box.MinX || box.MaxX < mb.MinX || mb.MaxY < box.MinY || box.MaxY < mb.MinY) continue;
                operands.Add(m);
            }
            if (operands.Count == 1) { kept.Add((film, level)); continue; }
            var left = LayoutBooleans.Difference(operands, tech).Shapes;
            if (left.Count == 0) covered++;
            foreach (var piece in left) kept.Add((piece, level));
        }
        return kept;
    }

    internal static string FilmsCoveredNote(int covered)
        => $"{covered} resistive film shape(s) lie entirely under metal on their own level, so they carry no " +
           "current and are not in this run: where a film and metal overlap, the cell is metal.";

    /// <summary>The suffix a lifted bridge level carries after its conductor's name.</summary>
    internal const string BridgeLevelSuffix = " (bridge)";

    /// <summary>
    /// BRG. Moves the parts of a bridging conductor that lie under its bridge mask onto a level of their own at the
    /// stated clear height above the conductor below, and returns the posts that join each lifted piece to the metal
    /// it comes down onto: a lip as wide as the clearance, just OUTSIDE the mask (a bridge lands beyond its span, so
    /// nothing lowered reaches toward the metal under it), drawn on both levels and carried as a via between them. A conductor with no mask drawn, or no height stated, is untouched.
    /// </summary>
    private static (List<(LayoutShape Shape, Band Band)> Shapes, List<Band> Levels) SplitBridges(
        List<(LayoutShape Shape, Band Band)> conductorShapes, IReadOnlyList<LayoutShape> allShapes, Technology tech,
        List<Band> stack, List<Band> levels, List<(LayoutShape Shape, StackupLayer Entry)> posts,
        List<EmPoint> feet, double perDbu, List<EmFinding> notes)
    {
        foreach (var lvl in levels.ToList())
        {
            var layer = lvl.Layer;
            if (BridgeClearM(layer, perDbu) is not { } clearM) continue;
            var below = stack.Where(b => b.Layer.Kind == StackupKind.Conductor && b.TopM <= lvl.BottomM + 1e-15)
                             .OrderByDescending(b => b.TopM).FirstOrDefault();
            if (below is null) continue;
            double sheetM = below.TopM + clearM;
            if (sheetM <= lvl.SheetM + 1e-12) continue;          // stated no higher than where it already sits

            var onLevel = conductorShapes.Where(c => c.Band.Index == lvl.Index).Select(c => c.Shape).ToList();
            if (CutAtBridgeMask(layer, onLevel, allShapes, tech, perDbu) is not { } cut) continue;

            var bridgeLayer = new StackupLayer
            {
                Kind = StackupKind.Conductor, Name = layer.Name + BridgeLevelSuffix, ThicknessDbu = layer.ThicknessDbu,
                Material = layer.Material, Epsr = layer.Epsr, TanD = layer.TanD, Mur = layer.Mur, SigmaSm = layer.SigmaSm,
                RoughnessRmsM = layer.RoughnessRmsM, SheetAt = ConductorSheetSurface.Bottom,
            };
            var bridge = new Band(bridgeLayer, sheetM, sheetM + (lvl.TopM - lvl.BottomM), 100_000 + lvl.Index, sheetM);
            var postEntry = new StackupLayer
            {
                Kind = StackupKind.Via, Name = layer.Name + " bridge post", Material = layer.Material,
                SigmaSm = layer.SigmaSm, Fill = ViaFillKind.Solid, SpanFromLayer = layer.Name,
                SpanToLayer = bridgeLayer.Name,
            };

            var next = new List<(LayoutShape Shape, Band Band)>();
            int j = 0;
            foreach (var (shape, band) in conductorShapes)
            {
                if (band.Index != lvl.Index) { next.Add((shape, band)); continue; }
                foreach (var o in cut.OutsideOf[j++]) next.Add((o, band));
            }
            for (int k = 0; k < cut.Inside.Count; k++)
            {
                next.Add((cut.Inside[k], bridge));
                foreach (var (lip, landing, _) in cut.Lips.Where(l => l.Piece == k))
                {
                    AddFeet(lip, landing);
                    next.Add((lip, bridge));
                    posts.Add((lip, postEntry));
                }
            }
            conductorShapes = next;

            // A lip's two edges across the line — on the mask's edge, where the metal below ends and the bridge climbs,
            // and a lip's width outside it, where the bridge ends — are held; its sides lie on the landing metal's own
            // outline away from the mask and are grown like any sidewall.
            void AddFeet(LayoutShape lip, LayoutShape landing)
            {
                var outline = LayoutFlattener.Flatten(landing, LayoutFlattener.ResolveTolDbu(landing, tech));
                foreach (var ring in LayoutFlattener.Flatten(lip, LayoutFlattener.ResolveTolDbu(lip, tech)).Take(1))
                    for (int k = 0, n = ring.Length / 2; k < n; k++)
                    {
                        int k1 = (k + 1) % n;
                        double mx = 0.5 * (ring[2 * k] + ring[2 * k1]), my = 0.5 * (ring[2 * k + 1] + ring[2 * k1 + 1]);
                        if (cut.MaskOutline.Any(r => OnRing(r, mx, my)) || !outline.Any(r => OnRing(r, mx, my)))
                            feet.Add(new EmPoint(mx * perDbu, my * perDbu));
                    }
            }
            levels = [.. levels.Append(bridge).OrderBy(b => b.SheetM)];
            notes.Add(BridgeNote(layer, cut, below.Layer.Name));
            if (BridgeFloatingWarning(layer, cut) is { } floating) notes.Add(EmFinding.Warn(floating));
        }
        return (conductorShapes, levels);
    }

    /// <summary>BRG — a conductor's bridge clearance in metres, when it names a bridge mask and a positive height.</summary>
    internal static double? BridgeClearM(StackupLayer layer, double perDbu)
        => layer is { Kind: StackupKind.Conductor, BridgeWithLayer: { Length: > 0 }, BridgeHeightDbu: { } h } && h > 0 ? h * perDbu : null;

    /// <summary>
    /// BRG — one bridging conductor's shapes cut at its mask: what stays on the level (<see cref="OutsideOf"/>, aligned
    /// with the shapes given), the pieces lifted (<see cref="Inside"/>), and each lifted piece's lips — a strip as wide as
    /// the clearance (at least 1 µm) just outside the mask, on whichever of the level's metal it comes down onto. Every
    /// shape is cut before any lip is formed, so a piece lands on ANY metal of the level outside the mask, not only on
    /// what is left of its own shape: a cell may draw the bridge as its own shape, wholly under the mask, butting onto
    /// separate turns at the mask's edge. Shared by the planar and the 3D extractors, so both lift the same metal.
    /// </summary>
    internal sealed record BridgeCut(string MaskName, double ClearM, List<LayoutShape>[] OutsideOf, List<LayoutShape> Inside,
                                     List<(LayoutShape Lip, LayoutShape Landing, int Piece)> Lips, int Lifted, int Floating,
                                     List<long[]> MaskOutline);

    /// <inheritdoc cref="BridgeCut"/>
    internal static BridgeCut? CutAtBridgeMask(StackupLayer layer, IReadOnlyList<LayoutShape> levelShapes,
                                               IReadOnlyList<LayoutShape> allShapes, Technology tech, double perDbu)
    {
        if (BridgeClearM(layer, perDbu) is not { } clearM) return null;
        string maskName = layer.BridgeWithLayer!;
        var maskKeys = tech.Layers.Where(l => string.Equals(l.Name, maskName, StringComparison.Ordinal))
                                  .Select(l => l.Key).ToHashSet();
        var masks = allShapes.Where(s => maskKeys.Contains(s.Layer) && LayoutBooleans.IsClipperOperand(s)).ToList();
        if (masks.Count == 0) return null;
        var maskUnion = LayoutBooleans.Union(masks, tech).Shapes;
        long lipDbu = Math.Max(1, (long)Math.Round(Math.Max(clearM, 1e-6) / perDbu));

        var outsideOf = new List<LayoutShape>[levelShapes.Count];
        var outsideAll = new List<LayoutShape>();
        var inside = new List<LayoutShape>();
        int lifted = 0;
        for (int i = 0; i < levelShapes.Count; i++)
        {
            var shape = levelShapes[i];
            if (!LayoutBooleans.IsClipperOperand(shape)) { outsideOf[i] = [shape]; continue; }
            var ins = maskUnion.SelectMany(m => LayoutBooleans.Intersect([shape, m], tech).Shapes).ToList();
            if (ins.Count == 0) { outsideOf[i] = [shape]; outsideAll.Add(shape); continue; }
            lifted++;
            var outs = LayoutBooleans.Difference([shape, .. maskUnion], tech).Shapes.ToList();
            foreach (var piece in ins.Concat(outs)) piece.Net = shape.Net;   // the mask carries no net
            outsideOf[i] = outs;
            outsideAll.AddRange(outs);
            inside.AddRange(ins);
        }
        if (lifted == 0) return null;

        // One bridge, or the metal it lands on, may be drawn as several overlapping or butting shapes. Merged before a lip
        // is formed, or every pair of them stands a post of its own in the same place.
        List<LayoutShape> Merged(List<LayoutShape> shapes) =>
            [.. MergeOverlapping([.. shapes.Select(s => (s, 0))], tech, out _, out _, touching: true).Select(x => x.Shape)];
        inside = Merged(inside);
        outsideAll = Merged(outsideAll);

        var lips = new List<(LayoutShape Lip, LayoutShape Landing, int Piece)>();
        int floating = 0;
        for (int k = 0; k < inside.Count; k++)
        {
            bool anyFoot = false;
            foreach (var grown in LayoutBooleans.Offset(inside[k], lipDbu, tech).Shapes)
                foreach (var o in outsideAll)
                    foreach (var lip in LayoutBooleans.Intersect([o, grown], tech).Shapes)
                    {
                        lip.Net = o.Net ?? inside[k].Net;
                        lips.Add((lip, o, k));
                        anyFoot = true;
                    }
            if (!anyFoot) floating++;
        }
        var maskOutline = maskUnion.SelectMany(m => LayoutFlattener.Flatten(m, LayoutFlattener.ResolveTolDbu(m, tech))).ToList();
        return new BridgeCut(maskName, clearM, outsideOf, inside, lips, lifted, floating, maskOutline);
    }

    internal static string BridgeNote(StackupLayer layer, BridgeCut cut, string below)
        => $"{cut.Lifted} shape(s) on '{layer.Name}' cross '{cut.MaskName}' and were lifted there into an air bridge " +
           $"{cut.ClearM * 1e6:G4} µm clear of '{below}', joined to the rest of '{layer.Name}' by {cut.Lips.Count} post(s) " +
           "where the bridge comes down. The space under a bridge is air.";

    internal static string? BridgeFloatingWarning(StackupLayer layer, BridgeCut cut)
        => cut.Floating == 0 ? null :
           $"{cut.Floating} bridge piece(s) on '{layer.Name}' lie wholly under '{cut.MaskName}' and touch no " +
           $"'{layer.Name}' metal outside it, so nothing holds them up: they are solved as floating metal.";

    private static bool OnRing(long[] ring, double x, double y)
    {
        for (int k = 0, n = ring.Length / 2; k < n; k++)
        {
            int k1 = (k + 1) % n;
            double ax = ring[2 * k], ay = ring[2 * k + 1], bx = ring[2 * k1], by = ring[2 * k1 + 1];
            double dx = bx - ax, dy = by - ay, len2 = dx * dx + dy * dy;
            if (len2 == 0) continue;
            double t = ((x - ax) * dx + (y - ay) * dy) / len2;
            if (t < -1e-9 || t > 1 + 1e-9) continue;
            double ex = ax + t * dx - x, ey = ay + t * dy - y;
            if (ex * ex + ey * ey <= 1.0) return true;      // within one DBU
        }
        return false;
    }

    private static List<(LayoutShape Shape, Band Band)> MergeOverlappingCopper(
        List<(LayoutShape Shape, Band Band)> shapes, Technology tech, out int mergedShapes, out int mergedInto)
    {
        // brief-em3d-3: the body is shared with the 3D generator, keyed on the stackup position —
        // which is what `Band.Index` already was here — so both agree on what copper is connected.
        var byIndex = new Dictionary<int, Band>();
        foreach (var (_, band) in shapes) byIndex.TryAdd(band.Index, band);
        return [.. MergeOverlapping([.. shapes.Select(x => (x.Shape, x.Band.Index))], tech,
                                    out mergedShapes, out mergedInto, touching: true)
                  .Select(x => (x.Shape, byIndex[x.Level]))];
    }

    /// <summary>
    /// <b>One conductor, however many shapes drew it</b>: shapes on the same <paramref name="shapes"/>
    /// level that genuinely OVERLAP (common area &gt; 0) are replaced by their union; everything else
    /// passes through untouched, in its original order. The planar extractor's own merge, and the one
    /// the 3D generator calls (brief-em3d-3 R-em3d3-5b) so the two models agree on what is connected.
    /// <para><paramref name="touching"/> (the 3D generator's, brief-em3d-52) also merges shapes that share an EDGE
    /// without overlapping — a line ending exactly on a pad. As separate solids their coplanar faces fuse in the
    /// mesher into one surface no single conductor claims, and the mesh is refused. The planar extractor's call
    /// sets it too (brief PM-1): its mesher joins cells across a shared edge already, but it SIZES the mesh per
    /// polygon, so a conductor drawn as abutting pieces was meshed at the pitch of its narrowest fragment.</para>
    /// </summary>
    internal static List<(LayoutShape Shape, int Level)> MergeOverlapping(
        List<(LayoutShape Shape, int Level)> shapes, Technology tech, out int mergedShapes, out int mergedInto,
        bool touching = false)
    {
        mergedShapes = 0;
        mergedInto = 0;
        int n = shapes.Count;
        var parent = new int[n];
        for (int i = 0; i < n; i++) parent[i] = i;
        int Find(int i) { while (parent[i] != i) i = parent[i] = parent[parent[i]]; return i; }

        var boxes = new Bbox[n];
        var paths = new Clipper2Lib.Paths64?[n];
        var outerOwn = new int?[n];
        for (int i = 0; i < n; i++) boxes[i] = LayoutGeometry.BboxOf(shapes[i].Shape);

        Clipper2Lib.Paths64 PathsOf(int i) =>
            paths[i] ??= LayoutClipper.ToClipperPaths(shapes[i].Shape, LayoutFlattener.ResolveTolDbu(shapes[i].Shape, tech));

        // A sweep in x: only boxes that overlap are ever tested, so a board is not n².
        var order = Enumerable.Range(0, n)
            .Where(i => LayoutBooleans.IsClipperOperand(shapes[i].Shape))
            .OrderBy(i => boxes[i].MinX).ToList();
        var active = new List<int>();
        bool any = false;
        foreach (int i in order)
        {
            active.RemoveAll(j => boxes[j].MaxX < boxes[i].MinX);
            foreach (int j in active)
            {
                if (shapes[j].Level != shapes[i].Level) continue;
                if (boxes[j].MaxY < boxes[i].MinY || boxes[i].MaxY < boxes[j].MinY) continue;
                if (Find(i) == Find(j)) continue;
                var common = Clipper2Lib.Clipper.Intersect(PathsOf(i), PathsOf(j), Clipper2Lib.FillRule.NonZero);
                if (common.Sum(p => System.Math.Abs(Clipper2Lib.Clipper.Area(p))) <= 0 && !(touching && ShareAnEdge(i, j))) continue;
                parent[Find(i)] = Find(j);
                any = true;
            }
            active.Add(i);
        }
        if (!any) return shapes;

        // Two shapes with no common area share an edge exactly when their union has fewer outer rings than the two
        // have between them: an edge of positive length joins them, a corner alone does not.
        // A shape's own ring count is kept once it is known (designer feedback 02): a pour's box meets every pad on it, and
        // re-unioning the pour by itself for each of them was repeated work that dominated this merge on an imported board.
        static int Outer(Clipper2Lib.Paths64 p) => p.Count(q => Clipper2Lib.Clipper.IsPositive(q));
        int OuterOwn(int i) => outerOwn[i] ??= Outer(Clipper2Lib.Clipper.Union(PathsOf(i), Clipper2Lib.FillRule.NonZero));
        bool ShareAnEdge(int i, int j)
        {
            var both = new Clipper2Lib.Paths64(PathsOf(i));
            both.AddRange(PathsOf(j));
            var u = Clipper2Lib.Clipper.Union(both, Clipper2Lib.FillRule.NonZero);
            return Outer(u) < OuterOwn(i) + OuterOwn(j);
        }

        var groups = Enumerable.Range(0, n).GroupBy(Find).ToDictionary(g => g.Key, g => g.ToList());
        var result = new List<(LayoutShape Shape, int Level)>(n);
        var emitted = new HashSet<int>();
        for (int i = 0; i < n; i++)
        {
            int root = Find(i);
            var members = groups[root];
            if (members.Count == 1) { result.Add(shapes[i]); continue; }
            if (!emitted.Add(root)) continue;

            IReadOnlyList<LayoutShape> union;
            try { union = LayoutBooleans.Union(members.Select(m => shapes[m].Shape).ToList(), tech).Shapes; }
            catch (Exception) { foreach (int m in members) result.Add(shapes[m]); continue; }   // leave as drawn

            mergedShapes += members.Count;
            mergedInto   += union.Count;
            foreach (var u in union) result.Add((u, shapes[i].Level));
        }
        return result;
    }

    /// <summary>MIM-6: which surface of its own band a conductor's sheet sits on. Null, and every
    /// non-conductor entry, is <see cref="ConductorSheetSurface.Bottom"/> — today's behaviour.</summary>
    private static ConductorSheetSurface SurfaceOf(StackupLayer l) =>
        l.Kind == StackupKind.Conductor ? l.SheetAt ?? ConductorSheetSurface.Bottom
                                        : ConductorSheetSurface.Bottom;

    /// <summary>R-em-3: <c>Stackup.Layers</c> is ordered TOP to BOTTOM, so the stack accumulates
    /// thickness UPWARD from the bottom — walk the list in reverse. A Via entry contributes no
    /// thickness. Returned bottom-to-top.</summary>
    private static List<Band> BuildStack(Stackup stackup)
    {
        const double perDbu = 1.0 / (StackupDbuPerMicron * 1e6);
        var bands = new List<Band>();
        long y = 0;
        for (int i = stackup.Layers.Count - 1; i >= 0; i--)
        {
            var l = stackup.Layers[i];
            if (l.Kind == StackupKind.Via) continue;
            double bottomM = y * perDbu, topM = (y + l.ThicknessDbu) * perDbu;
            bands.Add(new Band(l, bottomM, topM, i,
                SurfaceOf(l) == ConductorSheetSurface.Top ? topM : bottomM));
            y += l.ThicknessDbu;
        }
        return bands;
    }

    /// <summary>
    /// <b>Via entries are bound SEPARATELY from the z bands, and the reason is a bug L9's own phase
    /// gate found.</b> <see cref="BuildStack"/> skips every <c>StackupKind.Via</c> entry — correctly,
    /// since a via contributes no thickness and has no z band of its own — so a via's drawing layer
    /// never appeared in <see cref="BuildLayerBinding"/>'s map, and the <c>ViaShape</c> branch that
    /// looks for it could never match. <b>Every drawn via was silently ignored and
    /// <see cref="BuildVias"/> was unreachable</b>, which is exactly why it had no test: nothing could
    /// reach it. The two bindings answer different questions (where a layer sits in z, versus which
    /// two conductors a via joins) and are kept apart rather than merged, so the z arithmetic above
    /// stays untouched by anything a via does.
    /// </summary>
    private static Dictionary<LayerKey, StackupLayer> BuildViaBinding(Stackup stackup, out int nonPlated)
    {
        var map = new Dictionary<LayerKey, StackupLayer>();
        nonPlated = 0;
        foreach (var l in stackup.Layers)
        {
            if (l.Kind != StackupKind.Via) continue;

            // GI1 R-gi1-2. THE ONE PLACE a non-plated via is excluded, and deliberately so: this map
            // is the sole route from a drawing layer to a via entry, so both the point-via branch
            // (a ViaShape) and the MIM-1 region branch resolve through it. Filtering here cannot be
            // bypassed by a third kind of via artwork arriving later; filtering at either use site
            // could. Null is plated, so nothing authored before StackupLayer.Plated existed moves.
            if (l.Plated == false) { nonPlated++; continue; }

            foreach (var key in l.DrawingLayers) map.TryAdd(key, l);
        }
        return map;
    }

    /// <summary>
    /// <b>EM-SEV R-emsev-6 — which conductor entries this layout actually DRAWS on, and which ones
    /// its drawn vias land on.</b> No stackup arithmetic, no ports, no mesh: just the two sets a
    /// panel needs to say <i>"'MIM Metal' carries artwork in this layout and is not ticked"</i>
    /// while the dialog is open, rather than after an eleven-minute solve has published the answer
    /// without it.
    ///
    /// <para><b>It lives HERE, next to the binding it reads</b>, and not in the view model. How a
    /// drawing layer binds to a stackup entry is this file's rule — including the two traps a second
    /// copy would miss: a via entry's drawing layer is never in the conductor binding (BuildStack
    /// skips every Via entry), and a NON-PLATED via entry is a hole rather than metal and binds to
    /// nothing at all.</para>
    ///
    /// <para>A label or a bitmap is annotation and counts as nothing, exactly as the extraction
    /// treats it.</para>
    /// </summary>
    public static EmArtworkSurvey SurveyArtwork(IReadOnlyList<LayoutShape> shapes, Technology tech)
    {
        ArgumentNullException.ThrowIfNull(shapes);
        ArgumentNullException.ThrowIfNull(tech);

        var drawnOn    = new HashSet<string>(StringComparer.Ordinal);
        var viaLands   = new HashSet<string>(StringComparer.Ordinal);
        var binding    = BuildLayerBinding(BuildStack(tech.Stackup));
        var viaBinding = BuildViaBinding(tech.Stackup, out _);

        foreach (var s in shapes)
        {
            if (s is LabelShape or BitmapShape) continue;

            if (s is ViaShape vs)
            {
                if (viaBinding.TryGetValue(vs.Layer, out var viaEntry)) AddSpan(viaEntry);
                continue;
            }

            // A region on a via-bound drawing layer is a via FOOTPRINT (MIM-1) — a plate connection
            // is a rectangle, not a point — so it says the same thing about the levels it joins.
            if (viaBinding.TryGetValue(s.Layer, out var regionEntry)) { AddSpan(regionEntry); continue; }

            if (!binding.TryGetValue(s.Layer, out var bands)) continue;
            foreach (var b in bands)
                if (b.Layer.Kind == StackupKind.Conductor) drawnOn.Add(b.Layer.Name);
        }

        return new EmArtworkSurvey(drawnOn, viaLands);

        void AddSpan(StackupLayer entry)
        {
            if (entry.SpanFromLayer is { Length: > 0 } from) viaLands.Add(from);
            if (entry.SpanToLayer   is { Length: > 0 } to)   viaLands.Add(to);
        }
    }

    // ── brief-em3d-3 — the planar rules the 3D generator reuses rather than restates ──────────────
    //
    // Each is a thin door onto a function this file already runs. The 3D generator needs the same
    // answers — where a stackup entry sits in z (the two-DBU-scales rule), which plane a conductor
    // returns through (R-em-4, and RP-3's flip when the plane is above), which copper is one
    // conductor, and how a shape becomes polygons — and a second spelling of any of them would be a
    // 3D model that disagrees with the planar one on exactly the geometry a cross-check compares.

    /// <summary>A non-via stackup entry's z extent, metres, bottom-to-top, with its position in
    /// <c>Stackup.Layers</c>.</summary>
    internal sealed record StackBand(StackupLayer Layer, int Index, double BottomM, double TopM);

    /// <summary><see cref="BuildStack"/>'s answer: every non-via entry, bottom-to-top.</summary>
    internal static IReadOnlyList<StackBand> StackBands(Stackup stackup)
        => [.. BuildStack(stackup).Select(b => new StackBand(b.Layer, b.Index, b.BottomM, b.TopM))];

    /// <summary>
    /// The ground-designated conductor a conductor at stackup position <paramref name="index"/>
    /// returns through: R-em-4's <see cref="HighestGroundBelow"/> in the stackup's own orientation,
    /// else — RP-3 — the same query in the mirrored stack, which finds the nearest designated plane
    /// ABOVE. Null when the stackup designates no plane on either side.
    /// </summary>
    internal static StackupLayer? InferredReturnPlane(Stackup stackup, int index, out bool above)
    {
        above = false;
        var stack = BuildStack(stackup);
        var band = stack.FirstOrDefault(b => b.Index == index);
        if (band is null) return null;
        if (HighestGroundBelow(stack, band.SheetM) is { } below) return below.Layer;

        var mirrored = MirrorStack(stack, stack[^1].TopM);
        var flipped  = mirrored.First(b => b.Index == index);
        if (HighestGroundBelow(mirrored, flipped.SheetM) is { } over) { above = true; return over.Layer; }
        return null;
    }

    /// <summary>The via binding (plated entries only; a non-plated hole is not metal), with the count
    /// of non-plated entries left out.</summary>
    internal static Dictionary<LayerKey, StackupLayer> ViaBinding(Stackup stackup, out int nonPlated)
        => BuildViaBinding(stackup, out nonPlated);

    /// <summary>
    /// <paramref name="shapes"/>, each via followed by its PAD: a disc of <see cref="ViaShape.PadSize"/> on its
    /// <see cref="ViaShape.LandingLayer"/>, when that layer is one <paramref name="isConductor"/> accepts. A via is a
    /// pad and a barrel (<see cref="ViaShape"/>), and the extractors built only the barrel. On a drawn trace that was
    /// harmless, but an imported board's pour has the pad CARVED out of it (<see cref="Interchange.DrillPairingResult.CarvedPads"/>:
    /// the copper moves from the pour to the via), so every stitching via stood in a ring of air and the pour floated:
    /// a designer's notch filter put its inductor's ground pad 4 pF off the plane and the notch did not move. A pad no
    /// wider than its drill adds nothing the barrel does not already cover.
    /// </summary>
    /// <summary>
    /// The drill holes no via stackup entry names, as one sentence and whether it is a warning, or null: shapes on a
    /// drill-purpose layer that no Via entry draws on, and via objects on a layer no stackup entry draws on. They are in
    /// neither the planar nor the 3D model, as a barrel or as a hole, and nothing else said so — an imported board whose
    /// via entries named empty layers while its drills sat on another had no vias in either.
    ///
    /// <para><b>Unless they sit on holes the model already has.</b> A drill DRAWING imported as a drill layer carries a
    /// symbol at every hole plus a legend beside the board; read as missing holes, the advice to name its layer in a via
    /// entry would have doubled every via. When most of the shapes sit on a hole a via entry already draws, they are said
    /// to be that drawing, as a note.</para>
    /// </summary>
    public static (string Text, bool Warning)? UnboundDrillNote(Technology tech, IEnumerable<LayoutShape> shapes)
    {
        if (tech.Stackup is not { } stackup) return null;
        var viaBound = new HashSet<LayerKey>(stackup.Layers.Where(l => l.Kind == StackupKind.Via).SelectMany(l => l.DrawingLayers));
        var anyBound = new HashSet<LayerKey>(stackup.Layers.SelectMany(l => l.DrawingLayers));
        var drill = new HashSet<LayerKey>((tech.Layers ?? []).Where(l => string.Equals(l.Purpose, Interchange.GerberLayerCascade.DrillPurpose,
                                                                                         StringComparison.Ordinal)).Select(l => l.Key));
        var counts = new SortedDictionary<LayerKey, int>(Comparer<LayerKey>.Create((a, b) => (a.Layer, a.Datatype).CompareTo((b.Layer, b.Datatype))));
        var unbound = new List<LayoutShape>();
        var holes = new List<(long X, long Y)>();
        foreach (var s in shapes)
        {
            if (viaBound.Contains(s.Layer))
            {
                if (s is ViaShape v) holes.Add((v.X, v.Y));
                else if (s is not (LabelShape or BitmapShape) && LayoutGeometry.BboxOf(s) is { IsEmpty: false } hb)
                    holes.Add(((hb.MinX + hb.MaxX) / 2, (hb.MinY + hb.MaxY) / 2));
                continue;
            }
            if (drill.Contains(s.Layer) ? s is LabelShape or BitmapShape : s is not ViaShape || anyBound.Contains(s.Layer)) continue;
            counts[s.Layer] = counts.GetValueOrDefault(s.Layer) + 1;
            unbound.Add(s);
        }
        if (counts.Count == 0) return null;
        string Name(LayerKey k) => (tech.Layers ?? []).FirstOrDefault(l => l.Key == k)?.Name is { } n ? $"'{n}' ({k.Layer}/{k.Datatype})" : $"{k.Layer}/{k.Datatype}";
        int total = counts.Values.Sum();
        string where = counts.Count == 1 ? $"on {Name(counts.Keys.Single())}"
                                         : $"({string.Join(", ", counts.Select(c => $"{c.Value} on {Name(c.Key)}"))})";

        // a symbol sits on its hole: its centre within its own half-size of a hole a via entry draws
        int onHoles = 0;
        if (holes.Count > 0)
        {
            var byCell = holes.GroupBy(h => (h.X >> 16, h.Y >> 16)).ToDictionary(g => g.Key, g => g.ToList());
            foreach (var s in unbound)
            {
                var bb = LayoutGeometry.BboxOf(s);
                if (bb.IsEmpty) continue;
                long cx = (bb.MinX + bb.MaxX) / 2, cy = (bb.MinY + bb.MaxY) / 2, r = Math.Max(1, Math.Max(bb.MaxX - bb.MinX, bb.MaxY - bb.MinY) / 2);
                bool on = false;
                for (long gx = (cx - r) >> 16; gx <= (cx + r) >> 16 && !on; gx++)
                    for (long gy = (cy - r) >> 16; gy <= (cy + r) >> 16 && !on; gy++)
                        if (byCell.TryGetValue((gx, gy), out var near)) on = near.Any(h => Math.Abs(h.X - cx) <= r && Math.Abs(h.Y - cy) <= r);
                if (on) onHoles++;
            }
        }
        if (onHoles >= 0.8 * total)
            return ($"{total} shape(s) {where} sit on holes the via layers already have ({onHoles} of them; the rest beside " +
                    "them): a drill drawing's symbols, not holes, and not in the model. Do not add this layer to a via entry — " +
                    "that would drill every hole twice. Give it a drawing purpose in the technology to say what it is.", false);
        return ($"{total} drill hole(s) {where} are named by no via stackup " +
                "entry, so they are not in the model: no barrel and no hole. Add the layer to a via entry's drawing layers on the " +
                "technology's Stackup tab — or, if they are a drill drawing's symbols rather than the holes, import the drill " +
                "files themselves.", true);
    }

    internal static IEnumerable<LayoutShape> WithViaPads(IEnumerable<LayoutShape> shapes, Func<LayerKey, bool> isConductor)
    {
        foreach (var s in shapes)
        {
            yield return s;
            if (s is ViaShape { LandingLayer: { } landing } v && v.PadSize > 0 && v.PadSize > v.DrillSize && isConductor(landing))
                yield return new CircleShape { Layer = landing, Net = v.Net, Cx = v.X, Cy = v.Y, R = v.PadSize / 2 };
        }
    }

    /// <summary>
    /// A shape as the polygons an extraction reads: a width-bearing Path outlined (ANT-1), then the
    /// layout's own flatten at its own tolerance, outer ring plus holes, degenerate rings dropped —
    /// the conductor path's chain in <see cref="Extract"/>, verbatim.
    /// </summary>
    internal static List<PlanarPolygon> ToPolygons(LayoutShape shape, Technology tech, double perDbu)
    {
        var polys = new List<PlanarPolygon>();
        long tol = LayoutFlattener.ResolveTolDbu(shape, tech);
        foreach (var region in RegionsToMesh(shape, tech))
        {
            IReadOnlyList<long[]> rings;
            try { rings = LayoutFlattener.Flatten(region, tol); }
            catch (ArgumentOutOfRangeException) { continue; }
            if (rings.Count == 0 || rings[0].Length < 6) continue;

            var holes = new List<IReadOnlyList<EmPoint>>();
            for (int i = 1; i < rings.Count; i++)
                if (rings[i].Length >= 6) holes.Add(ToPoints(rings[i], perDbu));
            polys.Add(new PlanarPolygon(ToPoints(rings[0], perDbu), holes.Count == 0 ? null : holes));
        }
        return polys;
    }

    /// <summary>Metal on an analysis level crosses a hole in the return plane's artwork that no drill goes through: an opening under a
    /// line, not a via's clearance.</summary>
    private static bool OverAnOpening(IReadOnlyList<LayoutShape> shapes, IReadOnlyList<Band> levels, Band ground, Technology tech)
    {
        var signals = levels.SelectMany(l => l.Layer.DrawingLayers).ToHashSet();
        var drillLayers = ViaSpanResolver.DrillLayerKeys(tech);
        List<(long X, long Y)>? drills = null;
        List<(Bbox Box, LayoutShape Shape)>? metal = null;
        foreach (var plane in shapes)
        {
            if (plane is LabelShape or ViaShape || !ground.Layer.DrawingLayers.Contains(plane.Layer) || signals.Contains(plane.Layer)) continue;
            IReadOnlyList<long[]> rings;
            try { rings = LayoutFlattener.Flatten(plane, LayoutFlattener.ResolveTolDbu(plane, tech)); }
            catch (ArgumentOutOfRangeException) { continue; }
            foreach (long[] ring in rings.Skip(1))
            {
                var path = Clipper2Lib.Clipper.MakePath(ring);
                var b = Clipper2Lib.Clipper.GetBounds(path);
                drills ??= [.. shapes.Where(s => drillLayers.Contains(s.Layer)).Select(LayoutGeometry.BboxOf).Where(d => !d.IsEmpty)
                                     .Select(d => ((d.MinX + d.MaxX) / 2, (d.MinY + d.MaxY) / 2)).OrderBy(d => d.Item1)];
                int first = drills.BinarySearch((b.left, long.MinValue));
                if (drills.Skip(first < 0 ? ~first : first).TakeWhile(d => d.X <= b.right).Any(d => d.Y >= b.top && d.Y <= b.bottom)) continue;
                metal ??= [.. shapes.Where(s => s is not LabelShape and not ViaShape && signals.Contains(s.Layer)).Select(s => (LayoutGeometry.BboxOf(s), s))];
                var hole = new Bbox(b.left, b.top, b.right, b.bottom);
                foreach (var (_, s) in metal.Where(m => m.Box.Intersects(hole)))
                {
                    List<long[]> copper = [];
                    foreach (var region in RegionsToMesh(s, tech))
                        try { copper.AddRange(LayoutFlattener.Flatten(region, LayoutFlattener.ResolveTolDbu(s, tech))); }
                        catch (ArgumentOutOfRangeException) { }
                    if (copper.Count > 0 && Clipper2Lib.Clipper.Intersect([path], [.. copper.Select(r => Clipper2Lib.Clipper.MakePath(r))], Clipper2Lib.FillRule.EvenOdd).Count > 0) return true;
                }
            }
        }
        return false;
    }

    private static Dictionary<LayerKey, List<Band>> BuildLayerBinding(List<Band> stack)
    {
        var map = new Dictionary<LayerKey, List<Band>>();
        foreach (var b in stack)
            foreach (var key in b.Layer.DrawingLayers)
            {
                if (!map.TryGetValue(key, out var list)) map[key] = list = [];
                list.Add(b);
            }
        return map;
    }
    /// <summary>The drawing layers the technology names as a surface role that is never metal (soldermask, paste, silkscreen,
    /// courtyard, assembly, both sides) or as the board outline.</summary>
    private static HashSet<LayerKey> NonElectricalLayers(Technology tech)
    {
        var set = new HashSet<LayerKey>(CircuitRF.Design.Layout.Em3d.Em3dGenerator.BoardOutlineLayers(tech));
        var roles = CircuitRF.Design.Layout.Footprints.SurfaceRoles.For(tech);
        foreach (var side in new[] { roles.Top, roles.Bottom })
            foreach (var key in new[] { side.Soldermask, side.Paste, side.Silkscreen, side.Courtyard, side.Assembly })
                if (key is { } k) set.Add(k);
        // A layer bound to a conductor is metal whatever its name says.
        foreach (var layer in tech.Stackup.Layers)
            foreach (var k in layer.DrawingLayers) set.Remove(k);
        return set;
    }
}
