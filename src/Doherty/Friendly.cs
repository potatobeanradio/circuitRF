using System.Numerics;

namespace CircuitRF.Doherty;

/// <summary>What §7.4's report is computed from: the part's output chain from the current generator to its lead (Cds
/// included), its off-state admittance at the generator, and the two-way it would serve.</summary>
public sealed record FriendlyInput
{
    /// <summary>The part's inside, generator first: Cds, wires, in-package capacitor, lead.</summary>
    public required IReadOnlyList<Element> Inside { get; init; }
    /// <summary>The device's off-state admittance at the generator: Cds + Cgd and its loss.</summary>
    public required Func<double, Complex> OffAdmittance { get; init; }
    /// <summary>The ideal two-way the part is judged in; its devices set Ropt and its peaking turn-on the break point.</summary>
    public required DohertyProblem TwoWay { get; init; }
    public required double Low { get; init; }
    public required double High { get; init; }
    public BandwidthRule Rule { get; init; } = new();
}

/// <summary>§7.4's answers, in its order.</summary>
public sealed record FriendlyReport(
    double LengthDeg, double MainTotalDeg, double MainLeftDeg, double PeakTotalDeg, double PeakLeftDeg, string Role,
    double OffGamma, double OffParallelOhm, double OffRotationDeg, double OffLossW, double BreakVoltage,
    Complex LeadLoadPeak, Complex LeadLoadBackoff, double CeilingMain, double CeilingBare, string Change, double ChangeGain,
    string Verdict);

/// <summary>Is this part Doherty friendly (§7.4)? At one frequency every lossless inside can be completed; what an
/// unsuitable part costs is bandwidth, so the report is about bandwidth.</summary>
public static class Friendly
{
    public static FriendlyReport Report(FriendlyInput i)
    {
        var p = i.TwoWay;
        double f0 = p.Centre;
        double ropt = p.Devices[0].SwingLimit / p.Devices[0].PeakCurrent;
        double roptP = p.Devices[1].SwingLimit / p.Devices[1].PeakCurrent;
        double alpha = p.Devices[1].PeakCurrent / p.Devices[0].PeakCurrent;

        // 1-2. Length used, and what is left to the next working total.
        double len = Chain.LengthDeg(i.Inside, f0, f0, ropt);
        double mainTotal = len <= 90 ? 90 : len <= 270 ? 270 : 450;
        double peakTotal = len < 0.5 ? 0 : len <= 180 ? 180 : 360;

        // 3. Role.
        string role = len <= 90 ? "either; inverted also"
            : len <= 180 ? "peaking (as main it needs 270°)"
            : "neither without a 270° path";

        // 4. Off-state at the lead: how close to an open, its rotation over the band, and the loss at the break point.
        var m0 = Chain.At(i.Inside, f0, f0);
        Complex Gamma(double f)
        {
            var z = Chain.LookingBack(Chain.At(i.Inside, f, f0), i.OffAdmittance(f));
            return (z - roptP) / (z + roptP);
        }
        var g0 = Gamma(f0);
        double gm = g0.Magnitude;
        double parallel = gm < 1 ? roptP * (1 + gm) / (1 - gm) : double.PositiveInfinity;
        double toOpen = -g0.Phase * 180 / Math.PI;               // line that turns it to an open at the centre
        if (toOpen < 0) toOpen += 360;
        toOpen /= 2;
        double own = Unwrap(Gamma(i.Low).Phase - Gamma(i.High).Phase) * 180 / Math.PI;
        double rotation = Math.Abs(own) + 2 * toOpen * (i.High - i.Low) / f0;
        var grid = Evaluator.Solve(p, [f0], Evaluator.Linspace(0.02, 1, 50));
        double brk = p.Drives[1].TurnOn > 0 ? p.Drives[1].TurnOn : 1 / Math.Sqrt(TwoWay.Lambda(p.OboDb));
        int xb = Math.Clamp((int)Math.Round((brk - 0.02) / 0.02), 0, grid.Nx - 1);
        double vbreak = grid.Voltage[grid.Index(0, xb) * grid.Nd + 1].Magnitude;
        if (vbreak <= 0) vbreak = grid.Voltage[grid.Index(0, xb) * grid.Nd + 0].Magnitude;
        double loss = 0.5 * vbreak * vbreak * i.OffAdmittance(f0).Real;

        // 5. The loads at the lead that put Ropt and the back-off load on the generator.
        var leadPeak = Chain.LoadAtFarEnd(m0, ropt);
        var leadBack = Chain.LoadAtFarEnd(m0, ropt * (1 + alpha));

        // 6. Bandwidth ceiling with a single external line of the best impedance, beside the bare die (Cds absorbed).
        double ceiling = Ceiling(i, i.Inside, mainTotal);
        var bare = new List<Element>(i.Inside.Take(1));
        double cds = bare.Count == 1 && bare[0].Kind == ElementKind.Shunt ? bare[0].C : 0;
        if (cds > 0) bare.Add(Element.ShuntBranch(l: 1 / Math.Pow(2 * Math.PI * f0, 2) / cds));
        double ceilingBare = Ceiling(i, bare, 90);

        // 7. Which inside value, lowered by a quarter, raises the ceiling most.
        string change = "none";
        double gain = 0;
        for (int k = 1; k < i.Inside.Count; k++)
        {
            var e = i.Inside[k];
            Element? less = e.Kind switch
            {
                ElementKind.Series when e.L > 0 => e with { L = e.L * 0.75 },
                ElementKind.Shunt when e.C > 0 && e.L == 0 => e with { C = e.C * 0.75 },
                ElementKind.Shunt when e.L > 0 => e with { L = e.L * 0.75 },
                _ => null,
            };
            if (less is null) continue;
            var inside = i.Inside.ToList();
            inside[k] = less;
            double l2 = Chain.LengthDeg(inside, f0, f0, ropt);
            double c2 = Ceiling(i, inside, l2 <= 90 ? 90 : l2 <= 270 ? 270 : 450);
            if (c2 - ceiling > gain) { gain = c2 - ceiling; change = Describe(e, k); }
        }

        string supports = double.IsNaN(ceiling) ? "needs more than one line outside" : $"supports {100 * ceiling:0} % at {p.OboDb:0.#} dB";
        string verdict = $"As a main device this part {supports}; its inside uses " +
            $"{len:0}°, so the board must add {mainTotal - len:0}° to reach {mainTotal:0}°." +
            (change != "none" ? $" {change} 25 % lower gives {100 * (ceiling + gain):0} %." : "") +
            $" The bare die: {100 * ceilingBare:0} %.";
        return new FriendlyReport(len, mainTotal, mainTotal - len, peakTotal, peakTotal - len, role, gm, parallel, rotation,
            loss, vbreak, leadPeak, leadBack, ceiling, ceilingBare, change, gain, verdict);
    }

    private static string Describe(Element e, int index) => e.Kind == ElementKind.Series
        ? $"Series L {e.L * 1e9:0.###} nH (element {index + 1})"
        : e.L > 0 ? $"Shunt L {e.L * 1e9:0.###} nH (element {index + 1})" : $"Shunt C {e.C * 1e12:0.##} pF (element {index + 1})";

    private static double Unwrap(double a)
    {
        while (a > Math.PI) a -= 2 * Math.PI;
        while (a < -Math.PI) a += 2 * Math.PI;
        return a;
    }

    /// <summary>The contiguous bandwidth (D-5) with the part as main. The board adds one line that makes inside + line a
    /// pure inverter at the centre (A = D = 0, the only line that does), the node is set so the main sees Ropt at peak,
    /// and the peaking device, ideal and direct, meets the node through an ideal transformer to its own Ropt. NaN when
    /// no line completes the inverter. Of the two lines that do, the one giving <paramref name="totalDeg"/> is taken.</summary>
    private static double Ceiling(FriendlyInput i, IReadOnlyList<Element> inside, double totalDeg)
    {
        var p = i.TwoWay;
        double f0 = p.Centre;
        double ropt = p.Devices[0].SwingLimit / p.Devices[0].PeakCurrent;
        double roptP = p.Devices[1].SwingLimit / p.Devices[1].PeakCurrent;
        double alpha = p.Devices[1].PeakCurrent / p.Devices[0].PeakCurrent;
        var m = Chain.At(inside, f0, f0);
        double a = m.A.Real, d = m.D.Real, b = m.B.Imaginary, c = m.C.Imaginary;
        double z0, theta;
        if (Math.Abs(b) < 1e-9 * ropt && Math.Abs(c) * ropt < 1e-9) { z0 = ropt; theta = 90; }
        else
        {
            double z2 = d * b / (a * c);
            if (!(z2 > 0) || !double.IsFinite(z2)) return double.NaN;
            z0 = Math.Sqrt(z2);
            theta = Math.Atan2(a * z0, b) * 180 / Math.PI;
            if (theta < 0) theta += 180;
        }
        if (z0 < 0.1 * ropt || z0 > 20 * ropt) return double.NaN;
        var best = (Deg: theta, Err: double.MaxValue);
        foreach (double t in new[] { theta, theta + 180, theta + 360 })
        {
            double err = Math.Abs(Chain.LengthDeg([.. inside, Element.Line(z0, t)], f0, f0, ropt) - totalDeg % 360);
            if (err < best.Err) best = (t, err);
        }
        var path = new List<Element>(inside) { Element.Line(z0, best.Deg) };
        var total = Chain.At(path, f0, f0);
        double zt = total.B.Magnitude;
        double rl = zt * zt / (ropt * (1 + alpha));
        double n = Math.Sqrt(rl * (1 + alpha) / alpha / roptP);
        var net = new StarNetwork([path, [Element.IdealTransformer(n)]], [], new Termination(rl), f0);
        var g = Evaluator.Solve(p with { Network = net }, Evaluator.Linspace(f0 * 0.6, f0 * 1.4, 81), Architecture.Drives);
        return Bandwidth.Contiguous(g, f0, i.Rule).Fraction;
    }
}
