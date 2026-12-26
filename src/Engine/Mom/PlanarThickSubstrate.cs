// What a run says on a substrate that is electrically thick: the height of an Uncalibrated Port, whose current now radiates in
// the answer (PlanarPortPost.cs), and R-icf4-5, the non-passive warning saying which port carries the excess and how thick the
// substrate is. The port's vertical current was missing until 2026-12-26 and a passive spiral read non-passive for it:
// src/Engine/Mom/RESOLVED.md, ICF-4 Part A and "The vertical current of an Uncalibrated Port".

using System.Globalization;
using System.Numerics;
using NumFlat;

namespace CircuitRF.Engine.Mom;

internal static class PlanarThickSubstrate
{
    /// <summary>The electrical height past which a grounded Uncalibrated Port's own radiation is worth a note: a quarter
    /// wavelength, about where the first TE surface wave of a grounded slab cuts on.</summary>
    public const double TallPortFraction = 0.25;

    /// <summary><b>R-icf4-5 — a substrate past a tenth of a wavelength is said to be thick</b> in the non-passive warning.</summary>
    public const double ThickSubstrateFraction = 0.1;

    /// <summary>
    /// The optical path from the ground plane up to <paramref name="zM"/> — Σ tᵢ·√εᵣᵢ over the finite layers below it —
    /// in metres. Multiply by f/c for wavelengths. A conducting layer counts its εᵣ alone: σ makes it lossy, not longer.
    /// </summary>
    public static double OpticalHeightM(LayerStack stack, double zM)
    {
        double path = 0, z = stack.InterfaceZ[0];
        foreach (var layer in stack.Layers)
        {
            if (z >= zM) break;
            double t = Math.Min(layer.ThicknessM, zM - z);
            path += t * Math.Sqrt(Math.Max(layer.Material.EpsR * layer.Material.MuR, 0.0));
            z += layer.ThicknessM;
        }
        return path;
    }

    /// <summary>
    /// The note for every grounded Uncalibrated Port whose height passes <see cref="TallPortFraction"/> of a wavelength
    /// somewhere in the sweep, or null when none does. Each entry is the port's number and its level's height above the
    /// ground plane.
    /// </summary>
    public static string? TallPortNote(IReadOnlyList<(int Number, double HeightM, double OpticalM)> ports,
                                          IReadOnlyList<double> freqsHz, SurfaceMesher.PlanarLengthFormat fmt)
    {
        var parts = new List<string>();
        var above = new SortedSet<double>();
        foreach (var (number, heightM, opticalM) in ports)
        {
            if (!(opticalM > 0)) continue;
            double fFrom = TallPortFraction * EmConstants.C0 / opticalM;
            var hit = freqsHz.Where(f => f >= fFrom).ToList();
            if (hit.Count == 0) continue;
            foreach (var f in hit) above.Add(f);
            parts.Add($"port {number} spans {fmt(heightM)} to the ground plane, a quarter wavelength in the substrate " +
                      $"from {SurfaceMesher.Eng(fFrom)}Hz");
        }
        if (parts.Count == 0) return null;

        return $"Uncalibrated Port height: {string.Join("; ", parts)}. The port's current runs that whole height and " +
               $"radiates, and the power it loses is in the answer at {PlanarSolve.FrequencyList([.. above])}. Its own " +
               "inductance is not.";
    }

    /// <summary>
    /// <b>R-icf4-5 — which ports carry the gain.</b> The right singular vector of S for σ_max — the incident wave that comes
    /// back largest — read as each port's share of its power, largest first, until three quarters of it is named. Port
    /// numbers come from <paramref name="numbers"/>, in S's own order.
    /// </summary>
    public static IReadOnlyList<(int Number, double Share)> CarryingPorts(Mat<Complex> s, IReadOnlyList<int> numbers)
    {
        int n = s.RowCount;
        if (n == 0) return [];
        var v = new Complex[n];
        Array.Fill(v, new Complex(1.0 / Math.Sqrt(n), 0));
        var w = new Complex[n];
        var u = new Complex[n];
        // Power iteration on SᴴS: n is the port count, so this is a handful of multiply-adds.
        for (int it = 0; it < 200; it++)
        {
            for (int i = 0; i < n; i++) { u[i] = 0; for (int j = 0; j < n; j++) u[i] += s[i, j] * v[j]; }
            for (int j = 0; j < n; j++) { w[j] = 0; for (int i = 0; i < n; i++) w[j] += Complex.Conjugate(s[i, j]) * u[i]; }
            double norm = Math.Sqrt(w.Sum(c => c.Magnitude * c.Magnitude));
            if (!(norm > 0)) return [];
            for (int j = 0; j < n; j++) v[j] = w[j] / norm;
        }

        var shares = Enumerable.Range(0, n)
            .Select(i => (Number: numbers[i], Share: v[i].Magnitude * v[i].Magnitude))
            .OrderByDescending(p => p.Share).ThenBy(p => p.Number).ToList();
        var named = new List<(int, double)>();
        double sum = 0;
        foreach (var p in shares)
        {
            named.Add(p);
            sum += p.Share;
            if (sum >= 0.75) break;
        }
        return named;
    }

    /// <summary>The clause <see cref="CarryingPorts"/> gives the NOT PASSIVE warning.</summary>
    public static string CarryingClause(IReadOnlyList<(int Number, double Share)> ports)
    {
        if (ports.Count == 0) return "";
        string pct(double x) => (100 * x).ToString("0", CultureInfo.InvariantCulture) + "%";
        return ports.Count == 1
            ? $" The excess is carried by port {ports[0].Number} ({pct(ports[0].Share)} of the wave that gains most)."
            : $" The excess is shared by ports {string.Join(", ", ports.Select(p => $"{p.Number} ({pct(p.Share)})"))} " +
              "of the wave that gains most.";
    }

    /// <summary>
    /// <b>R-icf4-5 — the thick-substrate sentence</b>, in place of "not identified", or null below
    /// <see cref="ThickSubstrateFraction"/>. ASCII, because it reaches the Touchstone caveat (see
    /// <see cref="PlanarSolve.NonPassivityCause"/>).
    /// </summary>
    public static string? ThickSubstrateSentence(double heightM, double opticalM, double atHz)
    {
        double lambdas = opticalM * atHz / EmConstants.C0;
        if (!(lambdas > ThickSubstrateFraction)) return null;
        string um = (heightM * 1e6).ToString("G4", CultureInfo.InvariantCulture);
        string l = lambdas.ToString("0.###", CultureInfo.InvariantCulture);
        return $"The substrate is electrically thick there: {um} um under the metal is {l} wavelengths at " +
               $"{SurfaceMesher.Eng(atHz)}Hz, past the {ThickSubstrateFraction:0.#} below which a port's path to the " +
               "ground plane is short. Whether that produced the gain is not identified here.";
    }
}
