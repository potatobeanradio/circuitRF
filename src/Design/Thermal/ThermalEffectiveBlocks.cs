// brief-em3d-76 R-em3d76-2 — a via field as ONE anisotropic block. A board under a flange carries hundreds of plated
// barrels, each a thin copper tube that forces tiny elements; the standard approximation replaces the region with a block
// of diagonal effective conductivity (k_xy, k_xy, k_z). It is an APPROXIMATION, reported as one, and never on by default.
//
// WHAT IS REPLACED (R-em3d76-2a), by the role and the stackup entry each solid came from (Em3dObjectOrigin): a layout
// instance's board dielectric, its conductor pieces (planes) and its via barrels — and the air bores inside the barrels,
// which are part of what the block stands for. A solid of any other kind the box cuts into (a flange, a die, a drawn
// object) is refused, naming it: the block would silently swallow part of it. A replaced solid wholly inside the box is
// dropped from the run; one reaching out of it keeps the part outside (the block outranks it, so the fragment cuts it).
//
// THE MIXTURE (R-em3d76-2b), stated once, here — docs/user's "Temperature" section repeats it:
//
//   The box is cut into LAYERS at every height where a replaced solid starts or stops. In each layer, over the box's
//   footprint and in the model's own precedence (a bore outranks its barrel, a barrel the dielectric), the area fractions
//   of COPPER (every conductor), DIELECTRIC and VOID (nothing — a bore, or a gap in a conductor layer) are measured
//   exactly, polygon by polygon — a barrel's area is its resolved annulus π(r² − r_bore²), not a nominal fraction.
//
//     through the layer:  k_z  = f_Cu·k_Cu + f_d·k_d                (parallel columns; void carries nothing)
//     in the plane:       the MATRIX is the layer's largest phase, the rest are INCLUSIONS (parallel cylinders) at their
//                         area-weighted mean k_i, fraction φ — Rayleigh's two-phase formula for aligned cylinders:
//                         k_xy = k_m·[(k_i + k_m) + φ(k_i − k_m)] / [(k_i + k_m) − φ(k_i − k_m)]
//                         (a dielectric layer: dielectric matrix, barrels the inclusions; a plane layer: copper matrix,
//                         its via holes the inclusions)
//
//   and the layers stack:  k_z of the block  = Σt / Σ(t/k_z)       (series over thickness)
//                          k_xy of the block = Σ(t·k_xy) / Σt        (parallel over thickness)
//
// Each phase's k is its material's at 25 °C: the block is a constant tensor, whatever k(T) its materials state. A layer
// with nothing in it (the box reaching above the board) or with nothing conducting through it is refused.

using Clipper2Lib;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Em3d;
using CircuitRF.Design.ThreeD;
using CircuitRF.Engine.Em3d;
using CircuitRF.Thermal;

namespace CircuitRF.Design.Thermal;

/// <summary>One layer of an effective block: its thickness, its phase fractions over the box's footprint and their k.</summary>
public sealed record EffectiveLayer(string Name, double ThicknessM, double CopperFraction, double KCopper, double DielectricFraction,
                                    double KDielectric, int Vias = 0, double? RhoC = null)
{
    public double VoidFraction => Math.Max(0, 1 - CopperFraction - DielectricFraction);
}

/// <summary>The block's tensor and each layer's own (k_xy, k_z), W/(m·K).</summary>
public sealed record EffectiveMixture(double KXy, double KZ, IReadOnlyList<(EffectiveLayer Layer, double KXy, double KZ)> Layers)
{
    /// <summary>brief-em3d-80 — the block's volumetric heat capacity, J/(m³·K): each layer's area-weighted ρc (a void holds none),
    /// thickness-weighted over the layers — heat capacity adds by volume. Null when a replaced material states no ρ or c.</summary>
    public double? RhoC => Layers.Count == 0 || Layers.Any(l => l.Layer.RhoC is null)
        ? null : Layers.Sum(l => l.Layer.ThicknessM * l.Layer.RhoC!.Value) / Layers.Sum(l => l.Layer.ThicknessM);
}

/// <summary>What an enabled block does to a run: the solid added, the solids it replaced whole, its tensor and via count.</summary>
public sealed record EffectiveBlockLowering(string Name, Em3dSolid Solid, IReadOnlyList<string> Removed, EffectiveMixture Mixture, int Vias)
{
    /// <summary>The block's conductivity for the solver.</summary>
    public ThermalConductivity Conductivity => ThermalConductivity.Diagonal(Mixture.KXy, Mixture.KXy, Mixture.KZ);

    /// <summary>R-em3d76-2b — the run note: the tensor, the via count and each layer's fractions.</summary>
    public string Note()
        => $"Effective block '{Name}' (an approximation) replaces {Removed.Count} solid(s) with k_xy = {G(Mixture.KXy)} and " +
           $"k_z = {G(Mixture.KZ)} W/(m·K) over {Vias} via(s): " +
           string.Join("; ", Mixture.Layers.Select(l =>
               $"'{l.Layer.Name}' {G(l.Layer.ThicknessM * 1e6)} µm, copper {P(l.Layer.CopperFraction)}, dielectric {P(l.Layer.DielectricFraction)}" +
               (l.Layer.VoidFraction > 1e-9 ? $", void {P(l.Layer.VoidFraction)}" : "") +
               (l.Layer.Vias > 0 ? $", {l.Layer.Vias} via(s)" : "") + $" → ({G(l.KXy)}, {G(l.KZ)})")) + ".";

    private static string G(double v) => v.ToString("G4", System.Globalization.CultureInfo.InvariantCulture);
    private static string P(double f) => (100 * f).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + " %";
}

public static class ThermalEffectiveBlocks
{
    /// <summary>Segments a round via is measured with; its radius is scaled so the polygon's area is the circle's.</summary>
    private const int CircleSegments = 256;

    /// <summary>Nanometres per metre: the integer grid the areas are measured on.</summary>
    private const double Nm = 1e9;

    /// <summary>One layer's (k_xy, k_z): see the header.</summary>
    public static (double KXy, double KZ) LayerK(EffectiveLayer l)
    {
        double fc = l.CopperFraction, fd = l.DielectricFraction, fv = l.VoidFraction;
        double kz = fc * l.KCopper + fd * l.KDielectric;
        var phases = new[] { (F: fc, K: l.KCopper), (F: fd, K: l.KDielectric), (F: fv, K: 0.0) };
        int mi = 0;
        for (int i = 1; i < phases.Length; i++) if (phases[i].F > phases[mi].F) mi = i;
        double phi = 1 - phases[mi].F;
        if (phi <= 0) return (phases[mi].K, kz);
        double ki = Enumerable.Range(0, phases.Length).Where(i => i != mi).Sum(i => phases[i].F * phases[i].K) / phi, km = phases[mi].K;
        double den = ki + km - phi * (ki - km);
        double kxy = den > 0 ? km * (ki + km + phi * (ki - km)) / den : 0;
        return (kxy, kz);
    }

    /// <summary>The block's tensor: k_z in series over the layers' thicknesses, k_xy in parallel. k_z is 0 when a layer
    /// conducts nothing through its thickness.</summary>
    public static EffectiveMixture Mix(IReadOnlyList<EffectiveLayer> layers)
    {
        var per = layers.Select(l => { var (xy, z) = LayerK(l); return (l, xy, z); }).ToList();
        double t = layers.Sum(l => l.ThicknessM);
        double kz = per.Any(p => p.z <= 0) ? 0 : t / per.Sum(p => p.l.ThicknessM / p.z);
        double kxy = per.Sum(p => p.l.ThicknessM * p.xy) / t;
        return new EffectiveMixture(kxy, kz, per);
    }

    /// <summary>Whether <paramref name="s"/> is what a block may replace: board dielectric, a conductor piece or a via of a
    /// layout instance's stackup, or a via's bore.</summary>
    public static bool Replaceable(C3dElaboration e, Em3dSolid s)
        => e.Origins.TryGetValue(s.Name, out var o) && o.StackupEntry is not null &&
           o.Kind is Em3dObjectKind.Dielectric or Em3dObjectKind.Conductor or Em3dObjectKind.Via or Em3dObjectKind.Air;

    /// <summary>
    /// How far a solid may reach past the blocks and still count as replaced, metres: a block is drawn by hand to a board's
    /// edge, and a board's 78 nm beyond it kept the whole laminate in the run as an edge strip of that width, which the mesher
    /// then had to fill. What a block leaves under a micrometre carries nothing a thermal run can see.
    /// </summary>
    public const double CoverTolerance = 1e-6;

    /// <summary>
    /// The solids a set of enabled blocks replaces beyond what each one's <see cref="Lower"/> removes: each one a block may
    /// replace whose OUTLINE the blocks cover between them, though no single block holds its box. Blocks tiling a board left a
    /// pour or a dielectric slab running across two of them in the run, cut to nothing by the blocks it lay under: its empty
    /// remains selected nothing in the mesh, and the run refused after the whole geometry had been built. Judged on the solid's
    /// plan-view outline, not its box: an L-shaped pour inside the blocks has a box reaching past them, and judged on the box it
    /// was kept and cut to nothing in the same way — under one block as under several. A solid reaching beyond the blocks is kept
    /// (and cut, keeping the part outside), and so is one any block over it fails to hold top to bottom.
    /// </summary>
    public static IReadOnlyList<string> CoveredTogether(C3dDocument doc, C3dElaboration e, IReadOnlyList<C3dEffectiveBlock> blocks)
    {
        if (blocks.Count == 0) return [];
        double tol = 1e-6 / doc.DbuPerMicron;
        var boxes = blocks.Select(b => Box(doc, b)).ToList();
        var covered = new List<string>();
        foreach (var s in e.Solids)
        {
            if (!Replaceable(e, s)) continue;
            var bb = Em3dProblem.Bounds(s.Primitive);
            var under = boxes.Where(x => Cuts(bb, x.Min, x.Max, tol)).ToList();
            if (under.Count == 0) continue;
            if (under.Any(x => Within(bb, x.Min, x.Max, CoverTolerance))) continue;   // one block holds its box: Lower removes it
            if (Footprint(s.Primitive) is not { } drawn) continue;
            var outline = Clipper.Union(drawn, FillRule.EvenOdd);
            // the blocks over its outline (not merely its box), each holding its whole height
            var over = under.Where(x => Clipper.Intersect(outline, Rect(x.Min, x.Max), FillRule.NonZero).Sum(p => Math.Abs(Clipper.Area(p))) > 0).ToList();
            if (over.Count == 0 || over.Any(x => bb.Z0 < x.Min.Z - CoverTolerance || bb.Z1 > x.Max.Z + CoverTolerance)) continue;
            var cover = Clipper.Union(new Paths64(over.SelectMany(x => Rect(x.Min, x.Max))), FillRule.NonZero);
            var left = Clipper.Difference(outline, Clipper.InflatePaths(cover, CoverTolerance * Nm, JoinType.Miter, EndType.Polygon), FillRule.NonZero);
            if (left.Count == 0 || left.Sum(p => Math.Abs(Clipper.Area(p))) == 0) covered.Add(s.Name);
        }
        return covered;
    }

    /// <summary>The box of block <paramref name="b"/>, metres.</summary>
    public static (Point3 Min, Point3 Max) Box(C3dDocument doc, C3dEffectiveBlock b)
    {
        double m = 1e-6 / doc.DbuPerMicron;
        return (new Point3(b.Min.X * m, b.Min.Y * m, b.Min.Z * m),
                new Point3((b.Min.X + b.Size.X) * m, (b.Min.Y + b.Size.Y) * m, (b.Min.Z + b.Size.Z) * m));
    }

    /// <summary>
    /// The solid of another kind the enabled block <paramref name="b"/> cuts into, or null: a meshed solid whose box overlaps
    /// the block's with volume and that is not <see cref="Replaceable"/>. What <c>check</c> and the lowering both refuse.
    /// </summary>
    public static string? Intruder(C3dDocument doc, C3dElaboration e, C3dEffectiveBlock b)
    {
        var (lo, hi) = Box(doc, b);
        double tol = 1e-6 / doc.DbuPerMicron;
        var wires = new HashSet<string>(e.Wires.Select(w => w.Name).Concat(e.DrawnWires.Keys), StringComparer.Ordinal);
        foreach (var s in e.Solids)
        {
            if (ThermalMaterials.NotMeshed(s.Role, s.Material) || wires.Contains(s.Name) || Replaceable(e, s)) continue;
            if (Cuts(Em3dProblem.Bounds(s.Primitive), lo, hi, tol)) return s.Name;
        }
        return null;
    }

    /// <summary>
    /// R-em3d76-2a — enabled block <paramref name="b"/> over the elaborated model: the solid to add (of construction order
    /// <paramref name="order"/>, above every other), what it replaces whole, and its tensor; null with the reason.
    /// </summary>
    public static EffectiveBlockLowering? Lower(C3dDocument doc, C3dElaboration e, C3dEffectiveBlock b, Technology tech, int order,
                                                out string? refusal)
    {
        refusal = null;
        var (lo, hi) = Box(doc, b);
        double tol = 1e-6 / doc.DbuPerMicron;
        string label = $"Effective block '{b.Name}'";
        if (!(hi.X - lo.X > tol && hi.Y - lo.Y > tol && hi.Z - lo.Z > tol)) { refusal = $"{label} has no volume."; return null; }
        if (Intruder(doc, e, b) is { } other)
        {
            refusal = $"{label} cuts through '{other}', which is not board dielectric, a copper plane or a via barrel. A block replaces " +
                      "only those; shrink it so it stops at the other solid's face.";
            return null;
        }

        var inside = e.Solids.Where(s => Replaceable(e, s) && Cuts(Em3dProblem.Bounds(s.Primitive), lo, hi, tol)).ToList();
        if (!inside.Any(s => s.Role != Em3dRole.Air)) { refusal = $"{label} holds no board: nothing inside it is board dielectric, a plane or a via."; return null; }
        var precedence = Em3dPrecedence.Of(inside, []);
        inside = [.. inside.OrderBy(precedence.Of).ThenBy(s => s.Order)];

        // ── the layers: every height a replaced solid starts or stops, within the box ──
        var zs = new List<double> { lo.Z, hi.Z };
        foreach (var s in inside)
        {
            var bb = Em3dProblem.Bounds(s.Primitive);
            if (bb.Z0 > lo.Z + tol && bb.Z0 < hi.Z - tol) zs.Add(bb.Z0);
            if (bb.Z1 > lo.Z + tol && bb.Z1 < hi.Z - tol) zs.Add(bb.Z1);
        }
        zs.Sort();
        var cuts = new List<double> { zs[0] };
        foreach (double z in zs.Skip(1)) if (z - cuts[^1] > tol) cuts.Add(z);
        if (hi.Z - cuts[^1] <= tol) cuts[^1] = hi.Z; else cuts.Add(hi.Z);

        var box = Rect(lo, hi);
        double boxArea = Math.Abs(Clipper.Area(box));
        var layers = new List<EffectiveLayer>();
        var vias = new HashSet<string>(StringComparer.Ordinal);
        for (int k = 0; k + 1 < cuts.Count; k++)
        {
            double z0 = cuts[k], z1 = cuts[k + 1], mid = 0.5 * (z0 + z1);
            var mines = new List<(Em3dSolid Solid, Paths64 Area, Rect64 Bounds)>();
            int layerVias = 0;
            foreach (var s in inside)
            {
                var bb = Em3dProblem.Bounds(s.Primitive);
                if (mid < bb.Z0 || mid > bb.Z1) continue;
                if (Footprint(s.Primitive) is not { } fp)
                {
                    refusal = $"{label} cannot measure '{s.Name}': only upright extrusions, boxes and upright round vias can be.";
                    return null;
                }
                var mine = Clipper.Intersect(fp, box, FillRule.EvenOdd);
                if (mine.Count == 0) continue;
                mines.Add((s, mine, Clipper.GetBounds(mine)));
                if (e.Origins.TryGetValue(s.Name, out var o) && o.Kind == Em3dObjectKind.Via && s.Primitive is Em3dCylinder c &&
                    c.AxisStart.X >= lo.X && c.AxisStart.X <= hi.X && c.AxisStart.Y >= lo.Y && c.AxisStart.Y <= hi.Y)
                {
                    layerVias++;
                    vias.Add(s.Name);
                }
            }
            // Each solid keeps what no later (outranking) solid takes: its area less the union of the later ones that reach its
            // box, in one difference. Subtracting each new solid from every earlier one was a difference per PAIR — a board's
            // 600 vias and its pours made hundreds of thousands per layer, and a block over a whole board took minutes.
            var painted = new List<(Em3dSolid Solid, Paths64 Area)>(mines.Count);
            for (int i = 0; i < mines.Count; i++)
            {
                var (si, ai, bi) = mines[i];
                var later = new Paths64();
                for (int j = i + 1; j < mines.Count; j++)
                    if (Touch(bi, mines[j].Bounds)) later.AddRange(mines[j].Area);
                painted.Add((si, later.Count == 0 ? ai : Clipper.Difference(ai, later, FillRule.NonZero)));
            }
            double cu = 0, cuK = 0, di = 0, diK = 0;
            double? rhoC = 0;
            string? name = null;
            double largest = 0;
            foreach (var (s, area) in painted)
            {
                double a = Math.Abs(Clipper.Area(area)) / boxArea;
                if (a <= 0 || s.Role == Em3dRole.Air) continue;
                var rec = ThermalMaterials.For(e, s.Name, s.Material);
                if (rec is null) { refusal = $"{label} replaces '{s.Name}', whose material '{s.Material}' states no thermal conductivity."; return null; }
                double kk = ThermalProperties.ThermalKAt(rec.Material, 25)!.Value.Value;
                if (s.Role == Em3dRole.Conductor) { cu += a; cuK += a * kk; } else { di += a; diK += a * kk; }
                rhoC = ThermalMaterials.HeatCapacity(e, s.Name, s.Material) is { } hc ? rhoC + a * hc.RhoC : null;
                if (a > largest && e.Origins.TryGetValue(s.Name, out var o2)) { largest = a; name = o2.StackupEntry; }
            }
            if (cu + di <= 1e-12)
            {
                refusal = $"{label} reaches beyond the board between z = {Um(z0)} and {Um(z1)} µm, where there is nothing to replace. " +
                          "A block replaces board material only: fit it to the board's thickness.";
                return null;
            }
            var layer = new EffectiveLayer(name ?? $"z {Um(z0)}–{Um(z1)} µm", z1 - z0, Math.Min(cu, 1), cu > 0 ? cuK / cu : 0,
                                           Math.Min(di, 1), di > 0 ? diK / di : 0, layerVias, rhoC);
            if (LayerK(layer).KZ <= 0)
            {
                refusal = $"{label}'s layer '{layer.Name}' conducts nothing through its thickness inside the box, so the block would be an " +
                          "insulator. Fit the block to where the board is.";
                return null;
            }
            layers.Add(layer);
        }
        var mix = Mix(layers);
        var removed = inside.Where(s => Within(Em3dProblem.Bounds(s.Primitive), lo, hi, CoverTolerance)).Select(s => s.Name).ToList();
        var solid = new Em3dSolid(b.Name, EffectiveMaterial(b.Name), Em3dRole.Conductor, new Em3dBox(lo, hi), order);
        return new EffectiveBlockLowering(b.Name, solid, removed, mix, vias.Count);
    }

    /// <summary>Whether <paramref name="s"/> is a via barrel whose axis lies in the plan-view footprint of the box
    /// <paramref name="lo"/>–<paramref name="hi"/>: the vias a block counts, as <see cref="Lower"/> counts them.</summary>
    private static bool ViaUnder(C3dElaboration e, Em3dSolid s, Point3 lo, Point3 hi)
        => s.Role != Em3dRole.Air && e.Origins.TryGetValue(s.Name, out var o) && o.Kind == Em3dObjectKind.Via && s.Primitive is Em3dCylinder c &&
           c.AxisStart.X >= lo.X && c.AxisStart.X <= hi.X && c.AxisStart.Y >= lo.Y && c.AxisStart.Y <= hi.Y;

    /// <summary>
    /// The height block <paramref name="b"/> takes to hold whole every via under its footprint: (Min z, Size z) in DBU, from the
    /// lowest via's bottom to the highest via's top. With no via under it, the board's own thickness there (every solid a block
    /// may replace that the footprint reaches). A block replaces a via only when it holds the via's whole height, so a block
    /// drawn from a face part-way up the board replaced none of them, and the many-vias warning kept its count. Null with why.
    /// </summary>
    public static (long MinZ, long SizeZ)? ViaHeight(C3dDocument doc, C3dElaboration e, C3dEffectiveBlock b, out string? why)
    {
        why = null;
        var (lo, hi) = Box(doc, b);
        double tol = 1e-6 / doc.DbuPerMicron;
        double z0 = double.PositiveInfinity, z1 = double.NegativeInfinity;
        foreach (var s in e.Solids.Where(s => ViaUnder(e, s, lo, hi)))
        {
            var bb = Em3dProblem.Bounds(s.Primitive);
            z0 = Math.Min(z0, bb.Z0); z1 = Math.Max(z1, bb.Z1);
        }
        if (z1 <= z0)
            foreach (var s in e.Solids.Where(s => s.Role != Em3dRole.Air && Replaceable(e, s)))
            {
                var bb = Em3dProblem.Bounds(s.Primitive);
                if (!(bb.X0 < hi.X - tol && bb.X1 > lo.X + tol && bb.Y0 < hi.Y - tol && bb.Y1 > lo.Y + tol)) continue;
                z0 = Math.Min(z0, bb.Z0); z1 = Math.Max(z1, bb.Z1);
            }
        if (z1 <= z0) { why = $"Effective block '{b.Name}' lies over no board: there is no via, plane or board dielectric under it."; return null; }
        double m = 1e-6 / doc.DbuPerMicron;
        long lo64 = (long)Math.Round(z0 / m, MidpointRounding.AwayFromZero), hi64 = (long)Math.Round(z1 / m, MidpointRounding.AwayFromZero);
        return (lo64, hi64 - lo64);
    }

    /// <summary>
    /// With an enabled block: how many via barrels the model has, how many the blocks replace and how many stay meshed one by
    /// one (and of those, how many lie under a block but run past its top or bottom) — one sentence, the same on the thermal
    /// page, in check and in a run's messages. Null with no enabled block. <paramref name="replaced"/> is what the blocks replace.
    /// </summary>
    public static string? ViaSummary(C3dDocument doc, C3dElaboration e, IReadOnlySet<string> replaced)
    {
        var enabled = doc.EffectiveBlocks.Where(b => b.Enabled).ToList();
        if (enabled.Count == 0) return null;
        var barrels = e.Solids.Where(s => s.Role != Em3dRole.Air && e.Origins.TryGetValue(s.Name, out var o) && o.Kind == Em3dObjectKind.Via)
                              .Select(s => s.Name).ToList();
        int removed = barrels.Count(replaced.Contains), left = barrels.Count - removed;
        int partly = left > 0 ? ViasReachingOut(doc, e, enabled, replaced).Count : 0;
        string cover = Coverage(doc, e, replaced) is { } c ? $" The blocks cover {Pct(c.Covered)} of the board." : "";
        return $"Vias: {barrels.Count} in the model, {removed} replaced by the effective block(s), {left} meshed one by one" +
               (partly > 0 ? $" ({partly} of them under a block but running past its top or bottom)" : "") + "." + cover;
    }

    /// <summary>
    /// With an enabled block: the share of the board's plan area (its laminate's footprint) the blocks cover, and the board
    /// solids they reach into without replacing — each is kept, cut by every block it touches, and those cuts are most of a
    /// run's geometry time on a board. Null with no enabled block or no laminate.
    /// </summary>
    public static (double Covered, double UncoveredM2, int Kept)? Coverage(C3dDocument doc, C3dElaboration e, IReadOnlySet<string> replaced)
    {
        var boxes = doc.EffectiveBlocks.Where(b => b.Enabled).Select(b => Box(doc, b)).ToList();
        if (boxes.Count == 0) return null;
        var laminate = new Paths64();
        foreach (var s in e.Solids)
            if (s.Role != Em3dRole.Air && e.Origins.TryGetValue(s.Name, out var o) && o.StackupEntry is not null && o.Kind == Em3dObjectKind.Dielectric
                && Footprint(s.Primitive) is { } fp)
                laminate.AddRange(fp);
        if (laminate.Count == 0) return null;
        var board = Clipper.Union(laminate, FillRule.NonZero);
        double area = board.Sum(p => Clipper.Area(p));
        if (!(area > 0)) return null;
        var cover = Clipper.Union(new Paths64(boxes.SelectMany(x => Rect(x.Min, x.Max))), FillRule.NonZero);
        double open = Clipper.Difference(board, Clipper.InflatePaths(cover, CoverTolerance * Nm, JoinType.Miter, EndType.Polygon), FillRule.NonZero)
                             .Sum(p => Clipper.Area(p));
        double tol = 1e-6 / doc.DbuPerMicron;
        int kept = e.Solids.Count(s => s.Role != Em3dRole.Air && Replaceable(e, s) && !replaced.Contains(s.Name)
                                       && boxes.Any(x => Cuts(Em3dProblem.Bounds(s.Primitive), x.Min, x.Max, tol)));
        return (Math.Clamp(1 - open / area, 0, 1), open / (Nm * Nm), kept);
    }

    /// <summary>How far Close Gaps reaches, metres: a block side stopping short of a neighbouring block or the board's edge by more
    /// than this is left where it is, as drawn on purpose.</summary>
    public const double GapReach = 1e-3;

    /// <summary>One block Close Gaps moves: its new corner and size, DBU, and the most any of its sides moved, metres.</summary>
    public sealed record BlockMove(string Name, C3dPoint3 Min, C3dPoint3 Size, double LargestM);

    /// <summary>
    /// Close Gaps — each enabled block's sides moved out to meet the nearest facing side of another enabled block, or the board's
    /// edge (its laminate's footprint), when they stop short of it by no more than <see cref="GapReach"/>. Blocks drawn by hand to
    /// tile a board stop tens of micrometres short of each other, and every pour, slab and via crossing those strips stays in
    /// the run, cut by each block it touches: each block added makes another seam, and more vias stay meshed one by one. Blocks
    /// are taken in the document's order, each seeing its neighbours as already moved, so a gap is closed from one side only.
    /// Heights are left alone (Fit Height to Vias sets them), and so is a side that would cut into a part on the board. Empty
    /// when nothing moves.
    /// </summary>
    public static IReadOnlyList<BlockMove> ClosedGaps(C3dDocument doc, C3dElaboration e)
    {
        var enabled = doc.EffectiveBlocks.Where(b => b.Enabled).ToList();
        if (enabled.Count == 0) return [];
        double dbuPerM = doc.DbuPerMicron * 1e6;
        long reach = (long)Math.Round(GapReach * dbuPerM);
        // the board's extent, DBU: its laminate's footprint
        long? bx0 = null, by0 = null, bx1 = null, by1 = null;
        foreach (var s in e.Solids)
            if (s.Role != Em3dRole.Air && e.Origins.TryGetValue(s.Name, out var o) && o.StackupEntry is not null && o.Kind == Em3dObjectKind.Dielectric
                && Footprint(s.Primitive) is { } fp && fp.Count > 0)
            {
                var r = Clipper.GetBounds(fp);
                long D(long nm) => (long)Math.Round(nm / Nm * dbuPerM, MidpointRounding.AwayFromZero);
                bx0 = Math.Min(bx0 ?? long.MaxValue, D(r.left)); bx1 = Math.Max(bx1 ?? long.MinValue, D(r.right));
                by0 = Math.Min(by0 ?? long.MaxValue, D(r.top)); by1 = Math.Max(by1 ?? long.MinValue, D(r.bottom));
            }
        // [x0, y0, x1, y1] per block, moved in place
        var box = enabled.Select(b => new[] { b.Min.X, b.Min.Y, b.Min.X + b.Size.X, b.Min.Y + b.Size.Y }).ToList();
        var largest = new long[enabled.Count];
        for (int i = 0; i < box.Count; i++)
            for (int side = 0; side < 4; side++)
            {
                var me = box[i];
                int axis = side % 2;                 // 0 x, 1 y
                bool high = side >= 2;               // the side at x1 / y1
                long at = me[side];
                long best = long.MaxValue;
                for (int j = 0; j < box.Count; j++)
                {
                    if (j == i) continue;
                    var other = box[j];
                    int across = 1 - axis;
                    // the other block faces this side only where their spans along the side overlap
                    if (!(other[across] < me[across + 2] && other[across + 2] > me[across])) continue;
                    long gap = high ? other[axis] - at : at - other[axis + 2];
                    if (gap > 0) best = Math.Min(best, gap);
                }
                long? edge = (axis, high) switch { (0, false) => bx0, (0, true) => bx1, (1, false) => by0, _ => by1 };
                if (edge is { } ed && (high ? ed - at : at - ed) is var toEdge && toEdge > 0) best = Math.Min(best, toEdge);
                if (best == long.MaxValue || best > reach) continue;
                me[side] = high ? at + best : at - best;
                // a side moved into a part on the board (not board, plane or via) would make the block refuse: left as drawn
                var trial = new C3dEffectiveBlock { Name = enabled[i].Name, Min = new(me[0], me[1], enabled[i].Min.Z),
                                                    Size = new(me[2] - me[0], me[3] - me[1], enabled[i].Size.Z), Enabled = true };
                if (Intruder(doc, e, trial) is not null) { me[side] = at; continue; }
                largest[i] = Math.Max(largest[i], best);
            }
        var moves = new List<BlockMove>();
        for (int i = 0; i < enabled.Count; i++)
        {
            if (largest[i] == 0) continue;
            var b = enabled[i];
            var (x0, y0, x1, y1) = (box[i][0], box[i][1], box[i][2], box[i][3]);
            moves.Add(new BlockMove(b.Name, new C3dPoint3(x0, y0, b.Min.Z), new C3dPoint3(x1 - x0, y1 - y0, b.Size.Z), largest[i] / dbuPerM));
        }
        return moves;
    }

    /// <summary>The blocks leave less than this share of the board uncovered: a gap left by hand between blocks meant to tile it.</summary>
    public const double NearlyTiled = 0.05;

    private static string Pct(double f) => (100 * f).ToString(f is > 0.999 and < 1 ? "0.###" : "0.#", System.Globalization.CultureInfo.InvariantCulture) + " %";

    /// <summary>
    /// The via barrels under an enabled block's footprint that no block replaces because they run past its top or bottom, and
    /// the z span they run over (metres). What the many-vias warning and a block's row say: such a via stays meshed one by one.
    /// </summary>
    public static (int Count, double Z0, double Z1, string Block) ViasReachingOut(C3dDocument doc, C3dElaboration e,
                                                                                  IReadOnlyList<C3dEffectiveBlock> blocks,
                                                                                  IReadOnlySet<string> replaced)
    {
        int n = 0;
        double z0 = double.PositiveInfinity, z1 = double.NegativeInfinity;
        string first = "";
        var boxes = blocks.Select(b => (b.Name, Box: Box(doc, b))).ToList();
        foreach (var s in e.Solids)
        {
            if (replaced.Contains(s.Name)) continue;
            foreach (var (name, (lo, hi)) in boxes)
            {
                if (!ViaUnder(e, s, lo, hi)) continue;
                var bb = Em3dProblem.Bounds(s.Primitive);
                if (bb.Z1 <= lo.Z || bb.Z0 >= hi.Z) continue;    // wholly above or below it: the block was never over it
                // held top to bottom, it is kept for another reason (its barrel straddles the block's side), which height cannot fix
                if (bb.Z0 >= lo.Z - CoverTolerance && bb.Z1 <= hi.Z + CoverTolerance) continue;
                if (n++ == 0) first = name;
                z0 = Math.Min(z0, bb.Z0); z1 = Math.Max(z1, bb.Z1);
                break;
            }
        }
        return (n, z0, z1, first);
    }

    /// <summary>The material name an effective block's region carries (no technology record has it).</summary>
    public static string EffectiveMaterial(string block) => $"effective block {block}";

    /// <summary>True for the material an effective block's region carries.</summary>
    public static bool IsEffectiveMaterial(string material) => material.StartsWith("effective block ", StringComparison.Ordinal);

    private static bool Cuts((double X0, double Y0, double Z0, double X1, double Y1, double Z1) a, Point3 lo, Point3 hi, double tol)
        => a.X0 < hi.X - tol && a.X1 > lo.X + tol && a.Y0 < hi.Y - tol && a.Y1 > lo.Y + tol && a.Z0 < hi.Z - tol && a.Z1 > lo.Z + tol;

    private static bool Within((double X0, double Y0, double Z0, double X1, double Y1, double Z1) a, Point3 lo, Point3 hi, double tol)
        => a.X0 >= lo.X - tol && a.X1 <= hi.X + tol && a.Y0 >= lo.Y - tol && a.Y1 <= hi.Y + tol && a.Z0 >= lo.Z - tol && a.Z1 <= hi.Z + tol;

    private static bool Touch(Rect64 a, Rect64 b) => a.left < b.right && b.left < a.right && a.top < b.bottom && b.top < a.bottom;

    private static string Um(double m) => (m * 1e6).ToString("G6", System.Globalization.CultureInfo.InvariantCulture);

    private static Paths64 Rect(Point3 lo, Point3 hi)
        => [[P(lo.X, lo.Y), P(hi.X, lo.Y), P(hi.X, hi.Y), P(lo.X, hi.Y)]];

    private static Point64 P(double x, double y) => new((long)Math.Round(x * Nm), (long)Math.Round(y * Nm));

    /// <summary>A solid's plan-view outline, or null when it is not upright.</summary>
    private static Paths64? Footprint(Em3dPrimitive p)
    {
        switch (p)
        {
            case Em3dExtrudedPolygon ep:
                var paths = new Paths64 { new Path64(ep.Outline.Select(q => P(q.X, q.Y))) };
                foreach (var h in ep.Holes) paths.Add(new Path64(h.Select(q => P(q.X, q.Y))));
                return paths;
            case Em3dBox bx:
                return Rect(bx.Min, bx.Max);
            case Em3dCylinder c when Math.Abs(c.AxisStart.X - c.AxisEnd.X) < 1e-12 && Math.Abs(c.AxisStart.Y - c.AxisEnd.Y) < 1e-12:
                // the polygon's area is the circle's: r' = r·sqrt(2π / (n·sin(2π/n)))
                double r = c.Radius * Math.Sqrt(2 * Math.PI / (CircleSegments * Math.Sin(2 * Math.PI / CircleSegments)));
                return [new Path64(Enumerable.Range(0, CircleSegments).Select(i =>
                    P(c.AxisStart.X + r * Math.Cos(2 * Math.PI * i / CircleSegments), c.AxisStart.Y + r * Math.Sin(2 * Math.PI * i / CircleSegments))))];
            default:
                return null;
        }
    }
}
