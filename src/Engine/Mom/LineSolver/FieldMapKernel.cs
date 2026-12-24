namespace CircuitRF.Engine.Mom.LineSolver;

/// <summary>
/// The field at many points of the charges a solve found: <see cref="Kernel2D.FieldWithImage"/> and <see cref="ParallelPlateGreen2D.Field"/> summed over
/// the segments, with all that does not depend on the point worked out once. Between two planes the hyperbolic terms of a charge and of its image share
/// their argument across, and their sines along the height come from the sum of two angles.
/// </summary>
internal sealed class FieldMapKernel
{
    private static readonly double[] At = [0.5 * (1 - 0.8611363115940526), 0.5 * (1 - 0.3399810435848563), 0.5 * (1 + 0.3399810435848563), 0.5 * (1 + 0.8611363115940526)];
    private static readonly double[] Weight = [0.5 * 0.3478548451374538, 0.5 * 0.6521451548625461, 0.5 * 0.6521451548625461, 0.5 * 0.3478548451374538];

    /// <summary>A charged segment: its start, its direction, its length and its charge over 2πε₀.</summary>
    private readonly record struct Source(double X, double Y, double Ux, double Uy, double Length, double Q);

    /// <summary>A quadrature point of one: where it is, across and up as angles, the sine and cosine of the second, and its charge.</summary>
    private readonly record struct Spot(double A, double B, double Sin, double Cos, double Q);

    private readonly Source[] _sources;
    private readonly Spot[] _spots = [];
    private readonly double _scale, _floor;

    public FieldMapKernel(IReadOnlyList<EmSegment> segments, double[] charge, EmGroundPlane? plane, double yBot, double yTop, bool betweenPlanes)
    {
        const double twoPiEps0 = 2 * Math.PI * EmConstants.Eps0;
        var sources = new List<Source>();
        var spots = new List<Spot>();
        (_scale, _floor) = (betweenPlanes ? Math.PI / (2 * (yTop - yBot)) : 0, yBot);
        for (int j = 0; j < segments.Count; j++)
        {
            var (a, b) = (segments[j].A, segments[j].B);
            var d = b - a;
            double length = d.Norm, q = charge[j] / twoPiEps0;
            if (q == 0 || !(length > 0)) continue;
            sources.Add(new(a.X, a.Y, d.X / length, d.Y / length, length, q));
            if (betweenPlanes)
                for (int k = 0; k < At.Length; k++)
                {
                    double up = 2 * _scale * (a.Y + At[k] * d.Y - yBot);
                    spots.Add(new(2 * _scale * (a.X + At[k] * d.X), up, Math.Sin(up), Math.Cos(up), q * length * Weight[k] * _scale));
                }
            else if (plane is not null)
                sources.Add(new(a.X, 2 * plane.Y - a.Y, d.X / length, -d.Y / length, length, -q));
        }
        (_sources, _spots) = ([.. sources], [.. spots]);
    }

    public (double X, double Y) FieldAt(double px, double py)
    {
        double ex = 0, ey = 0;
        foreach (ref readonly var s in _sources.AsSpan())
        {
            double rx = px - s.X, ry = py - s.Y;
            double x = rx * s.Ux + ry * s.Uy, y = ry * s.Ux - rx * s.Uy, rest = s.Length - x, yy = y * y;
            double r1 = x * x + yy, r2 = rest * rest + yy;
            double along = r1 <= 0 || r2 <= 0 ? 0 : 0.5 * Math.Log(r1 / r2) * s.Q;
            double off = y == 0 ? 0 : Math.Atan2(s.Length * y, yy - x * rest) * s.Q;   // the angle the segment subtends
            ex += along * s.Ux - off * s.Uy;
            ey += along * s.Uy + off * s.Ux;
        }
        if (_spots.Length == 0) return (ex, ey);

        // coth(a + jb) = (sinh 2a − j sin 2b)/(cosh 2a − cos 2b), of the charge less that of its image, and less the 1/u counted above
        double across = 2 * _scale * px, up = 2 * _scale * (py - _floor), sin = Math.Sin(up), cos = Math.Cos(up);
        foreach (ref readonly var s in _spots.AsSpan())
        {
            double a = across - s.A;
            if (Math.Abs(a) > 40)
            {
                double b = up - s.B, rr = a * a + b * b;
                ex -= s.Q * 2 * a / rr;
                ey -= s.Q * 2 * b / rr;
                continue;
            }
            double e = Math.Exp(a), inverse = 1 / e, sinh = 0.5 * (e - inverse), cosh = 0.5 * (e + inverse);
            double cosImage = cos * s.Cos - sin * s.Sin, sinImage = sin * s.Cos + cos * s.Sin, image = cosh - cosImage;
            double re, im, bb = up - s.B, r = a * a + bb * bb;   // of coth(u) − 1/u, u = (a + jb)/2
            if (r < 0.04)
            {
                // u/3 − u³/45 + 2u⁵/945
                double ur = 0.5 * a, ui = 0.5 * bb, wr = ur * ur - ui * ui, wi = 2 * ur * ui;
                double cr = -1 / 45.0 + wr * (2 / 945.0), ci = wi * (2 / 945.0);
                double fr = 1 / 3.0 + wr * cr - wi * ci, fi = wr * ci + wi * cr;
                (re, im) = (ur * fr - ui * fi, ur * fi + ui * fr);
            }
            else
            {
                double own = cosh - (cos * s.Cos + sin * s.Sin);
                (re, im) = (sinh / own - 2 * a / r, -(sin * s.Cos - cos * s.Sin) / own + 2 * bb / r);
            }
            if (image > 0) (re, im) = (re - sinh / image, im + sinImage / image);
            ex += s.Q * re;
            ey -= s.Q * im;
        }
        return (ex, ey);
    }
}
