// What a schematic draws inside a package.
//
// A die, its matching parts and its bond wires hang on a package's inside pins. None of them is on the board, so Update Layout does not
// place them and LVS does not miss them. The rule is the drawing's alone: follow the nets from the inside pins, through the parts, never
// through ground and never through a package. A net an outside pin of a package is on is the board's, and is as far as the inside goes.

using CircuitRF.Core.Design;

namespace CircuitRF.Design.Schematic;

/// <summary>The parts a schematic draws inside its packages.</summary>
/// <param name="Parts">Each part's instance name, and the package it is in.</param>
/// <param name="Crossings">Parts on both sides, which are the board's until the drawing says otherwise.</param>
public sealed record PackageInterior(IReadOnlyDictionary<string, string> Parts, IReadOnlyList<PackageInterior.Crossing> Crossings)
{
    /// <summary>A part wired to the inside of <paramref name="Package"/> and to a net of the board.</summary>
    public sealed record Crossing(string Package, string Part, string InsideNet, string BoardNet)
    {
        public override string ToString()
            => $"{Part} is wired inside {Package} (net '{InsideNet}') and to the board (net '{BoardNet}'). Only a package's leads join the two.";
    }

    public static readonly PackageInterior None = new(new Dictionary<string, string>(), []);

    /// <summary>What Update Layout and LVS say of the parts they leave out.</summary>
    public static string Left(string package, int count)
        => count == 1 ? $"1 part inside {package} is not on the board" : $"{count} parts inside {package} are not on the board";

    /// <summary>The parts left out, one line for each package.</summary>
    public IEnumerable<(string Package, IReadOnlyList<string> Parts)> NotIn(IReadOnlySet<string> placed)
        => Parts.Where(p => !placed.Contains(p.Key)).GroupBy(p => p.Value, p => p.Key, StringComparer.Ordinal)
                .OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => (g.Key, (IReadOnlyList<string>)[.. g.Order(StringComparer.Ordinal)]));

    public static PackageInterior Of(IEnumerable<EditableComponent> components, TestBench bench)
    {
        var drawn = new Dictionary<string, EditableComponent>(StringComparer.Ordinal);
        foreach (var c in components) if (c.InstanceName.Length > 0) drawn.TryAdd(c.InstanceName, c);
        if (!drawn.Values.Any(c => c.PackageType() is not null)) return None;

        var parts = new List<(EditableComponent Part, IReadOnlyList<string> Nets)>();
        var on = new Dictionary<string, List<(int Part, int Pin)>>(StringComparer.Ordinal);
        var board = new HashSet<string>(StringComparer.Ordinal);
        foreach (var inst in bench.Instances)
        {
            if (!drawn.TryGetValue(inst.InstanceName, out var comp) || comp.Disable is DisableState.Open or DisableState.Short) continue;
            for (int k = 0; k < inst.NetBindings.Count; k++)
            {
                string net = inst.NetBindings[k];
                (on.TryGetValue(net, out var list) ? list : on[net] = []).Add((parts.Count, k));
                if (comp.PackageType() is { } type && k < type.OuterPinCount) board.Add(net);
            }
            parts.Add((comp, inst.NetBindings));
        }

        var inside = new Dictionary<string, string>(StringComparer.Ordinal);
        var crossings = new List<Crossing>();
        var crossed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (package, nets) in parts)
        {
            if (package.PackageType() is not { } type) continue;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var next = new Queue<string>();
            void Reach(string net) { if (!IsGround(net) && !board.Contains(net) && seen.Add(net)) next.Enqueue(net); }
            foreach (string net in nets.Skip(type.OuterPinCount)) Reach(net);
            while (next.TryDequeue(out string? net))
                foreach (var (index, pin) in on[net])
                {
                    var (part, own) = parts[index];
                    if (part.Symbol == SymbolKind.WBond)
                    {
                        // Each array is a connection of its own: one wBond may hold the wires of the whole board.
                        if ((pin ^ 1) < own.Count) Reach(own[pin ^ 1]);
                        continue;
                    }
                    if (part.PackageType() is not null || IsPort(part)) continue;
                    if (inside.ContainsKey(part.InstanceName) || crossed.Contains(part.InstanceName)) continue;
                    if (own.FirstOrDefault(board.Contains) is { } outside)
                    {
                        crossed.Add(part.InstanceName);
                        crossings.Add(new Crossing(package.InstanceName, part.InstanceName, net, outside));
                        continue;
                    }
                    inside[part.InstanceName] = package.InstanceName;
                    foreach (string other in own) Reach(other);
                }
        }
        return inside.Count == 0 && crossings.Count == 0 ? None : new PackageInterior(inside, crossings);
    }

    private static bool IsGround(string net) => net == "0";

    /// <summary>Where a circuit is driven or read: it is on no board, and the net it is on stays what it is.</summary>
    private static bool IsPort(EditableComponent c)
        => Layout.SchematicSync.PortPlacement.IsPort(c) || !Layout.SchematicSync.SchematicLayoutPlanner.IsPhysical(c);
}
