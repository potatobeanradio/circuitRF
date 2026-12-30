using System.Text.Json.Nodes;
using CircuitRF.Core.Packages;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Footprints;
using CircuitRF.Diagnostics;

namespace CircuitRF.Design.Plugins;

/// <summary>
/// brief DOH-10b — the <c>package</c> host call: a package type's leads as the Package component models them
/// (<see cref="PackageTypes"/>, with the 3D factors of <see cref="PackageCorrections"/> where a solve exists, and saying where
/// a lead is the estimate alone), its neighbours' coupling, and its inside (<see cref="PackageInside"/>). Given parts as
/// rectangles it answers whether they fit and the room left (<see cref="PackageInside.Room"/>). Base SI throughout: metres,
/// square metres, henries, farads; the package frame has its origin at the body's centre.
/// </summary>
public static class PackageCall
{
    /// <summary>Answers <paramref name="call"/>: <c>name</c>, the package type (not <c>type</c>: every message's <c>type</c>
    /// is its envelope's), and optional <c>biasLeads</c> (<c>bent</c> or <c>straight</c>, for <c>lands</c>), <c>parts</c> and <c>clearance</c>. Throws
    /// <see cref="ArgumentException"/> with a sentence for anything it cannot read.</summary>
    public static JsonObject Answer(JsonObject call)
    {
        string name = call["name"] is JsonValue tv && tv.TryGetValue<string>(out var s) && s.Trim().Length > 0 ? s.Trim()
            : throw Refuse("plugin.package.name", "package names the package type, as name.");
        var type = PackageTypes.Find(name)
            ?? throw Refuse("plugin.package.unknown", "'{name}' is no package type; 'circuitrf reference packages' lists them.", ("name", name));
        var fix = PackageCorrections.Find(type.Name);
        var solved = fix is null ? [] : PackageBodies.Find(fix.Type)?.Leads.Select(l => l.Name).ToHashSet() ?? [];

        bool overmoulded = PackageBodies.Find(type.Name) is { Family: not PackageFamily.Ceramic };
        var reply = new JsonObject
        {
            ["name"] = type.Name,
            ["leads"] = new JsonArray([.. type.Leads.Select(l => (JsonNode)new JsonObject
            {
                ["name"] = l.Name, ["side"] = l.Side.ToString().ToLowerInvariant(), ["inductance"] = l.Inductance,
                ["capacitance"] = l.Capacitance, ["solved"] = solved.Contains(l.Name),
            })]),
            ["couplings"] = new JsonArray([.. type.Couplings.Select(c => (JsonNode)new JsonObject
            {
                ["a"] = type.Leads[c.A].Name, ["b"] = type.Leads[c.B].Name, ["mutual"] = c.Mutual, ["capacitance"] = c.Capacitance,
                ["solved"] = solved.Contains(type.Leads[c.A].Name) && solved.Contains(type.Leads[c.B].Name),
            })]),
            ["pad"] = type.PadName,
            ["basis"] = PackageCorrections.Describe(type.Name),
            // the compound its wires are buried in, where they are: a generic one
            ["mouldK"] = overmoulded ? 0.9 : 0.0, ["mouldEr"] = overmoulded ? 3.9 : 1.0,
        };
        if (fix is not null) reply["maxFreq"] = fix.MaxGHz * 1e9;
        if (PackageBodies.Find(type.Name) is { } stands) reply["bodyTop"] = (double)(stands.SeatMm + stands.HeightMm) * 1e-3;   // over the board's copper

        if (PackageInside.Of(type.Name) is not { } inside)
        {
            if (call["parts"] is JsonArray) throw Refuse("plugin.package.no-inside", "{type} has no inside to place parts in.", ("type", type.Name));
            return reply;
        }
        reply["inside"] = new JsonObject
        {
            ["outline"] = Pair(inside.Outline), ["attach"] = Pair(inside.Attach), ["attachArea"] = inside.AttachMm2 * 1e-6,
            ["attachShape"] = new JsonArray([.. inside.Shape.Select(q => (JsonNode)Pair(q))]),
            ["innerEnds"] = new JsonArray([.. inside.InnerEnds.Select(r => (JsonNode)Rect(r))]),
            ["leadTop"] = LeadTopMm(inside.Body) * 1e-3,
        };
        if (inside.Body.Cutout)
        {
            // each lead's land: its width, and where its outer edge is, which a board line starts from
            var body = inside.Body.WithBiasLeads(PackageBiasLeads.IsStraight(call["biasLeads"]?.ToString()));
            const double dbu = 1e-6 / LayoutUnits.DefaultDbuPerMicron;
            // what is soldered to the heat sink, in the metals the 3D view draws it with
            bool ceramic = inside.Body.Family == PackageFamily.Ceramic;
            reply["flange"] = new JsonObject
            {
                ["width"] = (double)inside.Body.SlugXMm * 1e-3, ["height"] = (double)inside.Body.SlugYMm * 1e-3, ["thickness"] = (double)inside.Body.SlugTMm * 1e-3,
                ["conductivity"] = ceramic ? 190.0 : 393.0, ["material"] = ceramic ? "copper-tungsten" : "copper",
            };
            var (openX, openY) = CutoutLandPattern.OpeningHalfMm(body);
            reply["lands"] = new JsonArray([.. body.Leads.Zip(CutoutLandPattern.For(body, DensityLevel.Nominal, LayoutUnits.DefaultDbuPerMicron).Lands, (l, land) =>
            {
                double c = (double)l.CentreMm * 1e-3;
                var (x, y) = l.End switch { SmtSide.Right => (land.X2 * dbu, c), SmtSide.Left => (land.X1 * dbu, c), SmtSide.Bottom => (c, land.Y1 * dbu), _ => (c, land.Y2 * dbu) };
                return (JsonNode)new JsonObject { ["name"] = l.Name, ["width"] = CutoutLandPattern.LandWidthDbu(l, DensityLevel.Nominal) * dbu, ["x"] = x, ["y"] = y,
                    ["toCutout"] = (l.End is SmtSide.Left or SmtSide.Right ? Math.Abs(x) - (double)openX * 1e-3 : Math.Abs(y) - (double)openY * 1e-3) };
            })]);
        }
        else if (SmtPackageTable.Find(type.Name) is { } smt)
        {
            // a package soldered on lands of its own: where each land's outer edge is, which a board line starts from
            const double dbu = 1e-6 / LayoutUnits.DefaultDbuPerMicron;
            reply["padLands"] = new JsonArray([.. PackageLandPattern.For(smt, DensityLevel.Nominal, LayoutUnits.DefaultDbuPerMicron).Lands.Select(l =>
            {
                double cx = (l.X1 + l.X2) / 2.0 * dbu, cy = (l.Y1 + l.Y2) / 2.0 * dbu;
                var (x, y) = l.Side switch { SmtSide.Right => (l.X2 * dbu, cy), SmtSide.Left => (l.X1 * dbu, cy), SmtSide.Bottom => (cx, l.Y1 * dbu), _ => (cx, l.Y2 * dbu) };
                return (JsonNode)new JsonObject { ["name"] = l.Pin, ["x"] = x, ["y"] = y };
            })]);
        }
        if (call["parts"] is JsonArray parts)
        {
            var rects = parts.Select((p, i) => Part(p, i)).ToList();
            double clearance = Num(call, "clearance") is { } c ? c * 1e3 : PackageInside.DefaultClearanceMm;
            var room = inside.Room(rects, clearance);
            reply["room"] = new JsonObject
            {
                ["fits"] = room.Fits, ["attachArea"] = room.AttachMm2 * 1e-6, ["used"] = room.UsedMm2 * 1e-6, ["free"] = room.FreeMm2 * 1e-6,
                ["misfits"] = new JsonArray([.. room.Misfits.Select(m => (JsonNode)new JsonObject { ["part"] = m.Part, ["why"] = m.Why })]),
            };
        }
        else if (call["parts"] is not null) throw Refuse("plugin.package.parts", "package's parts is a list of objects with name, x, y, width and height in metres.");
        return reply;
    }

    /// <summary>The top of a lead's inner end above the surface a die stands on: a ceramic lead on its frame; a molded
    /// lead at its height over the package's underside, less the flange or the pad: level with the pad where there are no leads.</summary>
    private static double LeadTopMm(PackageBody b) => (double)(b.Family == PackageFamily.Ceramic
        ? PackageBody.FrameHeightMm + b.LeadTMm
        : b.LeadZMm + b.LeadTMm - b.PadTopMm);

    private static JsonArray Pair((double X, double Y) mm) => new(mm.X * 1e-3, mm.Y * 1e-3);

    private static JsonObject Rect(InsideRect r) => new()
    {
        ["name"] = r.Name, ["x"] = r.XMm * 1e-3, ["y"] = r.YMm * 1e-3, ["width"] = r.WidthMm * 1e-3, ["height"] = r.HeightMm * 1e-3,
    };

    private static InsideRect Part(JsonNode? n, int i)
    {
        if (n is not JsonObject o) throw Refuse("plugin.package.not-object", "parts[{i}] is not an object.", ("i", i));
        string name = o["name"] is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s : $"part {i + 1}";
        double Req(string key) => Num(o, key) ?? throw Refuse("plugin.package.key", "{name}: {key} is required, in metres.", ("name", name), ("key", key));
        double w = Req("width"), h = Req("height");
        if (!(w > 0 && h > 0)) throw Refuse("plugin.package.size", "{name}: width and height are positive.", ("name", name));
        return new InsideRect(name, Req("x") * 1e3, Req("y") * 1e3, w * 1e3, h * 1e3);
    }

    private static ArgumentException Refuse(string id, string template, params (string Name, object? Value)[] args)
        => new(Diagnostic.Create(id, DiagnosticSeverity.Error, template, args).Render());

    private static double? Num(JsonObject o, string key)
        => PluginValueFormat.TryNumber(o[key], out double d) && double.IsFinite(d) ? d : null;
}
