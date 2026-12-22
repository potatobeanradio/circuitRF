using System.Globalization;
using System.Text.Json.Nodes;

namespace CircuitRF.Design.Plugins;

/// <summary>A readout as it is shown: one line of text, or a table whose every cell is already formatted.</summary>
public sealed record PluginReadoutValue(string? Text, IReadOnlyList<string>? Columns, IReadOnlyList<IReadOnlyList<string>>? Rows)
{
    public static readonly PluginReadoutValue Empty = new("—", null, null);
    public bool IsTable => Columns is not null;

    /// <summary>Each cell's judged state (<see cref="PluginStepStates.IsJudged"/>), or null, in <see cref="Rows"/>' own order; null when the
    /// table judges nothing. A cell carries one as <c>{"text": "52 %", "state": "poor"}</c>.</summary>
    public IReadOnlyList<IReadOnlyList<string?>>? States { get; init; }

    /// <summary>Whether it reads the same as <paramref name="o"/>, cell for cell.</summary>
    public bool SameAs(PluginReadoutValue o)
        => ReferenceEquals(this, o) || Text == o.Text && Rows?.Count == o.Rows?.Count && (Columns ?? []).SequenceEqual(o.Columns ?? [])
           && (Rows ?? []).Zip(o.Rows ?? [], (a, b) => a.SequenceEqual(b)).All(x => x)
           && States?.Count == o.States?.Count && (States ?? []).Zip(o.States ?? [], (a, b) => a.SequenceEqual(b)).All(x => x);
}

/// <summary>
/// Turns what a plugin returns in base SI into what a panel shows (<c>plugins.md</c> §5.2): a number with an SI prefix
/// and the unit, so a plugin never formats a number for display. A string is shown as the plugin wrote it.
/// </summary>
public static class PluginValueFormat
{
    private static readonly (string Prefix, double Scale)[] Prefixes =
        [("T", 1e12), ("G", 1e9), ("M", 1e6), ("k", 1e3), ("", 1), ("m", 1e-3), ("µ", 1e-6), ("n", 1e-9), ("p", 1e-12), ("f", 1e-15)];

    /// <summary><paramref name="v"/> in <paramref name="unit"/> with an SI prefix: <c>2.4 GHz</c>, <c>18.7 mm</c>,
    /// <c>3.3 nH</c>. A logarithmic or unitless value takes no prefix.</summary>
    public static string Number(double v, string? unit)
    {
        if (!double.IsFinite(v)) return "—";
        string u = Glyph(unit ?? "");
        bool prefixed = u.Length > 0 && unit is not ("dB" or "dBm" or "dBc" or "dBW" or "deg" or "%");
        if (!prefixed || v == 0) return Join(v.ToString("G4", CultureInfo.InvariantCulture), u);
        double a = Math.Abs(v);
        foreach (var (p, s) in Prefixes)
            if (a >= s * 0.9995) return Join((v / s).ToString("G4", CultureInfo.InvariantCulture), p + u);
        var (lp, ls) = Prefixes[^1];
        return Join((v / ls).ToString("G4", CultureInfo.InvariantCulture), lp + u);

        static string Join(string n, string u) => u.Length == 0 ? n : $"{n} {u}";
    }

    /// <summary>
    /// A JSON number of any kind as a double. A parsed reply holds a <c>JsonElement</c>, which reads as a double; a
    /// <c>JsonObject</c> built in process holds the CLR value it was given, and an <c>int</c> there fails
    /// <c>TryGetValue&lt;double&gt;</c> — read as absent, a wire count of 12 was solved as one wire.
    /// </summary>
    public static bool TryNumber(JsonNode? node, out double value)
    {
        value = double.NaN;
        if (node is not JsonValue v || v.GetValueKind() != System.Text.Json.JsonValueKind.Number) return false;
        return v.TryGetValue(out value)
            || double.TryParse(v.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    /// <summary>A unit as the editors show it.</summary>
    public static string Glyph(string unit) => unit switch { "Ohm" => "Ω", "metre" => "m", "deg" => "°", _ => unit };

    /// <summary>
    /// A value from a reply as text: a number in <paramref name="unit"/>; <c>{value, unit}</c> in its own unit; a
    /// quantity's <c>{text}</c> as written; a string as written; true/false; anything else as its JSON.
    /// </summary>
    public static string Text(JsonNode? value, string? unit)
    {
        switch (value)
        {
            case null: return "—";
            case JsonValue v when v.TryGetValue<double>(out double d): return Number(d, unit);
            case JsonValue v when v.TryGetValue<string>(out var s): return s;
            case JsonValue v when v.TryGetValue<bool>(out bool b): return b ? "true" : "false";
            case JsonObject o when o["text"] is JsonValue t && t.TryGetValue<string>(out var ts): return ts;
            case JsonObject o when o["value"] is JsonValue n && n.TryGetValue<double>(out double nv):
                return Number(nv, o["unit"] is JsonValue un && un.TryGetValue<string>(out var us) ? us : unit);
            default: return value.ToJsonString();
        }
    }

    /// <summary>
    /// A readout from a reply: a table when it carries <c>columns</c> and <c>rows</c> (<c>plugins.md</c> §5.2), each
    /// number formatted in its column's unit; otherwise one line.
    /// </summary>
    public static PluginReadoutValue Readout(JsonNode? value, string? unit)
    {
        if (value is JsonObject o && o["columns"] is JsonArray cols)
        {
            var units = o["units"] as JsonArray;
            var headers = cols.Select(c => Text(c, null)).ToList();
            var rows = new List<IReadOnlyList<string>>();
            var states = new List<IReadOnlyList<string?>>();
            if (o["rows"] is JsonArray ra)
                foreach (var r in ra)
                {
                    var cells = new List<string>();
                    if (r is JsonArray ca)
                        for (int i = 0; i < ca.Count; i++)
                        {
                            string? u = units is not null && i < units.Count && units[i] is JsonValue uv && uv.TryGetValue<string>(out var us) && us.Length > 0 ? us : null;
                            cells.Add(Text(ca[i], u));
                        }
                    rows.Add(cells);
                    states.Add(r is JsonArray ja ? [.. ja.Select(StateOf)] : []);
                }
            return new PluginReadoutValue(null, headers, rows) { States = states.Any(s => s.Any(x => x is not null)) ? states : null };
        }
        return new PluginReadoutValue(value is null ? "—" : Text(value, unit), null, null);
    }

    private static string? StateOf(JsonNode? cell)
        => cell is JsonObject o && o["state"] is JsonValue v && v.TryGetValue<string>(out var s) && PluginStepStates.IsJudged(s) ? s : null;

    /// <summary>
    /// What a control shows for a value a reply <c>set</c>s: a quantity's number with its prefix and unit, so it reads
    /// back through the expression engine to the same value; anything else as <see cref="Text"/>.
    /// </summary>
    public static string ControlText(PluginParam p, JsonNode? value)
    {
        if (p.Kind == PluginParamKind.Quantity)
        {
            double? v = value switch
            {
                JsonValue jv when jv.TryGetValue<double>(out double d) => d,
                JsonObject o when o["value"] is JsonValue n && n.TryGetValue<double>(out double nv) => nv,
                _ => null,
            };
            if (value is JsonObject to && to["text"] is JsonValue t && t.TryGetValue<string>(out var ts)) return ts;
            if (v is { } x)
            {
                // Expression-engine spelling: 'u' for micro and the unit name, not the glyph.
                string shown = Number(x, p.Unit);
                return shown.Replace("µ", "u").Replace("Ω", "Ohm");
            }
        }
        if (p.Kind is PluginParamKind.Int or PluginParamKind.Real && value is JsonValue nvj && nvj.TryGetValue<double>(out double num))
            return num.ToString(p.Kind == PluginParamKind.Int ? "0" : "R", CultureInfo.InvariantCulture);
        return Text(value, null);
    }

    /// <summary>
    /// A <c>table</c> view or table readout (<c>plugins.md</c> §5.2) as CSV, for <c>plugin run -o</c>: the plugin's own
    /// numbers in base SI, so a script reads back exactly what was sent, with each column's unit in its heading
    /// (<c>Length [metre]</c>). Text cells are written as given. RFC 4180 quoting; lines end in <c>\n</c>.
    /// </summary>
    public static string Csv(JsonNode? table)
    {
        if (table is not JsonObject o || o["columns"] is not JsonArray cols) return "";
        var units = o["units"] as JsonArray;
        var sb = new System.Text.StringBuilder();
        var heads = new List<string>();
        for (int i = 0; i < cols.Count; i++)
        {
            string head = cols[i] is JsonValue hv && hv.TryGetValue<string>(out var hs) ? hs : cols[i]?.ToJsonString() ?? "";
            string? u = units is not null && i < units.Count && units[i] is JsonValue uv && uv.TryGetValue<string>(out var us) && us.Length > 0 ? us : null;
            heads.Add(u is null ? head : $"{head} [{u}]");
        }
        sb.Append(string.Join(",", heads.Select(Quote))).Append('\n');
        if (o["rows"] is JsonArray rows)
            foreach (var r in rows)
            {
                var cells = r is JsonArray ca ? ca.Select(Cell) : [];
                sb.Append(string.Join(",", cells.Select(Quote))).Append('\n');
            }
        return sb.ToString();

        static string Cell(JsonNode? c) => c switch
        {
            null => "",
            JsonValue v when v.TryGetValue<double>(out double d) => d.ToString("R", CultureInfo.InvariantCulture),
            JsonValue v when v.TryGetValue<string>(out var t) => t,
            JsonObject c4 when c4["text"] is JsonValue ct && ct.TryGetValue<string>(out var cts) && c4["value"] is null => cts,
            JsonObject q when q["value"] is JsonValue qv && qv.TryGetValue<double>(out double qd) => qd.ToString("R", CultureInfo.InvariantCulture),
            _ => c.ToJsonString(),
        };

        static string Quote(string cell)
            => cell.IndexOfAny([',', '"', '\n', '\r']) < 0 ? cell : "\"" + cell.Replace("\"", "\"\"") + "\"";
    }
}
