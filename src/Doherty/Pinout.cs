// Which pin of the package does what: the functions a pin can have, the ready-made pinouts of the laminate module, and what is wrong with a pinout before
// anything is drawn from it. A module's pinout is only accepted where DohertyModule's routes reach it: every other place is refused by name, never drawn wrong.
using System.Globalization;

namespace CircuitRF.Doherty;

/// <summary>What a pin can be: the name on the drawing, the words the panel lists, and how a leadless package's pad text calls it.</summary>
public sealed record PinFunction(string Net, string Words, string Role, string Colour);

/// <summary>One thing wrong with a pinout; the design is refused for an error only.</summary>
public sealed record PinoutProblem(bool Error, string Text);

public static class Pinout
{
    public static readonly IReadOnlyList<PinFunction> Functions =
    [
        new("GND", "Ground", "", "#8a8f98"), new("NC", "Not connected", "", "#d5d8dd"),
        new("RF", "RF in", "", "#2f7ed8"), new("OUT", "RF out", "", "#d9480f"),
        new("VDD_M", "Main drain", "D1", "#c92a2a"), new("VDD_P", "Peaking drain", "D2", "#e8590c"), new("VDD_D", "Driver drain", "", "#f08c00"),
        new("VG_M", "Main gate", "G1", "#2b8a3e"), new("VG_P", "Peaking gate", "G2", "#5c940d"), new("VG_D", "Driver gate", "", "#0b7285"),
        new("VBW_M", "Main baseband", "V1", "#862e9c"), new("VBW_P", "Peaking baseband", "V2", "#5f3dc4"),
    ];
    public static PinFunction Function(string net) => Functions.FirstOrDefault(f => f.Net == net) ?? Functions[1];
    public static PinFunction? FromWords(string words) => Functions.FirstOrDefault(f => f.Words == words);

    /// <summary>The side of the module a pin is on, seen from above.</summary>
    public static string Side(ModulePin p) => Math.Abs(p.X) / DohertyModule.Width > Math.Abs(p.Y) / DohertyModule.Height ? p.X < 0 ? "left" : "right" : p.Y > 0 ? "top" : "bottom";

    // ── the laminate module ─────────────────────────────────────────────────────

    /// <summary>The nets a module has to bring out, and the pins its routes reach for each. The rest are ground or not connected.</summary>
    public static readonly IReadOnlyDictionary<string, int[]> Reach = new Dictionary<string, int[]>
    {
        ["RF"] = [5], ["OUT"] = [15], ["VDD_M"] = [11, 10, 12], ["VDD_P"] = [3, 2], ["VDD_D"] = [4], ["VG_M"] = [9], ["VG_P"] = [6], ["VG_D"] = [8],
    };

    /// <summary>The ready-made pinouts: the module's own first. Each is the one before it with some nets on other pins.</summary>
    public static readonly IReadOnlyList<(string Name, IReadOnlyList<ModulePin> Pins)> Ready =
    [
        ("Standard", DohertyModule.Pins),
        ("Main drain on 12", Moved(("VDD_M", 12))),
        ("Main drain on 10", Moved(("VDD_M", 10))),
        ("Peaking drain on 2", Moved(("VDD_P", 2))),
        ("No unused pins", Named(DohertyModule.Pins, p => p.Name == "NC" ? "GND" : p.Name)),
    ];

    private static IReadOnlyList<ModulePin> Named(IReadOnlyList<ModulePin> pins, Func<ModulePin, string> name) => [.. pins.Select(p => p with { Name = name(p) })];

    /// <summary>The module's own pinout with some nets on other pins; the pin a net leaves is not connected.</summary>
    private static IReadOnlyList<ModulePin> Moved(params (string Net, int To)[] moves) =>
        Named(DohertyModule.Pins, p => moves.FirstOrDefault(m => m.To == p.Number).Net ?? (moves.Any(m => m.Net == p.Name) ? "NC" : p.Name));

    /// <summary>The module's pins with the functions of <paramref name="rows"/> (pin number, net); a pin no row names keeps its own.</summary>
    public static IReadOnlyList<ModulePin> Of(IReadOnlyList<(int Pin, string Net)> rows) =>
        Named(DohertyModule.Pins, p => rows.LastOrDefault(r => r.Pin == p.Number).Net ?? p.Name);

    /// <summary>What is wrong with a module's pinout: a net with no pin or two, one the routes do not reach, RF beside RF, and an RF pin with no ground
    /// beside it. <paramref name="amps"/> is the most each supply draws; one pin with its vias takes <see cref="PinAmps"/>.</summary>
    public static IReadOnlyList<PinoutProblem> Check(IReadOnlyList<ModulePin> pins, IReadOnlyDictionary<string, double>? amps = null)
    {
        var found = new List<PinoutProblem>();
        foreach (var (net, reach) in Reach)
        {
            string words = Function(net).Words;
            int[] on = [.. pins.Where(p => p.Name == net).Select(p => p.Number)];
            if (on.Length == 0) found.Add(new(true, $"{words} has no pin: {Pins(reach)}."));
            else if (on.Length > 1) found.Add(new(true, $"{words} is on {Pins(on, "and")}: the module takes it to one."));
            else if (!reach.Contains(on[0])) found.Add(new(true, $"{words} cannot be routed to pin {on[0]}: {Pins(reach)}."));
            if (amps is not null && amps.TryGetValue(net, out double a) && a > PinAmps)
                found.Add(new(false, $"{words} draws {a.ToString("0.0", CultureInfo.InvariantCulture)} A at peak power; one pin takes {PinAmps.ToString("0.#", CultureInfo.InvariantCulture)} A."));
        }
        foreach (var p in pins.Where(p => p.Name.StartsWith("VBW", StringComparison.Ordinal))) found.Add(new(true, $"Pin {p.Number}: a module has no {Function(p.Name).Words.ToLowerInvariant()} pin."));
        found.AddRange(Neighbours([.. pins.Select(p => (p.Number.ToString(CultureInfo.InvariantCulture), p.Name))], ground: true));
        return found;
    }

    /// <summary>The most a supply pin with its two vias takes, A: 1.5 A drops 49 mV and heats it by 72 mW, and half as much heat again is where it stops.</summary>
    public const double PinAmps = 2;

    // ── any package ─────────────────────────────────────────────────────────────

    /// <summary>RF in beside RF out, and an RF pin with no ground at its side, of the pins in their order round the package.</summary>
    private static IEnumerable<PinoutProblem> Neighbours(IReadOnlyList<(string Pin, string Net)> round, bool ground)
    {
        for (int i = 0; i < round.Count; i++)
        {
            if (round[i].Net is not ("RF" or "OUT")) continue;
            string[] beside = [round[(i + round.Count - 1) % round.Count].Net, round[(i + 1) % round.Count].Net];
            string words = Function(round[i].Net).Words;
            if (round[i].Net == "RF" && beside.Contains("OUT")) yield return new(true, "RF in is beside RF out.");
            if (ground && round[i].Net == "OUT" && beside.Any(n => n != "GND")) yield return new(false, $"{words} (pin {round[i].Pin}) wants ground on both sides.");
            if (ground && round[i].Net == "RF" && beside.Any(n => n is "VDD_M" or "VDD_P")) yield return new(false, $"{words} (pin {round[i].Pin}) is beside a final-stage supply.");
        }
    }

    /// <summary>A leadless package's pads as its <c>pads</c> text says them, from the functions of its pins: gates, drains and baseband leads.</summary>
    public static string PadText(IReadOnlyList<(string Pin, string Net)> rows) =>
        string.Join(", ", rows.Select(r => (Function(r.Net).Role, r.Pin)).Where(r => r.Role.Length > 0).Select(r => $"{r.Role} {r.Pin}"));

    /// <summary>What is wrong with a leadless package's pinout: a gate or a drain with no pad, or one function on two.</summary>
    public static IReadOnlyList<PinoutProblem> CheckPads(IReadOnlyList<(string Pin, string Net)> rows)
    {
        var found = new List<PinoutProblem>();
        foreach (string net in new[] { "VG_M", "VDD_M", "VG_P", "VDD_P", "VBW_M", "VBW_P" })
        {
            string[] on = [.. rows.Where(r => r.Net == net).Select(r => r.Pin)];
            if (on.Length == 0 && !net.StartsWith("VBW", StringComparison.Ordinal)) found.Add(new(true, $"{Function(net).Words} has no pad."));
            if (on.Length > 1) found.Add(new(true, $"{Function(net).Words} is on pads {string.Join(" and ", on)}: one is used."));
        }
        foreach (var r in rows.Where(r => r.Net is "RF" or "OUT" or "VDD_D" or "VG_D")) found.Add(new(true, $"Pad {r.Pin}: {Function(r.Net).Words} is for a module."));
        return found;
    }

    private static string Pins(IReadOnlyList<int> n, string last = "or") => n.Count == 1 ? $"pin {n[0]}" : $"pins {string.Join(", ", n.Order().SkipLast(1))} {last} {n.Max()}";
}
