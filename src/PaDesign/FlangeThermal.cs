namespace CircuitRF.PaDesign;

/// <summary>A die's heated strip, m, in the flange's frame (its centre the origin), and the heat it makes, W.</summary>
public sealed record HeatStrip(double X, double Y, double Width, double Depth, double Watts);

/// <summary>What carries the heat from the dies to the heat sink, from the top down: die, die attach, flange, solder, heat sink. Metres and W/(m·K).
/// The defaults are typical values, assumed.</summary>
public sealed record FlangeStack
{
    /// <summary>The flange, seen from above.</summary>
    public required double X { get; init; }
    public required double Y { get; init; }
    public double FlangeThick { get; init; } = 1e-3;
    public double FlangeK { get; init; } = 393;
    public double SolderThick { get; init; } = 50e-6;
    public double SolderK { get; init; } = 58;
    /// <summary>From the solder down to where the heat sink's temperature is stated.</summary>
    public double SinkThick { get; init; } = 3e-3;
    public double SinkK { get; init; } = 393;
    /// <summary>How far the heat sink runs past the flange on every side; null for as far as the heat spreads.</summary>
    public double? SinkPast { get; init; }
    /// <summary>Whether heat also runs sideways below the solder. Not in a board, where it goes down the plated holes and the laminate between them holds it.</summary>
    public bool SinkSpreads { get; init; } = true;
    public double DieThick { get; init; } = 100e-6;
    public double AttachThick { get; init; } = 20e-6;
    public double AttachK { get; init; } = 57;
    /// <summary>The die's conductivity at a temperature, °C.</summary>
    public Func<double, double> DieK { get; init; } = FlangeThermal.SiliconCarbideK;
}

/// <summary>Temperatures with the heat sink at <paramref name="SinkC"/>, °C.</summary>
/// <param name="SolderC">The hottest point of the solder: its upper face, against the flange.</param>
/// <param name="FlangeC">The hottest point of the flange's top, under a die.</param>
/// <param name="DieC">Each die's hottest surface, heat spread evenly over its strip: a finger's own peak is above it.</param>
/// <param name="PadC">Each die's surface where its bond wires stand.</param>
/// <param name="BoardC">The heat sink's surface at its hottest just outside the flange, where the board begins.</param>
/// <param name="Along">The solder along the flange, in line with the dies: place, m, and °C.</param>
public sealed record FlangeTemperatures(double SinkC, double SolderC, double FlangeC, double[] DieC, double[] PadC, double BoardC, (double X, double C)[] Along);

/// <summary>
/// Steady heat flow from the dies on a package's flange into the heat sink it is soldered to. The temperature in a stack of rectangular layers
/// is a series of cosines over the flange, each decaying through the layers by itself; the heat sink is wider than the flange, which joins the
/// slow ones, so those are solved together. Sides and top lose nothing, and <b>the heat sink's temperature is that of a flat plane
/// <see cref="FlangeStack.SinkThick"/> below the solder</b>. The dies' layer covers the whole flange in the series; it is thin enough beside their
/// width that little heat leaves a die sideways.
/// </summary>
public sealed class FlangeThermal
{
    private const int Slow = 20, SlowY = 10, Fast = 320, FastY = 160, WideX = 160, WideY = 110;
    /// <summary>Where the board begins past the flange, m.</summary>
    private const double BoardPast = 1e-3;

    private readonly FlangeStack _s;
    private readonly IReadOnlyList<HeatStrip> _dies;
    private readonly double _padPast, _wx, _wy;
    private readonly double[,] _joined;      // the slow terms' temperature at the heat sink's surface for each one's flux
    private readonly double[,] _flux;
    private readonly double[,] _px, _py;     // each of the heat sink's terms in each of the flange's

    /// <param name="padPast">A bond pad's middle past the edge of the heated strip, m.</param>
    public FlangeThermal(FlangeStack stack, IReadOnlyList<HeatStrip> dies, double padPast = 0.12e-3)
    {
        (_s, _dies, _padPast) = (stack, dies, padPast);
        double past = stack.SinkPast ?? 4 * stack.SinkThick;
        (_wx, _wy) = (stack.X + 2 * past, stack.Y + 2 * past);
        (_px, _py) = (Shared(_wx, WideX, stack.X, Slow), Shared(_wy, WideY, stack.Y, SlowY));
        _flux = Flux(stack.X * stack.Y);
        const int n = Slow * SlowY;
        _joined = new double[n, n];
        for (int a = 0; a < WideX; a++)
        {
            var inner = new double[SlowY, SlowY];
            for (int b = 0; b < WideY; b++)
            {
                double d = SinkRise(a, b) * Twice(a) * Twice(b) / (_wx * _wy);
                for (int i = 0; i < SlowY; i++) for (int j = 0; j < SlowY; j++) inner[i, j] += d * _py[b, i] * _py[b, j];
            }
            for (int r = 0; r < n; r++)
                for (int c = 0; c < n; c++)
                    _joined[r, c] += Twice(r / SlowY) * Twice(r % SlowY) / (stack.X * stack.Y) * _px[a, r / SlowY] * _px[a, c / SlowY] * inner[r % SlowY, c % SlowY];
        }
    }

    /// <summary>A leadless package's lead frame on the board's ground: dies, attach, frame, solder, then the board under the pad with its underside held. Heat goes down
    /// that board in <paramref name="holes"/> plated holes, their copper taken as spread evenly under the pad, or in a copper coin.</summary>
    public static FlangeStack Leadless(double x, double y, double board, int holes, double drill, double wall, bool coin) => new()
    {
        X = x, Y = y, FlangeThick = FrameThick, FlangeK = FrameK, SinkThick = board, SinkPast = 0, SinkSpreads = coin,
        SinkK = coin ? CopperK : Math.Max(LaminateK, CopperK * holes * Math.PI * (drill - wall) * wall / (x * y)),
    };

    /// <summary>Assumed: the lead frame, m and W/(m·K), and copper's and a laminate's conductivity.</summary>
    public const double FrameThick = 0.508e-3, FrameK = 320, CopperK = 390, LaminateK = 0.5;

    /// <summary>4H silicon carbide's conductivity, W/(m·K): it falls as the die heats.</summary>
    public static double SiliconCarbideK(double tempC) => 383 * Math.Pow((tempC + 273.15) / 293.15, -1.5);

    /// <summary>Silicon's, W/(m·K).</summary>
    public static double SiliconK(double tempC) => 148 * Math.Pow((tempC + 273.15) / 300, -1.3);

    /// <summary>The temperatures with the heat sink held at <paramref name="sinkC"/>.</summary>
    public FlangeTemperatures At(double sinkC)
    {
        double k = _s.DieK(sinkC + 50);
        for (int i = 0; ; i++)
        {
            var (now, under) = Solve(sinkC, k);
            double next = _s.DieK(0.5 * (now.DieC.Max() + under));
            if (i == 20 || Math.Abs(next - k) < 1e-6 * k) return now;
            k = next;
        }
    }

    /// <summary>The highest heat sink temperature that keeps the solder within <paramref name="solderC"/>, °C.</summary>
    public double MostSink(double solderC)
    {
        // the rise hardly moves with the heat sink (the die's conductivity alone does), so this settles at once
        double sink = solderC;
        for (int i = 0; i < 20; i++)
        {
            double over = At(sink).SolderC - solderC;
            sink -= over;
            if (Math.Abs(over) < 1e-9) break;
        }
        return sink;
    }

    private (FlangeTemperatures Now, double UnderDie) Solve(double sinkC, double dieK)
    {
        double solder = _s.SolderThick / _s.SolderK, attach = _s.AttachThick / _s.AttachK;
        var (bottomT, solderT, flangeT, attachT, dieT) = (new double[Fast, FastY], new double[Fast, FastY], new double[Fast, FastY], new double[Fast, FastY], new double[Fast, FastY]);
        // through a layer, up: temperature and flux at its top from those at its bottom
        static (double T, double Q) Up(double t, double q, double g, double thick, double k)
        {
            double c = Math.Cosh(g * thick), s = Math.Sinh(g * thick);
            return (c * t + (g > 0 ? s / (k * g) : thick / k) * q, k * g * s * t + c * q);
        }
        ((double T, double Q) Solder, (double T, double Q) Flange, (double T, double Q) Attach, (double T, double Q) Die) Stack(double t, double q, double g)
        {
            var a = (t + solder * q, q);
            var b = Up(a.Item1, a.q, g, _s.FlangeThick, _s.FlangeK);
            var c = (T: b.T + attach * b.Q, b.Q);
            return (a, b, c, Up(c.T, c.Q, g, _s.DieThick, dieK));
        }
        var m = new double[Slow * SlowY, Slow * SlowY];
        var rhs = new double[Slow * SlowY];
        for (int r = 0; r < rhs.Length; r++)
        {
            double g = Gamma(r / SlowY, r % SlowY, _s.X, _s.Y), perT = Stack(1, 0, g).Die.Q, perQ = Stack(0, 1, g).Die.Q;
            for (int c = 0; c < rhs.Length; c++) m[r, c] = perT * _joined[r, c] + (r == c ? perQ : 0);
            rhs[r] = _flux[r / SlowY, r % SlowY];
        }
        double[] slow = TwoWay.SolveReal(m, rhs);
        for (int a = 0; a < Fast; a++)
            for (int b = 0; b < FastY; b++)
            {
                double g = Gamma(a, b, _s.X, _s.Y), t, q;
                if (a < Slow && b < SlowY)
                {
                    q = slow[a * SlowY + b];
                    t = 0;
                    for (int c = 0; c < slow.Length; c++) t += _joined[a * SlowY + b, c] * slow[c];
                }
                else
                {
                    // too short a ripple to reach past the flange's edge: each by itself
                    double z = _s.SinkSpreads ? Math.Tanh(g * _s.SinkThick) / (_s.SinkK * g) : _s.SinkThick / _s.SinkK;
                    q = _flux[a, b] / Stack(z, 1, g).Die.Q;
                    t = z * q;
                }
                var up = Stack(t, q, g);
                (bottomT[a, b], solderT[a, b], flangeT[a, b], attachT[a, b], dieT[a, b]) = (t, up.Solder.T, up.Flange.T, up.Attach.T, up.Die.T);
            }

        double Hottest(double[,] of, double[] xs, double[] ys, int na = Fast, int nb = FastY)
        {
            double most = double.NegativeInfinity;
            foreach (double v in Over(of, xs, ys, _s.X, _s.Y, na, nb)) most = Math.Max(most, v);
            return most;
        }
        // through the flange only the slow ripples are left
        const int nx = 3 * Slow, ny = 3 * SlowY;
        double line = _dies.MaxBy(d => d.Watts)!.Y;
        double[] along = Evaluator.Linspace(-_s.X / 2, _s.X / 2, 98);
        double top = Hottest(solderT, [.. along, .. _dies.Select(d => d.X)], [.. Evaluator.Linspace(-_s.Y / 2, _s.Y / 2, 42), line], nx, ny);
        var profile = Over(solderT, along, [line], _s.X, _s.Y, nx, ny);
        double[] die = [.. _dies.Select(d => sinkC + Hottest(dieT, [d.X], [d.Y]))],
                 pad = [.. _dies.Select(d => sinkC + Hottest(dieT, [d.X], [d.Y - d.Depth / 2 - _padPast, d.Y + d.Depth / 2 + _padPast]))];
        double flange = _dies.Max(d => Hottest(flangeT, [d.X], [d.Y])), under = _dies.Max(d => Hottest(attachT, [d.X], [d.Y]));
        return (new FlangeTemperatures(sinkC, sinkC + top, sinkC + flange, die, pad, sinkC + Board(slow), [.. along.Select((x, i) => (x, sinkC + profile[i, 0]))]), sinkC + under);
    }

    /// <summary>A series' value at every place of a grid.</summary>
    private static double[,] Over(double[,] of, double[] xs, double[] ys, double sizeX, double sizeY, int na, int nb)
    {
        var part = new double[na, ys.Length];
        for (int j = 0; j < ys.Length; j++)
            for (int b = 0; b < nb; b++)
            {
                double c = Cos(b, ys[j], sizeY);
                for (int a = 0; a < na; a++) part[a, j] += of[a, b] * c;
            }
        var v = new double[xs.Length, ys.Length];
        for (int i = 0; i < xs.Length; i++)
            for (int a = 0; a < na; a++)
            {
                double c = Cos(a, xs[i], sizeX);
                for (int j = 0; j < ys.Length; j++) v[i, j] += c * part[a, j];
            }
        return v;
    }

    /// <summary>The heat sink's surface past the flange, its hottest place on a rim round it.</summary>
    private double Board(double[] slow)
    {
        double hx = Math.Min(_s.X / 2 + BoardPast, _wx / 2), hy = Math.Min(_s.Y / 2 + BoardPast, _wy / 2);
        var of = new double[WideX, WideY];
        for (int a = 0; a < WideX; a++)
            for (int j = 0; j < SlowY; j++)
            {
                double q = 0;
                for (int i = 0; i < Slow; i++) q += _px[a, i] * slow[i * SlowY + j];
                for (int b = 0; b < WideY; b++) of[a, b] += q * _py[b, j];
            }
        for (int a = 0; a < WideX; a++) for (int b = 0; b < WideY; b++) of[a, b] *= SinkRise(a, b) * Twice(a) * Twice(b) / (_wx * _wy);
        double Side(double[] xs, double[] ys) { double most = 0; foreach (double v in Over(of, xs, ys, _wx, _wy, WideX, WideY)) most = Math.Max(most, v); return most; }
        return Math.Max(Side(Evaluator.Linspace(-hx, hx, 39), [-hy, hy]), Side([-hx, hx], Evaluator.Linspace(-hy, hy, 17)));
    }

    /// <summary>The dies' heat as a series over the flange, W/m².</summary>
    private double[,] Flux(double area)
    {
        static double Sinc(double x) => x == 0 ? 1 : Math.Sin(x) / x;
        var q = new double[Fast, FastY];
        foreach (var d in _dies)
            for (int a = 0; a < Fast; a++)
            {
                double x = d.Watts / area * Twice(a) * Cos(a, d.X, _s.X) * Sinc(a * Math.PI * d.Width / (2 * _s.X));
                for (int b = 0; b < FastY; b++) q[a, b] += x * Twice(b) * Cos(b, d.Y, _s.Y) * Sinc(b * Math.PI * d.Depth / (2 * _s.Y));
            }
        return q;
    }

    private double SinkRise(int a, int b) => _s.SinkSpreads && Gamma(a, b, _wx, _wy) is var g && g > 0 ? Math.Tanh(g * _s.SinkThick) / (_s.SinkK * g) : _s.SinkThick / _s.SinkK;
    private static double Twice(int i) => i == 0 ? 1 : 2;
    private static double Gamma(int a, int b, double x, double y) => Math.PI * Math.Sqrt(a * a / (x * x) + b * b / (y * y));
    private static double Cos(int i, double at, double size) => Math.Cos(i * Math.PI * (at / size + 0.5));

    /// <summary>∫ over the flange of a wide term times a flange term: both cosines, about the same centre.</summary>
    private static double[,] Shared(double wide, int nw, double size, int ns)
    {
        static double Part(double k, double phase, double half) => Math.Abs(k * half) < 1e-9 ? 2 * half * Math.Cos(phase) : 2 * Math.Cos(phase) * Math.Sin(k * half) / k;
        var p = new double[nw, ns];
        for (int a = 0; a < nw; a++)
            for (int b = 0; b < ns; b++)
            {
                double u = a * Math.PI / wide, v = b * Math.PI / size, pu = a * Math.PI / 2, pv = b * Math.PI / 2;
                p[a, b] = 0.5 * (Part(u - v, pu - pv, size / 2) + Part(u + v, pu + pv, size / 2));
            }
        return p;
    }
}
