namespace CircuitRF.Doherty;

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
}
