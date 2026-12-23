using System;
using System.Collections.Generic;
using System.Linq;
using CircuitRF.Core.Design;
using CircuitRF.Core.Netlist.Spice;

namespace CircuitRF.Design.Schematic;

/// <summary>
/// Import Netlist's reading of a SPICE file: what circuitRF does not recognise is drawn as a placeholder cell carrying the
/// line's own nets, and reported, where <see cref="SubcircuitTranslator"/>'s default refuses the definition it is in.
///
/// <para>The rule behind that refusal still holds: a circuit with a part missing must not simulate as though it were
/// whole. A placeholder is a symbol with no model, so a run of the imported cell refuses, naming it.</para>
///
/// <para>Nets are matched as the dialect matches them: without regard to case, and <c>gnd</c> is ground.</para>
/// </summary>
internal static class SubcircuitPlaceholders
{
    public static void Apply(List<SubcircuitTranslation> translations, SpiceNetlistResult result)
    {
        var names = new PlaceholderNames(translations.Select(t => t.Name));
        // A definition with ports and nothing inside is itself a placeholder: a supplier's stub, or one whose every line was unread.
        var stubs = translations.Where(t => t.Elements.Count == 0 && t.Definition.Ports.Count > 0)
                                .Select(t => t.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < translations.Count; i++)
        {
            var t = translations[i];
            if (stubs.Contains(t.Name)) { translations[i] = t with { Refusal = null, IsPlaceholder = true }; continue; }
            if (t.Elements.Count == 0) continue;

            var lines = t.Definition.Instances.GroupBy(n => n.InstanceName, StringComparer.Ordinal)
                                              .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            var net = NetNames(t.Definition.Ports);
            var elements = new List<SubcircuitElement>(t.Elements.Count);
            foreach (var e in t.Elements)
            {
                if (e.Refusal is null)
                {
                    elements.Add(e with
                    {
                        Nets = [.. e.Nets.Select(net)],
                        NotRecognised = e.SubcircuitName is { } called && stubs.Contains(called) ? $"'{called}' has nothing inside it in the file." : null,
                    });
                    continue;
                }
                // The line's own nets, not the translated element's: a behavioural source's are the ones its expression senses.
                var line = lines.GetValueOrDefault(e.InstanceName);
                var nets = (line?.NetBindings ?? e.Nets).Select(net).ToList();
                elements.Add(new SubcircuitElement(
                    e.InstanceName, e.Reference, nets, null, names.For(e.Reference, nets.Count),
                    line is null ? e.Parameters : [.. SubcircuitTranslator.InstanceParameters(line, null)], [], [], null)
                    { NotRecognised = e.Refusal });
            }

            translations[i] = t with
            {
                Elements = elements,
                Refusal = null,
                LeftOut = [.. result.Notes.Where(n => string.Equals(n.LostFrom, t.Name, StringComparison.OrdinalIgnoreCase))
                                          .Select(n => $"line {n.Line}: {n.Message}")],
            };
        }

        foreach (var (name, pins) in names.Made)
        {
            var cell = new Cell(name);
            cell.Ports.AddRange(Enumerable.Range(1, pins).Select(k => "P" + k));
            translations.Add(new SubcircuitTranslation(cell, [], [], null) { IsPlaceholder = true });
        }
    }

    /// <summary>One spelling per net, a port's own where it is one, and ground for <c>gnd</c>.</summary>
    private static Func<string, string> NetNames(IReadOnlyList<string> ports)
    {
        var spelling = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string p in ports) spelling.TryAdd(p, p);
        spelling.TryAdd("gnd", "0");
        return n => spelling.TryGetValue(n, out var known) ? known : spelling[n] = n;
    }
}

/// <summary>The cell each unrecognised component is drawn as: one per type and pin count, under the type's own name.</summary>
internal sealed class PlaceholderNames(IEnumerable<string> taken)
{
    private readonly HashSet<string> _taken = new(taken.Select(SubcircuitCellBuilder.SafeCellName), StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(string Type, int Pins), string> _names = [];

    public IEnumerable<(string Name, int Pins)> Made => _names.Select(kv => (kv.Value, kv.Key.Pins));

    public string For(string type, int pins)
    {
        var key = (type.ToUpperInvariant(), pins);
        if (_names.TryGetValue(key, out var have)) return have;
        string stem = SubcircuitCellBuilder.SafeCellName(type), name = stem;
        if (!_taken.Add(name))
            for (int k = pins; !_taken.Add(name = $"{stem}_{k}"); k++) { }
        return _names[key] = name;
    }
}
