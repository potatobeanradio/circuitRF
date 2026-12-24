using CircuitRF.Core.Devices.Microstrip;

namespace CircuitRF.Core.Devices.Planar;

/// <summary>
/// The width a CPWG or SLIN needs for a Z₀ — bisection on ln W over the model ITSELF, so the inverse can
/// never disagree with the forward direction (the rule <see cref="HammerstadJensen.SynthesizeWidth"/>
/// states for MLIN). Z₀ falls monotonically as the strip widens with everything else held, which is all
/// a bisection needs. The line calculator, the parameter editor's Z0 field and placement defaults call
/// these, so all three agree on the width a Z₀ needs.
/// </summary>
public static class PlanarLineSynthesis
{
    /// <summary>The search spans W from this fraction of the substrate height…</summary>
    public const double MinWOverH = 1e-3;
    /// <summary>…to this multiple of it.</summary>
    public const double MaxWOverH = 100.0;

    /// <summary>
    /// W for <paramref name="targetZ0"/> on a line whose Z₀ at a width is <paramref name="z0Of"/>. A Z₀
    /// no width in the span reaches is reported on <paramref name="reporter"/> (and the nearer bound
    /// returned), never a silently clamped answer — a caller that must not write a wrong width checks
    /// the reporter.
    /// </summary>
    public static double SynthesizeWidth(Func<double, double> z0Of, double targetZ0, double hMeters,
        string modelName, MicrostripValidityReporter reporter, int iterations = 80)
    {
        double lo = Math.Log(MinWOverH * hMeters), hi = Math.Log(MaxWOverH * hMeters);
        double zLo = z0Of(Math.Exp(lo)), zHi = z0Of(Math.Exp(hi));
        if (targetZ0 > zLo || targetZ0 < zHi)
            reporter.CheckRange($"{modelName} (synthesis)", "targetZ0", targetZ0, zHi, zLo, "ohm");
        for (int i = 0; i < iterations; i++)
        {
            double mid = 0.5 * (lo + hi);
            if (z0Of(Math.Exp(mid)) > targetZ0) lo = mid; else hi = mid;
        }
        return Math.Exp(0.5 * (lo + hi));
    }

    /// <summary>
    /// As <see cref="SynthesizeWidth"/> for a Z₀ that costs a field solve: secant steps on ln Z₀ over ln W from a width near
    /// it, a handful of evaluations. Null when no width within 300 times <paramref name="start"/> gives the target.
    /// </summary>
    public static double? WidthFromSolves(Func<double, double> z0Of, double targetZ0, double start)
    {
        double x = Math.Log(start), at = x, slope = -0.5, error = Math.Log(z0Of(start) / targetZ0);
        for (int i = 0; i < 20 && Math.Abs(error) > 1e-6; i++)
        {
            double next = Math.Clamp(at - Math.Clamp(error / slope, -1.2, 1.2), x - Math.Log(300), x + Math.Log(300));
            if (next == at) break;
            double got = Math.Log(z0Of(Math.Exp(next)) / targetZ0), found = (got - error) / (next - at);
            // Z₀ falls as the strip widens; a slope that says otherwise is the mesh's step between two near widths
            if (found < -0.02) slope = found;
            (at, error) = (next, got);
        }
        return Math.Abs(error) < 1e-4 ? Math.Exp(at) : null;
    }

    /// <summary>The CPWG width for a static Z₀, the gap held.</summary>
    public static double CpwgWidth(double targetZ0, double g, double h, double t, double er, MicrostripValidityReporter reporter)
    {
        var quiet = new MicrostripValidityReporter("(CPWG synthesis search, not reported)");
        return SynthesizeWidth(w => GroundedCoplanar.Static(w, g, h, t, er, quiet).Z0, targetZ0, h,
                               GroundedCoplanar.ModelName, reporter);
    }

    /// <summary>The CPW width for a static Z₀, the gap held.</summary>
    public static double CpwWidth(double targetZ0, double g, double h, double t, double er, MicrostripValidityReporter reporter)
        => SynthesizeWidth(w => CoplanarWaveguide.At(0, w, g, h, t, er, 0, 0).Z0, targetZ0, h, "CPW", reporter);

    /// <summary>The SLIN width for a Z₀ (TEM, so static is every frequency).</summary>
    public static double SlinWidth(double targetZ0, double h1, double h2, double t, double er, MicrostripValidityReporter reporter)
        => SynthesizeWidth(w => Stripline.Z0Air(w, h1, h2, t) / Math.Sqrt(er), targetZ0, Math.Min(h1, h2),
                           Stripline.ModelName, reporter);

    /// <summary>The GSLIN width for a Z₀, the gap held.</summary>
    public static double GslinWidth(double targetZ0, double g, double h1, double h2, double t, double er, MicrostripValidityReporter reporter)
        => SynthesizeWidth(w => ShieldedCoplanar.Z0Air(w, g, h1, h2, t) / Math.Sqrt(er), targetZ0, Math.Min(h1, h2),
                           GroundedStriplineModel.TypeName, reporter);
}
