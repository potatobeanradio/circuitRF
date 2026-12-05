// ================================================================
//  PowerSweepCompression.cs — output power at a gain compression
//
//  Brief PK-4, R-pk4-6. One load's drive-up read from a loadpull file:
//  Pout where the transducer gain has fallen a given depth below its
//  PEAK over the sweep — a class-AB bias expands before it compresses,
//  so the small-signal gain is not the reference. It is the
//  LoadpullSurface's own compression rule (CompressionType.Gmax on Gt),
//  linear between the two drives either side, and NaN — "not reached" —
//  when the sweep never compresses that far: never an extrapolation.
// ================================================================

using RfCore.Data;

namespace RfCore.Loadpull
{
    /// <summary>A sweep's output power at 1 dB and 3 dB below its peak gain, dBm; NaN where the sweep does not reach it.</summary>
    public readonly record struct SweepCompression(double P1dB, double P3dB)
    {
        public bool ReachedP1dB => double.IsFinite(P1dB);
        public bool ReachedP3dB => double.IsFinite(P3dB);
    }

    public static class PowerSweepCompression
    {
        /// <summary>
        /// Pout (dBm) at <paramref name="compressionDb"/> below the peak Gt of load <paramref name="load"/>'s drive-up, at
        /// <paramref name="freqIndex"/>; NaN when the sweep does not compress that far.
        /// </summary>
        public static double PoutAt(DataSet loadpull, double compressionDb, int load = 0, int freqIndex = 0)
        {
            var r = new LoadpullSurface(loadpull).Reduce(freqIndex, "Pout_dBm", ConstraintSpec.AtCompression(compressionDb), SurfacePlane.Gamma);
            int i = System.Array.IndexOf(r.UsedGridIndices, load);
            return i >= 0 ? r.Values[i] : double.NaN;
        }

        /// <summary>P1dB and P3dB of load <paramref name="load"/>'s drive-up (<see cref="PoutAt"/>).</summary>
        public static SweepCompression Of(DataSet loadpull, int load = 0, int freqIndex = 0) =>
            new(PoutAt(loadpull, 1, load, freqIndex), PoutAt(loadpull, 3, load, freqIndex));
    }
}
