namespace CircuitRF.PaDesign;

/// <summary>Which power "back-off" means. The default is D-4's: measured from the specified peak.</summary>
public enum BackoffReference
{
    /// <summary>The same watts at every frequency: the specified peak less the back-off (D-4).</summary>
    SpecifiedPeak,
    /// <summary>The peak the amplifier reaches at that frequency less the back-off (§9.2's second view).</summary>
    ActualPeak,
    /// <summary>A fixed drive level, whatever power it gives. Shown only to compare with work that used it.</summary>
    FixedDrive,
}

/// <summary>One frequency of one §9.2 view.</summary>
/// <param name="Power">The CW power the efficiency is taken at, W: the specified peak less the back-off in the first
/// view, the actual peak less the back-off in the second, so the second view's points each stand for a different power.</param>
/// <param name="HeadroomDb">Actual peak over the specified peak, which is the peak the signal needs, dB.</param>
/// <param name="LacksHeadroom">Headroom below minus the tolerance: the signal's peaks are clipped here.</param>
/// <param name="AverageDelivered">Mean power the signal is delivered at, W, after any clipping.</param>
public sealed record ViewPoint(
    double Frequency, double Power, double PeakPower, double HeadroomDb, bool LacksHeadroom,
    double Efficiency, bool Reached, double AverageEfficiency, double AverageDelivered);

/// <summary>The two views of §9.2, from one grid.</summary>
public static class EfficiencyViews
{
    /// <summary>At output power (the default view): the specified peak less the back-off at every frequency, and the
    /// signal at the specified average (the specified peak less the signal's PAPR). The headroom is beside it, and a point short of it is marked.</summary>
    public static ViewPoint[] AtOutputPower(Grid g, SignalDistribution signal, double headroomToleranceDb = 1.0)
    {
        double lambda = Math.Pow(10, g.Problem.OboDb / 10), spec = g.Problem.SpecifiedPeak, crest = signal.Ratio.Max();
        var o = new ViewPoint[g.Nf];
        for (int fi = 0; fi < g.Nf; fi++)
        {
            double pk = g.PeakPower(fi), p = spec / lambda;
            var (e, ok) = g.EfficiencyAtPower(fi, p);
            var (av, del) = g.AverageEfficiency(fi, spec / crest, signal);
            double head = 10 * Math.Log10(pk / spec);
            o[fi] = new ViewPoint(g.Frequencies[fi], p, pk, head, head < -headroomToleranceDb, e, ok, av, del);
        }
        return o;
    }

    /// <summary>At back-off from the actual peak: each point's power is that frequency's own peak less the back-off,
    /// and is returned with it.</summary>
    public static ViewPoint[] AtBackoffFromActualPeak(Grid g, SignalDistribution signal)
    {
        double lambda = Math.Pow(10, g.Problem.OboDb / 10), spec = g.Problem.SpecifiedPeak, crest = signal.Ratio.Max();
        var o = new ViewPoint[g.Nf];
        for (int fi = 0; fi < g.Nf; fi++)
        {
            double pk = g.PeakPower(fi), p = pk / lambda;
            var (e, ok) = g.EfficiencyAtPower(fi, p);
            var (av, del) = g.AverageEfficiency(fi, pk / crest, signal);
            double head = 10 * Math.Log10(pk / spec);
            o[fi] = new ViewPoint(g.Frequencies[fi], p, pk, head, false, e, ok, av, del);
        }
        return o;
    }

    /// <summary>CW efficiency at the back-off, at each frequency, by the given reference.</summary>
    public static double EfficiencyAtBackoff(Grid g, int fi, double backoffDb, BackoffReference reference, double fixedDrive)
    {
        double lambda = Math.Pow(10, backoffDb / 10);
        return reference switch
        {
            BackoffReference.SpecifiedPeak => g.EfficiencyAtPower(fi, g.Problem.SpecifiedPeak / lambda).Efficiency,
            BackoffReference.ActualPeak => g.EfficiencyAtPower(fi, g.PeakPower(fi) / lambda).Efficiency,
            _ => g.EfficiencyAtDrive(fi, fixedDrive),
        };
    }
}

/// <summary>D-5's conditions. A bandwidth is never returned without them.</summary>
public sealed record BandwidthRule
{
    public double BackoffDb { get; init; } = 8;
    /// <summary>Lowest efficiency at the back-off that counts as inside the band. D-5's default is 60 % with ideal devices.</summary>
    public double EfficiencyFloor { get; init; } = 0.60;
    /// <summary>How far peak power may fall below the specified peak, dB. Infinity ignores peak power.</summary>
    public double PeakToleranceDb { get; init; } = 1.0;
    public BackoffReference Reference { get; init; } = BackoffReference.SpecifiedPeak;
    /// <summary>The drive used when <see cref="Reference"/> is <see cref="BackoffReference.FixedDrive"/>.</summary>
    public double FixedDrive { get; init; }
    public int Inputs { get; init; } = 1;

    public string Describe()
    {
        string where = Reference switch
        {
            BackoffReference.SpecifiedPeak => $"{BackoffDb:0.#} dB below the specified peak",
            BackoffReference.ActualPeak => $"{BackoffDb:0.#} dB below the actual peak at each frequency",
            _ => $"a fixed drive of {FixedDrive:0.###} of full drive",
        };
        string peak = double.IsPositiveInfinity(PeakToleranceDb) ? "peak power not checked" : $"peak power within {PeakToleranceDb:0.##} dB of the specified peak";
        return $"efficiency at {where} at least {100 * EfficiencyFloor:0.#} %, {peak}, {Inputs} input{(Inputs == 1 ? "" : "s")}";
    }
}

/// <summary>A contiguous band: its edges, its width as a fraction of the stated centre, and what ended it on each side.</summary>
public sealed record BandwidthResult(double Fraction, double Low, double High, double Centre, string LimitedBy, string Conditions);

/// <summary>The worst values inside a set of stated bands; the gaps between them do not count.</summary>
public sealed record BandsResult(double WorstEfficiency, double WorstEfficiencyAt, double WorstPeakDb, double WorstPeakAt, bool Pass, string Conditions);

/// <summary>Bandwidth by D-5's rule.</summary>
public static class Bandwidth
{
    /// <summary>The contiguous band around <paramref name="centre"/> where the back-off efficiency meets the floor and the
    /// peak power is within tolerance. Edges are interpolated between grid frequencies, so a fine grid is wanted.</summary>
    public static BandwidthResult Contiguous(Grid g, double centre, BandwidthRule rule)
    {
        var effMargin = new double[g.Nf];
        var peakMargin = new double[g.Nf];
        for (int fi = 0; fi < g.Nf; fi++)
        {
            effMargin[fi] = EfficiencyAt(g, fi, rule) - rule.EfficiencyFloor;
            peakMargin[fi] = double.IsPositiveInfinity(rule.PeakToleranceDb)
                ? 1
                : 10 * Math.Log10(g.PeakPower(fi) / g.Problem.SpecifiedPeak) + rule.PeakToleranceDb;
        }
        int c = 0;
        for (int fi = 1; fi < g.Nf; fi++) if (Math.Abs(g.Frequencies[fi] - centre) < Math.Abs(g.Frequencies[c] - centre)) c = fi;
        bool Ok(int i) => effMargin[i] >= 0 && peakMargin[i] >= 0;
        if (!Ok(c)) return new BandwidthResult(0, centre, centre, centre, effMargin[c] < 0 ? "back-off efficiency" : "peak power", rule.Describe());

        int lo = c, hi = c;
        while (lo > 0 && Ok(lo - 1)) lo--;
        while (hi < g.Nf - 1 && Ok(hi + 1)) hi++;
        var (fl, whyL) = lo == 0 ? (g.Frequencies[0], "the grid's edge") : Edge(lo, lo - 1);
        var (fh, whyH) = hi == g.Nf - 1 ? (g.Frequencies[^1], "the grid's edge") : Edge(hi, hi + 1);
        string limited = whyL == whyH ? whyL : (whyL.Contains("edge") ? whyH : whyH.Contains("edge") ? whyL : "both");
        return new BandwidthResult((fh - fl) / centre, fl, fh, centre, limited, rule.Describe());

        (double F, string Why) Edge(int inside, int outside)
        {
            double fIn = g.Frequencies[inside], fOut = g.Frequencies[outside];
            double best = 1;
            string why = "";
            foreach (var (m, name) in new[] { (effMargin, "back-off efficiency"), (peakMargin, "peak power") })
            {
                if (m[outside] >= 0) continue;
                double t = m[inside] / (m[inside] - m[outside]);
                if (t < best || why.Length == 0) { best = t; why = name; }
            }
            return (fIn + best * (fOut - fIn), why);
        }
    }

    /// <summary>The worst back-off efficiency and peak power over the grid frequencies that lie inside the bands.</summary>
    public static BandsResult WorstInBands(Grid g, IReadOnlyList<(double Low, double High)> bands, BandwidthRule rule)
    {
        double we = double.PositiveInfinity, weAt = 0, wp = double.PositiveInfinity, wpAt = 0;
        for (int fi = 0; fi < g.Nf; fi++)
        {
            double f = g.Frequencies[fi];
            if (!bands.Any(b => f >= b.Low * (1 - 1e-12) && f <= b.High * (1 + 1e-12))) continue;
            double e = EfficiencyAt(g, fi, rule);
            double p = 10 * Math.Log10(g.PeakPower(fi) / g.Problem.SpecifiedPeak);
            if (e < we) { we = e; weAt = f; }
            if (p < wp) { wp = p; wpAt = f; }
        }
        bool pass = we >= rule.EfficiencyFloor && (double.IsPositiveInfinity(rule.PeakToleranceDb) || wp >= -rule.PeakToleranceDb);
        string bandsText = string.Join(", ", bands.Select(b => $"{b.Low / 1e6:0}-{b.High / 1e6:0} MHz"));
        return new BandsResult(we, weAt, wp, wpAt, pass, $"worst inside {bandsText}; {rule.Describe()}");
    }

    private static double EfficiencyAt(Grid g, int fi, BandwidthRule rule)
        => EfficiencyViews.EfficiencyAtBackoff(g, fi, rule.BackoffDb, rule.Reference, rule.FixedDrive);
}
