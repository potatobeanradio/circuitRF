using CircuitRF.Core.Design;
using CircuitRF.Diagnostics;

namespace CircuitRF.Core.Elaboration;

/// <summary>What a device limit bounds.</summary>
public enum LimitQuantity { Voltage, Current, Power, Temperature }

/// <summary>
/// One resolved limit of one cell instance: <c>Vce_max</c> is the voltage of pin <see cref="PinA"/> minus pin
/// <see cref="PinB"/>, at most <see cref="Value"/>. <see cref="PinA"/> is the pin of a current limit; both are −1 for
/// <c>Pdiss</c> and <c>Tj</c>. Values are in base units (V, A, W) and °C.
/// </summary>
public sealed record DeviceLimit(string Key, LimitQuantity Quantity, int PinA, int PinB, bool IsMax, double Value)
{
    /// <summary>The quantity as the key names it: <c>Vce</c> of <c>Vce_max</c>.</summary>
    public string Name => Key[..Key.LastIndexOf('_')];

    public string Unit => Quantity switch
    {
        LimitQuantity.Voltage => "V",
        LimitQuantity.Current => "A",
        LimitQuantity.Power   => "W",
        _                     => "°C",
    };
}

/// <summary>A cell instance whose limits a run checks: its path, its cell, its pins and the node each pin is on.</summary>
public sealed record LimitedInstance(string Path, string Cell, IReadOnlyList<string> Pins, int[] Nodes, IReadOnlyList<DeviceLimit> Limits);

/// <summary>
/// The <c>limits</c> line's keys (a quantity plus <c>_max</c> or <c>_min</c>):
/// <list type="bullet">
/// <item><c>V&lt;p&gt;&lt;q&gt;</c>, pin p's voltage minus pin q's, the cell's own pin names matched case-insensitively;</item>
/// <item><c>I&lt;p&gt;</c>, the conduction current into pin p;</item>
/// <item><c>Pdiss_max</c>, the average dissipated power; <c>Tj_max</c>, the junction temperature in °C.</item>
/// </list>
/// Every refusal is a coded <see cref="Diagnostic"/>, raised at elaboration so <c>check</c> reports it too.
/// </summary>
public static class DeviceLimits
{
    /// <summary>The cell's limits with <paramref name="overrides"/> replacing them key by key.</summary>
    public static List<ParameterAssignment> Merge(IReadOnlyList<ParameterAssignment> cell, IReadOnlyList<ParameterAssignment>? overrides)
    {
        var merged = new List<ParameterAssignment>(cell);
        foreach (var o in overrides ?? [])
        {
            int i = merged.FindIndex(m => m.Name.Equals(o.Name, StringComparison.OrdinalIgnoreCase));
            if (i >= 0) merged[i] = o; else merged.Add(o);
        }
        return merged;
    }

    /// <summary>Parses and checks every key of one instance; throws <see cref="InvalidOperationException"/> naming it.</summary>
    public static List<DeviceLimit> Resolve(string path, string cell, IReadOnlyList<string> pins,
                                            IEnumerable<(string Key, double Value)> values)
    {
        var list = new List<DeviceLimit>();
        foreach (var (key, value) in values)
            list.Add(Parse(path, cell, key, pins, value));
        foreach (var lo in list.Where(l => !l.IsMax))
            if (list.FirstOrDefault(hi => hi.IsMax && hi.Quantity == lo.Quantity && hi.PinA == lo.PinA && hi.PinB == lo.PinB) is { } max
                && !(lo.Value < max.Value))
                throw Refuse(MinNotBelowMax(path, lo.Key, lo.Value, max.Key, max.Value));
        return list;
    }

    /// <summary>One key against the cell's pins.</summary>
    public static DeviceLimit Parse(string path, string cell, string key, IReadOnlyList<string> pins, double value)
    {
        int us = key.LastIndexOf('_');
        string suffix = us > 0 ? key[(us + 1)..] : "";
        bool isMax = suffix.Equals("max", StringComparison.OrdinalIgnoreCase);
        if (!isMax && !suffix.Equals("min", StringComparison.OrdinalIgnoreCase))
            throw Refuse(UnknownQuantity(path, key));
        string name = key[..us];
        if (!double.IsFinite(value)) throw Refuse(NotANumber(path, key));

        if (name.Equals("Pdiss", StringComparison.OrdinalIgnoreCase) || name.Equals("Tj", StringComparison.OrdinalIgnoreCase))
        {
            if (!isMax) throw Refuse(MinOnMaxOnly(path, key));
            var q = char.ToUpperInvariant(name[0]) == 'P' ? LimitQuantity.Power : LimitQuantity.Temperature;
            return new DeviceLimit(key, q, -1, -1, true, value);
        }

        string rest = name.Length > 1 ? name[1..] : "";
        int Pin(string s) => pins.ToList().FindIndex(p => p.Equals(s, StringComparison.OrdinalIgnoreCase));
        switch (char.ToUpperInvariant(name[0]))
        {
            case 'I':
                int pin = Pin(rest);
                if (pin < 0) throw Refuse(UnknownPin(path, cell, key, pins));
                return new DeviceLimit(key, LimitQuantity.Current, pin, -1, isMax, value);
            case 'V':
                var splits = new List<(int A, int B)>();
                for (int i = 1; i < rest.Length; i++)
                    if (Pin(rest[..i]) is int a and >= 0 && Pin(rest[i..]) is int b and >= 0 && a != b) splits.Add((a, b));
                if (splits.Count == 0) throw Refuse(UnknownPin(path, cell, key, pins));
                if (splits.Count > 1)
                    throw Refuse(AmbiguousPins(path, key, string.Join(" or ", splits.Select(s => $"{pins[s.A]}–{pins[s.B]}"))));
                return new DeviceLimit(key, LimitQuantity.Voltage, splits[0].A, splits[0].B, isMax, value);
            default:
                throw Refuse(UnknownQuantity(path, key));
        }
    }

    private static InvalidOperationException Refuse(Diagnostic d) => new(d.Render());

    // ── the refusals ─────────────────────────────────────────────────────────

    public static Diagnostic UnknownQuantity(string path, string key) => Diagnostic.Create(
        "limits.key.unknown", DiagnosticSeverity.Error,
        "'{path}': '{key}' is not a device limit. A limit is a quantity and _max or _min: V<p><q> (pin p's voltage minus pin q's), " +
        "I<p> (the current into pin p), Pdiss_max (W) or Tj_max (°C).",
        ("path", path), ("key", key));

    public static Diagnostic UnknownPin(string path, string cell, string key, IReadOnlyList<string> pins) => Diagnostic.Create(
        "limits.key.pin", DiagnosticSeverity.Error,
        "'{path}': limit {key} names a pin cell '{cell}' does not have; its pins are {pins}.",
        ("path", path), ("key", key), ("cell", cell), ("pins", string.Join(", ", pins)));

    public static Diagnostic AmbiguousPins(string path, string key, string splits) => Diagnostic.Create(
        "limits.key.ambiguous", DiagnosticSeverity.Error,
        "'{path}': limit {key} can be read as {splits}; rename a pin so the pair is read one way.",
        ("path", path), ("key", key), ("splits", splits));

    public static Diagnostic MinNotBelowMax(string path, string min, double lo, string max, double hi) => Diagnostic.Create(
        "limits.min-not-below-max", DiagnosticSeverity.Error,
        "'{path}': {min}={lo} is not below {max}={hi}.",
        ("path", path), ("min", min), ("lo", lo), ("max", max), ("hi", hi));

    public static Diagnostic MinOnMaxOnly(string path, string key) => Diagnostic.Create(
        "limits.min-not-allowed", DiagnosticSeverity.Error,
        "'{path}': {key} is not a limit; Pdiss and Tj take only _max.",
        ("path", path), ("key", key));

    public static Diagnostic NotANumber(string path, string key) => Diagnostic.Create(
        "limits.value", DiagnosticSeverity.Error,
        "'{path}': limit {key} is not a real number.",
        ("path", path), ("key", key));

    public static Diagnostic OnPrimitive(string path, string reference) => Diagnostic.Create(
        "limits.on-primitive", DiagnosticSeverity.Error,
        "'limits {path}' names a {reference}, a bare primitive. Limits belong to a cell: wrap the device in a define and give " +
        "the define a limits line.",
        ("path", path), ("reference", reference));

    public static Diagnostic NoInstance(string path) => Diagnostic.Create(
        "limits.no-instance", DiagnosticSeverity.Error,
        "'limits {path}' names no cell instance in the netlist.",
        ("path", path));
}
