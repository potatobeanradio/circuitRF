// Phase 4, output (DOH-10): the chain's segments in the evaluated network, the arrangement, Cshunt and the baseband network,
// bias lines, baseband impedance, the search with its spread, the combining node it gives, and wire and feed temperature
// through the temperature host call (X9). Every number comes from src/Doherty; this file lays it out.
using System.Globalization;
using System.Numerics;
using System.Text.Json.Nodes;
using CircuitRF.Doherty;

namespace CircuitRF.Doherty.Plugin;

internal sealed record Phase4(
    OutputSpec Spec, OutputDesign Design, Grid Grid, string Source, double WorstEff, double WorstPeakDb, double WorstAvg,
    BasebandReport[] Baseband, (double Total, double Resonant)[] ShuntL, IReadOnlyList<ArrayCurrent> Currents, double SpacingHz,
    List<string> Notes, string? RoomProblem, string LeadSource)
{
    /// <summary>The ledger's measure with the physical wires' inductances, when Make physical has run for this shape.</summary>
    public double? PhysicalAvg { get; init; }
}

internal sealed record Lead(string Name, double L, double C, bool Solved);

/// <summary>What the package host call said: the drain leads, video leads, and each arrangement's first misfit (null: fits).</summary>
internal sealed record PackageInfo(string Type, Lead? Main, Lead? Peaking, bool Video, Dictionary<Arrangement, string?> Misfit, string? Error)
{
    public JsonObject? Inside { get; init; }
    /// <summary>How wide each lead's land on the board is, m.</summary>
    public IReadOnlyDictionary<string, double> Lands { get; init; } = new Dictionary<string, double>();
    /// <summary>The leads in pin order and the pad pin, as the host call gives them.</summary>
    public IReadOnlyList<string> Leads { get; init; } = [];
    public string Pad { get; init; } = "S";
    /// <summary>What each numbered lead is, in a leadless package: <see cref="Inside"/> then has the leads by role, in the plan's frame.</summary>
    public PackageRoles? Roles { get; init; }
    public string? RoleProblem { get; init; }
    /// <summary>What the host said of a laminate module's own pads; null for a package with leads.</summary>
    public JsonObject? Laminate { get; init; }
}

internal static class Networks
{
    private static string F(double v, string fmt) => v.ToString(fmt, CultureInfo.InvariantCulture);
    private static readonly string[] ArrNames = ["series wires only", "series and shunt wires", "shunt wires and Cmatch"];
    private static Arrangement ArrOf(string s) => s switch
    {
        "series wires only" => Arrangement.SeriesWires,
        "shunt wires and Cmatch" => Arrangement.ShuntWiresAndCmatch,
        _ => Arrangement.ShuntWires,
    };

    /// <summary>The package type's leads, coupling and room, from the package host call (DOH-10b): set by
    /// <see cref="Package"/> for each request, null when no type is named or circuitRF does not answer.</summary>
    private static PackageInfo? _pkg;
    private static string? _pkgKey;

    private const double PartGap = 0.2e-3;   // between parts inside, and from a lead's inner end: a wire's foot

    /// <summary>The cache: the quick start's point, by the spec's shape.</summary>
    private static string? _quickKey;
    private static double[]? _quickX;
    private static string? _heatKey;
    private static JsonObject? _heatReply;

    public static double Spacing(Inputs inp) => inp.BandRanges.Max(b => b.High) - inp.BandRanges.Min(b => b.Low);

    public static (OutputSpec Spec, string? Room, string Lead) Spec(Inputs inp, Heavy h, string? arrangement = null)
    {
        var proc = h.Process;
        var arr = ArrOf(arrangement ?? inp.Arrangement);
        string? room = inp.Room == "from package" ? _pkg?.Misfit.GetValueOrDefault(arr) : arr switch
        {
            Arrangement.ShuntWires or Arrangement.ShuntWiresAndCmatch when inp.Room == "none" => "no room for the blocking capacitor between die and lead",
            Arrangement.ShuntWiresAndCmatch when inp.Room == "Cshunt only" => "no room for the T-match capacitor between die and lead",
            _ => null,
        };
        double mainMm = h.First.MainMm, alpha = Architecture.AlphaOf(inp.Architecture);
        double Row(string path, string segment, double fallback)
            => inp.Chain.FirstOrDefault(r => r.Path == path && r.Segment.Equals(segment, StringComparison.OrdinalIgnoreCase) && r.State != "absent") is { } r ? r.Value * 1e-9 : fallback;
        Lead chainLead = new("chain", Row("main", "Lead", 0.05e-9), 0, false);
        Lead mainLead = _pkg?.Main ?? chainLead, peakLead = _pkg?.Peaking ?? chainLead;
        string leadSource = _pkg?.Laminate is not null ? "no lead: wires to the laminate" : _pkg is { Main: not null } pk
            ? $"{pk.Type} lead {F(mainLead.L * 1e9, "0.00")} nH, {F(mainLead.C * 1e12, "0.00")} pF" + (mainLead.Solved ? ", 3D-corrected" : ", estimate, reads low")
            : $"lead {F(chainLead.L * 1e9, "0.00")} nH from Output Matching" + (_pkg?.Error is { } why ? $"; {why}" : "");
        var bias = new BiasFeed
        {
            On = inp.BiasLines > 0, Lines = Math.Max(1, inp.BiasLines), Z0 = inp.BiasZ, RfC = inp.BiasC, RfL = inp.BiasCL > 0 ? inp.BiasCL : double.NaN,
            Baseband = inp.BbCaps,
        };
        PathTemplate T(string path, double mm, bool bb, double deg) => new()
        {
            Arrangement = arr, SeriesLmm = Row(path, "Wires", 3e-9 / mm) * mm,
            LeadL = path == "main" ? mainLead.L : peakLead.L, LeadC = path == "main" ? mainLead.C : peakLead.C,
            Cshunt = inp.Cshunt, CshuntFree = inp.CshuntFree,
            Decoupling = new Decoupling { On = bb, C = inp.DecC, SelfL = inp.DecSelf, OwnR = inp.DecOwnR, AddedR = inp.DecR, AddedL = inp.DecL },
            Bias = bias with { Degrees = deg }, BiasFree = inp.BiasFree, Lines = path == "main" ? 1 : 2,
        };
        var fs = inp.BandRanges.SelectMany(b => new[] { b.Low, 0.5 * (b.Low + b.High), b.High }).Distinct().OrderBy(f => f).ToArray();
        var spec = new OutputSpec
        {
            Low = inp.BandRanges.Min(b => b.Low), High = inp.BandRanges.Max(b => b.High), Frequencies = fs,
            OboDb = inp.OboDb, Vdd = inp.MainVdd, PeakingVdd = inp.SupplyRatio == 1 ? null : inp.PeakVdd, Knee = proc.Knee, MainMm = mainMm, AmpsPerMm = proc.FundamentalPerMm,
            CdsPerMm = proc.CdsPfPerMm * 1e-12, Alpha = alpha,
            Main = T("main", mainMm, inp.BbMain, inp.BiasMain), Peaking = T("peaking", alpha * mainMm, inp.BbPeak, inp.BiasPeak),
            Common = new string('L', Math.Max(1, inp.Sections)), GainSpreadDb = inp.LimGain, AmPmDeg = inp.LimPm, CdsSpread = inp.SpreadCds / 100,
            MaxRfShare = inp.RfLimit / 100,
        };
        return (spec, room, leadSource);
    }

    /// <summary>
    /// Asks circuitRF for the named package type (the <c>package</c> host call): the drain leads' L and C (D1 main, D2
    /// peaking), whether it has video leads, and for each arrangement whether its parts fit inside — each device's dies
    /// as one bar along its drain lead, then Cshunt and Cmatch bars between die and lead. Settles the baseband switches left
    /// "by package": on with video leads, off without.
    /// </summary>
    public static void Package(Inputs inp, Heavy h, JsonNode? id)
    {
        string type = inp.Package.Trim();
        double mainMm = h.First.MainMm, peakMm = Architecture.AlphaOf(inp.Architecture) * mainMm;
        string key = string.Join("|", type, F(mainMm, "R"), F(peakMm, "R"), inp.MainDies, inp.PeakDies, F(inp.DieMmPerMm, "R"), F(inp.DieDepth, "R"), F(inp.CapDepth, "R"), inp.BiasLeads, inp.InPkg, inp.InPkgPads, inp.Pads, Laminate.Is(type) ? inp.Arrangement : "");
        if (type.Length == 0) _pkg = null;
        else if (_pkgKey != key || _pkg is null)
        {
            _pkg = Ask(type, mainMm, peakMm, inp, id);
            if (_pkg.Error is null || Designer.Host is not null) _pkgKey = key;
        }
        bool video = _pkg?.Video ?? true;   // no type: the network stays on, as §8.7 took it
        FitWires(inp, mainMm, peakMm);
        if (inp.BbMainMode == "by package") inp.BbMain = video;
        if (inp.BbPeakMode == "by package") inp.BbPeak = video;
    }

    /// <summary>What <see cref="FitWires"/> took away, or null.</summary>
    public static string? WiresLeftOut { get; private set; }

    /// <summary>No more wires than stand side by side on a die's pad: a series and a shunt array share the drain's.</summary>
    private static void FitWires(Inputs inp, double mainMm, double peakMm)
    {
        var less = new List<string>();
        if (_pkg?.Inside is not null)
            foreach (var (path, mm, dies) in new[] { ("main", mainMm, Math.Max(1, inp.MainDies)), ("peaking", peakMm, Math.Max(1, inp.PeakDies)) })
            {
                double width = PackagedPlacement.DiesWidth(mm, inp.DieMmPerMm, dies);
                string[] arrays = ArrOf(inp.Arrangement) == Arrangement.SeriesWires ? [$"{path} series"] : [$"{path} series", $"{path} shunt"];
                var at = arrays.Select(a => inp.Wires.FindIndex(w => w.Array == a)).Where(i => i >= 0).ToList();
                int fit = at.Count == 0 ? 0 : PackagedPlacement.WiresThatFit(width, dies, at.Max(i => inp.Wires[i].Mil) * 25.4e-6), all = at.Sum(i => inp.Wires[i].Count);
                if (all > fit)
                    foreach (int i in at)
                    {
                        var w = inp.Wires[i];
                        inp.Wires[i] = w with { Count = Math.Max(1, w.Count * fit / all) };
                        less.Add($"{w.Array} {inp.Wires[i].Count} of {w.Count}");
                    }
                int g = inp.InPkg == "none" ? -1 : inp.InParts.FindIndex(r => r.Device == path);
                if (g < 0) continue;
                var row = inp.InParts[g];
                int gates = PackagedPlacement.WiresThatFit(width, dies, row.Mil * 25.4e-6);
                if (row.Count <= gates) continue;
                inp.InParts[g] = row with { Count = gates };
                less.Add($"{path} gate {gates} of {row.Count}");
            }
        WiresLeftOut = less.Count == 0 ? null : $"Wires that fit on the dies: {string.Join(", ", less)}.";
    }

    private static PackageInfo Ask(string type, double mainMm, double peakMm, Inputs inp, JsonNode? id)
    {
        JsonObject? Call(JsonArray? parts)
        {
            var call = new JsonObject { ["call"] = "package", ["name"] = type, ["biasLeads"] = inp.BiasLeads };
            if (parts is not null) call["parts"] = parts;
            try { return Designer.Host?.Invoke(id, call); } catch (InvalidOperationException) { return null; }
        }
        var first = Call(null);
        if (first is null) return new PackageInfo(type, null, null, true, new(), "no host");
        if ((string?)first["error"] is { } err) return new PackageInfo(type, null, null, true, new(), err);
        var leads = (first["leads"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        var allLeads = leads.Select(l => (string?)l["name"] ?? "").ToList();
        if (Laminate.Is(type) && first["inside"] is JsonObject)
        {
            // dies on a laminate: no lead between the wires and the lines
            JsonArray? On(Arrangement a) => Parts(a, Laminate.Inside(null, PartGap), inp, mainMm, peakMm);
            var arrs = new[] { Arrangement.SeriesWires, Arrangement.ShuntWires, Arrangement.ShuntWiresAndCmatch };
            return new PackageInfo(type, new Lead("D1", 0, 0, true), new Lead("D2", 0, 0, true), false, arrs.ToDictionary(a => a, a => Laminate.Misfit(On(a), PartGap)), null)
            {
                Lands = new[] { "G1", "D1", "G2", "D2" }.ToDictionary(n => n, _ => 1e-3), Laminate = first,
                Inside = Laminate.Inside(On(ArrOf(inp.Arrangement)), PartGap), Leads = ["G1", "D1", "G2", "D2"],
            };
        }
        PackageRoles? roles = null;
        string? roleProblem = null;
        if (first["inside"] is JsonObject whole && allLeads.All(n => n.Length > 0 && char.IsDigit(n[0])))
        {
            var ends = (whole["innerEnds"] as JsonArray ?? []).OfType<JsonObject>().ToDictionary(e => (string)e["name"]!);
            roles = PackageRoles.Of([.. leads.Where(l => ends.ContainsKey((string)l["name"]!)).Select(l => ((string)l["name"]!, (string?)l["side"] ?? "", (double)ends[(string)l["name"]!]["y"]!))],
                inp.Pads, out roleProblem);
            if (roles is not null) { first["inside"] = InRoles(whole, ends, roles); leads = [.. roles.Leads.Select(r => { var l = (JsonObject)leads.First(q => (string?)q["name"] == r.Value).DeepClone(); l["name"] = r.Key; return l; })]; }
        }
        Lead? L(string name) => leads.FirstOrDefault(l => (string?)l["name"] == name) is { } l
            ? new Lead(name, (double)l["inductance"]!, (double)l["capacitance"]!, (bool?)l["solved"] ?? false) : null;
        var drains = Drains(first["inside"] as JsonObject);
        var main = L(drains.Main); var peak = L(drains.Peaking) ?? main;
        bool video = leads.Any(l => ((string?)l["name"] ?? "").StartsWith('V'));
        var misfit = new Dictionary<Arrangement, string?>();
        if (first["inside"] is JsonObject inside && main is not null)
            foreach (var arr in new[] { Arrangement.SeriesWires, Arrangement.ShuntWires, Arrangement.ShuntWiresAndCmatch })
            {
                var parts = Parts(arr, inside, inp, mainMm, peakMm);
                var room = parts is null ? null : Call(roles is null ? parts : AsDrawn(parts))?["room"] as JsonObject;
                misfit[arr] = room?["misfits"] is JsonArray { Count: > 0 } m && m[0] is JsonObject mf
                    ? $"no room: {((string?)mf["part"])?.Replace("Cshunt", "blocking capacitor").Replace("Cmatch", "T-match capacitor")}, {(string?)mf["why"]}" : null;
            }
        return new PackageInfo(type, main, peak, video, misfit, main is null ? $"{type}: no drain lead" : null)
        {
            Lands = roles is null ? (first["lands"] as JsonArray ?? []).OfType<JsonObject>().ToDictionary(l => (string)l["name"]!, l => (double)l["width"]!)
                : ((JsonArray)first["inside"]!["innerEnds"]!).OfType<JsonObject>().ToDictionary(l => (string)l["name"]!, l => (double)l["width"]!),   // a leadless land is as wide as its pad
            Inside = first["inside"] as JsonObject, Leads = allLeads, Roles = roles, RoleProblem = roleProblem, Pad = (string?)first["pad"] ?? "S",
        };
    }

    /// <summary>The inside of a leadless package as the parts are planned: its leads by role, a quarter turn round (<see cref="PackageRoles"/>).</summary>
    private static JsonObject InRoles(JsonObject inside, Dictionary<string, JsonObject> ends, PackageRoles roles)
    {
        var o = (JsonObject)inside.DeepClone();
        o["innerEnds"] = new JsonArray([.. roles.Leads.Select(r =>
        {
            var e = ends[r.Value];
            var (x, y) = PackageRoles.In((double)e["x"]!, (double)e["y"]!);
            return (JsonNode)new JsonObject { ["name"] = r.Key, ["x"] = x, ["y"] = y, ["width"] = (double)e["height"]!, ["height"] = (double)e["width"]! };
        })]);
        o["attachShape"] = new JsonArray([.. (inside["attachShape"] as JsonArray ?? []).OfType<JsonArray>().Select(q =>
        {
            var (x, y) = PackageRoles.In((double)q[0]!, (double)q[1]!);
            return (JsonNode)new JsonArray(x, y);
        })]);
        return o;
    }

    /// <summary>Planned parts back in the package's own frame, as the host call takes them.</summary>
    private static JsonArray AsDrawn(JsonArray parts) => new([.. parts.OfType<JsonObject>().Select(p =>
    {
        var (x, y) = PackageRoles.Out((double)p["x"]!, (double)p["y"]!);
        return (JsonNode)new JsonObject { ["name"] = (string?)p["name"], ["x"] = x, ["y"] = y, ["width"] = (double)p["height"]!, ["height"] = (double)p["width"]! };
    })]);

    /// <summary>Which pad is which, of a leadless package.</summary>
    public static string RolesSaid() => _pkg?.Roles is { } r ? string.Join(", ", r.Leads.OrderBy(q => q.Key[1]).ThenByDescending(q => q.Key[0]).Select(q => $"{q.Key} pad {q.Value}")) : "";
    public static string? RoleProblem => _pkg?.RoleProblem;

    /// <summary>The main's and the peaking device's drain leads.</summary>
    private static (string Main, string Peaking) Drains(JsonObject? inside) =>
        PackagedPlacement.DrainLeads((inside?["innerEnds"] as JsonArray ?? []).OfType<JsonObject>().Select(e => ((string)e["name"]!, (double)e["x"]!))) is { } d
            ? (d.Main, d.Peaking ?? "") : ("D1", "D2");

    /// <summary>The parts of <paramref name="arr"/> as rectangles in the package frame (m): from each drain lead's inner end
    /// inward, Cmatch, Cshunt, then the dies, each as wide as the dies.</summary>
    private static JsonArray? Parts(Arrangement arr, JsonObject inside, Inputs inp, double mainMm, double peakMm)
    {
        var ends = (inside["innerEnds"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        var parts = new JsonArray();
        var drains = Drains(inside);
        foreach (var (path, lead, mm, dies) in new[] { ("main", drains.Main, mainMm, inp.MainDies), ("peaking", drains.Peaking, peakMm, inp.PeakDies) })
        {
            if (ends.FirstOrDefault(e => (string?)e["name"] == lead) is not { } end) return null;
            double x = (double)end["x"]!, y = (double)end["y"]!, sign = Math.Sign(y) is 0 ? 1 : Math.Sign(y);
            double width = PackagedPlacement.DiesWidth(mm, inp.DieMmPerMm, Math.Max(1, dies));
            double cursor = y - sign * ((double)end["height"]! / 2 + PartGap);
            // on the pad at the lead's place, where it is stepped or stops short of the lead
            if (PadEdge(inside, x - width / 2, x + width / 2, sign) is { } edge) cursor = sign * Math.Min(sign * cursor, sign * edge - PadEdgeGap);
            void Bar(string name, double depth)
            {
                parts.Add(new JsonObject { ["name"] = $"{path} {name}", ["x"] = x, ["y"] = cursor - sign * depth / 2, ["width"] = width, ["height"] = depth });
                cursor -= sign * (depth + PartGap);
            }
            if (arr == Arrangement.ShuntWiresAndCmatch) Bar("Cmatch", inp.CapDepth);
            if (arr != Arrangement.SeriesWires) Bar("Cshunt", inp.CapDepth);
            Bar("die", inp.DieDepth);
            if (inp.InPkg != "none") Bar("Cin", inp.InPkg == "IPD" || inp.InPkgPads == 2 ? Math.Max(IpdDepth, inp.CapDepth) : inp.CapDepth);   // on toward the gate lead
        }
        return parts;
    }

    private const double PadEdgeGap = 0.1e-3;   // the room check's own clearance

    /// <summary>How far toward the leads the pad reaches over the whole of <paramref name="x0"/>..<paramref name="x1"/>, or null.</summary>
    private static double? PadEdge(JsonObject inside, double x0, double x1, double sign)
    {
        var ring = (inside["attachShape"] as JsonArray ?? []).OfType<JsonArray>().Select(q => (X: (double)q[0]!, Y: (double)q[1]!)).ToList();
        if (ring.Count < 4) return null;
        double least = double.PositiveInfinity;
        foreach (double x in new[] { x0, (x0 + x1) / 2, x1 }.Concat(ring.Select(q => q.X).Where(q => q > x0 && q < x1).SelectMany(q => new[] { q - 1e-9, q + 1e-9 })))
        {
            double far = double.NegativeInfinity;
            for (int i = 0, j = ring.Count - 1; i < ring.Count; j = i++)
                if (ring[i].X > x != ring[j].X > x) far = Math.Max(far, sign * (ring[i].Y + (x - ring[i].X) * (ring[j].Y - ring[i].Y) / (ring[j].X - ring[i].X)));
            least = Math.Min(least, far);
        }
        return double.IsFinite(least) && least > 0 ? sign * least : null;
    }

    private const double IpdDepth = 1e-3;   // two bond pads, a gap and room for its inductor (assumed)

    /// <summary>The input match each device has in the package, sized to the gate wires Simulate wires drew where it has run.</summary>
    public static PackageInput?[] InputMatch(Inputs inp, Phase4 p4, JsonNode? state)
    {
        if (inp.InPkg == "none" || inp.Package.Trim().Length == 0) return [null, null];
        var per = inp.PerMm;
        return [.. new[] { ("main", p4.Design.Main.Mm), ("peaking", p4.Design.Peaking.Mm) }.Select(q =>
        {
            var row = inp.InParts.FirstOrDefault(r => r.Device == q.Item1);
            return PackageInput.Size(per.RinOhmMm / q.Item2, per.Cgs * q.Item2, inp.InPkgR, inp.InPkg == "IPD", inp.InPkgPads, p4.Design.Centre, WireL(p4, state, $"{q.Item1} gate"), row.C, row.L, row.CLead);
        })];
    }

    /// <summary>An array's inductance as Simulate wires found it, or null.</summary>
    private static double? WireL(Phase4 p, JsonNode? state, string array) =>
        state?["p4phys"] is JsonObject ph && (string?)ph["shape"] == Shape(p.Spec) && ph["names"] is JsonArray names && ph["L"] is JsonArray l
        && names.Select(x => (string?)x).ToList().IndexOf(array) is int i and >= 0 && (double)l[i]! > 0 ? (double)l[i]! : null;

    /// <summary>What the input match in the package does, a line a device.</summary>
    public static string InputMatchInfo(Inputs inp, Phase4 p4, JsonNode? state)
    {
        var m = InputMatch(inp, p4, state);
        if (m[0] is null) return inp.InPkg == "none" ? "" : "Needs a package type.";
        static string Z(Complex z) => Math.Abs(z.Imaginary) < 0.05 ? $"{F(z.Real, "0.0#")} Ω" : $"{F(z.Real, "0.0#")} {(z.Imaginary < 0 ? "−" : "+")} j{F(Math.Abs(z.Imaginary), "0.0")} Ω";
        var lines = new List<string>();
        foreach (var (name, q) in new[] { ("Main", m[0]!), ("Peaking", m[1]!) })
        {
            bool sized = WireL(p4, state, $"{name.ToLowerInvariant()} gate") is not null;
            lines.Add($"{name}: gate {Z(q.Gate)} to {Z(q.At)}. Gate wires {F(q.WireL * 1e9, "0.00")} nH{(sized ? "" : " wanted")}, C {F(q.CGate * 1e12, "0.#")} pF"
                + (q.HasSeries ? $", L {F(q.Lser * 1e9, "0.00")} nH, C at lead {F(q.CLead * 1e12, "0.#")} pF." : "."));
        }
        if (WireL(p4, state, "main gate") is null) lines.Add("Press Simulate wires to size the gate wires.");
        return string.Join("\n", lines);
    }

    /// <summary>What packaged Place writes from (DOH-12): the package's frame and the die plan's bars for the picked
    /// arrangement, as the room check takes them. Null without a package type, or when the host gave no inside.</summary>
    public static (PackageFrame Frame, List<PartRect> Parts, string? Misfit)? PackagedPlan(Inputs inp, Heavy h, JsonNode? id)
    {
        Package(inp, h, id);
        if (_pkg?.Inside is not { } inside || _pkg.Leads.Count == 0) return null;
        double mainMm = h.First.MainMm, peakMm = Architecture.AlphaOf(inp.Architecture) * mainMm;
        var arr = ArrOf(inp.Arrangement);
        if (Parts(arr, inside, inp, mainMm, peakMm) is not { } parts) return null;
        var ends = (inside["innerEnds"] as JsonArray ?? []).OfType<JsonObject>().ToDictionary(e => (string)e["name"]!,
            e => ((double)e["x"]!, (double)e["y"]!, (double)e["width"]!, (double)e["height"]!));
        var frame = new PackageFrame(_pkg.Type, _pkg.Leads, _pkg.Pad, ends, (double?)inside["leadTop"] ?? 0.5e-3, _pkg.Lands) { Roles = _pkg.Roles, Laminate = _pkg.Laminate is not null };
        var rects = parts.OfType<JsonObject>().Select(o => new PartRect((string)o["name"]!, (double)o["x"]!, (double)o["y"]!,
            (double)o["width"]!, (double)o["height"]!)).ToList();
        return (frame, rects, _pkg.Misfit.GetValueOrDefault(arr));
    }

    /// <summary>What packaged Place writes for <paramref name="spec"/>: the design's wires and die technology. <paramref name="staging"/>, when it is
    /// given, gets the plain die's technology.</summary>
    public static PackagedSpec Packaged(Inputs inp, Phase4 p4, JsonNode? state, (PackageFrame Frame, List<PartRect> Parts, string? Misfit) plan, PlaceSpec spec, string? staging = null)
    {
        var die = DieTechnology.Of(inp, staging);
        string? artwork = _pkg?.Laminate is { } lam ? Laminate.Artwork(inp, plan.Parts, lam) : null;
        return new PackagedSpec
        {
            Artwork = artwork, ChipSize = inp.Smt == "none" ? null : inp.Smt, LineLength = plan.Frame.Laminate ? 1e-3 : 2.54e-3, LineWidth = plan.Frame.Laminate ? Laminate.LineWidth(inp) : 0.2e-3,
            Place = spec, Package = plan.Frame, Parts = plan.Parts, Loops = Loops(p4, state), Layers = die.Layers, DieTop = die.Top, PortKind = inp.PortKind, BiasLeads = inp.BiasLeads,
            Wires = inp.Wires.Select(w => (w.Array, w.Count, w.Mil)).Concat(inp.InParts.Select(r => ($"{r.Device} gate", r.Count, r.Mil)))
                .GroupBy(w => w.Item1).ToDictionary(g => g.Key, g => (g.First().Item2, g.First().Item3 * 25.4e-6)),
            InputMatch = InputMatch(inp, p4, state),
        };
    }

    private static string Shape(OutputSpec s) => string.Join("|", OutputOptimizer.Names(s));

    public static Phase4 Compute(Inputs inp, Heavy h, JsonNode? state)
    {
        var (spec, room, lead) = Spec(inp, h);
        string shape = Shape(spec), source;
        double[] x;
        if (state?["p4"] is JsonObject p4 && (string?)p4["shape"] == shape && p4["x"] is JsonArray xa)
        {
            x = [.. xa.Select(n => (double)n!)];
            source = $"optimized, {(string?)p4["arr"]}: starts {(string?)p4["spread"]}";
        }
        else
        {
            // a quick start until Optimize is pressed; locked values (Cshunt, bias lengths) apply without a new search
            if (_quickKey != shape + inp.HeavyKey() || _quickX is null)
            {
                Designer.Say("Finding a first output network");
                _quickX = OutputOptimizer.Evolve(spec with { MaxRfShare = 0, GainSpreadDb = 0, AmPmDeg = 0, CdsSpread = 0 }, 30, 100, 0);
                _quickKey = shape + inp.HeavyKey();
            }
            x = _quickX;
            source = state?["p4"] is JsonObject ? "quick start: the setup changed, Optimize again" : "quick start, not optimized";
        }
        var d = OutputOptimizer.Build(spec, x);
        var fs = inp.BandRanges.SelectMany(b => Evaluator.Linspace(b.Low, b.High, 5)).ToArray();
        var (worst, pk, _, g) = OutputOptimizer.Judge(d, fs, true);
        double target = d.SpecifiedPeak / TwoWay.Lambda(inp.OboDb), avg = double.PositiveInfinity;
        var signal = inp.Distribution;
        for (int fi = 0; fi < g.Nf; fi++) avg = Math.Min(avg, g.AverageEfficiency(fi, target, signal).Efficiency);
        var currents = WireHeat.Currents(d, g, signal, target);
        var bb = new[] { d.Main, d.Peaking }.Select(p =>
        {
            double ish = currents.FirstOrDefault(c => c.Array == $"{p.Name} shunt")?.AverageRf ?? 0;
            return Baseband.Report(p, d.Centre, 1e6, Math.Max(1.3e9, 2.5 * Spacing(inp)), 6000, 1.0, 0, ish, target, avg);
        }).ToArray();
        var sl = new[] { d.Main, d.Peaking }.Select(p => p.ShuntInductance(d.Centre, d.Centre)).ToArray();
        var notes = new List<string>();
        if (d.Main.Bias.RfCapWarning(d.Centre, spec.Low, spec.High) is { } w) notes.Add(w);
        var res = new Phase4(spec, d, g, source, worst, pk, avg, bb, sl, currents, Spacing(inp), notes, room, lead);
        return WithPhysical(res, state) is { } phys ? res with { PhysicalAvg = WorstAverage(inp, phys) } : res;
    }

    /// <summary>The buttons: Optimize the picked arrangement; Compare runs every arrangement the room allows.</summary>
    public static JsonObject? Act(string action, Inputs inp, Heavy h, JsonArray messages)
    {
        if (action is not ("optimize" or "compareArr")) return null;
        var kept = new JsonObject();
        var picked = Spec(inp, h);
        if (action == "optimize")
        {
            const string what = "Optimizing wires, capacitors and board lines over the band";
            Designer.Say(what, 0);
            var r = OutputOptimizer.Search(picked.Spec, inp.Starts, 60, 300, progress: f => Designer.Say(what, f));
            kept["p4"] = new JsonObject
            {
                ["shape"] = Shape(picked.Spec), ["x"] = new JsonArray([.. r.Best.X.Select(v => (JsonNode)JsonValue.Create(v))]),
                ["spread"] = r.Spread, ["arr"] = inp.Arrangement,
            };
            messages.Add(Designer.Msg("info", $"Searched {inp.Starts} starts: worst η {F(100 * r.Best.WorstEfficiency, "0")} %, {r.Succeeded} within a point."));
            return kept;
        }
        var rows = new JsonArray();
        double mine = double.NaN, bestOther = double.NegativeInfinity; string bestName = "";
        foreach (var name in ArrNames)
        {
            var (spec, room, _) = Spec(inp, h, name);
            if (room is not null) { rows.Add(new JsonArray(Inputs.Shown(name), "—", "—", "—", "—", room)); continue; }
            string what = $"Optimizing with {name} ({Array.IndexOf(ArrNames, name) + 1} of {ArrNames.Length})";
            Designer.Say(what, 0);
            var r = OutputOptimizer.Search(spec, inp.Starts, 60, 300, progress: f => Designer.Say(what, f));
            var b = r.Best;
            rows.Add(new JsonArray(Inputs.Shown(name), F(100 * b.WorstEfficiency, "0"), F(b.WorstPeakDb, "0.0"), F(100 * b.AverageEfficiency, "0"),
                $"{r.Succeeded} of {r.Starts.Count}", r.Spread));
            if (name == inp.Arrangement) mine = b.WorstEfficiency;
            else if (b.WorstEfficiency > bestOther) { bestOther = b.WorstEfficiency; bestName = Inputs.Shown(name); }
        }
        kept["p4arr"] = rows;
        if (double.IsFinite(mine) && bestOther > mine + 0.02)
            kept["p4arrNote"] = $"{bestName} would give {F(100 * (bestOther - mine), "0")} points more at {F(inp.OboDb, "0.#")} dB.";
        else kept["p4arrNote"] = "";
        return kept;
    }

    public static void Readouts(Inputs inp, Phase4 p, JsonNode? state, JsonObject r)
    {
        var d = p.Design;
        var paths = new[] { d.Main, d.Peaking };
        var off = paths.Where(q => q.HasShunt && !q.Decoupling.On).Select(q => q.Name).ToList();
        if (off.Count > 0)
        {
            var b = p.Baseband[paths[0].Decoupling.On ? 1 : 0];
            if (b.Peaks.FirstOrDefault() is { } first)
                p.Notes.Add($"{string.Join(", ", off)}: with a shunt L and no baseband network, the blocking capacitor and the bias lines resonate at {Designer.Fq(first.Frequency)}.");
        }
        if (state?["p4arrNote"] is JsonValue an && ((string?)an ?? "").Length > 0) p.Notes.Add((string)an!);
        var info = new List<string> { p.Source, p.LeadSource };
        if (p.RoomProblem is { } room) info.Add(char.ToUpperInvariant(room[0]) + room[1..]);
        if (inp.BbMainMode == "by package" || inp.BbPeakMode == "by package")
            info.Add(inp.Package.Trim().Length == 0 ? "Baseband net: on, no package named"
                : $"Baseband net by package: {(_pkg?.Video ?? true ? "on, video leads" : "off, no video leads")}");
        foreach (var (path, (tot, res)) in new[] { ("Main", p.ShuntL[0]), ("Peaking", p.ShuntL[1]) })
            info.Add(double.IsFinite(tot) && tot < 1e3 * res ? $"{path}: shunt L {F(tot * 1e9, "0.00")} nH, resonant {F(res * 1e9, "0.00")} nH (×{F(tot / res, "0.00")})" : $"{path}: no shunt L");
        var n = d.NodeLoad(d.Centre);
        info.Add($"Node {Designer.Z(n)} Ω at {Designer.Fq(d.Centre)}");
        if (inp.BiasCL <= 0 && inp.BiasLines > 0) info.Add($"RF cap {F(inp.BiasC * 1e12, "0.#")} pF needs {F(Decoupling.SelfLFromResonance(inp.BiasC, d.Centre) * 1e9, "0.000")} nH");
        if (p.PhysicalAvg is not null) info.Add($"Wires simulated: dies and capacitors {F(inp.DieThick * 1e3, "0.##")} mm high, loops {F(Loop * 1e3, "0.#")} mm, assumed");
        info.AddRange(p.Notes);
        r["netInfo"] = string.Join("\n", info);

        if (state?["p4arr"] is JsonArray rows)
            r["arrTable"] = new JsonObject
            {
                ["columns"] = Designer.Strings(["Arrangement", $"η@{F(inp.OboDb, "0.#")} dB %", "Peak dB", "Avg η %", "Succeeded", "Starts"]),
                ["units"] = Designer.Strings(["", "", "", "", "", ""]), ["rows"] = rows.DeepClone(),
            };
        else r["arrTable"] = Designer.Table(["Arrangement", "η %", "Peak dB", "Avg η %", "Succeeded", "Starts"], ["", "", "", "", "", ""], []);

        var bbRows = new List<string[]>();
        for (int k = 0; k < 2; k++)
        {
            var b = p.Baseband[k]; var path = paths[k];
            bool on = path.HasShunt && path.Decoupling.On;
            string upTo = double.IsInfinity(b.BelowLimitUpTo) ? "all" : F(b.BelowLimitUpTo / 1e6, "0");
            bool short_ = b.BelowLimitUpTo < p.SpacingHz;
            bbRows.Add([path.Name, upTo + (short_ ? (on ? " ✗" : " (note)") : " ✓"), b.FirstAboveLimit is { } f ? $"{Designer.Fq(f.Frequency)}, {F(f.Ohms, "0.#")} Ω" : "none",
                on ? F(100 * b.RfShare, "0") + (100 * b.RfShare > inp.RfLimit ? " ✗" : "") : "—", on ? F(b.CostPoints, "0.0") : "—"]);
        }
        r["bbTable"] = Designer.Table(["Device", $"< 1 Ω to (MHz), need {F(p.SpacingHz / 1e6, "0")}", "First peak", "RF in 10 nF branch %", "Costs (points)"], ["", "", "", "", ""], [.. bbRows]);
    }

    /// <summary>What stands for a temperature nothing could work out: no host answered.</summary>
    public const string NoHost = "no host";

    /// <summary>Wire arrays and the drain feed at average power (or CW at peak), through the temperature host call.</summary>
    public static JsonObject Heat(Inputs inp, Phase4 p, JsonNode? id, List<string> worst)
    {
        bool cw = inp.TempAt == "CW peak";
        var wires = new JsonArray();
        var rows = new List<(string Name, int Count, double Mil, double Mm, ArrayCurrent C, bool Shunt)>();
        foreach (var (array, count, mil, mm) in inp.Wires)
        {
            var c = p.Currents.FirstOrDefault(q => q.Array == array);
            if (c is null) continue;
            bool shunt = array.EndsWith("shunt", StringComparison.Ordinal);
            rows.Add((array, count, mil, mm, c, shunt));
            foreach (int n in new[] { count, (int)Math.Ceiling(count * 1.5), 2 * count })
                wires.Add(new JsonObject
                {
                    ["name"] = $"{array}#{n}", ["diameter"] = mil * 25.4e-6, ["length"] = mm * 1e-3, ["count"] = (double)n, ["material"] = "Gold",
                    ["startC"] = 150.0, ["endC"] = 110.0, ["dc"] = cw ? c.PeakDc : c.AverageDc,
                    ["rf"] = new JsonArray(new JsonObject { ["freq"] = c.Frequency, ["peak"] = cw ? c.PeakRf : c.AverageRf }),
                });
        }
        // the drain feed: its DC, and the RF where the shorted line carries most, V/(Z0 sin θ), per line
        var traces = new JsonArray();
        int lines = Math.Max(1, inp.BiasLines);
        foreach (var (path, k, deg) in new[] { ("main", 0, inp.BiasMain), ("peaking", 1, inp.BiasPeak) })
        {
            var series = p.Currents.FirstOrDefault(q => q.Array == $"{path} series");
            if (series is null || inp.BiasLines == 0) continue;
            double v = p.Grid.Voltage[p.Grid.Index(p.Grid.Nf / 2, p.Grid.Nx - 1) * p.Grid.Nd + k].Magnitude;
            double rf = v / (inp.BiasZ * Math.Max(Math.Sin(deg * Math.PI / 180), 0.2)) * (cw ? 1 : series.AverageRf / Math.Max(series.PeakRf, 1e-12));
            traces.Add(new JsonObject
            {
                ["name"] = $"{path} feed", ["width"] = inp.FeedW, ["k"] = 0.6, ["baseC"] = 85.0,
                ["substrate"] = new JsonObject { ["h"] = 0.5e-3, ["t"] = 35e-6, ["er"] = 3.5, ["sigma"] = 5.8e7 },
                ["dc"] = (cw ? series.PeakDc : series.AverageDc) / lines,
                ["rf"] = new JsonArray(new JsonObject { ["freq"] = p.Design.Centre, ["peak"] = rf }),
            });
        }
        string key = wires.ToJsonString() + traces.ToJsonString();
        JsonObject? reply = _heatKey == key ? _heatReply : null;
        if (reply is null)
        try { reply = Designer.Host?.Invoke(id, new JsonObject { ["call"] = "temperature", ["wires"] = wires, ["traces"] = traces }); }
        catch (InvalidOperationException) { }
        if (reply is not null) { _heatKey = key; _heatReply = reply; }
        double? T(string name, string list) => reply?[list] is JsonArray a
            ? a.OfType<JsonObject>().FirstOrDefault(o => (string?)o["name"] == name)?["tempC"] is JsonValue t && t.TryGetValue<double>(out double v) ? v : null
            : null;
        string Hot(double? t) => t is { } v ? $"{F(v, "0")} °C" : reply is null ? NoHost : "runaway";
        string Cell(double? t, double limit) => t is { } v ? F(v, "0") + (v > limit ? " ✗" : "") : reply is null ? NoHost : "runaway ✗";
        var outRows = new List<string[]>();
        foreach (var w in rows)
        {
            double? t = T($"{w.Name}#{w.Count}", "wires");
            string cure = "";
            if (t is null or > 0 && (t ?? double.PositiveInfinity) > inp.WireLimit)
            {
                int? ok = new[] { (int)Math.Ceiling(w.Count * 1.5), 2 * w.Count }.Cast<int?>().FirstOrDefault(n => T($"{w.Name}#{n}", "wires") is { } v && v <= inp.WireLimit);
                cure = ok is { } m ? $"{m} wires" : w.Shunt ? "thicker or more wires" : "more, thicker or shorter wires";
                worst.Add($"{w.Name} {Hot(t)}");
            }
            outRows.Add([w.Name, $"{w.Count} × {F(w.Mil, "0.#")} mil × {F(w.Mm, "0.#")} mm", F(cw ? w.C.PeakRf : w.C.AverageRf, "0.0"), F(cw ? w.C.PeakDc : w.C.AverageDc, "0.0"), Cell(t, inp.WireLimit), cure]);
        }
        foreach (var tr in traces.OfType<JsonObject>())
        {
            string name = (string)tr["name"]!;
            double? t = T(name, "traces");
            double limit = 85 + inp.TraceRise;
            if ((t ?? double.PositiveInfinity) > limit) worst.Add($"{name} {Hot(t)}");
            outRows.Add([name, $"{lines} × {F(inp.FeedW * 1e3, "0.##")} mm", F((double)tr["rf"]![0]!["peak"]!, "0.0"), F((double)tr["dc"]!, "0.0"), Cell(t, limit),
                (t ?? double.PositiveInfinity) > limit ? "wider trace, or a feed in parallel" : ""]);
        }
        return Designer.Table(["Array", "Is", cw ? "RF A, CW peak" : "RF A, average", "DC A", "°C", "Cure"], ["", "", "", "", "", ""], [.. outRows]);
    }

    /// <summary>Second and third harmonic impedance at each current generator, from the network alone, at the band's edges
    /// and centre (§8.4, phase 4), and what the second costs by the HB table (<see cref="DrainHarmonics"/>). A note only
    /// where it costs a point or more.</summary>
    public static JsonObject Harmonics(Phase4 p)
    {
        var d = p.Design;
        var net = d.Network();
        double[] ropt = [d.Vdd / d.MainPeakCurrent, (d.PeakingVdd ?? d.Vdd) / d.PeakingPeakCurrent];
        var rows = new List<string[]>();
        var worst = new (double Points, double F)[] { (0, 0), (0, 0) };
        foreach (double f in new[] { p.Spec.Low, d.Centre, p.Spec.High })
            foreach (int n in new[] { 2, 3 })
            {
                var pt = net.At(n * f);
                string cost = "";
                if (n == 2)
                {
                    double[] c = [DrainHarmonics.Cost(pt.Z[0, 0], ropt[0]), DrainHarmonics.Cost(pt.Z[1, 1], ropt[1])];
                    double[] over = [DrainHarmonics.CostOverCds(pt.Z[0, 0], ropt[0], d.Main.Cds, 2 * f), DrainHarmonics.CostOverCds(pt.Z[1, 1], ropt[1], d.Peaking.Cds, 2 * f)];
                    for (int k = 0; k < 2; k++) if (over[k] > worst[k].Points) worst[k] = (over[k], f);
                    cost = $"{F(c[0], "0")} / {F(c[1], "0")}";
                }
                rows.Add([$"{Designer.Fq(f)} × {n}", Designer.Z(pt.Z[0, 0]), Designer.Z(pt.Z[1, 1]), cost]);
            }
        foreach (var (name, k) in new[] { ("Main", 0), ("Peaking", 1) })
            if (worst[k].Points >= 1)
                p.Notes.Add($"{name}, 2nd harmonic, the network costs about {F(worst[k].Points, "0")} point{(Math.Round(worst[k].Points) == 1 ? "" : "s")} more than Cds alone at {Designer.Fq(worst[k].F)}.");
        return Designer.Table(["At", "Main Ω", "Peaking Ω", "2nd, pts"], ["", "", "", ""], [.. rows]);
    }

    // ── R-doh10-8: the wires made physical (§8.3) ─────────────────────────────────

    private const double Loop = 0.3e-3, PadIn = 0.14e-3, PadMargin = 0.1e-3;   // assumed, said on screen
    private static readonly string[] PhysArrays = ["main series", "main shunt", "peaking series", "peaking shunt"];

    /// <summary>
    /// Make physical, then simulate (one button): every wire array of both paths as ONE wBond, so the coupling between the
    /// main's and the peaking device's wires, and between series and shunt wires, is kept. The geometry is the room
    /// check's: wires from each die's drain edge to its lead's inner end and to its Cshunt bar. circuitRF's S-parameter run
    /// of that wBond (the simulate host call; its field solve is the wBond's own) gives each array's inductance and the
    /// coupling between them. The evaluator then takes the self values; coupling between the paths is shown, not evaluated.
    /// </summary>
    public static JsonObject? Physical(Inputs inp, Heavy h, JsonNode? id, JsonNode? state, JsonArray messages)
    {
        if (Designer.Host is null || Designer.Staging is null) { messages.Add(Designer.Msg("error", "Simulate wires runs inside circuitRF.")); return null; }
        if (_pkg?.Inside is not { } inside) { messages.Add(Designer.Msg("error", "Simulate wires needs a package type.")); return null; }
        string staging = Designer.Staging, pkgType = _pkg.Type;
        var arr = ArrOf(inp.Arrangement);
        double mainMm = h.First.MainMm, peakMm = Architecture.AlphaOf(inp.Architecture) * mainMm;
        if (Parts(arr, inside, inp, mainMm, peakMm) is not { } parts) { messages.Add(Designer.Msg("error", $"{pkgType}: fewer than two drain leads.")); return null; }
        var rect = parts.OfType<JsonObject>().ToDictionary(o => (string)o["name"]!, o => o);
        var ends = (inside["innerEnds"] as JsonArray ?? []).OfType<JsonObject>().ToDictionary(e => (string)e["name"]!, e => e);
        double leadTop = (double?)inside["leadTop"] ?? 0.5e-3;
        long Nm(double m) => (long)Math.Round(m * 1e9);
        JsonArray Pt(double x, double y, double z) => new(Nm(x), Nm(y), Nm(z));
        var p4 = Compute(inp, h, state);
        var fs = new[] { p4.Spec.Low, p4.Design.Centre, p4.Spec.High };
        // the old values: the network's own, for an array of that path; the input match's, for its gate wires
        var gates = InputMatch(inp, p4, null);
        var drains = Drains(inside);
        double Old(string name) => name switch
        {
            "main series" => p4.Design.Main.SeriesL, "main shunt" => p4.Design.Main.ShuntL,
            "peaking series" => p4.Design.Peaking.SeriesL, "peaking shunt" => p4.Design.Peaking.ShuntL,
            "main gate" => gates[0]!.Wanted, _ => gates[1]!.Wanted,
        };
        var names = new List<string>();
        var lengths = new List<double>();
        JsonArray Build(IReadOnlyList<double> loops)
        {
            var arrays = new JsonArray();
            names.Clear(); lengths.Clear();
            foreach (var (path, lead) in new[] { ("main", drains.Main), ("peaking", drains.Peaking) })
            {
                var die = rect[$"{path} die"];
                double x0 = (double)die["x"]!, w = (double)die["width"]!, sign = Math.Sign((double)ends[lead]["y"]!);
                double y0 = (double)die["y"]! + sign * ((double)die["height"]! / 2 - PadIn);
                int Count(string kind) => inp.Wires.FirstOrDefault(r => r.Array == $"{path} {kind}").Count;
                bool hasShunt = rect.ContainsKey($"{path} Cshunt");
                var share = PackagedPlacement.Share(Math.Max(1, Count("series")), hasShunt ? Math.Max(1, Count("shunt")) : 0);
                foreach (var (kind, y1, z1, at) in new[] { ("series", (double)ends[lead]["y"]!, leadTop, share.Series),
                                                              ("shunt", rect.TryGetValue($"{path} Cshunt", out var cs) ? (double)cs["y"]! : double.NaN, inp.DieThick, share.Shunt) })
                {
                    if (double.IsNaN(y1)) continue;
                    var row = inp.Wires.FirstOrDefault(r => r.Array == $"{path} {kind}");
                    if (row.Count < 1) continue;
                    Add(kind, row.Count, row.Mil, y0, y1, z1, at);
                }
                if (rect.TryGetValue($"{path} Cin", out var ci) && inp.InParts.FirstOrDefault(r => r.Device == path) is { Count: > 0 } g)
                {
                    double foot = inp.InPkgPads == 2 ? PackagedPlacement.PadCentre((double)ci["height"]!) : (double)ci["height"]! / 5;
                    Add("gate", g.Count, g.Mil, (double)die["y"]! - sign * ((double)die["height"]! / 2 - PadIn), (double)ci["y"]! + sign * foot, inp.DieThick, PackagedPlacement.Share(g.Count, 0).Series);
                }

                void Add(string kind, int count, double mil, double y0, double y1, double z1, double[] at)
                {
                    double zt = Math.Max(inp.DieThick, z1) + (loops.Count > names.Count ? loops[names.Count] : Loop), dy = y1 - y0;
                    var wires = new JsonArray();
                    for (int i = 0; i < count; i++)
                    {
                        double x = x0 + (at[i] - 0.5) * (w - 2 * PadMargin);
                        double d = mil * 25.4e-6;
                        wires.Add(new JsonObject
                        {
                            ["DiameterNm"] = Nm(d), ["Material"] = "Gold", ["FootLengthNm"] = Nm(2 * d),
                            ["Points"] = new JsonArray(Pt(x, y0, inp.DieThick), Pt(x, y0 + dy / 4, zt), Pt(x, y0 + 3 * dy / 4, zt), Pt(x, y1, z1)),
                        });
                    }
                    arrays.Add(new JsonObject { ["Name"] = $"{path} {kind}", ["Wires"] = wires });
                    names.Add($"{path} {kind}");
                    lengths.Add(Math.Abs(dy) + 2 * (zt - inp.DieThick));
                }
            }
            return arrays;
        }
        string stem = "doherty-wires";
        int mid = 1;
        double w0 = 2 * Math.PI * fs[mid];
        // one coupled solve of the whole segment: each array's self L, and Z for the coupling
        int solves = 0;
        (double[] L, Complex[,] Z)? Solve(IReadOnlyList<double> loops)
        {
            Designer.Say($"Simulating the bond wires, sizing their loops (pass {++solves})");
            var arrays = Build(loops);
            int n = names.Count;
            File.WriteAllText(Path.Combine(staging, stem + ".wBond"), new JsonObject
            {
                ["FormatVersion"] = 1, ["GroundPlaneEnabled"] = true, ["IncludeCapacitance"] = false, ["OvermoldEr"] = 1,
                ["ReadoutFrequencyGHz"] = p4.Design.Centre / 1e9, ["OperatingTempC"] = 20, ["Arrays"] = arrays,
            }.ToJsonString());
            var cnl = new System.Text.StringBuilder($"; {pkgType}: every wire array of both paths, one segment (Doherty Designer, Simulate wires)\n");
            for (int k = 0; k < n; k++) cnl.Append(CultureInfo.InvariantCulture, $"Term:T{k + 1} a{k + 1} 0 Num={k + 1} Z=50\n");
            cnl.Append("wBond:WB1");
            for (int k = 0; k < n; k++) cnl.Append(CultureInfo.InvariantCulture, $" a{k + 1} 0");
            cnl.Append(CultureInfo.InvariantCulture, $" File=\"{stem}.wBond\"\nanalysis SP1 type=sparam start={F(fs[0], "R")} stop={F(fs[2], "R")} npts=3\n");
            File.WriteAllText(Path.Combine(staging, stem + ".cnl"), cnl.ToString());
            var reply = Designer.Host!(id, new JsonObject { ["call"] = "simulate", ["cnl"] = stem + ".cnl" });
            if ((string?)reply["result"] is not { } result) { messages.Add(Designer.Msg("error", $"Simulate: {(string?)reply["error"] ?? "no result"}")); return null; }
            var npy = new Npy(Path.IsPathRooted(result) ? result : Path.Combine(staging, result));
            var z = ZFromS(npy.Complexes("S").Skip(mid * n * n).Take(n * n).ToArray(), n, 50);
            return ([.. Enumerable.Range(0, n).Select(k => z[k, k].Imaginary / w0)], z);
        }
        // Make physical: each array's loop height is sized to the network's inductance, within 0.1 to 2 mm, by a secant on
        // the coupled solve. An array that cannot reach it stays at the nearest end and says so.
        const double LoopMin = 0.1e-3, LoopMax = 2e-3;
        Build([]);
        var target = names.Select(Old).ToArray();
        var hk = Enumerable.Repeat(Loop, names.Count).ToArray();
        if (Solve(hk) is not { } sol) return null;
        var hPrev = hk.Select(v => v * 2).ToArray();
        if (Solve(hPrev) is not { } solPrev) return null;
        (sol, solPrev) = (solPrev, sol); (hk, hPrev) = (hPrev, hk);   // the files on disk are the last solve's
        for (int it = 0; it < 6 && Enumerable.Range(0, hk.Length).Any(k => Math.Abs(sol.L[k] / target[k] - 1) > 0.03 && hk[k] is > LoopMin and < LoopMax); it++)
        {
            var next = new double[hk.Length];
            for (int k = 0; k < hk.Length; k++)
            {
                double slope = (sol.L[k] - solPrev.L[k]) / (hk[k] - hPrev[k]);
                next[k] = Math.Clamp(slope > 0 ? hk[k] + (target[k] - sol.L[k]) / slope : hk[k], LoopMin, LoopMax);
            }
            hPrev = hk; solPrev = sol; hk = next;
            if (Solve(hk) is not { } s2) return null;
            sol = s2;
        }
        int n = names.Count;
        var l = sol.L; var z = sol.Z;
        var rows = new JsonArray();
        for (int k = 0; k < n; k++)
        {
            int j = Enumerable.Range(0, n).Where(q => q != k).OrderByDescending(q => Math.Abs(z[k, q].Imaginary / Math.Sqrt(l[k] * l[q]))).DefaultIfEmpty(-1).First();
            double kk = j < 0 ? 0 : z[k, j].Imaginary / w0 / Math.Sqrt(l[k] * l[j]);
            bool off = Math.Abs(l[k] / target[k] - 1) > 0.1;
            rows.Add(new JsonArray(names[k], F(lengths[k] * 1e3, "0.00"), F(hk[k] * 1e3, "0.00"), F(target[k] * 1e9, "0.000"), F(l[k] * 1e9, "0.000") + (off ? " ✗" : ""),
                j < 0 ? "—" : $"{F(kk, "0.00")} to {names[j]}"));
            if (off) messages.Add(Designer.Msg("warning", $"{names[k]}: {F(l[k] * 1e9, "0.00")} nH at a {F(hk[k] * 1e3, "0.0")} mm loop, network wants {F(target[k] * 1e9, "0.00")} nH: " +
                (l[k] > target[k] ? "more or shorter wires" : names[k].EndsWith("shunt", StringComparison.Ordinal) ? "fewer wires, or the blocking capacitor further" : "fewer or longer wires") + "."));
        }
        messages.Add(Designer.Msg("info", $"Wires made physical: one wBond of {n} arrays, {pkgType}."));
        return new JsonObject
        {
            ["p4phys"] = new JsonObject
            {
                ["shape"] = Shape(p4.Spec), ["names"] = Designer.Strings(names), ["L"] = new JsonArray([.. l.Select(v => (JsonNode)JsonValue.Create(v))]),
                ["rows"] = rows, ["files"] = $"{stem}.wBond, {stem}.cnl in the staging folder",
            },
        };
    }

    /// <summary>The design with the physical wires' self inductances in place of the network's, or null when there are none
    /// for this shape.</summary>
    public static OutputDesign? WithPhysical(Phase4 p, JsonNode? state)
    {
        if (state?["p4phys"] is not JsonObject ph || (string?)ph["shape"] != Shape(p.Spec)) return null;
        var names = (ph["names"] as JsonArray ?? []).Select(x => (string?)x).ToList();
        var l = (ph["L"] as JsonArray ?? []).Select(x => (double)x!).ToList();
        double Get(string name, double old) => names.IndexOf(name) is int i and >= 0 ? l[i] : old;
        var d = p.Design;
        return d with
        {
            Main = d.Main with { SeriesL = Get("main series", d.Main.SeriesL), ShuntL = Get("main shunt", d.Main.ShuntL) },
            Peaking = d.Peaking with { SeriesL = Get("peaking series", d.Peaking.SeriesL), ShuntL = Get("peaking shunt", d.Peaking.ShuntL) },
        };
    }

    /// <summary>Average efficiency, worst in band, of <paramref name="d"/>: the ledger's measure.</summary>
    public static double WorstAverage(Inputs inp, OutputDesign d)
    {
        var fs = inp.BandRanges.SelectMany(b => Evaluator.Linspace(b.Low, b.High, 5)).ToArray();
        var (_, _, _, g) = OutputOptimizer.Judge(d, fs, true);
        double target = d.SpecifiedPeak / TwoWay.Lambda(inp.OboDb), avg = double.PositiveInfinity;
        for (int fi = 0; fi < g.Nf; fi++) avg = Math.Min(avg, g.AverageEfficiency(fi, target, inp.Distribution).Efficiency);
        return avg;
    }

    /// <summary>Make physical's loop height for each array of this shape (m), which packaged Place draws the wires with
    /// (DOH-13); empty when it has not run.</summary>
    public static Dictionary<string, double> Loops(Phase4 p, JsonNode? state)
    {
        var d = new Dictionary<string, double>();
        if (state?["p4phys"] is JsonObject ph && (string?)ph["shape"] == Shape(p.Spec) && ph["rows"] is JsonArray r)
            foreach (var row in r.OfType<JsonArray>())
                if ((string?)row[0] is { } name && double.TryParse((string?)row[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double mm)) d[name] = mm * 1e-3;
        return d;
    }

    /// <summary>The physical wires' table: old and new inductance and the strongest coupling of each array.</summary>
    public static JsonObject PhysTable(JsonNode? state, Phase4 p)
    {
        var rows = new List<string[]>();
        if (state?["p4phys"] is JsonObject ph && (string?)ph["shape"] == Shape(p.Spec) && ph["rows"] is JsonArray r)
            rows.AddRange(r.OfType<JsonArray>().Select(a => a.Select(x => (string?)x ?? "").ToArray()));
        return Designer.Table(["Array", "Length mm", "Loop mm", "Network nH", "wBond nH", "Strongest k"], ["", "", "", "", "", ""], [.. rows]);
    }

    private static Complex[,] ZFromS(Complex[] s, int n, double z0)
    {
        // Z = z0 (I + S)(I − S)⁻¹, by Gauss-Jordan on (I − S)ᵀ: Zᵀ = (I − S)⁻ᵀ (I + S)ᵀ z0
        var a = new Complex[n, 2 * n];
        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++)
            {
                a[i, j] = (i == j ? 1 : 0) - s[j * n + i];
                a[i, n + j] = ((i == j ? 1 : 0) + s[j * n + i]) * z0;
            }
        for (int c = 0; c < n; c++)
        {
            int piv = Enumerable.Range(c, n - c).OrderByDescending(r => a[r, c].Magnitude).First();
            for (int j = 0; j < 2 * n; j++) (a[c, j], a[piv, j]) = (a[piv, j], a[c, j]);
            var d = a[c, c];
            for (int j = 0; j < 2 * n; j++) a[c, j] /= d;
            for (int r = 0; r < n; r++)
                if (r != c && a[r, c] != Complex.Zero)
                {
                    var m = a[r, c];
                    for (int j = 0; j < 2 * n; j++) a[r, j] -= m * a[c, j];
                }
        }
        var z = new Complex[n, n];
        for (int i = 0; i < n; i++) for (int j = 0; j < n; j++) z[j, i] = a[i, n + j];
        return z;
    }

    public static void Views(Inputs inp, Heavy h, Phase4 p, JsonObject views, List<double> payload)
    {
        var fs = p.Baseband[0].Frequencies;
        var d = new PlotData(payload).Axis("freq", "Hz", fs)
            .Real("Main", ["freq"], p.Baseband[0].Ohms, "Ω").Real("Peaking", ["freq"], p.Baseband[1].Ohms, "Ω");
        var markers = new JsonArray();
        foreach (var (name, b) in new[] { ("Main", p.Baseband[0]), ("Peaking", p.Baseband[1]) })
            foreach (var pk in b.Peaks.Where(q => q.Ohms > 1).Take(3)) markers.Add(new JsonObject { ["trace"] = name, ["x"] = pk.Frequency });
        views["baseband"] = d.View(new JsonObject
        {
            ["title"] = "|Z| at the generators; marked: resonances", ["x"] = new JsonObject { ["label"] = "Frequency" }, ["freqUnit"] = Designer.FrequencyUnit,
            ["y"] = new JsonObject { ["label"] = "|Z| (dB re 1 Ω)", ["min"] = -40, ["max"] = 60 },
            ["traces"] = new JsonArray(new JsonObject { ["cube"] = "Main", ["label"] = "Main", ["y"] = "db20" }, new JsonObject { ["cube"] = "Peaking", ["label"] = "Peaking", ["y"] = "db20" }),
            ["markers"] = markers,
            ["lines"] = new JsonArray(new JsonObject { ["y"] = 0.0, ["side"] = "above", ["xStart"] = fs[0], ["xEnd"] = p.SpacingHz }),
        });
        // R-doh10-5: the node the network gives, over the band, beside phase 2's
        if (views["node"] is JsonObject node && node["data"]?["cubes"] is JsonObject cubes && node["plot"]?["traces"] is JsonArray traces)
        {
            var g = h.Arch.Grid;
            double rt = Math.Max(h.Arch.NodeTarget.Real, 1e-9);
            var extra = new PlotData(payload).Cx("Phase4", ["freq"], [.. g.Frequencies.Select(f => { var z = p.Design.NodeLoad(f); return (z - rt) / (z + rt); })]);
            var ev = extra.View(new JsonObject());
            cubes["Phase4"] = ev["data"]!["cubes"]!["Phase4"]!.DeepClone();
            traces.Add(new JsonObject { ["cube"] = "Phase4", ["label"] = "with the networks" });
        }
    }
}
