// The via × horizontal (mixed) entry of a NEAR pair, as a two-dimensional integral over the offset between the two cells.
//
// MixedHalf integrates (1/A_v)(1/A_c) ∫_V ∫_C w(r′) j dG(|r − r′|) (u − u′)/|r − r′| dr′ dr with a graded four-dimensional
// rule: on a near pair, (TouchPanels·NearNodes)² nodes on EACH cell, about 8·10⁵ samples per half at the defaults. On a
// stacked line the via footprint runs under the whole line, so nearly every via cell is near a row of rooftops on both
// levels, and that block was about half of a stacked spiral's frequency point.
//
// The integrand depends on r and r′ only through Δ = r − r′, so with both cells whole rectangles the entry is exactly
//
//     ∫ j dG(|Δ|) Δu/|Δ| · K(Δ) dΔ,   K(Δ) = (1/(A_v A_c)) ∫ 1_V(r′ + Δ) 1_C(r′) w(r′) dr′ = K_x(Δx) · K_y(Δy),
//
// separable because the rooftop's weight w is either 1 or |u′ − Edge|, a function of one axis. Each K_axis is the overlap
// of two intervals, or the integral of |x′ − E| over it, so it is a polynomial of degree ≤ 2 between known breakpoints and
// has a closed form. The two-dimensional integral is then taken on the rectangles those breakpoints (and Δ = 0) cut out:
// one with the origin at a corner takes a Duffy rule, which removes the 1/ρ; any other is halved until it is no nearer the
// origin than its own diameter and takes a tensor Gauss rule. A few thousand samples instead of 8·10⁵, and the same sink
// interface, so the per-mesh weights (PlanarViaWeights) collect from it unchanged.
//
// A cut half (strips) keeps the four-dimensional path. PlanarFillSettings.ReducedNearMixed, engine default off: off, the
// fill is the direct path bit for bit.

namespace CircuitRF.Engine.Mom;

public static partial class PlanarFill
{
    /// <summary>One axis of K: the overlap of the via interval [v0, v1] with the half's [c0, c1] shifted by d, weighted
    /// by |x′ − E| when the half's ramp runs along this axis, over the two lengths.</summary>
    private readonly struct AxisKernel(double v0, double v1, double c0, double c1, bool ramp, double edge)
    {
        private readonly double _norm = 1.0 / ((v1 - v0) * (c1 - c0));

        public double Lo => v0 - c1;
        public double Hi => v1 - c0;

        public double At(double d)
        {
            double a = Math.Max(c0, v0 - d), b = Math.Min(c1, v1 - d);
            if (!(b > a)) return 0;
            return (ramp ? G(b) - G(a) : b - a) * _norm;
        }

        // An antiderivative of |x − E| that holds on both sides of E.
        private double G(double x) => 0.5 * (x - edge) * Math.Abs(x - edge);

        /// <summary>Where K is not one polynomial: the support's ends, where either end of the overlap switches from one
        /// interval to the other, where it crosses E, and the origin (the kernel's own singularity).</summary>
        public List<double> Breaks()
        {
            double lo = Lo, hi = Hi, tol = 1e-12 * (hi - lo);
            var b = new List<double> { lo, hi, v0 - c0, v1 - c1, 0.0 };
            if (ramp) { b.Add(v0 - edge); b.Add(v1 - edge); }
            var inside = b.Select(x => Math.Abs(x) <= tol ? 0.0 : x)
                          .Where(x => x >= lo - tol && x <= hi + tol)
                          .Select(x => Math.Clamp(x, lo, hi))
                          .Order().ToList();
            var keep = new List<double>(inside.Count);
            foreach (var x in inside)
                if (keep.Count == 0 || x - keep[^1] > tol) keep.Add(x);
                else if (x == 0.0) keep[^1] = 0.0;      // a break within round-off of the origin IS the origin
            return keep;
        }
    }

    /// <summary>The longest a corner rectangle may be against its short side before its corner square is taken apart.</summary>
    private const double ReducedCornerAspect = 2.0;

    /// <summary>How many halvings a rectangle near the origin may take before it is integrated as it stands.</summary>
    private const int ReducedMaxDepth = 24;

    /// <summary>The near half of a mixed entry by the two-dimensional rule (file header). Hands each sample to
    /// <paramref name="sink"/> as <see cref="MixedHalf{TSink}"/> does.</summary>
    private static void ReducedMixedHalf<TSink>(PlanarCell v, PlanarCell c, CellWeight half, bool alongX,
                                                double floor, int nodes, ref TSink sink)
        where TSink : struct, IMixedSink
    {
        var kx = new AxisKernel(v.XMin, v.XMax, c.XMin, c.XMax, half.Ramp && alongX, half.Edge);
        var ky = new AxisKernel(v.YMin, v.YMax, c.YMin, c.YMax, half.Ramp && !alongX, half.Edge);
        var xs = kx.Breaks();
        var ys = ky.Breaks();
        var (gx, gw) = Legendre.Nodes(nodes);

        var work = new Stack<(double X0, double X1, double Y0, double Y1, int Depth)>();
        for (int i = 0; i + 1 < xs.Count; i++)
            for (int j = 0; j + 1 < ys.Count; j++)
                work.Push((xs[i], xs[i + 1], ys[j], ys[j + 1], 0));

        while (work.Count > 0)
        {
            var (x0, x1, y0, y1, depth) = work.Pop();
            bool cornerX = x0 == 0.0 || x1 == 0.0, cornerY = y0 == 0.0 || y1 == 0.0;

            if (cornerX && cornerY)
            {
                // The origin at a corner: (xf, yf) is the far corner, in the rectangle's own signs.
                double xf = x0 == 0.0 ? x1 : x0, yf = y0 == 0.0 ? y1 : y0;
                double ax = Math.Abs(xf), ay = Math.Abs(yf);
                if (ax > ReducedCornerAspect * ay)
                {
                    double m = Math.CopySign(ay, xf);
                    Duffy(m, yf, ref sink);
                    work.Push((Math.Min(m, xf), Math.Max(m, xf), y0, y1, depth));
                }
                else if (ay > ReducedCornerAspect * ax)
                {
                    double m = Math.CopySign(ax, yf);
                    Duffy(xf, m, ref sink);
                    work.Push((x0, x1, Math.Min(m, yf), Math.Max(m, yf), depth));
                }
                else Duffy(xf, yf, ref sink);
                continue;
            }

            double dx = x0 > 0 ? x0 : x1 < 0 ? -x1 : 0, dy = y0 > 0 ? y0 : y1 < 0 ? -y1 : 0;
            double w = x1 - x0, h = y1 - y0;
            if (Math.Sqrt(dx * dx + dy * dy) < Math.Sqrt(w * w + h * h) && depth < ReducedMaxDepth)
            {
                if (w >= h) { double xm = 0.5 * (x0 + x1); work.Push((x0, xm, y0, y1, depth + 1)); work.Push((xm, x1, y0, y1, depth + 1)); }
                else        { double ym = 0.5 * (y0 + y1); work.Push((x0, x1, y0, ym, depth + 1)); work.Push((x0, x1, ym, y1, depth + 1)); }
                continue;
            }

            double cx = 0.5 * (x0 + x1), hx = 0.5 * w, cy = 0.5 * (y0 + y1), hy = 0.5 * h;
            for (int i = 0; i < nodes; i++)
                for (int j = 0; j < nodes; j++)
                    Sample(cx + hx * gx[i], cy + hy * gx[j], gw[i] * gw[j] * hx * hy, ref sink);
        }

        // The rectangle [0, xf] × [0, yf] (either sign) as two triangles from the origin, each on the Duffy map
        // Δ = s·(P + t(Q − P)), whose Jacobian s·|P × Q| cancels the kernel's 1/ρ.
        void Duffy(double xf, double yf, ref TSink s)
        {
            Triangle(xf, 0, xf, yf, ref s);
            Triangle(xf, yf, 0, yf, ref s);
        }

        void Triangle(double px, double py, double qx, double qy, ref TSink s)
        {
            double area2 = Math.Abs(px * qy - py * qx);
            for (int i = 0; i < nodes; i++)
            {
                double si = 0.5 * (gx[i] + 1), wi = 0.5 * gw[i];
                for (int j = 0; j < nodes; j++)
                {
                    double tj = 0.5 * (gx[j] + 1), wj = 0.5 * gw[j];
                    double ex = px + tj * (qx - px), ey = py + tj * (qy - py);
                    Sample(si * ex, si * ey, wi * wj * si * area2, ref s);
                }
            }
        }

        void Sample(double ddx, double ddy, double weight, ref TSink s)
        {
            double rho = Math.Sqrt(ddx * ddx + ddy * ddy);
            if (rho <= floor) return;                // the integrand is ODD; the limit is 0
            double k = kx.At(ddx) * ky.At(ddy);
            if (k == 0) return;
            s.Add(weight * k, 1.0, rho, (alongX ? ddx : ddy) / rho);
        }
    }
}
