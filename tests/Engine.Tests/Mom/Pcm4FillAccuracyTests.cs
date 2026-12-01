// PCM-4 G2 — the production band pair routine (PlanarBandFill.SingularMoments, the moments every band entry is
// assembled from) against PCM-1's independent reference, one case per PCM-1 row that passed, at the tolerance PCM-1
// recorded for the row's class (RESOLVED.md §PCM-1). The geometry is PCM-1's own, rebuilt here; the reference values
// are fixed data (Support/Pcm1ReferenceValues.cs).

using CircuitRF.Engine.Mom;
using CircuitRF.Engine.Tests.Mom.Support;
using Xunit.Abstractions;

namespace CircuitRF.Engine.Tests.Mom;

public sealed class Pcm4FillAccuracyTests(ITestOutputHelper output)
{
    private const double H = 50e-6;

    /// <summary>
    /// The tolerance per class: the rectangle's own error under today's rule where PCM-1's chosen rule meets it (self
    /// 2.0e-6, touching across an edge 1.1e-5), and where that bar is machine noise four orders below anything the fill
    /// resolves — corner-touching and near pairs, which PCM-1 read at ≤ 1.2e-9 and ≤ 5.1e-10 — PCM-1's measured value
    /// with headroom. Mid and far pairs keep the shipped one-panel rules (bars 6.3e-9 and 8.7e-8; PCM-1's triangle at
    /// five sizes read 1.5e-7).
    /// </summary>
    private static double Tolerance(string cls) => cls switch
    {
        "self" => 2.0e-6,
        "edge" => 1.1e-5,
        "vertex" => 2e-9,
        "near" => 1e-9,
        "mid" => 1e-8,
        _ => 2e-7,
    };

    public static IEnumerable<object[]> RowNames() => Rows().Select(r => new object[] { r.Name });

    [Theory]
    [MemberData(nameof(RowNames))]
    public void G2_TheProductionPairRoutine_MeetsPcm1sReference(string name)
    {
        var row = Rows().Single(r => r.Name == name);
        var want = Pcm1ReferenceValues.Rows[name];
        var a = row.A; var c = row.C;
        var sa = Support(a.Ring); var sc = Support(c.Ring);
        var q = new double[18];
        bool self = ReferenceEquals(a.Ring, c.Ring);
        PlanarBandFill.SingularMoments(sa, sc, self, PlanarFillSettings.Default, wantRad: false, q);

        var fa = a.Local(sa); var fc = c.Local(sc);
        double sInv = q[0], sLog = q[9];
        double vInv = 0, vLog = 0;
        for (int d = 0; d < 2; d++)
            for (int i = 0; i < 3; i++)
                for (int j = 0; j < 3; j++)
                {
                    vInv += fa[3 * d + i] * fc[3 * d + j] * q[3 * i + j];
                    vLog += fa[3 * d + i] * fc[3 * d + j] * q[9 + 3 * i + j];
                }

        double g = Math.Sqrt(sa.Area * sc.Area);
        double vScale = Math.Abs(want.SInv) / g;
        double[] err =
        [
            Math.Abs(sInv - want.SInv) / Math.Abs(want.SInv),
            Math.Abs(vInv - want.VInv) / Math.Max(Math.Abs(want.VInv), 0.1 * vScale),
            Math.Abs(sLog - want.SLog) / (sa.Area * sc.Area),
            Math.Abs(vLog - want.VLog) / g,
        ];
        double worst = err.Max();
        double tol = Tolerance(row.Class);
        output.WriteLine($"{name} [{row.Class}]: {worst:E2} (tolerance {tol:E1})");
        Assert.True(worst <= tol, $"{name} [{row.Class}]: error {worst:E2} over {tol:E1}");
    }

    // ── PCM-1's rows, rebuilt ────────────────────────────────────────────────────────────────────────────

    private sealed record Elem(EmPoint[] Ring)
    {
        public double Area => PolygonIntegrals.Area(Ring, Ring[0].X, Ring[0].Y);
        public EmPoint Centroid => new(Ring.Average(p => p.X), Ring.Average(p => p.Y));
        public double Diam => Ring.Max(p => Ring.Max(q => Math.Sqrt((p.X - q.X) * (p.X - q.X) + (p.Y - q.Y) * (p.Y - q.Y))));
    }

    /// <summary>f(r) = M·r + b, globally.</summary>
    private sealed record Half(EmPoint[] Ring, double M00, double M01, double M10, double M11, double Bx, double By)
    {
        public double[] Local(PlanarBandCores.Support s)
        {
            double cx = M00 * s.Ox + M01 * s.Oy + Bx, cy = M10 * s.Ox + M11 * s.Oy + By;
            return [cx, M00, M01, cy, M10, M11];
        }
    }

    private sealed record Row(string Name, string Class, Half A, Half C);

    private static PlanarBandCores.Support Support(EmPoint[] ring)
    {
        var s = new PlanarBandCores.Support { Ring = ring, Cell = -1 };
        s.Init();
        return s;
    }

    private static Elem E(params EmPoint[] ring)
    {
        double s = 0;
        for (int i = 0, j = ring.Length - 1; i < ring.Length; j = i++) s += ring[j].X * ring[i].Y - ring[i].X * ring[j].Y;
        if (s < 0) Array.Reverse(ring);
        return new Elem(ring);
    }

    private static Half Tri(Elem e, EmPoint free, double sign = 1)
    {
        double k = sign / (2 * e.Area);
        return new Half(e.Ring, k, 0, 0, k, -k * free.X, -k * free.Y);
    }

    private static Half Quad(Elem e, EmPoint s, EmPoint p0, double sign = 1)
    {
        double k = sign / e.Area, sp = s.X * p0.X + s.Y * p0.Y;
        return new Half(e.Ring, k * s.X * s.X, k * s.X * s.Y, k * s.Y * s.X, k * s.Y * s.Y, -k * s.X * sp, -k * s.Y * sp);
    }

    private static EmPoint O(double x, double y) => new(x * H, y * H);
    private static EmPoint Add(EmPoint a, EmPoint b) => new(a.X + b.X, a.Y + b.Y);
    private static EmPoint Mul(double s, EmPoint a) => new(s * a.X, s * a.Y);

    private static EmPoint Mirror(EmPoint p, EmPoint u, EmPoint v)
    {
        double dx = v.X - u.X, dy = v.Y - u.Y;
        double t = ((p.X - u.X) * dx + (p.Y - u.Y) * dy) / (dx * dx + dy * dy);
        var foot = new EmPoint(u.X + t * dx, u.Y + t * dy);
        return new EmPoint(2 * foot.X - p.X, 2 * foot.Y - p.Y);
    }

    private static List<Row> Rows()
    {
        var rows = new List<Row>();
        EmPoint ta = O(0, 0), tb = O(1, 0), tc = O(0.3, 0.9);
        var T = E(ta, tb, tc);
        var tm = Mirror(ta, tb, tc);
        var Tm = E(tb, tm, tc);
        rows.Add(new("tri self", "self", Tri(T, ta), Tri(T, ta)));
        rows.Add(new("tri edge", "edge", Tri(T, ta), Tri(Tm, tm, -1)));
        rows.Add(new("tri edge (reversed roles)", "edge", Tri(Tm, tm, -1), Tri(T, ta)));
        var Tv = E(ta, O(-1, 0), O(-0.3, -0.9));
        rows.Add(new("tri vertex", "vertex", Tri(T, ta), Tri(Tv, O(-1, 0))));
        rows.Add(new("tri vertex (collapse away from the vertex)", "vertex", Tri(T, ta), Tri(Tv, O(-1, 0))));
        foreach (double s in new[] { 0.1, 0.5, 1, 2, 5 })
        {
            var off = O(1 + s, 0);
            var Ts = E(Add(ta, off), Add(tb, off), Add(tc, off));
            rows.Add(new($"tri sep {s}", "sep", Tri(T, ta), Tri(Ts, Add(ta, off))));
        }

        foreach (double deg in new[] { 0.0, 15, 30, 45 })
        {
            double th = deg * Math.PI / 180;
            EmPoint s = new(Math.Cos(th), Math.Sin(th)), t = new(-s.Y, s.X);
            double dl = H, wd = 0.5 * H;
            Elem R(EmPoint p) => E(p, Add(p, Mul(dl, s)), Add(Add(p, Mul(dl, s)), Mul(wd, t)), Add(p, Mul(wd, t)));
            EmPoint p0 = new(0, 0);
            var r0 = R(p0);
            string n = $"rect {deg:F0}°";
            rows.Add(new($"{n} self", "self", Quad(r0, s, p0), Quad(r0, s, p0)));
            var r1 = R(Add(p0, Mul(dl, s)));
            var pd = Add(Add(p0, Mul(dl, s)), Mul(wd, t));
            rows.Add(new($"{n} vertex", "vertex", Quad(r0, s, p0), Quad(R(pd), s, pd)));
            rows.Add(new($"{n} edge", "edge", Quad(r0, s, p0), Quad(r1, s, Add(p0, Mul(2 * dl, s)), -1)));
            foreach (double sep in new[] { 0.1, 1, 5 })
            {
                var q0 = Add(p0, Mul((1 + sep) * dl, s));
                rows.Add(new($"{n} sep {sep}", "sep", Quad(r0, s, p0), Quad(R(q0), s, q0)));
            }
        }

        {
            var rect = E(O(-1, 0), O(0, 0), O(0, 1), O(-1, 1));
            var rh = Quad(rect, new EmPoint(1, 0), O(-1, 0));
            var free = O(0.8, 0.4);
            var th = Tri(E(O(0, 0), free, O(0, 1)), free, -1);
            rows.Add(new("rect–tri edge (rect outer)", "edge", rh, th));
            rows.Add(new("rect–tri edge (tri outer)", "edge", th, rh));
            foreach (double s in new[] { 0.1, 1 })
            {
                var off = O(s, 0);
                var tsh = Tri(E(Add(O(0, 0), off), Add(free, off), Add(O(0, 1), off)), Add(free, off), -1);
                rows.Add(new($"rect–tri sep {s} (rect outer)", "sep", rh, tsh));
                rows.Add(new($"rect–tri sep {s} (tri outer)", "sep", tsh, rh));
            }
        }

        foreach (int k in new[] { 2, 3 })
        {
            var strips = new List<Half>();
            var tris = new List<Half>();
            for (int i = 0; i < k; i++)
            {
                double y0 = (double)i / k, y1 = (double)(i + 1) / k;
                strips.Add(Quad(E(O(-1, y0), O(0, y0), O(0, y1), O(-1, y1)), new EmPoint(1, 0), O(-1, y0)));
                var free = O(0.6, 0.5 * (y0 + y1));
                tris.Add(Tri(E(O(0, y0), free, O(0, y1)), free, -1));
            }
            rows.Add(new($"step {k}: strip1–tri1", "edge", strips[0], tris[0]));
            rows.Add(new($"step {k}: tri1–strip1", "edge", tris[0], strips[0]));
            rows.Add(new($"step {k}: tri1–tri2", "vertex", tris[0], tris[1]));
            rows.Add(new($"step {k}: strip1–tri2", "vertex", strips[0], tris[1]));
            rows.Add(new($"step {k}: tri2–strip1", "vertex", tris[1], strips[0]));
        }

        foreach (double deg in new[] { 20.0, 30 })
        {
            double th = deg * Math.PI / 180;
            EmPoint a = O(0, 0), b = O(Math.Cos(th / 2), -Math.Sin(th / 2)), c = O(Math.Cos(th / 2), Math.Sin(th / 2));
            var needle = E(a, b, c);
            rows.Add(new($"needle {deg:F0}° self", "self", Tri(needle, a), Tri(needle, a)));
            var m = Mirror(b, a, c);
            rows.Add(new($"needle {deg:F0}° edge (long leg)", "edge", Tri(needle, b), Tri(E(a, c, m), m, -1)));
            EmPoint ca = O(0, 0), cb = O(1, 0), cc = O(0.5, 0.5 * Math.Tan(th));
            var cap = E(ca, cb, cc);
            rows.Add(new($"cap {deg:F0}° self", "self", Tri(cap, cc), Tri(cap, cc)));
            var cm = Mirror(cc, ca, cb);
            rows.Add(new($"cap {deg:F0}° edge (base)", "edge", Tri(cap, cc), Tri(E(ca, cm, cb), cm, -1)));
        }

        for (int i = 0; i < rows.Count; i++)
        {
            if (rows[i].Class != "sep") continue;
            var ea = new Elem(rows[i].A.Ring); var ec = new Elem(rows[i].C.Ring);
            double dx = ea.Centroid.X - ec.Centroid.X, dy = ea.Centroid.Y - ec.Centroid.Y;
            double tau = Math.Sqrt(dx * dx + dy * dy) / Math.Max(ea.Diam, ec.Diam);
            rows[i] = rows[i] with { Class = tau < 1.6 ? "near" : tau < 4 ? "mid" : "far" };
        }
        return rows;
    }
}
