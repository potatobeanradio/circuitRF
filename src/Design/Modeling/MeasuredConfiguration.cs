// The configuration a FET's two-port was measured in (brief-mc-cg-common-gate-data R-mccg-1, R-mccg-2, R-mccg-3).
//
// A fitted model is a three-terminal device written common source: ports gate and drain, the source common, biases Vgs and
// Vds. A two-port measurement names one terminal as common and two as ports; a switch transistor is usually measured
// common gate (port 1 the source, port 2 the drain). The device's INDEFINITE admittance matrix — 3 × 3, every row and
// column summing to zero — holds all three configurations at once, so a two-port converts exactly to any other. Exact
// is not the same as well conditioned: a terminal behind a large resistor converts to an admittance that is a small
// difference of large numbers, which GateCancellation measures.

using System.Numerics;
using CircuitRF.Engine.Modeling;

namespace CircuitRF.Design.Modeling;

/// <summary>Which terminal a data set's two-port has as common. Absent in a file means <see cref="CommonSource"/>.</summary>
public enum MeasuredConfiguration { CommonSource, CommonGate, CommonDrain }

/// <summary>The conversions between configurations, through the indefinite admittance matrix; and the bias and current
/// maps from a configuration's own variables onto the model's (Vgs, Vds, Ig, Id).</summary>
public static class TerminalConfiguration
{
    public const int Gate = 0, Drain = 1, Source = 2;

    /// <summary>The terminals on port 1 and port 2, and the common one.</summary>
    public static (int Port1, int Port2, int Common) Terminals(MeasuredConfiguration c) => c switch
    {
        MeasuredConfiguration.CommonSource => (Gate, Drain, Source),
        MeasuredConfiguration.CommonGate => (Source, Drain, Gate),
        _ => (Gate, Source, Drain),
    };

    /// <summary>The spelling a file and the CLI use: common-source, common-gate, common-drain.</summary>
    public static string Spelling(MeasuredConfiguration c) => c switch
    {
        MeasuredConfiguration.CommonSource => "common-source",
        MeasuredConfiguration.CommonGate => "common-gate",
        _ => "common-drain",
    };

    /// <summary>Reads a spelling: the file's (common-gate), the enum's (CommonGate) or the short one (cg), any case.</summary>
    public static MeasuredConfiguration? Parse(string? text) => (text ?? "").Replace("-", "").Replace("_", "").Replace(" ", "").ToLowerInvariant() switch
    {
        "commonsource" or "cs" => MeasuredConfiguration.CommonSource,
        "commongate" or "cg" => MeasuredConfiguration.CommonGate,
        "commondrain" or "cd" => MeasuredConfiguration.CommonDrain,
        _ => null,
    };

    /// <summary>The one sentence every step refuses common drain with, until a data set needs it.</summary>
    public static string CommonDrainRefusal =>
        "it is measured common drain, which circuitRF does not fit yet; common source and common gate are supported.";

    /// <summary>The 3 × 3 indefinite admittance matrix, rows and columns gate, drain, source, of a two-port measured in
    /// <paramref name="c"/>.</summary>
    public static Complex[,] Indefinite(C2 y, MeasuredConfiguration c)
    {
        var (a, b, k) = Terminals(c);
        var m = new Complex[3, 3];
        m[a, a] = y.A; m[a, b] = y.B; m[b, a] = y.C; m[b, b] = y.D;
        m[a, k] = -(y.A + y.B); m[b, k] = -(y.C + y.D);
        m[k, a] = -(y.A + y.C); m[k, b] = -(y.B + y.D);
        m[k, k] = y.A + y.B + y.C + y.D;
        return m;
    }

    /// <summary>The two-port of an indefinite admittance matrix in configuration <paramref name="c"/>.</summary>
    public static C2 Reduce(Complex[,] m, MeasuredConfiguration c)
    {
        var (a, b, _) = Terminals(c);
        return new C2(m[a, a], m[a, b], m[b, a], m[b, b]);
    }

    /// <summary>A two-port Y measured in <paramref name="from"/>, as it would be measured in <paramref name="to"/>.</summary>
    public static C2 Convert(C2 y, MeasuredConfiguration from, MeasuredConfiguration to)
        => from == to ? y : Reduce(Indefinite(y, from), to);

    /// <summary>How much of a converted two-port's port-1 admittance survives the sum it is formed from: |Y11 after| over
    /// the largest |Yij| it was summed from. Near 1 the conversion is as good as the data; at 1e-3 the measurement's noise
    /// is amplified about a thousandfold in Y11 (a gate behind a large bias resistor).</summary>
    public static double Cancellation(C2 y, MeasuredConfiguration from, MeasuredConfiguration to)
    {
        if (from == to) return 1;
        double largest = Math.Max(Math.Max(y.A.Magnitude, y.B.Magnitude), Math.Max(y.C.Magnitude, y.D.Magnitude));
        return largest == 0 ? 1 : Convert(y, from, to).A.Magnitude / largest;
    }

    /// <summary>The model's Vgs and Vds from a common-gate measurement's biases, any two of Vsg, Vdg and Vds (NaN for one
    /// not stated); a third that disagrees with the other two by more than 1 mV is reported by <paramref name="disagrees"/>.</summary>
    public static (double Vgs, double Vds) FromCommonGate(double vsg, double vdg, double vds, out double disagrees)
    {
        disagrees = 0;
        bool hs = !double.IsNaN(vsg), hg = !double.IsNaN(vdg), hd = !double.IsNaN(vds);
        if (hs && hg && hd) disagrees = Math.Abs(vdg - vsg - vds) > 1e-3 ? vdg - vsg - vds : 0;
        double outVgs = hs ? -vsg : hg && hd ? vds - vdg : double.NaN;
        double outVds = hd ? vds : hs && hg ? vdg - vsg : double.NaN;
        return (outVgs, outVds);
    }

    /// <summary>Below this share of the larger terminal current, a gate current formed from the other two is not resolved.
    /// Two switch kits' common-gate files disagree by up to 3 % at milliamps (1e-3 only at tens of them), and behind a
    /// gate-bias resistor 1–3 % of a few milliamps moved a point 0.1–1.3 V in intrinsic Vgs. A real gate current that small
    /// beside the channel's moves it by its gate resistance alone, which re-referencing at 0 A gives up.</summary>
    public const double GateCurrentResolution = 5e-2;

    /// <summary>
    /// The gate current from the other two terminal currents (each flowing INTO its terminal); NaN — not stated — when it is
    /// under <see cref="GateCurrentResolution"/> of the larger of them. A switch's on-state source and drain currents cancel
    /// to their two instruments' calibration (a part in a thousand of tens of milliamps), and behind a large gate-bias
    /// resistor that difference would be read as volts of gate drop. A real gate current that small is below what the two
    /// measurements can tell apart anyway.
    /// </summary>
    public static double GateCurrent(double source, double drain)
    {
        double g = -(source + drain);
        return Math.Abs(g) < GateCurrentResolution * Math.Max(Math.Abs(source), Math.Abs(drain)) ? double.NaN : g;
    }
}
