// The cross-section half of the trace-impedance tools: given a straight piece of trace (its centre,
// its cut direction and its extent on the cut), find the references above and below by COPPER
// COVERAGE, gather every other conductor within reach as ground, and solve C and C₀. One
// implementation for the probe (one cut) and the whole-layout analysis (thousands of cuts, most of
// them repeats, which is why the geometry is separated from the solve and carries a key).
//
// The method is TraceImpedanceProbe's header, steps 3 and 4.

using System.Globalization;
using System.Text;
using CircuitRF.Design.Layout.Extraction;
using CircuitRF.Engine.Mom;

namespace CircuitRF.Design.Layout.Em;

/// <summary>The stack, its conductor bands and each band's copper — built once, cut many times.</summary>
internal sealed class TraceStack
{
    public required List<CrossSectionExtractor.Band> Stack { get; init; }
    public required List<CrossSectionExtractor.Band> Bands { get; init; }
    public required Dictionary<LayerKey, CrossSectionExtractor.Band> BandOf { get; init; }
    public required Dictionary<int, TraceCopper> Copper { get; init; }
    public required Technology Tech { get; init; }
    public required int DbuPerMicron { get; init; }

    public double MetresPerDbu => 1.0 / (DbuPerMicron * 1e6);

    /// <summary>The stack and its bands, or a refusal naming the stackup defect.</summary>
    /// <param name="shapes">The artwork the cuts will be taken through. It decides whether a PATTERNED
    /// dielectric (<see cref="StackupLayer.PresentWithLayer"/>) is in the medium — see below. Null is
    /// "nothing drawn", so every patterned film is air.</param>
    /// <param name="notes">Where what that decided is said; null discards it.</param>
    /// <remarks>
    /// <b>A patterned film is decided by <see cref="PatternedDielectric.Deactivate"/>, the rule both EM
    /// extractors use</b> (AA-3): present when the layout draws its mask, or carries copper on the plate
    /// conductor it is tied to; air, with its thickness kept, otherwise. Before this the trace
    /// cross-section took every patterned film as laterally infinite: on the shipped GaAs technology a
    /// 0.2 µm εr 6.8 MIM dielectric lay on every Metal1 line, with no Nitride drawn anywhere — the
    /// failure PatternedDielectric's own header predicts for a path that does not ask it — and the
    /// boundary-element solve against a film that thin was not smooth in the width either: Z0 moved by
    /// ±2 Ω between widths 50 nm apart (47.9 → 51.5 → 49.2 Ω over 67.9–68.2 µm), where without the film
    /// it falls monotonically (50.86 → 50.77 Ω).
    /// </remarks>
    public static (List<CrossSectionExtractor.Band> Stack, List<CrossSectionExtractor.Band> Bands,
                   Dictionary<LayerKey, CrossSectionExtractor.Band> BandOf, string? Refusal) StackOf(
        Technology tech, IReadOnlyList<LayoutShape>? shapes = null, List<string>? notes = null)
    {
        var drawn = new HashSet<LayerKey>();
        foreach (var shape in shapes ?? [])
            if (shape is not (LabelShape or BitmapShape)) drawn.Add(shape.Layer);
        bool Draws(string conductorOrMask) =>
            tech.Stackup.Layers.FirstOrDefault(l => l.Kind == StackupKind.Conductor &&
                                                    string.Equals(l.Name, conductorOrMask, StringComparison.Ordinal))
                is { } conductor
                ? conductor.DrawingLayers.Any(drawn.Contains)
                : tech.Layers.Any(l => string.Equals(l.Name, conductorOrMask, StringComparison.Ordinal) && drawn.Contains(l.Key));
        var findings = new List<EmFinding>();
        var effective = PatternedDielectric.Deactivate(
            tech.Stackup, Draws, revertSheetSurface: false, findings, null,
            new PatternedFilmMask(tech.Layers, Draws));
        notes?.AddRange(findings.Select(f => f.Text));

        var stack = CrossSectionExtractor.BuildStack(effective ?? tech.Stackup);
        var bands = stack.Where(b => b.Layer.Kind == StackupKind.Conductor).ToList();
        var bandOf = new Dictionary<LayerKey, CrossSectionExtractor.Band>();
        foreach (var b in bands)
            foreach (var dl in b.Layer.DrawingLayers)
                bandOf.TryAdd(dl, b);

        foreach (var b in stack)
        {
            if (b.Layer.ThicknessDbu <= 0)
                return (stack, bands, bandOf,
                    $"Stackup layer '{b.Layer.Name}' has zero thickness, so every height above it would be " +
                    "wrong. Set its thickness on the technology's Stackup tab.");
            if (b.Layer.Kind == StackupKind.Dielectric && !(b.Layer.Epsr >= 1))
                return (stack, bands, bandOf,
                    $"Stackup layer '{b.Layer.Name}' has εr = {b.Layer.Epsr.ToString("G4", CultureInfo.InvariantCulture)}; " +
                    "relative permittivity is ≥ 1. Set it on the technology's Stackup tab.");
        }
        return (stack, bands, bandOf, null);
    }
}

/// <summary>One cut through a trace, before the solve. Lengths along the cut in DBU, relative to the
/// cut point; heights in metres.</summary>
internal sealed class TraceCut
{
    public required CrossSectionExtractor.Band Signal { get; init; }
    public double Sa { get; init; }
    public double Sb { get; init; }
    public double Width => Sb - Sa;

    public List<CrossSectionExtractor.Band> Below { get; init; } = [];
    public List<CrossSectionExtractor.Band> Above { get; init; } = [];
    public CrossSectionExtractor.Band? LowerRef { get; init; }
    public CrossSectionExtractor.Band? UpperRef { get; init; }
    public List<(CrossSectionExtractor.Band Band, double Cov)> SkippedBelow { get; init; } = [];
    public List<(CrossSectionExtractor.Band Band, double Cov)> SkippedAbove { get; init; } = [];

    public bool Plane { get; init; }
    public double GroundM { get; init; }
    public double? HBelow { get; init; }
    public double? HAbove { get; init; }
    public double HDbu { get; init; }
    public double Reach { get; init; }

    /// <summary>The stackup's own bottom was taken as ground because no copper was.</summary>
    public bool StackupBottomUsed { get; init; }

    /// <summary>The reference below is a layer the technology marks as ground with NO copper drawn on
    /// it — taken as a solid plane — or null.</summary>
    public CrossSectionExtractor.Band? ImpliedBelow { get; init; }

    public List<EmConductor> Conductors { get; init; } = [];

    /// <summary>The other strip of a differential pair, or null for one line. It is <see cref="Conductors"/>[1], a second signal.</summary>
    public (double A, double B)? Partner { get; init; }

    /// <summary>The copper held at ground, in the order of its <see cref="Conductors"/>.</summary>
    public List<(CrossSectionExtractor.Band Band, double A, double B)> Grounds { get; init; } = [];
    public double? GapL { get; init; }
    public double? GapR { get; init; }
    public int Grounded { get; init; }

    /// <summary>Pieces of copper TOUCHING the signal — on its own layer within a sliver of its edge, or
    /// on a conductor stacked on it with no dielectric between — taken as part of it rather than as
    /// ground (brief-impedance-6 §3).</summary>
    public int Joined { get; init; }

    /// <summary>Why this cut has no answer, or null.</summary>
    public string? Refusal { get; init; }

    public string Configuration { get; init; } = "";

    /// <summary>A string that is equal for two cuts exactly when their solves are — the conductors'
    /// rectangles quantised, the plane and its height.</summary>
    public string Key { get; init; } = "";
}

internal static class TraceCrossSection
{
    /// <summary>A layer covers the trace when its copper spans this fraction of the width at the cut.</summary>
    public const double FullCoverage = 0.995;

    /// <summary>Beyond the knee, a conductor edge's distance from the signal is keyed to this fraction
    /// of itself.</summary>
    public const double KeyDistanceFraction = 0.04;

    /// <summary>As <see cref="KeyDistanceFraction"/>, for the end of an interval facing away from the
    /// signal.</summary>
    public const double KeyFarFraction = 0.25;

    /// <summary>At most this many conductors besides the signal enter one solve — the nearest.</summary>
    public const int MaxConductors = 6;

    /// <summary>Nothing at all is drawn on the band.</summary>
    public static bool Undrawn(TraceStack s, CrossSectionExtractor.Band band) =>
        !s.Copper.TryGetValue(band.Index, out var cu) || cu.Paths.Count == 0;

    public static double Coverage(TraceStack s, CrossSectionExtractor.Band band, double px, double py,
                                  double ux, double uy, double a, double b) =>
        s.Copper.TryGetValue(band.Index, out var cu) ? cu.Covered(px, py, ux, uy, a, b) / (b - a) : 0;

    /// <summary>
    /// The cut through (<paramref name="cx"/>, <paramref name="cy"/>) along (<paramref name="ux"/>,
    /// <paramref name="uy"/>), where the signal occupies [<paramref name="sa"/>, <paramref name="sb"/>].
    /// </summary>
    /// <param name="reachLimit">The most copper may be gathered either side of the cut point — the
    /// probe's window edge; unbounded for the whole-layout analysis.</param>
    /// <param name="quantumDbu">The key's resolution.</param>
    /// <param name="partner">The other strip of a differential pair, on the signal's own layer. The copper beside the line is then
    /// what is beside the pair; the references are still those of this strip.</param>
    public static TraceCut Cut(TraceStack s, CrossSectionExtractor.Band signal,
                               double cx, double cy, double ux, double uy, double sa, double sb,
                               double reachLimit, double quantumDbu, (double A, double B)? partner = null)
    {
        double w = sb - sa;
        // From edge to edge of the whole line: a pair's two strips, or the one.
        double lo = Math.Min(sa, partner?.A ?? sa), hi = Math.Max(sb, partner?.B ?? sb);
        // A conductor stacked ON the signal with no dielectric between (a plating layer) is in contact
        // with it wherever both are drawn, so it can never be the reference (brief-impedance-6 §3).
        var below = s.Bands.Where(b => b.TopM <= signal.BottomM && !Stacked(b, signal)).OrderByDescending(b => b.TopM).ToList();
        var above = s.Bands.Where(b => b.BottomM >= signal.TopM && !Stacked(b, signal)).OrderBy(b => b.BottomM).ToList();

        (CrossSectionExtractor.Band? Ref, List<(CrossSectionExtractor.Band Band, double Cov)> Skipped)
            FindReference(List<CrossSectionExtractor.Band> side)
        {
            var skipped = new List<(CrossSectionExtractor.Band, double)>();
            foreach (var band in side)
            {
                double cov = Coverage(s, band, cx, cy, ux, uy, sa, sb);
                if (cov >= FullCoverage) return (band, skipped);
                skipped.Add((band, cov));
            }
            return (null, skipped);
        }

        var (lowerRef, skippedBelow) = FindReference(below);
        var (upperRef, skippedAbove) = FindReference(above);

        // No copper covers the trace below — but a layer the technology MARKS as the ground reference
        // and on which nothing at all is drawn is a plane the design leaves implied, not a clearance.
        // A layout drawn in circuitRF commonly draws only its top copper and lets the stackup's ground
        // layer stand for the plane; taking the stackup's bottom boundary instead put the ground a
        // copper thickness too deep and read a 50 Ω line as 52.3 Ω. Copper, where there is any on that
        // layer, still decides: an imported board draws its planes, and there the flag says nothing
        // about where the copper actually is.
        CrossSectionExtractor.Band? impliedBelow = null;
        if (lowerRef is null)
        {
            impliedBelow = below.FirstOrDefault(b => b.Layer.IsGroundReference && Undrawn(s, b));
            if (impliedBelow is not null)
            {
                lowerRef = impliedBelow;
                skippedBelow = [.. skippedBelow.TakeWhile(k => !ReferenceEquals(k.Band, impliedBelow))];
            }
        }

        double metresPerDbu = s.MetresPerDbu;
        double? hBelow = lowerRef is null ? null : signal.BottomM - lowerRef.TopM;
        double? hAbove = upperRef is null ? null : upperRef.BottomM - signal.TopM;

        bool plane = lowerRef is not null;
        double groundM = lowerRef?.TopM ?? s.Stack[0].BottomM;
        bool stackupBottom = false;
        // Only with dielectric between: under the BOTTOM copper layer the stackup's bottom boundary is
        // the copper's own underside, and a plane there would short the trace.
        if (lowerRef is null && s.Tech.Stackup.Bottom == BoundaryCondition.Ground
            && signal.BottomM - s.Stack[0].BottomM > 1e-12)
        {
            plane = true;
            stackupBottom = true;
            groundM = s.Stack[0].BottomM;
            hBelow = signal.BottomM - groundM;
        }

        double hDbu = (hBelow ?? hAbove ?? w * metresPerDbu) / metresPerDbu;
        double reach = 0.5 * w + (hi - lo - w) + Math.Max(6 * hDbu, 3 * w);
        reach = Math.Min(reach, reachLimit);

        double sliver = Math.Max(1.0 * s.DbuPerMicron, 0.01 * w);
        double mid = 0.5 * (sa + sb);
        bool IsPartner(double a, double b) => partner is { } p && a <= 0.5 * (p.A + p.B) && b >= 0.5 * (p.A + p.B);

        // Coplanar ground nearer than the reference bounds the field: a trace 99 µm wide with ground
        // 150 µm either side and its reference 1.4 mm away has nothing to learn from copper 8 mm off,
        // and gathering it made one cut forty conductors and a 28-second solve.
        if (s.Copper.TryGetValue(signal.Index, out var own))
        {
            double? nl = null, nr = null;
            foreach (var (t0, t1) in own.Intervals(cx, cy, ux, uy, reach + 1))
            {
                double a = Math.Max(t0, -reach), b = Math.Min(t1, reach);
                if (b - a < sliver || (a <= mid && b >= mid) || IsPartner(a, b)) continue;
                if (a < sb + sliver && b > sa - sliver) continue;       // touching: part of the signal
                if (b <= lo) nl = Math.Min(nl ?? double.MaxValue, lo - b);
                if (a >= hi) nr = Math.Min(nr ?? double.MaxValue, a - hi);
            }
            if (nl is { } l && nr is { } r)
                reach = Math.Min(reach, 0.5 * w + (hi - lo - w) + Math.Max(3 * w, 6 * (Math.Min(l, r) + w)));
        }

        // ── the conductors ──────────────────────────────────────────────────────────────────────
        // Per layer, what overlaps the trace's own span and the NEAREST interval either side of it:
        // anything further out on the same layer stands in that one's shadow.
        var conductors = new List<EmConductor>();
        // The key: the signal's edges to within one quantum, every other edge by its distance from
        // the signal to within a quantum near it and a few percent of that distance further out. A
        // pour's outline curving a millimetre away changes the answer by nothing a review can see, and
        // keying it exactly made nearly every cut along a real trace a solve of its own.
        var key = new StringBuilder();
        double q = Math.Max(1, quantumDbu);
        long Q(double v) => (long)Math.Round(v / q);
        // An interval's FAR end — the one away from the signal — is keyed coarser still: where a
        // plane or a pour finally stops a millimetre out is the slowest-varying thing in the cut and
        // the one it is least sensitive to.
        long D(double t, bool far)
        {
            double f = far ? KeyFarFraction : KeyDistanceFraction;
            double d = t > hi ? t - hi : t < lo ? lo - t : 0;
            int sign = t > hi ? 1 : t < lo ? -1 : 0;
            double knee = q / f;
            long bucket = d <= knee
                ? (long)Math.Round(d / q)
                : (long)Math.Round(1 / f + Math.Log(d / knee) / Math.Log(1 + f));
            return sign * bucket;
        }

        double? gapL = null, gapR = null;
        EmConductor Rect(string name, double t0, double t1, CrossSectionExtractor.Band band) =>
            new(name,
            [
                new EmPoint(t0 * metresPerDbu, band.BottomM - groundM), new EmPoint(t1 * metresPerDbu, band.BottomM - groundM),
                new EmPoint(t1 * metresPerDbu, band.TopM - groundM),    new EmPoint(t0 * metresPerDbu, band.TopM - groundM),
            ], band.Layer.SigmaSm > 0 ? band.Layer.SigmaSm : double.PositiveInfinity);

        conductors.Add(Rect("signal", sa, sb, signal));
        // The quantum goes in beside the width: the analysis passes a quantum PROPORTIONAL to the width
        // (1.5 % of it), so Q(width) alone is 67 for every trace wider than ~67 µm, and a 300 µm
        // microstrip took a 1000 µm one's solve (47.7 Ω against the probe's 85.0). With the quantum,
        // the width is keyed absolutely, to within one quantum.
        key.Append(signal.Index).Append(':').Append(Q(sb - sa)).Append('/').Append((long)Math.Round(q));
        key.Append(plane ? "|P" : "|N").Append(groundM.ToString("R", CultureInfo.InvariantCulture));
        if (partner is { } other)
        {
            conductors.Add(Rect("signal 2", other.A, other.B, signal));
            key.Append("|&").Append(Q(other.A - sa)).Append(',').Append(Q(other.B - other.A));
        }

        int grounded = 0, joined = 0;
        var candidates = new List<(double Distance, CrossSectionExtractor.Band Band, double A, double B)>();
        foreach (var band in s.Bands)
        {
            if (plane && band.TopM <= groundM + 1e-15) continue;                  // shielded by the plane
            if (upperRef is not null && band.BottomM > upperRef.BottomM) continue; // shielded above
            if (!s.Copper.TryGetValue(band.Index, out var cu)) continue;

            var kept = new List<(double A, double B)>();
            (double A, double B)? left = null, right = null;
            foreach (var (t0, t1) in cu.Intervals(cx, cy, ux, uy, reach + 1))
            {
                double a = Math.Max(t0, -reach), b = Math.Min(t1, reach);
                if (b - a < sliver) continue;
                if (band.Index == signal.Index && (a <= mid && b >= mid || IsPartner(a, b))) continue;   // the signal itself
                if (b <= lo) { if (left is null || b > left.Value.B) left = (a, b); }
                else if (a >= hi) { if (right is null || a < right.Value.A) right = (a, b); }
                else kept.Add((a, b));
            }
            if (left is { } lft) kept.Add(lft);
            if (right is { } rgt) kept.Add(rgt);
            kept.Sort();

            foreach (var (a, b) in kept)
            {
                // Copper TOUCHING the signal is part of it, never its ground (brief-impedance-6 §3). A
                // pad drawn a hair off the trace's edge, which the union does not close, or a pad on a
                // plating layer stacked on the trace, was priced as a ground conductor at no distance:
                // 0.01 Ω at a 1 nm slit, or a degenerate solve and "no capacitance". Galvanically it is
                // the signal, so it carries the signal's potential — leaving it out of the ground set is
                // the one reading that is right, and the trace's own width is what is priced.
                if ((band.Index == signal.Index || Stacked(band, signal)) && a < sb + sliver && b > sa - sliver)
                {
                    joined++;
                    continue;
                }
                if (band.Index == signal.Index)
                {
                    if (b <= lo) gapL = Math.Min(gapL ?? double.MaxValue, lo - b);
                    if (a >= hi) gapR = Math.Min(gapR ?? double.MaxValue, a - hi);
                }
                // Distance from the signal's rectangle, for the cap below.
                double lateral = b <= lo ? lo - b : a >= hi ? a - hi : 0;
                double vertical = band.TopM <= signal.BottomM ? (signal.BottomM - band.TopM) / metresPerDbu
                                : band.BottomM >= signal.TopM ? (band.BottomM - signal.TopM) / metresPerDbu : 0;
                candidates.Add((Math.Sqrt(lateral * lateral + vertical * vertical), band, a, b));
            }
        }

        // The nearest MaxConductors of them. A trace running along the pulled-back edge of every plane
        // in an eight-layer board has partial copper under it on every layer; the nearest edges carry
        // the field, and the dense solve's cost grows with the cube of the count (20 conductors took
        // 20–45 s; capping at 10 cut a whole board to 3.6 min, and at 6 halved the inner layers again
        // with the probe's answers unchanged to 0.1 Ω).
        candidates.Sort((p, r) => p.Distance.CompareTo(r.Distance));
        if (candidates.Count > MaxConductors) candidates.RemoveRange(MaxConductors, candidates.Count - MaxConductors);
        candidates.Sort((p, r) => p.Band.Index != r.Band.Index ? p.Band.Index.CompareTo(r.Band.Index) : p.A.CompareTo(r.A));
        foreach (var (_, band, a, b) in candidates)
        {
            conductors.Add(Rect($"ground {++grounded}", a, b, band));
            key.Append('|').Append(band.Index).Append(':').Append(D(a, a < hi)).Append(',').Append(D(b, b > lo));
        }

        // ── naming ──────────────────────────────────────────────────────────────────────────────
        bool coplanarL = gapL is { } gl && gl <= 3 * hDbu;
        bool coplanarR = gapR is { } gr && gr <= 3 * hDbu;
        string config = (lowerRef is not null || plane, upperRef is not null) switch
        {
            (true, true)  => coplanarL || coplanarR ? "stripline with coplanar ground" : "stripline",
            (true, false) => coplanarL && coplanarR ? "grounded coplanar waveguide"
                           : coplanarL || coplanarR ? "microstrip with coplanar ground on one side"
                           : "microstrip",
            (false, true) => coplanarL || coplanarR ? "grounded coplanar waveguide (reference above)" : "microstrip (reference above)",
            _             => "coplanar waveguide (no ground plane)",
        };

        return new TraceCut
        {
            Signal = signal, Sa = sa, Sb = sb,
            Below = below, Above = above,
            LowerRef = lowerRef, UpperRef = upperRef,
            SkippedBelow = skippedBelow, SkippedAbove = skippedAbove,
            Plane = plane, GroundM = groundM, HBelow = hBelow, HAbove = hAbove, HDbu = hDbu, Reach = reach,
            StackupBottomUsed = stackupBottom,
            ImpliedBelow = impliedBelow,
            Conductors = conductors, Partner = partner, Grounds = [.. candidates.Select(c => (c.Band, c.A, c.B))], GapL = gapL, GapR = gapR, Grounded = grounded, Joined = joined,
            Configuration = config,
            Refusal = !plane && grounded == 0 ? "no return conductor" : null,
            Key = key.ToString(),
        };
    }

    /// <summary>Whether <paramref name="band"/> sits directly on <paramref name="signal"/>, above or below,
    /// with no dielectric between.</summary>
    private static bool Stacked(CrossSectionExtractor.Band band, CrossSectionExtractor.Band signal) =>
        band.Index != signal.Index
        && (Math.Abs(band.TopM - signal.BottomM) < 1e-12 || Math.Abs(band.BottomM - signal.TopM) < 1e-12);

    /// <summary>C and C₀ of the cut (F/m), or the solver's own reason there are none.</summary>
    public static (double C, double C0, string? Refusal) Solve(TraceStack s, TraceCut cut, CancellationToken ct = default)
    {
        var (c, c0, refusal) = Solve(Regions(s.Stack, cut.GroundM, cut.Plane), cut.Conductors, cut.Plane, cut.Partner is not null, cut.Width * s.MetresPerDbu, ct);
        return (c, c0, refusal);
    }

    /// <summary>The dielectrics of <paramref name="stack"/>, heights from <paramref name="groundM"/>.</summary>
    internal static List<EmDielectricRegion> Regions(List<CrossSectionExtractor.Band> stack, double groundM, bool plane)
    {
        var regions = CrossSectionExtractor.BuildRegions(stack, groundM, out _);
        if (!plane)
        {
            // No image plane: below the stack is air, not the bottom dielectric extended to −∞.
            var first = regions[0];
            regions[0] = first with { YBottom = 0 };
            regions.Insert(0, new EmDielectricRegion(double.NegativeInfinity, 0, EmMaterial.Air));
        }
        return regions;
    }

    /// <summary>C and C₀ of a cross-section whose first conductor is the line. With <paramref name="pair"/> the first two are, and the
    /// two numbers are those between the strips, half their odd mode's to ground, so <see cref="Z0"/> of them is the differential
    /// impedance. Strips that see different copper take their average, as the Line Calculator's do.</summary>
    internal static (double C, double C0, string? Refusal) Solve(List<EmDielectricRegion> regions, IReadOnlyList<EmConductor> conductors,
        bool plane, bool pair, double widthM, CancellationToken ct = default)
    {
        var problem = new EmProblem(conductors, regions, plane ? new EmGroundPlane(0, double.PositiveInfinity) : null, [], widthM);
        try
        {
            var mesh = BoundaryMesher.Mesh(problem, MeshSettings).Mesh;
            ct.ThrowIfCancellationRequested();
            double c  = Of(ChargeSolver.MaxwellCapacitance(mesh));
            double c0 = Of(ChargeSolver.MaxwellCapacitance(ChargeSolver.AirFilled(mesh)));
            if (!(c > 0) || !(c0 > 0)) return (0, 0, "solved to no capacitance");
            return (c, c0, null);
        }
        catch (InvalidOperationException ex)
        {
            return (0, 0, ex.Message);
        }

        double Of(NumFlat.Mat<System.Numerics.Complex> m) =>
            !pair ? m[0, 0].Real : 0.25 * (m[0, 0] + m[1, 1] - m[0, 1] - m[1, 0]).Real;
    }

    /// <summary>
    /// The mesh every cut is solved on. Copper standing ON the image plane — a ground layer's copper
    /// beside the trace when the stackup's bottom boundary is the plane, or a plating layer on the
    /// reference — is a grounded bump on that plane, and its face there is left out of the mesh
    /// (<see cref="EmMeshSettings.OmitFacesOnGround"/>). Meshed, that face is singular: such cuts
    /// were the board's `unsolved` stations, and with the substrate height read as zero they were also
    /// its largest solves — on a 10-layer board 2,011 of one layer's 6,368 cross-sections and ~90 %
    /// of a 29-minute run (brief-impedance-8 and its follow-up).
    /// </summary>
    internal static readonly EmMeshSettings MeshSettings = EmMeshSettings.Default with { OmitFacesOnGround = true };

    public static double Z0(double c, double c0) => 1.0 / (EmConstants.C0 * Math.Sqrt(c * c0));
}
