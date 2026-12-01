// Exact orientation and in-circle tests: a floating-point fast path with a forward error bound, and an exact
// fallback on BigInteger when the sign is not certain. The fallback scales every double to an integer at one
// common binary exponent, so differences and products are exact.

using System.Numerics;

internal static class Predicates
{
    private const double Eps = 1.1102230246251565e-16;            // 2^-53
    private static readonly double OrientBound = (3.0 + 16.0 * Eps) * Eps;
    private static readonly double InCircleBound = (10.0 + 96.0 * Eps) * Eps;

    public static long ExactFallbacks;

    /// <summary>&gt; 0 when a, b, c turn counter-clockwise; 0 when collinear.</summary>
    public static double Orient(Pt a, Pt b, Pt c)
    {
        double l = (b.X - a.X) * (c.Y - a.Y), r = (b.Y - a.Y) * (c.X - a.X);
        double det = l - r;
        double bound = OrientBound * (Math.Abs(l) + Math.Abs(r));
        if (det > bound || -det > bound) return det;
        Interlocked.Increment(ref ExactFallbacks);
        var (ax, ay, bx, by, cx, cy) = (Big(a.X), Big(a.Y), Big(b.X), Big(b.Y), Big(c.X), Big(c.Y));
        var e = (bx - ax) * (cy - ay) - (by - ay) * (cx - ax);
        return e.Sign;
    }

    /// <summary>&gt; 0 when d lies strictly inside the circle through a, b, c (a, b, c counter-clockwise).</summary>
    public static double InCircle(Pt a, Pt b, Pt c, Pt d)
    {
        double adx = a.X - d.X, ady = a.Y - d.Y, bdx = b.X - d.X, bdy = b.Y - d.Y, cdx = c.X - d.X, cdy = c.Y - d.Y;
        double bc = bdx * cdy - cdx * bdy, ca = cdx * ady - adx * cdy, ab = adx * bdy - bdx * ady;
        double al = adx * adx + ady * ady, bl = bdx * bdx + bdy * bdy, cl = cdx * cdx + cdy * cdy;
        double det = al * bc + bl * ca + cl * ab;
        double perm = (Math.Abs(bdx * cdy) + Math.Abs(cdx * bdy)) * al
                    + (Math.Abs(cdx * ady) + Math.Abs(adx * cdy)) * bl
                    + (Math.Abs(adx * bdy) + Math.Abs(bdx * ady)) * cl;
        if (det > InCircleBound * perm || -det > InCircleBound * perm) return det;
        Interlocked.Increment(ref ExactFallbacks);
        var (Ax, Ay, Bx, By, Cx, Cy, Dx, Dy) = (Big(a.X), Big(a.Y), Big(b.X), Big(b.Y), Big(c.X), Big(c.Y), Big(d.X), Big(d.Y));
        BigInteger aX = Ax - Dx, aY = Ay - Dy, bX = Bx - Dx, bY = By - Dy, cX = Cx - Dx, cY = Cy - Dy;
        var e = (aX * aX + aY * aY) * (bX * cY - cX * bY)
              + (bX * bX + bY * bY) * (cX * aY - aX * cY)
              + (cX * cX + cY * cY) * (aX * bY - bX * aY);
        return e.Sign;
    }

    /// <summary>The double as an exact integer at the common exponent 2^1100.</summary>
    private static BigInteger Big(double v)
    {
        if (v == 0) return BigInteger.Zero;
        long bits = BitConverter.DoubleToInt64Bits(v);
        bool neg = bits < 0;
        int exp = (int)((bits >> 52) & 0x7FF);
        long man = bits & 0xFFFFFFFFFFFFFL;
        if (exp == 0) exp = 1; else man |= 1L << 52;
        int shift = exp - 1075 + 1100;                       // value = man · 2^(exp − 1075)
        var r = shift >= 0 ? new BigInteger(man) << shift : new BigInteger(man) >> -shift;
        return neg ? -r : r;
    }
}

internal readonly record struct Pt(double X, double Y)
{
    public static Pt operator +(Pt a, Pt b) => new(a.X + b.X, a.Y + b.Y);
    public static Pt operator -(Pt a, Pt b) => new(a.X - b.X, a.Y - b.Y);
    public static Pt operator *(double s, Pt a) => new(s * a.X, s * a.Y);
    public double Dot(Pt o) => X * o.X + Y * o.Y;
    public double Cross(Pt o) => X * o.Y - Y * o.X;
    public double Len => Math.Sqrt(X * X + Y * Y);
    public Pt Unit => (1.0 / Len) * this;
    public Pt Left => new(-Y, X);
}
