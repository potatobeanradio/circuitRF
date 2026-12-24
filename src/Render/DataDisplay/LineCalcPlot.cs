// The Line Calculator's curves over frequency, drawn for its window and for `circuitrf line`.

using System.Globalization;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Engine.Mom.LineSolver;
using RfCore;

namespace CircuitRF.Render.DataDisplay;

public static class LineCalcPlot
{
    public const string Crosstalk = "Crosstalk", NextLine = "Crosstalk, next line", NextPair = "Crosstalk, next pair";

    private static readonly IReadOnlyList<string> LineCurves =
        ["Impedance", "Loss", "Effective εr", "S-parameters", "Resistance", "Inductance", "Conductance", "Capacitance", NextLine];
    private static readonly IReadOnlyList<string> PairCurves = [.. LineCurves.Take(4), Crosstalk, .. LineCurves.Skip(4).SkipLast(1), NextPair];
    private static readonly IReadOnlyList<string> CableCurves = [.. LineCurves.SkipLast(1)];

    /// <summary>What can be drawn of <paramref name="element"/>, which has a field.</summary>
    public static IReadOnlyList<string> Curves(LineCalcElement element) =>
        element.IsPair ? PairCurves : element.Part == LineCalcPart.Coaxial ? CableCurves : LineCurves;

    /// <summary>Draws <paramref name="curve"/> of <paramref name="s"/> in place of what is there. False, and an empty plot, where its values are not
    /// in the sweep: the next line's crosstalk without one.</summary>
    /// <param name="sameCurve">What is there is this curve, of a line that has changed.</param>
    public static bool Fill(Plot plot, LineCalcSweep s, string curve, string unitName, double unitMetres, bool sameCurve = false)
    {
        // An axis whose Autoscale is off keeps its range; a curve of another quantity has to be fitted once, or it would not be in it
        bool drawn = plot.Traces.Count > 0, fitX = plot.AutoscaleX || !drawn, fitY = plot.AutoscaleY || !drawn || !sameCurve;
        var kept = plot.Axes.Window;
        plot.Traces.Clear();
        double[] Of(Func<LineFieldPoint, double> value) => [.. s.Field.Points.Select(value)];
        double[]? Formula(string label, double per = 1) => s.Formula?.GetValueOrDefault(label)?.Select(x => x / per).ToArray();
        void Add(string label, double[]? y, bool formula = false) { if (y is not null) AddCurve(plot, s.F, y, formula ? label + ", formula" : label, formula); }
        // A curve with a value at 0 Hz, first when the sweep starts there
        void AddFromDc(string label, double atDc, double[]? y, bool formula = false)
        {
            if (y is null) return;
            if (s.FromDc) AddCurve(plot, [0, .. s.F], [atDc, .. y], formula ? label + ", formula" : label, formula);
            else Add(label, y, formula);
        }

        switch (curve)
        {
            case "Impedance" when s.Pair:
                Add("Ze", Of(p => p.ZEven)); Add("Ze", Formula("Ze"), true);
                Add("Zo", Of(p => p.ZOdd)); Add("Zo", Formula("Zo"), true);
                Add("Zdiff", Of(p => p.ZDiff)); Add("Zdiff", Formula("Differential, 2·Zo"), true);
                break;
            case "Impedance":
                Add("Z0", Of(p => p.ZMag)); Add("Z0", Formula("Z0"), true);
                break;
            case "Loss" when s.Pair:
                AddFromDc("Even mode", 0, Of(p => p.AlphaEvenDbPerM)); AddFromDc("Even mode", 0, Formula("Loss, even mode", s.LengthM), true);
                AddFromDc("Odd mode", 0, Of(p => p.AlphaTotalDbPerM)); AddFromDc("Odd mode", 0, Formula("Loss, odd mode", s.LengthM), true);
                AddFromDc("Odd mode, metal", 0, Of(p => p.AlphaConductorDbPerM)); AddFromDc("Odd mode, dielectric", 0, Of(p => p.AlphaDielectricDbPerM));
                break;
            case "Loss":
                AddFromDc("Total", 0, Of(p => p.AlphaTotalDbPerM)); AddFromDc("Total", 0, Formula("Loss over the length", s.LengthM), true);
                AddFromDc("Metal", 0, Of(p => p.AlphaConductorDbPerM)); AddFromDc("Dielectric", 0, Of(p => p.AlphaDielectricDbPerM));
                break;
            case "Effective εr" when s.Pair:
                Add("Even mode", Of(p => p.EeffEven)); Add("Even mode", Formula("Effective εr, even mode"), true);
                Add("Odd mode", Of(p => p.EeffOdd)); Add("Odd mode", Formula("Effective εr, odd mode"), true);
                break;
            case "Effective εr":
                Add("εeff", Of(p => p.Eeff)); Add("εeff", Formula("Effective εr"), true);
                break;
            case "Resistance": Add("R", Of(p => p.RPerM)); break;
            case "Inductance": Add("L", Of(p => 1e9 * p.LPerM)); break;
            case "Conductance": Add("G", Of(p => 1e3 * p.GPerM)); break;
            case "Capacitance": Add("C", Of(p => 1e12 * p.CPerM)); break;
            case Crosstalk:
                // Ports 1 and 2 are the driven line's ends, 3 and 4 the other's
                Add("Near end, S31", [.. Enumerable.Range(0, s.F.Length).Select(i => Db(s.Field.SingleEndedSnp[i][2, 0]))]);
                Add("Far end, S41", [.. Enumerable.Range(0, s.F.Length).Select(i => Db(s.Field.SingleEndedSnp[i][3, 0]))]);
                break;
            case NextLine or NextPair:
                if (s.Next is not { } n) return false;
                Add(s.Pair ? "Near end, Sdd31" : "Near end, S31", [.. n.Near.Select(DbOf)]);
                Add(s.Pair ? "Far end, Sdd41" : "Far end, S41", [.. n.Far.Select(DbOf)]);
                break;
            default:
                if (s.Pair)
                {
                    var dc = RFNetwork.SingleEndedToMixedMode(s.Field.DcS);
                    AddFromDc("Sdd21", Db(dc.Sdd[1, 0]), Of(p => Db(p.Sdd21)));
                    AddFromDc("Sdd11", Db(dc.Sdd[0, 0]), Of(p => Db(p.Sdd11)));
                    AddFromDc("Scc21", Db(dc.Scc[1, 0]), Of(p => Db(p.Scc21)));
                }
                else { AddFromDc("S21", Db(s.Field.DcS[1, 0]), Of(p => Db(p.S21))); AddFromDc("S11", Db(s.Field.DcS[0, 0]), Of(p => Db(p.S11))); }
                break;
        }
        string of = s.Pair ? ", differential" : "";
        plot.CustomTitleOn = true;
        plot.CustomTitle = curve switch
        {
            "Impedance" => "Impedance, Ω", "Loss" => "Loss, dB/m",
            "Resistance" => $"Resistance{of}, Ω/m", "Inductance" => $"Inductance{of}, nH/m",
            "Conductance" => $"Conductance{of}, mS/m", "Capacitance" => $"Capacitance{of}, pF/m",
            "S-parameters" or Crosstalk => string.Create(CultureInfo.InvariantCulture, $"{curve}, dB, {s.LengthM / unitMetres:G4} {unitName} long, 50 Ω"),
            NextLine or NextPair => string.Create(CultureInfo.InvariantCulture,
                $"{curve}, dB, {s.Next!.Centres / unitMetres:G4} {unitName} apart, {s.LengthM / unitMetres:G4} {unitName} long"),
            _ => curve,
        };
        plot.SetXScale(AxisScale.Linear);
        plot.Autoscale(force: true);
        // The curves clear of the frame
        var w = plot.Axes.Window;
        if (w.Width > 0 && w.Height > 0) w = new PlotRect(w.X, w.Y - 0.1 * w.Height, w.Width, 1.2 * w.Height);
        plot.Axes.Window = new PlotRect(fitX ? w.X : kept.X, fitY ? w.Y : kept.Y, fitX ? w.Width : kept.Width, fitY ? w.Height : kept.Height);
        return true;
    }

    private static double Db(System.Numerics.Complex x) => DbOf(x.Magnitude);
    private static double DbOf(double magnitude) => 20 * Math.Log10(Math.Max(magnitude, 1e-9));

    /// <summary>Each curve in the next colour, a formula's too: dashes alone are easy to miss where two curves lie close.</summary>
    private static void AddCurve(Plot plot, double[] f, double[] y, string label, bool dashed)
    {
        int index = TraceProperties.LineColorOrder[plot.Traces.Count % TraceProperties.LineColorOrder.Length];
        var trace = new Trace(new SNP([1e9], 1), MatrixType.S, 0, 0, DependentVarFormat.Real, secondaryAxis: false,
            new TraceProperties { LineColorIndex = index, MarkerColorIndex = index, FillColorIndex = index, LineType = dashed ? LineType.Dashed : LineType.Solid, Custom = false })
            { Label = label, CubeName = label, Expression = label, QuantityName = label };
        trace.SetCubeData(f, null, y, "freq", "Hz", PlotType.Rect, plot.FreqUnits, transformBaked: true);
        plot.Traces.Add(trace);
    }
}
