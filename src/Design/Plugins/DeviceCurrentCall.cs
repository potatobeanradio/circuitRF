using System.Globalization;
using System.Text.Json.Nodes;
using CircuitRF.Core.Design;
using CircuitRF.Core.Devices;
using CircuitRF.Core.Devices.Composed;
using CircuitRF.Core.Expressions;
using CircuitRF.Diagnostics;

namespace CircuitRF.Design.Plugins;

/// <summary>
/// The <c>deviceCurrent</c> host call: what a composed FET's channel conducts (<see cref="ChannelCurrent"/>) along one period of its
/// intrinsic voltages, as a harmonic-balance result has them, and over a grid of voltages with the traps held as that period holds
/// them. A loadline and the IV curves under it are then one evaluation of one model.
/// </summary>
public static class DeviceCurrentCall
{
    private const int MostPoints = 200_000;

    public static JsonObject Answer(JsonObject call, string? workspace)
    {
        ArgumentNullException.ThrowIfNull(call);
        string file = (string?)call["model"] is { Length: > 0 } m ? m : throw Refuse("model", "deviceCurrent takes model, a .cmodel file.");
        var loaded = ComposedModelCache.Load(Path.IsPathRooted(file) || workspace is null ? file : Path.Combine(workspace, file));
        int n = loaded.N0;
        double ratio = 1;
        var switches = ComposedSwitches.Default;
        foreach (var (name, value) in call["params"] as JsonObject ?? [])
        {
            if (name is "N" or "W")
            {
                // as a number, or as the text an instance line has
                if (!double.TryParse(value?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) || !(v > 0)) throw Refuse("size", "{name} is a number above 0, in base SI.", ("name", name));
                if (name == "N") n = (int)Math.Round(v); else ratio = v / loaded.W0;
            }
            else if (ComposedSwitches.IsSwitch(name)) switches = switches.With(name, BooleanParameter.Parse(name, new Value(value?.ToString() ?? "")));
            else throw Refuse("param", "deviceCurrent does not take the parameter '{name}'; it takes N, W, {switches}.", ("name", name), ("switches", string.Join(", ", ComposedSwitches.Names)));
        }
        if (!PluginValueFormat.TryNumber(call["tempC"], out double t)) throw Refuse("temperature", "deviceCurrent takes tempC, the device's temperature in °C.");
        // at that temperature, whatever it dissipates
        var core = new ComposedCoreModel(loaded, n, t, switches with { SelfHeating = false }, widthRatio: ratio);

        double[] vgs = List(call, "vgs"), vds = List(call, "vds");
        if (vgs.Length != vds.Length || vgs.Length == 0) throw Refuse("samples", "vgs and vds are one period each, evenly spaced, with as many samples as each other.");
        double[] held = ChannelCurrent.Hold(core, vgs, vds);
        var reply = new JsonObject
        {
            ["current"] = Numbers(vgs.Select((g, i) => ChannelCurrent.Drain(core, held, g, vds[i]))),
            ["held"] = new JsonObject([.. held.Select((h, k) => KeyValuePair.Create(core.StateName(k), (JsonNode?)h))]),
            ["periphery"] = n * loaded.W0 * ratio,
        };
        if (call["network"] is JsonValue asked && asked.TryGetValue(out bool wanted) && wanted)
        {
            // the device from its terminals to its channel, at this size: its network, and its charges as capacitances
            var cell = loaded.Network.Synthesize("device", n, loaded.N0, 1, new Instance(ComposedNetworkTemplate.CoreInstanceName, "R", ["gi", "di", "si"], []), widthRatio: ratio, offsetRatio: loaded.WidthOffsetRatio);
            var (cgs, cgd, cds) = ChannelCurrent.Capacitance(core, held, vgs, vds);
            reply["capacitance"] = new JsonObject { ["cgs"] = cgs, ["cgd"] = cgd, ["cds"] = cds };
            reply["pins"] = new JsonArray([.. cell.Ports.Select(p => (JsonNode)p)]);
            reply["network"] = new JsonArray([.. cell.Instances.Where(i => i.InstanceName != ComposedNetworkTemplate.CoreInstanceName)
                .Select(i => (JsonNode)$"{i.Reference}:{i.InstanceName} {string.Join(' ', i.NetBindings)} {string.Join(' ', i.Overrides.Select(o => $"{o.Name}={o.Expression}{(string.IsNullOrEmpty(o.Unit) ? "" : " " + o.Unit)}"))}".TrimEnd())]);
        }
        if (call["grid"] is JsonObject grid)
        {
            double[] gs = List(grid, "vgs"), ds = List(grid, "vds");
            if ((long)gs.Length * ds.Length > MostPoints) throw Refuse("grid", "The grid has {points} points; {most} is the most.", ("points", (long)gs.Length * ds.Length), ("most", MostPoints));
            reply["grid"] = new JsonArray([.. gs.Select(g => (JsonNode)Numbers(ds.Select(d => ChannelCurrent.Drain(core, held, g, d))))]);
        }
        return reply;
    }

    private static JsonArray Numbers(IEnumerable<double> v) => new([.. v.Select(x => (JsonNode?)(double.IsFinite(x) ? x : null))]);

    private static double[] List(JsonObject o, string key)
        => o[key] is JsonArray a ? [.. a.Select(x => PluginValueFormat.TryNumber(x, out double v) && double.IsFinite(v) ? v : throw Refuse("numbers", "{key} is a list of numbers.", ("key", key)))]
                                 : throw Refuse("volts", "deviceCurrent takes {key}, a list of volts.", ("key", key));

    private static PluginCallRefusal Refuse(string id, string template, params (string, object?)[] arguments)
        => new(Diagnostic.Create("plugin.device-current." + id, DiagnosticSeverity.Error, template, arguments));
}
