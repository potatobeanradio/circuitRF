using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace CircuitRF.PaDesign;

/// <summary>A straight microstrip line as it is cut, m.</summary>
public readonly record struct Strip(double Width, double Length);

/// <summary>What the amplifier's board is cut from: each device's output lines from its drain lead to the node, the lines after the node, and each gate's
/// match from its lead back to 50 Ω. A single path has its output line in <see cref="Main"/> and <see cref="Common"/>, one of everything else and no splitter. The first line of each output path and each gate line start on the packaged product (<see cref="PackagedSpec.LineLength"/>).</summary>
public sealed record BoardSpec
{
    public required IReadOnlyList<Strip> Main { get; init; }
    public required IReadOnlyList<Strip> Peaking { get; init; }
    public required IReadOnlyList<Strip> Common { get; init; }
    /// <summary>Each gate's match, main then peaking: a 50 Ω line from the wide line under the lead to where the impedance is lowest and real, and the
    /// quarter-wave line from there to 50 Ω.</summary>
    public required IReadOnlyList<Strip> Runs { get; init; }
    public required IReadOnlyList<Strip> Gates { get; init; }
    /// <summary>With capacitors, each gate's match is one 50 Ω line (<see cref="Runs"/>) between two to ground, F: main then peaking, the gate's end first.
    /// Then there are no <see cref="Gates"/> or <see cref="Outs"/>, the lines' own lengths set the lag, and
    /// <see cref="LagDeg"/> is only what a trim adds to it.</summary>
    public IReadOnlyList<(double Gate, double Splitter)> Caps { get; init; } = [];
    /// <summary>The bias lines are cut where their capacitors stand, so the circuit has the line between them; off, all stand at the line's start.</summary>
    public bool Tapped { get; init; }
    /// <summary>How much further on one path's splitter capacitor may stand than the other's, m: the line before it delays that path.</summary>
    public double Apart { get; init; } = 4e-3;
    /// <summary>What the gates' lines show on the board, main then peaking, where the input is too long in lines and no pair of capacitors matches it within
    /// the limit; empty otherwise.</summary>
    public IReadOnlyList<System.Numerics.Complex> Unmatched { get; init; } = [];
    /// <summary>What such a match was asked for beside the loads: the peaking gate's power over the main's, and its lag in degrees.</summary>
    public (double Power, double LagDeg) Asked { get; init; }
    /// <summary>Two capacitors to ground, F each, one either side of the last line after the node, at its 50 Ω end; 0 for none.</summary>
    public double OutputShunt { get; init; }
    /// <summary>The longest the board may be either side of the package's centre, m; 0 for no limit.</summary>
    public double MostInput { get; init; }
    public double MostOutput { get; init; }
    /// <summary>The output lines meet on the peaking device's axis, not the main's.</summary>
    public bool NodeAtPeaking { get; init; }
    /// <summary>How much longer the peaking input is than the main's between the splitter and the matches, degrees; negative, the main's.</summary>
    public required double LagDeg { get; init; }
    /// <summary>Width of a 50 Ω line, and what a degree of one is long.</summary>
    public required double Fifty { get; init; }
    public required double PerDegree { get; init; }
    /// <summary>The splitter's quarter-wave arms, main then peaking, and the lines that bring its outputs back to 50 Ω (none for an even split).</summary>
    public required IReadOnlyList<Strip> Arms { get; init; }
    public IReadOnlyList<Strip> Outs { get; init; } = [];
    /// <summary>The line under each gate lead on the product, main then peaking, m wide.</summary>
    public required IReadOnlyList<double> GateWidths { get; init; }
    /// <summary>The board's chip capacitors have their own resistance and inductance, and the ones that only pass or short RF are chosen to be in series resonance at the centre.</summary>
    public bool RealChips { get; init; }
    public double OutputCap { get; init; } = 33e-12;
    /// <summary>Each gate's own DC block, main then peaking, F: small enough, it also takes out the inductance the lead shows. 0 is a short in band, as at the output.</summary>
    public (double Main, double Peaking) GateBlock { get; init; }
    /// <summary>The output's DC block where it is part of the match, F: it takes out inductance the drain lead shows. 0: a short at the centre.</summary>
    public double OutBlock { get; init; }
    public double Block(int k) => (k == 0 ? GateBlock.Main : GateBlock.Peaking) is > 0 and var c ? c : OutputCap;
    /// <summary>What a gate's own block adds in series at a frequency, Ω; 0 for one that is a short.</summary>
    public static double BlockX(double farads, bool chips, double hz) => !(farads > 0) ? 0 : (chips ? 2 * Math.PI * hz * PaBoard.Chip("0805").L : 0) - 1 / (2 * Math.PI * hz * farads);
    public double SupplyCap { get; init; } = 10e-6;
    public double SupplyBypass { get; init; } = 12e-12;
    /// <summary>Each drain's supply line where the package has no lead for it, main then peaking: from the start of the device's first output line out to its
    /// bypass. A quarter wave shows the drain nothing; a shorter one is a shunt inductance. One path may have two, one either side.</summary>
    public IReadOnlyList<Strip> DrainFeeds { get; init; } = [];
    /// <summary>The least length of one path's first line, m: its supply lines leave it, clear of the package and of a wider line after it.</summary>
    public double LeastFirst => Runs.Count == 1 && Tapped && DrainFeeds.Count > 0 ? DrainFeeds[0].Width + 0.4e-3 : 0;
    /// <summary>The gates' bias line, a quarter wave of thin line, and the bypass capacitor behind its resistor.</summary>
    public required Strip GateFeed { get; init; }
    public double GateShort { get; init; } = 12e-12;
    /// <summary>Between the line and that capacitor, Ω: the line turns it into a high impedance in band, and either side of the band it damps the gates.</summary>
    public double GateDamp { get; init; } = 2;
    /// <summary>What steadies each gate, main then peaking; none, a whole <see cref="GateFeed"/> and <see cref="GateDamp"/> on each.</summary>
    public IReadOnlyList<GateDamper> Dampers { get; init; } = [];
    /// <summary>The band's centre, Hz: the inductors' loss is worked out there.</summary>
    public double Centre { get; init; }
    public GateDamper Damper(int k) => k < Dampers.Count ? Dampers[k] : new(1, GateDamp, 0, 0, 0);
}

/// <summary>What steadies one gate on the board: its bias line, as a part of <see cref="BoardSpec.GateFeed"/>'s length, the resistor behind that, Ω, and in
/// its input line, where <paramref name="R"/> is above zero, a resistor that an inductor and a capacitor in series carry the band past.</summary>
public readonly record struct GateDamper(double Feed, double FeedR, double R, double L, double C)
{
    /// <summary>What a chip inductor of this size loses at a frequency, Ω.</summary>
    public static double Loss(double l, double f) => 2 * Math.PI * f * l / 60;

    /// <summary>The impedance it puts in the line, with <paramref name="lines"/> H of line in series with the inductor and the capacitor.</summary>
    public System.Numerics.Complex Series(double f, double lines = 0)
    {
        if (!(R > 0)) return 0;
        double w = 2 * Math.PI * f;
        return 1 / (1 / R + 1 / new System.Numerics.Complex(Loss(L, f), w * (L + lines) - (C > 0 ? 1 / (w * C) : 0)));
    }

    /// <summary>This one with its inductor and capacitor, one of them or both worked out where they are 0: from values as they are sold, so that with <paramref name="lines"/> H of line
    /// they resonate at <paramref name="centre"/>, Hz.</summary>
    public GateDamper At(double centre, double lines, double l, double c)
    {
        if (!(R > 0)) return this with { L = l, C = c };
        // a coil of 110 Ω at the centre: a good part is sold for it at 1 to 6 GHz, and the capacitor is not yet too small to buy
        if (!(l > 0)) l = Sold(c > 0 ? 1 / (Math.Pow(2 * Math.PI * centre, 2) * c) - lines : 110 / (2 * Math.PI * centre));
        return this with { L = l, C = c > 0 ? c : Sold(1 / (Math.Pow(2 * Math.PI * centre, 2) * (l + lines))) };
    }

    private static readonly double[] E24 = [1, 1.1, 1.2, 1.3, 1.5, 1.6, 1.8, 2, 2.2, 2.4, 2.7, 3, 3.3, 3.6, 3.9, 4.3, 4.7, 5.1, 5.6, 6.2, 6.8, 7.5, 8.2, 9.1, 10];
    private static double Sold(double v)
    {
        if (!(v > 0)) return 0;
        double of = Math.Pow(10, Math.Floor(Math.Log10(v)));
        return of * E24.MinBy(e => Math.Abs(Math.Log(v / of / e)));
    }

    /// <summary>Where the inductor and the capacitor resonate, and so carry the signal past the resistor, Hz.</summary>
    public double Resonance(double lines) => 1 / (2 * Math.PI * Math.Sqrt((L + lines) * C));
}

/// <summary>How far a board reaches from the package's centre, toward its input and its output, and how wide it is, m.</summary>
public readonly record struct BoardSize(double Input, double Output, double Width);

/// <summary>The damped least squares the board's trim is solved with: its variables are factors near one, each step of the Jacobian a simulation.</summary>
public static class TwoWayFit
{
    public static double Solve(Func<double[], double[]> f, double[] x, double[] lo, double[] hi) => TwoWay.DampedLeastSquares(f, x, lo, hi, 6, 5e-3, 4);

    /// <summary>The damped step from residuals and their slopes, one row per variable; null where it has none.</summary>
    public static double[]? Step(double[][] slope, double[] miss, double damping)
    {
        int n = slope.Length;
        var a = new double[n, n + 1];
        for (int i = 0; i < n; i++)
        {
            for (int j = 0; j < n; j++) a[i, j] = slope[i].Zip(slope[j], (p, q) => p * q).Sum();
            a[i, i] += damping;
            a[i, n] = -slope[i].Zip(miss, (p, q) => p * q).Sum();
        }
        // symmetric and positive with any damping: no pivoting
        for (int c = 0; c < n; c++)
        {
            if (!(a[c, c] > 0)) return null;
            for (int r = 0; r < n; r++)
                if (r != c) { double m = a[r, c] / a[c, c]; for (int j = c; j <= n; j++) a[r, j] -= m * a[c, j]; }
        }
        return [.. Enumerable.Range(0, n).Select(i => a[i, n] / a[i, i])];
    }
}

/// <summary>
/// The amplifier on its board: the packaged product with its splitter, input matches, combiner, output line and bias parts, all in microstrip and chip
/// parts, as one cell with a schematic and a layout. The schematic is the circuit that is simulated and the layout is made from it, so there is one
/// board and not two. One device's lines run straight from its drain lead to the node on its own axis; the other's come across to the node from beside it.
/// </summary>
public static class PaBoard
{
    private const double Edge = 3e-3, Border = 7e-3;
    // beside a capacitor to ground: the line from it to the next part, and to the next corner
    private const double Stub = 1.4e-3, Turn = 2e-3;
    // the loss of a high-Q chip capacitor near 2 GHz, Ω: the output's pair carries amperes
    private const double ChipR = 0.07;

    /// <summary>A mounted chip capacitor's own resistance, Ω, and inductance, H, by size: typical figures, between its pads' centres on a board about 0.5 mm thick (assumed).</summary>
    internal static (double R, double L) Chip(string size) => size switch { "0402" => (0.07, 0.3e-9), "0603" => (ChipR, 0.4e-9), "0805" => (ChipR, 0.45e-9), _ => (0.01, 1e-9) };

    /// <summary>The inductance of a flat strip over the ground from one land's centre of a chip to the other's, as wide as the land, H: 0.46 nH for an 0603 at 0.5 mm, what a solved board has at the chip's port.</summary>
    internal static double Strip(string size, double height)
    {
        double u = size switch { "0402" => 0.55e-3, "0603" => 0.9e-3, "0805" => 1.35e-3, _ => 2.65e-3 } / height;
        return (u <= 1 ? 60 * Math.Log(8 / u + u / 4) : 120 * Math.PI / (u + 1.393 + 0.667 * Math.Log(u + 1.444))) / 299792458 * 2 * Half(size);
    }

    /// <summary>From a grounded capacitor's far land to its via, H: what two solved half boards have there beside the via's own (0603, 0.5 mm board).</summary>
    internal const double FarLand = 0.17e-9;
    /// <summary>A chip's land to the ground under it, F, what the same solves have at each end: beside the line it stands on, not in it.</summary>
    internal static double Land(string size) => size switch { "0402" => 0.05e-12, "0603" => 0.087e-12, "0805" => 0.126e-12, _ => 0.25e-12 };

    /// <summary>The DC block that is a short at the centre: a chip in series resonance with its own inductance.</summary>
    public static double Short(BoardSpec s) => s.RealChips ? Resonant(s.Centre, Chip("0805").L) : s.OutputCap;

    private const double ViaL = 0.1e-9 + FarLand;         // from a capacitor's far pad to the ground plane

    /// <summary>The capacitor that, with a chip's and its via's inductance, is <paramref name="farads"/> at the frequency.</summary>
    public static double Sold(double farads, double hz, string size = "0603")
    {
        double w = 2 * Math.PI * hz, l = Chip(size).L + ViaL;
        return farads / (1 + w * w * l * farads);
    }

    /// <summary>The capacitor in series resonance with a chip's own inductance, to a tenth of a picofarad.</summary>
    private static double Resonant(double hz, double l) => Math.Round(1e13 / (Math.Pow(2 * Math.PI * hz, 2) * l)) / 1e13;
    // a damper in a gate's line: the line either end that its branch leaves from, how far beside the line the branch runs, and the width of what joins them
    private const double Tap = 1e-3, Beside = 2.1e-3, Join = 0.8e-3;
    // the line from the gate's chip to the resistor: past what the chip's 0805 land covers of it, 0.1 mm clear, and as long again as the branch is wide, or the land lies on the branch
    private const double Lead = 0.45e-3 + 0.1e-3 + Join;

    /// <summary>How much of a gate's line its damper takes, m.</summary>
    private static double DamperLength(BoardSpec s, int k) => s.Damper(k).R > 0 ? 2 * Tap + 4 * Half("0603") : 0;

    /// <summary>What the lines that reach a damper's inductor and capacitor add to them, H. <paramref name="line"/> gives a line's impedance and effective
    /// permittivity from its width, m.</summary>
    public static double DamperLines(Func<double, (double Z, double Eeff)> line) { var (z, e) = line(Join); return z * Math.Sqrt(e) / 299792458 * 2 * (Beside + Join / 2); }

    /// <summary>A gate's load seen through its damper as the board draws it: the line before the resistor, the damper, the line after.</summary>
    public static System.Numerics.Complex ThroughDamper(BoardSpec s, int k, System.Numerics.Complex load, Func<double, (double Z, double Eeff)> line)
    {
        if (!(s.Damper(k).R > 0)) return load;
        var (z0, e) = line(s.Fifty);
        System.Numerics.Complex Along(System.Numerics.Complex z, double l)
        {
            var m = Abcd.Line(z0, 2 * Math.PI * s.Centre * l * Math.Sqrt(e) / 299792458);
            return (m.A * z + m.B) / (m.C * z + m.D);
        }
        return Along(Along(load, Lead) + s.Damper(k).Series(s.Centre, DamperLines(line)), DamperLength(s, k) - Lead - 2 * Half("0603"));
    }

    /// <summary>How far a gate this far from the board's axis stands from its splitter output, m.</summary>
    public static double Rise(double gate, double fifty) => Math.Abs(gate - Port(gate, fifty));

    /// <summary>How far each splitter output stands from the board's axis, m: as near as its resistor allows, or on the gate's own axis where the step between
    /// the two would be less than the two corners that make it.</summary>
    private static double Port(double gate, double fifty)
    {
        double near = Grid((2 * Half("0603") + Even(fifty)) / 2), step = Math.Abs(gate) - near;
        return step > 1e-6 && step < 1.1 * fifty ? Grid(Math.Abs(gate)) : near;
    }

    /// <summary>How far along the board two lines of these lengths go, each up its own way to its gate: the longer round by a detour, or straight where the
    /// two are close; the shorter always straight, starting that much nearer its gate. Null where they cannot.</summary>
    public static double? Across(double main, double peaking, double riseMain, double risePeaking, double width, double tallMain = Highest, double tallPeaking = Highest, double apart = 4e-3)
    {
        double[] left = [main - riseMain, peaking - risePeaking];
        double way = left.Max(), round = 2 * Turn + 2.25 * width, folded = Math.Max(left.Min(), round);
        // a detour shorter than its own corners is not one, and a path that is to wait stands further on instead of the other going round
        if (way - folded > 2.4 * width && !Waits(way - left.Min(), apart)) way = folded;
        return left.Min() >= Turn + 1.5 * width && way - left.Min() <= apart + 1e-9 && left.Max() - way <= 2 * (main - riseMain > peaking - risePeaking ? tallMain : tallPeaking) ? way : null;
    }

    /// <summary>Whether one path's capacitor stands further on than the other's to delay it, by a difference that is allowed.</summary>
    private static bool Waits(double by, double apart) => apart > 4e-3 && by <= apart + 1e-9;

    // the tallest detour that stays clear of the gate's bias line above it
    private const double Highest = 6e-3;
    // from a detour's edge to the middle of the gate supply's copper beyond it, and the least of a gate's bias line that runs beside the board's
    private const double BiasClear = 1.3e-3, BiasRun = 1.5e-3;

    /// <summary>The tallest detour a gate's line may take, m: its bias line has to reach over it.</summary>
    public static double Tallest(BoardSpec s, int k) => Math.Clamp(s.GateWidths[k] / 2 + s.GateFeed.Length * s.Damper(k).Feed - BiasRun - BiasClear - s.Fifty / 2, 0, Highest);

    /// <summary>How long the line between a gate's capacitors is with the trim's lag in it, m. The one that grows takes it all: these lines are often as
    /// short as can be drawn, and half of it off the other would leave no lag to be had.</summary>
    public static double Way(BoardSpec s, int k) => s.Runs[k].Length + Math.Max(0, (k == 0 ? -1 : 1) * s.LagDeg) * s.PerDegree;

    /// <summary>What keeps the lines between the capacitors from being drawn, mm, for a trim to stay away from: each path's shortfall on the way to its gate,
    /// and how much too tall the longer one's detour is.</summary>
    public static double[] Undrawable(BoardSpec s, double rise) => [.. Walls(s, rise).Select(v => Math.Max(0, v))];

    /// <summary>The same with a minus where there is room, so a trim can go along the edge of what can be drawn.</summary>
    public static double[] Walls(BoardSpec s, double rise)
    {
        if (s.Runs.Count == 1) return [(2 * Turn - Way(s, 0)) * 1e3];       // straight on, whatever its length
        double main = Way(s, 0) - rise, peaking = Way(s, 1) - rise;
        double least = Turn + 1.5 * s.Fifty + 0.2e-3, way = Math.Max(Math.Min(main, peaking), 2 * Turn + 2.25 * s.Fifty);
        return [(least - main) * 1e3, (least - peaking) * 1e3, Waits(Math.Abs(main - peaking), s.Apart) ? -1 : (Math.Max(main, peaking) - way - 2 * Tallest(s, main > peaking ? 0 : 1) + 0.4e-3) * 1e3];
    }

    /// <summary>How far the node is short of room for the line that comes across to it from the other device, mm: its first turn has to clear its own last line.</summary>
    public static double NodeShort(BoardSpec s) => Math.Max(0, NodeWall(s));

    /// <summary>The same with a minus where there is room.</summary>
    public static double NodeWall(BoardSpec s)
    {
        var (straight, beside) = s.NodeAtPeaking ? (s.Peaking, s.Main) : (s.Main, s.Peaking);
        if (beside.Count == 0) return -1;
        return (1.25 * beside[^1].Width - (straight.Sum(l => l.Length) - beside.Take(beside.Count - 1).Sum(l => l.Length))) * 1e3;
    }

    /// <summary>How long the input is from the package's edge to the connector with matches in lines, or with capacitors when their lines go
    /// <paramref name="way"/> along the board, m.</summary>
    public static double InputLength(BoardSpec s, double? way = null)
    {
        if (s.Runs.Count == 1) return 2 * Half("0805") + DamperLength(s, 0) + (way is { } w1 ? 2 * Stub + w1 : s.Runs[0].Length + s.Gates[0].Length) + Edge + 1e-3;
        double port = (2 * Half("0603") + s.Fifty) / 2, arm = s.Arms.Min(l => l.Length), stub = s.Arms.Max(l => l.Width) / 2 + 0.5e-3, block = 2 * Half("0805") + Math.Max(DamperLength(s, 0), DamperLength(s, 1)), end = 2 * stub + Edge + 1e-3;
        return way is { } w ? block + 2 * Stub + w + end + arm - 2 * Math.Min(8.5e-3, (arm + port - 5e-3) / 2) + port
            : block + Enumerable.Range(0, 2).Max(k => s.Runs[k].Length + s.Gates[k].Length) + 14e-3 + (s.Outs.Count > 0 ? s.Outs.Max(l => l.Length) : 0) + end + arm - 13e-3 + port;
    }

    /// <summary>How long the output is from the package's edge to the connector, m.</summary>
    public static double OutputLength(BoardSpec s) => (s.NodeAtPeaking ? s.Peaking : s.Main).Sum(l => l.Length) + s.Common.Sum(l => l.Length) + 2 * Half("0805") + Edge + 1e-3;

    /// <summary>The parts of the board in netlist lines, each with where its layout stands.</summary>
    private sealed class Artwork
    {
        public readonly StringBuilder Body = new();
        public readonly List<string> Place = [];
        public double Left, Right, Top, Bottom;
        /// <summary>Pieces of the lines' own copper, drawn a second time where parts meet at the side of a line and not at its end: what a layout is read by.</summary>
        public readonly List<(double X0, double Y0, double X1, double Y1)> Joins = [];
        public void Join(double x0, double y0, double x1, double y1) => Joins.Add((Math.Min(x0, x1), Math.Min(y0, y1), Math.Max(x0, x1), Math.Max(y0, y1)));

        public bool Chips { get; init; }

        public void Put(string line, string name, double x, double y, double turn, double far = 0)
        {
            (x, y) = (Grid(x), Grid(y));
            // the damper's is left as it is: its inductor is chosen with it
            if (Chips && !name.StartsWith("CD", StringComparison.Ordinal) && System.Text.RegularExpressions.Regex.Match(line, @"^C:(\S+ \S+ \S+) C=(\S+) Footprint=smt:(\w+)@N$") is { Success: true } c)
            {
                var (r, l) = Chip(c.Groups[3].Value);
                line = $"SRLC:{c.Groups[1].Value} R={Placement.N(r)} L={Placement.N(l + far)} C={c.Groups[2].Value} Footprint=smt:{c.Groups[3].Value}@N";
            }
            Body.AppendLine("  " + line);
            Place.Add(string.Create(CultureInfo.InvariantCulture, $"{name}={x * 1e3:0.####}mm,{y * 1e3:0.####}mm,{(turn % 360 + 360) % 360:0}"));
            Reach(x, y);
        }

        public void Reach(double x, double y) => (Left, Right, Top, Bottom) = (Math.Min(Left, x), Math.Max(Right, x), Math.Max(Top, y), Math.Min(Bottom, y));

        /// <summary>A line of one width through right-angle corners, from <paramref name="a"/> to <paramref name="z"/>: its runs are signed lengths,
        /// along x and y in turn. Returns its length on the centre line.</summary>
        public double Path(string name, string a, string z, double w, double x, double y, bool alongX, params double[] runs)
        {
            // each corner on the grid, so the last run still ends where it was sent
            (x, y) = (Grid(x), Grid(y));
            var (gx, gy) = (x, y);
            var (ex, ey) = (x, y);
            bool along = alongX;
            double[] whole = new double[runs.Length];
            for (int i = 0; i < runs.Length; i++, along = !along)
            {
                if (along) { ex += runs[i]; whole[i] = Grid(ex) - gx; gx = Grid(ex); }
                else { ey += runs[i]; whole[i] = Grid(ey) - gy; gy = Grid(ey); }
            }
            runs = whole;
            double total = 0;
            string at = a;
            for (int i = 0; i < runs.Length; i++, alongX = !alongX)
            {
                bool last = i == runs.Length - 1;
                double run = runs[i], sign = Math.Sign(run), before = i > 0 ? w / 2 : 0, after = last ? 0 : w / 2;
                double heading = alongX ? (sign > 0 ? 0 : 180) : sign > 0 ? 90 : 270, straight = Math.Abs(run) - before - after;
                (double dx, double dy) = alongX ? (sign, 0.0) : (0.0, sign);
                string next = last ? z : $"{name.ToLowerInvariant()}{i}a";
                Put($"MLIN:{name}{i + 1} {at} {next} W={Mm(w)} L={Mm(straight)}", $"{name}{i + 1}", x + dx * before, y + dy * before, heading);
                (x, y, at) = (x + dx * (Math.Abs(run)), y + dy * (Math.Abs(run)), next);
                total += Math.Abs(run);
                if (last) break;
                double to = !alongX ? (runs[i + 1] > 0 ? 0 : 180) : runs[i + 1] > 0 ? 90 : 270, turn = ((to - heading) % 360 + 540) % 360 - 180;
                next = $"{name.ToLowerInvariant()}{i}b";
                Put($"MMITER:{name}B{i + 1} {at} {next} W={Mm(w)} Angle={turn:0} deg M=0.5", $"{name}B{i + 1}", x - dx * w / 2, y - dy * w / 2, heading);
                at = next;
            }
            Reach(x, y);
            return total;
        }
    }

    private const double SupplyClear = 0.3e-3;  // between a drain's output line and the supply line beside it
    private const double JoinWide = 0.05e-3;
    private const double FeedRise = 4e-3;      // a drain's supply line is clear of its output line before it turns along the board

    // Everything stands on whole micrometres, and a width is an even number of them: pieces rounded each for itself part by a hair where they meet
    private static double Grid(double m) => Math.Round(m * 1e6) / 1e6;
    private static double Even(double m) => Math.Round(m * 5e5) / 5e5;

    internal static string Mm(double m) => (m * 1e3).ToString("0.####", CultureInfo.InvariantCulture) + " mm";

    /// <summary>Half the span between a chip part's pads, m, on the footprint this board gives it.</summary>
    private static double Half(string chip) => chip switch { "0402" => 0.4e-3, "0603" => 0.725e-3, "0805" => 0.95e-3, _ => 1.5e-3 };

    /// <summary>The board's cell; <paramref name="notes"/> takes what of it does not match the design.</summary>
    /// <param name="product">The packaged product and its pins, in order; <paramref name="pin"/> where each is on its layout and which way out it faces.</param>
    public static PlacedCell Cell(string name, string product, string productText, IReadOnlyList<string> pins, Func<string, (double X, double Y)> pin, BoardSpec s,
        SplitterDesign? split, bool models, List<string> notes)
    {
        static Strip Whole(Strip l) => new(Even(l.Width), Grid(l.Length));
        s = s with
        {
            Main = [.. s.Main.Select(Whole)], Peaking = [.. s.Peaking.Select(Whole)], Common = [.. s.Common.Select(Whole)], Runs = [.. s.Runs.Select(Whole)], Gates = [.. s.Gates.Select(Whole)],
            Arms = [.. s.Arms.Select(Whole)], Outs = [.. s.Outs.Select(Whole)], GateFeed = Whole(s.GateFeed), DrainFeeds = [.. s.DrainFeeds.Select(Whole)], Fifty = Even(s.Fifty), GateWidths = [.. s.GateWidths.Select(Even)],
        };
        if (s.RealChips) s = s with { OutputCap = Resonant(s.Centre, Chip("0805").L), SupplyBypass = Resonant(s.Centre, Chip("0603").L + ViaL), GateShort = Resonant(s.Centre, Chip("0603").L + ViaL) };
        double outputBlock = s.OutBlock > 0 ? s.OutBlock : s.OutputCap;
        var a = new Artwork { Chips = s.RealChips };
        string[] tag = [.. PaPath.Of(s.Runs.Count).Select(q => q.Upper)];
        bool single = tag.Length == 1;
        double w50 = s.Fifty;
        // each supply line off a drain: its name, whose drain, which way out and its size
        (string T, int K, double Out, Strip Line)[] fed = [.. s.DrainFeeds.Select((l, i) => single ? (tag[0] + (i == 0 ? "" : "2"), 0, i == 0 ? 1.0 : -1, l) : (tag[i], i, i == 0 ? 1.0 : -1, l)).Where(f => !pins.Contains($"VID_{tag[f.Item2]}"))];
        a.Put($"{product}:XP {string.Join(" ", pins.Select(p => p.ToLowerInvariant()))} F=F{(models ? " Heat=Heat" : "")}", "XP", 0, 0, 0);

        // the output: one device's lines straight to the node on its own axis, the other's beside them and across to it
        string A = single ? tag[0] : s.NodeAtPeaking ? "P" : "M", B = s.NodeAtPeaking ? "M" : "P", la = A.ToLowerInvariant(), lb = B.ToLowerInvariant();
        var (straight, beside) = s.NodeAtPeaking ? (s.Peaking, s.Main) : (s.Main, s.Peaking);
        var (mx, my) = pin($"OUT_{A}");
        bool one = beside.Count == 0;       // one path, or two that join in the package: one lead, and its lines straight on
        Strip At(int k) => (k == 0 && (!one || single) ? s.Main : s.Peaking)[0];
        string Node(int i) => i == 0 ? "cn" : $"c{i}";
        var (px, py) = one ? (mx, my) : pin($"OUT_{B}");
        double wm = straight[^1].Width, wp = one ? 0 : beside[^1].Width, half = wp / 2, toward = Math.Sign(my - py);
        double node = mx + straight.Sum(l => l.Length), x = mx;
        foreach (var (lines, whose) in new[] { (s.Main, "main"), (s.Peaking, "peaking") })
            if (lines.Count > 0 && lines[0].Length <= 0) notes.Add($"The {(single ? "" : whose + " ")}device's first line is shorter than its lead's land.");
        // where a drain's supply lines leave its first line, from that line's start: clear of the product's copper where the lines are tapped
        double Leaves(Strip supply) => supply.Width / 2 + (s.Tapped ? 0.3e-3 : 0);
        string From(int k) => s.Tapped && single && k == 0 ? $"tl{la}11" : $"out_{tag[k].ToLowerInvariant()}";
        for (int i = 0; i < straight.Count; i++)
        {
            bool last = i == straight.Count - 1;
            double l = straight[i].Length - (last ? half : 0);
            if (i == 0 && s.Tapped && single && fed.Length > 0)
            {
                double at = Leaves(fed[0].Line), side = straight[0].Width / 2 + 5e-6;       // to where the supply lines start, which stand on the grid
                Taps(a, $"TL{A}1", $"out_{la}", last ? "cn" : $"{la}1", straight[0].Width, x, my, 0, l, at);
                a.Join(x + at - JoinWide, my - side, x + at + JoinWide, my + side);
                x += l;
                continue;
            }
            a.Put($"MLIN:TL{A}{i + 1} {(i == 0 ? $"out_{la}" : $"{la}{i}")} {(last ? one ? "cn" : $"{la}n" : $"{la}{i + 1}")} W={Mm(straight[i].Width)} L={Mm(l)}", $"TL{A}{i + 1}", x, my, 0);
            x += l;
        }
        double wc = (s.Common.Count > 0 ? s.Common[0] : straight[^1]).Width, arm = Math.Max(wm, wc) / 2 + 0.5e-3;
        // its branch faces the other device: turned round, the ports of its through line change places
        if (!one) a.Put(toward > 0 ? $"MTEE:TEE {la}n cn {lb}n W1={Mm(wm)} W2={Mm(wc)} W3={Mm(wp)} L1={Mm(half)} L2={Mm(half)} L3={Mm(arm)}"
            : $"MTEE:TEE cn {la}n {lb}n W1={Mm(wc)} W2={Mm(wm)} W3={Mm(wp)} L1={Mm(half)} L2={Mm(half)} L3={Mm(arm)}", "TEE", node - toward * half, my, toward > 0 ? 0 : 180);
        x = px;
        for (int i = 0; i < beside.Count - 1; i++)
        {
            a.Put($"MLIN:TL{B}{i + 1} {(i == 0 ? $"out_{lb}" : $"{lb}{i}")} {lb}{i + 1} W={Mm(beside[i].Width)} L={Mm(beside[i].Length)}", $"TL{B}{i + 1}", x, py, 0);
            x += beside[i].Length;
        }
        if (!one)
        {
            string from = beside.Count > 1 ? $"{lb}{beside.Count - 1}" : $"out_{lb}";
            // to the tee's branch, its length counted to the edge of the line it meets
            double dx = node - x, up = Math.Abs(my - py) - arm, want = beside[^1].Length - 0.5e-3, spare = want - dx - up, least = 2.25 * wp;   // half of it holds two bends' halves, and a little line between
            if (dx < 1.2 * wp) notes.Add($"The {(s.NodeAtPeaking ? "main" : "peaking")} lines are longer than the {(s.NodeAtPeaking ? "peaking device" : "main")}'s, so the board cannot bring them to the node.");
            if (spare < least) spare = spare > least / 2 ? least : 0;
            // where the node is too near for two runs across the board side by side, the line goes on past it and comes back
            double got = spare > 0 && dx / 2 < 1.4 * wp && up > 3 * wp ? a.Path($"T{B}N", from, $"{lb}n", wp, x, py, true, dx + spare / 2, toward * up / 2, -spare / 2, toward * up / 2)
                : spare > 0 ? a.Path($"T{B}N", from, $"{lb}n", wp, x, py, true, dx / 2, -toward * spare / 2, dx / 2, toward * (up + spare / 2)) : a.Path($"T{B}N", from, $"{lb}n", wp, x, py, true, dx, toward * up);
            if (Math.Abs(got - want) > 0.5e-3) notes.Add(string.Create(CultureInfo.InvariantCulture, $"The board's last {(s.NodeAtPeaking ? "main" : "peaking")} line is {(got - want) * 1e3:+0.0;−0.0} mm from the design's."));
        }
        x = node + half;
        for (int i = 0; i < s.Common.Count; i++)
        {
            double l = s.Common[i].Length - (i == 0 ? half : 0);
            a.Put($"MLIN:TLC{i + 1} {Node(i)} c{i + 1} W={Mm(s.Common[i].Width)} L={Mm(l)}", $"TLC{i + 1}", x, my, 0);
            x += l;
        }
        if (s.OutputShunt > 0)
            foreach (int side in new[] { 1, -1 })
            {
                Shunt(a, side > 0 ? "COA" : "COB", $"c{s.Common.Count}", "C", s.OutputShunt, x - 0.7e-3, my + side * s.Common[^1].Width / 2, side, "0805", ChipR);
                if (single) a.Join(x - 0.7e-3, my, x, my + side * s.Common[^1].Width / 2);
            }
        x = Series(a, $"C:COUT {Node(s.Common.Count)} co C={Placement.N(outputBlock)}", "COUT", x, my, 0, "0805");
        a.Put($"MLIN:TLO co RFOUT W={Mm(w50)} L={Mm(Edge + 1e-3)}", "TLO", x, my, 0);
        a.Reach(x + Edge + 1e-3, my);

        // the drain supplies on the bias leads: a line, its bypass and its baseband capacitor to ground beside it
        for (int k = 0; k < tag.Length; k++)
        {
            string vid = $"VID_{tag[k]}";
            if (!pins.Contains(vid)) continue;
            var (vx, vy) = pin(vid);
            // where the lead stands close beside the drain's, no wider than clears the output line
            double out1 = k == 0 ? 1 : -1, clear = Math.Abs(vy - pin($"OUT_{tag[k]}").Y) - At(k).Width / 2 - SupplyClear, wide = Even(Math.Clamp(2 * clear, 0.6e-3, 2.1e-3));
            if (s.Tapped)
            {
                // clear of the output line where that widens after the node, by a step away from it
                string net = vid.ToLowerInvariant();
                // the step stands between the lead and the wider line: no wider than leaves it clear of both
                bool straightOn = one || my == pin($"OUT_{tag[k]}").Y;
                if (one || straightOn && SupplyClear + wide / 2 + wc / 2 > Math.Abs(vy - pin($"OUT_{tag[k]}").Y)) wide = Even(Math.Clamp((node - half - vx - SupplyClear) / 1.05, 0.6e-3, wide));
                double over1 = SupplyClear + wide / 2 + (my == pin($"OUT_{tag[k]}").Y ? wc / 2 : 0) - Math.Abs(vy - pin($"OUT_{tag[k]}").Y);
                if (over1 > 0)
                {
                    double most = node - half - vx - wide / 2 - (straightOn ? SupplyClear : 0), aside = Math.Max(over1, 1.1 * wide);
                    a.Path($"TLJ{tag[k]}", net, $"vj{tag[k].ToLowerInvariant()}", wide, vx, vy, true, Math.Max(most, 0.55 * wide), out1 * aside, 0.75 * wide);
                    (net, vx, vy) = ($"vj{tag[k].ToLowerInvariant()}", Grid(vx + Math.Max(most, 0.55 * wide) + 0.75 * wide), Grid(vy + out1 * aside));
                }
                var at = Taps(a, $"TLS{tag[k]}", net, $"VDD{tag[k]}", wide, vx, vy, 0, 9e-3, 1.2e-3, 5e-3);
                Shunt(a, $"CS{tag[k]}", at[0], "C", s.SupplyBypass, vx + 1.2e-3, vy + out1 * wide / 2, out1, "0603");
                Shunt(a, $"CB{tag[k]}", at[1], "C", s.SupplyCap, vx + 5e-3, vy + out1 * wide / 2, out1, "1210");
                a.Reach(vx + 9e-3, vy);
                continue;
            }
            a.Put($"MLIN:TLS{tag[k]} {vid.ToLowerInvariant()} VDD{tag[k]} W={Mm(wide)} L=9 mm", $"TLS{tag[k]}", vx, vy, 0);
            Shunt(a, $"CS{tag[k]}", vid.ToLowerInvariant(), "C", s.SupplyBypass, vx + 1.2e-3, vy + out1 * wide / 2, out1, "0603");
            Shunt(a, $"CB{tag[k]}", vid.ToLowerInvariant(), "C", s.SupplyCap, vx + 5e-3, vy + out1 * wide / 2, out1, "1210");
        }

        // or off the start of each output line, out past it and along, to the same two capacitors
        foreach (var (t, k, out1, supply) in fed)
        {
            var (dx, dy) = pin($"OUT_{tag[k]}");
            double wide = 2.1e-3, edge = dy + out1 * (single ? s.Main : k == 0 ? s.Main : s.Peaking)[0].Width / 2, fx = dx + Leaves(supply);
            double rise = Math.Min(supply.Length, Math.Max(supply.Length / 2, FeedRise)), along = supply.Length - rise, ex = fx, ey = edge + out1 * rise;
            if (along > supply.Width) { a.Path($"TLF{t}", From(k), $"vd{t.ToLowerInvariant()}", supply.Width, fx, edge, false, out1 * rise, along); ex += along; }
            else a.Put($"MLIN:TLF{t}1 {From(k)} vd{t.ToLowerInvariant()} W={Mm(supply.Width)} L={Mm(supply.Length)}", $"TLF{t}1", fx, edge, 90 * out1);
            if (along <= supply.Width) ey = edge + out1 * supply.Length;
            // the supply's own line from there, away from the drains
            string[] tap = [$"vd{t.ToLowerInvariant()}", $"vd{t.ToLowerInvariant()}"];
            if (s.Tapped) tap = Taps(a, $"TLS{t}", tap[0], $"VDD{t}", wide, ex, ey, 0, 9e-3, 1.2e-3, 5e-3);
            else a.Put($"MLIN:TLS{t} vd{t.ToLowerInvariant()} VDD{t} W={Mm(wide)} L=9 mm", $"TLS{t}", ex, ey, 0);
            Shunt(a, $"CS{t}", tap[0], "C", s.SupplyBypass, ex + 1.2e-3, ey + out1 * wide / 2, out1, "0603");
            Shunt(a, $"CB{t}", tap[1], "C", s.SupplyCap, ex + 5e-3, ey + out1 * wide / 2, out1, "1210");
        }

        // the gates: a chip part in the line, the quarter-wave line, and 50 Ω back to the splitter, the longer way round for the device that waits
        double gap = 2 * Half("0603"), port = single ? 0 : Port((pin("IN_M").Y - pin("IN_P").Y) / 2, w50), join = port - Grid((gap + w50) / 2);     // join: from an output to its end of the resistor
        double[] back = new double[2], over = new double[2];         // over: how far beyond its gate each line's detour goes
        bool caps = s.Caps.Count == tag.Length;
        for (int k = 0; k < tag.Length; k++)
        {
            string t = tag[k], g = $"in_{t.ToLowerInvariant()}";
            var (gx, gy) = pin($"IN_{t}");
            string n = t.ToLowerInvariant();
            var damper = s.Damper(k);
            bool damped = damper.R > 0;
            double q = Series(a, $"C:CG{t} {g} {(damped ? $"{n}d1" : $"q{n}")} C={Placement.N(s.Block(k))}", $"CG{t}", gx, gy, 180, "0805");
            if (damped)
            {
                // the resistor in the line; the inductor and the capacitor beside it, on the side toward the other device, clear of the match's own capacitor
                double inner = k == 0 ? -1 : 1, by0 = gy + inner * Beside, half0 = Half("0603"), end = q - DamperLength(s, k), down = inner > 0 ? 90 : 270;
                double tapA = q - Lead + Join / 2, tapB = end + Tap / 2, chips = tapA - tapB - Join, gapL = (chips - 4 * half0) / 2;
                a.Put($"MLIN:TLD{t}1 {n}d1 {n}d2 W={Mm(w50)} L={Mm(Lead)}", $"TLD{t}1", q, gy, 180);
                double r = Series(a, $"R:RS{t} {n}d2 {n}d3 R={Placement.N(damper.R)}", $"RS{t}", q - Lead, gy, 180, "0603");
                a.Put($"MLIN:TLD{t}2 {n}d3 q{n} W={Mm(w50)} L={Mm(r - end)}", $"TLD{t}2", r, gy, 180);
                a.Put($"MLIN:TLD{t}3 {n}d2 {n}d4 W={Mm(Join)} L={Mm(Beside + Join / 2)}", $"TLD{t}3", tapA, gy, down);
                a.Put($"MLIN:TLD{t}4 q{n} {n}d5 W={Mm(Join)} L={Mm(Beside + Join / 2)}", $"TLD{t}4", tapB, gy, down);
                if (single) a.Join(end, gy - JoinWide, tapB, gy + JoinWide);
                double x1 = tapA - Join / 2 - gapL;
                double x2 = Series(a, $"L:LS{t} {n}d4 {n}d6 L={Placement.N(damper.L)} R={Placement.N(GateDamper.Loss(damper.L, s.Centre))}", $"LS{t}", x1, by0, 180, "0603");
                Series(a, $"C:CD{t} {n}d6 {n}d5 C={Placement.N(damper.C)}", $"CD{t}", x2, by0, 180, "0603");
                q = end;
            }
            if (caps)
            {
                a.Put($"MLIN:TLR{t} q{n} u{n} W={Mm(w50)} L={Mm(Stub)}", $"TLR{t}", q, gy, 180);
                back[k] = q - Stub;
                Shunt(a, $"CM{t}", $"u{n}", "C", s.Caps[k].Gate, back[k], gy + (k == 0 ? 1 : -1) * w50 / 2, k == 0 ? 1 : -1, "0603");
            }
            else
            {
                a.Put($"MLIN:TLR{t} q{n} u{n} W={Mm(s.Runs[k].Width)} L={Mm(s.Runs[k].Length)}", $"TLR{t}", q, gy, 180);
                a.Put($"MLIN:TLQ{t} u{n} s{n} W={Mm(s.Gates[k].Width)} L={Mm(s.Gates[k].Length)}", $"TLQ{t}", q - s.Runs[k].Length, gy, 180);
                back[k] = q - s.Runs[k].Length - s.Gates[k].Length;
            }
        }
        var (_, gm) = pin($"IN_{tag[0]}");
        var (_, gp) = pin($"IN_{tag[^1]}");
        double mid = Grid((gm + gp) / 2);
        double start;
        if (single)
        {
            // straight on from the match, or from its first capacitor to its second
            start = back[0];
            if (caps)
            {
                double way = Way(s, 0), at = Grid(start - way);
                string t = tag[0], n = t.ToLowerInvariant();
                a.Put($"MLIN:TS{t} s{n} u{n} W={Mm(w50)} L={Mm(start - at)}", $"TS{t}", at, gm, 0);
                Shunt(a, $"CN{t}", $"s{n}", "C", s.Caps[0].Splitter, at, gm + w50 / 2, 1, "0603");
                start = at;
            }
        }
        else if (caps)
        {
            double[] rise = [Math.Abs(gm - mid - port), Math.Abs(mid - port - gp)];
            double[] line = [Way(s, 0), Way(s, 1)];
            if (Across(line[0], line[1], rise[0], rise[1], w50, Tallest(s, 0), Tallest(s, 1), s.Apart) is not { } way)
            {
                notes.Add("The input lines between the capacitors are too short to reach from the splitter to the gates.");
                way = Math.Max(4.5e-3, Math.Max(line[0] - rise[0], line[1] - rise[1]));
            }
            start = Grid(back[0] - way - Stub);
            for (int k = 0; k < 2; k++)
            {
                double out1 = k == 0 ? 1 : -1, y0 = mid + out1 * port, round = (line[k] - way - rise[k]) / 2, wide = round > w50 * 1.2 ? way : line[k] - rise[k], at = Grid(back[k] - wide);
                string t = tag[k], n = t.ToLowerInvariant();
                a.Put($"MLIN:TLQ{t} w{n} s{n} W={Mm(w50)} L={Mm(at - start)}", $"TLQ{t}", start, y0, 0);
                Shunt(a, $"CN{t}", $"s{n}", "C", s.Caps[k].Splitter, at, y0 + out1 * w50 / 2, out1, "0603");
                if (round > w50 * 1.2) over[k] = round;
                if (over[k] > 0) a.Path($"TS{t}", $"s{n}", $"u{n}", w50, at, y0, true, Turn, out1 * (rise[k] + round), wide - 2 * Turn, -out1 * round, Turn);
                else if (rise[k] < 1e-6) a.Path($"TS{t}", $"s{n}", $"u{n}", w50, at, y0, true, wide);
                else a.Path($"TS{t}", $"s{n}", $"u{n}", w50, at, y0, true, Turn, out1 * rise[k], wide - Turn);
                a.Reach(at, y0 + out1 * (rise[k] + Math.Max(round, 0)));
            }
        }
        else start = Around();
        for (int k = 0; k < tag.Length; k++)
        {
            // the gate bias: a quarter wave of thin line off the lead's own, up and back beside the match, a resistor, then a capacitor to ground. The
            // line turns the resistor into a high impedance in band; either side of it, and against the ring of the line and the gate's capacitance, it damps the gate
            string t = tag[k], n = t.ToLowerInvariant(), g = $"in_{n}";
            var (gx, gy) = pin($"IN_{t}");
            var damper = s.Damper(k);
            // it stands clear of a detour below it, which a short feed would otherwise lie on
            double out1 = k == 0 ? 1 : -1, by = gy + out1 * s.GateWidths[k] / 2, wf = s.GateFeed.Width, bias = Grid(s.GateFeed.Length * damper.Feed), rise = Math.Clamp(Math.Max(Over(k), over[k] > 0 ? over[k] + w50 / 2 + BiasClear - s.GateWidths[k] / 2 : 0), Math.Min(4e-3, bias / 3), Math.Max(bias / 3, bias - BiasRun));
            double fx = gx + wf / 2 + 0.2e-3;
            // off the coupling capacitor's pad, beside the package's land and not on it
            if (s.Tapped) (fx, by) = (gx - wf / 2, gy + out1 * Math.Min(s.GateWidths[k] / 2, 0.6e-3));
            a.Path($"TLB{t}", g, $"vr{n}", wf, fx, by, false, out1 * rise, -(bias - rise));
            double vx = fx - (bias - rise), vy = by + out1 * rise;
            vx = Series(a, $"R:RG{t} vr{n} vb{n} R={Placement.N(damper.FeedR)}", $"RG{t}", vx, vy, 180, "0603");
            double pad = caps ? 6e-3 : 9e-3;
            string[] tap = [$"vb{n}", $"vb{n}"];
            var (cv, cw) = s.Tapped ? (1.5e-3, 4e-3) : (0.9e-3, 3.4e-3);
            if (s.Tapped) tap = Taps(a, $"TLV{t}", $"vb{n}", $"VG{t}", 1.6e-3, vx, vy, 180, pad, cv, cw);
            else a.Put($"MLIN:TLV{t} vb{n} VG{t} W=1.6 mm L={Mm(pad)}", $"TLV{t}", vx, vy, 180);
            a.Reach(Grid(vx - pad), vy);
            Shunt(a, $"CV{t}", tap[0], "C", s.GateShort, vx - cv, vy + out1 * 0.8e-3, out1, "0603");         // clear of the resistor's body
            Shunt(a, $"CW{t}", tap[1], "C", s.SupplyCap, vx - cw, vy + out1 * 0.8e-3, out1, "1210");
        }

        // one path's match runs on straight under its bias line, which stands clear of its widest line
        double Over(int k) => !single || !s.Tapped ? 0 : s.Gates.Concat(s.Runs).Max(l => l.Width) / 2 + BiasClear - Math.Min(s.GateWidths[k] / 2, 0.6e-3);

        double Around()
        {
        double from50 = Math.Min(back[0], back[1]), lag = s.LagDeg * s.PerDegree;         // + in the peaking output, − in the main's
        double reach = 14e-3, start = Grid(from50 - reach);
        // each output's length back to the splitter, but for the detour: the one that waits goes round by as much again
        double straightM = back[0] - start + Math.Abs(gm - mid - port), straightP = back[1] - start + Math.Abs(mid - port - gp), need = lag - (straightP - straightM);
        double[] detour = need >= 0 ? [0, need / 2] : [-need / 2, 0];
        for (int k = 0; k < 2; k++)
        {
            double out1 = k == 0 ? 1 : -1, y0 = mid + out1 * port, rise = Math.Abs((k == 0 ? gm : gp) - y0), wide = back[k] - start;
            string n = tag[k].ToLowerInvariant();
            if (detour[k] > w50 * 1.2) over[k] = detour[k];
            if (over[k] > 0) a.Path($"TS{tag[k]}", $"w{n}", $"s{n}", w50, start, y0, true, 3e-3, out1 * (rise + detour[k]), wide - 6e-3, -out1 * detour[k], 3e-3);
            else if (rise < 1e-6) a.Path($"TS{tag[k]}", $"w{n}", $"s{n}", w50, start, y0, true, wide);
            else a.Path($"TS{tag[k]}", $"w{n}", $"s{n}", w50, start, y0, true, 3e-3, out1 * rise, wide - 3e-3);
            a.Reach(start, y0 + out1 * (rise + detour[k]));
        }
        return start;
        }
        if (split is null)
        {
            // the connector stands at the board's edge, which the gate's bias line can reach past the match
            double run = Grid(Math.Max(Edge + 1e-3, start - a.Left));
            a.Put($"MLIN:TLI RF s{tag[0].ToLowerInvariant()} W={Mm(w50)} L={Mm(run)}", "TLI", start - run, mid, 0);
            a.Reach(start - run, mid);
        }
        else Split();
        // the splitter: a tee, an arm each way round a rectangle, and the resistor across the gap they close on
        // with capacitors the rectangle stands taller and shorter along the board
        void Split()
        {
        double shorter = Math.Min(s.Arms[0].Length, s.Arms[1].Length), High = caps ? Grid(Math.Min(8.5e-3, (shorter + port - 5e-3) / 2)) : 6.5e-3;
        double root = Math.Sqrt(split.PowerRatio), wa = Math.Max(s.Arms[0].Width, s.Arms[1].Width), stub = wa / 2 + 0.5e-3;
        double last1 = s.Outs.Count > 0 ? Math.Max(s.Outs[0].Length, s.Outs[1].Length) : 0, across = shorter - 2 * High + port;
        double joint = Grid(start - last1 - stub), tee = Grid(joint - across);
        a.Put($"MTEE:PDT am ap rfi W1={Mm(s.Arms[0].Width)} W2={Mm(s.Arms[1].Width)} W3={Mm(w50)} L1={Mm(w50 / 2)} L2={Mm(w50 / 2)} L3={Mm(stub)}", "PDT", tee, mid + w50 / 2, 270);
        for (int k = 0; k < 2; k++)
        {
            double out1 = k == 0 ? 1 : -1, wk = s.Arms[k].Width, more = (s.Arms[k].Length - shorter) / 2;
            string t = tag[k], n = t.ToLowerInvariant();
            a.Path($"PDA{t}", $"a{n}", $"e{n}", wk, tee, mid + out1 * w50 / 2, false, out1 * (High + more - w50 / 2), across, -out1 * (High + more - port - w50 / 2));
            string branch = s.Outs.Count > 0 ? $"o{n}" : $"w{n}";
            a.Put($"MTEE:PDO{t} {(k == 0 ? $"r{n} e{n}" : $"e{n} r{n}")} {branch} W1={Mm(wk)} W2={Mm(wk)} W3={Mm(w50)} L1={Mm(w50 / 2 + (k == 0 ? join : 0))} L2={Mm(w50 / 2 + (k == 0 ? 0 : join))} L3={Mm(stub)}", $"PDO{t}",
                joint, mid + out1 * port - w50 / 2 - (k == 0 ? join : 0), 90);
            if (s.Outs.Count > 0) a.Put($"MLIN:PDQ{t} o{n} w{n} W={Mm(s.Outs[k].Width)} L={Mm(last1)}", $"PDQ{t}", joint + stub, mid + out1 * port, 0);
        }
        a.Put($"R:RW rp rm R={Placement.N(split.Z0 * (root + 1 / root))} Footprint=smt:0603@N", "RW", joint, mid, 90);
        // the connector stands at the board's edge, which a gate's bias line can reach past the splitter
        double feed = Grid(caps ? Math.Max(Edge + 1e-3, tee - stub - a.Left) : Edge + 1e-3);
        a.Put($"MLIN:TLI RF rfi W={Mm(w50)} L={Mm(feed)}", "TLI", tee - stub - feed, mid, 0);
        a.Reach(tee, mid + High); a.Reach(tee, mid - High);
        }
        double centre = mx / 2;
        var size = new BoardSize(centre - a.Left, a.Right - centre, a.Top - a.Bottom + 2 * Border);
        foreach (var (side, is_, most) in new[] { ("input", size.Input, s.MostInput), ("output", size.Output, s.MostOutput) })
            if (most > 0 && is_ > most + 5e-5) notes.Add(string.Create(CultureInfo.InvariantCulture, $"The board's {side} side is {is_ * 1e3:0.0} mm from the package's centre, over its limit of {most * 1e3:0.0} mm."));

        var supplies = tag.SelectMany((t, k) => pins.Contains($"VID_{t}") ? [t] : fed.Where(f => f.K == k).Select(f => f.T)).Select(t => "VDD" + t);
        var b = new StringBuilder(productText);
        b.AppendLine($"define {name} (RF RFOUT {string.Join(" ", supplies)} {string.Join(" ", tag.Select(t => "VG" + t))})");
        b.AppendLine("  parameters F=" + Placement.N(split?.Centre ?? s.Centre) + (models ? " Heat=1" : ""));
        b.Append(a.Body);
        b.AppendLine($"end {name}");
        return new PlacedCell(name, "board", b.ToString(), new Dictionary<string, string>())
        {
            Size = size,
            Derive = new JsonObject { ["frame"] = "layout", ["place"] = new JsonArray([.. a.Place.Select(p => (JsonNode)p)]), ["view3d"] = true }.ToJsonString(),
            Files = new Dictionary<string, string> { [name + ".clay"] = Outline(a.Left, a.Bottom - Border, a.Right, a.Top + Border, a.Joins) },
        };
    }

    /// <summary>The board's <c>derive</c> with its 3D view set up to be solved: a port on every pad inside the package and across every chip part.</summary>
    internal static string In3D(string derive, EmPlan plan, double centre, IEnumerable<string> chips)
    {
        var o = JsonNode.Parse(derive)!.AsObject();
        o["ports3d"] = "pads";
        o["em"] = EmBlocks.Edges(EmBlocks.Setup(plan, centre, chips, "XMin", "XMax", "YMin", "YMax", "ZMax"), plan);
        return o.ToJsonString();
    }

    /// <summary>A chip part in a line that runs along <paramref name="turn"/> (0 or 180), from the line's end at x: where the line goes on.</summary>
    private static double Series(Artwork a, string line, string name, double x, double y, double turn, string chip)
    {
        double sign = turn == 0 ? 1 : -1, h = Half(chip);
        a.Put($"{line} Footprint=smt:{chip}@N", name, x + sign * h, y, turn);
        return x + sign * 2 * h;
    }

    /// <summary>A line cut where something joins it, at each of <paramref name="at"/> from its start; the nets there, in order.</summary>
    private static string[] Taps(Artwork a, string name, string from, string to, double w, double x, double y, double turn, double length, params double[] at)
    {
        double done = 0, sign = turn == 0 ? 1 : -1;
        string[] nets = [.. at.Select((_, i) => $"{name.ToLowerInvariant()}{i + 1}")];
        for (int i = 0; i <= at.Length; i++)
        {
            double end = i < at.Length ? at[i] : length;
            a.Put($"MLIN:{name}{i + 1} {(i == 0 ? from : nets[i - 1])} {(i < at.Length ? nets[i] : to)} W={Mm(w)} L={Mm(end - done)}", $"{name}{i + 1}", x + sign * done, y, turn);
            done = end;
        }
        return nets;
    }

    /// <summary>A chip part from a line's edge out to a ground via.</summary>
    private static void Shunt(Artwork a, string name, string net, string kind, double value, double x, double edge, double out1, string chip, double r = 0)
    {
        double h = Half(chip);
        a.Put($"{(r > 0 ? "SRC" : kind)}:{name} {net} {name.ToLowerInvariant()} {(r > 0 ? $"R={Placement.N(r)} " : "")}{kind}={Placement.N(value)} Footprint=smt:{chip}@N", name, x, edge + out1 * h, out1 > 0 ? 90 : 270, FarLand);
        a.Put($"VIAGND:V{name} {name.ToLowerInvariant()} 0", "V" + name, x, edge + out1 * (2 * h + 0.6e-3), 0);
    }

    /// <summary>Copper on the board's top, <paramref name="at"/> m, as a layout's shapes.</summary>
    internal static IEnumerable<JsonNode> Copper(IEnumerable<(double X0, double Y0, double X1, double Y1)> at)
    {
        static long D(double m) => (long)Math.Round(m * 1e8) * 10;
        return at.Select(r => (JsonNode)new JsonObject { ["$type"] = "Rect", ["X1"] = D(r.X0), ["Y1"] = D(r.Y0), ["X2"] = D(r.X1), ["Y2"] = D(r.Y1), ["Layer"] = new JsonObject { ["Layer"] = 1, ["Datatype"] = 0 } });
    }

    private static string Outline(double x0, double y0, double x1, double y1, IEnumerable<(double X0, double Y0, double X1, double Y1)> joins)
    {
        static long D(double m) => (long)Math.Round(m * 1e9 / 1e5) * 100000;
        return new JsonObject
        {
            ["FormatVersion"] = 1, ["DbuPerMicron"] = 1000, ["DisplayUnit"] = "Mm", ["SnapDbu"] = 10000, ["Pins"] = new JsonArray(),
            ["Shapes"] = new JsonArray([new JsonObject
            {
                ["$type"] = "Rect", ["X1"] = D(x0), ["Y1"] = D(y0), ["X2"] = D(x1), ["Y2"] = D(y1), ["Layer"] = new JsonObject { ["Layer"] = 8, ["Datatype"] = 0 },
            }, .. Copper(joins)]),
            ["Instances"] = new JsonArray(),
        }.ToJsonString();
    }
}
