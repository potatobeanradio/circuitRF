namespace CircuitRF.PaDesign;

/// <summary>The shape of a bond wire between two feet: seven points of an arch that rises over the first 30 % of the span and falls over the rest. It is
/// the shape a wire has in the layout, so the wires the design is solved with are the ones that are drawn and built.</summary>
public static class BondLoop
{
    private const int Points = 7;
    private const double Peak = 0.30;

    /// <summary>The wire's points, its feet as given and its highest point at <paramref name="top"/>.</summary>
    public static (double X, double Y, double Z)[] Arch((double X, double Y, double Z) a, (double X, double Y, double Z) b, double top)
    {
        var shape = new (double S, double H)[Points];
        for (int i = 0; i < Points; i++)
        {
            double s = (double)i / (Points - 1);
            shape[i] = (s, i is 0 or Points - 1 ? 0 : s <= Peak ? Math.Sin(0.5 * Math.PI * s / Peak) : Math.Sin(0.5 * Math.PI * (1 - s) / (1 - Peak)));
        }
        // the arch stands on the line between the feet: the first of its points to reach the top sets how high
        double rise = shape.Where(q => q.H > 0).Min(q => (top - a.Z - (b.Z - a.Z) * q.S) / q.H);
        return [.. shape.Select(q => (a.X + (b.X - a.X) * q.S, a.Y + (b.Y - a.Y) * q.S, a.Z + (b.Z - a.Z) * q.S + Math.Max(0, rise) * q.H))];
    }

    /// <summary>A loop a bonder's capillary has room for: straight up off the ball, level at <paramref name="top"/> until it is past the die's edge, which is
    /// <paramref name="inside"/> from the ball, then down to a foot well outside it, low near the foot so that the next foot along can be reached.</summary>
    public static (double X, double Y, double Z)[] Tall((double X, double Y, double Z) ball, (double X, double Y, double Z) foot, double inside, double top)
    {
        double run = Math.Sqrt(Math.Pow(foot.X - ball.X, 2) + Math.Pow(foot.Y - ball.Y, 2)), past = inside + 0.03e-3, rise = top - ball.Z, fall = top - foot.Z;
        (double S, double Z)[] at = [(0, ball.Z), (0, ball.Z + 0.7 * rise), (0.05e-3, top - 0.06 * rise), (0.12e-3, top), (past, top), (past + 0.35 * (run - past), foot.Z + 0.47 * fall), (run - 0.04e-3, foot.Z + 0.07 * fall), (run, foot.Z)];
        return [.. at.Select(q => (ball.X + (foot.X - ball.X) * q.S / run, ball.Y + (foot.Y - ball.Y) * q.S / run, q.Z))];
    }

    /// <summary>The length along the wire.</summary>
    public static double Length((double X, double Y, double Z)[] p)
        => Enumerable.Range(1, p.Length - 1).Sum(i => Math.Sqrt(Math.Pow(p[i].X - p[i - 1].X, 2) + Math.Pow(p[i].Y - p[i - 1].Y, 2) + Math.Pow(p[i].Z - p[i - 1].Z, 2)));

    /// <summary>The inductance of like wires side by side over a ground plane at <paramref name="plane"/>, joined at both ends, H: each wire's own and
    /// what each lends the next, with the plane's images, the current on their surface. What other wires near them lend is not in it.</summary>
    public static double Inductance(IReadOnlyList<(double X, double Y, double Z)[]> wires, double diameter, double plane)
    {
        double a = diameter / 2;
        // the inner integral along a straight piece in closed form, the outer one in steps of about the wire's radius
        double Pieces((double X, double Y, double Z)[] p, (double X, double Y, double Z)[] q)
        {
            double sum = 0;
            for (int i = 1; i < p.Length; i++)
            {
                var (dx, dy, dz) = (p[i].X - p[i - 1].X, p[i].Y - p[i - 1].Y, p[i].Z - p[i - 1].Z);
                double l = Math.Sqrt(dx * dx + dy * dy + dz * dz);
                if (l < 1e-9) continue;
                int n = Math.Max(2, (int)Math.Ceiling(l / a));
                for (int j = 1; j < q.Length; j++)
                {
                    var (ex, ey, ez) = (q[j].X - q[j - 1].X, q[j].Y - q[j - 1].Y, q[j].Z - q[j - 1].Z);
                    double m = Math.Sqrt(ex * ex + ey * ey + ez * ez), along = m < 1e-9 ? 0 : (dx * ex + dy * ey + dz * ez) / (l * m);
                    if (Math.Abs(along) < 1e-9) continue;
                    for (int k = 0; k < n; k++)
                    {
                        double u = (k + 0.5) / n, x = p[i - 1].X + u * dx - q[j - 1].X, y = p[i - 1].Y + u * dy - q[j - 1].Y, z = p[i - 1].Z + u * dz - q[j - 1].Z;
                        double s = (x * ex + y * ey + z * ez) / m, off = Math.Sqrt(Math.Max(0, x * x + y * y + z * z - s * s) + a * a);
                        sum += along * (Math.Asinh((m - s) / off) + Math.Asinh(s / off)) * l / n;
                    }
                }
            }
            return 1e-7 * sum;
        }
        int w = wires.Count;
        var g = new double[w, w + 1];
        for (int r = 0; r < w; r++)
        {
            g[r, w] = 1;
            for (int c = 0; c < w; c++) g[r, c] = Pieces(wires[r], wires[c]) - Pieces(wires[r], [.. wires[c].Select(v => (v.X, v.Y, 2 * plane - v.Z))]);
        }
        for (int p = 0; p < w; p++)
            for (int q = 0; q < w; q++)
                if (q != p && g[q, p] / g[p, p] is var f) for (int k = p; k <= w; k++) g[q, k] -= f * g[p, k];
        return 1 / Enumerable.Range(0, w).Sum(p => g[p, w] / g[p, p]);
    }
}
