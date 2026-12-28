using System.Text.Json.Nodes;
using CircuitRF.Core.Devices.Microstrip;
using CircuitRF.Diagnostics;
using CircuitRF.WBond;
using CircuitRF.WBond.Thermal;

namespace CircuitRF.Design.Plugins;

/// <summary>
/// brief DOH-9 R-doh9-3 — X9, the <c>temperature</c> host call: geometry, materials and currents in, temperatures out, for bond
/// wires and for board traces. Each is the solve the components run: a wire array is <see cref="WireConductiveBalance.Advance"/>,
/// the wBond's own, and a trace place is <see cref="TraceTemperature.AtPlace"/>, the one every microstrip line part reports
/// <c>TraceTemp</c> from. Also reached by <c>circuitRF plugin host</c> and the MCP <c>plugin</c> tool, with the same JSON.
/// </summary>
public static class ConductorTemperatureCall
{
    /// <summary>Answers <paramref name="call"/>: <c>wires</c> and <c>traces</c>, each a list (either may be absent). Throws
    /// <see cref="ConductorTemperatureRefusal"/> for anything it cannot read.</summary>
    public static JsonObject Answer(JsonObject call)
    {
        var wires = call["wires"] as JsonArray;
        var traces = call["traces"] as JsonArray;
        if (wires is null && traces is null)
            throw Refuse(Diagnostic.Create("plugin.temperature.nothing", DiagnosticSeverity.Error,
                "temperature takes wires, traces or both, each a list."));
        var reply = new JsonObject();
        if (wires is not null) reply["wires"] = new JsonArray([.. wires.Select((w, i) => (JsonNode)Wire(Obj(w, "wires", i)))]);
        if (traces is not null) reply["traces"] = new JsonArray([.. traces.Select((t, i) => (JsonNode)Trace(Obj(t, "traces", i)))]);
        return reply;
    }

    // ── wires ───────────────────────────────────────────────────────────────────

    private static JsonObject Wire(JsonObject w)
    {
        string name = Str(w, "name") ?? "wire";
        double d = Req(w, "diameter", name), len = Req(w, "length", name);
        int count = (int)(Num(w, "count") ?? 1);
        if (count < 1) throw Refuse(Diagnostic.Create("plugin.temperature.count", DiagnosticSeverity.Error,
            "{name}: count is 1 or more.", ("name", name)));
        string metal = Str(w, "material") ?? WireMaterials.Default.Name;
        var material = WireMaterials.ByName(metal) ?? throw Refuse(Diagnostic.Create("plugin.temperature.metal",
            DiagnosticSeverity.Error, "{name}: '{metal}' is not a shipped wire metal.", ("name", name), ("metal", metal)));
        double start = Req(w, "startC", name), end = Req(w, "endC", name);
        var (freqs, peaks, _) = Rf(w, name);
        // in moulding compound: its conductivity, and where the wires stand in it
        double mould = Num(w, "mouldK") ?? 0;
        double[] side = mould > 0 ? WireMould.Row(mould, count, Req(w, "pitch", name), Req(w, "height", name), d / 2) : new double[count];
        var specs = side.Select(g => new ThermalWireSpec(len, d, material) { SideWPerMK = g, SideC = Math.Min(start, end) }).ToList();
        // the array's RF current divides equally among its wires; its DC current is divided by the solve
        var perWire = Enumerable.Range(0, count).Select(_ => peaks.Select(p => p / count).ToArray()).ToList();
        var outcome = WireConductiveBalance.Advance(specs, start, end, new WireArrayDrive(Num(w, "dc") ?? 0.0, freqs, perWire));
        var o = new JsonObject { ["name"] = name };
        if (outcome.Solution is { Converged: true } s) { o["tempC"] = s.MaxC; o["state"] = "solved"; }
        else
        {
            o["tempC"] = null;
            o["state"] = outcome.Runaway ? "runaway" : "unsolved";
            if (outcome.LastConverged is { } last)
                o["lastConverged"] = new JsonObject { ["scale"] = outcome.ConvergedAt, ["tempC"] = last.MaxC };
        }
        return o;
    }

    // ── traces ──────────────────────────────────────────────────────────────────

    private static JsonObject Trace(JsonObject t)
    {
        string name = Str(t, "name") ?? "trace";
        var sub = t["substrate"] as JsonObject;
        double Sub(string key, double? fallback)
            => Num(t, key) ?? (sub is null ? null : Num(sub, key)) ?? fallback
               ?? throw Refuse(Diagnostic.Create("plugin.temperature.substrate-key", DiagnosticSeverity.Error,
                    "{name}: {key} is required (on the trace or in its substrate).", ("name", name), ("key", key)));
        double width = Req(t, "width", name);
        var line = new TraceLine(Sub("h", null), Sub("t", 35e-6), Sub("er", 1.0), Sub("sigma", 5.8e7), Sub("tanD", 0.0), Sub("roughness", 0.0),
                                 [new TraceSection(width, 0.0)], new TraceThermal(Req(t, "k", name), Req(t, "baseC", name)));
        var (freqs, peaks, volts) = Rf(t, name);
        double z0 = TraceTemperature.StaticZ0(width, line.HeightM, line.ThicknessM, line.EpsR);
        var v = peaks.Select((a, i) => volts[i] ?? a * z0).ToArray();   // no voltage: a matched line's
        var (temp, heat) = TraceTemperature.AtPlace(line, width, Num(t, "dc") ?? 0.0, freqs, peaks, v);
        var o = new JsonObject { ["name"] = name };
        bool solved = double.IsFinite(temp);
        o["tempC"] = solved ? temp : null;
        o["riseK"] = solved ? temp - line.Thermal.BaseC : null;
        o["heatWPerM"] = double.IsFinite(heat) ? heat : null;
        o["state"] = solved ? "solved" : "runaway";
        return o;
    }

    // ── reading ─────────────────────────────────────────────────────────────────

    private static ConductorTemperatureRefusal Refuse(Diagnostic d) => new(d);

    /// <summary>The <c>rf</c> list: each entry's <c>freq</c> (Hz), <c>peak</c> current (A) and, for a trace, optional peak
    /// <c>voltage</c> (V).</summary>
    private static (double[] Freqs, double[] Peaks, double?[] Volts) Rf(JsonObject o, string name)
    {
        if (o["rf"] is not JsonArray rf) return ([], [], []);
        var f = new double[rf.Count];
        var p = new double[rf.Count];
        var v = new double?[rf.Count];
        for (int i = 0; i < rf.Count; i++)
        {
            var e = Obj(rf[i], $"{name}'s rf", i);
            f[i] = Req(e, "freq", name);
            if (!(f[i] > 0)) throw Refuse(Diagnostic.Create("plugin.temperature.freq", DiagnosticSeverity.Error,
                "{name}: each rf entry's freq is a positive number of hertz.", ("name", name)));
            p[i] = Math.Abs(Req(e, "peak", name));
            v[i] = Num(e, "voltage") is { } volt ? Math.Abs(volt) : null;
        }
        return (f, p, v);
    }

    private static JsonObject Obj(JsonNode? n, string list, int i)
        => n as JsonObject ?? throw Refuse(Diagnostic.Create("plugin.temperature.not-object", DiagnosticSeverity.Error,
            "{list}[{i}] is not an object.", ("list", list), ("i", i)));

    private static double Req(JsonObject o, string key, string name)
        => Num(o, key) ?? throw Refuse(Diagnostic.Create("plugin.temperature.key", DiagnosticSeverity.Error,
            "{name}: {key} is required, as a number in base SI.", ("name", name), ("key", key)));

    private static double? Num(JsonObject o, string key)
        => PluginValueFormat.TryNumber(o[key], out double d) && double.IsFinite(d) ? d : null;

    private static string? Str(JsonObject o, string key)
        => o[key] is JsonValue v && v.TryGetValue<string>(out var s) && s.Trim().Length > 0 ? s.Trim() : null;
}

/// <summary>A <c>temperature</c> call that cannot be read, and why.</summary>
public sealed class ConductorTemperatureRefusal(Diagnostic diagnostic) : ArgumentException(diagnostic.Render())
{
    public Diagnostic Diagnostic { get; } = diagnostic;
}
