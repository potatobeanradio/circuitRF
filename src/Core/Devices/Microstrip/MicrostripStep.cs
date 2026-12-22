namespace CircuitRF.Core.Devices.Microstrip;

/// <summary>
/// The junction where a microstrip line of width W2 meets a wider one, W1, end to end on one substrate: a series
/// inductance on the narrow side, then a shunt capacitance at the step's plane. The two lines keep their full lengths
/// up to the plane; this is what the junction adds to them.
/// <code>
///   C = Coe(W1) − Coe(W2)                              Coe(W) = Δl(W)·√εeff(W) / (c·Z0(W)), Δl the open-end extension
///   L = L′(W2)·(W1 − W2)·(0.0555 + 0.1125·W2/W1)      L′(W) = Z0(W)·√εeff(W) / c, the narrow line's inductance per metre
/// </code>
/// <para><b>C</b> is the wide line's open end with the narrow line's taken out of it: the fringing field the wide
/// strip's end face holds, less the part of that face the narrow strip covers. It needs no fit — against the planar
/// EM solver it is within 0-16 % at 10:1 and within 25 % at 5:1 on every board below.</para>
/// <para><b>L</b> is fitted to the planar EM solver: 15 steps of 2:1 to 12:1 on 0.51 mm of εr 3.66, 0.635 mm of
/// εr 9.9, 1.52 mm of εr 4.4 and 0.1 mm of εr 12.9, the narrow line 0.3 to 2.1 substrate heights wide. Each step's own
/// network was taken from the EM result by removing that run's own lines of each width, so the solver's line error
/// cancels. The two coefficients minimise the squared worst |ΔS| of each step to 2.5 GHz (10 GHz on the last board). In S
/// of the whole structure the model and EM agree within 0.007 to 2.5 GHz on the first two boards (the step alone moves S
/// by up to 0.13 there), within 0.022 on the thick one, and within 0.006 to 10 GHz on the last. The commonly published curve fit for this inductance, made at one narrow width, is up to 3× off on the
/// thick board.</para>
/// <para>Static Z0 and εeff throughout: the junction is geometry and does not move with frequency.</para>
/// </summary>
public static class MicrostripStep
{
    /// <summary>The widest step the inductance was fitted to; wider is evaluated the same way and said once.</summary>
    public const double MaxRatioChecked = 12.0;

    /// <summary>Widths within this fraction of each other are the same line: no step.</summary>
    public const double SameWidthTolerance = 1e-3;

    /// <summary>The series L (H) on the narrow side and the shunt C (F) of a step from <paramref name="wNarrowMeters"/> to
    /// <paramref name="wWideMeters"/> on a substrate <paramref name="hMeters"/> high of <paramref name="epsR"/>, with strip
    /// thickness <paramref name="tMeters"/>.</summary>
    public static (double L, double C) Compute(double wNarrowMeters, double wWideMeters, double hMeters, double tMeters, double epsR,
        MicrostripValidityReporter reporter)
    {
        if (wWideMeters < wNarrowMeters) (wNarrowMeters, wWideMeters) = (wWideMeters, wNarrowMeters);
        double ratio = wWideMeters / wNarrowMeters;
        if (ratio > MaxRatioChecked)
            reporter.ReportOnce("step-ratio",
                $"width step {ratio:0.#}:1 is wider than the 12:1 its inductance was checked to; it is evaluated the same way.");

        var (z2, e2) = HammerstadJensen.Compute(wNarrowMeters, hMeters, tMeters, epsR, reporter);
        var (z1, e1) = HammerstadJensen.Compute(wWideMeters, hMeters, tMeters, epsR, reporter);
        double c = OpenEnd(wWideMeters, hMeters, epsR, z1, e1, reporter) - OpenEnd(wNarrowMeters, hMeters, epsR, z2, e2, reporter);
        double lPerMetre = z2 * Math.Sqrt(e2) / MicrostripLoss.SpeedOfLight;
        double l = lPerMetre * (wWideMeters - wNarrowMeters) * (0.0555 + 0.1125 * wNarrowMeters / wWideMeters);
        return (l, Math.Max(c, 0.0));
    }

    /// <summary>The capacitance (F) of the open end of a strip <paramref name="wMeters"/> wide: the fringing field past its
    /// end, at the line's static Z0 and εeff. The same open end the step's capacitance is the difference of.</summary>
    public static double OpenEndCapacitance(double wMeters, double hMeters, double tMeters, double epsR,
        MicrostripValidityReporter reporter)
    {
        var (z, e) = HammerstadJensen.Compute(wMeters, hMeters, tMeters, epsR, reporter);
        return OpenEnd(wMeters, hMeters, epsR, z, e, reporter);
    }

    private static double OpenEnd(double w, double h, double epsR, double z0, double eeff, MicrostripValidityReporter? reporter)
        => MicrostripOpenEnd.Capacitance(MicrostripOpenEnd.Extension(w, h, epsR, eeff, reporter), eeff, z0);

    /// <summary>Whether two widths differ enough to be a step.</summary>
    public static bool IsStep(double w1, double w2)
        => w1 > 0 && w2 > 0 && Math.Abs(w1 - w2) > SameWidthTolerance * Math.Max(w1, w2);
}
