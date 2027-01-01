using System.Text.Json.Nodes;

namespace CircuitRF.PaDesign.Plugin;

/// <summary>
/// The vias from a leadless package's exposed pad to the board's ground: a field over all of it, its outer columns at the pad's edges, where the return
/// current of the leads' lines comes up. One via in the middle, which is what a grounded pin gets, is 0.1 to 0.2 nH under every source of the package.
/// </summary>
internal static class PadVias
{
    /// <summary>The pitch the field is drawn near, m, a via where the technology names none, and the copper on a hole's wall.</summary>
    internal const double Pitch = 1e-3, Pad = 0.6e-3, Drill = 0.3e-3, Wall = 25e-6;

    /// <summary>The field's via centres, m from the package's middle: even counts both ways, so the pin's own via stands free between the middle four.</summary>
    internal static List<(double X, double Y)> At(IReadOnlyList<(double X, double Y)> ring, double pad)
    {
        double top = ring.Max(q => Math.Abs(q.Y)), side = ring.Where(q => Math.Abs(q.Y) > top - 1e-6).Max(q => Math.Abs(q.X)), wide = ring.Max(q => Math.Abs(q.X));
        double Step(double half) => (half - pad / 2) / (Math.Max(1, Math.Round((half - pad / 2) / Pitch + 0.5)) - 0.5);
        double px = Step(side), py = Step(top), r = pad / 2 - 1e-6;
        var at = new List<(double, double)>();
        for (double x = px / 2; x < wide; x += px)
            for (double y = py / 2; y < top; y += py)
                foreach (var (sx, sy) in new[] { (1, 1), (1, -1), (-1, 1), (-1, -1) })
                    if (On(x * sx - r, y * sy - r) && On(x * sx + r, y * sy - r) && On(x * sx - r, y * sy + r) && On(x * sx + r, y * sy + r)) at.Add((x * sx, y * sy));
        return at;

        bool On(double x, double y)
        {
            bool hit = false;
            for (int i = 0, j = ring.Count - 1; i < ring.Count; j = i++)
                if (ring[i].Y > y != ring[j].Y > y && x < ring[i].X + (y - ring[i].Y) * (ring[j].X - ring[i].X) / (ring[j].Y - ring[i].Y)) hit = !hit;
            return hit;
        }
    }

    /// <summary>The field as the artwork the product's parts are laid out on, the package's middle at <paramref name="x0"/> of it; null for a package with no
    /// exposed pad on the board, or a technology with no via.</summary>
    /// <param name="inside">The package's inside in the plan's frame.</param>
    internal static string? Artwork(JsonObject? technology, JsonObject? inside, double x0)
    {
        var ring = (inside?["attachShape"] as JsonArray ?? []).OfType<JsonArray>().Select(q => PackageRoles.Out((double)q[0]!, (double)q[1]!)).ToList();
        return Artwork(technology, ring, x0, false);
    }

    /// <summary>Copper and vias of the board's own, drawn as they are given.</summary>
    internal static string? Artwork(JsonObject technology, IEnumerable<Rect> copper, IEnumerable<(double X, double Y)> vias, double pad, double drill)
    {
        var board = Laminate.Read(technology);
        if (board.Top is not { } top || board.Vias.FirstOrDefault() is not { } hole) return null;
        static long Nm(double m) => (long)Math.Round(m * 1e9);
        static JsonObject On(int[] k) => new() { ["Layer"] = k[0], ["Datatype"] = k[1] };
        return new JsonObject
        {
            ["FormatVersion"] = 1, ["DbuPerMicron"] = 1000, ["DisplayUnit"] = "Mm", ["SnapDbu"] = 10000, ["AngleMode"] = "AnyAngle", ["Instances"] = new JsonArray(),
            ["Shapes"] = new JsonArray([.. copper.Select(r => (JsonNode)new JsonObject { ["$type"] = "Rect", ["X1"] = Nm(r.X1), ["Y1"] = Nm(r.Y1), ["X2"] = Nm(r.X2), ["Y2"] = Nm(r.Y2), ["Layer"] = On(top) }),
                .. vias.Select(v => (JsonNode)new JsonObject { ["$type"] = "Via", ["X"] = Nm(v.X), ["Y"] = Nm(v.Y), ["PadSize"] = Nm(pad), ["DrillSize"] = Nm(drill), ["Layer"] = On(hole) })]),
        }.ToJsonString();
    }

    /// <summary>The same under an outline of the board's own, which with <paramref name="copper"/> is drawn in its top metal too, for a die that stands on the board.</summary>
    internal static string? Artwork(JsonObject? technology, IReadOnlyList<(double X, double Y)> ring, double x0, bool copper)
    {
        if (technology is null || ring.Count < 3) return null;
        var board = Laminate.Read(technology);
        if (board.Top is null || board.Vias.FirstOrDefault() is not { } layer) return null;
        JsonNode[] under = !copper ? [] : [new JsonObject { ["$type"] = "Rect", ["X1"] = Nm(x0 + ring.Min(q => q.X)), ["Y1"] = Nm(ring.Min(q => q.Y)), ["X2"] = Nm(x0 + ring.Max(q => q.X)), ["Y2"] = Nm(ring.Max(q => q.Y)),
            ["Layer"] = new JsonObject { ["Layer"] = board.Top[0], ["Datatype"] = board.Top[1] } }];
        static long Nm(double m) => (long)Math.Round(m * 1e8) * 10;
        return new JsonObject
        {
            ["FormatVersion"] = 1, ["DbuPerMicron"] = 1000, ["DisplayUnit"] = "Mm", ["SnapDbu"] = 10000, ["AngleMode"] = "AnyAngle", ["Instances"] = new JsonArray(),
            ["Shapes"] = new JsonArray([.. under, .. At(ring, Pad).Select(v => (JsonNode)new JsonObject
            {
                ["$type"] = "Via", ["X"] = Nm(x0 + v.X), ["Y"] = Nm(v.Y), ["PadSize"] = Nm(Pad), ["DrillSize"] = Nm(Drill), ["Layer"] = new JsonObject { ["Layer"] = layer[0], ["Datatype"] = layer[1] },
            })]),
        }.ToJsonString();
    }
}
