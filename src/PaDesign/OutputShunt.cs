using System.Numerics;

namespace CircuitRF.PaDesign;

/// <summary>The lines after a Doherty's node in one shorter line, with a capacitor to ground, F, at its 50 Ω end.</summary>
public readonly record struct OutputShunt(double Z0, double Degrees, double Farads, double Vswr)
{
    /// <summary>Every such line that shows the node what <paramref name="path"/> into <paramref name="load"/> Ω shows it, to <paramref name="within"/>
    /// VSWR at the band's edges and centre. Degrees are at the centre.</summary>
    public static IEnumerable<OutputShunt> Of(Abcd[] path, double load, double low, double high, double zLeast, double zMost, double most, double within = 1.1)
    {
        double f0 = (low + high) / 2;
        double[] f = [low, f0, high];
        Complex[] want = [.. path.Select(p => (p.A * load + p.B) / (p.C * load + p.D))];
        for (double z = zLeast; z <= zMost; z *= 1.03)
            for (double deg = 8; deg <= 90; deg += 0.5)
            {
                // back through the line from what the node is to see: the susceptance its far end needs is the capacitor's
                var jt = new Complex(0, Math.Tan(deg * Math.PI / 180));
                double c = (1 / (z * (want[1] - z * jt) / (z - want[1] * jt))).Imaginary / (2 * Math.PI * f0);
                if (!(c > 0) || c > most) continue;
                double worst = 1;
                for (int i = 0; i < 3; i++)
                {
                    var end = 1 / new Complex(1 / load, 2 * Math.PI * f[i] * c);
                    var l = Abcd.Line(z, deg * f[i] / f0 * Math.PI / 180);
                    var seen = (l.A * end + l.B) / (l.C * end + l.D);
                    double r = ((seen - want[i]) / (seen + Complex.Conjugate(want[i]))).Magnitude;
                    worst = Math.Max(worst, (1 + r) / (1 - r));
                }
                if (worst <= within) yield return new(z, deg, c, worst);
            }
    }
}
