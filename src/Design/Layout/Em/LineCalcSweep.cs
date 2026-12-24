// A line over frequency as Tools ▸ Line Calculator and `circuitrf line` both show it: the field solve, the part's own formula at the
// same frequencies, and the crosstalk to a second line where one is asked for.

using System.Globalization;
using System.Text;
using CircuitRF.Design.Layout.Em.LineSolver;
using CircuitRF.Engine.Mom.LineSolver;
using RfCore;

namespace CircuitRF.Design.Layout.Em;

/// <summary>The crosstalk to a second line like the first, <paramref name="Centres"/> metres from it: S-parameter magnitudes.</summary>
public sealed record LineNeighbour(double Centres, double[] Near, double[] Far);

/// <param name="FromDc">The sweep was asked for from 0 Hz. It is solved from its next step: at 0 Hz only the loss and the S-parameters have
/// a value (<see cref="LineFieldSweepResult.DcS"/>), and the impedance and εeff have no limit.</param>
/// <param name="Formula">The formula's readings by label, over <paramref name="F"/>; null for a part whose formula is a field solve itself.</param>
public sealed record LineCalcSweep(bool Pair, bool FromDc, double[] F, double LengthM, LineFieldSweepResult Field,
    IReadOnlyDictionary<string, double[]>? Formula, LineNeighbour? Next)
{
    public const int UsualPoints = 101;
    private const double ReferenceOhms = 50;

    /// <summary>The frequencies solved, evenly spaced and without 0 Hz.</summary>
    public static double[] Frequencies(double from, double to, int points = UsualPoints)
    {
        if (!(from >= 0 && to > from)) throw TransmissionLineException.Refuse("frequency-range", "The sweep runs from zero or more to a higher frequency.");
        return [.. Enumerable.Range(0, points).Select(i => from + (to - from) * i / (points - 1)).Where(f => f > 0)];
    }

    /// <param name="centres">Centre to centre to a second line; null for the line alone.</param>
    /// <param name="draft">On the mesh for numbers that follow the mouse.</param>
    public static LineCalcSweep Run(LineCalcElement element, LineCalcValues given, LineBoardDetails details, double[] f, bool fromDc, double? centres,
        CancellationToken ct = default, bool draft = false)
    {
        var field = element.Sweep(given, details, f, ReferenceOhms, ct, draft);
        Dictionary<string, double[]>? formula = null;
        if (!element.FieldSolved)
        {
            var at = f.Select(x => element.Analyze(new(given.Keys.ToDictionary(k => k, k => k == "F" ? x : given[k]))).Readings.ToDictionary(r => r.Label, r => r.Value)).ToList();
            formula = at[0].Keys.ToDictionary(k => k, k => at.Select(a => a[k]).ToArray());
        }
        LineNeighbour? next = null;
        if (centres is { } apart)
        {
            var (near, far) = element.NeighbourCrosstalk(given, details, apart, f, ReferenceOhms, ct, draft);
            next = new(apart, near, far);
        }
        return new(field.MixedModeSnp is not null, fromDc, f, given["L"], field, formula, next);
    }

    public static IReadOnlyList<string> Columns(bool pair) => pair
        ? ["Freq_Hz", "Zdiff_Ohm", "Zodd_Ohm", "Zeven_Ohm", "Eeff_odd", "Eeff_even", "Rdiff_Ohm_per_m", "Ldiff_H_per_m", "Gdiff_S_per_m", "Cdiff_F_per_m",
            "Loss_metal_dB_per_m", "Loss_dielectric_dB_per_m", "Loss_dB_per_m"]
        : ["Freq_Hz", "Z0_Ohm", "Eeff", "R_Ohm_per_m", "L_H_per_m", "G_S_per_m", "C_F_per_m", "Loss_metal_dB_per_m", "Loss_dielectric_dB_per_m", "Loss_dB_per_m"];

    /// <summary>One frequency's values, in the order of <see cref="Columns"/>.</summary>
    public static double[] Row(LineFieldPoint p, bool pair) => pair
        ? [p.FreqHz, p.ZDiff, p.ZOdd, p.ZEven, p.EeffOdd, p.EeffEven, p.RPerM, p.LPerM, p.GPerM, p.CPerM, p.AlphaConductorDbPerM, p.AlphaDielectricDbPerM, p.AlphaTotalDbPerM]
        : [p.FreqHz, p.ZMag, p.Eeff, p.RPerM, p.LPerM, p.GPerM, p.CPerM, p.AlphaConductorDbPerM, p.AlphaDielectricDbPerM, p.AlphaTotalDbPerM];

    public static string Csv(LineFieldSweepResult sweep)
    {
        bool pair = sweep.MixedModeSnp is not null;
        var text = new StringBuilder(string.Join(',', Columns(pair))).Append('\n');
        foreach (var p in sweep.Points) text.Append(string.Join(',', Row(p, pair).Select(x => x.ToString("G9", CultureInfo.InvariantCulture)))).Append('\n');
        return text.ToString();
    }

    /// <summary>The line as a Touchstone file, from 0 Hz.</summary>
    public static string Touchstone(LineFieldSweepResult sweep)
    {
        using var text = new StringWriter(CultureInfo.InvariantCulture);
        TouchstoneIO.Write(sweep.SnpFromDc(), text);
        return text.ToString();
    }
}
