using System.Globalization;
using System.Numerics;
using CircuitRF.Core.Elaboration;
using CircuitRF.Diagnostics;

namespace CircuitRF.Core.Devices;

/// <summary>One bump of a mounted part: the net it is on, and where it is. Metres; a null diameter is the part's own.</summary>
public sealed record MappedBump(string Net, double X, double Y, double? Diameter = null);

/// <summary>
/// The bumps of one mounted part as text: <c>RF:0,0;GND:-150,0;GND:150,0</c>, a net and a position in µm for each, with a diameter after them
/// where it is not the part's. Written so because it has to pass through a <c>.csch</c> and a <c>.cnl</c>, and because a hand can write it.
/// </summary>
public sealed record BumpMap(IReadOnlyList<MappedBump> Bumps)
{
    /// <summary>What a newly placed part carries: ground, signal, ground.</summary>
    public const string Default = "RF:0,0;GND:-150,0;GND:150,0";

    /// <summary>Its nets, in the order they are first named: the order of the part's pins.</summary>
    public IReadOnlyList<string> Nets { get; } = [.. Bumps.Select(b => b.Net).Distinct(StringComparer.Ordinal)];

    public static BumpMap? Parse(string? text, out string? wrong)
    {
        wrong = null;
        var found = new List<MappedBump>();
        foreach (string entry in (text ?? "").Trim().Trim('"').Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int colon = entry.LastIndexOf(':');
            string[] at = colon > 0 ? entry[(colon + 1)..].Split(',', StringSplitOptions.TrimEntries) : [];
            var n = new double[at.Length];
            if (at.Length is not (2 or 3) || at.Where((t, i) => !double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out n[i]) || !double.IsFinite(n[i])).Any()
                || at.Length == 3 && n[2] <= 0)
            {
                wrong = $"'{entry}' is not net:x,y";
                return null;
            }
            found.Add(new MappedBump(entry[..colon].Trim(), n[0] * 1e-6, n[1] * 1e-6, at.Length == 3 ? n[2] * 1e-6 : null));
        }
        if (found.Count == 0) wrong = "it lists no bumps";
        return found.Count == 0 ? null : new BumpMap(found);
    }

    /// <summary>The text <see cref="Parse"/> reads. A net's name keeps everything but what the text is made of.</summary>
    public override string ToString() => string.Join(';', Bumps.Select(b => string.Create(CultureInfo.InvariantCulture,
        $"{Clean(b.Net)}:{b.X * 1e6:0.###},{b.Y * 1e6:0.###}{(b.Diameter is { } d ? string.Create(CultureInfo.InvariantCulture, $",{d * 1e6:0.###}") : "")}")));

    public static string Clean(string net) => string.Concat(net.Select(c => c is ';' or '"' or '|' || char.IsWhiteSpace(c) || char.IsControl(c) ? '_' : c));
}

/// <summary>
/// <c>BUMPS</c> — every bump between a part mounted face down and what it stands on (docs/design/flip-chip.md §6.3): two pins for each net, the
/// part's and the other. What it adds to lines that end under the bumps' middles, R, L and C, from their real positions. No bump is called the
/// return: a ground net is one of the nets, and carries what its bumps carry.
/// </summary>
/// <remarks>
/// L is the partial inductance of short round rods with all their coupling, reduced to the nets, less the inductance of the strip each bump
/// stands in place of (<see cref="Displaced"/>). C is that of the rods to each other, over the length they face (<see cref="Reach"/>).
/// Those two are fitted to 3D solves; the rest is not.
/// </remarks>
public sealed class BumpsModel : ComponentModel, IReportsWarnings
{
    public const string TypeName = "BUMPS", MapParameter = "Map";

    private const double Mu0 = 4e-7 * Math.PI, Eps0 = 8.8541878128e-12;

    public BumpMap Map { get; }
    /// <summary>One bump: the diameter, height, metals and current its type states.</summary>
    public BumpGeometry Bump { get; }
    /// <summary>The width of the lines that end at the bumps, m.</summary>
    public double LineWidth { get; }
    /// <summary>The relative permittivity between the bumps.</summary>
    public double FillEr { get; }

    private readonly double[] _count;
    private readonly double[,] _l, _c;
    private readonly string? _outside;

    /// <param name="lineWidth">Null for a line as wide as the bump's pad, 1.1 diameters.</param>
    public BumpsModel(BumpMap map, BumpGeometry bump, double? lineWidth, double fillEr)
    {
        (Map, Bump, FillEr) = (map, bump with { Count = 1 }, fillEr);
        LineWidth = lineWidth ?? UsualLine * bump.Diameter;
        var net = map.Bumps.Select(b => map.Nets.TakeWhile(n => n != b.Net).Count()).ToArray();
        _count = [.. map.Nets.Select((_, k) => (double)net.Count(n => n == k))];
        _l = Inductances(net);
        _c = Capacitances(net);
        _outside = Outside();
    }

    public int NetCount => _count.Length;
    public override int PortCount => 2 * NetCount;
    public override ModelKind Kind => ModelKind.Linear;
    public override string[] TerminalNames => [.. Map.Nets.SelectMany(n => new[] { n, n + ".board" })];

    /// <summary>Henries between nets. Partial, so one alone means nothing: what a loop has is its signal's, less twice the mutual, plus its return's.</summary>
    public double Inductance(int a, int b) => _l[a, b];
    /// <summary>Farads between two nets, half of it at each end.</summary>
    public double Capacitance(int a, int b) => _c[a, b];

    private double Across(int bump) => Map.Bumps[bump].Diameter ?? Bump.Diameter;
    private double Apart(int a, int b) => Math.Sqrt(Math.Pow(Map.Bumps[a].X - Map.Bumps[b].X, 2) + Math.Pow(Map.Bumps[a].Y - Map.Bumps[b].Y, 2));

    private double[,] Inductances(int[] net)
    {
        int n = net.Length, m = NetCount;
        double h = Bump.Height;
        var l = new double[n, n];
        // Two rods a pitch apart have the tube's own form with the pitch for its radius.
        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++) l[i, j] = ViaFormulas.GroverTubeInductance(h, i == j ? Across(i) / 2 : Math.Max(Apart(i, j), (Across(i) + Across(j)) / 4));
        // The bumps of a net share its voltage: L of the nets = (Aᵀ L⁻¹ A)⁻¹.
        var g = Gather(Solve(l, Columns(net)), net);
        var nets = Solve(g, Identity(m));
        for (int k = 0; k < m; k++)
        {
            var mine = Enumerable.Range(0, n).Where(i => net[i] == k).ToList();
            nets[k, k] -= mine.Average(Displaced) / mine.Count;
        }
        return nets;
    }

    private double[,] Capacitances(int[] net)
    {
        int n = net.Length, m = NetCount;
        var c = new double[m, m];
        if (m < 2) return c;
        // Round rods as line charges. Only differences of potential count, so a last row makes the charges add to zero.
        double k = 2 * Math.PI * Eps0 * FillEr;
        var p = new double[n + 1, n + 1];
        for (int i = 0; i < n; i++)
        {
            for (int j = 0; j < n; j++) p[i, j] = i == j ? 0 : -Math.Log(Math.Max(2 * Apart(i, j) / Math.Sqrt(Across(i) * Across(j)), 2)) / k;
            p[i, n] = p[n, i] = 1 / k;
        }
        var q = Solve(p, Identity(n + 1));
        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++)
                if (net[i] != net[j]) c[net[i], net[j]] += Math.Max(0, -q[i, j]) * Reach(i, j);
        return c;
    }

    // ── Fitted to 3D solves of joints in a row, docs/design/flip-chip.md §6.3 ───────────────────────────────────────
    // h/d 0.35 to 1.8, pitch/d 1.33 to 3.5, line width/d 0.6 to 2. Perfect conductors scale, so ratios are all there is.
    private const double UsualLine = 1.1;
    private static readonly (double Low, double High) HeightRange = (0.35, 1.8), PitchRange = (1.33, 3.5), LineRange = (0.6, 2.0);

    /// <summary>Henries of the line that bump <paramref name="i"/> stands in place of.</summary>
    private double Displaced(int i)
    {
        double d = Across(i), w = LineWidth / d, near = Enumerable.Range(0, Map.Bumps.Count).Where(j => j != i).Select(j => Apart(i, j) / d).DefaultIfEmpty(double.PositiveInfinity).Min();
        return 1e-6 * d * (0.167 * Math.Pow(Bump.Height / d, 0.57) * Math.Exp(-1.08 * (w - UsualLine)) * (1 - 0.48 / near) + 0.10 * Math.Max(UsualLine - w, 0));
    }

    /// <summary>The length over which two bumps face each other: their height, more of it when they are close, and the edges of their pads and lines.</summary>
    private double Reach(int i, int j)
    {
        double d = (Across(i) + Across(j)) / 2, x = Math.Max(Apart(i, j) / d, 1.1);
        return Bump.Height * (0.75 + 0.19 / (x - 1)) + 0.42 * d * Math.Abs(LineWidth / d - UsualLine);
    }

    /// <summary>What is outside the solved range, or null.</summary>
    private string? Outside()
    {
        double d = Bump.Diameter, pitch = double.PositiveInfinity;
        for (int i = 0; i < Map.Bumps.Count; i++)
            for (int j = 0; j < i; j++) pitch = Math.Min(pitch, Apart(i, j) / d);
        var said = new List<string>();
        Check("height", Bump.Height / d, HeightRange);
        if (double.IsFinite(pitch)) Check("pitch", pitch, PitchRange);
        Check("line width", LineWidth / d, LineRange);
        return said.Count == 0 ? null : string.Join(", ", said);

        void Check(string what, double value, (double Low, double High) range)
        {
            if (value < range.Low * 0.98 || value > range.High * 1.02)
                said.Add(string.Create(CultureInfo.InvariantCulture, $"{what} {value:0.##} diameters (checked {range.Low:0.##} to {range.High:0.##})"));
        }
    }

    internal static Diagnostic BadMap(string part, string why) => Diagnostic.Create(
        "bumps.map", DiagnosticSeverity.Error, "{part}: Map: {why}.", ("part", part), ("why", why));

    private static Diagnostic WrongPins(string part, int nets, int connected) => Diagnostic.Create(
        "bumps.pins", DiagnosticSeverity.Error, "{part}: its map has {nets} nets, two pins each, and {connected} are connected.",
        ("part", part), ("nets", nets), ("connected", connected));

    /// <summary>What is wrong with a map, or null: bumps that overlap.</summary>
    public static string? Fault(BumpMap map, double diameter)
    {
        for (int i = 0; i < map.Bumps.Count; i++)
            for (int j = 0; j < i; j++)
            {
                var (a, b) = (map.Bumps[i], map.Bumps[j]);
                if (Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y)) < ((a.Diameter ?? diameter) + (b.Diameter ?? diameter)) / 2 * 0.999)
                    return string.Create(CultureInfo.InvariantCulture, $"the bumps of {b.Net} at {b.X * 1e6:0.###}, {b.Y * 1e6:0.###} µm and {a.Net} at {a.X * 1e6:0.###}, {a.Y * 1e6:0.###} µm overlap");
            }
        return null;
    }

    public override void Stamp(IMnaContext mna, ElaboratedComponent c, double omega)
    {
        if (c.Nodes.Length < PortCount)
            throw new InvalidOperationException(WrongPins(c.InstancePath, NetCount, c.Nodes.Length).Render());
        Path = c.InstancePath;
        int m = NetCount;
        var branch = new int[m];
        for (int k = 0; k < m; k++) branch[k] = mna.AddBranch();
        for (int k = 0; k < m; k++)
        {
            int a = c.Nodes[2 * k], b = c.Nodes[2 * k + 1];
            mna.AddBranchCurrent(branch[k], a, b);
            mna.AddConstraint(branch[k], a, Complex.One);
            mna.AddConstraint(branch[k], b, -Complex.One);
            for (int j = 0; j < m; j++)
                mna.AddBranchConstraint(branch[k], branch[j], -new Complex(k == j ? Resistance(k, omega / (2 * Math.PI)) : 0, omega * _l[k, j]));
            for (int j = 0; j < k; j++)
            {
                var half = new Complex(0, omega * _c[k, j] / 2);
                mna.AddAdmittance(a, c.Nodes[2 * j], half);
                mna.AddAdmittance(b, c.Nodes[2 * j + 1], half);
            }
        }
    }

    /// <summary>Ohms of a net's bumps in parallel.</summary>
    public double Resistance(int net, double freqHz)
        => 1 / Enumerable.Range(0, Map.Bumps.Count).Where(i => Map.Bumps[i].Net == Map.Nets[net]).Sum(i => 1 / Math.Max((Bump with { Diameter = Across(i) }).Resistance(freqHz), 1e-9));

    /// <summary>How many bumps a net has.</summary>
    public int Count(int net) => (int)_count[net];

    private string? Path { get; set; }
    private bool _said;

    public IReadOnlyList<(string Key, string Message)> DrainWarnings()
    {
        if (_said || _outside is null || Path is null) return [];
        _said = true;
        return [("bumps.range:" + Path, $"{Path}: its L and C are extrapolated: {_outside}.")];
    }

    // ── Small dense algebra ─────────────────────────────────────────────────────────────────────────────────────────
    private double[,] Columns(int[] net)
    {
        var a = new double[net.Length, NetCount];
        for (int i = 0; i < net.Length; i++) a[i, net[i]] = 1;
        return a;
    }

    private double[,] Gather(double[,] x, int[] net)
    {
        var g = new double[NetCount, NetCount];
        for (int i = 0; i < net.Length; i++)
            for (int k = 0; k < NetCount; k++) g[net[i], k] += x[i, k];
        return g;
    }

    private static double[,] Identity(int n)
    {
        var a = new double[n, n];
        for (int i = 0; i < n; i++) a[i, i] = 1;
        return a;
    }

    /// <summary>A⁻¹B by elimination with row exchanges; both are spent.</summary>
    private static double[,] Solve(double[,] a, double[,] b)
    {
        int n = a.GetLength(0), m = b.GetLength(1);
        for (int k = 0; k < n; k++)
        {
            int best = k;
            for (int i = k + 1; i < n; i++) if (Math.Abs(a[i, k]) > Math.Abs(a[best, k])) best = i;
            if (best != k)
            {
                for (int j = k; j < n; j++) (a[k, j], a[best, j]) = (a[best, j], a[k, j]);
                for (int j = 0; j < m; j++) (b[k, j], b[best, j]) = (b[best, j], b[k, j]);
            }
            for (int i = k + 1; i < n; i++)
            {
                double f = a[i, k] / a[k, k];
                if (f == 0) continue;
                for (int j = k; j < n; j++) a[i, j] -= f * a[k, j];
                for (int j = 0; j < m; j++) b[i, j] -= f * b[k, j];
            }
        }
        for (int j = 0; j < m; j++)
            for (int i = n - 1; i >= 0; i--)
            {
                double sum = b[i, j];
                for (int k = i + 1; k < n; k++) sum -= a[i, k] * b[k, j];
                b[i, j] = sum / a[i, i];
            }
        return b;
    }
}
