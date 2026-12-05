using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using RfCore.Loadpull;
using Xunit;

namespace RfCore.Tests.Loadpull;

/// <summary>
/// Brief PK-4, R-pk4-6 — the scalar power-sweep file (<c>.sat</c>): one load's drive-up with its source and load
/// terminations stated at f0 and 2f0. Invented numbers: the gain expands from 12 dB to a 13 dB peak, then compresses.
/// </summary>
public sealed class ScalarPowerSweepTests
{
    private static readonly double[] Gain = [12.0, 12.5, 13.0, 12.6, 11.8, 10.9, 9.7, 8.5, 7.2];

    private static string Sat(int rows)
    {
        var sb = new StringBuilder();
        sb.Append("! Frequency: 10 GHz\n");
        sb.Append("! Char.Impedances = Source: 50 + 0j Ohm   Load: 50 + 0j Ohm\n");
        sb.Append("! Load Frequencies = F0: 10 GHz   F1: 20 GHz\n");
        sb.Append("! Load Impedances (Polar) = F0: 0.500<40.0(deg)  F1: 0.600<-170.0(deg)\n");
        sb.Append("! Load Impedances = F0: 55.0 + j80.0  F1: 14.0 - j4.0\n");
        sb.Append("! Source Frequencies = F0: 10 GHz   F1: 20 GHz\n");
        sb.Append("! Source Impedances (Polar) = F0: 0.650<60.0(deg)  F1: 0.700<-100.0(deg)\n");
        sb.Append("! Source Impedances = F0: 30.0 + j70.0  F1: 14.0 - j35.0\n");
        sb.Append("! Reference Plane = DUT\n");
        sb.Append("! --------------------------------------------------------\n");
        sb.Append("! TITLES:  V1[V]  V2[V]  I1[uA]  I2[mA]  Pin[dBm]  Pout[dBm]  Gain[dB]  PAEff[%]  Psource[dBm]  |GL@F0|  PhiL@F0[deg]  |GL@F1|  PhiL@F1[deg]  OutEff[%]\n");
        sb.Append("! --------------------------------------------------------\n");
        for (int p = 0; p < rows; p++)
        {
            double pin = -15 + 3 * p;
            sb.Append(string.Join("  ", new[] { -0.4, 3.5, -0.85 + 0.1 * p, 4.6 + 2 * p, pin, pin + Gain[p], Gain[p], 2.6 + 5 * p, pin - 18, 0.5, 40.0, 0.6, -170.0, 2.8 + 5 * p }
                .Select(v => v.ToString("R", CultureInfo.InvariantCulture)))).Append('\n');
        }
        return sb.ToString();
    }

    [Fact]
    public void AScalarSweep_ReadsWithItsHarmonicTerminations_AndGivesPoutAtCompressionFromThePeakGain()
    {
        string dir = Directory.CreateTempSubdirectory("crf-pk4-sat").FullName;
        try
        {
            string full = Path.Combine(dir, "sweep.sat"), shortSweep = Path.Combine(dir, "short.sat");
            File.WriteAllText(full, Sat(Gain.Length));
            File.WriteAllText(shortSweep, Sat(5));
            var ds = LoadpullFiles.Read(full);

            static Complex G(double mag, double deg) => Complex.FromPolarCoordinates(mag, deg * Math.PI / 180);
            static Complex Z(Complex g) => 50 * (1 + g) / (1 - g);
            Assert.True((ds["GammaLoad"].ComplexValues[0] - G(0.5, 40)).Magnitude < 1e-12);
            Assert.True((ds[LoadpullWaves.HarmonicGammaName(2)].ComplexValues[0] - G(0.6, -170)).Magnitude < 1e-12);
            Assert.True((ds["ZSource"].ComplexValues[0] - Z(G(0.65, 60))).Magnitude < 1e-9);
            Assert.True((ds[LoadpullWaves.HarmonicSourceZName(2)].ComplexValues[0] - Z(G(0.7, -100))).Magnitude < 1e-9);
            Assert.Equal("DUT", LoadpullFiles.StatedReferencePlane(ds));
            Assert.Equal(-15, ds["PavlDbm"].RealValues[0]);   // the device-plane Pin, not the generator's Psource

            // From the 13 dB peak: 1 dB is reached between Pin −6 (0.4 dB, Pout 6.6) and −3 (1.2 dB, Pout 8.8), 3 dB between
            // Pin 0 (2.1 dB, Pout 10.9) and 3 (3.3 dB, Pout 12.7) — both three quarters of the way.
            var c = PowerSweepCompression.Of(ds);
            Assert.Equal(6.6 + 0.75 * 2.2, c.P1dB, 9);
            Assert.Equal(10.9 + 0.75 * 1.8, c.P3dB, 9);

            // A sweep that stops at 2.1 dB of compression has a P1dB and no P3dB: not reached, never extrapolated.
            var s = PowerSweepCompression.Of(LoadpullFiles.Read(shortSweep));
            Assert.True(s.ReachedP1dB);
            Assert.False(s.ReachedP3dB);

            // Two files are a set of two loads, each with its own drive-up.
            var set = LoadpullFiles.ReadSet([full, shortSweep]);
            Assert.Equal(2, set["GammaLoad"].ComplexValues.Length);
            Assert.True(PowerSweepCompression.Of(set, load: 0).ReachedP3dB);
            Assert.False(PowerSweepCompression.Of(set, load: 1).ReachedP3dB);
        }
        finally { Directory.Delete(dir, true); }
    }

    /// <summary>
    /// Brief PK-7 — the same sweep delivered as an MDIF block (<c>BEGIN powersweep</c>, a <c>%</c> column line with the units
    /// as suffixes, <c>END</c>) in a <c>.mdf</c> file: classified by its lines, it reads to the same loadpull as the TITLES form.
    /// </summary>
    [Fact]
    public void TheSweepAsAnMdifBlock_ReadsAsTheTitlesForm()
    {
        string dir = Directory.CreateTempSubdirectory("crf-pk7-mdf").FullName;
        try
        {
            string titles = Path.Combine(dir, "sweep.sat"), mdf = Path.Combine(dir, "sweep.mdf");
            File.WriteAllText(titles, Sat(Gain.Length));
            var lines = Sat(Gain.Length).Split('\n').ToList();
            int t = lines.FindIndex(l => l.StartsWith("! TITLES:", StringComparison.Ordinal));
            lines[t] = "BEGIN powersweep";
            lines[t + 1] = "% V1_V(real) V2_V(real) I1_uA(real) I2_mA(real) Pin_dBm(real) Pout_dBm(real) Gain_dB(real) PAEff(real) " +
                           "Psource_dBm(real) |GL@F0|(real) PhiL@F0_deg(real) |GL@F1|(real) PhiL@F1_deg(real) OutEff(real)";
            File.WriteAllText(mdf, string.Join("\n", lines).TrimEnd() + "\nEND\n");

            Assert.Equal(LoadpullFileFormat.Satwave, LoadpullFiles.Classify(mdf));
            var a = LoadpullFiles.Read(titles);
            var b = LoadpullFiles.Read(mdf);
            foreach (string cube in new[] { "PavlDbm", "Pout_dBm", "PAE" })
                Assert.Equal(a[cube].RealValues, b[cube].RealValues);
            Assert.Equal(a["GammaLoad"].ComplexValues, b["GammaLoad"].ComplexValues);
            Assert.Equal(PowerSweepCompression.Of(a).P3dB, PowerSweepCompression.Of(b).P3dB);
        }
        finally { Directory.Delete(dir, true); }
    }
}
