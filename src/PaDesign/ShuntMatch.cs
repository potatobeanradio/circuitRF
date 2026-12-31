using System.Numerics;

namespace CircuitRF.PaDesign;

/// <summary>A gate's match on the board in one short 50 Ω line with a capacitor to ground at each end: F at the gate's end, F at the splitter's, and the
/// line between them in degrees. <paramref name="LateDeg"/>: how much later the gate's voltage is than with a source that matches it directly.</summary>
public readonly record struct ShuntMatch(double Gate, double Splitter, double Degrees, double LateDeg)
{
    /// <summary>Every such match of <paramref name="load"/> to a source of <paramref name="source"/> Ω, by line length in whole degrees.</summary>
    /// <param name="before">A line of <paramref name="z0"/> between the source and the splitter's capacitor, degrees; <paramref name="LateDeg"/> has it in.</param>
    public static IEnumerable<ShuntMatch> Of(Complex load, double source, double z0, double f, double least, double most, double before = 0)
    {
        var first = Abcd.Line(z0, before * Math.PI / 180);
        double own = source;
        // what the source is through that line: its conductance is matched, and its susceptance is part of the capacitor
        var from = (first.D * source + first.B) / (first.C * source + first.A);
        double extra = (1 / from).Imaginary;
        source = 1 / (1 / from).Real;
        double w = 2 * Math.PI * f, y0 = 1 / z0, bl = (1 / load).Imaginary, g = (1 / load).Real;
        for (int deg = 10; deg <= 170; deg++)
        {
            double t = Math.Tan(deg * Math.PI / 180);
            if (Math.Abs(t) < 1e-6 || Math.Abs(t) > 1e6) continue;
            // the line's far end shows Re Y = y0² g (1+t²) / ((y0 − b t)² + (g t)²): solved for b, the susceptance at the gate's end
            double under = y0 * y0 * g * (1 + t * t) * source - g * g * t * t;
            if (under < 0) continue;
            foreach (int s in new[] { -1, 1 })
            {
                double b = (y0 + s * Math.Sqrt(under)) / t, c1 = (b - bl) / w;
                var ya = new Complex(g, b);
                double c2 = -(y0 * (ya + new Complex(0, y0 * t)) / (y0 + new Complex(0, t) * ya)).Imaginary / w - extra / w;
                if (c1 < least || c2 < least || c1 > most || c2 > most) continue;
                var (sin, cos) = Math.SinCos(deg * Math.PI / 180);
                Complex y1 = new(0, w * c1), y2 = new(0, w * c2);
                // the line with its capacitors, as a chain matrix
                Complex a = cos + new Complex(0, z0 * sin) * y1, bb = new(0, z0 * sin), c = new Complex(0, y0 * sin) + cos * y1 + y2 * a, d = cos + y2 * bb;
                if (before > 0) (a, bb, c, d) = (first.A * a + first.B * c, first.A * bb + first.B * d, first.C * a + first.D * c, first.C * bb + first.D * d);
                var v = load / (a * load + bb + own * (c * load + d));
                yield return new(c1, c2, deg, (load.Phase - v.Phase) * 180 / Math.PI);
            }
        }
    }

    /// <summary>The pair, main and peaking, that keeps the peaking gate <paramref name="lag"/> degrees behind and has the smallest
    /// capacitors, then the least board. <paramref name="room"/> says how long the input is with two lines, or null where they cannot be drawn or are too long.</summary>
    public static (ShuntMatch Main, ShuntMatch Peaking)? Pair(IReadOnlyList<ShuntMatch> main, IReadOnlyList<ShuntMatch> peaking, double lag, Func<double, double, double?> room)
    {
        (ShuntMatch, ShuntMatch)? best = null;
        double least = double.PositiveInfinity;
        foreach (var m in main)
            foreach (var p in peaking)
            {
                if (Math.Abs(Math.IEEERemainder(p.LateDeg - m.LateDeg - lag, 360)) > 3 || room(m.Degrees, p.Degrees) is not { } length) continue;
                // a picofarad is worth four millimetres of board: a larger one narrows the band and moves more with its tolerance
                double cost = length * 1e3 + 4e12 * (m.Gate + m.Splitter + p.Gate + p.Splitter);
                if (cost < least) (best, least) = ((m, p), cost);
            }
        return best;
    }

    /// <summary>The same where matches alone cannot keep the peaking gate that far behind: every match of a load turns the phase by nearly as much, so one
    /// path's splitter capacitor stands further on, behind a piece of line the other path does not have, and its own line is shorter by that piece.</summary>
    /// <param name="matches">A path's matches, 0 main and 1 peaking, behind so many degrees of line.</param>
    public static (ShuntMatch Main, ShuntMatch Peaking)? Delayed(Func<int, int, IReadOnlyList<ShuntMatch>> matches, double lag, double most, Func<double, double, double?> room)
    {
        (ShuntMatch, ShuntMatch)? best = null;
        double least = double.PositiveInfinity;
        for (int late = 0; late < 2; late++)
        {
            var whole = matches(1 - late, 0).ToLookup(m => (int)m.Degrees);
            for (int by = 2; by <= most; by += 2)
                foreach (var d in matches(late, by))
                    foreach (var o in whole[(int)d.Degrees + by])
                    {
                        var (m, p) = late == 0 ? (d, o) : (o, d);
                        if (Math.Abs(Math.IEEERemainder(p.LateDeg - m.LateDeg - lag, 360)) > 3 || room(m.Degrees, p.Degrees) is not { } length) continue;
                        double cost = length * 1e3 + 4e12 * (m.Gate + m.Splitter + p.Gate + p.Splitter);
                        if (cost < least) (best, least) = ((m, p), cost);
                    }
        }
        return best;
    }
}
