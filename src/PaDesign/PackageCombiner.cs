using System.Numerics;

namespace CircuitRF.PaDesign;

/// <summary>
/// The two paths joined inside the package: the main's drain wires land on a line on a passive die, wires from its other end reach the peaking die's drain
/// pad, and that pad is the combining node. One output lead and one drain supply serve both devices.
/// </summary>
/// <param name="Width">The line's width, m.</param>
/// <param name="Length">The line between its two bond pads, m.</param>
/// <param name="Shift">How far its die stands from midway between the two, towards the peaking die, m: longer wires from the main, shorter ones onward.</param>
public sealed record PackageCombiner(double Width, double Length, double Shift = 0)
{
    /// <summary>The least it is left to the die beside it when it is moved, m.</summary>
    public const double Beside = 0.3e-3;
    /// <summary>Each bond pad along the line, and the least a pad is wide, m.</summary>
    public const double Pad = 0.3e-3, PadWidth = 0.4e-3;
    /// <summary>From a pad to the die's edge, m.</summary>
    public const double Margin = 0.05e-3;
    /// <summary>The passive die as the transistor process makes it (assumed): semi-insulating SiC, 100 µm, 4 µm of gold.</summary>
    public const double Er = 9.7, Thickness = 0.1e-3, Metal = 4e-6, Sigma = 4.1e7, TanD = 0.003;

    public double PadHeight => Math.Max(PadWidth, Width);
    public double DieWidth => Length + 2 * (Pad + Margin);
    public double DieHeight => PadHeight + 2 * Margin;

    /// <summary>The bar of the die plan: between the two dies' facing edges, its lead side level with theirs.</summary>
    public PartRect Bar(PartRect main, PartRect peaking, double sign)
    {
        double way = Math.Sign(peaking.X - main.X), a = main.X + way * main.W / 2, b = peaking.X - way * peaking.W / 2;
        double free = Math.Max(0, Math.Abs(b - a) / 2 - DieWidth / 2 - Beside);
        return new PartRect("main line", (a + b) / 2 + way * Math.Clamp(Shift, -free, free), sign * Math.Min(sign * main.Y + main.H / 2, sign * peaking.Y + peaking.H / 2) - sign * DieHeight / 2, DieWidth, DieHeight);
    }

    /// <summary>How the wires stand: <paramref name="count"/> from the main's drain pad to the line and <paramref name="onward"/> from it on to the peaking's, each foot (x0, y0, x1, y1), m,
    /// on the ends of the pads that face each other; and where that leaves the peaking's own wires to the lead and to its capacitor, as shares of its pad.</summary>
    /// <param name="aside">The side of the peaking die its capacitor stands on, 0 for before it.</param>
    public static ((double X0, double Y0, double X1, double Y1)[] In, (double X0, double Y0, double X1, double Y1)[] Onward, double[] Series, double[] Shunt) Feet(
        PartRect main, PartRect line, PartRect peaking, double sign, int count, int onward, int series, int shunt, double aside, double margin, double padIn)
    {
        double way = Math.Sign(peaking.X - main.X), pad = line.W / 2 - Margin - Pad / 2, room = line.H - 2 * Margin - 0.1e-3;
        var (own, sh) = aside != 0 ? PackagedPlacement.ShareBeside(onward + series, shunt, aside) : PackagedPlacement.Share(onward + series, shunt);
        // the wire to the capacitor beside the die stands at the pad's end too: it shares the bonding tool's room with the wires to the lead
        if (aside != 0 && shunt == 1) sh = [0.5 + aside * (0.5 - 0.1e-3 / (peaking.W - 2 * margin))];
        // nearest the line first
        double[] near = [.. own.OrderBy(q => way * q)];
        // three directions on one pad: to the line, to the lead, to the capacitor. Where even spacing leaves the bonding tool less than its room between two of them, each
        // array draws together; the wires over from the line rise the highest and get a little more
        double wide = peaking.W - 2 * margin, end = 0.1e-3, over = PackagedPlacement.ToolRoom + 0.04e-3, slots = onward + series + shunt - 3;
        double At(double share) => way * (share - 0.5) * wide + wide / 2;      // m from the pad's end by the line
        if (aside == way && onward > 0 && series > 0 && shunt > 0 && slots > 0
            && (At(near[onward]) - (onward == 1 ? end : At(near[onward - 1])) < over || sh.Min(At) - At(near[^1]) < PackagedPlacement.ToolRoom)
            && (wide - 2 * end - over - PackagedPlacement.ToolRoom) / slots is var pitch && pitch >= PackagedPlacement.LeastPitch)
        {
            double[] at = [.. Enumerable.Range(0, onward + series + shunt).Select(i => end + pitch * i + (i >= onward ? over - pitch : 0) + (i >= onward + series ? PackagedPlacement.ToolRoom - pitch : 0))];
            double[] shares = [.. at.Select(a => 0.5 + way * (a - wide / 2) / wide)];
            near = shares[..(onward + series)];
            sh = [.. shares[(onward + series)..].Order()];
        }
        double Y(int i, int n) => line.Y + sign * (0.5 - (i + 0.5) / n) * room;
        double On(PartRect die, double share) => die.X + (share - 0.5) * (die.W - 2 * margin);
        double Edge(PartRect die) => die.Y + sign * (die.H / 2 - padIn);
        // on the way over they draw together, and in one row along the pad the next would run through the foot of the one before it: they land side by side as they start.
        // The first stands at the pad's outer edge already, so the others go inward, on the pad
        double Aside(int i) => onward < 2 ? 0 : -sign * 0.09e-3 * i / (onward - 1);
        return ([.. Enumerable.Range(0, count).Select(i => (On(main, 0.5 + way * (0.5 - (i + 0.5) / Math.Max(count + 1, 3))), Edge(main), line.X - way * pad, Y(i, count)))],
            // the first at the very end of the peaking's pad, the way to it is the shorter; its own wires have the shares left
            [.. Enumerable.Range(0, onward).Select(i => (line.X + way * pad, Y(i, onward), i == 0 ? On(peaking, 0.5 - way * 0.5) + way * 0.1e-3 : On(peaking, near[i]), Edge(peaking) + Aside(i)))], [.. near[onward..].Order()], sh);
    }

    /// <summary>The line and its two pads for the linear network: impedance and degrees at <paramref name="centre"/> each, from a microstrip law of W/h and εr.</summary>
    public IReadOnlyList<Element> Elements(double centre, Func<double, double, (double Z, double Eeff)> microstrip, double q)
    {
        Element Piece(double w, double l)
        {
            var (z, eeff) = microstrip(w / Thickness, Er);
            return Element.Line(z, 360 * l * centre * Math.Sqrt(eeff) / 299792458, centre, q);
        }
        return [Piece(PadHeight, Pad), Piece(Width, Length), Piece(PadHeight, Pad)];
    }

    /// <summary><paramref name="d"/> with its paths joined at the peaking die's drain pad.</summary>
    /// <param name="wires">Inductance of the main's drain wires, of those on to the peaking die, and of the peaking's to the lead, H.</param>
    public static OutputDesign Join(OutputDesign d, IReadOnlyList<Element> line, (double In, double Out, double Lead) wires, double peakShunt, double mutual, IReadOnlyList<Element> board)
    {
        var p = d.Peaking;
        double w0 = 2 * Math.PI * d.Centre;
        Element Wire(double l) => Element.SeriesBranch(r: p.QL > 0 ? w0 * l / p.QL : 0, l: l);
        var lead = p.LeadC > 0 ? new[] { Element.ShuntBranch(c: p.LeadC / 2), Wire(p.LeadL), Element.ShuntBranch(c: p.LeadC / 2) } : [Wire(p.LeadL)];
        return d with
        {
            Joined = true,
            Main = d.Main with { Arrangement = Arrangement.SeriesWires, SeriesL = wires.In, LeadL = 0, LeadC = 0, WireM = 0, Lines = [.. line, Wire(wires.Out)], Bias = d.Main.Bias with { On = false }, Decoupling = d.Main.Decoupling with { On = false } },
            Peaking = p with { SeriesL = 0, LeadL = 0, LeadC = 0, WireM = mutual, ShuntL = peakShunt, Lines = [] },
            Common = [Wire(wires.Lead), .. lead, .. board],
        };
    }
}
