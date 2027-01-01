// The technology the packaged parts are drawn in: the user's own (.ctech), or a plain die written here when they have none: a
// substrate of the Die Thickness, one bond pad metal under a passivation with an opening, and back metal.
using System.Globalization;
using System.Text.Json.Nodes;

namespace CircuitRF.PaDesign.Plugin;

internal static class DieTechnology
{
    /// <summary>The technology's name as a placed cell gives it, the layers the dies are drawn on and how high the pads stand. A plain die is
    /// written into <paramref name="staging"/> when it is given.</summary>
    public static (string Ref, DieLayers Layers, double Top, string Said) Of(Inputs inp, string? staging)
    {
        if (inp.DieTechnology is { } own && inp.DieTech.Length > 0) return Read(inp.DieTech, own);
        var (name, er, tan, material) = inp.ProcessName is "48 V GaN" or "28 V GaN" || inp.Density >= 2.5
            ? ("SiC", 9.7, 0.0002, "Silicon carbide (4H, semi-insulating)") : ("silicon", 11.9, 0.0, "High-resistivity silicon");
        string um = (inp.DieThick * 1e6).ToString("0.###", CultureInfo.InvariantCulture), file = $"plain-die-{name}-{um}um.ctech";
        if (staging is not null) File.WriteAllText(Path.Combine(staging, file), Plain($"Plain die, {name} {um} um", name, er, tan, material, inp.DieThick));
        return (file, new DieLayers([1, 0], [9, 0], [20, 0], [30, 0]), inp.DieThick, $"{um} µm {name} dies (Process ▸ Die Thickness)");
    }

    /// <summary>How high a die's pads, and a capacitor's, stand over what the die is attached to, m: a plain die's body and the metal on both sides of it, as it is drawn.</summary>
    public static double Pads(Inputs inp) => inp.DieTechnology is not null && inp.DieTech.Length > 0 ? Of(inp, null).Top : inp.DieThick + 2 * PlainMetal;
    private const double PlainMetal = 3e-6;

    /// <summary>The heat conductivity of the die's body near 100 °C, W/(m·K), told by its permittivity: silicon carbide, silicon or gallium arsenide (usual figures).</summary>
    public static double Conducts(Inputs inp) => Er(inp) switch { < 10.8 => 270, < 12.4 => 100, _ => 35 };

    /// <summary>The permittivity of what the pads stand on.</summary>
    public static double Er(Inputs inp)
    {
        if (inp.DieTechnology is not { } own || inp.DieTech.Length == 0) return inp.ProcessName is "48 V GaN" or "28 V GaN" || inp.Density >= 2.5 ? 9.7 : 11.9;
        // the thickest layer is the die's body
        return (own["stackup"] as JsonArray ?? []).OfType<JsonObject>().Where(l => (string?)l["kind"] == "dielectric").MaxBy(l => (double?)l["thickness"] ?? 0) is { } body ? (double?)body["er"] ?? 9.7 : 9.7;
    }

    // The bond pad is the metal under the passivation the technology opens, else its top metal.
    private static (string, DieLayers, double, string) Read(string text, JsonObject t)
    {
        var keys = (t["layers"] as JsonArray ?? []).OfType<JsonObject>().GroupBy(l => (string?)l["name"] ?? "")
            .ToDictionary(g => g.Key, g => new[] { (int)g.First()["layer"]!, (int?)g.First()["datatype"] ?? 0 });
        int[]? Key(string? name) => name is not null && keys.TryGetValue(name, out var k) ? k : null;
        var stack = (t["stackup"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        string Kind(JsonObject l) => (string?)l["kind"] ?? "";
        int[]? Drawn(JsonObject l) => (l["layers"] as JsonArray ?? []).Select(n => Key((string?)n)).FirstOrDefault(k => k is not null);
        int open = stack.FindLastIndex(l => (string?)l["openWith"] is not null);
        int pad = stack.FindIndex(Math.Max(open, 0), l => Kind(l) == "conductor" && (bool?)l["isGround"] != true && Drawn(l) is not null);
        if (pad < 0) throw new ArgumentException($"{text} has no metal to draw a bond pad on.");
        int back = stack.FindLastIndex(l => Kind(l) == "conductor" && (bool?)l["isGround"] == true);
        double top = stack.Skip(pad).Take((back > pad ? back + 1 : stack.Count) - pad).Where(l => Kind(l) is "conductor" or "dielectric").Sum(l => (double?)l["thickness"] ?? 0);
        string? edge = (t["outline"] as JsonArray)?.Select(n => (string?)n).FirstOrDefault(n => Key(n) is not null);
        return (text, new DieLayers(Drawn(stack[pad])!, back > pad ? Drawn(stack[back]) : null, Key(edge), open >= 0 ? Key((string?)stack[open]["openWith"]) : null),
                top, $"dies in {(string?)t["id"] ?? text}");
    }

    private static string Plain(string title, string substrate, double er, double tan, string material, double thick)
    {
        static JsonObject K(int layer) => new() { ["Layer"] = layer, ["Datatype"] = 0 };
        static JsonObject Drawn(int layer, string name, int r, int g, int b, int z) => new()
        {
            ["Key"] = K(layer), ["Name"] = name, ["Color"] = new JsonObject { ["r"] = r, ["g"] = g, ["b"] = b, ["a"] = 255 },
            ["FillOpacity"] = 0.35, ["ZOrder"] = z, ["Purpose"] = "drawing",
        };
        static JsonObject Metal(string name, int layer, bool ground) => new()
        {
            ["Kind"] = "Conductor", ["Name"] = name, ["ThicknessDbu"] = (long)Math.Round(PlainMetal * 1e9), ["Epsr"] = 1, ["TanD"] = 0, ["Mur"] = 1, ["SigmaSm"] = 4.1e7,
            ["DrawingLayers"] = new JsonArray(K(layer)), ["IsGroundReference"] = ground, ["Material"] = "Gold",
        };
        static JsonObject Slab(string name, long nm, double er, double tan) => new()
        {
            ["Kind"] = "Dielectric", ["Name"] = name, ["ThicknessDbu"] = nm, ["Epsr"] = er, ["TanD"] = tan, ["Mur"] = 1, ["SigmaSm"] = 0,
            ["DrawingLayers"] = new JsonArray(), ["IsGroundReference"] = false,
        };
        var edge = Drawn(20, "Die Edge", 255, 213, 0, 1);
        edge["Interchange"] = new JsonObject { ["GerberFileFunction"] = "Profile,NP" };
        var nitride = Slab("Passivation", 1000, 7, 0.001);
        nitride["OpenWithLayer"] = "Pad Opening";
        nitride["Conformal"] = true;
        var body = Slab(substrate, (long)Math.Round(thick * 1e9), er, tan);
        body["Material"] = material;
        return new JsonObject
        {
            ["FormatVersion"] = 1, ["Name"] = title, ["DefaultDisplayUnit"] = "Um", ["DefaultSnapDbu"] = 1000, ["DefaultFlattenTolDbu"] = 10,
            ["DefaultLabelHeightDbu"] = 20000, ["DefaultViaPadDbu"] = 80000, ["DefaultViaDrillDbu"] = 60000,
            ["Layers"] = new JsonArray(Drawn(1, "Bond Pad", 224, 176, 64, 8), Drawn(30, "Pad Opening", 80, 160, 220, 10),
                Drawn(9, "Backside Metal", 180, 150, 60, 0), edge),
            ["Stackup"] = new JsonObject
            {
                ["Top"] = "Open", ["Bottom"] = "Ground",
                ["Layers"] = new JsonArray(nitride, Metal("Bond Pad", 1, false), body, Metal("Backside Metal", 9, true)),
            },
            ["DrcRules"] = new JsonArray(), ["MaterialLibraries"] = new JsonArray("generic-materials.cmat"),
        }.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
    }
}
