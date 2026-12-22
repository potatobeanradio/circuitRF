using CircuitRF.Engine.Em3d;

namespace CircuitRF.Render.Scene3D;

/// <summary>
/// The vias ending flush with a metal that holds them: where a via's cap lies in a metal's own face, inside its outline, the two are
/// one surface and the metal is what shows. Its rim is then no edge of anything — drawn, it is a line across a solid face, and on the
/// GPU a line lying in a face seen obliquely breaks into dashes.
/// </summary>
public static class Em3dFlushVias
{
    /// <summary>A via's cap at height <paramref name="Z"/>, metres, covered by the metal <paramref name="Metal"/>.</summary>
    public readonly record struct Cap(string Metal, double Z);

    /// <summary>The most point-against-outline-edge tests one problem is given; over it no rim is dropped.</summary>
    private const long Budget = 200_000_000;

    /// <summary>Each via's covered caps, by the via's name; a via with none is absent.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<Cap>> Of(Em3dProblem problem, Func<string, bool> isVia)
    {
        var found = new Dictionary<string, IReadOnlyList<Cap>>();
        var vias = new List<(string Name, IReadOnlyList<Point2> Rim, double Z0, double Z1)>();
        var metals = new List<(string Name, Em3dPrimitive Body, double X0, double Y0, double X1, double Y1, double Z0, double Z1)>();
        foreach (var s in problem.Solids)
        {
            if (s.Role != Em3dRole.Conductor || s.Primitive is not (Em3dBox or Em3dExtrudedPolygon or Em3dCylinder)) continue;
            var b = Em3dProblem.Bounds(s.Primitive);
            if (isVia(s.Name)) { if (Rim(s.Primitive) is { } rim) vias.Add((s.Name, rim, b.Z0, b.Z1)); }
            else if (s.Primitive is not Em3dCylinder) metals.Add((s.Name, s.Primitive, b.X0, b.Y0, b.X1, b.Y1, b.Z0, b.Z1));
        }
        if (vias.Count == 0 || metals.Count == 0) return found;

        const double tol = 1e-10;   // metres: coordinates come off a grid no finer than a nanometre
        var at = new Dictionary<long, List<int>>();
        long Key(double z) => (long)Math.Round(z / 1e-9);
        for (int m = 0; m < metals.Count; m++)
            foreach (long key in new[] { 2 * Key(metals[m].Z0), 2 * Key(metals[m].Z1) + 1 })
                if (at.TryGetValue(key, out var l)) l.Add(m); else at[key] = [m];

        long spent = 0;
        foreach (var v in vias)
        {
            List<Cap>? caps = null;
            foreach (bool top in new[] { false, true })
            {
                double z = top ? v.Z1 : v.Z0;
                if (!at.TryGetValue(2 * Key(z) + (top ? 1 : 0), out var near)) continue;
                foreach (int k in near)
                {
                    var m = metals[k];
                    if (v.Rim.Any(q => q.X < m.X0 - tol || q.X > m.X1 + tol || q.Y < m.Y0 - tol || q.Y > m.Y1 + tol)) continue;
                    if (m.Body is Em3dExtrudedPolygon p)
                    {
                        if ((spent += (long)v.Rim.Count * (p.Outline.Count + p.Holes.Sum(h => h.Count))) > Budget) return new Dictionary<string, IReadOnlyList<Cap>>();
                        if (!v.Rim.All(q => Inside(q, p, tol))) continue;
                    }
                    (caps ??= []).Add(new Cap(m.Name, z));
                }
            }
            if (caps is not null) found[v.Name] = caps;
        }
        return found;
    }

    /// <summary>The caps' outline: its corners and the middles of its sides.</summary>
    private static IReadOnlyList<Point2>? Rim(Em3dPrimitive body)
    {
        IReadOnlyList<Point2> ring;
        switch (body)
        {
            case Em3dBox b: ring = [new(b.Min.X, b.Min.Y), new(b.Max.X, b.Min.Y), new(b.Max.X, b.Max.Y), new(b.Min.X, b.Max.Y)]; break;
            case Em3dExtrudedPolygon p: ring = p.Outline; break;
            case Em3dCylinder c when Math.Abs(c.AxisStart.X - c.AxisEnd.X) + Math.Abs(c.AxisStart.Y - c.AxisEnd.Y) < 1e-12:
                ring = [.. Enumerable.Range(0, 12).Select(k => new Point2(c.AxisStart.X + c.Radius * Math.Cos(k * Math.PI / 6), c.AxisStart.Y + c.Radius * Math.Sin(k * Math.PI / 6)))];
                break;
            default: return null;
        }
        return [.. ring.SelectMany((q, k) => { var r = ring[(k + 1) % ring.Count]; return new[] { q, new Point2((q.X + r.X) / 2, (q.Y + r.Y) / 2) }; })];
    }

    private static bool Inside(Point2 q, Em3dExtrudedPolygon p, double tol)
    {
        if (!In(p.Outline, q, tol, out bool on)) return on;
        foreach (var h in p.Holes) if (In(h, q, tol, out on) && !on) return false;
        return true;
    }

    private static bool In(IReadOnlyList<Point2> ring, Point2 q, double tol, out bool on)
    {
        bool inside = false; on = false;
        for (int i = 0, j = ring.Count - 1; i < ring.Count; j = i++)
        {
            var a = ring[i]; var b = ring[j];
            double dx = b.X - a.X, dy = b.Y - a.Y, l2 = dx * dx + dy * dy;
            double t = l2 > 0 ? Math.Clamp(((q.X - a.X) * dx + (q.Y - a.Y) * dy) / l2, 0, 1) : 0;
            double ex = q.X - a.X - t * dx, ey = q.Y - a.Y - t * dy;
            if (ex * ex + ey * ey <= tol * tol) { on = true; return inside; }
            if (a.Y > q.Y != b.Y > q.Y && q.X < (b.X - a.X) * (q.Y - a.Y) / (b.Y - a.Y) + a.X) inside = !inside;
        }
        return inside;
    }
}
