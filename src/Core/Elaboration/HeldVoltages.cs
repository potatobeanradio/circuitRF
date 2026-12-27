using CircuitRF.Core.Devices;
using CircuitRF.Core.Expressions;

namespace CircuitRF.Core.Elaboration;

/// <summary>
/// A device that holds a voltage at an expression (an SDD's <c>V[p]</c>, which a behavioural voltage source becomes), restated for an
/// engine whose nonlinear devices state currents only. The device drives the expression's value, as a current, into 1 Ω on a net of its
/// own, and an ideal source copies that net's voltage across the held port. The two are the same circuit: the 1 Ω is out of reach of
/// everything else and makes no noise. An expression that is a constant is a DC source.
/// <para>Transient, harmonic balance and the envelope call this before they read the netlist. DC and S-parameters carry the held voltage
/// as it is, and give the same answer either way.</para>
/// </summary>
public static class HeldVoltages
{
    /// <summary>Restates every held voltage of <paramref name="nl"/>, in place. Doing it twice does nothing more.</summary>
    public static void AsCurrents(ElaboratedNetlist nl)
    {
        for (int i = 0, count = nl.Components.Count; i < count; i++)
        {
            var ec = nl.Components[i];
            if (ec.Model is not SddModel { BranchEquationCount: > 0 } sdd) continue;

            int ports = sdd.PortCount;
            var free = sdd.WithHeldVoltagesAsCurrents(out bool[] reads);
            var nodes = new int[2 * free.PortCount];
            for (int p = 0; p < ports; p++)
                if (reads[p]) (nodes[2 * p], nodes[2 * p + 1]) = (At(ec, 2 * p), At(ec, 2 * p + 1));

            var added = new List<ElaboratedComponent>();
            bool allConstant = true;
            for (int k = 0; k < sdd.BranchPorts.Length; k++)
            {
                int held = sdd.BranchPorts[k], plus = At(ec, 2 * held), minus = At(ec, 2 * held + 1);
                string path = $"{ec.InstancePath}.V[{held + 1}]";
                if (sdd.HeldConstant(k) is { } volts)
                {
                    added.Add(Part("Vdc", path, [plus, minus], "Vdc", volts, new VdcModel()));
                    continue;
                }
                allConstant = false;
                int copy = nl.Nodes.GetOrAssign("__" + path);
                nodes[2 * (ports + k)] = copy;
                added.Add(Part("R", path + ".R", [copy, 0], "R", 1, new ResistorModel()));
                added.Add(Part("VCVS", path, [plus, minus, copy, 0], "E", 1, new VcvsModel()));
            }

            if (allConstant && !sdd.StatesCurrents) { nl.Replace(i, added[0]); added.RemoveAt(0); }
            else nl.Replace(i, new ElaboratedComponent(ec.ComponentType, ec.InstancePath, nodes, ec.Parameters, free) { NoiseOff = ec.NoiseOff });
            foreach (var a in added) nl.AddComponent(a);
        }
    }

    /// <summary>
    /// Gives every pair of nets an equation-defined device only reads a copy to read instead: the pair's voltage as a current into 1 Ω.
    /// <para>Harmonic balance and the envelope solve for the voltages at the nets their nonlinear devices touch, and invert the linear
    /// network's impedance there. An ideal controlled source holds its output net rigidly, so its impedance is 0 and a stand-in of 1 µΩ is
    /// used; where one such net follows the current of another, the inverse reaches 1e12 S, and round-off alone is then a current of
    /// 1e-4 A no iteration can remove. The copy's own impedance is 1 Ω whatever holds the pair. A macromodel is mostly such reads.</para>
    /// <para>Only a netlist with an ideal controlled voltage source is touched; every other is solved as it always was.</para>
    /// </summary>
    public static void BufferSensedPairs(ElaboratedNetlist nl)
    {
        if (!nl.Components.Any(c => c.Model is VcvsModel or CcvsModel)) return;
        var copies = new Dictionary<(int Plus, int Minus), int>();
        for (int i = 0, count = nl.Components.Count; i < count; i++)
        {
            var ec = nl.Components[i];
            if (ec.Model is not SddModel sdd) continue;
            int[]? nodes = null;
            for (int p = 0; p < sdd.PortCount; p++)
            {
                var pair = (Plus: At(ec, 2 * p), Minus: At(ec, 2 * p + 1));
                if (!sdd.OnlySenses(p) || pair.Plus == pair.Minus || IsCopy(nl, pair.Plus)) continue;
                if (!copies.TryGetValue(pair, out int copy))
                {
                    string path = $"__{nl.Nodes.NameOf(pair.Plus)}-{nl.Nodes.NameOf(pair.Minus)}.read";
                    copies[pair] = copy = nl.Nodes.GetOrAssign(path);
                    nl.AddComponent(Part("VCCS", path, [0, copy, pair.Plus, pair.Minus], "G", 1, new VccsModel()));
                    nl.AddComponent(Part("R", path + ".R", [copy, 0], "R", 1, new ResistorModel()));
                }
                nodes ??= [.. Enumerable.Range(0, 2 * sdd.PortCount).Select(t => At(ec, t))];
                (nodes[2 * p], nodes[2 * p + 1]) = (copy, 0);
            }
            if (nodes is not null)
                nl.Replace(i, new ElaboratedComponent(ec.ComponentType, ec.InstancePath, nodes, ec.Parameters, sdd) { Multiplicity = ec.Multiplicity, NoiseOff = ec.NoiseOff });
        }
    }

    private static bool IsCopy(ElaboratedNetlist nl, int node) => nl.Nodes.NameOf(node).EndsWith(".read", StringComparison.Ordinal) && nl.Nodes.NameOf(node).StartsWith("__", StringComparison.Ordinal);

    private static int At(ElaboratedComponent ec, int terminal) => terminal < ec.Nodes.Length ? ec.Nodes[terminal] : 0;

    private static ElaboratedComponent Part(string type, string path, int[] nodes, string key, double value, ComponentModel model)
        => new(type, path, nodes, new Dictionary<string, Value>(StringComparer.Ordinal) { [key] = new Value(value) }, model) { NoiseOff = true };
}
