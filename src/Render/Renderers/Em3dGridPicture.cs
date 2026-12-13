// Copy Window of a 3D view drawn as lines: the drawing plane's grid, as the view draws it (the fs_grid shader, PlaneGrid).
//
// The same lines: every multiple of the minor spacing PlaneGrid.Spacing chose at the view's focus, major lines every major-every,
// the lines through the world origin in the axis indicator's colours. The same weights: a line's alpha is the largest of
// grid_weight over the levels it lies on (minor, major, major², …) at its cell's size on the page THERE, measured as the shader
// measures it — metres per pixel the larger of the plane's two coordinates' change across a pixel (fwidth), so a cell seen
// edge-on counts as small — and so at the focus of a view looking straight down a minor line is 0.45 of the grid's alpha and a
// major one all of it, and the finer levels fade out with distance and obliquity as the view's do. The last two degrees before the horizon fade it out, as the view does. Hidden by what hides the lines, with the
// view's tolerance: a face lying in the plane does not hide it.
//
// Perspective lines are drawn in pieces cut along the PICTURE, each at its own alpha: their weight changes along them. (Cut along
// the line in the world, a coarse level's pieces are tens of metres long and each one's middle is at the horizon.)

using CircuitRF.Engine.Em3d;
using SkiaSharp;

namespace CircuitRF.Render;

/// <summary>
/// The drawing plane's grid for a vector picture, world metres: the plane's unit axes <see cref="U"/> and <see cref="V"/> (world
/// axes) and its <see cref="Normal"/>, at <see cref="Offset"/> along it; lines every <see cref="Minor"/> metres of world coordinate,
/// major every <see cref="MajorEvery"/>; <see cref="MinorPixels"/> the minor cell's size on screen at the focus, in the view's pixels,
/// which the weights are taken in. Colours as the view's: <see cref="Line"/> at <see cref="Alpha"/>; the line along U through the
/// origin <see cref="AxisU"/>, the one along V <see cref="AxisV"/>, at <see cref="AxisAlpha"/>.
/// </summary>
public sealed record Em3dPictureGrid(Point3 U, Point3 V, Point3 Normal, double Offset, double Minor, int MajorEvery, double MinorPixels,
                                     SKColor Line, float Alpha, SKColor AxisU, SKColor AxisV, float AxisAlpha)
{
    /// <summary>The picture's length (its coordinates) per view pixel: the window's height over the pane's. 0 takes it from
    /// <see cref="MinorPixels"/> at the focus.</summary>
    public double PixelUv { get; init; }
}

/// <summary>A piece of a grid line in the picture, and the colour it is stroked in (alpha included).</summary>
public readonly record struct Em3dGridSegment(Uv A, Uv B, SKColor Colour);

public static class Em3dGridLines
{
    /// <summary>The stroke, points: the view's one pixel on a page 720 pt along a pane about 1,200 px along, the picture's usual scale
    /// (thinner, the lines vanished over a dark object's fill).</summary>
    public const float Stroke = 0.6f;

    /// <summary>More lines than this in the picture and the grid is left out with a note.</summary>
    public const int MaxSegments = 200_000;

    private const int Levels = 6;
    /// <summary>A perspective line's pieces: about one per this many view pixels of its length in the picture, at most
    /// <see cref="MaxPieces"/>.</summary>
    private const double PiecePixels = 24;
    private const int MaxPieces = 64;

    /// <summary>
    /// <paramref name="grid"/>'s lines in <paramref name="window"/> (picture coordinates; a grid has no extent of its own), hidden by
    /// <paramref name="occlusion"/>. Over the triangle budget, or over <see cref="MaxSegments"/>, no grid, and <paramref name="note"/>
    /// says why.
    /// </summary>
    public static IReadOnlyList<Em3dGridSegment> Build(Em3dPictureGrid grid, Em3dOcclusion occlusion, (Uv Min, Uv Max) window, out string? note,
                                                       CancellationToken ct = default)
    {
        note = null;
        if (!(grid.Minor > 0) || !(grid.MinorPixels > 0)) return [];
        if (occlusion.OverBudget)
        {
            note = string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"The grid was left out: the model has {occlusion.Triangles:N0} triangles, over the {occlusion.Budget:N0} this works hidden lines out for.");
            return [];
        }
        var p = occlusion.Projection;
        var (n, u, v) = (grid.Normal, grid.U, grid.V);
        int m = Math.Max(grid.MajorEvery, 2);
        double halfW = 0.5 * (window.Max.U - window.Min.U), halfH = 0.5 * (window.Max.V - window.Min.V);
        var centre = new Uv(window.Min.U + halfW, window.Min.V + halfH);
        Point3 At(double a, double b) => new(a * u.X + b * v.X + grid.Offset * n.X, a * u.Y + b * v.Y + grid.Offset * n.Y, a * u.Z + b * v.Z + grid.Offset * n.Z);

        // ── where the plane is in the window, and how far each level's lines reach ─────────────────────────────────────
        double a0, a1, b0, b1;
        double focusAhead = 0, k = 1;
        var reach = new double[Levels];
        Point3 foot = default;
        if (p.Eye is not { } eye)
        {
            // Orthographic: every ray is Toward; the window's corners on the plane bound what shows, and a cell is one size everywhere.
            double tn = Dot(p.Toward, n);
            if (Math.Abs(tn) < 1e-4) return [];
            (a0, a1, b0, b1) = (double.PositiveInfinity, double.NegativeInfinity, double.PositiveInfinity, double.NegativeInfinity);
            foreach (var (cu, cv) in new[] { (-1, -1), (1, -1), (1, 1), (-1, 1) })
            {
                double pu = centre.U + cu * halfW, pv = centre.V + cv * halfH;
                var o = new Point3(pu * p.Right.X + pv * p.Up.X, pu * p.Right.Y + pv * p.Up.Y, pu * p.Right.Z + pv * p.Up.Z);
                double t = (grid.Offset - Dot(o, n)) / tn;
                var hit = new Point3(o.X + t * p.Toward.X, o.Y + t * p.Toward.Y, o.Z + t * p.Toward.Z);
                double ha = Dot(hit, u), hb = Dot(hit, v);
                (a0, a1, b0, b1) = (Math.Min(a0, ha), Math.Max(a1, ha), Math.Min(b0, hb), Math.Max(b1, hb));
            }
            Array.Fill(reach, double.PositiveInfinity);
        }
        else
        {
            // Perspective: a level's lines reach as far as its cells span 6 px (grid_weight is 0 below that); the window's rays within
            // that distance of the eye lie in a box about the eye's foot on the plane, one box per level (the farthest level's box
            // scanned at the minor step is millions of lines).
            double tanW = halfW / p.Focal, tanH = halfH / p.Focal;
            k = Math.Sqrt(1 + tanW * tanW + tanH * tanH);
            var focus = FocusOf(p, centre, grid);
            focusAhead = Math.Max(p.Ahead(focus), 1e-30);
            for (int l = 0; l < Levels; l++) reach[l] = focusAhead * grid.MinorPixels * Math.Pow(m, l) / 6;
            double height = Dot(eye, n) - grid.Offset;
            foot = new Point3(eye.X - height * n.X, eye.Y - height * n.Y, eye.Z - height * n.Z);
            (a0, a1, b0, b1) = (0, 0, 0, 0);
        }

        // the picture's length per view pixel, and (orthographic: one value everywhere) metres per pixel on the plane
        double pixelUv = grid.PixelUv > 0 ? grid.PixelUv
            : grid.Minor / grid.MinorPixels * (p.Eye is null ? 1 : p.Focal / Math.Max(focusAhead, 1e-30));
        double orthoMpp = p.Eye is null ? MetresPerPixel(p, centre, grid, pixelUv) : 0;

        // ── the lines, level by level, each in pieces at its own alpha ─────────────────────────────────────────────────
        var segments = new List<Em3dGridSegment>();
        var hides = occlusion;
        double eps = 1e-9 * Math.Max(occlusion.Span, 1e-30);
        (double U0, double V0, double U1, double V1) clip = (window.Min.U - 0.01 * halfW, window.Min.V - 0.01 * halfH,
                                                             window.Max.U + 0.01 * halfW, window.Max.V + 0.01 * halfH);
        for (int dir = 0; dir < 2; dir++)
        {
            // dir 0: lines a = const, running along V; dir 1: b = const, along U
            for (int level = 0; level < Levels; level++)
            {
                if (p.Eye is not null)
                {
                    double r = reach[level] * k, fu = Dot(foot, u), fv = Dot(foot, v);
                    (a0, a1, b0, b1) = (fu - r, fu + r, fv - r, fv + r);
                }
                double lo = dir == 0 ? a0 : b0, hi = dir == 0 ? a1 : b1, along0 = dir == 0 ? b0 : a0, along1 = dir == 0 ? b1 : a1;
                double step = grid.Minor * Math.Pow(m, level);
                double bound = reach[level];
                if (level > 0 && p.Eye is null) break;   // orthographic: the minor lines are every line
                long i0 = (long)Math.Ceiling(lo / step - eps), i1 = (long)Math.Floor(hi / step + eps);
                if (i1 - i0 > MaxSegments) { note = "The grid was left out: it has too many lines to draw at this zoom."; return []; }
                for (long i = i0; i <= i1; i++)
                {
                    // A line on the next level is drawn there (perspective) — reaching farther, at the weight of all its levels.
                    if (p.Eye is not null && level + 1 < Levels && i % m == 0) continue;
                    ct.ThrowIfCancellationRequested();
                    double c = i * step;
                    int lineLevel = p.Eye is null ? LevelOf(Math.Round(c / grid.Minor), m) : level;
                    bool axis = i == 0;
                    Point3 A = dir == 0 ? At(c, along0) : At(along0, c), B = dir == 0 ? At(c, along1) : At(along1, c);
                    if (p.Eye is not null && !Within(p, ref A, ref B, bound)) continue;
                    if (p.ClipNear(A, B) is not { } near) continue;
                    var (pa, pb) = (p.Project(near.A), p.Project(near.B));
                    if (!ClipToWindow(ref pa, ref pb, clip)) continue;
                    double screen = Math.Sqrt((pb.U - pa.U) * (pb.U - pa.U) + (pb.V - pa.V) * (pb.V - pa.V)) / pixelUv;
                    int pieces = p.Eye is null ? 1 : Math.Clamp((int)Math.Ceiling(screen / PiecePixels), 1, MaxPieces);
                    for (int s = 0; s < pieces; s++)
                    {
                        var qa = Lerp(pa, pb, (double)s / pieces); var qb = Lerp(pa, pb, (double)(s + 1) / pieces);
                        var qm = Lerp(qa, qb, 0.5);
                        var mid = Unproject(p, qm, near.A, near.B);
                        double mpp = p.Eye is null ? orthoMpp : MetresPerPixel(p, qm, grid, pixelUv);
                        if (!(mpp > 0) || double.IsInfinity(mpp)) continue;
                        double weight = 0;
                        for (int j = 0; j <= lineLevel; j++) weight = Math.Max(weight, Weight(grid.Minor * Math.Pow(m, j) / mpp, m));
                        double fade = Fade(p, mid, n);
                        SKColor colour; double alpha;
                        if (axis && grid.AxisAlpha * fade >= grid.Alpha * weight * fade)
                        {
                            // the line a = 0 runs along V, so it is V's colour; b = 0 runs along U
                            colour = dir == 0 ? grid.AxisV : grid.AxisU;
                            alpha = grid.AxisAlpha * fade;
                        }
                        else { colour = grid.Line; alpha = grid.Alpha * weight * fade; }
                        if (alpha <= 0.002) continue;
                        var ink = colour.WithAlpha((byte)Math.Round(255 * Math.Min(1, alpha)));
                        // what hides the plane hides the line, as the view's depth test does
                        var (wa, wb) = (Unproject(p, qa, near.A, near.B), Unproject(p, qb, near.A, near.B));
                        hides.Split(wa, wb, (q, r, hidden) =>
                        {
                            if (!hidden) segments.Add(new Em3dGridSegment(p.Project(q), p.Project(r), ink));
                        });
                        if (segments.Count > MaxSegments) { note = "The grid was left out: it has too many lines to draw at this zoom."; return []; }
                    }
                }
            }
        }
        return segments;
    }

    /// <summary>The highest level (0 minor, 1 major, …) the line at minor index <paramref name="i"/> lies on.</summary>
    private static int LevelOf(double i, int m)
    {
        if (i == 0) return Levels - 1;
        int l = 0;
        long k = (long)Math.Abs(i);
        while (l < Levels - 1 && k % m == 0) { k /= m; l++; }
        return l;
    }

    /// <summary>fs_grid's grid_weight: how much a level whose cells span <paramref name="c"/> pixels shows.</summary>
    internal static double Weight(double c, int m)
        => 0.45 * Math.Clamp((c - 6) / 8, 0, 1) + 0.55 * Math.Clamp((c - 6.0 * m) / (8.0 * m), 0, 1);

    /// <summary>fs_grid's horizon fade: smoothstep(0, 0.035, cosine) of the ray to <paramref name="q"/> and the plane's normal.</summary>
    private static double Fade(Em3dProjection p, Point3 q, Point3 n)
    {
        double cosine = Math.Abs(Dot(p.TowardFrom(q), n));
        double t = Math.Clamp(cosine / 0.035, 0, 1);
        return t * t * (3 - 2 * t);
    }

    /// <summary>The view's focus on the plane: where the ray through the window's centre meets it.</summary>
    private static Point3 FocusOf(Em3dProjection p, Uv centre, Em3dPictureGrid grid)
    {
        var e = p.Eye!.Value;
        var d = Ray(p, centre);
        double dn = Dot(d, grid.Normal);
        double t = Math.Abs(dn) > 1e-12 ? (grid.Offset - Dot(e, grid.Normal)) / dn : 1;
        if (!(t > 0)) t = 1;
        return new Point3(e.X + t * d.X, e.Y + t * d.Y, e.Z + t * d.Z);
    }

    /// <summary>The perspective ray through picture point <paramref name="q"/>: its point on the focal plane less the eye.</summary>
    private static Point3 Ray(Em3dProjection p, Uv q)
    {
        var e = p.Eye!.Value;
        double du = q.U - Dot(e, p.Right), dv = q.V - Dot(e, p.Up);
        return new Point3(-p.Focal * p.Toward.X + du * p.Right.X + dv * p.Up.X,
                          -p.Focal * p.Toward.Y + du * p.Right.Y + dv * p.Up.Y,
                          -p.Focal * p.Toward.Z + du * p.Right.Z + dv * p.Up.Z);
    }

    /// <summary>The point of <paramref name="a"/>–<paramref name="b"/> that projects to <paramref name="q"/> (a clipped end).</summary>
    private static Point3 Unproject(Em3dProjection p, Uv q, Point3 a, Point3 b)
    {
        var pa = p.Project(a); var pb = p.Project(b);
        double du = pb.U - pa.U, dv = pb.V - pa.V, len = du * du + dv * dv;
        if (len <= 0) return a;
        // the picture's position along the segment, then the world's: exact in orthographic, and in perspective the depth's
        // reciprocal is what is linear along the picture
        double f = Math.Clamp(((q.U - pa.U) * du + (q.V - pa.V) * dv) / len, 0, 1);
        if (p.Eye is null) return Lerp(a, b, f);
        double ia = 1 / Math.Max(p.Ahead(a), 1e-30), ib = 1 / Math.Max(p.Ahead(b), 1e-30);
        double t = f * ib / ((1 - f) * ia + f * ib);
        return Lerp(a, b, t);
    }

    /// <summary><paramref name="a"/>–<paramref name="b"/> cut to what lies within <paramref name="bound"/> ahead of the eye.</summary>
    private static bool Within(Em3dProjection p, ref Point3 a, ref Point3 b, double bound)
    {
        double da = p.Ahead(a), db = p.Ahead(b);
        if (da > bound && db > bound) return false;
        if (da > bound) a = Lerp(a, b, (da - bound) / (da - db));
        else if (db > bound) b = Lerp(a, b, (da - bound) / (da - db));
        return true;
    }

    /// <summary>Liang–Barsky: <paramref name="a"/>–<paramref name="b"/> cut to the rectangle, false when nothing is left.</summary>
    private static bool ClipToWindow(ref Uv a, ref Uv b, (double U0, double V0, double U1, double V1) r)
    {
        double t0 = 0, t1 = 1, du = b.U - a.U, dv = b.V - a.V;
        bool Edge(double pp, double q)
        {
            if (pp == 0) return q >= 0;
            double t = q / pp;
            if (pp < 0) { if (t > t1) return false; if (t > t0) t0 = t; }
            else { if (t < t0) return false; if (t < t1) t1 = t; }
            return true;
        }
        if (!Edge(-du, a.U - r.U0) || !Edge(du, r.U1 - a.U) || !Edge(-dv, a.V - r.V0) || !Edge(dv, r.V1 - a.V)) return false;
        var (na, nb) = (new Uv(a.U + t0 * du, a.V + t0 * dv), new Uv(a.U + t1 * du, a.V + t1 * dv));
        (a, b) = (na, nb);
        return t1 > t0;
    }

    /// <summary>fs_grid's metres per pixel at picture point <paramref name="q"/>: the plane's two coordinates' change across a
    /// pixel (fwidth: across plus up), the larger of the two. NaN where the ray misses the plane.</summary>
    private static double MetresPerPixel(Em3dProjection p, Uv q, Em3dPictureGrid grid, double pixelUv)
    {
        if (OnPlane(p, q, grid) is not { } w || OnPlane(p, new Uv(q.U + pixelUv, q.V), grid) is not { } x
            || OnPlane(p, new Uv(q.U, q.V + pixelUv), grid) is not { } y) return double.NaN;
        var (dx, dy) = (new Point3(x.X - w.X, x.Y - w.Y, x.Z - w.Z), new Point3(y.X - w.X, y.Y - w.Y, y.Z - w.Z));
        double fu = Math.Abs(Dot(dx, grid.U)) + Math.Abs(Dot(dy, grid.U)), fv = Math.Abs(Dot(dx, grid.V)) + Math.Abs(Dot(dy, grid.V));
        return Math.Max(fu, fv);
    }

    /// <summary>Where the ray through picture point <paramref name="q"/> meets the grid's plane, or null.</summary>
    private static Point3? OnPlane(Em3dProjection p, Uv q, Em3dPictureGrid grid)
    {
        var n = grid.Normal;
        Point3 o, d;
        if (p.Eye is { } e) { o = e; d = Ray(p, q); }
        else { o = new Point3(q.U * p.Right.X + q.V * p.Up.X, q.U * p.Right.Y + q.V * p.Up.Y, q.U * p.Right.Z + q.V * p.Up.Z); d = p.Toward; }
        double dn = Dot(d, n);
        if (Math.Abs(dn) < 1e-12) return null;
        double t = (grid.Offset - Dot(o, n)) / dn;
        if (p.Eye is not null && !(t > 0)) return null;
        return new Point3(o.X + t * d.X, o.Y + t * d.Y, o.Z + t * d.Z);
    }

    private static Uv Lerp(Uv a, Uv b, double t) => new(a.U + t * (b.U - a.U), a.V + t * (b.V - a.V));
    private static Point3 Lerp(Point3 a, Point3 b, double t) => new(a.X + t * (b.X - a.X), a.Y + t * (b.Y - a.Y), a.Z + t * (b.Z - a.Z));
    private static double Dot(Point3 a, Point3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
}
