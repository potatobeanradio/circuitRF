using System.Numerics;

namespace CircuitRF.PaDesign;

/// <summary>A two-port's chain matrix: [V1; I1] = [A B; C D] [V2; I2], port 1 towards the generator.</summary>
public readonly record struct Abcd(Complex A, Complex B, Complex C, Complex D)
{
    public static Abcd Identity => new(Complex.One, Complex.Zero, Complex.Zero, Complex.One);

    public static Abcd operator *(Abcd p, Abcd q) => new(
        p.A * q.A + p.B * q.C, p.A * q.B + p.B * q.D,
        p.C * q.A + p.D * q.C, p.C * q.B + p.D * q.D);

    public static Abcd Series(Complex z) => new(Complex.One, z, Complex.Zero, Complex.One);

    public static Abcd Shunt(Complex y) => new(Complex.One, Complex.Zero, y, Complex.One);

    /// <summary>An ideal transformer whose port-2 voltage is <paramref name="ratio"/> times its port-1 voltage.</summary>
    public static Abcd Transformer(double ratio) => new(1 / ratio, Complex.Zero, Complex.Zero, ratio);

    /// <summary>A uniform line of impedance <paramref name="z0"/> and electrical length <paramref name="radians"/>;
    /// a positive <paramref name="q"/> adds the attenuation βl/2Q.</summary>
    public static Abcd Line(double z0, double radians, double q = 0)
    {
        var g = new Complex(q > 0 ? radians / (2 * q) : 0, radians);
        var c = Complex.Cosh(g);
        var s = Complex.Sinh(g);
        return new(c, z0 * s, s / z0, c);
    }
}

public enum ElementKind
{
    /// <summary>A line: <see cref="Element.Z0"/>, <see cref="Element.Degrees"/> at <see cref="Element.AtFrequency"/>, optional Q.</summary>
    Line,
    /// <summary>A series R, L, C branch in the signal path. A zero C means no capacitor.</summary>
    Series,
    /// <summary>A series R, L, C branch from the path to ground. A zero C means no capacitor.</summary>
    Shunt,
    /// <summary>An ideal transformer; the far side's voltage is <see cref="Element.Ratio"/> times the near side's.</summary>
    Transformer,
    /// <summary>A two-port given by its own chain matrix at each frequency (<see cref="Element.Matrix"/>): a phase-4 device
    /// side, whose parts (Cds, wire arrays, Cshunt and the baseband network, the lead, bias feeds) no single branch describes.</summary>
    Custom,
}

/// <summary>One ideal element of a path. Values are base SI; a line's length is given in degrees at a frequency.</summary>
public sealed record Element
{
    public ElementKind Kind { get; init; }
    public double Z0 { get; init; }
    public double Degrees { get; init; }
    /// <summary>The frequency the line's <see cref="Degrees"/> hold at. Zero means the problem's centre.</summary>
    public double AtFrequency { get; init; }
    public double Q { get; init; }
    public double R { get; init; }
    public double L { get; init; }
    public double C { get; init; }
    public double Ratio { get; init; } = 1;
    /// <summary>A <see cref="ElementKind.Custom"/> element's chain matrix at a frequency in hertz.</summary>
    public Func<double, Abcd>? Matrix { get; init; }
    /// <summary>What a <see cref="ElementKind.Custom"/> element is, for a table or a message.</summary>
    public string Label { get; init; } = "";

    public static Element Line(double z0, double degrees, double atFrequency = 0, double q = 0)
        => new() { Kind = ElementKind.Line, Z0 = z0, Degrees = degrees, AtFrequency = atFrequency, Q = q };

    public static Element SeriesBranch(double r = 0, double l = 0, double c = 0) => new() { Kind = ElementKind.Series, R = r, L = l, C = c };

    public static Element ShuntBranch(double r = 0, double l = 0, double c = 0) => new() { Kind = ElementKind.Shunt, R = r, L = l, C = c };

    public static Element IdealTransformer(double ratio) => new() { Kind = ElementKind.Transformer, Ratio = ratio };

    public static Element Custom(string label, Func<double, Abcd> matrix) => new() { Kind = ElementKind.Custom, Label = label, Matrix = matrix };

    /// <summary>The element's chain matrix at <paramref name="f"/>, with <paramref name="centre"/> standing in for an unset line frequency.</summary>
    public Abcd At(double f, double centre) => Kind switch
    {
        ElementKind.Line => Abcd.Line(Z0, Degrees * Math.PI / 180 * f / (AtFrequency > 0 ? AtFrequency : centre), Q),
        ElementKind.Series => Abcd.Series(Branch(f)),
        ElementKind.Shunt => Abcd.Shunt(1 / Branch(f)),
        ElementKind.Transformer => Abcd.Transformer(Ratio),
        ElementKind.Custom => Matrix?.Invoke(f) ?? Abcd.Identity,
        _ => Abcd.Identity,
    };

    private Complex Branch(double f)
    {
        double w = 2 * Math.PI * f;
        double x = w * L - (C > 0 ? 1 / (w * C) : 0);
        return new Complex(R, x);
    }

    public static Abcd Chain(IEnumerable<Element> elements, double f, double centre)
    {
        var m = Abcd.Identity;
        foreach (var e in elements) m *= e.At(f, centre);
        return m;
    }
}

/// <summary>The impedance a load chain ends in: R + j(X + slope·(f/f0 − 1)). A slope is a reactance that moves with
/// frequency, as an ordinary series resonance does when it is positive (§6.6).</summary>
public sealed record Termination(double R, double X = 0, double XSlope = 0)
{
    public Complex At(double f, double centre) => new(R, X + XSlope * (f / centre - 1));
}

/// <summary>The network at one frequency, load included: the impedance matrix at the current generators, and the
/// voltage across the termination per unit generator current. Output power is ½·|T·I|²·<see cref="LoadConductance"/>.</summary>
public sealed record NetworkPoint(Complex[,] Z, Complex[] T, double LoadConductance)
{
    public int Ports => T.Length;
}

/// <summary>An N-port network at the generators, terminated in its load, at any frequency.</summary>
public interface INetwork
{
    int Ports { get; }
    NetworkPoint At(double f);
}

/// <summary>N paths, each a chain of elements from one generator to a common node, and a load chain from that node to
/// a termination. This covers the two-way family, its phase branch, transforming peaking paths and a matched node.</summary>
public sealed class StarNetwork : INetwork
{
    public StarNetwork(IReadOnlyList<IReadOnlyList<Element>> paths, IReadOnlyList<Element> loadChain, Termination termination, double centre)
    {
        if (paths.Count == 0) throw new ArgumentException("A network needs at least one path.", nameof(paths));
        Paths = paths;
        LoadChain = loadChain;
        Termination = termination;
        Centre = centre;
    }

    public IReadOnlyList<IReadOnlyList<Element>> Paths { get; }
    public IReadOnlyList<Element> LoadChain { get; }
    public Termination Termination { get; }
    public double Centre { get; }
    public int Ports => Paths.Count;

    /// <summary>Solved as one linear system in the node voltage, each path's current into the node and the termination
    /// voltage, so a path whose D term is zero (a quarter-wave line at its own frequency) needs no special case.</summary>
    public NetworkPoint At(double f)
    {
        int n = Paths.Count, m = n + 2;
        var p = new Abcd[n];
        for (int i = 0; i < n; i++) p[i] = Element.Chain(Paths[i], f, Centre);
        var l = Element.Chain(LoadChain, f, Centre);
        var yt = 1 / Termination.At(f, Centre);

        var a = new Complex[m, m];
        for (int i = 0; i < n; i++) { a[i, 0] = p[i].C; a[i, 1 + i] = p[i].D; }
        a[n, 0] = 1; a[n, m - 1] = -(l.A + l.B * yt);
        for (int i = 0; i < n; i++) a[n + 1, 1 + i] = 1;
        a[n + 1, m - 1] = -(l.C + l.D * yt);

        var lu = new ComplexLu(a);
        var z = new Complex[n, n];
        var t = new Complex[n];
        var rhs = new Complex[m];
        for (int k = 0; k < n; k++)
        {
            Array.Clear(rhs);
            rhs[k] = 1;
            var u = lu.Solve(rhs);
            for (int i = 0; i < n; i++) z[i, k] = p[i].A * u[0] + p[i].B * u[1 + i];
            t[k] = u[m - 1];
        }
        return new NetworkPoint(z, t, yt.Real);
    }
}

/// <summary>A network given as its impedance matrix and load transfer at listed frequencies, interpolated linearly
/// between them. For networks no element list describes, and for closed forms (§6.1).</summary>
public sealed class TabulatedNetwork : INetwork
{
    private readonly double[] _f;
    private readonly NetworkPoint[] _points;

    public TabulatedNetwork(IReadOnlyList<double> frequencies, IReadOnlyList<NetworkPoint> points)
    {
        if (frequencies.Count == 0 || frequencies.Count != points.Count) throw new ArgumentException("One point per frequency is needed.");
        _f = [.. frequencies];
        _points = [.. points];
    }

    public int Ports => _points[0].Ports;

    public NetworkPoint At(double f)
    {
        if (_f.Length == 1 || f <= _f[0]) return _points[0];
        if (f >= _f[^1]) return _points[^1];
        int j = Array.BinarySearch(_f, f);
        if (j >= 0) return _points[j];
        j = ~j;
        double w = (f - _f[j - 1]) / (_f[j] - _f[j - 1]);
        var a = _points[j - 1];
        var b = _points[j];
        int n = a.Ports;
        var z = new Complex[n, n];
        var t = new Complex[n];
        for (int i = 0; i < n; i++)
        {
            t[i] = a.T[i] + w * (b.T[i] - a.T[i]);
            for (int k = 0; k < n; k++) z[i, k] = a.Z[i, k] + w * (b.Z[i, k] - a.Z[i, k]);
        }
        return new NetworkPoint(z, t, a.LoadConductance + w * (b.LoadConductance - a.LoadConductance));
    }
}

/// <summary>Dense complex LU with partial pivoting, for the few-unknown systems here.</summary>
internal sealed class ComplexLu
{
    private readonly Complex[,] _a;
    private readonly int[] _piv;

    public ComplexLu(Complex[,] a)
    {
        int n = a.GetLength(0);
        _a = (Complex[,])a.Clone();
        _piv = new int[n];
        for (int i = 0; i < n; i++) _piv[i] = i;
        for (int k = 0; k < n; k++)
        {
            int best = k;
            double big = _a[k, k].Magnitude;
            for (int i = k + 1; i < n; i++)
                if (_a[i, k].Magnitude > big) { big = _a[i, k].Magnitude; best = i; }
            if (big == 0) throw new InvalidOperationException("The network is singular at this frequency.");
            if (best != k)
            {
                for (int j = 0; j < n; j++) (_a[k, j], _a[best, j]) = (_a[best, j], _a[k, j]);
                (_piv[k], _piv[best]) = (_piv[best], _piv[k]);
            }
            for (int i = k + 1; i < n; i++)
            {
                var f = _a[i, k] / _a[k, k];
                _a[i, k] = f;
                for (int j = k + 1; j < n; j++) _a[i, j] -= f * _a[k, j];
            }
        }
    }

    public Complex[] Solve(Complex[] b)
    {
        int n = _piv.Length;
        var x = new Complex[n];
        for (int i = 0; i < n; i++) x[i] = b[_piv[i]];
        for (int i = 0; i < n; i++)
            for (int j = 0; j < i; j++) x[i] -= _a[i, j] * x[j];
        for (int i = n - 1; i >= 0; i--)
        {
            for (int j = i + 1; j < n; j++) x[i] -= _a[i, j] * x[j];
            x[i] /= _a[i, i];
        }
        return x;
    }
}
