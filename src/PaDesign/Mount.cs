using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CircuitRF.PaDesign;

/// <summary>Where a wire from the die lands: a lead's inner end in a package, a line's end on a board. Centre and size, m, from the die's middle; <c>Out</c> is where the
/// board's line starts.</summary>
public sealed record MountLead(string Name, string Side, double X, double Y, double W, double H, (double X, double Y) Out);

/// <summary>A leadless package a die is tested in, or a board it stands on (<see cref="Type"/> empty).</summary>
public sealed record MountBody
{
    public string Type { get; init; } = "";
    public IReadOnlyList<MountLead> Leads { get; init; } = [];
    /// <summary>The pad pin, and the pad's outline where the die goes.</summary>
    public string Pad { get; init; } = "";
    public double PadW { get; init; }
    public double PadH { get; init; }
    public double LeadTop { get; init; }
    public double MouldK { get; init; }
    public double MouldEr { get; init; } = 1;
    public bool OnBoard => Type.Length == 0;
    /// <summary>On a board face down, on a bump under each pad.</summary>
    public bool FaceDown { get; init; }
}

/// <summary>A bump a die stands on face down: circuitRF's own type of that name, m, and what it lets through, K/W.</summary>
public sealed record MountBump(string Name, double Diameter, double Height, double Land, double Kelvin)
{
    private static MountBump Of(string name, double d, double h, double land, params (double L, double K)[] of) => new(name, d, h, land, of.Sum(q => q.L / q.K) / (Math.PI * d * d / 4));
    public static readonly IReadOnlyList<MountBump> All =
        [Of("Cu pillar 75", 75e-6, 60e-6, 90e-6, (40e-6, 390), (20e-6, 57)), Of("Solder bump 100", 100e-6, 70e-6, 100e-6, (70e-6, 57)), Of("Gold stud 75", 75e-6, 40e-6, 100e-6, (40e-6, 310))];
}

/// <summary>One side's match on the board: a 50 Ω line from the mount, then an open stub. Zero where there is none.</summary>
public readonly record struct MountMatch(double Line, double Stub);

/// <summary>A die mounted for test.</summary>
public sealed record MountSpec
{
    public required DieSpec Die { get; init; }
    public required DieFloor Floor { get; init; }
    public required MountBody Body { get; init; }
    public double WireDiameter { get; init; } = 25.4e-6;
    /// <summary>How high a wire rises over its higher foot, m.</summary>
    public double Loop { get; init; } = 0.1e-3;
    /// <summary>The die's pads over what it is attached to, m.</summary>
    public double DieTop { get; init; }
    /// <summary>The thickness of the board's top copper, m.</summary>
    public double BoardT { get; init; } = 35e-6;
    /// <summary>The board: its dielectric, its copper layer, its via layer, and the ground vias under the die or the package's pad.</summary>
    public double BoardH { get; init; }
    public double BoardEr { get; init; }
    public double Line50 { get; init; }
    public string? Artwork { get; init; }
    /// <summary>A die face down: its bumps, the board's least gap and width of copper, and the layers the die's own pads are drawn on.</summary>
    public MountBump Bump { get; init; } = MountBump.All[0];
    public double CopperGap { get; init; } = 0.15e-3;
    public double CopperLeast { get; init; } = 0.15e-3;
    public FloorLayers? PadLayers { get; init; }
    public MountMatch Input { get; init; }
    public MountMatch Output { get; init; }
    /// <summary>The die drawn with nothing in it, for the field solve: its layers.</summary>
    public required DieLayers Layers { get; init; }
    public double Stop { get; init; }
    /// <summary>The field solve: the file as the circuit names it, and its ports in order.</summary>
    public (string File, IReadOnlyList<string> Ports)? Solved { get; init; }
}

/// <summary>
/// A die mounted to be tested (R-mm-9): in a leadless package on a board, or wired straight to the board. The die is the placed one; its wires, the package and the
/// start of each board line are one cell with a 3D view, drawn a second time around a blank die for the field solve. The evaluation board holds the match and what the
/// supplies need off the die.
/// </summary>
public static partial class PaMount
{
    /// <summary>A bond's pitch on a pad, and how far a foot stands in from a lead's end, m.</summary>
    public const double BondPitch = 75e-6;
    private const double Foot = 0.15e-3;
    /// <summary>The board's line on each lead, and the gap from a die's edge to the line it is wired to, m.</summary>
    public const double Gap = 0.3e-3;
    /// <summary>Room a die needs on its pad, each side, m.</summary>
    public const double Margin = 50e-6;
    /// <summary>What one 25 µm wire carries without growing hot, A (assumed); it goes with the diameter to the power 1.5.</summary>
    public const double WireAmps = 0.4;
    /// <summary>What one bump carries for years with its solder warm, A (assumed: 10 kA/cm² in a pillar of 75 µm).</summary>
    public const double BumpAmps = 0.4;

    private static string N(double v) => Placement.N(v);
    private static string Mm(double m) => (Math.Round(m * 1e5) / 100).ToString("0.###", CultureInfo.InvariantCulture) + " mm";
    private static long Nm(double m) => (long)Math.Round(m * 1e9);

    public static string Tail(MountBody b) => b.FaceDown ? "flip" : b.OnBoard ? "brd" : b.Type.StartsWith('D') ? "dfn" : "qfn";
    public static string Name(MountSpec s) => $"{PaDie.Name(s.Die.Place.Name)}_{Tail(s.Body)}";
    public static string EmName(MountSpec s) => Name(s) + "_em";

    /// <summary>One connection: a net's pads on one side of the die, and the lead they go to.</summary>
    public sealed record Join(string Net, MountLead Lead, IReadOnlyList<((double X, double Y) Pad, (double X, double Y) Foot)> Wires)
    {
        /// <summary>The longest wire from above, m.</summary>
        public double Span => Wires.Max(w => Math.Sqrt(Math.Pow(w.Foot.X - w.Pad.X, 2) + Math.Pow(w.Foot.Y - w.Pad.Y, 2)));
    }

    /// <summary>A net's pads of a die, from the die's middle, and the side of it they are at.</summary>
    private static List<(string Net, string Side, List<(double X, double Y, double Size)> Pads)> Groups(MountSpec s)
    {
        var (die, f) = (s.Die, s.Floor);
        double cx = (f.Die.X1 + f.Die.X2) / 2, cy = (f.Die.Y1 + f.Die.Y2) / 2;
        var list = new List<(string, string, List<(double, double, double)>)>();
        for (int k = 0; k < die.Pads.Count; k++)
        {
            var p = die.Pads[k];
            if (p.Net is DiePad.Ground or DiePad.Unused) continue;
            string name = PaDie.PadParts(die, k)[0].Name;
            var box = f.Pads.First(q => q.Name == name).Box;
            var at = ((box.X1 + box.X2) / 2 - cx, (box.Y1 + box.Y2) / 2 - cy, p.Size);
            string side = p.Side;
            // turned over about the line from its left to its right
            if (s.Body.FaceDown) (at.Item2, side) = (-at.Item2, side switch { "top" => "bottom", "bottom" => "top", _ => side });
            if (list.FirstOrDefault(g => g.Item1 == p.Net && g.Item2 == side) is { Item3: { } had }) had.Add(at); else list.Add((p.Net, side, [at]));
        }
        return list;
    }

    /// <summary>Which lead each net goes to: the shortest wires that do not cross, RF before the supplies. On a board the lines are laid to the pads.</summary>
    public static IReadOnlyList<Join> Joins(MountSpec s)
    {
        var groups = Groups(s);
        if (s.Body.FaceDown) return [.. groups.Zip(Landed(s, groups), (g, l) => new Join(g.Net, l, [.. g.Pads.Select(p => ((p.X, p.Y), (p.X, p.Y)))]))];
        var leads = s.Body.OnBoard ? Lands(s, groups) : s.Body.Leads;
        if (groups.Count > leads.Count) throw new ArgumentException($"{s.Body.Type} has {leads.Count} leads and the die needs {groups.Count}.");
        int[]? best = null;
        double least = double.PositiveInfinity;
        var mid = groups.Select(g => (X: g.Pads.Average(p => p.X), Y: g.Pads.Average(p => p.Y))).ToArray();
        int[] order = [.. Enumerable.Range(0, groups.Count).OrderBy(i => groups[i].Net is "RF" or "OUT" ? 0 : 1)], pick = new int[groups.Count];
        void Try(int k, double cost)
        {
            if (cost >= least) return;
            if (k == order.Length) { least = cost; best = [.. pick]; return; }
            int g = order[k];
            foreach (int l in s.Body.OnBoard ? (IEnumerable<int>)[g] : Enumerable.Range(0, leads.Count).Where(l => !order.Take(k).Any(o => pick[o] == l)).OrderBy(l => Far(mid[g], leads[l])))
            {
                if (order.Take(k).Any(o => Cross(mid[g], (leads[l].X, leads[l].Y), mid[o], (leads[pick[o]].X, leads[pick[o]].Y)))) continue;
                pick[g] = l;
                Try(k + 1, cost + (groups[g].Net is "RF" or "OUT" ? 3 : 1) * Far(mid[g], leads[l]));
            }
        }
        Try(0, 0);
        if (best is null) throw new ArgumentException($"The die's pads cannot be wired to {(s.Body.OnBoard ? "the board" : s.Body.Type)} without wires that cross: move a pad.");
        return [.. groups.Select((g, i) => new Join(g.Net, leads[best[i]], Wires(s, g.Side, g.Pads, leads[best[i]])))];

        static double Far((double X, double Y) a, MountLead b) => Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2));
        static bool Cross((double X, double Y) a, (double X, double Y) b, (double X, double Y) c, (double X, double Y) d)
        {
            static double Turn((double X, double Y) p, (double X, double Y) q, (double X, double Y) r) => (q.X - p.X) * (r.Y - p.Y) - (q.Y - p.Y) * (r.X - p.X);
            return Turn(a, b, c) * Turn(a, b, d) < 0 && Turn(c, d, a) * Turn(c, d, b) < 0;
        }
    }

    /// <summary>The longest wire an RF pad of the die needs in a package, m; none where its pads cannot be wired there.</summary>
    public static double Reach(DieSpec die, DieFloor floor, MountBody body)
    {
        try { return Joins(new MountSpec { Die = die, Floor = floor, Body = body, Layers = new([0, 0], null, null, null) }).Where(j => j.Net is "RF" or "OUT").Max(j => j.Span); }
        catch (ArgumentException) { return double.PositiveInfinity; }
    }

    private static bool Upright(string side) => side is "left" or "right";

    /// <summary>A line's end on the board for each net, beside its pads and clear of the next one.</summary>
    private static List<MountLead> Lands(MountSpec s, IReadOnlyList<(string Net, string Side, List<(double X, double Y, double Size)> Pads)> groups)
    {
        double hw = s.Floor.Die.W / 2, hh = s.Floor.Die.H / 2, deep = 0.5e-3, apart = 0.2e-3;
        var made = new MountLead[groups.Count];
        foreach (var side in groups.Select((g, i) => (g, i)).GroupBy(q => q.g.Side))
        {
            double W((string Net, string, List<(double, double, double)>) g) => g.Net is "RF" or "OUT" ? s.Line50 : 0.5e-3;
            var row = side.OrderBy(q => q.g.Pads.Average(p => Upright(side.Key) ? p.Y : p.X)).ToList();
            double[] at = [.. row.Select(q => q.g.Pads.Average(p => Upright(side.Key) ? p.Y : p.X))];
            // pushed apart from where the RF line stands, which stays at its pad
            int keep = Math.Max(0, row.FindIndex(q => q.g.Net is "RF" or "OUT"));
            for (int k = keep + 1; k < row.Count; k++) at[k] = Math.Max(at[k], at[k - 1] + (W(row[k].g) + W(row[k - 1].g)) / 2 + apart);
            for (int k = keep - 1; k >= 0; k--) at[k] = Math.Min(at[k], at[k + 1] - (W(row[k].g) + W(row[k + 1].g)) / 2 - apart);
            double sign = side.Key is "right" or "top" ? 1 : -1, edge = (Upright(side.Key) ? hw : hh) + Gap;
            for (int k = 0; k < row.Count; k++)
            {
                double w = W(row[k].g), c = sign * (edge + deep / 2), start = sign * edge;
                made[row[k].i] = Upright(side.Key) ? new(row[k].g.Net, side.Key, c, at[k], deep, w, (start, at[k])) : new(row[k].g.Net, side.Key, at[k], c, w, deep, (at[k], start));
            }
        }
        return [.. made];
    }

    private static List<((double X, double Y), (double X, double Y))> Wires(MountSpec s, string side, List<(double X, double Y, double Size)> pads, MountLead lead)
    {
        bool up = Upright(side);
        var feet = pads.SelectMany(p => { int n = Math.Max(1, 1 + (int)Math.Floor((p.Size - 100e-6) / BondPitch + 1e-6)); return Enumerable.Range(0, n).Select(i => (i - (n - 1) / 2.0) * BondPitch).Select(d => up ? (p.X, Y: p.Y + d) : (X: p.X + d, p.Y)); })
            .OrderBy(p => Upright(lead.Side) ? p.Item2 : p.Item1).ToList();
        bool across = Upright(lead.Side);
        double wide = across ? lead.H : lead.W, sign = lead.Side is "right" or "top" ? 1 : -1, step = Math.Min(4 * s.WireDiameter, Math.Max(0, wide - 2 * 60e-6) / Math.Max(1, feet.Count - 1));
        return [.. feet.Select((p, i) =>
        {
            double d = (i - (feet.Count - 1) / 2.0) * step;
            return ((p.Item1, p.Item2), across ? (lead.X - sign * (lead.W / 2 - Foot), lead.Y + d) : (lead.X + d, lead.Y - sign * (lead.H / 2 - Foot)));
        })];
    }

    /// <summary>Whether the die fits where it is attached; null where it does.</summary>
    public static string? Misfit(MountBody b, Rect die) => b.OnBoard || die.W + 2 * Margin <= b.PadW + 1e-9 && die.H + 2 * Margin <= b.PadH + 1e-9 ? null
        : string.Create(CultureInfo.InvariantCulture, $"The die, {die.W * 1e3:0.00} x {die.H * 1e3:0.00} mm, is larger than the pad of {b.Type}, {b.PadW * 1e3:0.0#} x {b.PadH * 1e3:0.0#} mm.");

    // ── the cells ───────────────────────────────────────────────────────────────

    private static string Inner(Join j) => j.Net.ToLowerInvariant() + "_d";
    private static string Outer(string net) => net.ToLowerInvariant() + "_l";

    /// <summary>The width of the board's line on a lead: 50 Ω, or what its neighbours leave.</summary>
    public static double Width(MountSpec s, Join j)
    {
        double want = j.Net is "RF" or "OUT" ? s.Line50 : 0.5e-3, own = Upright(j.Lead.Side) ? j.Lead.H : j.Lead.W;
        if (s.Body.FaceDown) return own;
        if (s.Body.OnBoard) return want;
        double next = s.Body.Leads.Where(l => l.Side == j.Lead.Side && l.Name != j.Lead.Name).Select(l => Upright(l.Side) ? Math.Abs(l.Y - j.Lead.Y) : Math.Abs(l.X - j.Lead.X)).DefaultIfEmpty(1).Min();
        return Math.Round(Math.Max(own, Math.Min(want, 2 * (next - own / 2 - 0.15e-3))) * 1e5) / 1e5;
    }

    private static (double X, double Y) Away(string side) => side switch { "left" => (-1, 0), "right" => (1, 0), "top" => (0, 1), _ => (0, -1) };
    private static double Turn(string side) => side switch { "right" => 0, "top" => 90, "left" => 180, _ => 270 };
    private static string At(string part, double x, double y, double turn) => string.Create(CultureInfo.InvariantCulture, $"{part}={Math.Round(x * 1e6) / 1e3:0.####}mm,{Math.Round(y * 1e6) / 1e3:0.####}mm,{turn:0}");

    /// <summary>The die, its wires, the package and the start of each board line; around the placed die, or around a blank one for the field solve.</summary>
    private static (string Body, string Pins, JsonObject Derive, string Arrange) Assembly(MountSpec s, IReadOnlyList<Join> joins, string die, IReadOnlyList<string> diePins, bool blank)
    {
        var b = new StringBuilder();
        string[] pins = [.. joins.Select(j => j.Net)];
        string OnDie(string pin) => joins.FirstOrDefault(j => j.Net == pin) is { } j ? Inner(j) : pin.ToLowerInvariant() + "_d";
        bool down = s.Body.FaceDown;
        string Lead(MountLead l, bool inner) => joins.FirstOrDefault(j => j.Lead.Name == l.Name) is { } j ? Outer(j.Net) + (inner ? "i" : "") : $"p{l.Name}{(inner ? "i" : "")}";
        if (!s.Body.OnBoard)
            b.AppendLine($"  Package:PKG1 {string.Join(" ", s.Body.Leads.Select(l => Lead(l, false)))} 0 {string.Join(" ", s.Body.Leads.Select(l => Lead(l, true)))} p{s.Body.Pad}i Package={s.Body.Type}");
        b.AppendLine($"  {die}:X1 {string.Join(" ", diePins.Select(OnDie))}{(blank ? "" : " F=F Heat=Heat")}");
        foreach (var j in joins) b.AppendLine($"  MLIN:TL{j.Net} {(down ? Inner(j) : Outer(j.Net))} {j.Net} W={Mm(Width(s, j))} L={Mm(Length(s, j))}{(down ? " Step=no" : "")}");
        var arrays = new JsonArray();
        var ends = new List<string>();
        // in a package from its pad; on a board from the board's ground plane, which is where a layout's own frame counts from
        double stand = s.Body.OnBoard ? s.BoardH + s.BoardT : 0, low = stand + s.Body.LeadTop, high = stand + s.DieTop;
        if (down) ends.AddRange(joins.Select(Inner));
        foreach (var j in down ? [] : joins)
        {
            static JsonArray Pt((double X, double Y, double Z) p) => new(Nm(p.X), Nm(p.Y), Nm(p.Z));
            arrays.Add(new JsonObject
            {
                ["Name"] = j.Net, ["StartLanding"] = "DieOrChip", ["EndLanding"] = "LineOrLead",
                ["Wires"] = new JsonArray([.. j.Wires.Select(w => (JsonNode)new JsonObject
                {
                    ["DiameterNm"] = Nm(s.WireDiameter), ["Material"] = "Gold",
                    ["Points"] = new JsonArray([.. BondLoop.Arch((w.Pad.X, w.Pad.Y, high), (w.Foot.X, w.Foot.Y, low), Math.Max(high, low) + s.Loop).Select(p => (JsonNode)Pt(p))]),
                })]),
            });
            ends.Add($"{Inner(j)} {Outer(j.Net)}{(s.Body.OnBoard ? "" : "i")}");
        }
        var design = new JsonObject
        {
            ["FormatVersion"] = 1, ["GroundPlaneEnabled"] = true, ["IncludeCapacitance"] = true, ["OvermoldEr"] = s.Body.MouldEr,
            ["ReadoutFrequencyGHz"] = Math.Round(s.Die.Place.Problem.Centre / 1e9, 3), ["OperatingTempC"] = 125, ["Arrays"] = arrays,
        };
        if (!down) b.AppendLine($"  wBond:W1 {string.Join(" ", ends)} Design={Convert.ToBase64String(Encoding.UTF8.GetBytes(design.ToJsonString())).TrimEnd('=')}{(s.Body.MouldK > 0 ? $" MouldK={N(s.Body.MouldK)}" : "")}");

        double cx = blank && !down ? 0 : (s.Floor.Die.X1 + s.Floor.Die.X2) / 2, cy = blank && !down ? 0 : (s.Floor.Die.Y1 + s.Floor.Die.Y2) / 2;
        // face down it is turned over about its own y axis and then by half a turn: RF in stays on the left
        var place = new List<string> { down ? At("X1", -cx, cy, 180) : At("X1", -cx, -cy, 0) };
        var derive = new JsonObject { ["view3d"] = true };
        foreach (var j in joins)
            place.Add(At("TL" + j.Net, j.Lead.Out.X, j.Lead.Out.Y, Turn(j.Lead.Side)));
        if (s.Body.OnBoard) { derive["frame"] = "layout"; derive["ports3d"] = blank ? "pads" : "none"; if (down) derive["faceDown"] = new JsonObject { ["X1"] = s.Bump.Name }; }
        else
        {
            derive["wiresIn"] = "PKG1"; derive["ports3d"] = blank ? "sheet" : "none"; derive["artwork"] = s.Artwork is not null;
            derive["at"] = new JsonObject { ["PKG1"] = "0mm,0mm" };
        }
        derive["place"] = new JsonArray([.. place.Select(p => (JsonNode)p)]);
        if (blank) derive["em"] = Setup(s);
        string Of(string side) => string.Join(" ", joins.Where(j => j.Lead.Side == side).Select(j => j.Net));
        string arrange = Sheets.Of([string.Join(" ", joins.Where(j => j.Lead.Side == "top").SelectMany(j => new[] { j.Net, "TL" + j.Net })),
                .. joins.Where(j => j.Lead.Side == "left").Select((j, i) => $"{j.Net} TL{j.Net}{(i == 0 && !s.Body.OnBoard ? " PKG1" : "")}"),
                .. joins.Where(j => j.Lead.Side == "right").Select(j => $". . . TL{j.Net} {j.Net}"), string.Join(" ", joins.Where(j => j.Lead.Side == "bottom").SelectMany(j => new[] { j.Net, "TL" + j.Net })), down ? "X1" : "W1 X1"],
            (Of("left"), Of("right"), Of("top"), Of("bottom")), string.Join(" ", ends.SelectMany(e => e.Split(' ')).Concat(s.Body.OnBoard ? [] : s.Body.Leads.Select(l => Lead(l, true)).Append($"p{s.Body.Pad}i")).Distinct()));
        return (b.ToString(), string.Join(" ", pins), derive, arrange);
    }

    /// <summary>The line between the mount and the board's match: a few heights of the board, so that its port stands clear of the lead, and no more, since the
    /// match is best close by.</summary>
    private static double Length(MountSpec s, Join j) => !s.Body.FaceDown ? Length(s)
        : Math.Round(((Upright(j.Lead.Side) ? s.Floor.Die.W / 2 - Math.Abs(j.Lead.Out.X) : s.Floor.Die.H / 2 - Math.Abs(j.Lead.Out.Y)) + Via / 2 + ViaStep + s.CopperGap + 0.2e-3) * 1e5) / 1e5;
    private static double Length(MountSpec s) => Math.Round(Math.Clamp(3.5 * s.BoardH, 0.5e-3, 1.5e-3) * 1e5) / 1e5 + (s.Body.OnBoard ? 0.25e-3 : 0);

    /// <summary>The setup of the field solve: to the third harmonic where that is below 12 GHz, a fifth past the band where not, with elements at metal set by the board's height.</summary>
    private static JsonObject Setup(MountSpec s)
    {
        double f0 = s.Die.Place.Problem.Centre, step = Math.Round(f0 / 20 / 5e6) * 5e6, top = Math.Ceiling(s.Stop / step) * step;
        var o = EmBlocks.Setup(new EmPlan(false, top, Math.Min(top, 1.2 * f0), s.BoardH, s.BoardEr), f0, [], "XMin", "XMax", "YMin", "YMax", "ZMax");
        // a quarter wave to the walls, and no more than a board at a few GHz has
        double pad = Math.Round(Math.Clamp(299792458 / f0 / 4, 2e-3, 10e-3) * 1e6);
        foreach (var (_, wall) in o["AirBox"]!.AsObject()) wall!["PaddingUm"] = pad;
        o = EmBlocks.Edges(o, new EmPlan(false, top, Math.Min(top, 1.2 * f0), s.BoardH, s.BoardEr));
        // a package of 6 mm at 28 GHz is 75,000 tetrahedra at a quarter, which a machine of 16 GB does not hold, and near 57,000 at this; its second mesh is coarser by 1.6
        if ((double)o["EMerge"]!["EdgeRefinement"]! is > 0.2 and < 0.31) o["EMerge"]!["EdgeRefinement"] = 0.31;
        return o;
    }

    /// <summary>The die with nothing on it but its pads.</summary>
    private static PlacedCell Blank(MountSpec s, IReadOnlyList<Join> joins)
    {
        string name = Name(s) + "_blank";
        if (s.Body.FaceDown) return BlankDown(s, name);
        var groups = Groups(s);
        // one port for a net's pads, which the die joins
        var pads = groups.Select((g, i) =>
        {
            double x0 = g.Pads.Min(p => p.X - p.Size / 2), x1 = g.Pads.Max(p => p.X + p.Size / 2), y0 = g.Pads.Min(p => p.Y - p.Size / 2), y1 = g.Pads.Max(p => p.Y + p.Size / 2);
            int way = g.Side switch { "right" => 0, "top" => 90, "left" => 180, _ => 270 };
            return (g.Net, Nm((x0 + x1) / 2), Nm((y0 + y1) / 2), Nm(x0), Nm(y0), Nm(x1), Nm(y1), way);
        }).ToArray();
        string clay = PackagedPlacement.Clay(s.Layers, Nm(s.Floor.Die.W / 2), Nm(s.Floor.Die.H / 2), pads);
        string[] pins = [.. groups.Select(g => g.Net)];
        // it is solved and never simulated: a part in it would have no artwork for LVS to find
        string cnl = $"define {name} ({string.Join(" ", pins)})\nend {name}\n";
        return new PlacedCell(name, "die", cnl, new Dictionary<string, string>()) { Files = new Dictionary<string, string> { [name + ".clay"] = clay } };
    }

    /// <summary>The mount's cells, leaves first: the assembly, the same around a blank die with its field solve, the evaluation board, and its bench.</summary>
    /// <param name="die">The die's own cells as text, the last of them the die.</param>
    public static IReadOnlyList<PlacedCell> Cells(MountSpec s, string die)
    {
        string name = Name(s), own = PaDie.Name(s.Die.Place.Name), f = N(s.Die.Place.Problem.Centre);
        var none = new Dictionary<string, string>();
        var joins = Joins(s);
        var blank = Blank(s, joins);
        var (body, pins, derive, arrange) = Assembly(s, joins, own, PaDie.Pins(s.Die), false);
        string text = die + $"define {name} ({pins})\n  parameters F={f} Heat=1\n{body}end {name}\n";
        Dictionary<string, string> Art(string cell) => s.Artwork is { } a ? new() { [cell + ".clay"] = a } : [];
        var (emBody, _, emDerive, emArrange) = Assembly(s, joins, blank.Name, [.. joins.Select(j => j.Net)], true);
        var em = new PlacedCell(EmName(s), "em", blank.Cnl + $"define {EmName(s)} ({pins})\n{emBody}end {EmName(s)}\n", none) { Derive = emDerive.ToJsonString(), Arrange = emArrange, Files = Art(EmName(s)) };
        var cells = new List<PlacedCell> { new(name, "mount", text, none) { Derive = derive.ToJsonString(), Arrange = arrange, Files = Art(name) }, blank, em };
        cells.AddRange(Board(s, joins, name, text, ""));
        return [.. cells.Select(c => c with { Cnl = s.Die.Place.Warm(c.Cnl) })];
    }

    /// <summary>The same amplifier with the mount's solve in place of its models.</summary>
    /// <param name="die">The die's cells as text, and the die's name: on its own EM, where it has one.</param>
    public static IReadOnlyList<PlacedCell> OnEm(MountSpec s, string die, string dieName)
    {
        var (file, ports) = s.Solved ?? throw new ArgumentException("The mount is not solved.");
        string name = Name(s) + "_on_em", f = N(s.Die.Place.Problem.Centre);
        var joins = Joins(s);
        string cell = die + $"define {name} ({string.Join(" ", joins.Select(j => j.Net))})\n  parameters F={f} Heat=1\n{Solve(joins, file, ports)}  {dieName}:X1 {string.Join(" ", PaDie.Pins(s.Die).Select(p => p.ToLowerInvariant() + "_d"))} F=F Heat=Heat\nend {name}\n";
        List<PlacedCell> cells = [new(name, "mount", cell, new Dictionary<string, string>()), .. Board(s, joins, name, cell, "_em")];
        return [.. cells.Select(c => c with { Cnl = s.Die.Place.Warm(c.Cnl) })];
    }

    private static string Solve(IReadOnlyList<Join> joins, string file, IReadOnlyList<string> ports)
    {
        // a line's port is numbered as the cell's pin is, a pad's is named by the die's pin
        string Node(string port) => PinPort().Match(port) is { Success: true } m ? joins[int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) - 1].Net : port[(port.LastIndexOf('.') + 1)..].ToLowerInvariant() + "_d";
        return $"  SnP:EM1 {string.Join(" ", ports.Select(Node))} NumPorts={ports.Count} File=\"{file}\" InterpDomain=\"RI\"\n";
    }
    [GeneratedRegex(@"^P?(\d+)$")] private static partial Regex PinPort();

    // ── the evaluation board ────────────────────────────────────────────────────

    /// <summary>A chip capacitor from a line to ground, its series resistance and inductance with it (assumed: usual figures of each size).</summary>
    private static string Chip(string name, string net, double c, string size) =>
        $"  SRLC:{name} {net} {name.ToLowerInvariant()} R={(c > 1e-9 ? "0.01" : "0.1")} L={(size == "0402" ? "3.5E-10" : "1.17E-09")} C={N(c)} Footprint=smt:{size}@N\n  VIAGND:V{name} {name.ToLowerInvariant()} 0\n";
    private const double Lead = 4e-3;

    private static IEnumerable<PlacedCell> Board(MountSpec s, IReadOnlyList<Join> joins, string on, string text, string tag)
    {
        string name = Name(s) + "_eval" + tag, f = N(s.Die.Place.Problem.Centre);
        var b = new StringBuilder();
        List<string> place = ["X1=0mm,0mm,0"], rows = [];
        b.AppendLine($"  {on}:X1 {string.Join(" ", joins.Select(j => j.Net.ToLowerInvariant() + "_x"))} F=F Heat=Heat");
        foreach (var j in joins)
        {
            string n = j.Net, net = n.ToLowerInvariant();
            var (ux, uy) = Away(j.Lead.Side);
            double turn = Turn(j.Lead.Side), from = Length(s, j), x = j.Lead.Out.X + ux * from, y = j.Lead.Out.Y + uy * from;
            void Run(string part, double w, double l, string a, string z)
            {
                b.AppendLine($"  MLIN:{part} {a} {z} W={Mm(w)} L={Mm(l)}");
                place.Add(At(part, x, y, turn));
                (x, y) = (x + ux * Math.Round(l * 1e5) / 1e5, y + uy * Math.Round(l * 1e5) / 1e5);
            }
            if (n is "RF" or "OUT")
            {
                var m = n == "RF" ? s.Input : s.Output;
                if (m.Stub > 0)
                {
                    Run("TM" + n, s.Line50, m.Line, net + "_x", net + "_m");
                    b.AppendLine($"  MLIN:TS{n} {net}_m {net}_s W={Mm(s.Line50)} L={Mm(m.Stub)}");
                    place.Add(At("TS" + n, x, y, 90));
                }
                Run("TF" + n, s.Line50, Lead, m.Stub > 0 ? net + "_m" : net + "_x", n);
                rows.Add(n == "RF" ? $"{n} TF{n} {(m.Stub > 0 ? "TM" + n : ".")} X1" : $". . . . {(m.Stub > 0 ? "TM" + n : ".")} TF{n} {n}");
                continue;
            }
            // the supplies of one side stand their capacitors away from each other
            var beside = joins.Where(q => q.Lead.Side == j.Lead.Side && q.Net is not ("RF" or "OUT")).OrderBy(q => Upright(j.Lead.Side) ? q.Lead.Y : q.Lead.X).ToList();
            bool up = beside.Count == 1 ? j.Lead.X >= 0 && !Upright(j.Lead.Side) || Upright(j.Lead.Side) && j.Lead.Y >= 0 : beside.IndexOf(j) >= beside.Count / 2;
            double w = Width(s, j);
            Run("TA" + n, w, 1e-3, net + "_x", net + "_a");
            void Cap(string part, string at, double c, string size, double half, double via)
            {
                double side = up ? 1 : -1, px = Upright(j.Lead.Side) ? 0 : side, py = Upright(j.Lead.Side) ? side : 0, to = w / 2 + half;
                b.Append(Chip(part, at, c, size));
                place.Add(At(part, x + px * to, y + py * to, Turn(px > 0 ? "right" : px < 0 ? "left" : py > 0 ? "top" : "bottom")));
                place.Add(At("V" + part, x + px * (to + via), y + py * (to + via), 0));
            }
            Cap("CA" + n, net + "_a", 1e-10, "0402", 0.55e-3, 0.9e-3);
            Run("TB" + n, w, 2.5e-3, net + "_a", net + "_b");
            Cap("CB" + n, net + "_b", 1e-5, "1210", 1.7e-3, 2.2e-3);
            Run("TC" + n, w, 2.5e-3, net + "_b", n);
            rows.Insert(0, $"{n} TC{n} TB{n} TA{n}");
            rows.Insert(1, $". . CB{n} CA{n}");
        }
        string gates = s.Die.Two ? "VG VGP" : "VG";
        string outer = "RF OUT VDD " + gates;
        string[] missing = [.. outer.Split(' ').Where(p => joins.All(j => j.Net != p))];
        if (missing.Length > 0) throw new ArgumentException($"The die has no pad for {string.Join(", ", missing)}: keep its feeds on the die to mount it.");
        string cell = text + $"define {name} ({outer})\n  parameters F={f} Heat=1\n{b}end {name}\n";
        yield return new PlacedCell(name, "amplifier", cell, new Dictionary<string, string>())
        {
            Arrange = Sheets.Of(rows, ("RF", "OUT", "VDD", gates)),
            Derive = tag.Length > 0 ? null : new JsonObject { ["frame"] = "layout", ["place"] = new JsonArray([.. place.Select(p => (JsonNode)p)]) }.ToJsonString(),
        };
        yield return Placement.DriveUpAround(s.Die.Place, name, cell, name + "_driveup")!;
    }

    // ── the board's match ───────────────────────────────────────────────────────

    /// <summary>The mount alone: from each RF pad of the die to the board, the supplies held at ground. Ports: RF pad, RF line, OUT pad, OUT line.</summary>
    public static string Alone(MountSpec s, double low, double high, int points)
    {
        var joins = Joins(s);
        string nets = string.Join(" ", joins.Select(j => j.Net)), body;
        if (s.Solved is { } e) body = Solve(joins, e.File, e.Ports);
        else
        {
            var blank = Assembly(s, joins, "none", [.. joins.Select(j => j.Net)], true);
            body = string.Join("\n", blank.Body.Split('\n').Where(l => !l.StartsWith("  none:", StringComparison.Ordinal)));
        }
        foreach (var j in joins.Where(j => j.Net is not ("RF" or "OUT"))) body += $"  C:CZ{j.Net} {j.Net} 0 C=1e-10\n  R:RZ{j.Net} {Inner(j)} 0 R=50\n";
        return $"{body.TrimEnd()}\nPort:P1 rf_d 0 Num=1 Z=50 Ohm\nPort:P2 RF 0 Num=2 Z=50 Ohm\nPort:P3 out_d 0 Num=3 Z=50 Ohm\nPort:P4 OUT 0 Num=4 Z=50 Ohm\n"
            + $"analysis SP1 type=sparam start={N(low)} stop={N(high)} npts={points}\n";
    }

    /// <summary>What the die's pad is shown, as a reflection in 50 Ω, through the mount and a match on the board.</summary>
    /// <param name="s">From the die's pad (1) to the board (2), at 50 Ω.</param>
    public static Complex Seen(Complex[,] s, int pad, int line, MountMatch m, double f, double eeff)
    {
        double beta = 2 * Math.PI * f * Math.Sqrt(eeff) / 299792458;
        Complex y = m.Stub > 0 ? new Complex(0, Math.Tan(beta * m.Stub)) : 0, g = -y / (2 + y) * Complex.Exp(new Complex(0, -2 * beta * (m.Stub > 0 ? m.Line : 0)));
        return s[pad, pad] + s[pad, line] * s[line, pad] * g / (1 - s[line, line] * g);
    }

    /// <summary>The line and the open stub that show a pad the nearest to 50 Ω over the band, and no longer than they must be: a mount that is good to
    /// <paramref name="good"/> without them has none.</summary>
    public static MountMatch Match(IReadOnlyList<(double F, Complex[,] S)> at, int pad, int line, double eeff, double good = 0.05)
    {
        double Worst(MountMatch m) => at.Max(q => Seen(q.S, pad, line, m, q.F, eeff).Magnitude);
        if (Worst(default) <= good) return default;
        double wave = 299792458 / at[at.Count / 2].F / Math.Sqrt(eeff);
        MountMatch best = default;
        // a tenth of reflection for each half wave of line: a long one is worth little, and takes the band with it
        double Cost(MountMatch m) => Worst(m) + 0.2 * m.Line / wave;
        double least = Worst(default);
        // the first half wave of line and stubs under a quarter wave, then finer about the best
        for (int i = 0; i <= 60; i++)
            for (int k = 1; k <= 45; k++)
                if (new MountMatch(Math.Max(0.2e-3, i * wave / 120), k * wave / 200) is var m && Cost(m) is var w && w < least) (best, least) = (m, w);
        for (double step = 1; step > 0.1; step /= 2)
            foreach (var (di, dk) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1), (1, 1), (-1, -1), (1, -1), (-1, 1) })
                while (new MountMatch(Math.Max(0.2e-3, best.Line + di * step * wave / 240), Math.Max(0.05e-3, best.Stub + dk * step * wave / 400)) is var m && Cost(m) < Cost(best) - 1e-6) best = m;
        return new(Math.Round(best.Line * 1e5) / 1e5, Math.Round(best.Stub * 1e5) / 1e5);
    }
}
