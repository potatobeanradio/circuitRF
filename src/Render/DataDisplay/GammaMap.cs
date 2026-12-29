// ================================================================
//  GammaMap.cs  —  a two-port's gain as a map over the source or the load plane
//
//  A map is a contour trace whose ContourData.Map names one of four gains, read from the S of the
//  trace's own source at one frequency: Ga over Γs, Gp over ΓL, and Gt over Γs (ΓL = 0) or over ΓL
//  (Γs = 0). The contour renderer draws it like a loadpull contour; only the grid comes from here.
//
//  Γ is on port 1's real reference, both ports renormalised to it, as the Data Display's stability
//  circles are, so a map and a stability circle of the same source share one plane.
// ================================================================

using System;
using System.Linq;
using System.Numerics;
using CircuitRF.Diagnostics;
using NumFlat;
using RfCore;
using RfCore.Data;
using RfCore.Loadpull;

namespace CircuitRF.Render.DataDisplay;

/// <summary>The gain a map shows, and the plane it is drawn over.</summary>
public enum GammaMapMetric
{
    /// <summary>Available gain Ga over Γs, the load conjugately matched.</summary>
    AvailableGain,
    /// <summary>Operating power gain Gp over ΓL, the source conjugately matched.</summary>
    OperatingGain,
    /// <summary>Transducer gain Gt over Γs, with ΓL = 0.</summary>
    TransducerGainSource,
    /// <summary>Transducer gain Gt over ΓL, with Γs = 0.</summary>
    TransducerGainLoad,
}

public static class GammaMap
{
    /// <summary>Grid points per side over [−1, 1]², the loadpull fill's density. Four maps build in well under a
    /// second together (SmithOverlaysTests).</summary>
    public const int Resolution = 81;

    /// <summary>The dB span a map shows below its top; anything lower is drawn as the bottom of it.</summary>
    public const double SpanDb = 20;

    /// <summary>Bands in the heat-map fill: enough that the colour reads as continuous.</summary>
    public const int HeatBands = 32;

    public static readonly GammaMapMetric[] All = Enum.GetValues<GammaMapMetric>();

    /// <summary>The metric's name on the card, the menu and the plot's title.</summary>
    public static string Label(GammaMapMetric m) => m switch
    {
        GammaMapMetric.AvailableGain        => "Ga over Γs",
        GammaMapMetric.OperatingGain        => "Gp over ΓL",
        GammaMapMetric.TransducerGainSource => "Gt over Γs (ΓL = 0)",
        _                                   => "Gt over ΓL (Γs = 0)",
    };

    /// <summary>
    /// The gain (linear) at <paramref name="gamma"/>, or NaN where it is not defined: outside the unit circle, or
    /// where either port sees |Γin| ≥ 1 or |Γout| ≥ 1 with the map's own terminations (Ga's load is Γout*, Gp's
    /// source is Γin*, and Gt's other port is matched).
    /// </summary>
    public static double GainAt(Mat<Complex> s, GammaMapMetric m, Complex gamma)
    {
        if (gamma.Magnitude > 1) return double.NaN;
        Complex gs, gl;
        switch (m)
        {
            case GammaMapMetric.AvailableGain:        gs = gamma; gl = Complex.Conjugate(Gout(s, gs)); break;
            case GammaMapMetric.OperatingGain:        gl = gamma; gs = Complex.Conjugate(Gin(s, gl)); break;
            case GammaMapMetric.TransducerGainSource: gs = gamma; gl = 0; break;
            default:                                  gs = 0; gl = gamma; break;
        }
        if (!(Gin(s, gl).Magnitude < 1) || !(Gout(s, gs).Magnitude < 1)) return double.NaN;
        return m switch
        {
            GammaMapMetric.AvailableGain => TwoPortCircles.AvailableGainAt(s, gamma),
            GammaMapMetric.OperatingGain => TwoPortCircles.OperatingGainAt(s, gamma),
            _                            => TransducerGain(s, gs, gl),
        };
    }

    /// <summary>Gt = |S21|²(1 − |Γs|²)(1 − |ΓL|²) / |(1 − S11Γs)(1 − S22ΓL) − S12S21ΓsΓL|².</summary>
    public static double TransducerGain(Mat<Complex> s, Complex gs, Complex gl)
    {
        var d = (1 - s[0, 0] * gs) * (1 - s[1, 1] * gl) - s[0, 1] * s[1, 0] * gs * gl;
        return Sq(s[1, 0]) * (1 - Sq(gs)) * (1 - Sq(gl)) / Sq(d);
    }

    private static Complex Gin(Mat<Complex> s, Complex gl) => s[0, 0] + s[0, 1] * s[1, 0] * gl / (1 - s[1, 1] * gl);
    private static Complex Gout(Mat<Complex> s, Complex gs) => s[1, 1] + s[0, 1] * s[1, 0] * gs / (1 - s[0, 0] * gs);
    private static double Sq(Complex z) => z.Real * z.Real + z.Imaginary * z.Imaginary;

    /// <summary>10·log10, −∞ for a gain of zero or less and NaN for NaN.</summary>
    public static double Db(double linear) => double.IsNaN(linear) ? double.NaN
        : linear > 0 ? 10 * Math.Log10(linear) : double.NegativeInfinity;

    /// <summary>
    /// The map in dB on a <paramref name="res"/>² grid over [−1, 1]²: <c>Lines</c> blank outside |Γ| = 1, <c>Fill</c>
    /// run one cell past it so the fill reaches the chart's edge, and <c>Top</c>, the highest value shown. Ga and Gp
    /// grow without bound towards a stability circle, so they are held at the two-port's maximum gain (MAG, or MSG
    /// when it is not unconditionally stable); every value is held within <see cref="SpanDb"/> below the top.
    /// </summary>
    public static (SurfaceGrid Lines, SurfaceGrid Fill, double Top) Grids(Mat<Complex> s, GammaMapMetric m, int res = Resolution)
    {
        var axis  = Enumerable.Range(0, res).Select(i => -1 + 2.0 * i / (res - 1)).ToArray();
        double past = 2 * Math.Sqrt(2) / (res - 1);
        var lines = new double[res * res];
        var fill  = new double[res * res];
        double top = double.NegativeInfinity;
        for (int yi = 0, k = 0; yi < res; yi++)
            for (int xi = 0; xi < res; xi++, k++)
            {
                var g = new Complex(axis[xi], axis[yi]);
                double r = g.Magnitude;
                // Past the rim the value is the rim's, where every one of these gains falls to zero.
                double v = r <= 1 ? Db(GainAt(s, m, g)) : r <= 1 + past ? Db(GainAt(s, m, g / r)) : double.NaN;
                fill[k]  = v;
                lines[k] = r <= 1 ? v : double.NaN;
                if (r <= 1 && double.IsFinite(v)) top = Math.Max(top, v);
            }

        if (m is GammaMapMetric.AvailableGain or GammaMapMetric.OperatingGain)
            top = Math.Min(top, Db(RFNetwork.MaxGainLinear(s)));
        double floor = top - SpanDb;
        foreach (var a in new[] { lines, fill })
            for (int k = 0; k < a.Length; k++)
                if (!double.IsNaN(a[k])) a[k] = Math.Clamp(a[k], floor, top);
        return (new SurfaceGrid(axis, axis, lines), new SurfaceGrid(axis, axis, fill, ClipRadius: 1.0), top);
    }

    /// <summary>
    /// A new map trace on <paramref name="network"/> (the source at <paramref name="sourcePath"/>) at frequency
    /// index <paramref name="freqIndex"/>: the heat-map fill with labelled lines every dB below the top.
    /// </summary>
    public static Trace NewTrace(string? sourcePath, string? sourceRef, SNP network, GammaMapMetric metric, int freqIndex)
    {
        var trace = new Trace(new SNP([1e9], 1), MatrixType.S, 0, 0, DependentVarFormat.Db)
        {
            SourcePath  = sourcePath,
            SourceRef   = sourceRef,
            ContourData = new ContourData
            {
                Map              = metric,
                MetricName       = "Gain",
                FreqIndex        = freqIndex,
                LevelMode        = ContourLevelMode.Range,
                ShowFill         = true,
                SelectedFillKind = ContourFillKind.HeatMap,
                ColorMap         = ContourColorMap.Hot,
                DrawLabels       = true,
                LabelSpacing     = 1.0,    // about two labels a ring: a map's rings crowd towards the rim
                DisplayMxp       = false,
                DisplayMxe       = false,
            },
        };
        Rebuild(trace, network, PlotType.Smith, resetLevels: true);
        return trace;
    }

    /// <summary>
    /// The frequency index a new map takes: the first marker's on <paramref name="plot"/>, else the middle of the sweep.
    /// </summary>
    public static int DefaultFrequencyIndex(SNP network, Plot plot)
    {
        var f = network.Frequencies;
        var marker = plot.Traces.Where(t => !t.IsContourTrace).SelectMany(t => t.Markers)
                         .FirstOrDefault(mk => mk.Freq >= f[0] && mk.Freq <= f[^1]);
        if (marker is null) return f.Length / 2;
        int best = 0;
        for (int i = 1; i < f.Length; i++)
            if (Math.Abs(f[i] - marker.Freq) < Math.Abs(f[best] - marker.Freq)) best = i;
        return best;
    }

    /// <summary>
    /// Fills a map trace's grids, levels and marker hook from <paramref name="network"/> at its frequency. With
    /// <paramref name="resetLevels"/>, the Range levels are set to a line every dB for the six dB below the top. A source with no
    /// two-port, or a plot that is not over Γ, draws nothing and says why on the card.
    /// </summary>
    public static void Rebuild(Trace trace, SNP? network, PlotType plotType, bool resetLevels = false)
    {
        if (trace.ContourData is not { Map: { } metric } cd) return;
        if (plotType is not (PlotType.Smith or PlotType.Polar))
        {
            ContourResolve.ClearGrid(cd);
            cd.Status = GammaMapDiagnostics.NotGammaPlane().Render();
            return;
        }
        if (network is null || network.IsEmpty || network.Ports < 2)
        {
            ContourResolve.ClearGrid(cd);
            cd.Status = GammaMapDiagnostics.NotTwoPort(System.IO.Path.GetFileName(trace.SourcePath) ?? "").Render();
            return;
        }

        network = RFNetwork.ToOneReference(network);
        var s2 = NetworkMetrics.TwoPortUniformReal(network.Matrices, RFNetwork.Z0Array(network.Z0, network.Ports), 1, 2);
        int fi = Math.Clamp(cd.FreqIndex, 0, s2.Length - 1);
        var s  = s2[fi];
        var (lines, fill, top) = Grids(s, metric);

        if (resetLevels && double.IsFinite(top))
        {
            cd.LevelStep  = 1;
            cd.LevelStop  = Math.Floor(top);
            cd.LevelStart = cd.LevelStop - 5;
        }
        cd.Status       = null;
        cd.Grid         = lines;
        cd.FillGrid     = fill;
        cd.Scatter      = null;
        cd.GammaPlane   = true;
        cd.MapFrequency = network.Frequencies[fi];
        cd.Levels       = ContourResolve.LevelsFor(lines, cd);
        cd.FillLevels   = ContourExtractor.LevelsBetween(fill, HeatBands);
        cd.MxpCoord     = null;
        cd.MxeCoord     = null;
        cd.NearestNode  = null;
        cd.EvaluateMetric = (gamma, _) => Db(GainAt(s, metric, gamma));
    }
}

/// <summary>Why a gain map draws nothing, as coded diagnostics: the line its trace card shows.</summary>
public static class GammaMapDiagnostics
{
    public static Diagnostic NotTwoPort(string source) => Diagnostic.Create(
        "display.gain-map.not-two-port", DiagnosticSeverity.Warning,
        "No map: {source} has no two-port S-parameters to map.", ("source", source));

    public static Diagnostic NotGammaPlane() => Diagnostic.Create(
        "display.gain-map.not-gamma-plane", DiagnosticSeverity.Warning,
        "No map: a gain map is drawn over Γ, on a Smith or polar chart.");
}
