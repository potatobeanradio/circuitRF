// The laminate a module is drawn on: the user's own PCB technology, or circuitRF's own for modules, and the module's
// artwork before anything stands on it — its outline, its pads on the underside named for a usual pinout, and the metal under the dies.
using System.Globalization;
using System.Text.Json.Nodes;
using CircuitRF.PaDesign;

namespace CircuitRF.PaDesign.Plugin;

internal static class Laminate
{
    /// <summary>Package types that are a laminate with parts on it, not a frame with leads.</summary>
    public static bool Is(string type) => type.Trim().StartsWith("LGA", StringComparison.OrdinalIgnoreCase);

    public const string Shipped = "module-4layer_laminate_0.3mm";
    private const double DrainEnd = 1.7e-3, DeviceY = 1.4e-3, LandWidth = 1e-3, LandDepth = 0.4e-3, BarWidth = 0.1e-3, BarPitch = 0.25e-3;

    /// <summary>A usual pinout, by pad (assumed): RF in on the left, RF out on the right, the main device's bias along the lower side.</summary>
    private static readonly string[] Pinout =
    [
        "GND", "NC", "VD2_P", "VD1_P", "RF_IN", "VG2_P", "VG1_P", "VG1_M", "VG2_M", "VD1_M", "VD2_M", "NC", "GND",
        "GND", "GND", "GND", "RF_OUT", "GND", "GND", "GND", "GND", "GND", "GND", "GND", "GND", "GND",
    ];

    /// <summary>Where the wires of each device land, in the plan's frame (drains along +y, which is to the right on the module): the drain's
    /// landing in a fixed place, the gate's past the last of <paramref name="parts"/>. The main device is the lower one; a single path's stands in the middle.</summary>
    public static JsonObject Inside(JsonArray? parts, double gap, bool one = false)
    {
        JsonObject End(string name, double x, double y) => new() { ["name"] = name, ["x"] = x, ["y"] = y, ["width"] = LandWidth, ["height"] = LandDepth };
        double Gate(string path) => (parts?.OfType<JsonObject>().Where(o => ((string)o["name"]!).StartsWith(path, StringComparison.Ordinal))
            .Min(o => (double)o["y"]! - (double)o["height"]! / 2) ?? 0) - gap - LandDepth / 2;
        return new JsonObject
        {
            ["innerEnds"] = one ? new JsonArray(End("D1", 0, DrainEnd), End("G1", 0, Gate("final"))) : new JsonArray(End("D1", DeviceY, DrainEnd), End("D2", -DeviceY, DrainEnd), End("G1", DeviceY, Gate("main")), End("G2", -DeviceY, Gate("peaking"))),
            ["leadTop"] = 0.0,
        };
    }

    /// <summary>What does not fit side by side on the laminate, or null.</summary>
    public static string? Misfit(JsonArray? parts, double gap, bool one = false)
    {
        var all = (parts ?? []).OfType<JsonObject>().ToList();
        double widest = all.Count == 0 ? 0 : all.Max(o => (double)o["width"]!), low = all.Count == 0 ? 0 : all.Min(o => (double)o["y"]! - (double)o["height"]! / 2);
        return !one && widest > 2 * DeviceY - gap ? string.Create(CultureInfo.InvariantCulture, $"no room: a device's dies are {widest * 1e3:0.0} mm wide, and two devices stand {2 * DeviceY * 1e3:0.0} mm apart")
            : low < -4.4e-3 ? "no room: the parts of a device run off the laminate" : null;
    }

    /// <summary>The module's artwork on its laminate, before any part stands on it.</summary>
    public static string Artwork(Inputs inp, IReadOnlyList<PartRect> parts, JsonObject type) => Clay(Ref(inp) == Shipped ? Own : Read(inp.PcbTechnology!), parts, type);

    /// <summary>The laminate as a placed cell names it: the PCB technology chosen, else circuitRF's own for modules.</summary>
    public static string Ref(Inputs inp) => inp.PcbTech.Length > 0 && inp.PcbTechnology is not null ? inp.PcbTech : Shipped;

    /// <summary>The width of a 50 Ω line on the laminate's top metal over the first ground under it, m.</summary>
    public static double LineWidth(Inputs inp) => Width(Ref(inp) == Shipped ? null : inp.PcbTechnology, 50);

    /// <summary>A microstrip's width for <paramref name="ohms"/> on a board, m, to 10 µm; a null board is <see cref="Shipped"/>.</summary>
    public static double Width(JsonObject? board, double ohms) { var (h, er) = Slab(board); return Width(h, er, ohms); }

    internal static double Width(double h, double er, double ohms)
    {
        double lo = 0.02, hi = 200;   // width over height
        for (int i = 0; i < 50; i++)
        {
            double u = Math.Sqrt(lo * hi);
            if (Microstrip(u, er).Z > ohms) lo = u; else hi = u;
        }
        return Math.Max(0.05e-3, Math.Round(lo * h * 1e5) / 1e5);
    }

    /// <summary>The impedance of a line <paramref name="width"/> wide on the PCB technology, Ω.</summary>
    public static double LineZ(Inputs inp, double width) { var (h, er) = Slab(inp.PcbTechnology); return Microstrip(width / h, er).Z; }

    /// <summary>The top metal's height over the first ground under it, and the dielectric between them.</summary>
    internal static (double H, double Er) Slab(JsonObject? board)
    {
        if (board is null) return (0.06e-3, 3.9);
        var stack = (board["stackup"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        int top = stack.FindIndex(l => (string?)l["kind"] == "conductor"), ground = stack.FindIndex(Math.Max(0, top + 1), l => (string?)l["kind"] == "conductor" && (bool?)l["isGround"] == true);
        var slabs = top < 0 || ground < 0 ? [] : stack.Take(ground).Skip(top).Where(l => (string?)l["kind"] == "dielectric" && (double)l["thickness"]! > 0).ToList();
        return slabs.Count > 0 ? (slabs.Sum(l => (double)l["thickness"]!), slabs.Sum(l => (double)l["er"]! * (double)l["thickness"]!) / slabs.Sum(l => (double)l["thickness"]!)) : (0.06e-3, 3.9);
    }

    /// <summary>Closed-form microstrip at a width over height of <paramref name="u"/>.</summary>
    internal static (double Z, double Eeff) Microstrip(double u, double er)
    {
        double e = (er + 1) / 2 + (er - 1) / 2 / Math.Sqrt(1 + 12 / u);
        return (u <= 1 ? 60 / Math.Sqrt(e) * Math.Log(8 / u + u / 4) : 120 * Math.PI / Math.Sqrt(e) / (u + 1.393 + 0.667 * Math.Log(u + 1.444)), e);
    }

    /// <param name="Bottom">Null where the underside is all ground: the pads would be one piece of metal with it.</param>
    /// <param name="Vias">Each level's round via, top to bottom, and <paramref name="Bars"/> its bar vias, where it has them.</param>
    internal sealed record Layers(int[]? Top, int[][] Inner, int[]? Bottom, int[]? Edge, int[][] Vias, int[][] Bars, long Pad, long Drill);

    /// <summary>The layers of <see cref="Shipped"/>.</summary>
    internal static readonly Layers Own = new([1, 0], [[2, 0], [3, 0]], [4, 0], [15, 0], [[9, 0], [10, 0], [11, 0]], [[12, 0], [13, 0], [14, 0]], 150000, 75000);

    internal static Layers Read(JsonObject t)
    {
        var keys = (t["layers"] as JsonArray ?? []).OfType<JsonObject>().GroupBy(l => (string?)l["name"] ?? "")
            .ToDictionary(g => g.Key, g => new[] { (int)g.First()["layer"]!, (int?)g.First()["datatype"] ?? 0 });
        int[]? Key(JsonNode? names) => (names as JsonArray ?? []).Select(n => (string?)n).Where(n => n is not null && keys.ContainsKey(n)).Select(n => keys[n!]).FirstOrDefault();
        var stack = (t["stackup"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        var metal = stack.Where(l => (string?)l["kind"] == "conductor").ToList();
        var last = metal.Count > 1 && (bool?)metal[^1]["isGround"] != true ? metal[^1] : null;
        int[][] Vias(bool bar) => [.. stack.Where(l => (string?)l["kind"] == "via" && ((string?)l["name"] ?? "").StartsWith("Bar", StringComparison.OrdinalIgnoreCase) == bar).Select(l => Key(l["layers"])).OfType<int[]>()];
        // another board's inner metals and buried vias are its designer's: one via level under the dies
        return new Layers(Key(metal.FirstOrDefault()?["layers"]), [], Key(last?["layers"]), Key(t["outline"]), [.. Vias(false).Take(1)], Vias(true), 250000, 150000);
    }

    private static string Clay(Layers on, IReadOnlyList<PartRect> parts, JsonObject type)
    {
        static long Nm(double m) => (long)Math.Round(m * 1e9);
        static JsonObject L(int[] k) => new() { ["Layer"] = k[0], ["Datatype"] = k[1] };
        // one device takes the main's side of the pinout, and the other's pads connect to nothing
        string[] names = parts.Any(p => p.Name.StartsWith("final", StringComparison.Ordinal)) ? [.. Pinout.Select(n => n.EndsWith("_P", StringComparison.Ordinal) ? "NC" : n.Replace("_M", "_F"))] : Pinout;
        var shapes = new JsonArray();
        void Rect(double x, double y, double w, double h, int[]? layer, string? net = null)
        {
            if (layer is null) return;
            shapes.Add(new JsonObject { ["$type"] = "Rect", ["X1"] = Nm(x - w / 2), ["Y1"] = Nm(y - h / 2), ["X2"] = Nm(x + w / 2), ["Y2"] = Nm(y + h / 2), ["Layer"] = L(layer) });
            if (net is not null)
                shapes.Add(new JsonObject { ["$type"] = "Label", ["X"] = Nm(x - w / 2), ["Y"] = Nm(y), ["Text"] = net, ["Height"] = 130000, ["Rotation"] = "R0", ["Style"] = "Regular", ["Font"] = "Sans", ["Layer"] = L(layer) });
        }
        var body = (JsonArray)type["inside"]!["outline"]!;
        Rect(0, 0, (double)body[0]!, (double)body[1]!, on.Edge);
        int i = 0;
        foreach (var e in (type["inside"]!["innerEnds"] as JsonArray ?? []).OfType<JsonObject>())
            Rect((double)e["x"]!, (double)e["y"]!, (double)e["width"]!, (double)e["height"]!, on.Bottom, i < names.Length ? names[i++] : null);
        void Via(double x, double y, int[] layer) => shapes.Add(new JsonObject
            { ["$type"] = "Via", ["X"] = Nm(x), ["Y"] = Nm(y), ["PadSize"] = on.Pad, ["DrillSize"] = on.Drill, ["Layer"] = L(layer) });
        // the ground pad, the ground plane over all of the module, and the metal between them under the dies
        var pad = (JsonArray)type["inside"]!["attach"]!;
        double pw = (double)pad[0]!, ph = (double)pad[1]!;
        Rect(0, 0, pw, ph, on.Bottom, "GND");
        for (int k = 0; k < on.Inner.Length; k++) Rect(0, 0, k == 0 ? (double)body[0]! - 0.2e-3 : pw, k == 0 ? (double)body[1]! - 0.2e-3 : ph, on.Inner[k]);
        // each ground pad to the plane
        if (on.Inner.Length > 0)
            foreach (var (e, n) in (type["inside"]!["innerEnds"] as JsonArray ?? []).OfType<JsonObject>().Zip(names))
                if (n == "GND") foreach (var v in on.Vias.Skip(1)) Via((double)e["x"]!, (double)e["y"]!, v);
        // the metal under each device's parts; under a die bar vias, stacked down to the ground pad, take its heat out
        foreach (var device in parts.GroupBy(p => p.Name[..p.Name.IndexOf(' ')]))
        {
            const double edge = 0.1e-3;
            double y0 = device.Min(p => p.Y - p.H / 2) - edge, y1 = device.Max(p => p.Y + p.H / 2) + edge, w = device.Max(p => p.W) + 2 * edge, x0 = device.First().X;
            var (cx, cy) = PackageRoles.Out(x0, (y0 + y1) / 2);
            Rect(cx, cy, y1 - y0, w, on.Top);
            if (on.Top is null) continue;
            foreach (var part in device)
            {
                var (px, py) = PackageRoles.Out(part.X, part.Y);
                bool bars = part.Name.EndsWith(" die", StringComparison.Ordinal) && on.Bars.Length > 0;
                double pitch = bars ? BarPitch : 2 * on.Pad * 1e-9;
                int nx = Math.Max(1, (int)(part.H / pitch)), ny = bars ? 1 : Math.Max(1, (int)(part.W / pitch));
                for (int a = 0; a < nx; a++)
                    for (int b = 0; b < ny; b++)
                    {
                        double x = px + (a - (nx - 1) / 2.0) * pitch, y = py + (b - (ny - 1) / 2.0) * pitch;
                        if (bars) foreach (var bar in on.Bars) Rect(x, y, BarWidth, part.W, bar);
                        else foreach (var v in on.Vias) Via(x, y, v);
                    }
            }
        }
        return new JsonObject { ["FormatVersion"] = 1, ["DbuPerMicron"] = 1000, ["DisplayUnit"] = "Mm", ["SnapDbu"] = 10000, ["AngleMode"] = "AnyAngle", ["Shapes"] = shapes, ["Instances"] = new JsonArray() }.ToJsonString();
    }
}
