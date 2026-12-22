// The 3D view's vector picture: its ports, as the view draws them (Scene3DBuilder.PortDrawing) — a lumped port's checkerboard and
// arrow, a ring's radial cells, a gap's patch, each with its outline or arrow over it. Hidden as the field plots are hidden (corners
// and centroid against what hides the lines, split where they disagree): a port lies in the face of the object it sits on, and the
// occlusion's depth tolerance lets a face's own plane through. Each port's visible triangles are one shape per ink.

using Clipper2Lib;
using CircuitRF.Engine.Em3d;
using CircuitRF.Render.Scene3D;

namespace CircuitRF.Render;

/// <summary>Which of a port's colours a shape takes: the pin colour, its checker partner, the arrow's.</summary>
public enum Em3dPortInk { Pin, Partner, Arrow }

/// <summary>A port's visible area in one ink, as rings in picture coordinates.</summary>
public sealed record Em3dScenePortFill(string Port, Em3dPortInk Ink, IReadOnlyList<IReadOnlyList<Uv>> Rings);

/// <summary>A visible piece of a port's outline or arrow, in picture coordinates.</summary>
public readonly record struct Em3dScenePortLine(Uv A, Uv B);

public static class Em3dPortFills
{
    private const long Resolution = 1L << 30;

    /// <summary>
    /// <paramref name="ports"/> (less those <paramref name="omit"/> names: what the view hides) hidden by <paramref name="occlusion"/>,
    /// kept to <paramref name="window"/> when there is one. Over the occlusion's budget, none, and <paramref name="note"/> says so.
    /// </summary>
    public static (IReadOnlyList<Em3dScenePortFill> Fills, IReadOnlyList<Em3dScenePortLine> Lines) Build(
        IReadOnlyList<Em3dPort> ports, Em3dOcclusion occlusion, (Uv Min, Uv Max)? window, IReadOnlySet<string>? omit, out string? note,
        CancellationToken ct = default)
    {
        note = null;
        var shown = ports.Where(p => omit?.Contains(p.Name) != true).ToList();
        if (shown.Count == 0) return ([], []);
        if (occlusion.OverBudget)
        {
            note = "The ports were left out: the model is over the triangle budget hidden surfaces are worked out for.";
            return ([], []);
        }
        var p = occlusion.Projection;
        double unit = occlusion.Span / Resolution;
        long Q(double x) => (long)Math.Round(x / unit);
        Rect64? clip = window is { } w
            ? new Rect64(Q(w.Min.U - 0.02 * (w.Max.U - w.Min.U)), Q(w.Min.V - 0.02 * (w.Max.V - w.Min.V)),
                         Q(w.Max.U + 0.02 * (w.Max.U - w.Min.U)), Q(w.Max.V + 0.02 * (w.Max.V - w.Min.V)))
            : null;
        double near = Em3dProjection.NearFraction * p.Focal;
        bool Ahead(Point3 q) => p.Ahead(q) >= near;

        var fills = new List<Em3dScenePortFill>();
        var lines = new List<Em3dScenePortLine>();
        foreach (var port in shown)
        {
            ct.ThrowIfCancellationRequested();
            var (mesh, ink, segments) = Scene3DBuilder.PortDrawing(port, ports);
            var pieces = new Paths64[3];
            for (int k = 0; k < 3; k++) pieces[k] = [];
            foreach (var t in mesh.Triangles)
            {
                var (a, b, c) = (mesh.Vertices[t.A], mesh.Vertices[t.B], mesh.Vertices[t.C]);
                if (!Ahead(a) || !Ahead(b) || !Ahead(c)) continue;
                Keep(a, b, c, 0, Math.Min((int)ink[t.A], 2));
            }
            for (int k = 0; k < 3; k++)
            {
                if (pieces[k].Count == 0) continue;
                var shape = Clipper.Union(pieces[k], FillRule.NonZero);
                if (clip is { } r) shape = Clipper.RectClip(r, shape);
                if (shape.Count == 0) continue;
                fills.Add(new Em3dScenePortFill(port.Name, (Em3dPortInk)k,
                    [.. shape.Select(path => (IReadOnlyList<Uv>)[.. path.Select(pt => new Uv(pt.X * unit, pt.Y * unit))])]));
            }
            for (int i = 0; i + 1 < segments.Count; i += 2)
                if (p.ClipNear(segments[i], segments[i + 1]) is { } seg)
                    occlusion.Split(seg.A, seg.B, (x, y, hidden) => { if (!hidden) lines.Add(new(p.Project(x), p.Project(y))); });

            // corners and centroid: all visible kept, all hidden dropped, mixed split in four, then the centroid decides
            void Keep(Point3 a, Point3 b, Point3 c, int level, int k)
            {
                var m = new Point3((a.X + b.X + c.X) / 3, (a.Y + b.Y + c.Y) / 3, (a.Z + b.Z + c.Z) / 3);
                bool ha = occlusion.Hidden(a), hb = occlusion.Hidden(b), hc = occlusion.Hidden(c), hm = occlusion.Hidden(m);
                if (ha && hb && hc && hm) return;
                if (!(ha || hb || hc || hm) || level >= Em3dFieldBands.HideLevels)
                {
                    if (!hm) Add(a, b, c, k);
                    return;
                }
                Point3 Mid(Point3 x, Point3 y) => new((x.X + y.X) / 2, (x.Y + y.Y) / 2, (x.Z + y.Z) / 2);
                var (ab, bc, ca) = (Mid(a, b), Mid(b, c), Mid(c, a));
                Keep(a, ab, ca, level + 1, k); Keep(ab, b, bc, level + 1, k); Keep(ca, bc, c, level + 1, k); Keep(ab, bc, ca, level + 1, k);
            }

            void Add(Point3 a, Point3 b, Point3 c, int k)
            {
                var path = new Path64(3);
                foreach (var q in new[] { a, b, c }) { var u = p.Project(q); path.Add(new Point64(Q(u.U), Q(u.V))); }
                double area = Clipper.Area(path);
                if (area == 0) return;
                if (area < 0) path.Reverse();
                pieces[k].Add(path);
            }
        }
        return (fills, lines);
    }
}
