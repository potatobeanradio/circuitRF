using CircuitRF.Core.Elaboration;

namespace CircuitRF.Core.Devices.External;

/// <summary>
/// How strongly an external device's OWN thermal network holds each net its thermal nodes land on: the conductance from
/// that net back to the thermal ground through the device alone, read from the device's Jacobian at one point.
///
/// <para><b>Why a pin's own diagonal is not the answer (issue 67).</b> A compiled model routinely puts its network on an
/// INTERNAL node and joins the pin to it with a zero-temperature-difference branch. OSDI reports that pair as collapsed,
/// so the elaborator gives the internal node the pin's net (<see cref="ExternalNodeDescriptor.SlavedTo"/>) — and the
/// model's <c>1/Rth</c> then sits at the internal node's local index, while the pin's own entry is zero. Read alone, the
/// pin looked unreferenced, was held at the ambient, and a rise-type part ran 25 K hot. What the solve actually sees on a
/// net is the sum of every local entry that lands on it, so that is what is summed here.</para>
///
/// <para><b>A driving-point solve, through every internal unknown.</b> The device's Jacobian is summed onto the nets its
/// nodes land on (collapsed nodes merge), its external electrical terminals are dropped (the circuit holds them), and one
/// watt is injected at the pin's net with every other remaining unknown free: the held conductance is 1/x at the pin. This
/// reaches a network on an internal node however the model joins the pin to it — a collapsed pair, a thermal coupling, or
/// a zero-temperature-difference branch it cannot collapse (a conditional <c>potential(t,ti) &lt;+ 0</c>), which adds an
/// implicit-equation unknown that is not a thermal node at all. A tiny conductance on every remaining diagonal keeps an
/// unreferenced network solvable, and reads as no path.</para>
///
/// <para>The sign is the caller's to judge. A real path is a POSITIVE conductance; an electrothermal model's own
/// self-heating feedback is negative, and must not be read as a reference.</para>
/// </summary>
public static class ExternalThermalPaths
{
    /// <summary>Each non-ground net one of <paramref name="ec"/>'s thermal nodes lands on, with the conductance the device's
    /// own thermal network holds it by, from <paramref name="dg"/> (the device's Jacobian, local node by local node).</summary>
    public static Dictionary<int, double> HeldByDevice(ElaboratedComponent ec, ExternalDeviceModel ed, double[,] dg)
    {
        int size = Math.Min(dg.GetLength(0), dg.GetLength(1));
        int NetOf(int local) => ec.Nodes.Length > 2 * local ? ec.Nodes[2 * local] : 0;
        var nodes = ed.Descriptor.Nodes.Where(n => n.Index < size).ToList();

        // the circuit holds the external electrical terminals, and ground holds itself
        var held = nodes.Where(n => n.External && n.QuantityKind != NodeQuantityKind.Thermal).Select(n => NetOf(n.Index))
                        .Append(0).ToHashSet();
        var unknowns = nodes.Select(n => NetOf(n.Index)).Where(net => !held.Contains(net)).Distinct().ToList();
        var row = unknowns.Select((net, i) => (net, i)).ToDictionary(e => e.net, e => e.i);

        int m = unknowns.Count;
        var a = new double[m, m];
        for (int i = 0; i < m; i++) a[i, i] = 1e-12;
        foreach (var r in nodes)
            foreach (var c in nodes)
                if (row.TryGetValue(NetOf(r.Index), out int ri) && row.TryGetValue(NetOf(c.Index), out int ci))
                    a[ri, ci] += dg[r.Index, c.Index];

        var result = new Dictionary<int, double>();
        foreach (var pin in nodes.Where(n => n.QuantityKind == NodeQuantityKind.Thermal))
        {
            int net = NetOf(pin.Index);
            if (net <= 0 || result.ContainsKey(net)) continue;
            if (!row.TryGetValue(net, out int k)) { result[net] = double.PositiveInfinity; continue; }
            double x = SolveAt(a, k);
            result[net] = double.IsFinite(x) && x != 0.0 ? 1.0 / x : 0.0;
        }
        return result;
    }

    /// <summary>x[k] of a·x = e_k, by Gaussian elimination with partial pivoting; NaN for a singular a.</summary>
    private static double SolveAt(double[,] a0, int k)
    {
        int m = a0.GetLength(0);
        var a = (double[,])a0.Clone();
        var b = new double[m];
        b[k] = 1.0;
        for (int c = 0; c < m; c++)
        {
            int p = c;
            for (int r = c + 1; r < m; r++) if (Math.Abs(a[r, c]) > Math.Abs(a[p, c])) p = r;
            if (a[p, c] == 0.0) return double.NaN;
            if (p != c)
            {
                for (int j = 0; j < m; j++) (a[c, j], a[p, j]) = (a[p, j], a[c, j]);
                (b[c], b[p]) = (b[p], b[c]);
            }
            for (int r = c + 1; r < m; r++)
            {
                double f = a[r, c] / a[c, c];
                if (f == 0.0) continue;
                for (int j = c; j < m; j++) a[r, j] -= f * a[c, j];
                b[r] -= f * b[c];
            }
        }
        var x = new double[m];
        for (int r = m - 1; r >= 0; r--)
        {
            double s = b[r];
            for (int j = r + 1; j < m; j++) s -= a[r, j] * x[j];
            x[r] = s / a[r, r];
        }
        return x[k];
    }
}
