using System.Numerics;

namespace CircuitRF.Doherty;

/// <summary>A line with devices tapped onto it (§6.5's tapped line): each device reaches its tap through its own path,
/// consecutive taps are joined by trunk chains, and the last tap feeds the load chain and its termination. With one tap
/// it is a <see cref="StarNetwork"/>. Solved as one linear system in the tap voltages, each path's current into its tap,
/// each trunk's current out at its far tap and the termination voltage, so no element's D term is divided by.</summary>
public sealed class TappedLineNetwork : INetwork
{
    public TappedLineNetwork(IReadOnlyList<IReadOnlyList<Element>> paths, IReadOnlyList<int> tapOf,
        IReadOnlyList<IReadOnlyList<Element>> trunk, IReadOnlyList<Element> loadChain, Termination termination, double centre)
    {
        if (paths.Count == 0 || tapOf.Count != paths.Count) throw new ArgumentException("Each path needs its tap.", nameof(tapOf));
        if (tapOf.Any(t => t < 0 || t > trunk.Count)) throw new ArgumentException("A tap is past the line's end.", nameof(tapOf));
        Paths = paths; TapOf = tapOf; Trunk = trunk; LoadChain = loadChain; Termination = termination; Centre = centre;
    }

    public IReadOnlyList<IReadOnlyList<Element>> Paths { get; }
    /// <summary>The tap each path joins, 0 the far end from the load.</summary>
    public IReadOnlyList<int> TapOf { get; }
    /// <summary>Chain k joins tap k to tap k + 1.</summary>
    public IReadOnlyList<IReadOnlyList<Element>> Trunk { get; }
    public IReadOnlyList<Element> LoadChain { get; }
    public Termination Termination { get; }
    public double Centre { get; }
    public int Ports => Paths.Count;

    public NetworkPoint At(double f)
    {
        int n = Paths.Count, taps = Trunk.Count + 1;
        // unknowns: tap voltages [0, taps), path currents [taps, taps + n), trunk out-currents, termination voltage
        int ip = taps, it = taps + n, vt = it + taps - 1, m = vt + 1;
        var p = Paths.Select(x => Element.Chain(x, f, Centre)).ToArray();
        var tr = Trunk.Select(x => Element.Chain(x, f, Centre)).ToArray();
        var l = Element.Chain(LoadChain, f, Centre);
        var yt = 1 / Termination.At(f, Centre);
        var a = new Complex[m, m];
        int row = 0;
        // each generator's current: I = C·V_tap + D·I_into_tap (the right-hand side)
        for (int i = 0; i < n; i++, row++) { a[row, TapOf[i]] = p[i].C; a[row, ip + i] = p[i].D; }
        // each tap: what the paths and the trunk bring equals what leaves along the line
        for (int k = 0; k < taps; k++, row++)
        {
            for (int i = 0; i < n; i++) if (TapOf[i] == k) a[row, ip + i] = 1;
            if (k > 0) a[row, it + k - 1] = 1;
            if (k < taps - 1) { a[row, k + 1] -= tr[k].C; a[row, it + k] -= tr[k].D; }
            else a[row, vt] -= l.C + l.D * yt;
        }
        // each trunk chain's voltage, and the load chain's
        for (int k = 0; k < taps - 1; k++, row++) { a[row, k] = 1; a[row, k + 1] = -tr[k].A; a[row, it + k] = -tr[k].B; }
        a[row, taps - 1] = 1; a[row, vt] = -(l.A + l.B * yt);

        var lu = new ComplexLu(a);
        var z = new Complex[n, n];
        var t = new Complex[n];
        var rhs = new Complex[m];
        for (int k = 0; k < n; k++)
        {
            Array.Clear(rhs);
            rhs[k] = 1;
            var u = lu.Solve(rhs);
            for (int i = 0; i < n; i++) z[i, k] = p[i].A * u[TapOf[i]] + p[i].B * u[ip + i];
            t[k] = u[vt];
        }
        return new NetworkPoint(z, t, yt.Real);
    }
}

/// <summary>What a three-way tapped line is built from (§6.5, DOH-14). The main device reaches the first tap through a
/// quarter-wave line, the first peaking device joins it there, a quarter-wave trunk takes the first tap to the second,
/// where the second peaking device joins, and quarter-wave sections take the second tap to the termination.</summary>
public sealed record ThreeWaySpec
{
    public double Centre { get; init; } = 2e9;
    public double PeakPower { get; init; } = 100 * Math.Pow(10, 0.8);
    public double OboDb { get; init; } = 8;
    public double Vdd { get; init; } = 40;
    public double Knee { get; init; }
    /// <summary>Peak fundamental currents of main, first and second peaking device, relative; the study's design was
    /// 21 + 39 + 54 mm (§6.5).</summary>
    public IReadOnlyList<double> Currents { get; init; } = [21, 39, 54];
    /// <summary>The first peaking device's turn-on, as a fraction of full drive; null where the main saturates.</summary>
    public double? FirstTurnOn { get; init; }
    /// <summary>The second peaking device's turn-on, as a fraction of full drive; null halfway between the first's and 1.</summary>
    public double? SecondTurnOn { get; init; }
    public ConductionLaw PeakingLaw { get; init; } = ConductionLaw.ClassC;
    public int MatchSections { get; init; } = 2;
    public double Termination { get; init; } = 50;
    public double LineQ { get; init; }
}

/// <summary>The three-way tapped line as a family: devices, drive laws, network. Every device reaches its full swing at
/// full drive, so the lines follow from the currents: the main line is Vmax/I1, the trunk Vmax/(I1 + I2) and the
/// second tap's load Vmax/(I1 + I2 + I3). The main then saturates at drive I1·ΣI/(I1 + I2)², where the first peaking
/// device turns on; the second turns on later. Between the turn-ons nothing holds the main's swing but the swing limit:
/// with each peaking current growing on its own law, the main is driven into it (§6.5's "main driven into saturation").</summary>
public static class ThreeWay
{
    public static double FirstTurnOn(IReadOnlyList<double> c) => c[0] * c.Sum() / ((c[0] + c[1]) * (c[0] + c[1]));

    public static double FirstTurnOn(ThreeWaySpec s) => s.FirstTurnOn ?? FirstTurnOn(s.Currents);

    public static double SecondTurnOn(ThreeWaySpec s) => s.SecondTurnOn ?? (1 + FirstTurnOn(s)) / 2;

    public static DohertyProblem TappedLine(ThreeWaySpec s)
    {
        if (s.Currents.Count != 3 || s.Currents.Any(c => c <= 0)) throw new ArgumentException("A three-way needs three positive currents.");
        double swing = s.Vdd - s.Knee, total = 2 * s.PeakPower / swing, sum = s.Currents.Sum();
        var i = s.Currents.Select(c => c / sum * total).ToArray();
        string[] names = ["main", "peaking 1", "peaking 2"];
        var devices = Enumerable.Range(0, 3).Select(k => (IDevice)new IdealDevice(names[k], s.Vdd, s.Knee, i[k])).ToArray();
        double za = swing / i[0], zb = swing / (i[0] + i[1]), rl = swing / total;
        double b1 = FirstTurnOn(s), b2 = SecondTurnOn(s);
        if (!(b1 > 0 && b1 < 1)) throw new ArgumentException("The first peaking device must turn on between 0 and 1.");
        if (!(b2 > b1 && b2 < 1)) throw new ArgumentException($"The second peaking device must turn on between {b1:0.###} and 1.");
        var chain = new List<Element>();
        if (s.MatchSections > 0)
        {
            double ratio = Math.Log(s.Termination / rl);
            for (int k = 0; k < s.MatchSections; k++) chain.Add(Element.Line(rl * Math.Exp(ratio * (k + 0.5) / s.MatchSections), 90, 0, s.LineQ));
        }
        var net = new TappedLineNetwork(
            [[Element.Line(za, 90, 0, s.LineQ)], [], []], [0, 0, 1],
            [[Element.Line(zb, 90, 0, s.LineQ)]], chain, new Termination(s.MatchSections > 0 ? s.Termination : rl), s.Centre);
        return new DohertyProblem
        {
            Name = "three-way, tapped line",
            Centre = s.Centre,
            Devices = devices,
            Drives =
            [
                DriveLaw.Main(),
                new DriveLaw { Law = s.PeakingLaw, TurnOn = b1, PhaseDeg = 90, PhaseScales = true },
                new DriveLaw { Law = s.PeakingLaw, TurnOn = b2, PhaseDeg = 180, PhaseScales = true },
            ],
            Network = net,
            SpecifiedPeak = s.PeakPower,
            OboDb = s.OboDb,
        };
    }
}
