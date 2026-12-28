// The heat a wire loses sideways, through moulding compound to the metal it stands over: what an overmoulded package has and an air
// cavity does not. Conduction only, by the method of images: the metal under the wires is one temperature, and each wire of an array is a
// line source over it, all carrying the same heat per length, so a wire between neighbours keeps less of the compound to itself.

namespace CircuitRF.WBond.Thermal;

public static class WireMould
{
    /// <summary>
    /// Each wire's conductance to the metal below, W/(m·K): per metre of wire, per kelvin above that metal. <paramref name="k"/> is the
    /// compound's conductivity, W/(m·K); <paramref name="wires"/> gives each wire's mean place across the array, its mean height over the
    /// metal and its radius, m. The other arrays of a package are not in it, nor is what the top of the package gives off: the first makes a
    /// wire hotter than this says, the second cooler.
    /// </summary>
    public static double[] Conductances(double k, IReadOnlyList<(double X, double Y, double Height, double Radius)> wires)
    {
        var g = new double[wires.Count];
        for (int i = 0; i < g.Length; i++)
        {
            double sum = 0;
            for (int j = 0; j < g.Length; j++)
            {
                double dx = wires[i].X - wires[j].X, dy = wires[i].Y - wires[j].Y, over = wires[i].Height + wires[j].Height, apart = wires[i].Height - wires[j].Height;
                double d = Math.Max(Math.Sqrt(dx * dx + dy * dy + apart * apart), wires[i].Radius);
                sum += Math.Log(Math.Max(Math.Sqrt(dx * dx + dy * dy + over * over) / d, 1.0));
            }
            g[i] = k > 0 && sum > 0 ? 2 * Math.PI * k / sum : 0;
        }
        return g;
    }

    /// <summary><paramref name="count"/> equal wires side by side, a <paramref name="pitch"/> apart.</summary>
    public static double[] Row(double k, int count, double pitch, double height, double radius) =>
        Conductances(k, [.. Enumerable.Range(0, count).Select(i => (i * pitch, 0.0, height, radius))]);
}
