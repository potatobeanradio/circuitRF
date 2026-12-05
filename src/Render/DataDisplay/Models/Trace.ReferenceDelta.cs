// ================================================================
//  Trace.ReferenceDelta.cs  —  a marker's Δ from a reference marker (discussion #52)
//
//  A marker whose DeltaTo names another marker on the same plot adds rows to its readout: the difference in
//  frequency (or in the swept X both traces share) and in value, this marker minus the reference, in this marker's
//  format. On Rect the value is the plotted number (dB, magnitude, phase…); on Smith and Polar it is the complex
//  difference, and in MA or dB format also the difference of the magnitudes and of the angles. Plot.ResolveMarker
//  finds the reference; with none there are no rows.
// ================================================================

using System;
using System.Collections.Generic;
using System.Numerics;
using RfCore;

namespace CircuitRF.Render.DataDisplay
{
    public partial class Trace
    {
        /// <summary>Adds the Δ rows of <paramref name="m"/> against its <see cref="Marker.DeltaReference"/> to
        /// <paramref name="lines"/> — nothing when it has none or the plot is not Rect, Smith or Polar.</summary>
        private void AddReferenceDeltaLines(List<(string, bool)> lines, Marker m, FreqUnit freqUnit)
        {
            if (m.DeltaReference is not ({ } refTrace, { } r, var type) || r.Unavailable
                || type is not (PlotType.Rect or PlotType.Smith or PlotType.Polar)) return;
            bool plane = type != PlotType.Rect;
            lines.Add(($"Δ to {r.Name}", false));

            if (TryGetMarkerFrequency(m, out double f) && refTrace.TryGetMarkerFrequency(r, out double f0))
                lines.Add(($"  Δfreq={((f - f0) * freqUnit.Scale()).ToString($"G{m.MaximumFractionDigits}")} {freqUnit.Description()}", false));
            else if (!plane && IsCubeXMarker && refTrace.IsCubeXMarker && !XIsFrequency
                     && _cubeXAxisName == refTrace._cubeXAxisName)
            {
                double dx = GetMarkerDataLocation(m).X - refTrace.GetMarkerDataLocation(r).X;
                string xName = string.IsNullOrEmpty(_cubeXAxisName) ? "x" : _cubeXAxisName;
                lines.Add(($"  Δ{xName}={dx:G6}{(string.IsNullOrEmpty(_cubeXUnit) ? "" : $" {_cubeXUnit}")}", false));
            }

            string desc = ReadoutDescription(false);
            Complex v = MarkerReading(m, plane), v0 = refTrace.MarkerReading(r, plane);
            if (!plane)
            {
                lines.Add(($"  Δ{desc}={WithValueUnit(FormatScalarValue(v.Real - v0.Real, m))}", false));
                return;
            }
            lines.Add(($"  Δ{desc}={WithValueUnit(m.FormatComplex(v - v0))}", false));
            if (m.MatrixFormat is not (MatrixFormat.MA or MatrixFormat.DB)) return;
            bool db = m.MatrixFormat == MatrixFormat.DB;
            double dMag = db ? DbFloor.Db20(v.Magnitude) - DbFloor.Db20(v0.Magnitude) : v.Magnitude - v0.Magnitude;
            double dAngle = Math.IEEERemainder((v.Phase - v0.Phase) * 180 / Math.PI, 360);   // the short way round
            string Num(double x) => double.IsFinite(x) ? m.FormatString.Format(x, m.MaximumFractionDigits) : "NaN";
            lines.Add(($"  Δ|{desc}|={Num(dMag)}{(db ? " dB" : "")}", false));
            lines.Add(($"  Δ∠{desc}={Num(dAngle)}°", false));
        }

        /// <summary>What a marker on this trace reads: the plotted number on Rect, the complex point on Smith and Polar —
        /// a network trace's exact value, as its own readout prints it, a cube trace's plotted point.</summary>
        private Complex MarkerReading(Marker m, bool plane)
        {
            if (!plane) return IsCubeBound ? GetMarkerDataLocation(m).Y : DataPointScalar(m.Freq);
            if (!IsCubeBound) return GetMarkerDataPoint(m);
            var p = GetMarkerDataLocation(m);
            return new Complex(p.X, p.Y);
        }
    }
}
