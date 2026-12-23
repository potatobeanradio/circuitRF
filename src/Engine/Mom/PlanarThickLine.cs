// The electrostatics of a calibration line whose metal is thick: what PlanarDeembed and PlanarQuasiStaticLine read off a sheet
// standard, read off its two faces and its walls instead, so the part and the line taken out of it are the same metal.

using System.Numerics;
using NumFlat;

namespace CircuitRF.Engine.Mom;

/// <summary>A calibrator's shortest and longest standard, as thick metal, in the medium the run solves.</summary>
internal sealed class PlanarThickLine(PlanarStandard shortStd, PlanarStandard longStd, PlanarThickFill shortFill,
                                      PlanarThickFill longFill, LayerStack stack)
{
    public LayerStack Stack => stack;
    private double Length => longStd.LengthM - shortStd.LengthM is var d and > 0 ? d
        : throw new InvalidOperationException("The two calibration standards have the same length.");

    private double _air = double.NaN;
    private Mat<Complex>? _airShort, _airLong;

    /// <summary>C per metre in one medium.</summary>
    public Complex CapacitancePerMetre(LayerStack medium) => (Total(longStd, Charge(longStd, longFill, medium).PerCell)
                                                              - Total(shortStd, Charge(shortStd, shortFill, medium).PerCell)) / Length;

    /// <summary>C, L and the metal's impedance, per metre: PlanarQuasiStaticLine.Extract's answer for this metal.</summary>
    public PlanarQuasiStaticLine Extract(LayerStack medium, PlanarFillSettings settings, Termination? floor, double heightM)
    {
        var q1 = Charge(shortStd, shortFill, medium);
        var q2 = Charge(longStd, longFill, medium);
        if (double.IsNaN(_air)) _air = CapacitancePerMetre(PlanarDeembed.AirFilled(medium)).Real;
        var line = PlanarQuasiStaticLine.FromCharge(shortStd, longStd, q1.PerCell, q2.PerCell, _air,
                                                    settings with { ConductorLoss = null }, floor, heightM);
        if (settings.ConductorLoss is null) return line;
        if (longFill.IsPerfect) return line;       // a perfect metal keeps the lossless spelling of γ
        var axis = longStd.Ports[0].Direction;
        double lPerMetre = EmConstants.Mu0 * EmConstants.Eps0 / _air;
        var airFilled = PlanarDeembed.AirFilled(medium);
        _airShort ??= shortFill.StaticMatrix(airFilled); _airLong ??= longFill.StaticMatrix(airFilled);
        var memo = new Dictionary<double, Complex>();
        // the whole series impedance less the lossless jωL the line already carries: R, and the inductance inside the metal
        Complex PerMetre(double omega)
        {
            lock (memo)
            {
                if (memo.TryGetValue(omega, out var z)) return z;
                Complex Current(PlanarStandard std, PlanarThickFill fill, Mat<Complex> air) => Total(std,
                    fill.CurrentsIn(air, axis, omega).Charge(std.ModePotential, std.FloatingPotential).PerCell) / EmConstants.Eps0;
                z = Length / (Current(longStd, longFill, _airLong.Value) - Current(shortStd, shortFill, _airShort.Value))
                    - Complex.ImaginaryOne * omega * lPerMetre;
                return memo[omega] = z;
            }
        }
        return line with { Conductor = new PlanarQuasiStaticConductor([], settings.ConductorLoss, longStd.Mesh) { Solved = PerMetre } };
    }

    /// <summary>The conductors' capacitance matrix per metre, for a group's modes.</summary>
    public Mat<Complex> CapacitanceMatrixPerMetre(LayerStack medium, IReadOnlyList<int> shortMap, IReadOnlyList<int> longMap, int n)
    {
        var c = new Mat<Complex>(n, n);
        foreach (var (std, fill, map, sign) in new[] { (shortStd, shortFill, shortMap, -1.0), (longStd, longFill, longMap, 1.0) })
        {
            var statics = fill.StaticsIn(medium);
            for (int k = 0; k < n; k++)
            {
                var drive = new double[std.Mesh.Cells.Count];
                for (int i = 0; i < drive.Length; i++) drive[i] = map[i] == k ? 1.0 : 0.0;
                var q = statics.Charge(drive, null).PerCell;
                for (int i = 0; i < q.Length; i++) if (map[i] >= 0) c[map[i], k] += sign / Length * q[i];
            }
        }
        return c;
    }

    private static PlanarThickFill.StaticCharge Charge(PlanarStandard std, PlanarThickFill fill, LayerStack medium)
        => fill.StaticsIn(medium).Charge(std.ModePotential, std.FloatingPotential);

    private static Complex Total(PlanarStandard std, Complex[] q)
    {
        Complex t = Complex.Zero;
        for (int i = 0; i < q.Length; i++) t += (std.ModeWeight is { } w ? w[i] : 1.0) * q[i];
        return t;
    }
}
