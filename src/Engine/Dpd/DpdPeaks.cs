using System;
using CircuitRF.Diagnostics;

namespace CircuitRF.Engine.Dpd;

/// <summary>
/// A signal whose peaks are above the most the amplifier gives (dpd.md §7). A DPD run of it is not wrong, it holds those peaks: one up
/// to <see cref="Slight"/> short always runs and says so; more is for the person to say, since the correction cannot make them.
/// </summary>
public static class DpdPeaks
{
    /// <summary>How short the peak power may be without asking, dB.</summary>
    public const double Slight = 0.1;

    /// <summary>How far the peaks are over <paramref name="mostDbm"/>, dB, 0 where they are not; to be run with the peaks held there.</summary>
    /// <exception cref="DpdRefusalException">Over <see cref="Slight"/>, and the answer is no or there is nobody to ask.</exception>
    public static double Short(string analysis, double carrierHz, double pavgDbm, double paprDb, double mostDbm, RunControl? control, Action<string>? note)
    {
        double peak = pavgDbm + paprDb, over = Math.Round(peak - mostDbm, 2);
        if (over <= 0) return 0;
        if (over > Slight && control?.Ask(new RunQuestion(
                string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Peak power is {over:0.0#} dB short at {carrierHz / 1e6:0.###} MHz"),
                string.Create(System.Globalization.CultureInfo.InvariantCulture, $"The signal peaks at {peak:0.00} dBm; this amplifier gives {mostDbm:0.00} dBm. DPD cannot restore those peaks."))) != true)
            throw new DpdRefusalException(DpdDiagnostics.PeaksAboveSaturation(analysis, peak, pavgDbm, paprDb, mostDbm));
        note?.Invoke(DpdDiagnostics.PeaksHeld(analysis, carrierHz, over, mostDbm).Render());
        return over;
    }
}
