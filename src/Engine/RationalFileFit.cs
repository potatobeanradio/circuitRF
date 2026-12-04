// ================================================================
//  RationalFileFit.cs  —  a Touchstone file's rational fit as numbers, and as a
//  SPICE subcircuit (docs/design/sparameter-viewer.md, "The rational fit";
//  circuitrf snp --fit)
//
//  No second fitter. The fit is TransientRealization's own of the file over DC to
//  its highest frequency, from the same cache: the order chosen, DC extrapolated,
//  passivity checked and enforced exactly as a transient run does it. What this
//  adds is what a run keeps to itself: the largest |ΔS| and where, and where σmax
//  peaked before enforcement. The fit's passivity is the MODEL's; the data's own
//  is TouchstoneHealth's, and circuitrf check reports it.
// ================================================================

using System.Globalization;
using CircuitRF.Core.Netlist.Spice;
using CircuitRF.Diagnostics;
using CircuitRF.Engine.Modeling;
using CircuitRF.Engine.Transient;
using RfCore;

namespace CircuitRF.Engine;

/// <summary>A Touchstone file's rational fit: its order, its error, and its passivity before and after enforcement.</summary>
/// <param name="File">The file's name, never its path.</param>
/// <param name="Points">The file's own frequency points; the fit runs from DC to <paramref name="TopHz"/>, the highest.</param>
/// <param name="RelativeError">RMS of |S_fit − S| over the file's points, relative to the RMS of |S|: what the order is chosen on.</param>
/// <param name="MaxError">The largest |S_fit − S| of any entry at any of the file's points, at <paramref name="MaxErrorHz"/>.</param>
/// <param name="SigmaFitted">σmax(S) of the fit as fitted, on the passivity check grid and at s → ∞, at
/// <paramref name="SigmaFittedHz"/> (+∞ for s → ∞).</param>
/// <param name="Passivity">What enforcement did: σmax after, where, and the change of S. Null when the fit missed its tolerance
/// and was not enforced.</param>
/// <param name="Fitted">The fit before enforcement.</param>
/// <param name="Model">The passive fit; <paramref name="Fitted"/> when it was not enforced.</param>
public sealed record RationalFileFit(
    string File, int Ports, double Z0, int Points, double TopHz, int Order, double RelativeError, double Tolerance,
    double MaxError, double MaxErrorHz, double SigmaFitted, double SigmaFittedHz, PassivityReport? Passivity,
    RationalModel Fitted, RationalModel Model)
{
    /// <summary>Within its tolerance and passive: what a transient run would step, and what a subcircuit is written from.</summary>
    public bool Exportable => RelativeError <= Tolerance && Passivity is { Passive: true };

    /// <summary>Fits the file at <paramref name="path"/>. Null, with the reason in <paramref name="diagnostics"/>, when it cannot
    /// be fitted at all; a fit that misses its tolerance or cannot be made passive is returned and said.</summary>
    public static RationalFileFit? Of(string path, ICollection<Diagnostic> diagnostics)
    {
        string full = Path.GetFullPath(path), name = Path.GetFileName(full);
        SNP snp;
        try { snp = TouchstoneCache.Get(full); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or FormatException
                                      or ArgumentException or InvalidOperationException)
        {
            diagnostics.Add(RationalFitDiagnostics.Failed(name, ex.Message));
            return null;
        }
        int points = snp.FrequencyCount;
        double top = points > 0 ? snp.Frequencies.Max() : 0;
        if (VectorFit.MaxOrder(points, TransientRealization.Settings) < 1 || !(top > 0))
        {
            diagnostics.Add(RationalFitDiagnostics.TooFewPoints(name, points));
            return null;
        }
        if (snp.Z0PerPort is { } refs && refs.Distinct().Count() > 1)
        {
            diagnostics.Add(RationalFitDiagnostics.MixedReference(name));
            return null;
        }

        var e = TransientRealization.FitFile(full, top);
        if (e.Refusal is not null || e.Fitted is null || e.Model is null)
        {
            diagnostics.Add(RationalFitDiagnostics.Failed(name, e.Refusal ?? "no model"));
            return null;
        }
        if (snp.Frequencies.Min() > 0) diagnostics.Add(RationalFitDiagnostics.DcExtrapolated(name, Hz(snp.Frequencies.Min())));

        double maxErr = 0, maxAt = 0;
        for (int k = 0; k < e.Hz.Length; k++)
            for (int r = 0; r < e.Data.Length && e.Counted[k]; r++)
            {
                double d = (e.Fitted.EvaluateAtHz(r, e.Hz[k]) - e.Data[r][k]).Magnitude;
                if (d > maxErr) { maxErr = d; maxAt = e.Hz[k]; }
            }
        // the grid enforcement checked on: the samples fitted, to the top of the band
        var (sigma, sigmaAt) = RationalPassivity.SigmaMax(e.Fitted, e.Ports, RationalPassivity.Grid(e.Fitted, e.Hz, top));

        if (!(e.Error <= e.Tol))
            diagnostics.Add(RationalFitDiagnostics.ToleranceMissed(name, G(e.Error), e.Order, G(e.Tol)));
        else if (e.Passivity is { Passive: false } p)
            diagnostics.Add(RationalFitDiagnostics.NotPassive(name, Sigma(p.SigmaAfter), Where(p.WorstHz)));
        else if (e.Passivity is { } q && q.Perturbation > e.Tol)
            diagnostics.Add(RationalFitDiagnostics.PassivityChange(name, Sigma(q.SigmaBefore), G(q.Perturbation)));

        return new RationalFileFit(name, e.Ports, e.Z0, e.Points, top, e.Order, e.Error, e.Tol, maxErr, maxAt, sigma, sigmaAt,
                                   e.Passivity, e.Fitted, e.Model);
    }

    /// <summary>The passive fit as a <c>.subckt</c> (<see cref="SpiceDeckWriter.WriteSubcircuit"/>), named after the file, its
    /// header the file's name, the order, the error and the passivity — never a path. Null when it is not
    /// <see cref="Exportable"/>.</summary>
    public string? ToSubcircuit(string version)
    {
        if (!Exportable) return null;
        var p = Passivity!;
        string[] header =
        [
            $"circuitRF rational fit of {File}, written by circuitRF {version}",
            $"{Ports} port(s) p1..p{Ports} referred to pin ref, Z0 {G(Z0)} Ohm; order {Order}, fitted from DC to {Hz(TopHz)}",
            $"fit error: relative RMS {G(RelativeError)} over {Points} points (tolerance {G(Tolerance)}), largest |dS| {G(MaxError)} at {Hz(MaxErrorHz)}",
            p.Perturbation == 0
                ? $"passive as fitted: sigma max {Sigma(SigmaFitted)} {Where(SigmaFittedHz)}"
                : $"made passive: sigma max {Sigma(SigmaFitted)} {Where(SigmaFittedHz)} before, {Sigma(p.SigmaAfter)} after; S changed by {G(p.Perturbation)} (relative RMS)",
            "realised with R, C, E and G only (pole-residue states driven by the incident waves)",
        ];
        return SpiceDeckWriter.WriteSubcircuit(Path.GetFileNameWithoutExtension(File), Z0, Model.Poles,
                                               Model.Residues, Model.D, header);
    }

    internal static string G(double v) => v.ToString("G3", CultureInfo.InvariantCulture);
    internal static string Sigma(double v) => v.ToString("0.######", CultureInfo.InvariantCulture);
    internal static string Hz(double hz) => TransientRealization.Hz(hz);
    internal static string Where(double hz) => double.IsPositiveInfinity(hz) ? "at infinite frequency"
                                             : "at " + Hz(double.Parse(hz.ToString("G5", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture));
}

/// <summary>What <see cref="RationalFileFit.Of"/> says about a file it fits, as coded diagnostics.</summary>
public static class RationalFitDiagnostics
{
    public static Diagnostic TooFewPoints(string file, int points) => Diagnostic.Create(
        "snp.fit.too-few-points", DiagnosticSeverity.Error,
        "{file} has {points} frequency point(s); a rational fit needs at least two, one of them above DC.",
        ("file", file), ("points", points));

    public static Diagnostic MixedReference(string file) => Diagnostic.Create(
        "snp.fit.mixed-reference", DiagnosticSeverity.Error,
        "{file} refers its ports to different impedances; the fit and its subcircuit take one reference for every port. "
      + "Renormalise the file to one reference first.", ("file", file));

    /// <summary>The fitter's own refusal, carried as its sentence.</summary>
    public static Diagnostic Failed(string file, string why) => Diagnostic.Create(
        "snp.fit.failed", DiagnosticSeverity.Error,
        "{file} could not be fitted: {why}", ("file", file), ("why", why));

    public static Diagnostic DcExtrapolated(string file, string start) => Diagnostic.Create(
        "snp.fit.dc-extrapolated", DiagnosticSeverity.Info,
        "{file} starts at {start}; the fit takes its DC value from the two lowest points, as a transient run does.",
        ("file", file), ("start", start));

    public static Diagnostic ToleranceMissed(string file, string error, int order, string tolerance) => Diagnostic.Create(
        "snp.fit.tolerance-missed", DiagnosticSeverity.Error,
        "{file}'s rational fit reached a relative error of {error} at order {order}, against a tolerance of {tolerance}. "
      + "A fit outside its tolerance is not made passive and is not exported.",
        ("file", file), ("error", error), ("order", order), ("tolerance", tolerance));

    public static Diagnostic NotPassive(string file, string sigma, string where) => Diagnostic.Create(
        "snp.fit.not-passive", DiagnosticSeverity.Error,
        "{file}'s rational fit could not be made passive (sigma max {sigma} {where}), so it is not exported.",
        ("file", file), ("sigma", sigma), ("where", where));

    public static Diagnostic PassivityChange(string file, string sigma, string change) => Diagnostic.Create(
        "snp.fit.passivity-change", DiagnosticSeverity.Warning,
        "{file}'s fit was not passive (sigma max {sigma}) and was made passive by changing S by {change} (relative RMS over "
      + "its points); the passive model differs from the data by about that much.",
        ("file", file), ("sigma", sigma), ("change", change));
}
