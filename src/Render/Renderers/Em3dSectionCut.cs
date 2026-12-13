// brief-em3d-144 S-em3d144-7 / R-em3d144-8 — the 3D view's section plane in its vector picture. The view keeps the half-space
// n·p + d ≤ 0 and discards the rest per fragment (ClipPlane3D): no cap is built — a cut solid shows its own BACK faces, flat in its
// colour, which reads as capped, and what lies inside the solid behind the plane (a via in a substrate, a slice plot) shows through.
// The picture does the same with geometry: each part's triangles are clipped to the kept side and left open. The outline then finds
// the cut's outline as the open edges the clip leaves, and the back faces still hide what lies behind them. A true cap was tried and
// set aside: it hid the inside the view shows, and a ClipPlane plot's slice on the section plane (drawn a nudge of 1e-4 of the scene
// behind it, far beyond the hidden-edge tolerance) vanished under it.
//
// A vertex on the plane is kept (the shader discards only n·p + d > 0). The point where a triangle edge crosses the plane is
// computed from the edge's two ends in a fixed order, so the two triangles sharing the edge cut it at the same point.

using CircuitRF.Engine.Em3d;

namespace CircuitRF.Render;

/// <summary>A section plane in world metres: the kept side is n·p + d ≤ 0.</summary>
public readonly record struct Em3dSectionPlane(Point3 Normal, double D)
{
    public double Side(Point3 p) => Normal.X * p.X + Normal.Y * p.Y + Normal.Z * p.Z + D;
}

public static class Em3dSectionCut
{
    /// <summary><paramref name="mesh"/> clipped to the kept side of <paramref name="plane"/>, open where it is cut; null when nothing is
    /// kept.</summary>
    public static Em3dTriangleMesh? Clip(Em3dTriangleMesh mesh, Em3dSectionPlane plane)
    {
        var v = mesh.Vertices;
        var side = new double[v.Count];
        bool any = false, all = true;
        for (int i = 0; i < v.Count; i++)
        {
            side[i] = plane.Side(v[i]);
            if (side[i] > 0) any = true; else all = false;
        }
        if (!any) return mesh;
        if (all) return null;

        var outV = new List<Point3>(v);
        var outT = new List<Em3dTriangle>(mesh.Triangles.Count);
        var crossing = new Dictionary<(int, int), int>();

        // Where edge a-b crosses the plane: from the lower index to the higher, so both triangles on the edge agree.
        int Cross(int a, int b)
        {
            var key = a < b ? (a, b) : (b, a);
            if (crossing.TryGetValue(key, out int at)) return at;
            var (p, q) = (v[key.Item1], v[key.Item2]);
            double sp = side[key.Item1], sq = side[key.Item2], f = sp / (sp - sq);
            outV.Add(new Point3(p.X + f * (q.X - p.X), p.Y + f * (q.Y - p.Y), p.Z + f * (q.Z - p.Z)));
            return crossing[key] = outV.Count - 1;
        }

        Span<int> poly = stackalloc int[4];
        foreach (var t in mesh.Triangles)
        {
            int a = t.A, b = t.B, c = t.C;
            bool ka = side[a] <= 0, kb = side[b] <= 0, kc = side[c] <= 0;
            if (ka && kb && kc) { outT.Add(t); continue; }
            if (!ka && !kb && !kc) continue;
            int n = 0;
            ReadOnlySpan<int> ring = [a, b, c];
            for (int i = 0; i < 3; i++)
            {
                int p = ring[i], q = ring[(i + 1) % 3];
                bool kp = side[p] <= 0, kq = side[q] <= 0;
                if (kp) poly[n++] = p;
                if (kp != kq) poly[n++] = Cross(p, q);
            }
            for (int i = 1; i + 1 < n; i++) outT.Add(t with { A = poly[0], B = poly[i], C = poly[i + 1] });
        }
        return outT.Count == 0 ? null : new Em3dTriangleMesh(outV, outT);
    }

    /// <summary>
    /// The kept part of a convex polygon (each corner a position and a value, the value linear along each edge), or empty: a field
    /// triangle cut by the plane.
    /// </summary>
    public static List<(Point3 X, double T)> Clip(IReadOnlyList<(Point3 X, double T)> polygon, Em3dSectionPlane plane)
    {
        var o = new List<(Point3 X, double T)>(polygon.Count + 1);
        for (int i = 0; i < polygon.Count; i++)
        {
            var a = polygon[i]; var b = polygon[(i + 1) % polygon.Count];
            double sa = plane.Side(a.X), sb = plane.Side(b.X);
            if (sa <= 0) o.Add(a);
            if (sa <= 0 != sb <= 0)
            {
                double f = sa / (sa - sb);
                o.Add((new Point3(a.X.X + f * (b.X.X - a.X.X), a.X.Y + f * (b.X.Y - a.X.Y), a.X.Z + f * (b.X.Z - a.X.Z)), a.T + f * (b.T - a.T)));
            }
        }
        return o;
    }
}
