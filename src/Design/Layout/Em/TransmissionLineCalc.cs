// Tools ▸ Line Calc's arithmetic: a line's dimensions to its impedance and phase, and back, on a substrate the user
// TYPES. LineCalculator answers the same question for a technology's layer; this one needs no technology.
//
// Microstrip, CPWG and stripline are the MLIN, CPWG and SLIN a run stamps, elaborated by LineCalculator and asked their
// own LineParameters, so a line sized here simulates as sized. The coplanar line with no plane below it and the coaxial line
// are the CPW and COAX models, asked directly.
//
// Synthesis finds the root of the ANALYSIS itself at the frequency, so the two directions cannot disagree.

using System.Globalization;
using CircuitRF.Core.Design;
using CircuitRF.Core.Devices;
using CircuitRF.Core.Devices.Microstrip;
using CircuitRF.Core.Devices.Planar;
using CircuitRF.Diagnostics;
using static CircuitRF.Design.Layout.Em.TransmissionLineException;

namespace CircuitRF.Design.Layout.Em;

public enum TransmissionLineKind { Microstrip, Coplanar, GroundedCoplanar, Stripline, Coaxial, GroundedStripline }

/// <summary>The dimension <see cref="TransmissionLineCalc.Synthesize"/> changes to reach an impedance.</summary>
public enum LineDimension { Width, Gap, OuterDiameter }

/// <summary>A line's cross-section and what it is made of, base SI.</summary>
/// <param name="W">Strip width; a coaxial line's inner diameter.</param>
/// <param name="G">Coplanar gap, each side.</param>
/// <param name="D">A coaxial line's outer diameter.</param>
/// <param name="H">Substrate height; for a stripline, the distance between its planes, the strip centred.</param>
/// <param name="T">Conductor thickness.</param>
/// <param name="Below">A stripline's height over its lower plane when it is not centred.</param>
/// <param name="Offset">How far a coaxial line's pin is off centre.</param>
public sealed record TransmissionLineSpec(
    TransmissionLineKind Kind, double W, double G, double D, double H, double T, double Er, double TanD, double Sigma, double? Below = null, double Offset = 0);

/// <summary>What <see cref="TransmissionLineCalc.Analyze"/> found at one frequency.</summary>
public sealed record TransmissionLineResult(double Z0, double Eeff, double LossDbPerM, double FreqHz, IReadOnlyList<string> Warnings)
{
    public double WavelengthM => MicrostripLoss.SpeedOfLight / (FreqHz * Math.Sqrt(Eeff));
    public double PhaseDeg(double lengthM) => PlanarLineAngle.AngleRad(Eeff, lengthM, FreqHz) * 180 / Math.PI;
    public double LengthM(double phaseDeg) => PlanarLineAngle.LengthMeters(Eeff, phaseDeg * Math.PI / 180, FreqHz);
}

/// <summary>A line that cannot exist, or an impedance no dimension reaches. The message is for the user.</summary>
public sealed class TransmissionLineException(Diagnostic why) : Exception(why.Render())
{
    public Diagnostic Diagnostic { get; } = why;

    /// <summary>A refusal of this family: <paramref name="id"/> under <c>line-calc.</c>, numbers already rounded for reading.</summary>
    public static TransmissionLineException Refuse(string id, string template, params (string Name, object? Value)[] args) =>
        new(Diagnostic.Create("line-calc." + id, DiagnosticSeverity.Error, template, args));

    /// <summary><paramref name="v"/> to four digits.</summary>
    internal static string Digits(double v) => v.ToString("G4", CultureInfo.InvariantCulture);
}

public static class TransmissionLineCalc
{
    private const double DbPerNeper = 8.685889638065035;

    /// <summary>Synthesis looks for a dimension between these multiples of H.</summary>
    public const double MinOverH = 1e-3, MaxOverH = 100;

    /// <summary>The dimensions synthesis may change for <paramref name="kind"/>, the usual one first.</summary>
    public static IReadOnlyList<LineDimension> Adjustable(TransmissionLineKind kind) => kind switch
    {
        TransmissionLineKind.Coplanar or TransmissionLineKind.GroundedCoplanar or TransmissionLineKind.GroundedStripline => [LineDimension.Width, LineDimension.Gap],
        TransmissionLineKind.Coaxial => [LineDimension.Width, LineDimension.OuterDiameter],
        _ => [LineDimension.Width],
    };

    public static TransmissionLineResult Analyze(TransmissionLineSpec s, double freqHz)
    {
        Check(s, freqHz);
        switch (s.Kind)
        {
            case TransmissionLineKind.Coaxial:
                return Result(new CoaxialLineModel(s.W, s.D, 0, s.Er, s.Sigma, s.TanD, "line calculator", offsetMeters: s.Offset), freqHz);
            case TransmissionLineKind.Coplanar:
                return Result(new UngroundedCoplanarLineModel(s.W, s.G, 0, s.H, s.T, s.Er, s.Sigma, s.TanD, "line calculator"), freqHz);
            default:
            {
                string component = s.Kind switch
                {
                    TransmissionLineKind.Microstrip       => "MLIN",
                    TransmissionLineKind.GroundedCoplanar => "CPWG",
                    TransmissionLineKind.GroundedStripline => "GSLIN",
                    _                                     => "SLIN",
                };
                var (model, refusal) = LineCalculator.ModelAt(component, s.W, s.G, Substrate(s), freqHz);
                if (model is null) throw Refuse("no-answer", "{why}", ("why", refusal ?? component));
                return Result(model.Line, freqHz, model.Warnings);
            }
        }
    }

    /// <summary><paramref name="s"/> with <paramref name="adjust"/> changed so that Z0 at <paramref name="freqHz"/> is
    /// <paramref name="z0"/>.</summary>
    public static TransmissionLineSpec Synthesize(TransmissionLineSpec s, double freqHz, double z0, LineDimension adjust)
    {
        if (!(z0 > 0) || !double.IsFinite(z0)) throw Refuse("not-positive", "{name} must be greater than zero.", ("name", "Z0"));
        if (!Adjustable(s.Kind).Contains(adjust)) adjust = LineDimension.Width;

        if (s.Kind == TransmissionLineKind.Coaxial)
        {
            // (a² + b² − c²) / 2ab = cosh(2πZ0√εr/η) solved for either diameter
            double u = Math.Cosh(2 * Math.PI * z0 * Math.Sqrt(s.Er) / PlanarLineLoss.Eta0), c = 2 * s.Offset;
            var coax = adjust == LineDimension.Width
                ? s with { W = (s.D * s.D - c * c) / (s.D * u + Math.Sqrt(s.D * s.D * (u * u - 1) + c * c)) }
                : s with { D = s.W * u + Math.Sqrt(s.W * s.W * (u * u - 1) + c * c) };
            Check(coax, freqHz);
            return coax;
        }

        TransmissionLineSpec At(double x) => adjust == LineDimension.Width ? s with { W = x } : s with { G = x };
        double Error(double lnX) => Math.Log(Analyze(At(Math.Exp(lnX)), freqHz).Z0 / z0);
        Check(At(s.H), freqHz);

        // Walk out from H both ways until the sign changes: the dispersive Z0 of a very wide line turns back up, and a
        // search from the ends could close on that second root.
        double floor = Math.Log(MinOverH * s.H), ceiling = Math.Log(MaxOverH * s.H), step = Math.Log(2);
        double lo = Math.Log(s.H), hi = lo, eLo = Error(lo), eHi = eLo;
        double least = eLo, most = eLo;
        bool found = eLo == 0;
        while (!found && (lo > floor || hi < ceiling))
        {
            if (lo > floor)
            {
                double x = Math.Max(lo - step, floor), e = Error(x);
                (least, most) = (Math.Min(least, e), Math.Max(most, e));
                if (e * eLo <= 0) { (hi, eHi, lo, eLo, found) = (lo, eLo, x, e, true); break; }
                (lo, eLo) = (x, e);
            }
            if (hi < ceiling)
            {
                double x = Math.Min(hi + step, ceiling), e = Error(x);
                (least, most) = (Math.Min(least, e), Math.Max(most, e));
                if (e * eHi <= 0) { (lo, eLo, hi, eHi, found) = (hi, eHi, x, e, true); break; }
                (hi, eHi) = (x, e);
            }
        }
        if (!found)
            throw Refuse("impedance-unreached", "No dimension gives {z0} Ω: this line reaches about {lo} to {hi} Ω. " +
                "Change H, εr or the dimension that is kept.",
                ("z0", Digits(z0)), ("lo", Digits(z0 * Math.Exp(least))), ("hi", Digits(z0 * Math.Exp(most))));

        // Bisection to the last useful digit: 60 halvings of a factor of two.
        for (int i = 0; i < 60 && hi - lo > 1e-13; i++)
        {
            double mid = 0.5 * (lo + hi), e = Error(mid);
            if (e * eLo > 0) (lo, eLo) = (mid, e); else hi = mid;
        }
        return At(Math.Exp(0.5 * (lo + hi)));
    }

    private static TransmissionLineResult Result(IPlanarLineModel model, double freqHz) =>
        Result(model.LineParameters(freqHz), freqHz, [.. model.DrainWarnings().Select(w => w.Message)]);

    private static TransmissionLineResult Result(MicrostripLineParameters p, double freqHz, IReadOnlyList<string> warnings) =>
        new(p.Z0, p.Eeff, DbPerNeper * p.AlphaNpPerM, freqHz, warnings);

    /// <summary>The substrate parameters the component takes, as a schematic's extraction would write them.</summary>
    private static IReadOnlyList<ParameterAssignment> Substrate(TransmissionLineSpec s)
    {
        static ParameterAssignment P(string name, double v) => new(name, v.ToString("R", CultureInfo.InvariantCulture));
        double below = s.Below ?? (s.H - s.T) / 2;
        ParameterAssignment[] height = s.Kind is TransmissionLineKind.Stripline or TransmissionLineKind.GroundedStripline ? [P("H1", s.H - s.T - below), P("H2", below)] : [P("H", s.H)];
        return [.. height, P("T", s.T), P("Er", s.Er), P("Sigma", s.Sigma), P("TanD", s.TanD)];
    }

    private static void Check(TransmissionLineSpec s, double freqHz)
    {
        static void Positive(double v, string name)
        {
            if (!(v > 0) || !double.IsFinite(v)) throw Refuse("not-positive", "{name} must be greater than zero.", ("name", name));
        }
        bool coax = s.Kind == TransmissionLineKind.Coaxial;
        Positive(freqHz, "The frequency");
        Positive(s.W, coax ? "The inner diameter" : "W");
        Positive(s.Sigma, "The conductivity");
        if (!(s.Er >= 1)) throw Refuse("er-below-one", "εr must be 1 or more.");
        if (!(s.TanD >= 0)) throw Refuse("negative", "{name} cannot be negative.", ("name", "tan δ"));
        if (coax)
        {
            Positive(s.D, "The outer diameter");
            if (s.W >= s.D) throw Refuse("coaxial-inside-out", "The inner diameter must be smaller than the outer diameter.");
            if (!(s.Offset >= 0)) throw Refuse("negative", "{name} cannot be negative.", ("name", "Pin offset"));
            if (2 * s.Offset >= s.D - s.W) throw Refuse("coaxial-pin-touches", "The pin touches the outer conductor. Pin offset must be smaller.");
            return;
        }
        Positive(s.H, "H");
        if (!(s.T >= 0)) throw Refuse("negative", "{name} cannot be negative.", ("name", "T"));
        if (Adjustable(s.Kind).Contains(LineDimension.Gap)) Positive(s.G, "G");
        if (s.Kind is TransmissionLineKind.Stripline or TransmissionLineKind.GroundedStripline && s.T >= s.H)
            throw Refuse("strip-too-thick", "T must be smaller than H, the distance between the planes.");
    }
}
