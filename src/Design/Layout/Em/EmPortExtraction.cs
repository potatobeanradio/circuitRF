// L8e — D3: PORTS COME FROM THE LAYOUT'S OWN `IsPort` LABELS. THERE IS NO NEW SHAPE TYPE.
//
// The obvious answer is a new shape type, and the code already says why it is wrong. `LabelShape`
// has carried an `IsPort` flag since L0a; it persists, survives copy/paste and flatten, is excluded
// from every boolean operation and from Flatten-to-Polygon, and the Label tool sets it to `false`
// with the comment "port placement belongs with the EM work, not here". `LayoutModel.cs` carries a
// whole paragraph explaining why a port is a label with a flag rather than its own type — a port
// label is TEXT the user sees, whereas a `LayoutPin` is CONNECTIVITY (an edge, with a width and an
// outward direction). THIS FILE IS WHAT THAT PROVISION WAS FOR. Do not add a PortShape.
//
// R-em-1 — framework-free. No Avalonia, no SkiaSharp, no document, no canvas.
//
// R-res-5 — THE SIDE IS INFERRED FROM GEOMETRY, THE INFERENCE IS REPORTED, AND AN AMBIGUOUS PORT IS
// REFUSED BY NAME. A PlanarPort needs to know which END of the conductor it is (PlanarPortSide);
// a label carries only a position. Inferring silently and being wrong reverses the direction of
// current into the structure — a hard π in S₂₁, smooth and plausible and invisible in a magnitude
// plot, which is exactly the failure mode L8d's own D1 warns about. So: infer from the nearest
// conductor boundary, SAY what was inferred, and refuse when two boundaries are equally close.
//
// R-res-4 — nothing here writes to the layout. `.clay`'s schema is untouched; a port label is an
// ordinary LabelShape that already round-trips.

using System.Globalization;
using System.Numerics;
using CircuitRF.Design.Layout.Em3d;
using CircuitRF.Engine.Mom;

namespace CircuitRF.Design.Layout.Em;

/// <summary>
/// One numbered port label and what became of it: the resolved <see cref="PlanarPort"/>, or the
/// reason it could not be resolved.
///
/// <para><b>This exists so a panel can LIST a port it cannot solve.</b> Owner request, 2026-08-25:
/// "if any ports aren't touching metal, the .cem editor will not list the ports. I'd like to still
/// see them listed, even if they are not on a conductor (and the .cem gives a warning)." The old
/// behaviour is a direct consequence of <see cref="EmPortExtractionResult.Ports"/> being
/// all-or-nothing — which it must stay, because a port that is not on metal has no location the
/// mesher could honestly place it at, and half a port set is a complete, plausible answer for a
/// structure nobody drew. So the SOLVER's view is unchanged and a second, diagnostic view is added
/// beside it.</para>
/// </summary>
/// <param name="Kind">The type this port RESOLVED to — stated on the label, or inferred from the
/// artwork under it. Carried so the <c>.cem</c>'s port list shows the extractor's own answer rather
/// than asking the same question a second way, which is how the panel and the drawing came to
/// disagree about a port nobody had typed (owner report, 2026-09-14).</param>
public sealed record EmPortRow(int Number, LabelShape Label, PlanarPort? Port, string? Problem,
                               PlanarPortKind Kind = PlanarPortKind.Edge)
{
    public bool Ok => Port is not null;
}

/// <summary>Ports resolved from a layout's port labels, or a refusal that names the offending
/// label — the same R-mom-17 shape every other refusal in this area uses.</summary>
/// <param name="SourceLabels">
/// The label each port came from, <b>index-aligned with <paramref name="Ports"/></b>. Carried because
/// a port's identity in the LAYOUT is its label's own anchor, and nothing else here can say which
/// label became port 3 — a label whose text names no number is auto-numbered in document order, so
/// re-deriving the mapping anywhere else would be a second copy of that ordering, free to drift.
/// The renderer uses it to know which ports to draw as internal delta gaps.
/// </param>
/// <param name="Rows">
/// <b>Every numbered port label, in port order, resolved or not</b> — see <see cref="EmPortRow"/>.
/// On success this is exactly <paramref name="Ports"/> with its labels attached; on a per-port
/// refusal it is the only thing that still knows how many ports the user drew. Empty for the
/// whole-set refusals (no labels at all, a duplicate number, an unusable resolution), which have no
/// port order to report.
/// </param>
public sealed record EmPortExtractionResult(
    IReadOnlyList<PlanarPort> Ports,
    string?                   Refusal,
    IReadOnlyList<string>     Notes,
    IReadOnlyList<LabelShape> SourceLabels,
    IReadOnlyList<EmPortRow>  Rows)
{
    public bool Ok => Refusal is null && Ports.Count > 0;

    public static EmPortExtractionResult No(string refusal, IEnumerable<string>? notes = null)
        => new([], refusal, notes is null ? [] : [.. notes], [], []);
}

public static class EmPortExtraction
{
    /// <summary>
    /// <b>Does this layout carry any port the uniform-line kernel cannot represent — an internal
    /// delta gap, or an internal port to the plane?</b>
    ///
    /// <para><b>The one question that has to be asked BEFORE the kernel is chosen.</b> A uniform line
    /// with an internal port on it is, geometrically, still a uniform cross-section — so the
    /// cross-section extractor accepts it and <c>Auto</c> prefers that kernel, which has no interior
    /// cut, no via, no mesh to put either on, and no way to say so. The port would simply not be
    /// there, and the run would return a complete, plausible answer for a structure without it.</para>
    ///
    /// <para><b>It asks the ARTWORK, which is why it is here and not on <c>EmSetup</c>.</b> It was
    /// <c>EmSetup.DeclaresInternalPort()</c>, reading a list of stated types — so a port that is an
    /// internal port because of where it is DRAWN, with nothing stated, was invisible to it and
    /// <c>Auto</c> would have routed exactly the port this guard exists for to the kernel that
    /// cannot carry it.</para>
    ///
    /// <para>Cheap: no problem, no mesh, no numbering — the question is per-label and the answer does
    /// not depend on which port number a label ends up with.</para>
    /// </summary>
    /// <summary>
    /// <b>Which label is which port NUMBER</b> — D3's rule, on its own, for callers that need the
    /// mapping without extracting: a label whose text names a number keeps it, everything else takes
    /// the lowest free one, in document order.
    ///
    /// <para>Exposed because a port number is an IDENTITY (it indexes the s-parameter matrix, and the
    /// <c>.cem</c>'s per-port impedance list is addressed by it), so a second derivation of it
    /// anywhere would be free to drift. A duplicate explicit number is not reported here — it is a
    /// refusal, and <see cref="Extract"/> is where it is raised with the coordinates that let a user
    /// find both labels; this form keeps the first and is used only where the answer is advisory.</para>
    /// </summary>
    public static IReadOnlyList<(int Number, LabelShape Label)> NumberPorts(IReadOnlyList<LayoutShape> shapes)
    {
        ArgumentNullException.ThrowIfNull(shapes);

        var explicitNumbers = new Dictionary<int, LabelShape>();
        var pending         = new List<LabelShape>();
        int count = 0;
        foreach (var shape in shapes)
        {
            if (shape is not LabelShape { IsPort: true } l) continue;
            count++;
            if (TryNumberOf(l, out int n)) explicitNumbers.TryAdd(n, l);
            else pending.Add(l);
        }
        return AssignNumbers(explicitNumbers, pending, count);
    }

    /// <summary>The second half of <see cref="NumberPorts"/>, shared with <see cref="Extract"/> —
    /// which does its own first half because a duplicate explicit number is a refusal there.</summary>
    private static List<(int Number, LabelShape Label)> AssignNumbers(
        Dictionary<int, LabelShape> explicitNumbers, List<LabelShape> unnumbered, int capacity)
    {
        int next = 1;
        var numbered = new List<(int Number, LabelShape Label)>(capacity);
        foreach (var kv in explicitNumbers) numbered.Add((kv.Key, kv.Value));
        foreach (var l in unnumbered)
        {
            while (explicitNumbers.ContainsKey(next)) next++;
            explicitNumbers[next] = l;
            numbered.Add((next, l));
            next++;
        }
        numbered.Sort((a, b) => a.Number.CompareTo(b.Number));
        return numbered;
    }

    /// <summary>
    /// The refusal <see cref="Extract"/> raises for the first port number two labels both name, or null when every
    /// number is named once. brief-sdl-5 D4: Update Layout from Schematic quotes this rather than holding a check of its
    /// own, so the sentence a run would refuse with is the one the placement reports.
    /// </summary>
    public static string? DuplicateNumberRefusal(IReadOnlyList<LayoutShape> shapes, int dbuPerMicron,
                                                 LayoutUnit displayUnit = LayoutUnit.Um)
    {
        ArgumentNullException.ThrowIfNull(shapes);
        var seen = new Dictionary<int, LabelShape>();
        foreach (var s in shapes)
            if (s is LabelShape { IsPort: true } l && TryNumberOf(l, out int n) && !seen.TryAdd(n, l))
                return DuplicateNumber(n, seen[n], l, dbuPerMicron, displayUnit);
        return null;
    }

    private static string DuplicateNumber(int n, LabelShape first, LabelShape second, int dbuPerMicron, LayoutUnit displayUnit) =>
        $"Two port labels both name port {n}: '{first.Text}' at " +
        $"{Coord(first.X, first.Y, dbuPerMicron, displayUnit)} and '{second.Text}' at " +
        $"{Coord(second.X, second.Y, dbuPerMicron, displayUnit)}. Port numbers index the s-parameter matrix, " +
        "so they have to be distinct — renumber one of them.";

    public static bool AnyNonEdgePort(IReadOnlyList<LayoutShape> shapes)
    {
        ArgumentNullException.ThrowIfNull(shapes);

        var conductorAt = LayoutPortDirection.LookupFor(shapes);
        foreach (var shape in shapes)
            if (shape is LabelShape { IsPort: true } label
                && LayoutPortDirection.KindOf(conductorAt, label) != PlanarPortKind.Edge)
                return true;
        return false;
    }

    /// <summary>
    /// How close a second conductor boundary has to be, as a fraction of <b>the width of the end the
    /// port sits on</b>, before "which end is this?" stops having one answer.
    ///
    /// <para>A label at the exact corner of a rectangle is equidistant from two edges and is genuinely
    /// ambiguous; a label at the middle of one end is not. Five percent is deliberately tight — the
    /// cost of refusing a placeable port is one nudge, and the cost of guessing wrong is a wrong
    /// answer that looks right.</para>
    ///
    /// <para><b>The fraction was originally taken of the conductor's smaller BOUNDING dimension, and
    /// L8's own phase gate is what caught it.</b> For an L-shaped bend the bounding box is
    /// arm × arm, so on the MMIC starter the threshold came out at 5% of 0.995 mm = 49.8 µm — and a
    /// port at the exact centre of the 72 µm line end is 36 µm from the flanking edge, so a correctly
    /// placed port was refused as ambiguous. The scale has to be LOCAL to the end, not global to the
    /// shape; see <see cref="TryInferSide"/> for how it is estimated.</para>
    /// </summary>
    private const double AmbiguityFraction = 0.05;

    /// <summary>
    /// Port labels → <see cref="PlanarPort"/>s, in port-number order.
    /// </summary>
    /// <param name="shapes">The layout's own shapes. Only <see cref="LabelShape"/>s with
    /// <see cref="LabelShape.IsPort"/> are read; everything else is artwork and is ignored here.</param>
    /// <param name="problem">The already-extracted planar problem — its conductor polygons are what
    /// the side inference measures against, in the SAME metre coordinates
    /// <c>PlanarExtractor</c> produced (no translation, no centring: see that file's header).</param>
    /// <param name="dbuPerMicron">The LAYOUT's own resolution, for the label coordinates.</param>
    /// <param name="z0For">Reference impedance for the port with a given 0-based SLOT — that is,
    /// <c>portNumber - 1</c>, <b>not</b> the port's position in the final ordered list. <b>The
    /// impedance lives in the <c>.cem</c> (<c>EmSetup.PortZ0s</c>), never on the shape</b> —
    /// R-cpl-6's list is already per-port and already additive. See <paramref name="kindFor"/> for
    /// why the slot is the port NUMBER and not the position.</param>
    /// <param name="displayUnit">The LAYOUT's own display unit, used for every coordinate this file
    /// prints. Defaults to microns so a headless caller that has no layout to ask keeps the previous
    /// wording exactly.</param>
    /// <b>The port TYPE is not a parameter and must not become one again.</b> It is read from
    /// <c>LabelShape.PortKind</c> through <c>LayoutPortDirection.KindOf</c> — the same call the
    /// renderer, the hit test and the Port tool's ghost make — so the type this drives a port as is
    /// the type the user is looking at. It used to arrive as a <c>kindFor</c> slot lookup into
    /// <c>EmSetup.PortKinds</c>, and an unstated slot answered Edge, which silently drove a port
    /// drawn in the middle of a trace from the trace's end (owner report, 2026-09-14).
    /// <param name="groundPathWidthM">The size of the path an <see cref="PlanarPortKind.Internal"/>
    /// port may grow down to the ground plane where the artwork has no via — the TECHNOLOGY's own
    /// default via size, in metres, which is why it comes from the caller rather than from here.
    /// Null means grow nothing and refuse such a port instead. See <c>PlanarGroundPath</c>.</param>
    /// <param name="technology">The technology, for which conductor level each drawing layer is. A port
    /// whose point has metal on more than one level is resolved to the level its OWN layer names — its
    /// committed <see cref="LabelShape.PortLayer"/>, else the label's drawing layer — when that is one of
    /// them; null resolves no port that way, and such a port is refused as ambiguous.</param>
    /// <param name="analysisLevelsApply">Whether the setup has analysis levels a user can narrow (a planar
    /// setup) — false for a 3D one, whose levels are every signal conductor, so a refusal does not offer a
    /// remedy the panel does not have.</param>
    /// <param name="padToPlane">brief-dfr26-1 R-dfr26-1-2 — a 3D setup's internal (to-ground) port is a vertical sheet
    /// from the pad to the nearest plane, which the 3D generator builds and describes itself: no path to ground is
    /// grown for it, and none of the planar path's notes or refusals about that path is written.</param>
    public static EmPortExtractionResult Extract(
        IReadOnlyList<LayoutShape> shapes,
        PlanarProblem              problem,
        int                        dbuPerMicron,
        Func<int, Complex>?        z0For = null,
        LayoutUnit                 displayUnit = LayoutUnit.Um,
        double?                    groundPathWidthM = null,
        Technology?                technology = null,
        bool                       analysisLevelsApply = true,
        bool                       padToPlane = false)
    {
        ArgumentNullException.ThrowIfNull(shapes);
        ArgumentNullException.ThrowIfNull(problem);

        if (dbuPerMicron <= 0)
            return EmPortExtractionResult.No(
                $"The layout's resolution is {dbuPerMicron} DBU per micron, which is not a usable scale.");

        var labels = new List<LabelShape>();
        foreach (var s in shapes)
            if (s is LabelShape { IsPort: true } l) labels.Add(l);

        if (labels.Count == 0)
            return EmPortExtractionResult.No(
                "This layout has no port labels, so the full-wave planar kernel has nothing to " +
                "drive. Use the Port tool to click each conductor end you want a port on — a port " +
                "label is an ordinary label with its port flag set, so it saves, copies and " +
                "flattens like any other.");

        double perDbu = 1.0 / (dbuPerMicron * 1e6);

        // The artwork the port TYPE is inferred against when a label states none — the shapes-only
        // form, because this is the document, not a canvas: no technology, no layer visibility, no
        // placed-instance resolution. A port's committed PortLayer still narrows it.
        var conductorAt = LayoutPortDirection.LookupFor(shapes);

        // Numbering (D3): a label whose text names a number keeps it; everything else takes the
        // lowest free one, in document order. Auto-numbering from the EXISTING labels is what makes
        // "click an edge, get P1" true without the tool having to know what is already there.
        var explicitNumbers = new Dictionary<int, LabelShape>();
        var pending         = new List<LabelShape>();
        foreach (var l in labels)
        {
            if (TryNumberOf(l, out int n))
            {
                if (explicitNumbers.TryGetValue(n, out var first))
                    return EmPortExtractionResult.No(DuplicateNumber(n, first, l, dbuPerMicron, displayUnit));
                explicitNumbers[n] = l;
            }
            else pending.Add(l);
        }

        var numbered = AssignNumbers(explicitNumbers, pending, labels.Count);

        // ── Side inference, per label ─────────────────────────────────────────────────────────
        var notes  = new List<string>();
        var ports  = new List<PlanarPort>(numbered.Count);
        var owners = new List<LabelShape>(numbered.Count);

        // ── A PORT THAT CANNOT BE RESOLVED IS RECORDED, NOT RETURNED ON ──────────────────────────
        //
        // Owner request, 2026-08-25: "if any ports aren't touching metal, the .cem editor will not
        // list the ports. I'd like to still see them listed, even if they are not on a conductor
        // (and the .cem gives a warning)."
        //
        // This loop used to `return No(...)` at the first port it could not resolve, so a single bad
        // label emptied the panel's whole port list — the user lost sight of the ports they HAD
        // placed at exactly the moment they were trying to fix one of them. It now records the
        // problem against that port's row and carries on, so every drawn port is reported.
        //
        // **`Ports` is still all-or-nothing and the run is still refused.** Below, any problem at all
        // empties `Ports` before returning: a port that is not on metal has no location the mesher
        // could honestly place it at, and a solve over the ports that happened to resolve would be a
        // complete, plausible answer for a structure nobody drew. The refusal TEXT is the first
        // problem found, unchanged, so every existing refusal-wording gate still reads the same
        // sentence.
        var rows   = new List<EmPortRow>(numbered.Count);
        string? firstProblem = null;

        for (int i = 0; i < numbered.Count; i++)
        {
            var (number, label) = numbered[i];
            double x = label.X * perDbu, y = label.Y * perDbu;

            // `number - 1`, not `i`: the reference IMPEDANCE is addressed by the port's own NUMBER,
            // so deleting a port cannot slide every other port's impedance down one slot. (The port
            // TYPE no longer needs this rule at all — it is on the label, and a label cannot slide.)
            int slot = number - 1;

            // LVP-1 — a port between two levels: resolves both levels, the via between them, and adds the port. Returns the
            // refusal, or null once the port is added.
            string? LevelPort(int number, LabelShape label, double x, double y, string returnName, PlanarPortKind kind)
            {
                string at = $"Port {number} ('{Describe(label)}') at {Coord(label.X, label.Y, dbuPerMicron, displayUnit)}";
                int neg = -1;
                for (int i = 0; i < problem.Layers.Count; i++)
                    if (string.Equals(problem.Layers[i].Name, returnName, StringComparison.OrdinalIgnoreCase)) { neg = i; break; }
                string levelsList = string.Join(", ", problem.Layers.Select(l => $"'{l.Name}'"));
                if (neg < 0)
                    return $"{at} returns through '{returnName}', which is not one of this EM setup's conductor levels " +
                           $"({levelsList}). A port between two levels drives metal on both, so both have to be meshed" +
                           (analysisLevelsApply ? ": add '" + returnName + "' to this setup's analysis levels, " : ": ") +
                           "or set the port's Return back to the ground plane.";

                int? ownLevel = OwnLevel(label, problem, technology);
                if (ownLevel is null)
                {
                    var (p0, l0, c0) = NearestPolygon(problem, x, y);
                    var others = c0.Where(li => li != neg).ToList();
                    if (others.Count == 1) ownLevel = others[0];
                    else
                        return others.Count == 0
                            ? $"{at} returns through '{problem.Layers[neg].Name}' and is not on the metal of any other level " +
                              "of this EM setup. Its + terminal is the metal it stands on: move it onto the pad you mean."
                            : $"{at} sits on metal on {others.Count} levels besides its return (" +
                              string.Join(", ", others.Select(i => $"'{problem.Layers[i].Name}'")) + "), and its own layer names " +
                              "none of them. Put the port on the drawing layer of the pad it stands on.";
                }
                int pos = ownLevel.Value;
                if (pos == neg)
                    return $"{at} is on '{problem.Layers[pos].Name}' and returns through the same level. A port between two " +
                           "levels needs the OTHER level as its return; for metal on one level use an internal delta gap " +
                           "with a return conductor.";
                if (PolygonOn(problem, pos, x, y) is null)
                    return $"{at} is a port between '{problem.Layers[pos].Name}' and '{problem.Layers[neg].Name}', and it " +
                           $"is not on the metal of '{problem.Layers[pos].Name}'. Its + terminal is the metal it stands on: " +
                           "move it onto the pad.";
                int lo = Math.Min(pos, neg), hi = Math.Max(pos, neg);

                // The via under the label: drawn (it must join exactly these two levels — LVP-2: every gap between them,
                // as the extractor chains a drawn via spanning several), or grown at the default size.
                var under = problem.ViaList.Where(v => v.Polygons.Any(pg => pg.Contains(x, y))).ToList();
                if (under.FirstOrDefault(v => v.ToGround || v.LowerLayerIndex < lo || v.UpperLayerIndex > hi) is { } other)
                {
                    string joins = other.ToGround
                        ? $"'{problem.Layers[other.UpperLayerIndex].Name}' to the ground plane"
                        : $"'{problem.Layers[other.LowerLayerIndex].Name}' and '{problem.Layers[other.UpperLayerIndex].Name}'";
                    return $"{at} is a port between '{problem.Layers[pos].Name}' and '{problem.Layers[neg].Name}', and it " +
                           $"stands on a via that joins {joins}. The port is the gap in the via between its two levels, so " +
                           "it cannot stand on a via joining a different pair. Move the port, or change its Return.";
                }
                var missing = Enumerable.Range(lo, hi - lo).Where(i => !under.Any(v => v.LowerLayerIndex == i)).ToList();
                bool grow = missing.Count == hi - lo;
                if (!grow && missing.Count > 0)
                    return $"{at} is a port between '{problem.Layers[pos].Name}' and '{problem.Layers[neg].Name}', and the via " +
                           "drawn under it does not reach the whole way: nothing joins " +
                           string.Join(" and ", missing.Select(i => $"'{problem.Layers[i].Name}' to '{problem.Layers[i + 1].Name}'")) +
                           ". Draw the via between the two pads, or delete it and the run builds one.";
                double? width = null;
                if (grow)
                {
                    width = groundPathWidthM ?? (problem.Slab.HeightM > 0 ? 0.25 * problem.Slab.HeightM : null);
                    if (width is not { } w0 || !(w0 > 0))
                        return $"{at} is a port between two levels with no via under it, and there is nothing to build one " +
                               "from: the technology declares no default via size and the substrate has no height. Draw the " +
                               "via between the two pads under the port.";
                    var foot = PlanarGroundPathSquare(x, y, w0);
                    // LVP-2 — a via through a level between them connects to any metal it meets there, so the part would
                    // be connected to that metal too: what was drawn is a clearance, and the run does not invent one.
                    var crossed = PlanarGroundPath.LevelsCrossedToGround(problem, foot, hi).Where(li => li > lo).ToList();
                    if (crossed.Count > 0)
                        return $"{at} is a port between '{problem.Layers[pos].Name}' and '{problem.Layers[neg].Name}', and " +
                               string.Join(" and ", crossed.Select(li => $"'{problem.Layers[li].Name}'")) +
                               $" {(crossed.Count == 1 ? "has" : "have")} metal where the {w0 * 1e6:0.##} µm via the run would " +
                               "build between them passes. A via there connects to that metal, so the part would be connected " +
                               "to it as well. Clear the metal round the port on that layer, as a real via would need, or " +
                               "draw the via yourself if it does connect there.";
                    foreach (int li in new[] { pos, neg })
                        if (!foot.Outer.All(c => problem.Layers[li].Polygons.Any(pg => pg.Contains(
                                c.X + 1e-6 * (x - c.X), c.Y + 1e-6 * (y - c.Y)))))
                            return $"{at} is a port between '{problem.Layers[pos].Name}' and '{problem.Layers[neg].Name}', " +
                                   $"and '{problem.Layers[li].Name}' does not have metal across the whole " +
                                   $"{w0 * 1e6:0.##} µm via the run would build at the port. The port's current runs between " +
                                   "the two levels through that via, so both need metal there: move the port to where the two " +
                                   "pads overlap, or draw the via yourself.";
                    if (groundPathWidthM is null)
                        notes.Add($"Port {number}'s technology declares no default via size, so the via the run builds under " +
                                  $"it between the two levels is {w0 * 1e6:0.##} µm square — a quarter of the substrate " +
                                  "height, a rule of thumb rather than this process's own number. Draw the via where you " +
                                  "want a size you chose.");
                }

                var z0 = z0For?.Invoke(slot) ?? new Complex(50, 0);
                ports.Add(new PlanarPort(number, new EmPoint(x, y), PlanarPortSide.MinX, z0, pos,
                                         Reference: PlanarPortReference.ViaBetweenLevels,
                                         Kind: PlanarPortKind.Internal,
                                         GroundPathWidthM: width,
                                         NegativeLayerIndex: neg));
                owners.Add(label);
                rows.Add(new EmPortRow(number, label, ports[^1], null, kind));
                notes.Add($"{at} is an INTERNAL port between two levels: its + terminal is the metal on " +
                          $"'{problem.Layers[pos].Name}' and its − terminal the metal on '{problem.Layers[neg].Name}', at " +
                          $"{FormatOhms(z0)}. " +
                          (grow ? "There is no via between them under it, so the run builds one and reports its size; the " +
                                  "port is the gap in that via and its inductance is part of what the port sees. "
                                : "It stands on the via you drew between them and drives it. ") +
                          "A part connected across this port connects the two pads. It is not de-embedded.");
                return null;
            }

            // The ONE answer, shared with everything that draws this port. See LayoutPortDirection.KindOf.
            var kind = LayoutPortDirection.KindOf(conductorAt, label);

            // ── LVP-1 — A PORT BETWEEN METAL ON TWO LEVELS ────────────────────────────────────
            //
            // An internal port whose label names a Return level is driven across a via joining the label's level and that
            // one: + on the label's level, − on the other. Its own block because everything below it is about a port whose
            // − terminal is the plane. A 3D setup reads the same field as its sheet's return (Em3dGenerator).
            if (kind != PlanarPortKind.Internal && label.PortReturnLevel is { Length: > 0 } unread)
                notes.Add($"Port {number} ('{Describe(label)}')'s label states a Return of '{unread}', which only an internal port " +
                          $"reads; as {(kind == PlanarPortKind.Edge ? "an edge port" : "an internal delta gap")} it is not read. Make it " +
                          "an internal port to put it between two levels, or clear its Return.");
            if (kind == PlanarPortKind.Internal && !padToPlane && label.PortReturnLevel is { Length: > 0 } returnName)
            {
                if (LevelPort(number, label, x, y, returnName, kind) is { } levelProblem)
                {
                    firstProblem ??= levelProblem;
                    rows.Add(new EmPortRow(number, label, null, levelProblem, kind));
                }
                continue;
            }

            // ── A SHUNT PORT STANDS ON A VIA, AND THE VIA IS WHAT IT DRIVES ───────────────────
            //
            // Asked before anything about the metal, for two reasons. The via names its own level,
            // so the multi-level ambiguity below cannot arise for one; and "there is no via here" is
            // a refusal the user can act on immediately, where letting it fall through to the
            // mesh-time refusal would report it only after a solve was attempted.
            int? viaLevel = null;
            bool grownPath = false;
            double? assumedWidthM = null;
            if (kind == PlanarPortKind.Internal && !padToPlane)
            {
                viaLevel = GroundViaLevelAt(problem, x, y);

                // ── NO VIA THERE IS THE ORDINARY CASE, NOT AN ERROR ──────────────────────────
                //
                // An internal port is placed on the METAL: "here, referenced to ground". The path
                // down to the plane is the solver's problem, not the user's — with a width to build
                // it at (the technology's own default via size) the run grows one and says so
                // (PlanarGroundPath); the port's answer then includes that path, because a port to
                // ground has to get there somehow.
                //
                // Without a width there is nothing to build and the refusal stands, which is what a
                // headless caller with no technology to ask gets.
                grownPath = viaLevel is null;

                // ── A TECHNOLOGY THAT DECLARES NO VIA SIZE STILL WORKS, AND SAYS WHAT IT USED ──
                //
                // The stackup's own Via ENTRIES are not consulted at all here — they carry a fill,
                // a wall and a span, never a diameter — so "the technology declares no via" is not
                // a reason to refuse a port. What the path needs is a WIDTH, and the honest order to
                // ask for one is: the technology's default drill, its default pad, and failing both,
                // a quarter of the substrate height. That last one is a rule of thumb and is
                // reported as one; it lands at the right ORDER on both a PCB and a MMIC (0.4 mm on
                // 1.6 mm FR-4 against a real 0.3 mm drill; 25 µm on a 100 µm GaAs substrate against
                // a real 60 µm one), which is what a default has to do — the exact number is the
                // user's to fix by drawing a via, and the note says so.
                if (grownPath && groundPathWidthM is null)
                {
                    double h = problem.Slab.HeightM;
                    if (h > 0)
                    {
                        assumedWidthM = 0.25 * h;
                        notes.Add(
                            $"Port {number}'s technology declares no default via size, so its path " +
                            $"down to the ground plane was built {assumedWidthM.Value * 1e6:0.##} µm " +
                            "square — a quarter of the substrate height, which is the right order " +
                            "for a real via but is a rule of thumb rather than this process's own " +
                            "number. That path is real metal and its inductance is part of what this " +
                            "port sees: draw a via where you want a size you chose, or give the " +
                            "technology a default via size.");
                    }
                    else
                    {
                        string portProblem =
                            $"Port {number} ('{Describe(label)}') at {Coord(label.X, label.Y, dbuPerMicron, displayUnit)} " +
                            "is an internal port, and there is nothing to build its path to the ground " +
                            "plane from: the artwork has no via under it, the technology declares no " +
                            "default via size, and the substrate has no height to fall back on. An " +
                            "internal port's second terminal is the ground plane, so its current has " +
                            "to reach the plane somehow — draw a via there, or make this an edge or " +
                            "internal delta-gap port, which drive current along the metal instead.";
                        firstProblem ??= portProblem;
                        rows.Add(new EmPortRow(number, label, null, portProblem, kind));
                        continue;
                    }
                }
            }

            var (poly, level, containing) = NearestPolygon(problem, x, y);

            // ── METAL ON TWO LEVELS, AND THE PORT SAYS WHICH ──────────────────────────────────
            //
            // Windows report, 2026-09-26: a two-layer board's 3D view showed nothing, refused with
            // "Port 3 … sits on metal on 2 of this EM setup's 2 conductor levels". The guard below is
            // right for a port that says nothing about its level — but a port placed with the Port tool
            // COMMITS the layer of the metal it was clicked on (PortLayer), and PlanarExtractor already
            // builds the planar levels from exactly that. Only this check never read it, so a port on a
            // top-side trace over bottom-side copper was refused whenever both levels were meshed —
            // always, for a 3D setup, whose levels are every signal conductor. When the port's own layer
            // names one of the levels under it, that is the level: nothing is guessed.
            //
            // The same rule holds at an EDGE, and it is ONE rule (brief-dfr26-1 R-dfr26-1-1). A port exactly on
            // its trace's boundary — an Edge port at the end of a trace, which is where the Port tool puts one — is
            // contained by no polygon of its own level, so the rule above asked only when that level CONTAINED the
            // point and a second rule asked only when NO level did. A ten-layer board's Top Copper edge port over
            // inner ground pours is neither: the pours contain the point, Top Copper does not, and the port was
            // refused as sitting on "8 of 9 levels" — none of them the one it was placed on. On metal is now
            // inside a polygon of the port's own level, or within the reach NearestPolygon accepts as on the metal
            // (half that conductor's characteristic width), whatever any other level has there.
            if (viaLevel is null && OwnLevel(label, problem, technology) is { } own)
            {
                if (PolygonOn(problem, own, x, y) is { } ownPoly)
                {
                    poly = ownPoly;
                    level = own;
                    containing = [own];
                }
                else if (NearestOn(problem, own, x, y) is { } onOwn &&
                         onOwn.Distance <= CharacteristicHalfWidth(onOwn.Poly))
                {
                    poly = onOwn.Poly;
                    level = own;
                    containing = [];
                }
            }

            // Designer feedback round 38 — a port committed to a conductor that is not a level here, over metal on two levels
            // that are. Naming only those two sent the designer looking at layers the port was never on.
            if (poly is not null && containing.Count > 1 && viaLevel is null &&
                OwnConductorOffTheLevels(label, problem, technology) is { } committedElsewhere)
            {
                string portProblem = OffTheLevels(number, label, committedElsewhere, dbuPerMicron, displayUnit);
                firstProblem ??= portProblem;
                rows.Add(new EmPortRow(number, label, null, portProblem, kind));
                continue;
            }

            if (poly is not null && containing.Count > 1 && viaLevel is null)
            {
                string portProblem =
                    $"Port {number} ('{Describe(label)}') at {Coord(label.X, label.Y, dbuPerMicron, displayUnit)} " +
                    $"sits on metal on {containing.Count} of this EM setup's {problem.Layers.Count} conductor " +
                    $"levels (" + string.Join(", ", containing.Select(i => $"'{problem.Layers[i].Name}'")) + "). A " +
                    "port's LEVEL is part of its identity: driving the wrong one drives a different " +
                    "conductor with the same footprint, which produces a complete and plausible " +
                    "answer for a structure that was not drawn. Move the label to a point where only " +
                    "the level you mean carries metal, put it on that level's drawing layer (the Port tool " +
                    "does, placed on the metal you mean)" +
                    (analysisLevelsApply ? ", or narrow this setup's analysis levels." : ".");
                firstProblem ??= portProblem;
                rows.Add(new EmPortRow(number, label, null, portProblem, kind));
                continue;
            }

            if (poly is null)
            {
                string portProblem = OwnConductorOffTheLevels(label, problem, technology) is { } seatedOn
                    ? OffTheLevels(number, label, seatedOn, dbuPerMicron, displayUnit)
                    : $"Port {number} ('{Describe(label)}') at {Coord(label.X, label.Y, dbuPerMicron, displayUnit)} " +
                      "is not on any conductor of this EM setup's signal layers. Move it onto the metal, or check that the " +
                      "artwork it names is on a layer bound to a signal conductor in the technology's stackup.";
                firstProblem ??= portProblem;
                rows.Add(new EmPortRow(number, label, null, portProblem, kind));
                continue;
            }

            // ── LVP-1 R-lvp1-4 — A PATH TO THE PLANE MUST NOT PASS THROUGH ANOTHER LEVEL'S METAL ───────────
            //
            // A grown path is a ground attachment: nothing joins it to metal it crosses on the way down, so its current
            // would run straight through that metal without touching it, and the port would measure a structure that is
            // not the one drawn. Refused by name, with the remedy: the nearest of those levels as its Return.
            if (kind == PlanarPortKind.Internal && !padToPlane && grownPath &&
                (groundPathWidthM ?? assumedWidthM) is { } pathW && pathW > 0 &&
                PlanarGroundPath.LevelsCrossedToGround(problem, PlanarGroundPathSquare(x, y, pathW), level) is { Count: > 0 } crossed)
            {
                var names = crossed.Select(li => $"'{problem.Layers[li].Name}'").ToList();
                int nearest = crossed[^1];
                string portProblem =
                    $"Port {number} ('{Describe(label)}') at {Coord(label.X, label.Y, dbuPerMicron, displayUnit)} " +
                    $"is an internal port to the ground plane on '{problem.Layers[level].Name}', and {string.Join(" and ", names)} " +
                    $"{(crossed.Count == 1 ? "has" : "have")} metal under it. The path the run builds down to the plane " +
                    "would pass through that metal without connecting to it, so the answer would be for a structure that " +
                    "was not drawn. " +
                    $"If the part connects between this metal and the metal on '{problem.Layers[nearest].Name}', set the " +
                    $"port's Return to '{problem.Layers[nearest].Name}' in its Properties. " +
                    "If it goes to ground, draw the via to the plane and clear the metal around it, or move the port.";
                firstProblem ??= portProblem;
                rows.Add(new EmPortRow(number, label, null, portProblem, kind));
                continue;
            }

            // The label's OWN direction wins when it has one, and it says so in the note. A port
            // placed by the Port tool has carried one since 2026-08-09 (seeded from the artwork,
            // then the user's to rotate); a null one is every .clay written before that field
            // existed, and still means "infer it from the geometry" — the R-res-5 path below,
            // unchanged, ambiguity refusal included.

            // ── WHICH END vs WHICH WAY ────────────────────────────────────────────────────────
            //
            // For an EDGE port, PlanarPortSide names the end of the conductor the port is on, and
            // inferring it from the nearest boundary is right because that IS what the label is
            // near. For an INTERNAL delta gap the label sits in the middle of the metal, so "nearest
            // boundary" measures nothing about the port — the quantity that matters is only which
            // way positive current crosses the cut, and the label's own direction is the sole
            // honest source of it. A port at the centre of a conductor is equidistant from all four
            // edges, so the corner-ambiguity refusal below would fire on a correctly placed internal
            // port every time; the refusal it gets instead names what is actually missing.
            PlanarPortSide side;
            bool stated = label.PortDirection is not null;

            // AN INTERNAL VIA PORT's polarity is not a direction in the plane at all: its + terminal is the
            // metal and its − terminal is the ground plane, which is the only reading of a port
            // whose second terminal is the ground reference. There is nothing to state and nothing
            // to infer, so a label that happens to carry a direction is simply not read — asking
            // for one would be asking a question with one answer.
            if (kind == PlanarPortKind.Internal)
            {
                side = PlanarPortSide.MinX;
            }
            else if (kind == PlanarPortKind.InternalDeltaGap && !stated)
            {
                string portProblem =
                    $"Port {number} ('{Describe(label)}') at {Coord(label.X, label.Y, dbuPerMicron, displayUnit)} " +
                    "is an internal delta-gap port with no direction on it. An internal port cuts a " +
                    "gap in the middle of a conductor, so — unlike an edge port — there is no nearby " +
                    "conductor end to infer a direction from, and the direction is what decides which " +
                    "way positive port current crosses the gap. Getting it wrong reverses the sign of " +
                    "everything through this port. Rotate the port to point the way current should " +
                    "flow across the cut.";
                firstProblem ??= portProblem;
                rows.Add(new EmPortRow(number, label, null, portProblem, kind));
                continue;
            }
            else if (stated)
            {
                side = SideFromDirection(label.PortDirection!.Value);
            }
            else if (!TryInferSide(poly, x, y, out side, out string? ambiguity))
            {
                string portProblem =
                    $"Port {number} ('{Describe(label)}') at {Coord(label.X, label.Y, dbuPerMicron, displayUnit)} " +
                    $"{ambiguity} Which end of the conductor a port names decides which way current " +
                    "flows into the structure, so it is never guessed. Rotate the port to point the " +
                    "way current should flow into the structure, or move the label to the middle of " +
                    "the conductor end you mean, clear of the corner.";
                firstProblem ??= portProblem;
                rows.Add(new EmPortRow(number, label, null, portProblem, kind));
                continue;
            }

            // ── RP-2b — WHAT THIS PORT RETURNS THROUGH, WHEN IT IS NOT THE PLANE ─────────────
            //
            // The reference is a property of the port LABEL (R-rp2b-1): a port is drawn in the
            // layout and its return is part of what it IS, so a `.cem` that carried it would split
            // one port's identity across two files. Null — every port drawn before RP-2b, and every
            // port the Port tool still places — is the stackup's ground plane, and this whole block
            // is skipped for it. That is what keeps a ground-referenced run bit-identical.
            //
            // R-rp2b-5/-6: the return point resolves through the SAME NearestPolygon the positive
            // terminal just went through, and both terminals reach the kernel as arguments to the
            // ONE PlanarPort construction below rather than through a second construction path.
            var  reference     = PlanarPortReference.GroundPlane;
            EmPoint? negPoint  = null;
            int?     negLevel  = null;
            string?  negLayerName = null;
            // A label's stated return is the planar kernel's, and every refusal below is about that kernel's standards. A 3D
            // setup builds a lumped sheet instead and takes its return from its own port table, so none of them applies.
            if (padToPlane && label.PortReference is { } planarOnly)
                notes.Add($"Port {number} ('{Describe(label)}') says it returns through {ReferenceName(planarOnly)} on its layout label. " +
                          (planarOnly == LayoutPortReference.CoplanarGround
                              ? "A 3D setup reads that as a same-layer return unless its port table states another."
                              : "That belongs to a planar setup; a 3D setup takes its return from its own port table."));
            if (!padToPlane && label.PortReference is { } wantedReference)
            {
                // ── R-rp2b-7a — AN EDGE PORT CANNOT BE CONDUCTOR-REFERENCED, AND THE USER READS
                // THIS MESSAGE RATHER THAN THE KERNEL'S ──────────────────────────────────────────
                //
                // RP-2a refuses it in the kernel too, and that refusal is the authority on WHY (a
                // coplanar error box needs a coplanar calibration standard, which does not exist).
                // It is caught here as well because the remedy is different at each end: the
                // kernel's is "cut this port as an internal delta gap", and the layout's names
                // where that choice actually lives — the EM setup's own port list.
                if (kind != PlanarPortKind.InternalDeltaGap)
                {
                    string portProblem =
                        $"Port {number} ('{Describe(label)}') at {Coord(label.X, label.Y, dbuPerMicron, displayUnit)} " +
                        (kind == PlanarPortKind.Edge
                            ? "is an EDGE port that returns through drawn metal, and that is refused " +
                              "rather than approximated. An edge port has a feed outside its cut, so it " +
                              "has an error box, and removing that box needs a calibration standard in " +
                              "the port's own reference — a coplanar line, with its own impedance, its " +
                              "own propagation constant and its own static capacitance. The standards " +
                              "this kernel builds are single conductors over the ground plane, so this " +
                              "port would be calibrated against the wrong line and publish s-parameters " +
                              "that are plausible and referenced to nothing. Set this port's type to " +
                              "'Internal delta gap' in the EM setup's port list — an interior cut has no " +
                              "feed, no error box and needs no standard — or clear its return conductor " +
                              "so it returns through the ground plane."
                            : "is an internal port that also names a return conductor to cut. An internal " +
                              "port is a gap in a via, so there is nothing for a second cut to be: its " +
                              "negative terminal is the ground plane, or the metal of another layer when " +
                              "its Return names that layer. Set its type to 'Internal delta gap' if you " +
                              "meant a port between two pieces of metal on one layer, or set it back to " +
                              "Ground plane and choose the other layer as its Return.");
                    firstProblem ??= portProblem;
                    rows.Add(new EmPortRow(number, label, null, portProblem, kind));
                    continue;
                }

                // ── R-rp2b-7b — NO RETURN POINT IS A REFUSAL, NEVER A NEAREST-CONDUCTOR SEARCH ──
                //
                // R-rp2b-10's rule, enforced where it can actually be enforced. Picking the nearest
                // other conductor would be picking WHICH LOOP the answer is about, silently, and on
                // a real board the nearest metal to a line is very often not its return.
                if (label.PortReturn is not { } wantedReturn)
                {
                    string portProblem =
                        $"Port {number} ('{Describe(label)}') at {Coord(label.X, label.Y, dbuPerMicron, displayUnit)} " +
                        $"returns through {ReferenceName(wantedReference)} but does not say WHERE. A " +
                        "port referenced to drawn metal is two cuts driven against each other, so it " +
                        "needs a point on the return conductor as well as one on the signal conductor, " +
                        "and the return is never guessed — the nearest other metal is not the same " +
                        "question as the return path, and getting it wrong changes which loop the " +
                        "answer is about. Select the port and pick its return conductor in the " +
                        "Properties inspector, or clear its reference so it returns through the " +
                        "ground plane.";
                    firstProblem ??= portProblem;
                    rows.Add(new EmPortRow(number, label, null, portProblem, kind));
                    continue;
                }

                double nx = wantedReturn.X * perDbu, ny = wantedReturn.Y * perDbu;
                var (negPoly, nLevel, negContaining) = NearestPolygon(problem, nx, ny);

                if (negPoly is null)
                {
                    string portProblem =
                        $"Port {number} ('{Describe(label)}')'s RETURN terminal, at " +
                        $"{Coord(wantedReturn.X, wantedReturn.Y, dbuPerMicron, displayUnit)}, is not on any " +
                        "conductor this EM setup meshes. A port's return conductor is meshed metal — " +
                        "that is the whole difference between this and returning through the ground " +
                        "plane, which is analytic and laterally infinite. Move the return point onto " +
                        "the metal you mean, or check that its layer is bound to a signal conductor in " +
                        "the technology's stackup and is one of this setup's analysis levels.";
                    firstProblem ??= portProblem;
                    rows.Add(new EmPortRow(number, label, null, portProblem, kind));
                    continue;
                }

                if (negContaining.Count > 1)
                {
                    string portProblem =
                        $"Port {number} ('{Describe(label)}')'s RETURN terminal, at " +
                        $"{Coord(wantedReturn.X, wantedReturn.Y, dbuPerMicron, displayUnit)}, sits on metal on " +
                        $"{negContaining.Count} of this EM setup's {problem.Layers.Count} conductor levels (" +
                        string.Join(", ", negContaining.Select(i => $"'{problem.Layers[i].Name}'")) + "). A port's level " +
                        "is part of its identity and two terminals is two chances to land on the wrong " +
                        "one silently. Move the return point to somewhere only the level you mean " +
                        "carries metal" + (analysisLevelsApply ? ", or narrow this setup's analysis levels." : ".");
                    firstProblem ??= portProblem;
                    rows.Add(new EmPortRow(number, label, null, portProblem, kind));
                    continue;
                }

                // ── R-rp2b-7c — TWO CUTS IN ONE CONDUCTOR IS AN ORDINARY DELTA GAP IN A COSTUME ──
                //
                // Caught on the artwork here (the same polygon), and again on the MESH in the kernel
                // (a 4-connectivity walk, which also catches two polygons the mesher merged). Both
                // are worth having: this one names the layout coordinates the user can act on, and
                // fires before a mesh is ever built.
                if (ReferenceEquals(negPoly, poly))
                {
                    string portProblem =
                        $"Port {number} ('{Describe(label)}') at {Coord(label.X, label.Y, dbuPerMicron, displayUnit)} " +
                        $"and its return terminal at {Coord(wantedReturn.X, wantedReturn.Y, dbuPerMicron, displayUnit)} " +
                        "are on the SAME piece of metal. A port between two cuts of one conductor is " +
                        "an ordinary internal delta gap, which is what this port already is with no " +
                        "return conductor named at all. Pick a genuinely separate conductor as the " +
                        "return, or clear this port's reference.";
                    firstProblem ??= portProblem;
                    rows.Add(new EmPortRow(number, label, null, portProblem, kind));
                    continue;
                }

                reference    = wantedReference == LayoutPortReference.CoplanarGround
                                   ? PlanarPortReference.CoplanarGround
                                   : PlanarPortReference.SecondConductor;
                negPoint     = new EmPoint(nx, ny);
                negLevel     = nLevel;
                negLayerName = problem.Layers[nLevel].Name;
            }

            // ── brief-port-width-planar-and-c3d R-pw1-1 — an edge port narrower than its edge ─────────────────
            //
            // The span the canvas draws as the port's bar and the 3D sheet is built from (EdgePortSheet, with H from the
            // stack), on the conductor end the editor measured. A port using its edge width passes none, which is the
            // planar port exactly as it always was.
            PlanarPortSpan? portSpan = null;
            if (kind == PlanarPortKind.Edge && negPoint is null && !EdgePortSheet.UsesEdgeWidth(label) &&
                LayoutPortDirection.Resolve(conductorAt, label) is { Interior: false } hint)
            {
                var (px, _) = LayoutPortDirection.PerpendicularVector(hint.Direction);
                bool edgeAlongX = px != 0;
                bool portAlongX = side is PlanarPortSide.MinX or PlanarPortSide.MaxX;
                if (edgeAlongX != portAlongX)
                {
                    double centre = edgeAlongX ? hint.PlaneX : hint.PlaneY;
                    double eLo = centre - hint.WidthDbu / 2.0, eHi = centre + hint.WidthDbu / 2.0;
                    double h = EdgePortSheet.HeightToReturnDbu(technology, label.PortLayer ?? label.Layer, dbuPerMicron) ?? 0;
                    var sp = EdgePortSheet.Span(eLo, eHi, edgeAlongX ? label.X : label.Y, h, label.PortWidth, useEdge: false);
                    if (sp.Rule != EdgePortSheetRule.Edge && sp.Width < hint.WidthDbu * (1 - 1e-9))
                    {
                        portSpan = new PlanarPortSpan(sp.Lo * perDbu, sp.Hi * perDbu);
                        string Len(double dbu) => LayoutUnits.Format((long)Math.Round(dbu), displayUnit, dbuPerMicron) +
                                                  " " + LayoutUnits.Suffix(displayUnit);
                        if (!padToPlane && EdgePortSheet.Describe(number, "cut", sp, hint.WidthDbu, Len) is { } why)
                            notes.Add(why);
                    }
                }
            }

            var z0 = z0For?.Invoke(slot) ?? new Complex(50, 0);
            ports.Add(new PlanarPort(number, new EmPoint(x, y), side, z0,
                                     problem.Layers.Count > 1 ? viaLevel ?? level : null,
                                     Reference: reference,
                                     Kind: kind,
                                     GroundPathWidthM: kind == PlanarPortKind.Internal
                                                           ? groundPathWidthM ?? assumedWidthM : null,
                                     NegativeLocation: negPoint,
                                     // Stated only when there is more than one level to be wrong
                                     // about, which is exactly the condition the positive terminal
                                     // above uses. On a one-level mesh both terminals infer, and
                                     // there is one candidate, so the answer is the same either way.
                                     NegativeLayerIndex: problem.Layers.Count > 1 ? negLevel : null,
                                     Span: portSpan)
            {
                // brief-icp-2a — an Uncalibrated Port: a ground-referenced edge port only (D5).
                Uncalibrated = label.PortUncalibrated && kind == PlanarPortKind.Edge && negPoint is null,
            });
            owners.Add(label);
            rows.Add(new EmPortRow(number, label, ports[^1], null, kind));

            if (kind == PlanarPortKind.Internal && padToPlane) continue;
            notes.Add(kind == PlanarPortKind.Internal
                ? $"Port {number} ('{Describe(label)}') at {Coord(label.X, label.Y, dbuPerMicron, displayUnit)} is " +
                  "an INTERNAL port — between the metal there and the ground plane" +
                  (problem.Layers.Count > 1 && (viaLevel ?? level) is var lv
                      ? $", on level {lv} ('{problem.Layers[lv].Name}')" : "") +
                  $", at {FormatOhms(z0)}. Its + terminal is the metal and its − terminal is the " +
                  "plane, so the current it drives leaves the conductor vertically rather than along " +
                  "it, and the direction the label points is not read. " +
                  (grownPath
                      ? "There is no via under it, so the run builds the path down to the plane and " +
                        "reports the size it used; that path is real metal and its inductance is part " +
                        "of what this port sees. "
                      : "It stands on a via you drew, and drives that via. ") +
                  "It is not de-embedded."
                : kind == PlanarPortKind.InternalDeltaGap
                ? $"Port {number} ('{Describe(label)}') at {Coord(label.X, label.Y, dbuPerMicron, displayUnit)} is " +
                  "an INTERNAL delta gap — a cut across the conductor at that point, with metal on " +
                  "both sides" +
                  (problem.Layers.Count > 1 ? $", on level {level} ('{problem.Layers[level].Name}')" : "") +
                  $" — driving current {CurrentDirection(side)} (the port's own direction), at " +
                  $"{FormatOhms(z0)}. It is not de-embedded; the run's own notes say where the gap landed." +
                  // RP-2b/R-rp2b-8 — a port that returns through DRAWN metal says so here, naming
                  // the conductor its return terminal actually landed on. Appended rather than
                  // replacing the sentence above, because everything in that sentence is still true:
                  // this port is still an internal delta gap in the signal conductor. What the
                  // reference adds is a SECOND cut, and the note has to say where.
                  (negPoint is null
                      ? ""
                      : $" It does NOT return through the ground plane: its negative terminal is a " +
                        // "At the same station" is deliberately NOT asserted here. This note is
                        // written before the mesh exists, and whether the two cuts land on one
                        // gridline is something only the resolution can answer — it refuses a
                        // skewed pair by name (RP-2a's R-rp2a-2), which is where that claim belongs.
                        $"second cut in the metal at " +
                        $"{Coord(label.PortReturn!.Value.X, label.PortReturn.Value.Y, dbuPerMicron, displayUnit)}" +
                        (problem.Layers.Count > 1 ? $" on level {negLevel} ('{negLayerName}')" : $" on '{negLayerName}'") +
                        $", which this port names as {ReferenceName(reference)}. The two cuts are " +
                        "driven against each other, so what this port measures is the loop between " +
                        "those two conductors rather than the loop down to the plane. They have to " +
                        "land at the same station: the run refuses a skewed pair by name rather " +
                        "than solving it.")
                : $"Port {number} ('{Describe(label)}') at {Coord(label.X, label.Y, dbuPerMicron, displayUnit)} was " +
                  $"taken to be on the conductor's {SideName(side)} end " +
                  (stated ? "(the port's own direction)" : "(inferred from the nearest conductor boundary)") +
                  (problem.Layers.Count > 1 ? $" of level {level} ('{problem.Layers[level].Name}')" : "") +
                  $", driving current {CurrentDirection(side)}, at {FormatOhms(z0)}." +
                  (ports[^1].Uncalibrated ? " It is an Uncalibrated Port: driven against the ground plane at its cut and not " +
                                            "de-embedded, so its launch is in the result." : ""));
            if (label.PortUncalibrated && !ports[^1].Uncalibrated)
                notes.Add($"Port {number} is marked Uncalibrated, which only an edge port returning through the ground plane " +
                          "can be: an internal port is never calibrated, and this one is solved as it is drawn.");
            // The de-embedding reference plane's position used to be restated on EVERY port note.
            // Dropped (owner request, 2026-08-11): it is a property of the method rather than
            // anything about this port, it never varies, and it belongs in the documentation.
        }

        // brief-dfr33-1 R-dfr33-1-4 (owner decision D2: refuse) — a gap in the port numbers refuses the SET. A
        // Touchstone file numbers its ports by position, so with ports 1, 3, 4 its port 2 is P3, and a schematic's
        // SnP block connects by position. Asked last, so a per-port problem still names its own port first.
        firstProblem ??= NumberGap([.. numbered.Select(p => p.Number)]);

        // Any problem at all refuses the SET — see the accumulator's own note above for why a
        // partial port list must never reach the solver. `Rows` survives either way, which is the
        // whole point: it is the only thing that still knows how many ports the user drew.
        return firstProblem is null
            ? new EmPortExtractionResult(ports, null, notes, owners, rows)
            : new EmPortExtractionResult([], firstProblem, notes, [], rows);
    }

    /// <summary>
    /// <b>The size an internal port's own path to ground is built at: the technology's own default
    /// via.</b> Metres, or null when the technology declares no via size — in which case such a port
    /// is refused rather than given a path of some plausible-looking default, because the path is
    /// real metal whose inductance the answer carries.
    ///
    /// <para>The DEFAULT VIA is the honest choice among the ones available: it is a process
    /// dimension the board would really have, unlike a mesh cell (which would make the port's
    /// inductance a function of the mesh settings) or the substrate height (which is not a via size
    /// at all). A user who wants a different one draws the via.</para>
    /// </summary>
    public static double? DefaultGroundPathWidthM(Technology? tech)
    {
        long dbu = tech?.DefaultViaDrillDbu ?? 0;
        if (dbu <= 0) dbu = tech?.DefaultViaPadDbu ?? 0;
        return dbu > 0 ? dbu / (double)(LayoutUnits.DefaultDbuPerMicron * 1e6) : null;
    }

    /// <summary>
    /// The conductor level of the ground via whose footprint contains this point, or null if no via
    /// to the plane is under it. A via to ANOTHER level is not one of these: an interior via is a
    /// path between two meshed conductors, and a port across it is refused by name in the engine
    /// (<c>PlanarPorts.ViaPortRefusal</c>) for reasons that have nothing to do with this.
    /// </summary>
    /// <summary>LVP-1 — the square footprint a grown path takes (<c>PlanarGroundPath.Square</c>'s), centred on the port.</summary>
    private static PlanarPolygon PlanarGroundPathSquare(double x, double y, double w)
    {
        double h = 0.5 * w;
        return new PlanarPolygon([new EmPoint(x - h, y - h), new EmPoint(x + h, y - h),
                                  new EmPoint(x + h, y + h), new EmPoint(x - h, y + h)]);
    }

    private static int? GroundViaLevelAt(PlanarProblem problem, double x, double y)
    {
        foreach (var via in problem.ViaList)
        {
            if (!via.ToGround) continue;
            foreach (var poly in via.Polygons)
                if (poly.Contains(x, y)) return via.UpperLayerIndex;
        }
        return null;
    }

    // ── Numbering ─────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// brief-dfr33-1 R-dfr33-1-4 — the sentence for port numbers that are not 1…N, or null when they are. Every
    /// sNp writer numbers ports by POSITION (src/Design/RESOLVED.md, DFR33-1), so with ports 1, 3 and 4 the file's
    /// port 2 is P3; the run refuses rather than write a file whose numbers disagree with the layout's.
    /// </summary>
    /// <param name="numbers">The port numbers, in any order.</param>
    public static string? NumberGap(IReadOnlyList<int> numbers)
    {
        var sorted = numbers.Distinct().Order().ToList();
        if (sorted.Count == 0 || sorted[^1] == sorted.Count) return null;

        var missing = Enumerable.Range(1, sorted[^1]).Except(sorted).ToList();
        int firstMoved = Enumerable.Range(0, sorted.Count).First(i => sorted[i] != i + 1);
        string skipped = missing.Count switch
        {
            1 => $"{missing[0]}",
            <= 6 => $"{string.Join(", ", missing.Take(missing.Count - 1))} and {missing[^1]}",
            _ => $"{missing.Count} numbers",
        };
        string total = sorted.Count == 1 ? "the 1 port is" : $"the {sorted.Count} ports are";
        string renumber = sorted.Count == 1 ? "the port 1" : $"the ports 1–{sorted.Count}";
        return $"Port numbers skip {skipped}: {total} {Ranges(sorted)}, and a Touchstone file numbers its ports by " +
               $"position, so its port {firstMoved + 1} would be port {sorted[firstMoved]}. Renumber {renumber} " +
               "so the file and the layout agree.";

        static string Ranges(List<int> n)
        {
            var parts = new List<string>();
            for (int i = 0; i < n.Count;)
            {
                int j = i;
                while (j + 1 < n.Count && n[j + 1] == n[j] + 1) j++;
                parts.Add(j == i ? $"{n[i]}" : j == i + 1 ? $"{n[i]}, {n[j]}" : $"{n[i]}–{n[j]}");
                i = j + 1;
            }
            return string.Join(", ", parts);
        }
    }

    /// <summary>
    /// Accepts <c>1</c>, <c>P1</c>, <c>p1</c>, <c>#1</c>, <c>Port 1</c>. Anything else is a name
    /// rather than a number and is auto-numbered instead — a user who labels a port "gate" gets a
    /// port, not a refusal.
    /// </summary>
    internal static bool TryParseNumber(string? text, out int number)
        => TryParseNumberCore(text, out number);

    /// <summary>
    /// A port label's number: the one a component port states apart from its text (brief-lcp-1 R-lcp1-5 — its text is the
    /// part's name, which may read as a number, P1), else <see cref="TryParseNumber"/> of its text.
    /// </summary>
    internal static bool TryNumberOf(LabelShape label, out int number)
        => EmPlanarComponentPorts.StatedNumber(label, out number) || TryParseNumber(label.Text, out number);

    private static bool TryParseNumberCore(string? text, out int number)
    {
        number = 0;
        if (text is null) return false;

        string t = text.Trim();
        if (t.StartsWith("port", StringComparison.OrdinalIgnoreCase)) t = t[4..].TrimStart();
        else if (t.Length > 0 && (t[0] is 'P' or 'p' or '#'))         t = t[1..].TrimStart();

        return int.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out number)
               && number > 0;
    }

    // ── Side inference ────────────────────────────────────────────────────────────────────────

    /// <summary>The conductor polygon the label sits in, or — when it sits in none — the nearest one
    /// by bounding box. Null when the geometry is empty.</summary>
    /// <summary>
    /// The conductor a port label names, and — L9d/D2 — WHICH LEVEL it is on.
    ///
    /// <para>A port's level is part of its identity, and with more than one level a label can sit on
    /// metal on several of them. The level is inferred from the polygon the label actually lands on
    /// rather than from the label's own drawing layer, because a port label is annotation and is
    /// routinely drawn on a marker layer that names no conductor at all. Landing on more than one
    /// level is genuinely ambiguous and is reported here rather than picked.</para>
    ///
    /// <para><b>LEVELS are counted, not polygons</b> (owner report, 2026-09-17: a layout holding
    /// metal drawn over the same metal was refused, and the question asked was why a setup should
    /// object to artwork that would be perfectly acceptable if manufactured). Counting polygons made two overlapping
    /// shapes on ONE level read as "on 2 of this EM setup's 1 conductor levels", a sentence that
    /// cannot be true and that refused a layout with nothing wrong with it. Nothing about the
    /// ambiguity this guards against is present there: the level is the same either way, and the
    /// mesher rasterises a level's polygons into cell OCCUPANCY, so coincident copies of a conductor
    /// produce exactly the mesh one copy produces (measured: 297 cells, 552 bases, identical). Metal
    /// over metal on one level is a drawing habit, not a structure — the ambiguity is between
    /// LEVELS, which is what the message was always about.</para>
    /// </summary>
    /// <returns><c>Levels</c> is every conductor level whose metal CONTAINS the point, lowest first;
    /// empty when the point is off the metal and <c>Poly</c> is the nearest conductor instead.</returns>
    /// <summary>The conductor level a port's own layer names — its committed PortLayer, else the label's
    /// drawing layer — by the technology's stackup, or null when neither names a level of this problem.</summary>
    private static int? OwnLevel(LabelShape label, PlanarProblem problem, Technology? technology)
    {
        if (technology is null) return null;
        foreach (var key in new[] { label.PortLayer, (LayerKey?)label.Layer })
        {
            if (key is not { } k) continue;
            var conductor = technology.Stackup.Layers.FirstOrDefault(l => l.Kind == StackupKind.Conductor && l.DrawingLayers.Contains(k));
            if (conductor is null) continue;
            for (int i = 0; i < problem.Layers.Count; i++)
                if (problem.Layers[i].Name == conductor.Name) return i;
        }
        return null;
    }

    /// <summary>The stackup conductor a port's committed <see cref="LabelShape.PortLayer"/> names, when that
    /// conductor is NOT one of this problem's levels — the port seated on a ground plane, or on metal this
    /// setup does not mesh. Null when it names no conductor, or one that is a level.</summary>
    private static StackupLayer? OwnConductorOffTheLevels(LabelShape label, PlanarProblem problem, Technology? technology)
    {
        if (technology is null || label.PortLayer is not { } k) return null;
        var conductor = technology.Stackup.Layers.FirstOrDefault(l => l.Kind == StackupKind.Conductor && l.DrawingLayers.Contains(k));
        if (conductor is null) return null;
        for (int i = 0; i < problem.Layers.Count; i++)
            if (problem.Layers[i].Name == conductor.Name) return null;
        return conductor;
    }

    /// <summary>A port committed to a conductor this setup does not treat as a level: where it is and how to re-seat it.</summary>
    private static string OffTheLevels(int number, LabelShape label, StackupLayer conductor, int dbuPerMicron, LayoutUnit displayUnit) =>
        $"Port {number} ('{Describe(label)}') at {Coord(label.X, label.Y, dbuPerMicron, displayUnit)} " +
        "is not on any conductor of this EM setup's signal layers. " +
        $"It is committed to '{conductor.Name}'" +
        (conductor.IsGroundReference ? ", a ground reference, which a port returns through rather than drives. " : ", which is not one of them. ") +
        "Drag it onto the end of the signal trace it belongs to — that re-seats it on that trace's layer.";

    /// <summary>The polygon of level <paramref name="level"/> whose boundary is nearest the point, and how far.</summary>
    private static (PlanarPolygon Poly, double Distance)? NearestOn(PlanarProblem problem, int level, double x, double y)
    {
        (PlanarPolygon Poly, double Distance)? best = null;
        foreach (var p in problem.Layers[level].Polygons)
        {
            double d = BoundaryDistance(p, x, y);
            if (best is null || d < best.Value.Distance) best = (p, d);
        }
        return best;
    }

    /// <summary>A polygon of level <paramref name="level"/> that contains the point, or null.</summary>
    private static PlanarPolygon? PolygonOn(PlanarProblem problem, int level, double x, double y)
        => problem.Layers[level].Polygons.FirstOrDefault(p => p.Contains(x, y));

    private static (PlanarPolygon? Poly, int Level, IReadOnlyList<int> Levels) NearestPolygon(
        PlanarProblem problem, double x, double y)
    {
        PlanarPolygon? best = null, contained = null;
        int bestLevel = 0, containedLevel = 0;
        List<int>? containingLevels = null;
        double bestD = double.PositiveInfinity;

        for (int li = 0; li < problem.Layers.Count; li++)
        {
            bool thisLevelContains = false;
            foreach (var p in problem.Layers[li].Polygons)
            {
                if (p.Contains(x, y))
                {
                    thisLevelContains = true;
                    if (contained is null) { contained = p; containedLevel = li; }
                    continue;
                }
                double d = BoundaryDistance(p, x, y);
                if (d < bestD) { bestD = d; best = p; bestLevel = li; }
            }
            if (thisLevelContains) (containingLevels ??= []).Add(li);
        }

        if (contained is not null) return (contained, containedLevel, containingLevels!);
        if (best is null) return (null, 0, []);

        // A label a long way off the metal is not "nearly on" it. The mesher would place the port on
        // whatever cell the transverse coordinate happens to fall in, which is a silent wrong answer.
        //
        // ── BOTH HALVES OF THIS TEST WERE MEASURED WRONG, AND ONE OF THEM UNBOUNDEDLY ────────
        //
        // Owner report, 2026-08-25: "if I move Port 1 or Port 3 off the metal, I get no live update
        // for bad port (but I do get a warning for port 2)."
        //
        // The distance was to the polygon's BOUNDING BOX and the reach was half that box's smaller
        // side. For a convex shape that is merely loose; **for a concave one it is unbounded** — an
        // L or a tee's bounding box spans its own empty notch, so a port dragged into the notch
        // measures a distance of exactly ZERO and is accepted however far it is from any copper.
        // Measured on the reporter's tee: a label at the far corner of the notch, 1.2 mm from the
        // nearest metal, resolved silently. That is the asymmetry in the report — port 2 sat at the
        // far end, where moving it leaves the bounding box at once, while ports 1 and 3 flank the
        // notch and could never leave it.
        //
        // This is the SAME class of mistake AmbiguityFraction's own note records having made once
        // already: a scale taken from the whole shape's bounding box rather than from the metal.
        // Both are now local to the conductor — the distance is to its actual BOUNDARY, and the reach
        // is Area/Perimeter, which for a strip of width w and length L >> w is w/2. "Within half a
        // trace width of the metal" is a sentence about the conductor; "within half the smaller side
        // of everything this polygon spans" was a sentence about the drawing.
        double reach = CharacteristicHalfWidth(best);
        return bestD <= Math.Max(reach, 0) ? (best, bestLevel, []) : (null, 0, []);
    }

    /// <summary>Distance from a point OUTSIDE <paramref name="poly"/> to its nearest boundary
    /// point — the outer ring's segments and every hole's, since a label in a hole is outside the
    /// metal and the hole wall is the nearest copper to it.</summary>
    internal static double BoundaryDistance(PlanarPolygon poly, double x, double y)
    {
        double best = RingDistance(poly.Outer, x, y);
        foreach (var h in poly.HoleRings) best = Math.Min(best, RingDistance(h, x, y));
        return best;
    }

    private static double RingDistance(IReadOnlyList<EmPoint> ring, double x, double y)
    {
        double best = double.PositiveInfinity;
        int n = ring.Count;
        for (int i = 0, j = n - 1; i < n; j = i++)
        {
            var a = ring[j];
            var b = ring[i];
            double vx = b.X - a.X, vy = b.Y - a.Y;
            double len2 = vx * vx + vy * vy;
            double t = len2 > 0 ? ((x - a.X) * vx + (y - a.Y) * vy) / len2 : 0;
            t = t < 0 ? 0 : t > 1 ? 1 : t;
            double dx = x - (a.X + t * vx), dy = y - (a.Y + t * vy);
            double d = Math.Sqrt(dx * dx + dy * dy);
            if (d < best) best = d;
        }
        return best;
    }

    /// <summary>
    /// Half the conductor's own characteristic width: <c>Area / Perimeter</c>, which for a strip of
    /// width <c>w</c> and length <c>L >> w</c> is exactly <c>w/2</c> and for a square pad of side
    /// <c>s</c> is <c>s/4</c>. Unlike a bounding-box dimension it does not grow when the SAME trace
    /// is drawn longer, or bent, which is the property the reach needs.
    /// </summary>
    internal static double CharacteristicHalfWidth(PlanarPolygon poly)
    {
        double perimeter = RingLength(poly.Outer);
        foreach (var h in poly.HoleRings) perimeter += RingLength(h);
        return perimeter > 0 ? poly.Area() / perimeter : 0;
    }

    private static double RingLength(IReadOnlyList<EmPoint> ring)
    {
        double s = 0;
        int n = ring.Count;
        for (int i = 0, j = n - 1; i < n; j = i++)
            s += Math.Sqrt((ring[i].X - ring[j].X) * (ring[i].X - ring[j].X) +
                           (ring[i].Y - ring[j].Y) * (ring[i].Y - ring[j].Y));
        return s;
    }

    /// <summary>
    /// Which end of the conductor the label names, from its distance to the four sides of that
    /// conductor's own bounding box. Returns false — with the ambiguity worded — when the two
    /// nearest sides are within <see cref="AmbiguityFraction"/> of each other.
    /// </summary>
    internal static bool TryInferSide(PlanarPolygon poly, double x, double y,
                                      out PlanarPortSide side, out string? ambiguity)
    {
        var (x0, y0, x1, y1) = poly.Bounds();

        Span<double> d =
        [
            Math.Abs(x - x0),   // MinX
            Math.Abs(x1 - x),   // MaxX
            Math.Abs(y - y0),   // MinY
            Math.Abs(y1 - y),   // MaxY
        ];
        PlanarPortSide[] sides =
            [PlanarPortSide.MinX, PlanarPortSide.MaxX, PlanarPortSide.MinY, PlanarPortSide.MaxY];

        int best = 0, runner = -1;
        for (int i = 1; i < 4; i++) if (d[i] < d[best]) best = i;
        for (int i = 0; i < 4; i++) if (i != best && (runner < 0 || d[i] < d[runner])) runner = i;

        // The scale is the width of the END the port sits on, not the size of the whole conductor:
        // twice the label's distance to the nearer of the two edges FLANKING the chosen side. For a
        // port at the centre of a line end that is exactly the line width, which is the dimension the
        // question "is this at a corner?" is actually asked in. A label sitting exactly on a flanking
        // edge gives a scale of zero — it IS at a corner — and falls through to the tie below.
        double flankA = best <= 1 ? d[2] : d[0];        // best is MinX/MaxX → flanks are MinY/MaxY
        double flankB = best <= 1 ? d[3] : d[1];
        double scale  = 2.0 * Math.Min(flankA, flankB);
        double tie    = AmbiguityFraction * scale;

        if (d[runner] - d[best] <= tie)
        {
            side = sides[best];
            ambiguity =
                $"sits about equally close to the conductor's {SideName(sides[best])} and " +
                $"{SideName(sides[runner])} edges, so which end it names is ambiguous.";
            return false;
        }

        side = sides[best];
        ambiguity = null;
        return true;
    }

    /// <summary>
    /// A port's stated DIRECTION — the way current flows INTO the structure — is the same quantity
    /// <see cref="PlanarPortSide"/> carries, expressed the way a user points at it. A port whose
    /// current flows +x̂ sits on the conductor's LOW-x end, so the two are inverses of each other and
    /// this is the one place that inversion is written down.
    /// </summary>
    internal static PlanarPortSide SideFromDirection(LayoutRotation direction) => direction switch
    {
        LayoutRotation.R0   => PlanarPortSide.MinX,   // current +x̂ -> low-x end
        LayoutRotation.R90  => PlanarPortSide.MinY,   // current +ŷ -> low-y end
        LayoutRotation.R180 => PlanarPortSide.MaxX,   // current −x̂ -> high-x end
        _                   => PlanarPortSide.MaxY,   // current −ŷ -> high-y end
    };

    private static string SideName(PlanarPortSide s) => s switch
    {
        PlanarPortSide.MinX => "low-x (left)",
        PlanarPortSide.MaxX => "high-x (right)",
        PlanarPortSide.MinY => "low-y (bottom)",
        _                   => "high-y (top)",
    };

    private static string CurrentDirection(PlanarPortSide s) => s switch
    {
        PlanarPortSide.MinX => "in the +x direction",
        PlanarPortSide.MaxX => "in the −x direction",
        PlanarPortSide.MinY => "in the +y direction",
        _                   => "in the −y direction",
    };

    /// <summary>RP-2b — the two reference kinds in the user's own vocabulary. They are ONE object to
    /// the kernel (two cuts at one station, RP-2a's R-rp2a-12) and differ only in what the user
    /// meant, which is precisely why the notes and the refusals have to say which was meant.</summary>
    private static string ReferenceName(LayoutPortReference r) => r switch
    {
        LayoutPortReference.CoplanarGround => "a coplanar ground conductor",
        _                                  => "a second conductor",
    };

    /// <inheritdoc cref="ReferenceName(LayoutPortReference)"/>
    private static string ReferenceName(PlanarPortReference r) => r switch
    {
        PlanarPortReference.CoplanarGround => "a coplanar ground conductor",
        _                                  => "a second conductor",
    };

    private static string Describe(LabelShape l) => l.Text is { Length: > 0 } t ? t : "unnamed";

    /// <summary>
    /// A port's position in the LAYOUT's own display unit (owner request, 2026-08-11), not a fixed
    /// micron. A user reading "(4496.85, 0 µm)" for a board drawn in mil has to convert before the
    /// number means anything — and the coordinate is only there so they can go and find the label.
    /// </summary>
    private static string Coord(long x, long y, int dbuPerMicron, LayoutUnit unit)
        => $"({LayoutUnits.Format(x, unit, dbuPerMicron)}, " +
           $"{LayoutUnits.Format(y, unit, dbuPerMicron)} {LayoutUnits.Suffix(unit)})";

    private static string FormatOhms(Complex z)
        => z.Imaginary == 0
            ? $"{z.Real.ToString("G6", CultureInfo.InvariantCulture)} Ω"
            : $"{z.Real.ToString("G6", CultureInfo.InvariantCulture)}" +
              $"{(z.Imaginary < 0 ? "-" : "+")}" +
              $"{Math.Abs(z.Imaginary).ToString("G6", CultureInfo.InvariantCulture)}j Ω";
}
