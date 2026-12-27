using CircuitRF.Core.Design;

namespace CircuitRF.Core.Netlist.Spice;

/// <summary>
/// One spelling for each net of a definition. This dialect ignores case in net names and circuitRF does not, so a port declared
/// <c>VO+</c> and used as <c>Vo+</c> became two nets: the element inside was left connected to nothing, and nothing said so.
/// The port's spelling wins, then the first use.
/// </summary>
public static class SpiceNetCase
{
    /// <summary>The spelling each net of <paramref name="cell"/> takes, by its name in any case.</summary>
    public static Dictionary<string, string> Spellings(Cell cell)
    {
        var spelled = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string net in cell.Ports.Concat(cell.Instances.SelectMany(i => i.NetBindings))) spelled.TryAdd(net, net);
        return spelled;
    }

    /// <summary><paramref name="nets"/> in those spellings; a net not yet seen keeps its own and is remembered.</summary>
    public static IReadOnlyList<string> Align(IReadOnlyList<string> nets, Dictionary<string, string> spelled)
    {
        foreach (string net in nets) spelled.TryAdd(net, net);
        return nets.All(n => spelled[n] == n) ? nets : [.. nets.Select(n => spelled[n])];
    }

    /// <summary>Gives every element line of <paramref name="cell"/> the one spelling.</summary>
    public static void Align(Cell cell)
    {
        var spelled = Spellings(cell);
        for (int i = 0; i < cell.Instances.Count; i++)
        {
            var inst = cell.Instances[i];
            var nets = Align(inst.NetBindings, spelled);
            if (!ReferenceEquals(nets, inst.NetBindings))
                cell.Instances[i] = new Instance(inst.InstanceName, inst.Reference, nets, inst.Overrides) { RefNetBinding = inst.RefNetBinding };
        }
    }
}
