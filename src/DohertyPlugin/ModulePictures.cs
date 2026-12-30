// What a module's report draws that its layout does not have a sheet for: the pins from above with their numbers and names, and one die from the side with its
// wires, the bonding tool at each foot and the room it has. Each is a small layout of its own, so it is drawn by the renderer every other figure is drawn by.
using System.Globalization;
using System.Text.Json.Nodes;
using CircuitRF.Doherty;

namespace CircuitRF.Doherty.Plugin;

internal static class ModulePictures
{
    private const double Tip = 0.15, Half = 15 * Math.PI / 180;      // the bonding tool: how wide its tip is, mm, and how far each side opens
    private static long Nm(double mm) => (long)Math.Round(mm * 1e6);
    private static JsonObject Layer(int[] k) => new() { ["Layer"] = k[0], ["Datatype"] = k[1] };
    private static string F(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);

    private sealed class Drawing
    {
        public readonly JsonArray Shapes = [], Rulers = [];
        public void Rect(int[] on, double x0, double y0, double x1, double y1) => Shapes.Add(new JsonObject { ["$type"] = "Rect", ["X1"] = Nm(x0), ["Y1"] = Nm(y0), ["X2"] = Nm(x1), ["Y2"] = Nm(y1), ["Layer"] = Layer(on) });
        public void Poly(int[] on, params (double X, double Y)[] p) => Shapes.Add(new JsonObject { ["$type"] = "Poly", ["Xy"] = new JsonArray([.. p.SelectMany(q => new[] { (JsonNode)Nm(q.X), Nm(q.Y) })]), ["Layer"] = Layer(on) });
        public void Wire(int[] on, double wide, IEnumerable<(double X, double Y)> p) => Shapes.Add(new JsonObject { ["$type"] = "Path", ["Xy"] = new JsonArray([.. p.SelectMany(q => new[] { (JsonNode)Nm(q.X), Nm(q.Y) })]), ["Width"] = Nm(wide), ["Layer"] = Layer(on) });
        public void Text(int[] on, double x, double y, string text, double high) => Shapes.Add(new JsonObject { ["$type"] = "Label", ["X"] = Nm(x), ["Y"] = Nm(y), ["Text"] = text, ["Height"] = Nm(high), ["Rotation"] = "R0", ["Style"] = "Regular", ["Font"] = "Sans", ["Layer"] = Layer(on) });
        public void Size(double x0, double y0, double x1, double y1, string? caption, double textX, double textY)
        {
            var r = new JsonObject { ["X1"] = Nm(x0), ["Y1"] = Nm(y0), ["X2"] = Nm(x1), ["Y2"] = Nm(y1), ["SizeMode"] = "Fixed", ["TextSizePt"] = 12, ["TextX"] = Nm(textX), ["TextY"] = Nm(textY) };
            if (caption is not null) r["Caption"] = caption;
            Rulers.Add(r);
        }
        public string Json(string unit) => new JsonObject { ["FormatVersion"] = 1, ["DbuPerMicron"] = 1000, ["DisplayUnit"] = unit, ["SnapDbu"] = 1000, ["AngleMode"] = "AnyAngle", ["Shapes"] = Shapes, ["Rulers"] = Rulers, ["Instances"] = new JsonArray() }.ToJsonString();
    }

    /// <summary>The window every layer's picture is drawn in: the module and a margin, whatever the layer holds.</summary>
    public static string Frame => FormattableString.Invariant($"{-DohertyModule.Width * 500 - 0.3}mm,{-DohertyModule.Height * 500 - 0.3}mm,{DohertyModule.Width * 500 + 0.3}mm,{DohertyModule.Height * 500 + 0.3}mm");

    /// <summary>The pins as a board's designer needs them: from above, each with its number and name.</summary>
    public static string Pins(ModuleSpec s)
    {
        var d = new Drawing();
        int[] pads = s.Board.Metals[^1].Layer, edge = s.Board.Edge ?? [15, 0];
        double w = DohertyModule.Width * 500, h = DohertyModule.Height * 500, z = DohertyModule.PinSize / 2;
        d.Rect(edge, -w, -h, w, h);
        d.Rect(pads, -DohertyModule.PadX, -DohertyModule.PadY, DohertyModule.PadX, DohertyModule.PadY);
        d.Text(edge, -1.1, 0, "GND (heat, 8 × 4 mm)", 0.28);
        foreach (var (n, name, x, y) in s.Pins)
        {
            d.Rect(pads, x - z, y - z, x + z, y + z);
            bool left = x < -4, right = x > 4;
            string text = $"{n} {name}";
            double wide = 0.1 * text.Length;
            d.Text(edge, left ? -w - 0.1 - wide : right ? w + 0.1 : x - wide / 2, left || right ? y : y > 0 ? h + 0.2 : -h - 0.2, text, 0.17);
        }
        return d.Json("Mm");
    }

    /// <summary>The supply and gate routes on their own metal over the pins, from above: the planes round them left out.</summary>
    public static string Routes(ModuleSpec s)
    {
        var d = new Drawing();
        int[] pads = s.Board.Metals[^1].Layer, edge = s.Board.Edge ?? [15, 0], top = s.Board.Metals[0].Layer, via = s.Board.Levels[0];
        double w = DohertyModule.Width * 500, h = DohertyModule.Height * 500, z = DohertyModule.PinSize / 2;
        d.Rect(edge, -w, -h, w, h);
        d.Rect(pads, -DohertyModule.PadX, -DohertyModule.PadY, DohertyModule.PadX, DohertyModule.PadY);
        foreach (var q in s.Pins) d.Rect(pads, q.X - z, q.Y - z, q.X + z, q.Y + z);
        foreach (var r in DohertyModule.Ways(s))
        {
            d.Wire(top, r.Wide, r.By);
            foreach (var (x, y) in new[] { r.By[0], r.By[^1] }) d.Rect(via, x - 0.09, y - 0.09, x + 0.09, y + 0.09);
            var (px, py) = r.By[^1];
            bool left = px < -4;
            string text = $"{r.Pin} {F(r.Wide)}";
            d.Text(edge, left ? -w - 0.1 - 0.1 * text.Length : px - 0.05 * text.Length, left ? py : -h - 0.2, text, 0.17);
        }
        return d.Json("Mm");
    }

    /// <summary>One die from the side: its loops, the tool standing at each foot, and the least distances.</summary>
    public static string Side(ModuleSpec s, int die)
    {
        var d = new Drawing();
        int[] metal = s.Board.Metals[0].Layer, body = s.Board.Metals[2].Layer, tool = s.Board.Metals[^1].Layer, wire = s.Board.Levels[0], other = s.Board.Edge ?? [15, 0];
        double half = s.DieDepth * 500, top = s.DieTop * 1e3, land = half + DohertyModule.Outside - DohertyModule.FootIn, foot = half + DohertyModule.Outside, near = half + DohertyModule.GateFoot(s, die), chip = near + 0.4, tall = top + Math.Max(s["Hg"], s["Hd"]) * 1e3 + 0.35;
        const double under = 0.1;
        // the laminate's surface, the die on it, the lands and a chip beside the gate's
        d.Rect(body, -chip - 0.75, -under - 0.025, foot + 0.75, -0.025);
        d.Rect(metal, -half - 0.08, -0.025, half + 0.08, 0);
        d.Rect(metal, -chip - 0.7, -0.025, -near + DohertyModule.FootIn, 0); d.Rect(metal, land, -0.025, foot + 0.7, 0);
        d.Rect(other, -half, 0, half, top);
        d.Rect(other, -chip - 0.6, 0, -chip, 0.3);
        d.Text(other, -0.06, top * 0.4, "die", 0.05); d.Text(other, -chip - 0.42, 0.15, "0201 chip", 0.07);
        if (DohertyModule.Trap(s, die) is not null)
        {
            // the second harmonic's capacitor on the die's own ground, its wire landing in its middle
            double mid = half + DohertyModule.TrapMiddle, deep = DohertyModule.TrapDepth / 2;
            d.Rect(metal, -mid - deep - 0.08, -0.025, -half, 0);
            d.Rect(other, -mid - deep, 0, -mid + deep, top);
            d.Text(other, -mid - 0.05, top * 0.4, "C 2f0", 0.05);
            d.Wire(wire, s.WireDiameter * 1e3, BondLoop.Tall((half * 1e-3 - DohertyModule.Inside * 1e-3, 0, s.DieTop), (mid * 1e-3, 0, s.DieTop), DohertyModule.Inside * 1e-3, s.DieTop + s["Hg"]).Select(q => (-q.X * 1e3, q.Z * 1e3)));
        }
        foreach (var (side, loop, foot_) in new[] { (-1, s["Hg"], near), (1, s["Hd"], foot) })
        {
            var p = BondLoop.Tall((half * 1e-3 - DohertyModule.Inside * 1e-3, 0, s.DieTop), (foot_ * 1e-3, 0, 0), DohertyModule.Inside * 1e-3, s.DieTop + loop);
            d.Wire(wire, s.WireDiameter * 1e3, p.Select(q => (side * q.X * 1e3, q.Z * 1e3)));
            double open = Tip / 2 + (tall - 0.02) * Math.Tan(Half);
            d.Poly(tool, (side * foot_ - Tip / 2, 0.02), (side * foot_ + Tip / 2, 0.02), (side * foot_ + open, tall), (side * foot_ - open, tall));
        }
        double high = s.DieTop * 1e3 + s["Hd"] * 1e3;
        d.Size(half - DohertyModule.Inside - 0.12, top, half - DohertyModule.Inside - 0.12, high, s.Low ? "loop over the die, ALAP" : "loop over the die", -0.12, high + 0.08);
        d.Size(half, -under - 0.12, foot, -under - 0.12, "foot from the die", half + 0.05, -under - 0.3);
        // the tool's nearest point to a corner: along the cone's normal
        void Room(double corner, double z, int side, string to, double tx, double ty)
        {
            double at = (side < 0 ? near : foot) * side, off = Math.Abs(at - corner), gap = (off - Tip / 2) * Math.Cos(Half) - (z - 0.02) * Math.Sin(Half), way = Math.Sign(at - corner);
            d.Size(corner, z, corner + way * gap * Math.Cos(Half), z - gap * Math.Sin(Half), to, tx, ty);
        }
        Room(half, top, 1, "tool to die", half + 0.02, tall + 0.1);
        Room(-chip, 0.3, -1, "tool to chip", -chip - 0.35, tall + 0.1);
        return d.Json("Um");
    }
}
