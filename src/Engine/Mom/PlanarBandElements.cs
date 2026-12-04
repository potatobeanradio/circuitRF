// PCM-4 — the band's elements, the halves of a band basis, and the mesh-level contract a band mesh keeps.
//
// D1 of brief-pcm-0-overview.md: the interior stays the structured grid, and only metal near an oblique or curved
// edge is re-meshed as a conforming BAND of three element kinds:
//
//   • a rectangle ROTATED to an oblique edge (a stack row along a straight segment),
//   • a TRIANGLE (where segments meet, and between the rows and the grid),
//   • a CURVED-ROW TRAPEZOID on a circular arc: two chords parallel to each other and two cuts that meet at the arc's
//     centre (RESOLVED.md §PCM-2, the owner's choice for curves).
//
// D2: one EDGE basis over every pairing of those kinds and the grid rectangle. A half carries unit total current across
// the shared edge, an AFFINE current density f(r) = c + M·(r − o), and a constant divergence pulse ±1/area. Two
// constructions cover every kind:
//
//   TRIANGLE   f = ±(r − p)/(2A), p the vertex opposite the shared edge. Normal current is zero on the two edges at p
//              (r − p runs along them) and constant, 1/L, on the shared edge.
//   QUAD       f = ±κ·ŝ·d(r, F), where F is the face opposite the shared one, d the distance from F's line, ŝ the
//              direction of the two SIDE edges (the ones that join the two faces) and κ = 1/(A·|ŝ·n̂_F|). The side edges
//              are parallel to ŝ, so no current crosses them; d is zero on F; and ∇·f = κ·ŝ·n̂_F = ±1/A, so by the
//              divergence theorem exactly one ampere crosses the shared face. This one formula is the axis-aligned
//              rooftop (ŝ = x̂, F the far face), the rotated rectangle (ŝ the face normal) and the curved-row trapezoid
//              (ŝ along the chords) — PCM-2's "f = ŝ·c·d(r, far cut)" — with no case logic.
//
// A face SEGMENT (a band element meeting a grid cell, or a stack face split by the triangulation) takes the STRIP of the
// quad the segment spans: both endpoints swept along ŝ to F. For a rectangle that is PMS-4's own strip; for a
// trapezoid it is again a concurrent-cut trapezoid, because a line parallel to the chords meets the second cut at the
// same radius it left the first.
//
// CONFORMITY. Each half's normal current on the shared edge is affine along it. A rectangle's is the constant 1/L; a
// trapezoid's rises linearly with the distance from the centre, 2ρ/(ρ₂² − ρ₁²), whatever the angular step. So two
// rectangles conform, two trapezoids across a cut through one centre conform, and a rectangle against a trapezoid can
// NOT. A triangle is the joint: the affine currents with zero flux through two of its edges form a one-parameter
// family (f = M·(r − p) with the two edges at p as M's eigen-directions), and the parameter is the SLOPE of the normal
// current on the third edge. The standard member, f = ±(r − p)/(2A), is flat and conforms with a rectangle; the member
// that takes a trapezoid's two end values conforms with the trapezoid. So R-pcm4-2b's triangle layer between a curved
// row and a straight cell conforms on every edge, and PlanarBasisFunctions.HalfSupports picks the member by what the
// triangle faces. PlanarBandMesh.ConformityResidual measures it per basis, and Validate refuses a basis that does not
// conform, because a non-conforming pair puts a line charge on the shared edge that nothing downstream would notice.

using System.Numerics;

namespace CircuitRF.Engine.Mom;

/// <summary>PCM-4 — the three band element kinds (D1).</summary>
public enum PlanarElementKind
{
    /// <summary>A rectangle rotated to follow an oblique edge — one cell of a stack row.</summary>
    RotatedRectangle,
    /// <summary>A triangle: where segments meet, and between the rows and the grid.</summary>
    Triangle,
    /// <summary>A curved-row trapezoid: two parallel chords and two cuts that meet at <see cref="PlanarElementShape.Centre"/>.
    /// Carries current ALONG the curve only (R-pcm4-2b).</summary>
    CurvedRowTrapezoid,
}

/// <summary>
/// <b>PCM-4 — a band element's shape</b>: its kind and its vertex ring, counter-clockwise, in metres. A triangle has three
/// vertices and the other two kinds four. A curved-row trapezoid also names the arc's <see cref="Centre"/>, where its two
/// cuts meet. The constructor checks the shape is what its kind says, so a mis-built element is refused where it is made
/// rather than integrated as something else.
/// </summary>
public sealed record PlanarElementShape
{
    /// <summary>The kind.</summary>
    public PlanarElementKind Kind { get; }

    /// <summary>The vertex ring, counter-clockwise, metres.</summary>
    public IReadOnlyList<EmPoint> Ring { get; }

    /// <summary>The arc's centre for a <see cref="PlanarElementKind.CurvedRowTrapezoid"/>; null otherwise.</summary>
    public EmPoint? Centre { get; }

    /// <summary>The area, positive.</summary>
    public double Area { get; }

    /// <summary>The area centroid.</summary>
    public double CentroidX { get; }

    /// <inheritdoc cref="CentroidX"/>
    public double CentroidY { get; }

    public PlanarElementShape(PlanarElementKind kind, IReadOnlyList<EmPoint> ring, EmPoint? centre = null)
    {
        ArgumentNullException.ThrowIfNull(ring);
        Kind = kind;
        Ring = ring.ToArray();
        Centre = centre;

        int want = kind == PlanarElementKind.Triangle ? 3 : 4;
        if (ring.Count != want)
            throw new ArgumentException($"A {kind} has {want} vertices, not {ring.Count}.", nameof(ring));

        double a = PolygonIntegrals.Area(Ring, 0, 0);
        if (!(a > 0))
            throw new ArgumentException(
                $"A band element's ring must be counter-clockwise with a positive area; this {kind} has area {a:G6} m².",
                nameof(ring));
        Area = a;
        double ox = Ring[0].X, oy = Ring[0].Y;
        double al = PolygonIntegrals.Area(Ring, ox, oy);
        CentroidX = ox + PolygonIntegrals.AreaMoment(Ring, ox, oy, alongX: true) / al;
        CentroidY = oy + PolygonIntegrals.AreaMoment(Ring, ox, oy, alongX: false) / al;

        double scale = 0;
        foreach (var p in Ring) foreach (var q in Ring) scale = Math.Max(scale, Math.Abs(p.X - q.X) + Math.Abs(p.Y - q.Y));
        double tol = 1e-9 * scale;

        switch (kind)
        {
            case PlanarElementKind.Triangle:
                if (centre is not null) throw new ArgumentException("Only a curved-row trapezoid names a centre.", nameof(centre));
                break;

            case PlanarElementKind.RotatedRectangle:
                if (centre is not null) throw new ArgumentException("Only a curved-row trapezoid names a centre.", nameof(centre));
                for (int i = 0; i < 4; i++)
                {
                    var e0 = Sub(Ring[(i + 1) % 4], Ring[i]);
                    var e1 = Sub(Ring[(i + 2) % 4], Ring[(i + 1) % 4]);
                    if (Math.Abs(Dot(e0, e1)) > tol * (Len(e0) + Len(e1)))
                        throw new ArgumentException("A rotated rectangle's corners must be right angles.", nameof(ring));
                }
                break;

            case PlanarElementKind.CurvedRowTrapezoid:
                if (centre is not { } c)
                    throw new ArgumentException("A curved-row trapezoid names the centre its two cuts meet at.", nameof(centre));
                // Edges 1→2 and 3→0 are the chords (parallel), edges 0→1 and 2→3 are the cuts (through the centre).
                var ch0 = Sub(Ring[2], Ring[1]);
                var ch1 = Sub(Ring[0], Ring[3]);
                if (Math.Abs(Cross(ch0, ch1)) > tol * (Len(ch0) + Len(ch1)))
                    throw new ArgumentException(
                        "A curved-row trapezoid's chords (ring edges 1→2 and 3→0) must be parallel.", nameof(ring));
                foreach (var (p, q) in new[] { (Ring[0], Ring[1]), (Ring[2], Ring[3]) })
                {
                    var d = Sub(q, p);
                    var toC = Sub(c, p);
                    if (Math.Abs(Cross(d, toC)) > tol * (Len(d) + Len(toC)))
                        throw new ArgumentException(
                            "A curved-row trapezoid's cuts (ring edges 0→1 and 2→3) must both pass through its centre.",
                            nameof(centre));
                }
                break;
        }
    }

    /// <summary>
    /// <b>R-pcm4-5 — where a rotated rectangle sits in its straight run</b>: the run (one stack along one oblique segment),
    /// its index ALONG the run and its ROW across it; −1 when the producer did not say, which costs nothing but the
    /// class reuse. Two rectangles of one run whose along indices differ by the same amount and whose rows match are
    /// exact translates, so their interaction is one translation class — keyed on these integers, never on coordinates.
    /// </summary>
    public int Run { get; init; } = -1;

    /// <inheritdoc cref="Run"/>
    public int Along { get; init; } = -1;

    /// <inheritdoc cref="Run"/>
    public int Row { get; init; } = -1;

    /// <summary>The largest distance between two vertices.</summary>
    public double Diameter
    {
        get
        {
            double d = 0;
            foreach (var p in Ring) foreach (var q in Ring) d = Math.Max(d, Len(Sub(p, q)));
            return d;
        }
    }

    internal static EmPoint Sub(EmPoint a, EmPoint b) => new(a.X - b.X, a.Y - b.Y);
    internal static double Dot(EmPoint a, EmPoint b) => a.X * b.X + a.Y * b.Y;
    internal static double Cross(EmPoint a, EmPoint b) => a.X * b.Y - a.Y * b.X;
    internal static double Len(EmPoint a) => Math.Sqrt(a.X * a.X + a.Y * a.Y);
}

/// <summary>
/// <b>PCM-4 — an affine current density</b>, <c>f(r) = (C0x, C0y) + M·(r − origin)</c>, with M = [[Mxx, Mxy], [Myx, Myy]].
/// Written about an origin on its own support (the support's centroid) so a part far from the coordinate origin keeps its
/// digits.
/// </summary>
public readonly record struct PlanarAffineCurrent(
    double OriginX, double OriginY,
    double C0x, double Mxx, double Mxy,
    double C0y, double Myx, double Myy)
{
    /// <summary>f at a point.</summary>
    public (double X, double Y) At(double x, double y)
    {
        double u = x - OriginX, v = y - OriginY;
        return (C0x + Mxx * u + Mxy * v, C0y + Myx * u + Myy * v);
    }

    /// <summary>∇·f — a constant.</summary>
    public double Divergence => Mxx + Myy;

    /// <summary>The 2×3 coefficient matrix over φ = (1, x − ox, y − oy), row-major: [C0x, Mxx, Mxy, C0y, Myx, Myy].</summary>
    internal void CopyTo(Span<double> f)
    {
        f[0] = C0x; f[1] = Mxx; f[2] = Mxy;
        f[3] = C0y; f[4] = Myx; f[5] = Myy;
    }
}

/// <summary>
/// <b>PCM-4 — one half of a basis, as every kind is integrated</b> (R-pcm4-3): the cell it lies on, the sign of its
/// divergence pulse, its support polygon (the whole cell, the whole element, or the strip of a cell a face segment
/// spans), the affine current carrying unit total current across the shared edge, and the support's area.
/// </summary>
public sealed record PlanarBasisHalf(
    int CellIndex, double Sign, IReadOnlyList<EmPoint> Ring, PlanarAffineCurrent Current, double Area, bool IsWholeCell)
{
    /// <summary>∇·f on the support — <c>Sign/Area</c>.</summary>
    public double Divergence => Sign / Area;
}

/// <summary>
/// <b>PCM-4 — what a mesh carrying a band must satisfy, and the refusal for a consumer that cannot yet read one.</b>
/// </summary>
public static class PlanarBandMesh
{
    /// <summary>True when the mesh carries any band element or band basis.</summary>
    public static bool HasBand(PlanarMesh mesh)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        foreach (var c in mesh.Cells) if (c.IsBand) return true;
        foreach (var b in mesh.Bases) if (b.IsEdge) return true;
        return false;
    }

    /// <summary>PCM-7 — whether a mesh carries a wall basis.</summary>
    public static bool HasWalls(PlanarMesh mesh) => mesh.Bases.Any(b => b.IsWall);

    /// <summary>PCM-6 R-pcm6-7 — an edge port drawn on an oblique edge, naming the edge.</summary>
    public static PlanarBandRefusedException ObliquePortRefusal(int port, EmPoint a, EmPoint b,
                                                                SurfaceMesher.PlanarLengthFormat? format = null)
    {
        string P(EmPoint p) => $"({Len(p.X, format)}, {Len(p.Y, format)})";
        return new("a port on an oblique edge",
            $"Boundary cells = Band: port {port} sits on an oblique edge, from {P(a)} to {P(b)}. A port's feed is meshed on " +
            "the grid and needs a square end: draw a short feed square to the port's side at that end (the solver's own " +
            "calibration lead then grows from it), or set Boundary cells to Staircase.");
    }

    private static string Len(double m, SurfaceMesher.PlanarLengthFormat? format)
        => format is { } f ? f(m) : SurfaceMesher.Eng(m) + "m";

    /// <summary>The one refusal sentence for a consumer that cannot yet read a band mesh.</summary>
    public static string Refusal(string consumer)
        => $"This mesh carries a conforming band (Boundary cells = Band), and {consumer} cannot yet use one. " +
           "Mesh it with Boundary cells = Staircase for that.";

    /// <summary>Throws <see cref="PlanarBandRefusedException"/> naming <paramref name="consumer"/> when the mesh has a band.</summary>
    public static void EnsureNoBand(PlanarMesh mesh, string consumer)
    {
        if (HasBand(mesh)) throw new PlanarBandRefusedException(consumer);
    }

    /// <summary>
    /// <b>R-pcm4-6 / D4 — the ordering contract on a band mesh</b>, or null when it holds. Per level, the level's grid
    /// cells come before its band elements; every horizontal basis (X, Y, Edge) comes before every vertical one; and
    /// within a level the grid's bases come before the band's. Generation order inside each group is the producer's and
    /// is not re-derived here.
    /// </summary>
    public static string? OrderingViolation(PlanarMesh mesh)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        int prevLayer = -1; bool inBand = false;
        for (int i = 0; i < mesh.Cells.Count; i++)
        {
            var c = mesh.Cells[i];
            if (c.LayerIndex < prevLayer) return $"cell {i} is on level {c.LayerIndex}, after level {prevLayer}";
            if (c.LayerIndex > prevLayer) { prevLayer = c.LayerIndex; inBand = false; }
            if (c.IsBand) inBand = true;
            else if (inBand) return $"grid cell {i} follows a band element of its own level {c.LayerIndex}";
        }

        bool seenVertical = false; prevLayer = -1; inBand = false;
        for (int i = 0; i < mesh.Bases.Count; i++)
        {
            var b = mesh.Bases[i];
            if (b.Direction == PlanarBasisDirection.Z) { seenVertical = true; continue; }
            if (seenVertical) return $"horizontal basis {i} follows a vertical one";
            if (b.LayerIndex < prevLayer) return $"basis {i} is on level {b.LayerIndex}, after level {prevLayer}";
            if (b.LayerIndex > prevLayer) { prevLayer = b.LayerIndex; inBand = false; }
            if (b.IsEdge) inBand = true;
            else if (inBand) return $"grid basis {i} follows a band basis of its own level {b.LayerIndex}";
        }
        return null;
    }

    /// <summary>
    /// <b>The largest normal-current mismatch across one band basis's shared edge</b>, as a fraction of the mean normal
    /// current 1/L. Zero (to round-off) for a conforming pair; a trapezoid against a rectangle reads O(1).
    /// </summary>
    public static double ConformityResidual(PlanarMesh mesh, PlanarBasis basis)
    {
        var (ha, hb) = PlanarBasisFunctions.HalfSupports(mesh, basis);
        var (p0, p1) = SharedEdge(mesh, basis);
        var t = PlanarElementShape.Sub(p1, p0);
        double len = PlanarElementShape.Len(t);
        // the normal pointing out of half A into half B
        var n = new EmPoint(t.Y / len, -t.X / len);
        var toA = new EmPoint(ha.Current.OriginX - p0.X, ha.Current.OriginY - p0.Y);
        if (PlanarElementShape.Dot(n, toA) > 0) n = new EmPoint(-n.X, -n.Y);
        double worst = 0;
        foreach (var p in new[] { p0, p1 })
        {
            var fa = ha.Current.At(p.X, p.Y);
            var fb = hb.Current.At(p.X, p.Y);
            double d = (fa.X - fb.X) * n.X + (fa.Y - fb.Y) * n.Y;
            worst = Math.Max(worst, Math.Abs(d) * len);
        }
        return worst;
    }

    /// <summary>The shared edge of a horizontal basis, in metres.</summary>
    public static (EmPoint Start, EmPoint End) SharedEdge(PlanarMesh mesh, PlanarBasis basis)
    {
        if (basis.IsEdge) return (basis.EdgeStart!.Value, basis.EdgeEnd!.Value);
        var a = mesh.Cells[basis.CellA];
        return basis.Direction switch
        {
            PlanarBasisDirection.X => (new EmPoint(a.XMax, a.YMin), new EmPoint(a.XMax, a.YMax)),
            PlanarBasisDirection.Y => (new EmPoint(a.XMin, a.YMax), new EmPoint(a.XMax, a.YMax)),
            _ => throw new ArgumentException("A vertical basis has no shared edge.", nameof(basis)),
        };
    }

    /// <summary>
    /// <b>BST-1 — a spike seam, off by default and set by nothing in the product.</b> The band fill, the Gram and the DC
    /// solve all read an element's sheet through <see cref="PlanarMesh.SheetClassOf"/>, so a band element carrying a
    /// stack's parallel sheet is filled correctly; only this validation refused it, because stacked regions were vetoed
    /// from the band. <c>tools/PcmBandSpike --bst</c> sets it to measure a merged stacked line under the band. A film on
    /// a band element is allowed since BST-4, provided the element lies wholly on it.
    /// </summary>
    internal static bool StackedBandElementsForSpike;

    /// <summary>
    /// <b>BST-9 Part A — a spike seam, off (0) by default and set by nothing in the product.</b> The band on both levels of a
    /// via-stacked line: the band's veto no longer covers a metal-to-metal post's footprint (SurfaceMesher.BuildBand), a band
    /// element inside a post that has the same element on the post's other level gets a vertical basis joining the two
    /// (1 = V1: those are dropped again after the post sheet, so verticals stay on grid cells only; 2 = V2: they stay and
    /// BST-8's thinning chooses among them), and a band element inside a post carries the post's sheet.
    /// <c>tools/PcmBandSpike --bst9</c> sets it.
    /// </summary>
    internal static int TwoLevelBandForSpike;

    /// <summary>BST-9 — a vertical basis standing on two band elements (a post's vertical on the two-level band).</summary>
    internal static bool IsBandVertical(PlanarMesh mesh, PlanarBasis b)
        => b.Direction == PlanarBasisDirection.Z && !b.IsWall && mesh.Cells[b.CellA].IsBand;

    /// <summary>
    /// <b>Everything a band mesh must satisfy before it is filled</b>, or null: the ordering contract; every band basis
    /// names its edge, joins two different cells at least one of which is a band element, and conforms; no cell is both
    /// a band element and a cut cell; and no via touches a band element (PCM-7). Every element shape was checked when it
    /// was made.
    /// </summary>
    /// <summary>
    /// BST-4 R-bst4-1 — why a band element is not wholly on one sheet, or null: the film it names (or none) is judged at
    /// points just inside each of its vertices, against the level's film outlines. An element whose film is out of
    /// range, or on another level, is refused as such.
    /// </summary>
    internal static string? FilmStraddle(PlanarMesh mesh, PlanarCell c)
    {
        if (c.Film >= mesh.Films.Count || (c.Film >= 0 && mesh.Films[c.Film].LayerIndex != c.LayerIndex))
            return $"names film {c.Film}, which is not a film of its level";
        if (c.Shape is not { } shape) return null;
        bool any = false;
        foreach (var f in mesh.Films) if (f.LayerIndex == c.LayerIndex && f.Polygons.Count > 0) { any = true; break; }
        if (!any) return null;
        var ring = shape.Ring;
        double cx = 0, cy = 0;
        foreach (var p in ring) { cx += p.X; cy += p.Y; }
        cx /= ring.Count; cy /= ring.Count;
        int FilmOf(double x, double y)
        {
            for (int f = 0; f < mesh.Films.Count; f++)
            {
                if (mesh.Films[f].LayerIndex != c.LayerIndex) continue;
                foreach (var poly in mesh.Films[f].Polygons) if (poly.Contains(x, y)) return f;
            }
            return -1;
        }
        if (FilmOf(cx, cy) != c.Film) return $"names film {c.Film} but its centre is on {FilmOf(cx, cy)}";
        foreach (var v in ring)
        {
            int at = FilmOf(v.X + 0.01 * (cx - v.X), v.Y + 0.01 * (cy - v.Y));
            if (at != c.Film) return $"straddles a film boundary: it names film {c.Film} but a corner lies on {at}";
        }
        return null;
    }

    public static string? Validate(PlanarMesh mesh, double conformityTolerance = 1e-9)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        if (OrderingViolation(mesh) is { } order) return "ordering: " + order;
        for (int i = 0; i < mesh.Cells.Count; i++)
        {
            var c = mesh.Cells[i];
            if (c.IsBand && c.IsCut) return $"cell {i} is both a band element and a cut cell";
            if (c.IsBand && c.Stack >= 0 && !StackedBandElementsForSpike && TwoLevelBandForSpike == 0)
                return $"band element {i} names a stack";
            if (c.IsBand && FilmStraddle(mesh, c) is { } straddle)
                return $"band element {i} {straddle}";
        }
        for (int i = 0; i < mesh.Bases.Count; i++)
        {
            var b = mesh.Bases[i];
            if (b.Direction == PlanarBasisDirection.Z)
            {
                // PCM-7 — a WALL stands on its footprint triangles; every other via stands on grid cells
                if (b.IsWall)
                {
                    var fa = mesh.Cells[b.CellA]; var fb = mesh.Cells[b.CellB];
                    if (fa.Shape?.Kind != PlanarElementKind.Triangle || fb.Shape?.Kind != PlanarElementKind.Triangle)
                        return $"wall basis {i} does not stand on footprint triangles";
                    if (b.AttachesToGround ? b.CellA != b.CellB || fb.LayerIndex != b.LayerIndex
                                           : fa.LayerIndex != b.LayerIndex || fb.LayerIndex != b.LayerIndex + 1)
                        return $"wall basis {i}'s footprint triangles are not on the levels it joins";
                    continue;
                }
                if (TwoLevelBandForSpike != 0 && mesh.Cells[b.CellA].IsBand && mesh.Cells[b.CellB].IsBand)
                    continue;   // BST-9 spike — a post's vertical on two matched band elements
                if (mesh.Cells[b.CellA].IsBand || mesh.Cells[b.CellB].IsBand)
                    return $"vertical basis {i} lands on a band element; only a wall via (PCM-7) stands on band elements";
                continue;
            }
            if (!b.IsEdge)
            {
                if (mesh.Cells[b.CellA].IsBand || mesh.Cells[b.CellB].IsBand)
                    return $"grid basis {i} names a band element; a band element is joined only by Edge bases";
                continue;
            }
            if (b.EdgeStart is null || b.EdgeEnd is null) return $"band basis {i} does not name its edge";
            if (b.CellA == b.CellB) return $"band basis {i} joins a cell to itself";
            if (!mesh.Cells[b.CellA].IsBand && !mesh.Cells[b.CellB].IsBand)
                return $"band basis {i} joins two grid cells";
            if (mesh.Cells[b.CellA].LayerIndex != b.LayerIndex || mesh.Cells[b.CellB].LayerIndex != b.LayerIndex)
                return $"band basis {i} is not on its cells' level";
            double r;
            try { r = ConformityResidual(mesh, b); }
            catch (ArgumentException ex) { return $"band basis {i}: {ex.Message}"; }
            if (!(r <= conformityTolerance))
                return $"band basis {i} does not conform across its edge (normal-current mismatch {r:G3} of 1/L)";
        }
        return null;
    }
}

/// <summary>
/// <b>PCM-4 — a consumer was handed a band mesh it cannot yet read.</b> A refusal, not an engine error: the mesh is sound.
/// </summary>
public sealed class PlanarBandRefusedException : NotSupportedException
{
    public PlanarBandRefusedException(string consumer) : base(PlanarBandMesh.Refusal(consumer)) => Consumer = consumer;

    /// <summary>PCM-6 — a refusal whose whole sentence, reason and remedy included, is its own.</summary>
    public PlanarBandRefusedException(string consumer, string message) : base(message) => Consumer = consumer;

    /// <summary>What refused.</summary>
    public string Consumer { get; }

    /// <summary>PCM-5 — the mesh that was refused, when the refusal comes after meshing: its count is the run's own, so
    /// a caller can still say what the run built (null where the refusal is not about one mesh).</summary>
    public PlanarMeshReport? Report { get; init; }
}
