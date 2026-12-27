using CircuitRF.Core.Devices;
using CircuitRF.Core.Expressions;

namespace CircuitRF.Core.Elaboration;

/// <summary>A port of a device that held a voltage, restated: its current is now that of the source <paramref name="Source"/>, and the
/// device's port <paramref name="Extra"/> drives the voltage's value, which is no current of the part's.</summary>
public sealed record HeldPort(string Device, string Name, int Port, int Extra, string Source);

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
    /// <summary>
    /// The component a <c>C[n]</c> reference names, sibling first: a reference is written in the netlist that declares it, so inside a cell
    /// <c>C[1]=VS</c> is that cell's own VS, which flattening names <c>X1.VS</c>. The name as written is tried second.
    /// </summary>
    public static ElaboratedComponent? ControlTarget(ElaboratedNetlist nl, string ownerPath, string refInst)
    {
        int cut = ownerPath.LastIndexOf('.');
        return (cut > 0 ? Named(nl, string.Concat(ownerPath.AsSpan(0, cut + 1), refInst)) : null) ?? Named(nl, refInst);
    }

    internal static ElaboratedComponent? Named(ElaboratedNetlist nl, string path)
    {
        foreach (var ec in nl.Components)
            if (string.Equals(ec.InstancePath, path, StringComparison.Ordinal)) return ec;
        return null;
    }

    /// <summary>The branch of a two-terminal component whose current a reference can read, or null when it has none.</summary>
    private static int? Branch(ComponentModel? model) => model switch
    {
        VdcModel m => m.LastBranchIndex,
        ToneSourceModel m => m.LastBranchIndex,
        SeriesProbeModelBase m => m.LastBranchIndex,
        VcvsModel m => m.LastBranchIndex,
        IInductiveBranch m => m.LastBranchIndex,
        _ => null,
    };

    /// <summary>The index in a multi-port block's nets of the + net of its port <paramref name="port"/> (1-based), or null for a component that is no
    /// such block or has no such port. The blocks are those DC reads a port current of.</summary>
    private static int? PortNet(ElaboratedComponent? ec, int port)
    {
        int? net = ec?.Model switch { SnpModel => port - 1, ZPortModel => 2 * (port - 1), _ => null };
        return net is { } t && port >= 1 && port <= ec!.Model.PortCount && t < ec.Nodes.Length ? net : null;
    }

    /// <summary>The net to put a source in series with to read a component a fit may stand in for: a block's port, or a series RLC.</summary>
    internal static int? FittedNet(ElaboratedComponent ec, int port)
        => PortNet(ec, port) ?? (port <= 1 && ec.Model is SeriesRlcBranchModel and IInductiveBranch ? 0 : null);

    /// <summary>Whether every control current of <paramref name="ec"/> is one <see cref="ControlsAsVoltages"/> can read.</summary>
    public static bool ControlsReadable(ElaboratedNetlist nl, ElaboratedComponent ec)
        => ec.Model is SddModel sdd && sdd.ControlRefs.All(r => ControlTarget(nl, ec.InstancePath, r.RefInstance) is { } target
                                                                && ((r.Port <= 1 && Branch(target.Model) is not null) || PortNet(target, r.Port) is not null));

    /// <summary>
    /// The path of a component whose own branch current is the one a reference names. For a multi-port block or a series RLC that is a 0 V source
    /// put in series with it: the transient and the envelope may run a fit in its place, whose unknowns need not be its own.
    /// </summary>
    private static string Sensed(ElaboratedNetlist nl, ElaboratedComponent target, int port)
        => FittedNet(target, port) is { } net ? InSeries(nl, target, net, Math.Max(port, 1)) : target.InstancePath;

    /// <summary>Puts a 0 V source in series with a component's net <paramref name="net"/> and gives its path: its current is the one into the
    /// component there.</summary>
    internal static string InSeries(ElaboratedNetlist nl, ElaboratedComponent target, int net, int port)
    {
        string path = $"{target.InstancePath}.I[{port}]";
        if (Named(nl, path) is not null) return path;     // read by another device too
        var nodes = (int[])target.Nodes.Clone();
        nodes[net] = nl.Nodes.GetOrAssign("__" + path);
        nl.Replace(nl.Components.IndexOf(target), With(target, nodes, target.Parameters));
        nl.AddComponent(Part("Vdc", path, [target.Nodes[net], nodes[net]], "Vdc", 0, new VdcModel()));
        return path;
    }

    internal static ElaboratedComponent With(ElaboratedComponent ec, int[] nodes, IReadOnlyDictionary<string, Value> parameters)
        => new(ec.ComponentType, ec.InstancePath, nodes, parameters, ec.Model)
        {
            ReferenceNode = ec.ReferenceNode, Multiplicity = ec.Multiplicity, NoiseOff = ec.NoiseOff, NoiseOn = ec.NoiseOn,
            StepOff = ec.StepOff, OpenEndOff = ec.OpenEndOff, AcStimulus = ec.AcStimulus,
        };

    /// <summary>
    /// Restates every control current an equation-defined device reads (<c>_c1</c>, which a behavioural source's <c>I(VS)</c> becomes) as a
    /// port voltage: an ideal current-controlled source of 1 Ω puts the current on a net of its own, and the device reads that net. For the
    /// transient and the envelope, which solve for no branch current of a device. A device reading one this cannot restate is left as it is,
    /// for those engines to refuse.
    /// </summary>
    public static void ControlsAsVoltages(ElaboratedNetlist nl)
    {
        for (int i = 0, count = nl.Components.Count; i < count; i++)
        {
            var ec = nl.Components[i];
            if (ec.Model is not SddModel { ControlRefs.Length: > 0 } sdd || !ControlsReadable(nl, ec)) continue;
            int ports = sdd.PortCount;
            var nodes = new int[2 * (ports + sdd.ControlRefs.Length)];
            for (int t = 0; t < 2 * ports; t++) nodes[t] = At(ec, t);
            for (int k = 0; k < sdd.ControlRefs.Length; k++)
            {
                var (n, refInst, port) = sdd.ControlRefs[k];
                string path = $"{ec.InstancePath}.C[{n}]", target = Sensed(nl, ControlTarget(nl, ec.InstancePath, refInst)!, port);
                int copy = nl.Nodes.GetOrAssign("__" + path);
                nodes[2 * (ports + k)] = copy;
                // by path: an engine may put another model in the target's place before it stamps
                nl.AddComponent(Part("CCVS", path, [copy, 0], "H", 1, CcvsModel.Reading(() => Branch(Named(nl, target)?.Model) is { } b and >= 0 ? b
                    : throw new InvalidOperationException($"'{ec.InstancePath}' reads the current of '{target}', which has none in this analysis."))));
            }
            nl.Replace(i, new ElaboratedComponent(ec.ComponentType, ec.InstancePath, nodes, ec.Parameters, sdd.WithControlsAsPorts())
                          { Multiplicity = ec.Multiplicity, NoiseOff = ec.NoiseOff });
        }
    }

    /// <summary>Restates every held voltage of <paramref name="nl"/>, in place. Doing it twice does nothing more.</summary>
    public static void AsCurrents(ElaboratedNetlist nl)
    {
        for (int i = 0, count = nl.Components.Count; i < count; i++)
        {
            var ec = nl.Components[i];
            if (ec.Model is not SddModel { BranchEquationCount: > 0 } sdd) continue;

            // DC refuses this one too; dropping the multiplier would answer for one copy of the currents
            if (ec.Multiplicity != 1) throw MultipliedMnaContext.Refusal(ec.InstancePath, ec.Multiplicity);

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
                nl.HeldPorts.Add(new HeldPort(ec.InstancePath, sdd.PortCurrentName(held), held, ports + k, path));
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

    internal static ElaboratedComponent Part(string type, string path, int[] nodes, string key, double value, ComponentModel model)
        => new(type, path, nodes, new Dictionary<string, Value>(StringComparer.Ordinal) { [key] = new Value(value) }, model) { NoiseOff = true };
}
