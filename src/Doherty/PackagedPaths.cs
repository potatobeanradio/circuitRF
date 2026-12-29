using System.Globalization;
using System.Numerics;
using System.Text.Json.Nodes;

namespace CircuitRF.Doherty;

/// <summary>The port numbers (0-based) of the product's S-parameter bench (<see cref="PackagedPlacement.PathBench"/>):
/// each device's product input and output pin, and its dies' gate and drain pads.</summary>
public sealed record PackagedPorts(int[] In, int[] Out, int[][] GatePads, int[][] DrainPads, int Count);

/// <summary>
/// The packaged product as the evaluator sees it (DOH-13): each device's gate path (product input pin to its dies' gate
/// pads, joined) and drain path (its dies' drain pads, joined, to the product output pin), as chain matrices over
/// frequency read from circuitRF's S-parameters of the product with the dies taken out. The board line, the lead and the
/// wires are then exactly what HB of the placed product sees; the coupling between paths is left out (each path is
/// reduced with the other ports shorted).
/// </summary>
public sealed record PackagedPaths(double[] F, Abcd[][] Gate, Abcd[][] Drain)
{
    /// <summary>How much of each device's first output line is on the product's own board already, degrees at the centre: the drain path holds it,
    /// so the network's line goes on from there.</summary>
    public IReadOnlyList<double> OnProduct { get; init; } = [];

    /// <summary>The elements after a path's device side, the first line shorter by what the product's board holds of it.</summary>
    public static IReadOnlyList<Element> Rest(IEnumerable<Element> after, double onProduct)
    {
        var e = after.ToList();
        if (onProduct > 0 && e.Count > 0 && e[0].Kind == ElementKind.Line) e[0] = e[0] with { Degrees = Math.Max(0.1, e[0].Degrees - onProduct) };
        return e;
    }

    /// <summary>Reduces the product's S-matrix at each frequency (ports referred to <paramref name="z0"/>) to the paths.</summary>
    public static PackagedPaths FromS(double[] f, IReadOnlyList<Complex[,]> s, PackagedPorts ports, double z0 = 50)
    {
        int nd = ports.In.Length;
        var gate = new Abcd[nd][];
        var drain = new Abcd[nd][];
        for (int k = 0; k < nd; k++) { gate[k] = new Abcd[f.Length]; drain[k] = new Abcd[f.Length]; }
        for (int i = 0; i < f.Length; i++)
        {
            var y = Y(s[i], z0);
            for (int k = 0; k < nd; k++)
            {
                gate[k][i] = Reduce(y, [ports.In[k]], ports.GatePads[k]);
                drain[k][i] = Reduce(y, ports.DrainPads[k], [ports.Out[k]]);
            }
        }
        return new PackagedPaths(f, gate, drain);
    }

    /// <summary>Y = (I − S)(I + S)⁻¹ / z0.</summary>
    private static Complex[,] Y(Complex[,] s, double z0)
    {
        int n = s.GetLength(0);
        var a = new Complex[n, n];
        var b = new Complex[n, n];
        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++)
            {
                Complex e = i == j ? 1 : 0;
                a[i, j] = e - s[i, j];
                b[i, j] = e + s[i, j];
            }
        var y = InputSource.Multiply(a, InputSource.Inverse(b));
        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++) y[i, j] /= z0;
        return y;
    }

    /// <summary>The two-port between port group <paramref name="one"/> and group <paramref name="two"/>, each group's ports
    /// joined (one voltage, the currents summed), every other port shorted; as a chain matrix from one to two.</summary>
    private static Abcd Reduce(Complex[,] y, int[] one, int[] two)
    {
        Complex Sum(int[] r, int[] c) { Complex v = 0; foreach (int i in r) foreach (int j in c) v += y[i, j]; return v; }
        Complex y11 = Sum(one, one), y12 = Sum(one, two), y21 = Sum(two, one), y22 = Sum(two, two);
        var det = y11 * y22 - y12 * y21;
        return new Abcd(-y22 / y21, -1 / y21, -det / y21, -y11 / y21);
    }

    /// <summary>The chain matrix of <paramref name="path"/> at <paramref name="f"/>, linear between samples, held at the ends.</summary>
    private Abcd At(Abcd[] path, double f)
    {
        if (f <= F[0]) return path[0];
        if (f >= F[^1]) return path[^1];
        int j = Array.FindIndex(F, x => x >= f);
        double w = (f - F[j - 1]) / (F[j] - F[j - 1]);
        Complex L(Complex a, Complex b) => a + w * (b - a);
        var (p, q) = (path[j - 1], path[j]);
        return new Abcd(L(p.A, q.A), L(p.B, q.B), L(p.C, q.C), L(p.D, q.D));
    }

    /// <summary>Device <paramref name="k"/>'s gate path, product input pin to the gate pads.</summary>
    public Element GateElement(int k) => Element.Custom("package gate path", f => At(Gate[k], f));

    /// <summary>Device <paramref name="k"/>'s drain path, drain pads to the product output pin.</summary>
    public Element DrainElement(int k) => Element.Custom("package drain path", f => At(Drain[k], f));

    /// <summary>The level-1 problem of <paramref name="d"/> in the packaged product: each output path's in-package part (the
    /// device side) becomes the device's Cds and the product's drain path, the lines after it unchanged. The inputs are
    /// left for <see cref="InputMatching.Match"/>, with <see cref="GateSegments"/> as the chain behind the match.</summary>
    public DohertyProblem Network(DohertyProblem p, OutputDesign d)
    {
        // joined in the package the two drain paths are one network, which the design states already, its wires as they were solved
        if (d.Joined) return p;
        if (p.Network is not StarNetwork star) throw new ArgumentException("The packaged product needs a network of element chains.");
        var paths = new List<IReadOnlyList<Element>>();
        for (int k = 0; k < star.Paths.Count; k++)
        {
            var path = star.Paths[k];
            var o = k == 0 ? d.Main : d.Peaking;
            if (path.Count == 0 || path[0].Kind != ElementKind.Custom) throw new ArgumentException("The output path has no device side to replace.");
            paths.Add([Element.ShuntBranch(c: o.Cds), DrainElement(k), .. Rest(path.Skip(1), k < OnProduct.Count ? OnProduct[k] : 0)]);
        }
        return p with { Network = new StarNetwork(paths, star.LoadChain, star.Termination, star.Centre) };
    }

    /// <summary>The chain from each input match to its gate: the product's gate path.</summary>
    public IReadOnlyList<IReadOnlyList<Element>> GateSegments => [.. Enumerable.Range(0, Gate.Length).Select(k => (IReadOnlyList<Element>)[GateElement(k)])];

    public JsonObject ToJson()
    {
        static JsonArray Path(Abcd[] a) => new([.. a.SelectMany(m => new[] { m.A, m.B, m.C, m.D }).SelectMany(c => new[] { c.Real, c.Imaginary }).Select(v => (JsonNode)JsonValue.Create(v))]);
        return new JsonObject
        {
            ["f"] = new JsonArray([.. F.Select(v => (JsonNode)JsonValue.Create(v))]),
            ["gate"] = new JsonArray([.. Gate.Select(g => (JsonNode)Path(g))]),
            ["drain"] = new JsonArray([.. Drain.Select(g => (JsonNode)Path(g))]),
        };
    }

    public static PackagedPaths? FromJson(JsonNode? n)
    {
        if (n is not JsonObject o || o["f"] is not JsonArray fa || o["gate"] is not JsonArray ga || o["drain"] is not JsonArray da) return null;
        double[] f = [.. fa.Select(v => (double)v!)];
        static Abcd[] Path(JsonNode? p)
        {
            double[] v = [.. ((JsonArray)p!).Select(x => (double)x!)];
            var a = new Abcd[v.Length / 8];
            for (int i = 0; i < a.Length; i++)
            {
                Complex C(int j) => new(v[8 * i + 2 * j], v[8 * i + 2 * j + 1]);
                a[i] = new Abcd(C(0), C(1), C(2), C(3));
            }
            return a;
        }
        return new PackagedPaths(f, [.. ga.Select(Path)], [.. da.Select(Path)]);
    }

    /// <summary>|S21| in dB of device <paramref name="k"/>'s gate path at <paramref name="f"/>, both ends at 50 Ω: a readout.</summary>
    public double GateLossDb(int k, double f, double z0 = 50)
    {
        var m = At(Gate[k], f);
        var den = m.A + m.B / z0 + m.C * z0 + m.D;
        return 20 * Math.Log10((2 / den).Magnitude);
    }

    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"PackagedPaths({F.Length} points, {Gate.Length} devices)");
}
