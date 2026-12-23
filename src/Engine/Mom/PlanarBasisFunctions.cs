// L8c — the rooftop basis function, stated once.
//
// D2: ROOFTOP OVER AN ADJACENT CELL PAIR, AND NOTHING ELSE. L8b's mesher already emits a
// PlanarBasis only where two cells genuinely share an edge, so the basis set is exactly the set with
// no charge accumulating on the metal's outer rim. There is no second basis family, no charge-only
// basis and no "half rooftop" at the boundary — adding one would put charge on the rim, which is
// physically wrong and would silently change every answer rather than failing.
//
// ══════════════════════════════════════════════════════════════════════════════════════════════
// THE DEFINITION, AND WHY IT IS WRITTEN IN THIS PARTICULAR NORMALISATION
// ══════════════════════════════════════════════════════════════════════════════════════════════
//
// A basis spans cells A and B sharing an edge; A is the lower-index (left, for X; below, for Y) cell
// — that is L8b's own construction order and it is a contract, not an observation. Let û be x̂ or ŷ
// and let ξ_a(r) be the distance from r to the cell's OUTER edge (the one the pair does not share),
// so ξ runs 0 → w on each cell and is continuous nowhere except where it needs to be. Then
//
//     f(r) = û · ξ_a(r) / Area(a)          for r in cell a ∈ {A, B}
//
// and three properties fall out rather than being imposed:
//
//   • CONTINUITY across the shared edge. There ξ_A = w_A and ξ_B = w_B, so both sides give
//     w/(w·L) = 1/L with L the shared edge's length. R-fil-1.
//   • ZERO on the pair's two outer edges, where ξ = 0. R-fil-1 — this is what keeps the charge off
//     the rim.
//   • ∇·f = ±1/Area(a) EXACTLY — a pulse on each cell, positive on A, negative on B — so
//     ∫∇·f dS = +1 − 1 = 0 to machine precision, not to a tolerance. R-fil-1's whole point: a basis
//     that does not conserve charge puts a monopole on every cell, and the wrongness looks like a bad
//     mesh rather than like a bad basis.
//
// The normalisation is "unit total current across the shared edge": ∫ f·û dℓ over that edge is
// L·(1/L) = 1 A. It is the choice that makes D4's per-CELL potential matrix exact — the divergence
// pulse integrates to ±1 on each cell, so the scalar block is a signed sum of cell-pair entries with
// no leftover factor.
//
// D5 — AN X-ROOFTOP AND A Y-ROOFTOP ARE POINTWISE ORTHOGONAL. f is purely x̂ or purely ŷ, so
// f_m·f_n ≡ 0 for a mixed pair and the whole VECTOR block vanishes there. In Michalski-Zheng
// formulation C — which is what L8a derived and what SpectralGreens implements — the vector kernel is
// a single scalar G_A with no xy component, so nothing reintroduces the coupling: a mixed pair
// couples through the SCALAR term alone. That halves the vector fill and gives Tier 4 a test that
// catches a formulation error immediately.
//
// ══════════════════════════════════════════════════════════════════════════════════════════════
// L9c / D2 — THE VIA IS A ROOFTOP ONE DIMENSION OVER, AND THAT IS WHY IT NEEDS NO SECOND FAMILY
// ══════════════════════════════════════════════════════════════════════════════════════════════
//
// D2 offered two constructions and said the measurement decides: (a) an attachment basis spanning
// the via and the horizontal cells at each foot, so ∫∇·f dS = 0 holds BY CONSTRUCTION exactly as the
// rooftop's does; or (b) a separate vertical basis plus an explicit continuity constraint ROW in the
// system. **(a), and it turns out not to be a new construction at all.**
//
// L8b's D8 put every conductor level on ONE SHARED TENSOR GRID, explicitly so that "L9's multi-level
// stack needs vertical current to cross between them, and a per-layer grid would make that a re-mesh
// rather than an addition". Take that seriously and make a via's footprint EXACTLY one cell of that
// grid. Then:
//
//   • a horizontal rooftop spans two cells adjacent in x (or y), and the unit current crosses their
//     shared EDGE;
//   • a via basis spans two cells adjacent in z — the same (IX, IY) on two consecutive levels — and
//     the unit current crosses their shared FOOTPRINT.
//
// Same object, one dimension over. ∇·f is the same ±1/Area pulse, positive on the lower cell (current
// leaving it upward) and negative on the upper one, so ∫∇·f dS = +1 − 1 = 0 to machine precision and
// not to a tolerance. R-fil-1 is unchanged and R-via-3 is satisfied by construction rather than by a
// constraint row — which is what keeps L8d's D1 intact (one factorisation, Y = BᵀZ⁻¹B, reciprocity
// structural). **Construction (b) was never reached for**, and the reason it was not is worth
// stating: it changes the SHAPE of the linear system, and D2 asked for that to be reported before
// being built.
//
// THE ONE THING THAT IS GENUINELY DIFFERENT, and it is not the divergence: the horizontal rooftop's
// weight is a linear RAMP ξ/Area, because its two cells are 2-D sheets and the current has to grow
// from zero at the far edge. A via's two cells are still sheets but the current crosses between them
// through the footprint AREA, not across an edge, so the vertical current density is UNIFORM at
// 1/Area over the footprint — the ramp degenerates. That is why Weight() is a constant for Z, and
// it is the same normalisation ("unit total current across the shared connection"), not a different
// one.
//
// ══════════════════════════════════════════════════════════════════════════════════════════════
// THE GROUND-ATTACHMENT (HALF) BASIS — ONE MESHED FOOT, AND ITS NET CHARGE IS NOT ZERO
// ══════════════════════════════════════════════════════════════════════════════════════════════
//
// A BACKSIDE via joins a signal level to the GROUND PLANE, which is the laterally infinite PEC the
// Green's function handles analytically and is never a meshed level. L9's own phase gate found that
// L9c's rooftop-in-z therefore cannot express the commonest via on a MMIC at all. What it needs is
// an ATTACHMENT basis: the same uniform 1/Area vertical weight over the footprint, one divergence
// pulse at the meshed foot, and NOTHING at the grounded foot.
//
// THE TWO STRUCTURAL INVARIANTS THAT DO NOT SURVIVE IT, both re-stated here rather than left to
// look like breakage:
//
//   (a) L9c's D5 asserts ∫∇·f dS = 0 as an EQUALITY on every basis. An attachment basis has ONE
//       pulse, so its net charge is ∓1 — balanced by its IMAGE below the plane, not by a second
//       pulse on the metal. Adding a compensating pulse "to restore D5" would double-count the
//       image the Green's function already carries. The equality that survives is |net| = 1 and it
//       is asserted exactly, not to a tolerance (ViaBasisTests).
//
//   (b) L8c's own header records that s_A + s_B = 0, so "any part of G_q that does not depend on ρ
//       contributes exactly ZERO to the scalar block". That cancellation is what makes the
//       EXTRACTED CONSTANT harmless everywhere else, and IT FAILS FOR THIS ROW: the four-term signed
//       sum degenerates to one term, so the constant survives into Z^φ. Nothing in the fill notices,
//       which is exactly why the ω → 0 capacitance is gated (R-gv-8, PlanarStaticLimitTests) rather
//       than the sign being reasoned about.
//
// SIGN CONVENTION, STATED ONCE AND DELIBERATELY NOT THE BRIEF'S. Its D4 calls the net charge "+1".
// This file instead keeps EVERY vertical basis's current flowing +z (A → B, upward), attachment
// included, so the ẑẑ block needs no per-basis direction factor and reciprocity stays structural
// with an attachment and an interior via in the SAME mesh — which is exactly the MMIC starter
// (a backside via and a Metal1↔Metal2 post). With that orientation the single pulse sits at the
// UPPER (meshed) foot and carries −1/Area, so the net charge on the metal is −1 and the plane's
// +1 image is the return. Matching the other vertical bases' direction is worth more than matching
// a sign in prose; the physics D4 is about — the charge is not zero, the ground plane is the
// return, do not add a compensating pulse — is unchanged.
//
// R-via-5 — WHERE VERTICAL BASES SIT IN THE UNKNOWN VECTOR IS A CONTRACT FROM THE MOMENT IT IS
// WRITTEN, because ports, the current-density map and de-embedding all index by it. **Every
// horizontal basis of every level comes before every vertical one.** Adding a via therefore renumbers
// no horizontal unknown, and adding a level renumbers no via — which is the property that matters,
// and which interleaving per level would destroy. See SurfaceMesher.

namespace CircuitRF.Engine.Mom;

/// <summary>
/// One cell of a rooftop's support, resolved into the numbers the fill actually uses: the cell, the
/// sign of its divergence pulse, and where its OUTER edge is.
/// </summary>
/// <param name="CellIndex">Index into <see cref="PlanarMesh.Cells"/>.</param>
/// <param name="Sign">+1 on the pair's lower-index cell, −1 on the other — the sign of ∇·f there.</param>
/// <param name="OuterEdge">The coordinate (x for an X basis, y for a Y basis) of the edge the pair
/// does NOT share. The linear weight is <c>|coord − OuterEdge| / Area</c>, and it is zero here.</param>
public readonly record struct RooftopHalf(int CellIndex, double Sign, double OuterEdge);

/// <summary>
/// The rooftop basis: evaluation, divergence, support, and the two half-descriptions the matrix fill
/// consumes. See the file header for the definition and for why it is normalised the way it is.
/// </summary>
public static class PlanarBasisFunctions
{
    /// <summary>
    /// The two halves of a rooftop, in the order (lower-index cell, higher-index cell) — i.e. the
    /// order L8b's <see cref="PlanarBasis"/> already fixes. <see cref="RooftopHalf.Sign"/> is +1 then
    /// −1, so the caller never has to rediscover which end of the pair the current flows out of.
    /// </summary>
    public static (RooftopHalf A, RooftopHalf B) Halves(PlanarMesh mesh, PlanarBasis basis)
    {
        // The GROUND-ATTACHMENT basis has ONE meshed foot. Both halves name that same cell so no
        // caller has to guard an index, and the GROUNDED half carries Sign = 0 — which makes the
        // fill's own four-term signed sum drop the ground terms with no special case anywhere. The
        // meshed half comes FIRST so Divergence's first-match walk returns the real pulse.
        if (basis.AttachesToGround)
            return (new RooftopHalf(basis.CellB, -1.0, double.NaN),
                    new RooftopHalf(basis.CellB,  0.0, double.NaN));

        var a = mesh.Cells[basis.CellA];
        var b = mesh.Cells[basis.CellB];

        return basis.Direction switch
        {
            PlanarBasisDirection.X =>
                (new RooftopHalf(basis.CellA, +1.0, a.XMin), new RooftopHalf(basis.CellB, -1.0, b.XMax)),
            PlanarBasisDirection.Y =>
                (new RooftopHalf(basis.CellA, +1.0, a.YMin), new RooftopHalf(basis.CellB, -1.0, b.YMax)),
            // PCM-4: a band basis's halves are not described by one outer coordinate — HalfSupports carries them. The
            // signs are what every caller of this method reads, and they follow the same A → B convention.
            PlanarBasisDirection.Edge =>
                (new RooftopHalf(basis.CellA, +1.0, double.NaN), new RooftopHalf(basis.CellB, -1.0, double.NaN)),
            // Z: the two halves are the two FOOT CELLS, on consecutive levels. There is no outer edge
            // to ramp from — the weight is uniform over the footprint — so OuterEdge is NaN rather
            // than a plausible-looking coordinate that a caller could quietly use.
            _ => (new RooftopHalf(basis.CellA, +1.0, double.NaN),
                  new RooftopHalf(basis.CellB, -1.0, double.NaN)),
        };
    }

    /// <summary>True for the vertical (via) basis — the one whose weight is uniform rather than a
    /// ramp, and whose two cells sit on different levels at the same grid position.</summary>
    public static bool IsVertical(PlanarBasis basis) => basis.Direction == PlanarBasisDirection.Z;

    /// <summary>
    /// <b>The two halves' SUPPORTS — the domain each half is integrated over and the affine weight on
    /// it.</b> This is the conformal-cell generalisation of <see cref="Halves"/>: for a whole
    /// rectangle it is the one strip carrying L8c's own <c>ξ/Area</c> ramp, and for a cut cell it is
    /// the piecewise ramp measured from the METAL's own outer boundary. See
    /// <see cref="RooftopSupport"/>'s header for why the ramp had to move and for what it buys.
    ///
    /// <para>Refuses a vertical basis by name: a via's weight is uniform over its footprint and has no
    /// outer edge to ramp from, so asking this of one would return a plausible ramp for a current that
    /// does not have one.</para>
    /// </summary>
    public static (RooftopSupport A, RooftopSupport B) Supports(PlanarMesh mesh, PlanarBasis basis)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        ArgumentNullException.ThrowIfNull(basis);
        if (basis.Direction == PlanarBasisDirection.Z)
            throw new ArgumentException(
                "A vertical (via) basis has no in-plane ramp: its current crosses the shared FOOTPRINT " +
                "with a uniform 1/Area density, so there is no outer edge for a weight to vanish on. " +
                "Use VerticalWeight.", nameof(basis));
        if (basis.IsEdge)
            throw new ArgumentException(
                "A band (Edge) basis's current is affine in both coordinates on a polygon that is not a grid " +
                "rectangle, so it has no strip ramp. Use HalfSupports.", nameof(basis));

        var a = mesh.Cells[basis.CellA];
        var b = mesh.Cells[basis.CellB];
        double shared = basis.Direction == PlanarBasisDirection.X ? a.XMax : a.YMax;
        return (RooftopSupport.Build(a, basis.Direction, sharedIsHigh: true,  shared),
                RooftopSupport.Build(b, basis.Direction, sharedIsHigh: false, shared));
    }

    /// <summary>
    /// <b><c>∫∇·f dS</c> over the basis's whole support</b> — the sum of its divergence pulses, each
    /// integrating to exactly its own sign. <b>0 for every rooftop and every interior via</b> (L9c's
    /// D5, unchanged and still an equality); <b>−1 for a ground-attachment basis</b>, whose return
    /// charge is the plane's image rather than a second pulse on the metal. See the file header for
    /// why a compensating pulse would double-count the image, and for the sign convention.
    /// </summary>
    public static double NetCharge(PlanarMesh mesh, PlanarBasis basis)
    {
        var (a, b) = Halves(mesh, basis);
        return a.Sign + b.Sign;
    }

    /// <summary>
    /// The scalar weight <c>ξ/Area</c> at a point of one half's cell — the magnitude of <c>f</c>
    /// there, its direction being <see cref="PlanarBasis.Direction"/>. Always ≥ 0; the sign that
    /// distinguishes the two halves belongs to the DIVERGENCE, not to the current.
    ///
    /// <para><b>This is the WHOLE-RECTANGLE form and it stays exactly as L8c wrote it.</b> On a cut
    /// cell <c>ξ</c> is measured from the metal's own outer boundary, which is not a single coordinate
    /// and therefore not expressible as a <see cref="RooftopHalf.OuterEdge"/> — ask
    /// <see cref="Supports"/> instead. Nothing calls this with a cut cell; the fill takes its weights
    /// from the support.</para>
    /// </summary>
    public static double Weight(PlanarCell cell, RooftopHalf half, PlanarBasisDirection direction,
                                double x, double y)
    {
        // L9c: the vertical basis's current crosses the shared FOOTPRINT rather than a shared edge,
        // so its density is uniform at 1/Area. Same normalisation, degenerate ramp — see the header.
        if (direction == PlanarBasisDirection.Z) return 1.0 / cell.Area;
        double coord = direction == PlanarBasisDirection.X ? x : y;
        return Math.Abs(coord - half.OuterEdge) / cell.Area;
    }

    /// <summary>
    /// <c>f(r)</c> as a two-component vector, zero outside the rooftop's own pair. This is the
    /// definition Tier 0 tests directly; the fill never calls it (it integrates the weight against a
    /// closed form instead), which is exactly why it is worth having a second, independent statement
    /// of the same thing.
    /// </summary>
    public static (double Fx, double Fy) Evaluate(PlanarMesh mesh, PlanarBasis basis, double x, double y)
    {
        // A vertical basis has NO in-plane current at all, so this is genuinely (0, 0) rather than
        // unimplemented — the whole of its current is ẑ and is read through VerticalWeight.
        if (basis.Direction == PlanarBasisDirection.Z) return (0.0, 0.0);
        if (basis.IsEdge)
        {
            var (ea, eb) = HalfSupports(mesh, basis);
            if (InRing(ea.Ring, x, y)) return ea.Current.At(x, y);
            if (InRing(eb.Ring, x, y)) return eb.Current.At(x, y);
            return (0.0, 0.0);
        }
        var (ha, hb) = Halves(mesh, basis);

        var ca = mesh.Cells[ha.CellIndex];
        var cb = mesh.Cells[hb.CellIndex];

        // A cut pair's ramp is measured from the METAL's own outer boundary and is piecewise affine,
        // so it is read off the support rather than from one OuterEdge coordinate.
        if (ca.IsCut || cb.IsCut)
        {
            var (sa, sb) = Supports(mesh, basis);
            foreach (var (cell, support) in new[] { (ca, sa), (cb, sb) })
                foreach (var strip in support.Strips)
                    if (InStrip(strip, x, y))
                    {
                        double ws = Math.Max(strip.At(x, y), 0.0) / cell.Area;
                        return basis.Direction == PlanarBasisDirection.X ? (ws, 0.0) : (0.0, ws);
                    }
            return (0.0, 0.0);
        }

        if (Inside(ca, x, y))
        {
            double w = Weight(ca, ha, basis.Direction, x, y);
            return basis.Direction == PlanarBasisDirection.X ? (w, 0.0) : (0.0, w);
        }

        if (Inside(cb, x, y))
        {
            double w = Weight(cb, hb, basis.Direction, x, y);
            return basis.Direction == PlanarBasisDirection.X ? (w, 0.0) : (0.0, w);
        }

        return (0.0, 0.0);
    }

    /// <summary>
    /// <c>∇·f</c> — the ±1/Area pulse. Zero outside the pair. The integral over the pair is exactly
    /// <c>+1 − 1</c> and is checked as an equality, not to a tolerance (R-fil-1).
    /// </summary>
    public static double Divergence(PlanarMesh mesh, PlanarBasis basis, double x, double y,
                                    int layerIndex = -1)
    {
        if (basis.IsEdge)
        {
            // PCM-4: the pulse lives on the half's SUPPORT, which for a grid cell is the strip the edge spans.
            if (layerIndex >= 0 && layerIndex != basis.LayerIndex) return 0.0;
            var (ea, eb) = HalfSupports(mesh, basis);
            if (InRing(ea.Ring, x, y)) return ea.Divergence;
            if (InRing(eb.Ring, x, y)) return eb.Divergence;
            return 0.0;
        }
        var (ha, hb) = Halves(mesh, basis);
        var ca = mesh.Cells[ha.CellIndex];
        var cb = mesh.Cells[hb.CellIndex];

        // A VERTICAL basis's two cells sit at the SAME (x, y) on two different levels, so the plain
        // in-plane containment test would answer "both" and the pulse would be counted twice. The
        // level has to be part of the question, and for a horizontal basis it is free (both cells are
        // on one level, so the default −1 means "this basis's own level" and nothing changes).
        if (layerIndex >= 0)
        {
            if (ca.LayerIndex == layerIndex && Inside(ca, x, y)) return ha.Sign / ca.Area;
            if (cb.LayerIndex == layerIndex && Inside(cb, x, y)) return hb.Sign / cb.Area;
            return 0.0;
        }

        if (basis.Direction == PlanarBasisDirection.Z)
            throw new ArgumentException(
                "A vertical (via) basis spans two cells at the same (x, y) on DIFFERENT levels, so " +
                "its divergence is not a function of (x, y) alone. Pass the layer index.",
                nameof(basis));

        if (Inside(ca, x, y)) return ha.Sign / ca.Area;
        if (Inside(cb, x, y)) return hb.Sign / cb.Area;
        return 0.0;
    }

    /// <summary>
    /// <b>The vertical current density of a via basis</b> — uniform at <c>1/Area</c> over the shared
    /// footprint and zero elsewhere, which is the whole of its current. Zero for a horizontal basis,
    /// as a statement rather than as an unimplemented case.
    /// </summary>
    public static double VerticalWeight(PlanarMesh mesh, PlanarBasis basis, double x, double y)
    {
        if (basis.Direction != PlanarBasisDirection.Z) return 0.0;
        var a = mesh.Cells[basis.CellA];
        return Inside(a, x, y) ? 1.0 / a.Area : 0.0;
    }

    /// <summary>
    /// The length of the edge the pair shares — the transverse extent the unit current is spread
    /// over, and therefore the value of <c>|f|</c> exactly on that edge.
    /// </summary>
    public static double SharedEdgeLength(PlanarMesh mesh, PlanarBasis basis)
    {
        var a = mesh.Cells[basis.CellA];
        return basis.Direction switch
        {
            PlanarBasisDirection.X => a.Height,
            PlanarBasisDirection.Y => a.Width,
            PlanarBasisDirection.Edge => PlanarElementShape.Len(
                PlanarElementShape.Sub(basis.EdgeEnd!.Value, basis.EdgeStart!.Value)),
            _ => throw new ArgumentException(
                "A vertical (via) basis has no shared EDGE — its unit current crosses the shared " +
                "FOOTPRINT of the two foot cells, an area rather than a length. Use " +
                "SharedFootprintArea. The two are the same quantity in the normalisation (\"unit " +
                "total current across the shared connection\") and different in dimension, which is " +
                "exactly why this refuses rather than returning a width.", nameof(basis)),
        };
    }

    /// <summary>The area the vertical basis's unit current crosses — the Z analogue of
    /// <see cref="SharedEdgeLength"/>, and therefore the value of <c>|f|</c> on the footprint.</summary>
    public static double SharedFootprintArea(PlanarMesh mesh, PlanarBasis basis)
    {
        if (basis.Direction != PlanarBasisDirection.Z)
            throw new ArgumentException("Only a vertical (via) basis has a shared footprint.", nameof(basis));
        return mesh.Cells[basis.CellA].Area;
    }

    /// <summary>
    /// Half-open containment, so a point on a shared gridline belongs to exactly one cell. The
    /// upper edges of the whole pair are closed, so the pair's own outer boundary is included — which
    /// matters only because <c>f</c> is zero there anyway.
    ///
    /// <para><b>The METAL, not the rectangle, once a cell is cut.</b> A rectangle test would report a
    /// divergence pulse at a point of the cell that carries no conductor, which is exactly the class
    /// of silent error the conformal phase exists to remove.</para>
    /// </summary>
    private static bool Inside(PlanarCell c, double x, double y) =>
        c.Region is { } r ? r.Contains(x, y)
                          : x >= c.XMin && x <= c.XMax && y >= c.YMin && y <= c.YMax;

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // PCM-4 — R-pcm4-3: the half of ANY horizontal basis as a support polygon and an affine current
    // ══════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// <b>PCM-4 — both halves of a horizontal basis as polygons with affine currents</b>, in the order (CellA, CellB),
    /// signs +1 then −1, each carrying unit total current across the shared edge. One function for every kind: a grid
    /// rooftop's half is its whole cell with today's ramp (<c>x̂·(x − XMin)/Area</c> on A, <c>x̂·(XMax − x)/Area</c> on B, the
    /// same <see cref="Halves"/> describes); a band basis's half is a triangle, a rotated rectangle, a curved-row trapezoid,
    /// or the strip of a grid cell its edge spans. See PlanarBandElements.cs for the two constructions.
    ///
    /// <para>Refuses a vertical basis, a cut cell's half (its ramp is piecewise — <see cref="Supports"/>) and a local-grid
    /// segment rooftop (its coarse half is <see cref="PlanarLocalGrid.Supports"/>'s), each by name.</para>
    /// </summary>
    public static (PlanarBasisHalf A, PlanarBasisHalf B) HalfSupports(PlanarMesh mesh, PlanarBasis basis)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        ArgumentNullException.ThrowIfNull(basis);
        if (basis.Direction == PlanarBasisDirection.Z || basis.AttachesToGround)
            throw new ArgumentException("A vertical (via) basis has no in-plane half.", nameof(basis));
        var a = mesh.Cells[basis.CellA];
        var b = mesh.Cells[basis.CellB];

        if (!basis.IsEdge)
        {
            if (a.IsCut || b.IsCut)
                throw new ArgumentException("A cut cell's ramp is piecewise affine; use Supports.", nameof(basis));
            // PCM-6 — on a SUPPORT mesh (PlanarLocalGridFill.SupportMesh) a block cell is a support rectangle of its own and
            // its rooftop half is the whole of it, exactly as on a tensor grid; only the block mesh itself refuses.
            if (basis.IsSegment || ((a.IsBlock || b.IsBlock) && mesh.BlockSource is null))
                throw new ArgumentException(
                    "A local-grid rooftop's coarse half is a strip of a block; use PlanarLocalGrid.Supports.", nameof(basis));
            var (p0, p1) = PlanarBandMesh.SharedEdge(mesh, basis);
            return (QuadHalf(basis.CellA, RectRing(a), p0, p1, +1.0, whole: true),
                    QuadHalf(basis.CellB, RectRing(b), p0, p1, -1.0, whole: true));
        }

        if (basis.EdgeStart is not { } e0 || basis.EdgeEnd is not { } e1)
            throw new ArgumentException("A band basis names its shared edge.", nameof(basis));

        // R-pcm4-2b — a triangle facing a curved-row trapezoid takes the TRAPEZOID's normal-current profile: see
        // TriangleHalf. Every other pairing carries the plain profile on both sides.
        bool trapA = a.Shape?.Kind == PlanarElementKind.CurvedRowTrapezoid;
        bool trapB = b.Shape?.Kind == PlanarElementKind.CurvedRowTrapezoid;
        bool triA = a.Shape?.Kind == PlanarElementKind.Triangle;
        bool triB = b.Shape?.Kind == PlanarElementKind.Triangle;
        if (trapA && triB)
        {
            var ha = BandHalf(basis.CellA, a, e0, e1, +1.0, null);
            return (ha, BandHalf(basis.CellB, b, e0, e1, -1.0, ha));
        }
        if (trapB && triA)
        {
            var hb = BandHalf(basis.CellB, b, e0, e1, -1.0, null);
            return (BandHalf(basis.CellA, a, e0, e1, +1.0, hb), hb);
        }
        return (Half(basis.CellA, a, +1.0), Half(basis.CellB, b, -1.0));

        PlanarBasisHalf Half(int index, PlanarCell cell, double sign)
        {
            if (!basis.OverWholeFace || cell.Shape is not null) return BandHalf(index, cell, e0, e1, sign, null);
            var (from, to) = FaceOf(cell, e0, e1);
            return QuadHalf(index, RectRing(cell), from, to, sign, whole: true);
        }
    }

    /// <summary>The whole face of a grid cell that a segment of it lies on.</summary>
    internal static (EmPoint From, EmPoint To) FaceOf(PlanarCell cell, EmPoint e0, EmPoint e1)
    {
        double mx = 0.5 * (e0.X + e1.X), my = 0.5 * (e0.Y + e1.Y);
        double w = Math.Abs(mx - cell.XMin), e = Math.Abs(mx - cell.XMax), s = Math.Abs(my - cell.YMin), n = Math.Abs(my - cell.YMax);
        if (Math.Min(w, e) < Math.Min(s, n))
        {
            double x = w < e ? cell.XMin : cell.XMax;
            return (new(x, cell.YMin), new(x, cell.YMax));
        }
        double y = s < n ? cell.YMin : cell.YMax;
        return (new(cell.XMin, y), new(cell.XMax, y));
    }

    /// <summary>
    /// <b>PCM-10 R-pcm10-5 — a WALL basis's horizontal current on its foot triangles</b>: the triangle half whose shared edge
    /// is the wall's segment, one per meshed foot, sign as <see cref="Halves"/> gives it (+1 on the lower level, the
    /// current leaving the triangle through the segment and rising; −1 on the upper level and on a ground wall's one foot).
    /// Its divergence is the ±1/A pulse the fill's scalar term has always put on that triangle, so the wall's current is the
    /// panel AND this fan: a panel current alone would end on the segment as a line charge, which no fill term carries.
    /// </summary>
    public static PlanarBasisHalf[] WallFeet(PlanarMesh mesh, PlanarBasis basis)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        ArgumentNullException.ThrowIfNull(basis);
        if (!basis.IsWall) throw new ArgumentException("Not a wall basis.", nameof(basis));
        var (a, b) = Halves(mesh, basis);
        var e0 = basis.EdgeStart!.Value; var e1 = basis.EdgeEnd!.Value;
        var r = new List<PlanarBasisHalf>(2);
        foreach (var p in new[] { a, b })
        {
            if (p.Sign == 0) continue;
            var shape = mesh.Cells[p.CellIndex].Shape
                ?? throw new ArgumentException($"Wall foot {p.CellIndex} is not a band element.", nameof(basis));
            r.Add(TriangleHalf(p.CellIndex, shape, e0, e1, p.Sign));
        }
        return [.. r];
    }

    internal static PlanarBasisHalf BandHalf(int index, PlanarCell cell, EmPoint e0, EmPoint e1, double sign,
                                            PlanarBasisHalf? profileOf)
    {
        if (cell.IsCut)
            throw new ArgumentException($"Cell {index} is a cut cell; a band basis never joins one.");
        if (cell.Shape is not { } shape)
            return QuadHalf(index, RectRing(cell), e0, e1, sign, whole: false);
        return shape.Kind == PlanarElementKind.Triangle
            ? TriangleHalf(index, shape, e0, e1, sign, profileOf)
            : QuadHalf(index, shape.Ring, e0, e1, sign, whole: false);
    }

    private static EmPoint[] RectRing(PlanarCell c) =>
        [new(c.XMin, c.YMin), new(c.XMax, c.YMin), new(c.XMax, c.YMax), new(c.XMin, c.YMax)];

    /// <summary>
    /// A triangle half: <c>f = M·(r − p)</c>, p the vertex opposite the shared edge, with <c>M·t_k = λ_k·t_k</c> along the
    /// two edges <c>t_k = e_k − p</c> that meet at p. Those two eigen-directions are what keep the normal current zero on
    /// both of them, so the family is exactly two-parametric; unit flux fixes one parameter and the normal current at
    /// the shared edge's two ends, <c>v_k = λ_k·(n̂·t_k)</c>, is the other. Equal ends (<c>λ₁ = λ₂ = ±1/(2A)</c>) is the
    /// standard <c>f = ±(r − p)/(2A)</c>, which is what every pairing except one uses.
    ///
    /// <para><b>The exception is a triangle facing a curved-row trapezoid</b> (<paramref name="profileOf"/>): the
    /// trapezoid's normal current rises linearly along its cut, so no constant-profile half conforms to it, and the
    /// triangle takes the trapezoid's two end values instead. That is what makes R-pcm4-2b's triangle layer between a
    /// curved row and a straight cell conforming: the layer's other edges carry the standard profile. The divergence is
    /// still <c>λ₁ + λ₂ = ±1/A</c>, because the end values integrate to one ampere.</para>
    /// </summary>
    private static PlanarBasisHalf TriangleHalf(int index, PlanarElementShape t, EmPoint e0, EmPoint e1, double sign,
                                                PlanarBasisHalf? profileOf = null)
    {
        var r = t.Ring;
        double scale = t.Diameter, tol = 1e-9 * scale;
        int free = -1;
        for (int i = 0; i < 3; i++)
        {
            var u = r[(i + 1) % 3]; var v = r[(i + 2) % 3];
            bool match = (Close(u, e0, tol) && Close(v, e1, tol)) || (Close(u, e1, tol) && Close(v, e0, tol));
            if (match) { free = i; break; }
        }
        if (free < 0)
            throw new ArgumentException($"Band element {index}: the shared edge is not one of the triangle's edges.");
        var p = r[free];
        double ox = t.CentroidX, oy = t.CentroidY;
        if (profileOf is null)
        {
            double k = sign / (2.0 * t.Area);
            var cur = new PlanarAffineCurrent(ox, oy, k * (ox - p.X), k, 0.0, k * (oy - p.Y), 0.0, k);
            return new PlanarBasisHalf(index, sign, r, cur, t.Area, IsWholeCell: true);
        }

        // n̂: the edge normal pointing away from p, so n̂·t_k = h > 0 for both k.
        var d = PlanarElementShape.Sub(e1, e0);
        double len = PlanarElementShape.Len(d);
        var n = new EmPoint(d.Y / len, -d.X / len);
        var t0 = PlanarElementShape.Sub(e0, p);
        var t1 = PlanarElementShape.Sub(e1, p);
        if (PlanarElementShape.Dot(n, t0) < 0) n = new EmPoint(-n.X, -n.Y);
        // the partner's normal current along n̂ at the two ends; the triangle must carry the same
        var f0 = profileOf.Current.At(e0.X, e0.Y);
        var f1 = profileOf.Current.At(e1.X, e1.Y);
        double v0 = f0.X * n.X + f0.Y * n.Y, v1 = f1.X * n.X + f1.Y * n.Y;
        double l0 = v0 / PlanarElementShape.Dot(n, t0), l1 = v1 / PlanarElementShape.Dot(n, t1);
        // M = [l0·t0, l1·t1]·[t0, t1]⁻¹
        double det = t0.X * t1.Y - t1.X * t0.Y;
        double i00 = t1.Y / det, i01 = -t1.X / det, i10 = -t0.Y / det, i11 = t0.X / det;
        double mxx = l0 * t0.X * i00 + l1 * t1.X * i10, mxy = l0 * t0.X * i01 + l1 * t1.X * i11;
        double myx = l0 * t0.Y * i00 + l1 * t1.Y * i10, myy = l0 * t0.Y * i01 + l1 * t1.Y * i11;
        double ux = ox - p.X, uy = oy - p.Y;
        var c = new PlanarAffineCurrent(ox, oy, mxx * ux + mxy * uy, mxx, mxy, myx * ux + myy * uy, myx, myy);
        if (Math.Abs(c.Divergence * t.Area - sign) > 1e-9)
            throw new ArgumentException(
                $"Band element {index}: the triangle facing a curved row carries {c.Divergence * t.Area:G6} A, not {sign}.");
        return new PlanarBasisHalf(index, sign, r, c, t.Area, IsWholeCell: true);
    }

    /// <summary>
    /// f = κ·ŝ_flow·d(r, F) on the strip of a quadrilateral whose two side edges are parallel; see the file header of
    /// PlanarBandElements.cs. <paramref name="whole"/> asserts the segment is a whole face (a grid rooftop), which keeps
    /// the cell's own ring and area so a grid half is described by the cell's own numbers.
    /// </summary>
    /// <summary>BST-10 — a rooftop half on a quadrilateral PIECE of a cell (a DC atom), entering through the whole face
    /// <paramref name="e0"/>–<paramref name="e1"/> of that piece; the piece's two side edges must be parallel.</summary>
    internal static PlanarBasisHalf QuadHalfOnPiece(int index, IReadOnlyList<EmPoint> piece, EmPoint e0, EmPoint e1, double sign)
        => QuadHalf(index, piece, e0, e1, sign, whole: true) with { IsWholeCell = false };

    private static PlanarBasisHalf QuadHalf(int index, IReadOnlyList<EmPoint> q, EmPoint e0, EmPoint e1, double sign,
                                            bool whole)
    {
        double scale = 0;
        foreach (var u in q) foreach (var v in q) scale = Math.Max(scale, Math.Abs(u.X - v.X) + Math.Abs(u.Y - v.Y));
        double tol = 1e-9 * scale;

        int face = -1;
        for (int i = 0; i < 4; i++)
            if (OnSegment(q[i], q[(i + 1) % 4], e0, tol) && OnSegment(q[i], q[(i + 1) % 4], e1, tol)) { face = i; break; }
        if (face < 0)
            throw new ArgumentException($"Cell {index}: the shared edge lies on none of its faces.");

        var s0 = q[face]; var s1 = q[(face + 1) % 4];
        var f0 = q[(face + 2) % 4]; var f1 = q[(face + 3) % 4];        // the far face, running f0 → f1
        var side1 = PlanarElementShape.Sub(s1, f0);                       // far → shared, at the face's second end
        var side0 = PlanarElementShape.Sub(s0, f1);                       // far → shared, at its first end
        if (Math.Abs(PlanarElementShape.Cross(side0, side1)) > 1e-9 * (PlanarElementShape.Len(side0) * PlanarElementShape.Len(side1))
            || PlanarElementShape.Dot(side0, side1) <= 0)
            throw new ArgumentException(
                $"Cell {index}: the edges joining the shared face to the opposite one are not parallel, so no affine " +
                "current with zero normal flux on them exists. A curved-row trapezoid is joined across its cuts, never its chords.");
        double sl = PlanarElementShape.Len(side1);
        var sIn = new EmPoint(side1.X / sl, side1.Y / sl);               // ŝ, from the far face toward the shared one

        var fd = PlanarElementShape.Sub(f1, f0);
        double fl = PlanarElementShape.Len(fd);
        var nF = new EmPoint(-fd.Y / fl, fd.X / fl);
        if (PlanarElementShape.Dot(nF, PlanarElementShape.Sub(s0, f0)) < 0) nF = new EmPoint(-nF.X, -nF.Y);
        double sn = PlanarElementShape.Dot(sIn, nF);                     // > 0

        IReadOnlyList<EmPoint> ring;
        if (whole || (Close(e0, s0, tol) && Close(e1, s1, tol)) || (Close(e0, s1, tol) && Close(e1, s0, tol)))
            ring = q;
        else
        {
            EmPoint Sweep(EmPoint p)
            {
                double t = PlanarElementShape.Dot(nF, PlanarElementShape.Sub(p, f0)) / sn;
                return new EmPoint(p.X - t * sIn.X, p.Y - t * sIn.Y);
            }
            // keep the face's own running direction so the strip is counter-clockwise like its quad
            bool forward = PlanarElementShape.Dot(PlanarElementShape.Sub(e1, e0), PlanarElementShape.Sub(s1, s0)) > 0;
            var a0 = forward ? e0 : e1; var a1 = forward ? e1 : e0;
            ring = [a0, a1, Sweep(a1), Sweep(a0)];
        }

        double area = PolygonIntegrals.Area(ring, ring[0].X, ring[0].Y);
        double ox = ring[0].X + PolygonIntegrals.AreaMoment(ring, ring[0].X, ring[0].Y, alongX: true) / area;
        double oy = ring[0].Y + PolygonIntegrals.AreaMoment(ring, ring[0].X, ring[0].Y, alongX: false) / area;

        double kappa = sign / (area * sn);                                // sign·κ, ŝ_flow = sign·ŝ_in
        double d0 = nF.X * (ox - f0.X) + nF.Y * (oy - f0.Y);              // d at the origin
        var cur = new PlanarAffineCurrent(ox, oy,
            kappa * sIn.X * d0, kappa * sIn.X * nF.X, kappa * sIn.X * nF.Y,
            kappa * sIn.Y * d0, kappa * sIn.Y * nF.X, kappa * sIn.Y * nF.Y);
        bool isWhole = ReferenceEquals(ring, q);
        return new PlanarBasisHalf(index, sign, ring, cur, area, isWhole);
    }

    private static bool Close(EmPoint a, EmPoint b, double tol) => Math.Abs(a.X - b.X) <= tol && Math.Abs(a.Y - b.Y) <= tol;

    private static bool OnSegment(EmPoint a, EmPoint b, EmPoint p, double tol)
    {
        var d = PlanarElementShape.Sub(b, a);
        var ap = PlanarElementShape.Sub(p, a);
        double len = PlanarElementShape.Len(d);
        if (Math.Abs(PlanarElementShape.Cross(d, ap)) > tol * len) return false;
        double t = PlanarElementShape.Dot(d, ap);
        return t >= -tol * len && t <= len * len + tol * len;
    }

    /// <summary>Counter-clockwise convex containment, edges included.</summary>
    private static bool InRing(IReadOnlyList<EmPoint> ring, double x, double y)
    {
        double scale = 0;
        for (int i = 0, n = ring.Count, j = n - 1; i < n; j = i++)
            scale = Math.Max(scale, Math.Abs(ring[i].X - ring[j].X) + Math.Abs(ring[i].Y - ring[j].Y));
        double tol = 1e-9 * scale * scale;
        for (int i = 0, n = ring.Count, j = n - 1; i < n; j = i++)
        {
            double cross = (ring[i].X - ring[j].X) * (y - ring[j].Y) - (ring[i].Y - ring[j].Y) * (x - ring[j].X);
            if (cross < -tol) return false;
        }
        return true;
    }

    /// <summary>Convex, counter-clockwise containment for one weight strip.</summary>
    private static bool InStrip(WeightStrip strip, double x, double y)
    {
        var ring = strip.Ring;
        double scale = 0;
        for (int i = 0, n = ring.Length, j = n - 1; i < n; j = i++)
            scale = Math.Max(scale, Math.Abs(ring[i].X - ring[j].X) + Math.Abs(ring[i].Y - ring[j].Y));
        double tol = 1e-9 * scale * scale;

        for (int i = 0, n = ring.Length, j = n - 1; i < n; j = i++)
        {
            double cross = (ring[i].X - ring[j].X) * (y - ring[j].Y)
                         - (ring[i].Y - ring[j].Y) * (x - ring[j].X);
            if (cross < -tol) return false;
        }
        return true;
    }
}
