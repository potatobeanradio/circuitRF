using System.Numerics;

namespace CircuitRF.PaDesign;

/// <summary>One drive of a measured load-pull at one load, at the file's reference plane, per mm of the measured device:
/// gate and drain swing (V peak), the fundamental drain current and the DC drain current (A/mm), the AM-PM against the
/// first drive (°, NaN when the file has none) and the input impedance (Ω, NaN when the file has none).</summary>
public sealed record LoadPullPoint(double PavlW, double PoutW, double GateSwing, double DrainSwing, double Current, double Dc, double AmPmDeg, Complex Zin);

/// <summary>A drive sweep into one load of a load-pull file: the load (Ω at the measured device) and its points in rising drive.</summary>
public sealed record LoadPullSweep(Complex Load, IReadOnlyList<LoadPullPoint> Points);

/// <summary>What a load-pull file can give level 2 (§7.3, R-doh6-3), and what it cannot. A file records powers, gains,
/// the DC bias currents, the load, often the input impedance and the transducer phase change (AM-PM) — never the phase of
/// the drain current to the gate voltage, and never the device with its gate at bias and the drain driven. So from one the
/// tool can take |I1| against gate swing and load, the DC current, the input capacitance under drive and the AM-PM; not
/// the absolute phase of I1, Cgd, Cds or the off-state admittance, which stay the model's (or level 1's).</summary>
public static class LoadPull
{
    /// <summary>One point from a file's numbers: load <paramref name="zl"/> Ω, available and output power W, power gain
    /// <paramref name="gpDb"/>, input impedance <paramref name="zin"/> Ω (NaN: none), DC drain current A, AM-PM °, for a
    /// device of <paramref name="widthMm"/> mm. The gate swing needs the input impedance: |vg|² = 2·Pin / Re(1/Zin), with
    /// Pin = Pout / Gp; without it the gate swing is NaN.</summary>
    public static LoadPullPoint Point(Complex zl, double pavlW, double poutW, double gpDb, Complex zin, double idc, double ampmDeg, double widthMm)
    {
        double i = zl.Real > 0 && poutW > 0 ? Math.Sqrt(2 * poutW / zl.Real) : 0;
        double pin = poutW / Math.Pow(10, gpDb / 10);
        double g = double.IsFinite(zin.Real) && zin.Magnitude > 0 ? (1 / zin).Real : double.NaN;
        double vg = g > 0 && pin > 0 ? Math.Sqrt(2 * pin / g) : double.NaN;
        return new LoadPullPoint(pavlW, poutW, vg, zl.Magnitude * i, i / widthMm, idc / widthMm, ampmDeg, zin);
    }

    /// <summary>What <paramref name="cubes"/> (the names a load-pull file was read into) holds for level 2, and what level 2
    /// cannot take from it: two short lists, for the panel.</summary>
    public static (IReadOnlyList<string> Can, IReadOnlyList<string> Cannot) Holds(IReadOnlyCollection<string> cubes)
    {
        bool zin = cubes.Contains("Zin_real") && cubes.Contains("Zin_imag"), gp = cubes.Contains("Gp_dB");
        var can = new List<string>();
        var cannot = new List<string>();
        (zin && gp ? can : cannot).Add("|I1| against gate swing and load");
        (cubes.Contains("BiasILoad") ? can : cannot).Add("DC current");
        (zin ? can : cannot).Add("Cin under drive");
        (cubes.Contains("AMPM_deg") ? can : cannot).Add("AM-PM");
        cannot.Add("phase of I1 to the gate");
        cannot.Add("Cgd, Cds");
        cannot.Add("off-state admittance");
        return (can, cannot);
    }
}
