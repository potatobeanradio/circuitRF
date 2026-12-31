using System.Numerics;

namespace CircuitRF.PaDesign;

/// <summary>What one device's bias comes to: over the most current it gives, per mm of gate, and the part of each cycle it conducts at the peak.</summary>
/// <param name="OfMax">Quiescent over maximum current.</param>
/// <param name="PerMm">Quiescent current, A/mm.</param>
/// <param name="MaxPerMm">Peak drain current at the rated gate swing, A/mm.</param>
/// <param name="ConductionDeg">Conduction angle at the rated gate swing, degrees: 180 is class B, 360 class A.</param>
public sealed record BiasPoint(double OfMax, double PerMm, double MaxPerMm, double ConductionDeg)
{
    public string Class => ConductionDeg <= 180.5 ? "class B" : ConductionDeg < 200 ? "deep class AB" : ConductionDeg < 355 ? "class AB" : "class A";
}

/// <summary>Load and Class of an amplifier with one path: the bias, the load read off the device's contours, and the W/mm it gives there.</summary>
/// <param name="Device">The device the contours were read with, 10 mm wide: only ratios and values per mm are taken from it.</param>
/// <param name="Load">The chosen load at the generator over Ropt.</param>
public sealed record LoadClass(DriverSpec Device, DriverContours Contours, DriverPoint At, Complex Load, BiasPoint Bias)
{
    /// <summary>W per mm at the chosen load and compression.</summary>
    public double Density => At.PowerW / Device.WidthMm;
}

/// <summary>An amplifier with one device: class B to class AB into one load, from the evaluator's own parts. Its second harmonic is a termination at the generator.</summary>
public static class SinglePath
{
    /// <summary>The bias above threshold, over the rated gate swing, that gives a quiescent current of <paramref name="ofMax"/> of the maximum.</summary>
    public static double BiasFor(double ofMax) => ofMax / (1 - ofMax);

    public static BiasPoint Bias(double quiescent, ProcessSpec p)
    {
        double per = p.FundamentalPerMm / DriveLaw.Fundamental(1, -quiescent);     // A/mm per unit of gate swing over the rated one
        return new(quiescent / (1 + quiescent), quiescent * per, (1 + quiescent) * per, 2 * 180 / Math.PI * Math.Acos(-Math.Min(quiescent, 1)));
    }

    /// <summary>The class and load: <paramref name="slider"/> 0 at the load for most efficiency, 1 at the load for most power, both at
    /// <paramref name="compressionDb"/> dB of compression.</summary>
    public static LoadClass Class(ProcessSpec p, PerMm perMm, double centre, double quiescent, double slider, double compressionDb, Complex? load = null)
    {
        // the drain's load, power and efficiency at a gate voltage: Cgd is part of what the drain sees and feeds nothing back, or a small device's gain, which has
        // no end where it is not stable, would decide how hard it is driven
        perMm = perMm with { Cds = perMm.Cds + perMm.Cgd, Cgd = 0 };
        var s = DriverStage.MatchInput(new DriverSpec
        {
            Name = PaPath.SinglePath[0].Id, WidthMm = 10, Vdd = p.Supply, Centre = centre, PerMm = perMm, Knee = p.Knee, RoptOhmMm = p.RoptMm, DensityWPerMm = p.Density,
            Quiescent = quiescent, ConstantCompressionDb = compressionDb,
        });
        var c = DriverStage.Contours(s, centre);
        var z = load is { } typed ? typed * s.Ropt : DriverStage.Between(c, slider);
        return new(s, c, DriverStage.At(s, z, centre), z / s.Ropt, Bias(quiescent, p));
    }

    /// <summary>The evaluator's description of the amplifier: one current generator, quarter-wave sections from its load to 50 Ω.</summary>
    internal static PaProblem Ideal(ArchitectureSpec s, ProcessSpec p, double peak, double centre)
    {
        var y = 1 / s.Load;
        // a load that asks for less current than the device is rated for leaves it a knee as much smaller
        double knee = s.Knee ? p.Knee * Math.Min(1, y.Magnitude) : 0, swing = s.Knee ? p.Supply - knee : p.Swing;
        double scale = 2 * peak / (swing * swing * y.Real);            // siemens per unit of 1/Ropt
        var z = s.Load / scale;
        double w = 2 * Math.PI * centre;
        var chain = new List<Element>();
        if (Math.Abs(z.Imaginary) > 1e-6 * z.Magnitude) chain.Add(z.Imaginary > 0 ? Element.SeriesBranch(l: z.Imaginary / w) : Element.SeriesBranch(c: -1 / (w * z.Imaginary)));
        double ratio = Math.Log(50 / z.Real);
        for (int i = 0; i < s.MatchSections; i++) chain.Add(Element.Line(z.Real * Math.Exp(ratio * (i + 0.5) / s.MatchSections), 90, 0));
        return new PaProblem
        {
            Name = s.Name, Centre = centre, Devices = [new IdealDevice(PaPath.SinglePath[0].Id, swing + knee, knee, swing * y.Magnitude * scale)],
            Drives = [new DriveLaw { Law = ConductionLaw.ClassC, TurnOn = -s.Quiescent / Swing(s.Quiescent, Math.Min(1, y.Magnitude)) }],
            Network = new StarNetwork([[]], chain, new Termination(s.MatchSections > 0 ? 50 : z.Real), centre), SpecifiedPeak = peak, OboDb = s.OboDb,
        };
    }

    /// <summary>The gate swing, over the rated one, that gives <paramref name="fraction"/> of the rated fundamental current at a bias.</summary>
    private static double Swing(double quiescent, double fraction)
    {
        double want = fraction * DriveLaw.Fundamental(1, -quiescent), lo = 0, hi = 1;
        for (int i = 0; i < 60; i++) { double m = 0.5 * (lo + hi); if (DriveLaw.Fundamental(m, -quiescent) < want) lo = m; else hi = m; }
        return hi;
    }

    /// <summary>The second harmonic's termination at the generator, Ω, at <paramref name="f"/> (the fundamental): a reflection of 1 at <paramref name="phaseDeg"/> (180 a short, 0 an open;
    /// referred to Ropt) at the centre, from a short behind the least line that gives it, which is what moves it over a band.</summary>
    public static Complex SecondHarmonic(double phaseDeg, double ropt, double f, double centre)
    {
        double theta = ((180 - phaseDeg) % 360 + 360) % 360 / 2 * Math.PI / 180 * f / centre;
        return new Complex(0, ropt * Math.Clamp(Math.Tan(theta), -1e6, 1e6));
    }
}
