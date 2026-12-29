using System;
using System.Collections.Generic;

namespace CircuitRF.Render.DataDisplay;

/// <summary>Complete two-UI windows, one UI apart. Input times, UI and phase share one unit.</summary>
internal static class EyeWindows
{
    internal const int MaxWindows = 2_000, MaxVertices = 500_000;

    internal readonly record struct Window(int Index, double[] X, double[] Y);

    internal static bool TryFold(double[] time, double[] values, double ui, double phase,
                                 out List<Window> windows, out string error)
    {
        windows = [];
        error = "eye(): supply a finite positive UI and a finite phase.";
        if (!(ui > 0) || !double.IsFinite(ui) || !double.IsFinite(phase)) return false;
        error = "eye(): expected finite samples and strictly increasing time.";
        if (time.Length < 2 || time.Length != values.Length) return false;
        for (int i = 0; i < time.Length; i++)
            if (!double.IsFinite(time[i]) || !double.IsFinite(values[i]) ||
                (i > 0 && time[i] <= time[i - 1])) return false;

        // In UI, bound roundoff in subtraction/division before converting indices to int.
        // Reject an ambiguous time origin rather than inventing a folded sample.
        double scale = Math.Max(Math.Abs(phase), Math.Max(Math.Abs(time[0]), Math.Abs(time[^1])));
        double tol = 16 * (Math.BitIncrement(1d) - 1d) * Math.Max(1, scale / ui);
        error = "eye(): time origin too large relative to UI. Shift the time and phase origin together.";
        if (tol > 1e-6) return false;
        double[] q = Array.ConvertAll(time, t => (t - phase) / ui);
        for (int i = 0; i < q.Length; i++)
            if (!double.IsFinite(q[i]) || (i > 0 && q[i] <= q[i - 1])) return false;
        // Snap only an isolated near-integer timestamp. Two samples next to the
        // same edge can describe a narrow pulse. Keep both on their own side.
        for (int i = 0; i < q.Length; i++)
        {
            double edge = Math.Round(q[i]);
            if (Math.Abs(q[i] - edge) <= tol &&
                (i == 0 || Math.Abs(q[i - 1] - edge) > tol) &&
                (i + 1 == q.Length || Math.Abs(q[i + 1] - edge) > tol))
                q[i] = edge;
        }
        int first = (int)Math.Ceiling(q[0]), last = (int)Math.Floor(q[^1]) - 2;
        error = "eye(): no complete two-UI window at this phase.";
        if (last < first) return false;
        error = $"eye(): over {MaxWindows} windows or {MaxVertices} vertices. Narrow the time slice.";
        if (last - first + 1 > MaxWindows) return false;

        int vertices = 0;
        for (int k = first; k <= last; k++)
        {
            int lo = LowerBound(k), hi = LowerBound(k + 2);
            if (q[lo] == k) lo++;
            int n = hi - lo + 2;
            if (n > MaxVertices - vertices) { windows.Clear(); return false; }
            vertices += n;
            var x = new double[n];
            var y = new double[n];
            y[0] = At(k);
            for (int j = lo; j < hi; j++)
            {
                x[j - lo + 1] = q[j] - k;
                y[j - lo + 1] = values[j];
            }
            x[^1] = 2;
            y[^1] = At(k + 2);
            windows.Add(new Window(k, x, y));
        }
        error = "";
        return true;

        int LowerBound(double x)
        {
            int i = Array.BinarySearch(q, x);
            return i >= 0 ? i : ~i;
        }

        double At(double x)
        {
            int r = LowerBound(x);
            if (q[r] == x) return values[r];
            double left = x - q[r - 1], right = q[r] - x;
            double t = left / (left + right);
            return (1 - t) * values[r - 1] + t * values[r];
        }
    }
}
