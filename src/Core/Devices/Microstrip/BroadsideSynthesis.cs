using CircuitRF.Core.Devices.Coupled;
using CircuitRF.Diagnostics;

namespace CircuitRF.Core.Devices.Microstrip;

/// <summary>
/// Even/odd-mode impedances to a broadside pair on a given stack: the strip width W and the sideways offset O whose
/// modes, as BCLIN or MBCLIN solve them (<see cref="BroadsideCoupledPair"/>, the part's own model), are the asked Ze and
/// Zo, and the length λg/4 at their mean εeff. The stack fixes the strips' separation, so the offset is the coupling's
/// handle: strips one over the other couple most, and moving them apart sideways weakens it.
///
/// <para><b>The search.</b> A quasi-Newton method in (ln W, O) on ln √(Ze·Zo) and ln(Ze/Zo): the slopes are measured once and
/// then corrected by every solve, with halved steps until the residual falls, and the search is capped so a stack that
/// cannot give the pair is refused in bounded time. The solved impedance steps by up to about 0.1 % where the cell count of
/// the cross-section changes, so a pair met to <see cref="Resolution"/> that gets no closer is an answer. A coupling tighter
/// than the strips reach one over the other (O = 0) is a coded refusal, as is a pair the search does not reach.</para>
/// </summary>
public static class BroadsideSynthesis
{
    /// <summary>The residual, |Δln √(Ze·Zo)| + |Δln(Ze/Zo)|, below which only the cross-section's cell count may be left in it.</summary>
    private const double Resolution = 2e-3;
    private const int MostSolves = 60;

    /// <summary>The solved modes of strips <paramref name="w"/> wide, <paramref name="o"/> apart, on <paramref name="stack"/>,
    /// exactly as the part's model solves them.</summary>
    public static BroadsideModes ModesOf(double w, double o, BroadsideStack stack)
        => stack.Stripline
            ? new StriplineBroadsideCoupledModel(w, o, 1.0, stack.Hs, stack.Ha, stack.Hb, stack.Ta, stack.Tb, stack.EpsR,
                stack.SigmaSPerM, stack.TanD, "(broadside synthesis)").Modes
            : new MicrostripBroadsideCoupledModel(w, o, 1.0, stack.Hb, stack.Hs, stack.Ta, stack.Tb, stack.Hd, stack.EpsR,
                stack.SigmaSPerM, stack.TanD, "(broadside synthesis)").Modes;

    public static (double W, double O, double L, BroadsideModes Modes) Synthesize(double ze, double zo, double fHz,
        BroadsideStack stack, string part)
    {
        double z0 = Math.Sqrt(ze * zo), ratio = ze / zo, h = Math.Max(stack.Hb + stack.Tb + stack.Hs, stack.Hb);
        // Strips at heights that meet must be clear sideways, so for them y is the gap between their edges and not O
        bool beside = BroadsideGeometry.Overlap(1.0, 0.0, stack.Hs, stack.Ta, stack.Tb);
        double least = beside ? h / 200.0 : 0.0;
        double Offset(double lnW, double at) => beside ? Math.Exp(lnW) + at : at;
        int solves = 0;
        (double Mean, double Ratio) F(double lnW, double o)
        {
            solves++;
            var m = ModesOf(Math.Exp(lnW), Offset(lnW, o), stack);
            return (Math.Log(Math.Sqrt(m.Ze * m.Zo) / z0), Math.Log(m.Ze / m.Zo / ratio));
        }
        static double Size((double Mean, double Ratio) e) => Math.Abs(e.Mean) + Math.Abs(e.Ratio);

        double x = Math.Log(2.0 * h), y = Math.Exp(x) / (beside ? 8.0 : 2.0);
        var f = F(x, y);
        double a = 0, b = 0, c = 0, d = 0;   // ∂mean/∂x, ∂mean/∂y, ∂ratio/∂x, ∂ratio/∂y
        bool have = false, fresh = false;
        while (Size(f) > 1e-6 && solves < MostSolves)
        {
            if (!have)
            {
                // Wide enough that a step of the cell count between the two solves is small in the slope
                double dx = 5e-3, dy = 5e-3 * Math.Exp(x);
                var (p, q) = (F(x + dx, y), F(x, y + dy));
                (a, c, b, d) = ((p.Mean - f.Mean) / dx, (p.Ratio - f.Ratio) / dx, (q.Mean - f.Mean) / dy, (q.Ratio - f.Ratio) / dy);
                have = fresh = true;
            }
            double det = a * d - b * c;
            if (det == 0 || !double.IsFinite(det)) break;
            double stepX = Math.Clamp((b * f.Ratio - d * f.Mean) / det, -0.5, 0.5);
            double stepY = Math.Clamp((c * f.Mean - a * f.Ratio) / det, -Math.Exp(x), Math.Exp(x));
            bool close = Size(f) < Resolution, better = false;
            double t = 1.0, scale = Math.Exp(-2.0 * x);   // O is measured against W
            for (int tries = close ? 1 : 6; tries > 0 && !better; tries--, t /= 2)
            {
                double nx = Math.Clamp(x + t * stepX, Math.Log(h / 50.0), Math.Log(h * 50.0)), ny = Math.Max(least, y + t * stepY);
                double ex = nx - x, ey = ny - y, norm = ex * ex + scale * ey * ey;
                if (norm == 0) break;
                var tried = F(nx, ny);
                double missMean = (tried.Mean - f.Mean - a * ex - b * ey) / norm, missRatio = (tried.Ratio - f.Ratio - c * ex - d * ey) / norm;
                (a, b, c, d) = (a + missMean * ex, b + missMean * scale * ey, c + missRatio * ex, d + missRatio * scale * ey);
                if (better = Size(tried) < Size(f)) (x, y, f) = (nx, ny, tried);
            }
            if (better) { fresh = false; continue; }
            if (fresh || close) break;
            have = false;
        }
        if (Size(f) > Resolution && !beside && y == 0.0 && f.Ratio < 0)
            throw new ParameterRefusalException(Diagnostic.Create("device.coupled-line.broadside-too-tight",
                DiagnosticSeverity.Error, "{part}: {c} dB coupling needs strips closer than this stack's {hs} µm between the two "
              + "conductors; even one over the other they reach only {cmax} dB.", ("part", part),
                ("c", CoupledLineSynthesis.Decibels(CoupledLineSynthesis.Coupling(ze, zo))), ("hs", CoupledLineSynthesis.Microns(stack.Hs)),
                ("cmax", CoupledLineSynthesis.Decibels(MaxCoupling(Math.Exp(x), stack)))));
        if (Size(f) > Resolution)
            throw new ParameterRefusalException(Diagnostic.Create("device.coupled-line.broadside-unreached",
                DiagnosticSeverity.Error, "{part}: no broadside pair on this stack has Ze = {ze} ohm and Zo = {zo} ohm.",
                ("part", part), ("ze", Math.Round(ze, 2)), ("zo", Math.Round(zo, 2))));

        double w = PassivePlan.OnGrid(Math.Exp(x)), o = PassivePlan.OnGrid(Offset(x, y));
        var modes = ModesOf(w, o, stack);
        double l = PassivePlan.OnGrid(PlanarLineAngle.LengthMeters(0.5 * (modes.EeffE + modes.EeffO), Math.PI / 2.0, fHz));
        return (w, o, l, modes);
    }

    private static double MaxCoupling(double w, BroadsideStack stack)
    {
        var m = ModesOf(w, 0.0, stack);
        return CoupledLineSynthesis.Coupling(m.Ze, m.Zo);
    }
}
