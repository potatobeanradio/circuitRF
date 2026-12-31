using System.Numerics;

namespace CircuitRF.PaDesign;

/// <summary>The in-package arrangements of §8.7, as templates of a device's output chain. The designer picks one (D-11);
/// the tool optimizes the others beside it on request and never switches by itself.</summary>
public enum Arrangement
{
    /// <summary>Series wires to the lead only: Cds is absorbed by the network.</summary>
    SeriesWires,
    /// <summary>Series wires, and shunt wires to Cshunt that resonate most of Cds.</summary>
    ShuntWires,
    /// <summary>Shunt wires, and Cmatch between two sets of series wires.</summary>
    ShuntWiresAndCmatch,
}

/// <summary>The decoupling part behind Cshunt (§8.7): C with its own resistance and self-inductance, an added series
/// resistor, and the inductance to it. Off keeps the values (the switch per device).</summary>
public sealed record Decoupling
{
    public bool On { get; init; } = true;
    public double C { get; init; } = 10e-9;
    /// <summary>The capacitor's own resistance, Ω; it counts towards the total.</summary>
    public double OwnR { get; init; }
    /// <summary>The capacitor's self-inductance, H.</summary>
    public double SelfL { get; init; }
    /// <summary>The series resistor designers add, 0 to 1 Ω.</summary>
    public double AddedR { get; init; } = 0.5;
    /// <summary>The inductance to the capacitor: a designed value with an optimum (§8.7).</summary>
    public double AddedL { get; init; } = 0.3e-9;

    public double TotalR => OwnR + AddedR;
    public double TotalL => SelfL + AddedL;
    public Complex Z(double w) => new(TotalR, w * TotalL - 1 / (w * C));
    /// <summary>The self-inductance that makes <paramref name="c"/> resonate at <paramref name="f"/>.</summary>
    public static double SelfLFromResonance(double c, double f) => 1 / (Math.Pow(2 * Math.PI * f, 2) * c);
    public double Resonance => 1 / (2 * Math.PI * Math.Sqrt(TotalL * C));
}

/// <summary>One baseband capacitor at the far end of a bias line: C, self-inductance and resistance.</summary>
public sealed record BasebandCap(double C, double L = 0.3e-9, double R = 0.01);

/// <summary>A bias line on the board at a lead (§8.7 item 3): one or two lines, the RF capacitor series-resonant at the
/// band, and the baseband capacitors behind it.</summary>
public sealed record BiasFeed
{
    public bool On { get; init; } = true;
    public int Lines { get; init; } = 2;
    public double Z0 { get; init; } = 30;
    /// <summary>Electrical length at the centre, degrees. Opens at 90°.</summary>
    public double Degrees { get; init; } = 90;
    public double Q { get; init; } = 150;
    public double RfC { get; init; } = 12e-12;
    /// <summary>The RF capacitor's inductance, H; NaN computes the value that makes it series-resonant at the centre.</summary>
    public double RfL { get; init; } = double.NaN;
    public double RfR { get; init; } = 0.05;
    public IReadOnlyList<BasebandCap> Baseband { get; init; } = [new(10e-6)];

    public double RfLAt(double centre) => double.IsNaN(RfL) ? Decoupling.SelfLFromResonance(RfC, centre) : RfL;
    public double RfResonance(double centre) => 1 / (2 * Math.PI * Math.Sqrt(RfLAt(centre) * RfC));

    /// <summary>The line's far-end termination: the RF capacitor, and with <paramref name="baseband"/> the baseband ones.</summary>
    public Complex End(double f, double centre, bool baseband)
    {
        double w = 2 * Math.PI * f;
        var y = 1 / new Complex(RfR, w * RfLAt(centre) - 1 / (w * RfC));
        if (baseband) foreach (var c in Baseband) y += 1 / new Complex(c.R, w * c.L - 1 / (w * c.C));
        return 1 / y;
    }

    /// <summary>The admittance all the lines put across the lead.</summary>
    public Complex Admittance(double f, double centre, bool baseband)
    {
        if (!On || Lines < 1) return Complex.Zero;
        var ze = End(f, centre, baseband);
        double bl = Degrees * Math.PI / 180 * f / centre;
        var t = Complex.Tanh(new Complex(Q > 0 ? bl / (2 * Q) : 0, bl));
        var zin = Z0 * (ze + Z0 * t) / (Z0 + ze * t);
        return Lines / zin;
    }

    /// <summary>The lines' inductance at baseband, H: Z0·θ/ω0 per line, in parallel.</summary>
    public double BasebandInductance(double centre) => On && Lines > 0 ? Z0 * (Degrees * Math.PI / 180) / (2 * Math.PI * centre) / Lines : double.PositiveInfinity;

    /// <summary>The RF capacitor's self-resonance outside the band by more than its own width, or null.</summary>
    public string? RfCapWarning(double centre, double low, double high)
    {
        if (!On || double.IsNaN(RfL)) return null;
        double fr = RfResonance(centre);
        return fr < 0.9 * low || fr > 1.1 * high
            ? $"{RfC * 1e12:0.#} pF with {RfL * 1e9:0.###} nH resonates at {fr / 1e6:0} MHz; {Decoupling.SelfLFromResonance(RfC, centre) * 1e9:0.###} nH puts it at {centre / 1e6:0} MHz."
            : null;
    }
}

/// <summary>One device's output chain from its current generator to the end of its board lines (§7.1, §8.7): Cds, the
/// shunt wires to Cshunt with the baseband network behind it, the series wires, Cmatch, the lead, a shunt capacitance at
/// the lead, the bias lines, then the path's lines to the combining node. Values in base SI.</summary>
public sealed record OutputPath
{
    public string Name { get; init; } = "";
    public double Mm { get; init; }
    public double CdsPerMm { get; init; } = 0.35e-12;
    public Arrangement Arrangement { get; init; } = Arrangement.SeriesWires;
    /// <summary>Series wires, drain to lead (or to Cmatch), H.</summary>
    public double SeriesL { get; init; }
    public double ShuntL { get; init; }
    /// <summary>The mutual inductance of the series and shunt wires, both leaving the drain pad the same way, H.</summary>
    public double WireM { get; init; }
    public double Cshunt { get; init; } = 100e-12;
    public Decoupling Decoupling { get; init; } = new();
    /// <summary>Cmatch to ground and the second set of series wires after it.</summary>
    public double Cmatch { get; init; }
    public double CmatchL { get; init; }
    /// <summary>The package lead: series L, with its capacitance to the flange split between its ends when C &gt; 0.</summary>
    public double LeadL { get; init; } = 0.05e-9;
    public double LeadC { get; init; }
    /// <summary>A shunt capacitance at the lead's outer end (a board pad or chip capacitor), F.</summary>
    public double LeadShuntC { get; init; }
    public BiasFeed Bias { get; init; } = new() { On = false };
    /// <summary>Q of the wires and inductors.</summary>
    public double QL { get; init; } = 100;
    /// <summary>The shunt wires' resistance at baseband, Ω.</summary>
    public double WireR { get; init; } = 0.02;
    /// <summary>The path's lines from the bias point to the combining node.</summary>
    public IReadOnlyList<Element> Lines { get; init; } = [];

    public double Cds => CdsPerMm * Mm;
    public bool HasShunt => Arrangement != Arrangement.SeriesWires;
    public bool HasCmatch => Arrangement == Arrangement.ShuntWiresAndCmatch;

    private Complex Ind(double w, double l) => new(QL > 0 ? w * l / QL : 0, w * l);

    /// <summary>Cshunt with the baseband network behind it, when that is on.</summary>
    public Complex BlockZ(double w)
    {
        var y = new Complex(0, w * Cshunt);
        if (Decoupling.On) y += 1 / Decoupling.Z(w);
        return 1 / y;
    }

    /// <summary>The shunt-wire branch at RF: the wires, then Cshunt and what is behind it.</summary>
    public Complex ShuntBranchZ(double f) { double w = 2 * Math.PI * f; return Ind(w, ShuntL) + BlockZ(w); }

    /// <summary>The shunt-wire inductance that resonates Cds at <paramref name="f"/>, with Cshunt and the baseband network
    /// in series with it (they are retuned together: §8.7).</summary>
    public double ResonantShuntL(double f)
    {
        double w = 2 * Math.PI * f;
        return (1 / (w * Cds) - BlockZ(w).Imaginary) / w;
    }

    /// <summary>The device side, generator to the outer end of the lead with its bias lines, as one chain matrix.</summary>
    public Abcd DeviceSide(double f, double centre)
    {
        double w = 2 * Math.PI * f;
        var m = Abcd.Shunt(new Complex(0, w * Cds));
        // two coupled wires from one pad: the mutual before both, and out of each
        double wm = HasShunt ? WireM : 0;
        if (wm != 0) m *= Abcd.Series(new Complex(0, w * wm));
        if (HasShunt) m *= Abcd.Shunt(1 / (Ind(w, ShuntL) - new Complex(0, w * wm) + BlockZ(w)));
        if (wm != 0) m *= Abcd.Series(new Complex(0, -w * wm));
        if (HasCmatch)
            m *= Abcd.Series(Ind(w, SeriesL)) * Abcd.Shunt(new Complex(0, w * Cmatch)) * Abcd.Series(Ind(w, CmatchL));
        if (LeadC > 0)
        {
            if (!HasCmatch) m *= Abcd.Series(Ind(w, SeriesL));
            m *= Abcd.Shunt(new Complex(0, w * LeadC / 2)) * Abcd.Series(Ind(w, LeadL)) * Abcd.Shunt(new Complex(0, w * LeadC / 2));
        }
        else m *= Abcd.Series(Ind(w, (HasCmatch ? 0 : SeriesL) + LeadL));
        if (LeadShuntC > 0) m *= Abcd.Shunt(new Complex(0, w * LeadShuntC));
        if (Bias.On) m *= Abcd.Shunt(Bias.Admittance(f, centre, baseband: false));
        return m;
    }

    /// <summary>The path as the evaluator's elements: the device side as one element, then the lines.</summary>
    public IReadOnlyList<Element> Elements(double centre)
        => [Element.Custom($"{Name} device side", f => DeviceSide(f, centre)), .. Lines];

    /// <summary>The total shunt inductance at the drain (shunt wires and bias lines, seen at the generator) against the
    /// value that resonates Cds at <paramref name="f"/> (§8.7 item 3). 1 is resonance; above it is less compensation.</summary>
    public (double Total, double Resonant) ShuntInductance(double f, double centre)
    {
        double w = 2 * Math.PI * f;
        var y = Complex.Zero;
        if (HasShunt) y += 1 / ShuntBranchZ(f);
        if (Bias.On)
        {
            var lead = Abcd.Series(Ind(w, SeriesL + LeadL));
            var yb = Bias.Admittance(f, centre, false);
            y += 1 / (lead.B + 1 / yb);
        }
        double lTotal = y.Imaginary < 0 ? -1 / (w * y.Imaginary) : double.PositiveInfinity;
        return (lTotal, 1 / (w * w * Cds));
    }
}

/// <summary>Phase 4's output network: each path, the common network from where they join (or, with one path, from its end) to the
/// termination, and the drive laws. Builds the evaluator's problem. A Doherty's two paths have names of their own.</summary>
public sealed record OutputDesign
{
    public required double Centre { get; init; }
    /// <summary>Each path's network, in the order of <see cref="PaPath.Of"/>.</summary>
    public IReadOnlyList<OutputPath> Paths { get; init; } = [];
    public OutputPath Main { get => Paths[0]; init => Paths = Put(Paths, 0, value); }
    public OutputPath Peaking { get => Paths[1]; init => Paths = Put(Paths, 1, value); }
    /// <summary>The common network from the combining node to the termination.</summary>
    public IReadOnlyList<Element> Common { get; init; } = [];
    /// <summary>The paths join inside the package (<see cref="PackageCombiner"/>): the common network then starts with the peaking's wires and lead.</summary>
    public bool Joined { get; init; }
    public double Termination { get; init; } = 50;
    public double Vdd { get; init; } = 40;
    /// <summary>The peaking device's supply; null for the main's.</summary>
    public double? PeakingVdd { get; init; }
    public double Knee { get; init; }
    /// <summary>Each path's peak fundamental current, A.</summary>
    public IReadOnlyList<double> PeakCurrents { get; init; } = [];
    public double MainPeakCurrent { get => PeakCurrents[0]; init => PeakCurrents = Put(PeakCurrents, 0, value); }
    public double PeakingPeakCurrent { get => PeakCurrents[1]; init => PeakCurrents = Put(PeakCurrents, 1, value); }
    /// <summary>Each path's drive law; a path without one is driven as a main or a single device is.</summary>
    public IReadOnlyList<DriveLaw> Laws { get; init; } = [DriveLaw.Main()];
    public DriveLaw MainDrive { get => Laws[0]; init => Laws = Put(Laws, 0, value); }
    public DriveLaw PeakingDrive { get => Laws[1]; init => Laws = Put(Laws, 1, value); }
    /// <summary>A path's supply: a peaking device may have one of its own.</summary>
    public double Supply(int k) => k == 1 ? PeakingVdd ?? Vdd : Vdd;

    private static IReadOnlyList<T> Put<T>(IReadOnlyList<T> was, int k, T value)
    {
        var o = was.ToList();
        while (o.Count <= k) o.Add(value);
        o[k] = value;
        return o;
    }
    public required double SpecifiedPeak { get; init; }
    public double OboDb { get; init; } = 8;

    public StarNetwork Network() => new([.. Paths.Select(p => p.Elements(Centre))], Common, new Termination(Termination), Centre);

    public PaProblem Problem() => new()
    {
        Name = "with the networks",
        Centre = Centre,
        Devices = [.. Paths.Select((p, k) => new IdealDevice(p.Name, Supply(k), Knee, PeakCurrents[k]))],
        Drives = [.. Laws],
        Network = Network(),
        SpecifiedPeak = SpecifiedPeak,
        OboDb = OboDb,
    };

    /// <summary>The impedance the combining node sees towards the termination (§6.6: in phase 4 it is whatever the
    /// network gives, drawn against the phase-2 target).</summary>
    public Complex NodeLoad(double f)
    {
        var l = Element.Chain(Common, f, Centre);
        Complex zt = Termination;
        return (l.A * zt + l.B) / (l.C * zt + l.D);
    }
}
