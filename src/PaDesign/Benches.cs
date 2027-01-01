using System.Globalization;
using System.Numerics;

namespace CircuitRF.PaDesign;

/// <summary>A nonlinear model as the tool places it (§7.3): a composed model file, its base periphery and the finger
/// count it is placed at. The unit gate width stays fixed; fingers are added in parallel.</summary>
public sealed record ModelRef
{
    /// <summary>Absolute path of the model file the tool placed (its own copy in the workspace, §7.3).</summary>
    public required string File { get; init; }
    public required int Fingers { get; init; }
    /// <summary>Unit gate width, µm.</summary>
    public required double UnitWidthUm { get; init; }
    public bool SelfHeating { get; init; }
    public double WidthMm => Fingers * UnitWidthUm / 1000;
    /// <summary>Whether a finger is not as wide as the model's own.</summary>
    public bool OwnWidth { get; init; }
    public string Size => $"N={Fingers}{(OwnWidth ? $" W={(UnitWidthUm * 1e-6).ToString("R", System.Globalization.CultureInfo.InvariantCulture)}" : "")}";
}

/// <summary>Finger scaling (§7.3): the designer works in mm and dies, the tool writes the finger count.</summary>
public static class Scaling
{
    /// <summary>fingers per die = periphery / (dies × unit gate width), rounded to the process step (at least one step).</summary>
    public static int Fingers(double peripheryMm, int dies, double unitWidthUm, int step = 1)
    {
        if (dies < 1 || unitWidthUm <= 0 || step < 1) throw new ArgumentException("Dies, unit width and step must be positive.");
        double n = peripheryMm * 1000 / (dies * unitWidthUm);
        return Math.Max(step, (int)Math.Round(n / step, MidpointRounding.AwayFromZero) * step);
    }

    /// <summary>The periphery after rounding, mm.</summary>
    public static double Periphery(int fingers, int dies, double unitWidthUm) => fingers * dies * unitWidthUm / 1000;

    /// <summary>A model element's size rule (§7.3): scaled with the fingers by its own rule, kept fixed, or left out
    /// because a wire array or EM segment already holds it.</summary>
    public enum ElementRule { Scale, Fixed, Omit }

    /// <summary>The factor a rule gives an element at <paramref name="fingers"/> against the base count, for the rules
    /// of a composed model's network that depend on the finger count alone.</summary>
    public static double Factor(string rule, int fingers, int baseFingers) => rule switch
    {
        "perFinger" => (double)fingers / baseFingers,
        "perFingerInverse" => (double)baseFingers / fingers,
        "perPeriphery" => (double)fingers / baseFingers,
        "perPeripheryInverse" or "perWidthPerFingerInverse" => (double)baseFingers / fingers,
        _ => 1,
    };
}

/// <summary>The extraction benches of §7.3, written as circuitRF netlists. The tool keeps them in the workspace so they
/// can be inspected. Each drives the gate pin from a voltage source at the bias, feeds the drain through an ideal tank
/// that shorts every harmonic, and loads it at the fundamental with <c>Z</c>; the gate swing is swept.</summary>
public static class Benches
{
    private static string N(double v) => v.ToString("R", CultureInfo.InvariantCulture);

    /// <summary>The drain current over the gate voltage at the supply, no signal: read <c>Idq</c> (A) over vg.</summary>
    public static string Transfer(ModelRef m, double vdd, double lowV, double highV, double stepV, double tempC) => $"""
        ; PA Designer transfer bench: {Path.GetFileName(m.File)} at N={m.Fingers}, Vdd {N(vdd)} V
        temp={N(tempC)}
        vg={N(lowV)}
        Vdc:VG g 0 Vdc=vg
        Vdc:VD sup 0 Vdc={N(vdd)}
        IProbe:Id sup d
        ComposedFET:X1 g d 0 File="{m.File}" {m.Size} SelfHeating={(m.SelfHeating ? "true" : "false")}
        analysis DC1 type=dc
        analysis SW type=parametric_sweep Var=vg Start={N(lowV)} Stop={N(highV)} Step={N(stepV)} Inner=DC1
        measure Idq = DC1.I("Id")

        """;

    /// <summary>The gate voltages a transfer curve asks for: the main device's at <paramref name="idleMaPerMm"/> mA/mm, and the peaking device's so far
    /// below pinch-off (a fifteenth of that) that it turns on at <paramref name="turnOn"/> of the drive that takes it to <paramref name="fullMaPerMm"/>, or to
    /// four fifths of the curve's most where that is less. Null when
    /// the curve does not cross them.</summary>
    public static (double Main, double Peaking, double MainMaPerMm)? GateVoltages(IReadOnlyList<double> vgs, IReadOnlyList<double> amps, double widthMm, double present, double idleMaPerMm, double fullMaPerMm, double turnOn)
    {
        double[] i = [.. amps.Select(a => 1000 * Math.Abs(a) / widthMm)];
        double? At(double ma)
        {
            for (int k = 1; k < i.Length; k++)
                if (i[k - 1] < ma && i[k] >= ma && i[k - 1] > 0) return vgs[k - 1] + (vgs[k] - vgs[k - 1]) * Math.Log(ma / i[k - 1]) / Math.Log(i[k] / i[k - 1]);
            return null;
        }
        if (At(idleMaPerMm) is not { } main || At(idleMaPerMm / 15) is not { } pinch) return null;
        double top = At(Math.Min(fullMaPerMm, 0.8 * i.Max()))!.Value;
        int j = Math.Clamp(vgs.TakeWhile(v => v <= present).Count(), 1, vgs.Count - 1);
        double now = present <= vgs[0] ? i[0] : present >= vgs[^1] ? i[^1] : i[j - 1] + (i[j] - i[j - 1]) * (present - vgs[j - 1]) / (vgs[j] - vgs[j - 1]);
        return (main, pinch - turnOn / (1 - turnOn) * (top - pinch), now);
    }

    /// <summary>A drive sweep of <paramref name="points"/> gate swings from <paramref name="lowV"/> to
    /// <paramref name="highV"/> (V peak) into load <paramref name="z"/> at <paramref name="f"/>. Read: V("g",1), V("d",1),
    /// I("Ig",1), I("Id",1) and I("Id",0) at each point of the sweep over vn. With <paramref name="absorbF"/> (farads) a
    /// shunt inductance resonates that much of the drain's own capacitance at <paramref name="f"/>, as the design's first
    /// shunt inductance does (<see cref="Level2.FromLevel1"/>): the current generator then sees <paramref name="z"/>, not
    /// <paramref name="z"/> in parallel with the drain capacitance.</summary>
    public static string Sweep(ModelRef m, double f, double vdd, double vgs, Complex z, double lowV, double highV, int points, double absorbF = 0)
    {
        double step = points > 1 ? (highV - lowV) / (points - 1) : 1;
        string load = z.Imaginary switch
        {
            > 0 => $"L:LX r x L={N(z.Imaginary)}/w0\nR:RL x 0 R={N(Math.Max(z.Real, 1e-6))}",
            < 0 => $"C:CX r x C=1/(w0*{N(-z.Imaginary)})\nR:RL x 0 R={N(Math.Max(z.Real, 1e-6))}",
            _ => $"R:RL r 0 R={N(Math.Max(z.Real, 1e-6))}",
        };
        return $"""
            ; PA Designer level-2 extraction bench: {Path.GetFileName(m.File)} at N={m.Fingers}, Vgs {N(vgs)} V, Vdd {N(vdd)} V, load {N(z.Real)}{(z.Imaginary < 0 ? "-" : "+")}j{N(Math.Abs(z.Imaginary))} Ohm at {N(f)} Hz
            f0={N(f)}
            w0=2*pi*f0
            Xs=0.03
            vn={N(lowV)}
            V_1Tone:Vg gs 0 Freq=f0 V=vn Phase=0 Vdc={N(vgs)}
            IProbe:Ig gs g
            ComposedFET:X1 g d 0 tj File="{m.File}" {m.Size} SelfHeating={(m.SelfHeating ? "true" : "false")}
            IProbe:Id d d1
            Vdc:VS sup 0 Vdc={N(vdd)}
            L:LF sup d1 L=Xs/w0
            C:CT d1 0 C=1/(w0*Xs)
            C:CB d1 r C=1 mF
            {(absorbF > 0 ? $"L:LA r 0 L=1/(w0*w0*{N(absorbF)})\n" : "")}{load}
            analysis HB1 type=hb Tone=f0 MaxHarm=6 FFTOverSample=4 Tol=1e-7 DriveStepping=IfNecessary
            analysis SW type=parametric_sweep Var=vn Start={N(lowV)} Stop={N(highV)} Step={N(step)} Inner=HB1

            """;
    }

    /// <summary>The off-state bench: the gate held at its bias, the drain driven at <paramref name="f"/> from a source at
    /// the supply, its swing swept from <paramref name="lowV"/> to <paramref name="highV"/>. Read as <see cref="Sweep"/>.</summary>
    public static string DrainDriven(ModelRef m, double f, double vdd, double vgs, double lowV, double highV, int points)
    {
        double step = points > 1 ? (highV - lowV) / (points - 1) : 1;
        return $"""
            ; PA Designer level-2 extraction bench, drain driven: {Path.GetFileName(m.File)} at N={m.Fingers}, Vgs {N(vgs)} V, Vdd {N(vdd)} V at {N(f)} Hz
            f0={N(f)}
            vn={N(lowV)}
            Vdc:Vg gs 0 Vdc={N(vgs)}
            IProbe:Ig gs g
            ComposedFET:X1 g d 0 tj File="{m.File}" {m.Size} SelfHeating={(m.SelfHeating ? "true" : "false")}
            IProbe:Id d d1
            V_1Tone:Vd d1 0 Freq=f0 V=vn Phase=0 Vdc={N(vdd)}
            analysis HB1 type=hb Tone=f0 MaxHarm=6 FFTOverSample=4 Tol=1e-7 DriveStepping=IfNecessary
            analysis SW type=parametric_sweep Var=vn Start={N(lowV)} Stop={N(highV)} Step={N(step)} Inner=HB1

            """;
    }

    /// <summary>The loads of §7.3's sweep, Ω: from Ropt to the back-off load in equal ratios.</summary>
    public static Complex[] Loads(double ropt, double backoffRatio, int count = 3)
    {
        var z = new List<Complex>();
        for (int i = 0; i < count; i++) z.Add(ropt * Math.Pow(backoffRatio, count == 1 ? 0 : (double)i / (count - 1)));
        return [.. z];
    }
}
