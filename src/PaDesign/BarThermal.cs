namespace CircuitRF.PaDesign;

/// <summary>A die on a laminate, m: its middle and size, the strip that is heated in it, and the copper bars under it (each its middle and size).</summary>
public sealed record BarDie(double X, double Y, double Width, double Height, double HeatW, double HeatH, IReadOnlyList<(double X, double Y, double W, double H)> Bars);

/// <summary>
/// Steady heat flow from dies through a thin laminate, down the copper bars drawn under them, into its ground pad, whose underside is held. The bars are few and wide apart
/// beside the laminate's thickness, so the layers are not even across and <see cref="FlangeThermal"/>'s series does not hold: this is cells of the drawing's own edges,
/// each a block of one conductivity. A die's conductivity falls as it heats, which moves the rise in proportion to one over it; so each die is solved at two values, once.
/// </summary>
public sealed class BarThermal
{
    private const double Fine = 25e-6, Coarse = 100e-6, Past = 0.8e-3, Around = 0.15e-3;
    private const double Attach = 20e-6, AttachK = 57;
    private static readonly double[] At = [300, 150];     // the die's conductivity it is solved at, W/(m·K)

    private readonly double[,,] _rise, _pad;              // °C a watt at a die's hottest, and at its wires' feet, from each die, at either conductivity

    /// <param name="layers">The laminate from the ground pad up: m, and whether it is metal all over.</param>
    /// <param name="padPast">A bond pad's middle past the edge of the heated strip, m.</param>
    public BarThermal(IReadOnlyList<(double Thick, bool Metal)> layers, IReadOnlyList<BarDie> dies, double dieThick, double padPast)
    {
        int n = dies.Count;
        (_rise, _pad) = (new double[At.Length, n, n], new double[At.Length, n, n]);
        double[] xs = Edges(dies.Select(d => (d.X, d.Width)), dies.SelectMany(d => d.Bars.Select(b => (b.X, b.W)).Append((d.X, d.HeatW)))),
                 ys = Edges(dies.Select(d => (d.Y, d.Height)), dies.SelectMany(d => d.Bars.Select(b => (b.Y, b.H)).Append((d.Y, d.HeatH))));
        // kinds of cell from the bottom up: metal, laminate with its bars, attach, die
        var stack = layers.SelectMany(l => l.Metal ? [(l.Thick, 'm')] : new[] { (l.Thick / 2, 'b'), (l.Thick / 2, 'b') }).Append((Attach, 'a')).Concat(Enumerable.Repeat((dieThick / 4, 's'), 4)).ToArray();
        Parallel.For(0, At.Length * n, i =>
        {
            int of = i / n, die = i % n;
            double[] t = Solve(xs, ys, stack, dies, die, At[of]);
            int top = (stack.Length - 1) * (xs.Length - 1) * (ys.Length - 1), nx = xs.Length - 1;
            for (int d = 0; d < n; d++)
            {
                double Most(double x0, double x1, double y0, double y1)
                {
                    double most = 0;
                    for (int y = 0; y < ys.Length - 1; y++)
                        for (int x = 0; x < nx; x++)
                            if (xs[x + 1] > x0 && xs[x] < x1 && ys[y + 1] > y0 && ys[y] < y1) most = Math.Max(most, t[top + y * nx + x]);
                    return most;
                }
                var q = dies[d];
                _rise[of, d, die] = Most(q.X - 1e-9, q.X + 1e-9, q.Y - q.HeatH / 2, q.Y + q.HeatH / 2);
                double at = q.HeatW / 2 + padPast;
                _pad[of, d, die] = Math.Max(Most(q.X - at - 1e-9, q.X - at + 1e-9, q.Y - q.HeatH / 2, q.Y + q.HeatH / 2), Most(q.X + at - 1e-9, q.X + at + 1e-9, q.Y - q.HeatH / 2, q.Y + q.HeatH / 2));
            }
        });
    }

    /// <summary>Each die's hottest surface and its surface at the wires' feet, °C, with these watts in the dies and the ground pad's underside at <paramref name="padC"/>.</summary>
    public (double[] Die, double[] Feet) Temperatures(IReadOnlyList<double> watts, double padC, Func<double, double> dieK)
    {
        int n = watts.Count;
        double k = dieK(padC + 50);
        for (int i = 0; ; i++)
        {
            // linear in one over the conductivity
            double part = (1 / k - 1 / At[0]) / (1 / At[1] - 1 / At[0]);
            double[] Of(double[,,] r) => [.. Enumerable.Range(0, n).Select(d => padC + Enumerable.Range(0, n).Sum(s => watts[s] * (r[0, d, s] + part * (r[1, d, s] - r[0, d, s]))))];
            double[] die = Of(_rise);
            double next = dieK(padC + 0.7 * (die.Max() - padC));
            if (i == 20 || Math.Abs(next - k) < 1e-6 * k) return (die, Of(_pad));
            k = next;
        }
    }

    /// <summary>The cells' edges along one direction: every edge drawn, and between them steps that are fine at the dies and coarse away from them.</summary>
    private static double[] Edges(IEnumerable<(double At, double Size)> dies, IEnumerable<(double At, double Size)> parts)
    {
        (double Lo, double Hi)[] near = [.. dies.Select(d => (d.At - d.Size / 2, d.At + d.Size / 2))];
        var at = new List<double> { near.Min(q => q.Lo) - Past, near.Max(q => q.Hi) + Past };
        foreach (var (lo, hi) in near) at.AddRange([lo - Around, lo, hi, hi + Around]);
        foreach (var (c, size) in parts) at.AddRange([c - size / 2, c + size / 2]);
        at.Sort();
        var e = new List<double> { at[0] };
        foreach (double q in at)
        {
            double from = e[^1], wide = q - from;
            if (wide < 2e-6) continue;             // two edges as good as one
            double mid = from + wide / 2, step = near.Any(d => mid > d.Lo - Around && mid < d.Hi + Around) ? Fine : Coarse;
            int n = (int)Math.Ceiling(wide / step - 1e-6);
            for (int i = 1; i <= n; i++) e.Add(from + wide * i / n);
        }
        return [.. e];
    }

    /// <summary>The rise of every cell with a watt in one die: conjugate gradients, each column of cells solved exactly as the preconditioner, since heat goes down far
    /// more easily than across.</summary>
    private static double[] Solve(double[] xs, double[] ys, (double Thick, char Kind)[] stack, IReadOnlyList<BarDie> dies, int heated, double dieK)
    {
        int nx = xs.Length - 1, ny = ys.Length - 1, nz = stack.Length, layer = nx * ny, all = layer * nz;
        double Dx(int i) => xs[i + 1] - xs[i];
        double Dy(int j) => ys[j + 1] - ys[j];
        bool On(double x, double y, double w, double h, int i, int j) => Math.Abs((xs[i] + xs[i + 1]) / 2 - x) < w / 2 && Math.Abs((ys[j] + ys[j + 1]) / 2 - y) < h / 2;
        var k = new double[all];
        for (int j = 0; j < ny; j++)
            for (int i = 0; i < nx; i++)
            {
                bool bar = dies.Any(d => d.Bars.Any(b => On(b.X, b.Y, b.W, b.H, i, j))), die = dies.Any(d => On(d.X, d.Y, d.Width, d.Height, i, j));
                for (int z = 0; z < nz; z++)
                    k[z * layer + j * nx + i] = stack[z].Kind switch { 'm' => FlangeThermal.CopperK, 'b' => bar ? FlangeThermal.CopperK : FlangeThermal.LaminateK, 'a' => die ? AttachK : 1e-3, _ => die ? dieK : 1e-3 };
            }
        // conductances to the next cell in x, y and up
        var (gx, gy, gz, d0) = (new double[all], new double[all], new double[all], new double[all]);
        for (int z = 0, c = 0; z < nz; z++)
            for (int j = 0; j < ny; j++)
                for (int i = 0; i < nx; i++, c++)
                {
                    double dx = Dx(i), dy = Dy(j), dz = stack[z].Thick;
                    if (i < nx - 1) { gx[c] = dy * dz / (dx / 2 / k[c] + Dx(i + 1) / 2 / k[c + 1]); d0[c] += gx[c]; d0[c + 1] += gx[c]; }
                    if (j < ny - 1) { gy[c] = dx * dz / (dy / 2 / k[c] + Dy(j + 1) / 2 / k[c + nx]); d0[c] += gy[c]; d0[c + nx] += gy[c]; }
                    if (z < nz - 1) { gz[c] = dx * dy / (dz / 2 / k[c] + stack[z + 1].Thick / 2 / k[c + layer]); d0[c] += gz[c]; d0[c + layer] += gz[c]; }
                    if (z == 0) d0[c] += dx * dy * k[c] / (dz / 2);
                }
        var (x0, r, p, q, s) = (new double[all], new double[all], new double[all], new double[all], new double[all]);
        var strip = dies[heated];
        double area = 0;
        for (int pass = 0; pass < 2; pass++)
            for (int j = 0, c = (nz - 1) * layer; j < ny; j++)
                for (int i = 0; i < nx; i++, c++)
                    if (On(strip.X, strip.Y, strip.HeatW, strip.HeatH, i, j)) { if (pass == 0) area += Dx(i) * Dy(j); else r[c] = Dx(i) * Dy(j) / area; }
        // each column's elimination, kept
        var (piv, low) = (new double[all], new double[all]);
        for (int c = 0; c < all; c++) { low[c] = c < layer ? 0 : gz[c - layer] / piv[c - layer]; piv[c] = d0[c] - (c < layer ? 0 : low[c] * gz[c - layer]); }
        void Columns()
        {
            for (int c = 0; c < all; c++) s[c] = r[c] + (c < layer ? 0 : low[c] * s[c - layer]);
            for (int c = all - 1; c >= 0; c--) s[c] = (s[c] + (c < all - layer ? gz[c] * s[c + layer] : 0)) / piv[c];
        }
        Columns();
        Array.Copy(s, p, all);
        double rs = 0, first;
        for (int c = 0; c < all; c++) rs += r[c] * s[c];
        first = rs;
        for (int it = 0; it < 4000 && rs > 1e-12 * first; it++)
        {
            for (int c = 0; c < all; c++) q[c] = d0[c] * p[c];
            for (int c = 0; c < all; c++)
            {
                if (gx[c] > 0) { q[c] -= gx[c] * p[c + 1]; q[c + 1] -= gx[c] * p[c]; }
                if (gy[c] > 0) { q[c] -= gy[c] * p[c + nx]; q[c + nx] -= gy[c] * p[c]; }
                if (gz[c] > 0) { q[c] -= gz[c] * p[c + layer]; q[c + layer] -= gz[c] * p[c]; }
            }
            double pq = 0;
            for (int c = 0; c < all; c++) pq += p[c] * q[c];
            double a = rs / pq, now = 0;
            for (int c = 0; c < all; c++) { x0[c] += a * p[c]; r[c] -= a * q[c]; }
            Columns();
            for (int c = 0; c < all; c++) now += r[c] * s[c];
            double beta = now / rs;
            rs = now;
            for (int c = 0; c < all; c++) p[c] = s[c] + beta * p[c];
        }
        return x0;
    }
}
