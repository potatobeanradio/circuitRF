// Phase 4, output (DOH-10): the chain's segments in the evaluated network, the arrangement, Cshunt and the baseband network,
// bias lines, baseband impedance, the search with its spread, the combining node it gives, and wire and feed temperature
// through the temperature host call (X9). Every number comes from src/PaDesign; this file lays it out.
using System.Globalization;
using System.Numerics;
using System.Text.Json.Nodes;
using CircuitRF.PaDesign;

namespace CircuitRF.PaDesign.Plugin;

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
    /// <summary>From each land's outer edge in to the edge of the board's cut-out, m.</summary>
    public IReadOnlyDictionary<string, double> ToCutout { get; init; } = new Dictionary<string, double>();
    /// <summary>The body in the plan's frame, m wide and long, and its top over the board's copper.</summary>
    public (double X, double Y, double Tall) Body { get; init; }
    /// <summary>The middle of each land's outer edge, m, package frame.</summary>
    public IReadOnlyDictionary<string, (double X, double Y)> LandEnds { get; init; } = new Dictionary<string, (double, double)>();
    /// <summary>The leads in pin order and the pad pin, as the host call gives them.</summary>
    public IReadOnlyList<string> Leads { get; init; } = [];
    public string Pad { get; init; } = "S";
    /// <summary>What each numbered lead is, in a leadless package: <see cref="Inside"/> then has the leads by role, in the plan's frame.</summary>
    public PackageRoles? Roles { get; init; }
    /// <summary>Every pad of a leadless package, the unused ones too, where the roles' frame has them.</summary>
    public IReadOnlyList<(double X, double Y)> PadsAt { get; init; } = [];
    public IReadOnlyDictionary<string, double> PadAt { get; init; } = new Dictionary<string, double>();
    public IReadOnlyDictionary<string, IReadOnlyList<(double X, double W)>> PadsOf { get; init; } = new Dictionary<string, IReadOnlyList<(double, double)>>();
    public string? RoleProblem { get; init; }
    /// <summary>A leadless package's pads from above, mm, with its body and the pad under it.</summary>
    public (IReadOnlyList<PinoutStep.Drawn> Pads, (double W, double H) Body, (double W, double H) Middle)? FromAbove { get; init; }
    /// <summary>What the host said of a laminate module's own pads; null for a package with leads.</summary>
    public JsonObject? Laminate { get; init; }
    /// <summary>The moulding compound round the wires, W/(m·K) and its permittivity: zero and one in an air cavity.</summary>
    public double MouldK { get; init; }
    public double MouldEr { get; init; } = 1;
    /// <summary>The flange that is soldered to the heat sink: its size, m, conductivity, W/(m·K), and metal. Null for a package that has none.</summary>
    public (double X, double Y, double Thick, double K, string Metal)? Flange { get; init; }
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

    private const double ModuleGap = 0.2e-3;   // between parts on a laminate, and to a wire's landing

    /// <summary>The cache: the quick start's point, by the spec's shape.</summary>
    private static string? _quickKey;
    private static double[]? _quickX;
    private static string? _heatKey;
    private static JsonObject? _heatReply;

    public static double Spacing(Inputs inp) => inp.BandRanges.Max(b => b.High) - inp.BandRanges.Min(b => b.Low);

    /// <summary>How close to the band the output resonance may come, and how far below it may go, as shares of its low edge.</summary>
    private const double ResonanceFar = 0.70, ResonanceNear = 0.94;

    /// <summary>The wires' inductances Optimize drew the network round, or null.</summary>
    private static JsonObject? Held(JsonNode? state) => state?["p4"]?["held"] as JsonObject;

    /// <summary>The lowest line that fits beside its neighbour at the leads, and the lowest elsewhere on the board, Ω.</summary>
    private static (double AtLead, double Common) LowestLines(Inputs inp)
    {
        var drains = Drains(_pkg?.Inside);
        var x = (_pkg?.Inside?["innerEnds"] as JsonArray ?? []).OfType<JsonObject>().Where(e => (string?)e["name"] == drains.Main || (string?)e["name"] == drains.Peaking).Select(e => (double)e["x"]!).ToArray();
        if (x.Length < inp.Paths.Count || _pkg?.Laminate is not null || inp.PcbTechnology is null) return (5, 5);
        return (Math.Max(5.01, Laminate.LineZ(inp, WidestAtLead(inp))), Math.Max(5, Laminate.LineZ(inp, WidestLine)));
    }
    private const double MostDelay = 20e-3;     // assumed: the most line before one gate's match that the other does not have
    private const double LineGap = 0.5e-3;      // assumed: between the two devices' lines at the leads
    private const double HighestAtLead = 45;   // assumed: narrower lines run hot with a device's whole current

    /// <summary>The drain lead's land on the board, m wide.</summary>
    private static double LeadLand() => _pkg?.Lands.GetValueOrDefault(Drains(_pkg.Inside).Main) is { } w and > 0 ? w : 4e-3;

    /// <summary>How far apart the two devices' drain leads are, m.</summary>
    private static double LeadPitch()
    {
        var drains = Drains(_pkg?.Inside);
        var x = (_pkg?.Inside?["innerEnds"] as JsonArray ?? []).OfType<JsonObject>().Where(e => (string?)e["name"] == drains.Main || (string?)e["name"] == drains.Peaking).Select(e => (double)e["x"]!).ToArray();
        return x.Length < 2 ? 0 : Math.Abs(x[0] - x[1]);
    }

    /// <summary>A board line's impedance and effective permittivity from its width, m.</summary>
    public static Func<double, (double Z, double Eeff)> LineOf(Inputs inp) { var (h, er) = Laminate.Slab(inp.PcbTechnology); return w => Laminate.Microstrip(w / h, er); }

    private static Func<double, double> Degrees(Inputs inp)
    {
        var (h, er) = Laminate.Slab(inp.PcbTechnology);
        double f = Math.Sqrt(inp.BandRanges.Min(b => b.Low) * inp.BandRanges.Max(b => b.High));
        // tabled once: the search asks for it at every step
        var at = Enumerable.Range(0, 60).Select(i => 3 * Math.Pow(60, i / 59.0)).Select(z => 360 * f / 299792458 * Math.Sqrt(Laminate.Microstrip(Laminate.Width(h, er, z) / h, er).Eeff)).ToArray();
        return z =>
        {
            double u = Math.Clamp(Math.Log(z / 3) / Math.Log(60) * 59, 0, 58.999);
            int i = (int)u;
            return at[i] + (u - i) * (at[i + 1] - at[i]);
        };
    }
    private const double WidestLine = 15e-3;   // assumed: wider is a patch, not a line, at these frequencies

    public static (OutputSpec Spec, string? Room, string Lead) Spec(Inputs inp, Heavy h, string? arrangement = null, JsonObject? held = null)
    {
        var proc = h.Process;
        var arr = ArrOf(arrangement ?? inp.Arrangement);
        string? room = inp.Room == "from package" ? _pkg?.Misfit.GetValueOrDefault(arr) : arr switch
        {
            Arrangement.ShuntWires or Arrangement.ShuntWiresAndCmatch when inp.Room == "none" => "no room for the blocking capacitor between die and lead",
            Arrangement.ShuntWiresAndCmatch when inp.Room == "Cshunt only" => "no room for the T-match capacitor between die and lead",
            _ => null,
        };
        double mainMm = h.Mm[0], alpha = inp.OnePath ? double.NaN : Architecture.AlphaOf(inp.Architecture);
        string first = inp.First.Path.Id;
        double Row(string path, string segment, double fallback)
            => inp.Chain.FirstOrDefault(r => r.Path == path && r.Segment.Equals(segment, StringComparison.OrdinalIgnoreCase) && r.State != "absent") is { } r ? r.Value * 1e-9 : fallback;
        Lead chainLead = new("chain", Row(first, "Lead", 0.05e-9), 0, false);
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
            Arrangement = inp.Shunts(path) ? arr : Arrangement.SeriesWires, SeriesLmm = Row(path, "Wires", 3e-9 / mm) * mm,
            SeriesHeld = held?[$"{path} series"] is JsonValue hs ? (double)hs : double.NaN, ShuntHeld = held?[$"{path} shunt"] is JsonValue hp ? (double)hp : double.NaN,
            MutualHeld = held?[$"{path} mutual"] is JsonValue hm ? (double)hm : 0,
            Resonance = inp.OutRes > 0 ? (inp.OutRes, inp.OutRes) : (ResonanceFar * inp.BandRanges.Min(b => b.Low), ResonanceNear * inp.BandRanges.Min(b => b.Low)),
            LeadL = path == first ? mainLead.L : peakLead.L, LeadC = path == first ? mainLead.C : peakLead.C,
            Cshunt = inp.Cshunt, CshuntFree = inp.CshuntFree,
            Decoupling = new Decoupling { On = bb, C = inp.DecC, SelfL = inp.DecSelf, OwnR = inp.DecOwnR, AddedR = inp.DecR, AddedL = inp.DecL },
            Bias = bias with { Degrees = deg }, BiasFree = inp.BiasFree, Lines = inp.OnePath ? Math.Max(1, inp.Sections) : path == "main" == inp.NodeAtPeaking ? 2 : 1,
        };
        var fs = inp.BandRanges.SelectMany(b => new[] { b.Low, 0.5 * (b.Low + b.High), b.High }).Distinct().OrderBy(f => f).ToArray();
        var (zLead, zBoard) = LowestLines(inp);
        var spec = new OutputSpec
        {
            Zmin = zBoard, ZminAtLead = zLead, ZmaxAtLead = zLead > 5 ? Leadless ? Math.Max(HighestAtLead, Laminate.LineZ(inp, LeadLand())) : HighestAtLead : double.NaN,
            Joined = inp.Joined, LeadPitch = zLead > 5 ? LeadPitch() : 0, NodeAtPeaking = inp.NodeAtPeaking, ZminAcross = Leadless && zLead > 5 ? Laminate.LineZ(inp, LeadPitch() * 0.65) : double.NaN, LandLength = inp.OnePath ? ProductLine + UnderLead() + FeedRoom : Leadless ? ProductLine + 1e-3 : 6e-3, LandZmax = zLead > 5 ? Laminate.LineZ(inp, LeadLand()) : HighestAtLead, DegreesPerMetre = zLead > 5 ? Degrees(inp) : null,
            Low = inp.BandRanges.Min(b => b.Low), High = inp.BandRanges.Max(b => b.High), Frequencies = fs,
            OboDb = inp.OboDb, Vdd = inp.First.Vdd, PeakingVdd = inp.SupplyRatio == 1 ? null : inp.Peaking!.Vdd, Knee = proc.Knee, MainMm = mainMm, AmpsPerMm = proc.FundamentalPerMm,
            CdsPerMm = proc.CdsPfPerMm * 1e-12, Alpha = alpha,
            Main = T(first, mainMm, inp.First.Bb, inp.First.Bias), Peaking = inp.OnePath ? new() : T("peaking", alpha * mainMm, inp.Peaking!.Bb, inp.Peaking.Bias),
            One = inp.OnePath ? ClassStep.Target(inp, h) : null, Common = inp.OnePath ? "" : new string('L', Math.Max(1, inp.Sections)),
            GainSpreadDb = inp.OnePath ? 0 : inp.LimGain, AmPmDeg = inp.OnePath ? 0 : inp.LimPm,      // one path's load is chosen with its gain in view
            CdsSpread = inp.SpreadCds / 100,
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
        double mainMm = h.Mm[0], peakMm = h.Mm[^1];
        string key = string.Join("|", type, F(mainMm, "R"), F(peakMm, "R"), string.Join("|", inp.Paths.Select(q => q.Dies)), F(inp.DieMmPerMm, "R"), F(inp.DieDepth, "R"), F(inp.CapDepth, "R"), inp.BiasLeads, F(inp.LeadKeep, "R"), inp.CapBeside, string.Join("|", inp.Paths.Select(q => $"{inp.Shunts(q.Path.Id)}|{F(q.CapOut, "R")}|{F(q.CapBack, "R")}")), F(inp.PartGap, "R"), F(inp.InGap, "R"), inp.InPkg, inp.InPkgPads, inp.Pads, inp.Joined, F(inp.IpdWidth, "R"), F(inp.IpdLength, "R"), F(inp.IpdShift, "R"), string.Join("|", inp.Paths.Select(q => inp.Trap(q.Path.Id) is not null)), Laminate.Is(type) ? inp.Arrangement : "");
        if (type.Length == 0) _pkg = null;
        else if (_pkgKey != key || _pkg is null)
        {
            _pkg = Ask(type, mainMm, peakMm, inp, id);
            if (_pkg.Error is null || Designer.Host is not null) _pkgKey = key;
        }
        bool video = _pkg?.Video ?? true;   // no type: the network stays on, as §8.7 took it
        FitWires(inp, mainMm, peakMm);
        foreach (var q in inp.Paths) if (q.BbMode == "by package") q.Bb = video;
    }

    /// <summary>What <see cref="FitWires"/> took away, or null.</summary>
    public static string? WiresLeftOut { get; private set; }

    /// <summary>No more wires than stand side by side on a die's pad: a series and a shunt array share the drain's.</summary>
    private static void FitWires(Inputs inp, double mainMm, double peakMm)
    {
        var less = new List<string>();
        if (_pkg?.Inside is not null)
            foreach (var (path, mm, dies) in inp.Paths.Select(q => (q.Path.Id, q.Path.Index == 0 ? mainMm : peakMm, Math.Max(1, q.Dies))))
            {
                double width = PackagedPlacement.DiesWidth(mm, inp.DieMmPerMm, dies);
                string[] arrays = ArrOf(inp.Arrangement) == Arrangement.SeriesWires || !inp.Shunts(path) ? [$"{path} series"] : [$"{path} series", $"{path} shunt"];
                var at = arrays.Select(a => inp.Wires.FindIndex(w => w.Array == a)).Where(i => i >= 0).ToList();
                int fit = at.Count == 0 ? 0 : PackagedPlacement.WiresThatFit(width, dies, at.Max(i => inp.Wires[i].Mil) * 25.4e-6);
                if (at.Count > 0 && inp.Filled.Contains(arrays[0])) inp.Wires[at[0]] = inp.Wires[at[0]] with { Count = Math.Max(1, fit - at.Skip(1).Sum(i => Math.Min(inp.Wires[i].Count, fit / 2))) };
                int all = at.Sum(i => inp.Wires[i].Count);
                if (all > fit)
                {
                    // the shunt wires are the few, and hot: the series array gives up its wires first
                    int left = fit;
                    foreach (int i in Enumerable.Reverse(at))
                    {
                        var w = inp.Wires[i];
                        int n = i == at[0] ? Math.Max(1, left) : Math.Min(w.Count, fit / 2);
                        left -= n;
                        if (n == w.Count) continue;
                        inp.Wires[i] = w with { Count = n };
                        less.Add($"{w.Array} {n} of {w.Count}");
                    }
                }
                int g = inp.InPkg == "none" ? -1 : inp.InParts.FindIndex(r => r.Device == path), h2 = inp.Trap(path) is { } trap ? inp.Gate2f0.IndexOf(trap) : -1;
                if (g < 0 && h2 < 0) continue;
                // the second harmonic's wires share the pad: up to half of it, and the ones that feed the gate have the rest
                int gates = PackagedPlacement.WiresThatFit(width, dies, Math.Max(g < 0 ? 0 : inp.InParts[g].Mil, h2 < 0 ? 0 : inp.Gate2f0[h2].Mil) * 25.4e-6);
                if (h2 >= 0 && inp.Gate2f0[h2] is var wires && wires.Count > gates / 2)
                {
                    inp.Gate2f0[h2] = wires with { Count = Math.Max(1, gates / 2) };
                    less.Add($"{path} 2f0 {inp.Gate2f0[h2].Count} of {wires.Count}");
                }
                if (h2 >= 0) gates -= inp.Gate2f0[h2].Count;
                if (g >= 0 && inp.Filled.Contains(path + " gate")) inp.InParts[g] = inp.InParts[g] with { Count = Math.Max(1, gates) };
                if (g < 0 || inp.InParts[g].Count <= gates) continue;
                var row = inp.InParts[g];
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
            JsonArray? On(Arrangement a) => Parts(a, Laminate.Inside(null, ModuleGap, inp.OnePath), inp, mainMm, peakMm, laminate: true);
            var arrs = new[] { Arrangement.SeriesWires, Arrangement.ShuntWires, Arrangement.ShuntWiresAndCmatch };
            string[] lands = inp.OnePath ? ["G1", "D1"] : ["G1", "D1", "G2", "D2"];
            return new PackageInfo(type, new Lead("D1", 0, 0, true), inp.OnePath ? null : new Lead("D2", 0, 0, true), false, arrs.ToDictionary(a => a, a => Laminate.Misfit(On(a), ModuleGap, inp.OnePath)), null)
            {
                Lands = lands.ToDictionary(n => n, _ => 1e-3), Laminate = first,
                Inside = Laminate.Inside(On(ArrOf(inp.Arrangement)), ModuleGap, inp.OnePath), Leads = lands,
            };
        }
        PackageRoles? roles = null;
        IReadOnlyList<(double X, double Y)> padsAt = [];
        var padsOf = new Dictionary<string, IReadOnlyList<(double X, double W)>>();
        var padAt = new Dictionary<string, double>();
        string? roleProblem = null;
        (IReadOnlyList<PinoutStep.Drawn>, (double, double), (double, double))? above = null;
        if (first["inside"] is JsonObject whole && allLeads.All(n => n.Length > 0 && char.IsDigit(n[0])))
        {
            var ends = (whole["innerEnds"] as JsonArray ?? []).OfType<JsonObject>().ToDictionary(e => (string)e["name"]!);
            (double, double) Size(string what) => whole[what] is JsonArray { Count: 2 } a ? (1e3 * (double)a[0]!, 1e3 * (double)a[1]!) : (0, 0);
            above = ([.. allLeads.Where(ends.ContainsKey).Select(n => ends[n]).Select(e => new PinoutStep.Drawn((string)e["name"]!, "NC", 1e3 * (double)e["x"]!, 1e3 * (double)e["y"]!, 1e3 * (double)e["width"]!, 1e3 * (double)e["height"]!))], Size("outline"), Size("attach"));
            roles = PackageRoles.Of([.. leads.Where(l => ends.ContainsKey((string)l["name"]!)).Select(l => ((string)l["name"]!, (string?)l["side"] ?? "", (double)ends[(string)l["name"]!]["y"]!))],
                inp.Pads, out roleProblem, inp.Paths.Count);
            padsAt = [.. ends.Values.Select(e => PackageRoles.In((double)e["x"]!, (double)e["y"]!))];
            if (roles is not null) { foreach (string r in roles.Shared.Values.Distinct()) { padsOf[r] = PadsOf(r, ends, roles); foreach (string p in roles.Pads(r)) padAt[p] = PackageRoles.In((double)ends[p]["x"]!, (double)ends[p]["y"]!).X; } first["inside"] = InRoles(whole, ends, roles); leads = [.. roles.Leads.Select(r => { var l = (JsonObject)leads.First(q => (string?)q["name"] == r.Value).DeepClone(); l["name"] = r.Key; return l; })]; }
        }
        double wide = PackagedPlacement.DiesWidth(mainMm, inp.DieMmPerMm, Math.Max(1, inp.First.Dies)) - 2 * PadMargin;
        Lead? L(string name) => leads.FirstOrDefault(l => (string?)l["name"] == name) is { } l
            ? Beside(new Lead(name, (double)l["inductance"]!, (double)l["capacitance"]!, (bool?)l["solved"] ?? false), padsOf.TryGetValue(name, out var row) ? PackageFrame.Reached(row, Middle(row) - wide / 2, Middle(row) + wide / 2).Count : 1) : null;
        static double Middle(IReadOnlyList<(double X, double W)> row) => (row[0].X + row[^1].X) / 2;
        // pads side by side, no coupling between them
        static Lead Beside(Lead one, int pads) => pads == 1 ? one : one with { L = one.L / pads, C = one.C * pads };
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
            LandEnds = roles is not null ? OnPads(first["padLands"] as JsonArray, roles) : (first["lands"] as JsonArray ?? []).OfType<JsonObject>().Where(l => l["x"] is not null).ToDictionary(l => (string)l["name"]!, l => ((double)l["x"]!, (double)l["y"]!)),
            ToCutout = (first["lands"] as JsonArray ?? []).OfType<JsonObject>().Where(l => l["toCutout"] is not null).ToDictionary(l => (string)l["name"]!, l => (double)l["toCutout"]!),
            Inside = first["inside"] as JsonObject, Leads = allLeads, Roles = roles, FromAbove = above, PadsAt = padsAt, PadsOf = padsOf, PadAt = padAt, RoleProblem = roleProblem, Pad = (string?)first["pad"] ?? "S",
            Body = (first["inside"]?["outline"] as JsonArray) is { Count: 2 } body ? (roles is null ? (double)body[0]! : (double)body[1]!, roles is null ? (double)body[1]! : (double)body[0]!, (double?)first["bodyTop"] ?? 0) : default,
            MouldK = (double?)first["mouldK"] ?? 0, MouldEr = (double?)first["mouldEr"] ?? 1,
            Flange = first["flange"] is JsonObject fl ? ((double)fl["width"]!, (double)fl["height"]!, (double)fl["thickness"]!, (double)fl["conductivity"]!, (string?)fl["material"] ?? "copper")
                : first["lands"] is JsonArray && first["inside"]?["attach"] is JsonArray at ? ((double)at[0]!, (double)at[1]!, 1e-3, 393, "copper") : null,   // an older host says only where dies go
        };
    }

    /// <summary>The package's flange, and the dies on it, a path each; null for a package with no flange, or no room for the dies.</summary>
    internal static ((double X, double Y, double Thick, double K, string Metal) Flange, PartRect[] Dies)? OnFlange(Inputs inp, Heavy h)
    {
        return _pkg is { Flange: { } f } && DiesIn(inp, h) is { } dies ? (f, dies) : null;
    }

    /// <summary>A leadless package's pad as the board has it, in the plan's frame: its size without the tabs at its sides, the plated holes drawn under it, how thick the board is; and the
    /// dies on it, a path each. Null for another package.</summary>
    internal static (double X, double Y, int Holes, double Board, PartRect[] Dies)? OnPad(Inputs inp, Heavy h)
    {
        if (!Leadless || _pkg is not { Laminate: null, Inside: { } inside } || DiesIn(inp, h) is not { } dies) return null;
        var ring = (inside["attachShape"] as JsonArray ?? []).OfType<JsonArray>().Select(q => (X: (double)q[0]!, Y: (double)q[1]!)).ToList();
        if (ring.Count < 3) return null;
        double far = ring.Max(q => Math.Abs(q.X)), side = ring.Where(q => Math.Abs(q.X) > far - 1e-6).Max(q => Math.Abs(q.Y));
        // and the pad pin's own via, in the middle
        return (2 * far, 2 * side, PadVias.At([.. ring.Select(q => PackageRoles.Out(q.X, q.Y))], PadVias.Pad).Count + 1, inp.PcbTechnology is null ? 0.508e-3 : CircuitRF.PaDesign.Plugin.Laminate.Slab(inp.PcbTechnology).H, dies);
    }

    private static PartRect[]? DiesIn(Inputs inp, Heavy h)
    {
        if (_pkg?.Inside is not { } inside || Parts(ArrOf(inp.Arrangement), inside, inp, h.Mm[0], h.Mm[^1]) is not { } parts) return null;
        PartRect? Die(string name) => parts.OfType<JsonObject>().FirstOrDefault(o => (string?)o["name"] == name) is { } o
            ? new PartRect(name, (double)o["x"]!, (double)o["y"]!, (double)o["width"]!, (double)o["height"]!) : null;
        PartRect?[] dies = [.. inp.Paths.Select(q => Die($"{q.Path.Id} die") ?? Die($"{q.Path.Tag} die"))];
        return dies.Contains(null) ? null : [.. dies.Select(d => d!)];
    }

    /// <summary>The inside of a leadless package as the parts are planned: its leads by role, a quarter turn round (<see cref="PackageRoles"/>).</summary>
    private static JsonObject InRoles(JsonObject inside, Dictionary<string, JsonObject> ends, PackageRoles roles)
    {
        var o = (JsonObject)inside.DeepClone();
        o["innerEnds"] = new JsonArray([.. roles.Leads.Select(r =>
        {
            var e = ends[r.Value];
            var all = PadsOf(r.Key, ends, roles);
            double y = PackageRoles.In((double)e["x"]!, (double)e["y"]!).Y, from = all.Min(p => p.X - p.W / 2), to = all.Max(p => p.X + p.W / 2);
            return (JsonNode)new JsonObject { ["name"] = r.Key, ["x"] = (from + to) / 2, ["y"] = y, ["width"] = to - from, ["height"] = (double)e["width"]! };
        })]);
        o["attachShape"] = new JsonArray([.. (inside["attachShape"] as JsonArray ?? []).OfType<JsonArray>().Select(q =>
        {
            var (x, y) = PackageRoles.In((double)q[0]!, (double)q[1]!);
            return (JsonNode)new JsonArray(x, y);
        })]);
        o["leadless"] = true;
        return o;
    }

    /// <summary>A role's pads across its side in the roles' frame, each its middle and its width, m.</summary>
    private static (double X, double W)[] PadsOf(string role, Dictionary<string, JsonObject> ends, PackageRoles roles) =>
        [.. roles.Pads(role).Select(p => ends[p]).Select(e => (PackageRoles.In((double)e["x"]!, (double)e["y"]!).X, (double)e["height"]!)).OrderBy(p => p.Item1)];

    /// <summary>Where the lands of a package with numbered pads end, by role and in the roles' frame. None from an older host, which gives no board.</summary>
    private static Dictionary<string, (double X, double Y)> OnPads(JsonArray? lands, PackageRoles roles)
    {
        var at = (lands ?? []).OfType<JsonObject>().ToDictionary(l => (string)l["name"]!, l => PackageRoles.In((double)l["x"]!, (double)l["y"]!));
        return roles.Leads.Where(r => at.ContainsKey(r.Value)).ToDictionary(r => r.Key, r =>
        {
            double[] x = [.. roles.Pads(r.Key).Where(at.ContainsKey).Select(p => at[p].X)];
            return ((x.Min() + x.Max()) / 2, at[r.Value].Y);
        });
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

    /// <summary>A leadless package's pads and which of them does what; null for any other package.</summary>
    public static (IReadOnlyList<PinoutStep.Drawn> Pads, IReadOnlyDictionary<string, string> Roles, (double W, double H) Body, (double W, double H) Middle)? LeadlessPads() =>
        _pkg is { Roles: { } r, FromAbove: { } a } ? (a.Pads, r.Leads, a.Body, a.Middle) : null;

    /// <summary>The main's and the peaking device's drain leads.</summary>
    private static (string Main, string Peaking) Drains(JsonObject? inside) =>
        PackagedPlacement.DrainLeads((inside?["innerEnds"] as JsonArray ?? []).OfType<JsonObject>().Select(e => ((string)e["name"]!, (double)e["x"]!))) is { } d
            ? (d.Main, d.Peaking ?? "") : ("D1", "D2");

    /// <summary>The parts of <paramref name="arr"/> as rectangles in the package frame (m): from each drain lead's inner end
    /// inward, Cmatch, Cshunt, then the dies, each as wide as the dies.</summary>
    private static JsonArray? Parts(Arrangement arr, JsonObject inside, Inputs inp, double mainMm, double peakMm, bool? laminate = null)
    {
        bool module = laminate ?? _pkg?.Laminate is not null;
        double keep = module ? ModuleGap : inp.LeadKeep, gap = module ? ModuleGap : inp.PartGap, inGap = module ? ModuleGap : inp.InGap;
        var ends = (inside["innerEnds"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        var parts = new JsonArray();
        var drains = Drains(inside);
        foreach (var own in inp.Paths)
        {
            var (path, lead, mm, dies) = (own.Path.Id, own.Path.Index == 0 ? drains.Main : drains.Peaking, own.Path.Index == 0 ? mainMm : peakMm, own.Dies);
            if (ends.FirstOrDefault(e => (string?)e["name"] == lead) is not { } end) return null;
            double x = (double)end["x"]!, y = (double)end["y"]!, sign = Math.Sign(y) is 0 ? 1 : Math.Sign(y);
            double width = PackagedPlacement.DiesWidth(mm, inp.DieMmPerMm, Math.Max(1, dies));
            // a die wider than its lead is drawn as near the lead as the pad has room for it
            if ((bool?)inside["leadless"] == true)
            {
                double end0 = (inside["attachShape"] as JsonArray ?? []).OfType<JsonArray>().Select(q => Math.Abs((double)q[0]!)).DefaultIfEmpty(double.PositiveInfinity).Max() - PadEdgeGap - width / 2;
                if (end0 > 0) x = Math.Clamp(x, -end0, end0);
            }
            double cursor = y - sign * ((double)end["height"]! / 2 + keep);
            // on the pad at the lead's place, where it is stepped or stops short of the lead
            if (PadEdge(inside, x - width / 2, x + width / 2, sign) is { } edge) cursor = sign * Math.Min(sign * cursor, sign * edge - PadEdgeGap);
            void Bar(string name, double depth)
            {
                parts.Add(new JsonObject { ["name"] = $"{path} {name}", ["x"] = x, ["y"] = cursor - sign * depth / 2, ["width"] = width, ["height"] = depth });
                cursor -= sign * (depth + gap);
            }
            bool alone = inp.Joined && path == "main" || !inp.Shunts(path);      // its drain goes to the line beside it, or its lead only
            if (arr == Arrangement.ShuntWiresAndCmatch && !inp.Joined) Bar("Cmatch", inp.CapDepth);
            bool beside = inp.CapBeside && arr == Arrangement.ShuntWires && !module && dies <= 1;
            if (arr != Arrangement.SeriesWires && !beside && !alone) Bar("Cshunt", inp.CapDepth);
            if (beside && !alone)
            {
                // beside the die, on its bias lead's side or away from the other device, its lead end level with the die's
                double at = ends.Where(e => ((string?)e["name"] ?? "").StartsWith('V')).Select(e => (double)e["x"]!).OrderBy(v => Math.Abs(v - x)).FirstOrDefault(double.NaN);
                double outward = double.IsNaN(at) || at == x ? (x < 0 ? -1 : 1) : Math.Sign(at - x);
                // as wide as its capacitance asks for at that depth, and room for its wires' feet
                double wide = Math.Max(Math.Min(1.2 * inp.CapDepth, 0.6e-3), inp.Cshunt * 1e12 / Math.Max(inp.CapMm, 1) * 1e-6 / inp.CapDepth);
                parts.Add(new JsonObject { ["name"] = $"{path} Cshunt", ["x"] = x + outward * (width / 2 + Math.Max(gap, own.CapOut) + wide / 2), ["y"] = cursor - sign * (inp.CapDepth / 2 + own.CapBack), ["width"] = wide, ["height"] = inp.CapDepth });
            }
            Bar("die", inp.DieDepth);
            if (inp.Trap(path) is null) cursor -= sign * (inGap - gap);
            else
            {
                // the second harmonic's capacitor close to the die, for short wires; the input capacitor stays where it was if there is room between them
                double dieEnd = cursor + sign * gap;
                cursor = dieEnd - sign * TrapGap;
                Bar("C2f0", inp.CapDepth);
                cursor = dieEnd - sign * Math.Max(inGap, 2 * TrapGap + inp.CapDepth);
            }
            if (inp.InPkg != "none") Bar("Cin", inp.InPkg == "IPD" || inp.InPkgPads == 2 ? Math.Max(IpdDepth, inp.CapDepth) : inp.CapDepth);   // on toward the gate lead
        }
        if (Combiner(inp) is { } line)
        {
            PartRect Die(string path) { var o = parts.OfType<JsonObject>().First(o => (string?)o["name"] == path + " die"); return new(path, (double)o["x"]!, (double)o["y"]!, (double)o["width"]!, (double)o["height"]!); }
            var r = line.Bar(Die("main"), Die("peaking"), Math.Sign((double)ends.First(e => (string?)e["name"] == drains.Main)["y"]!));
            parts.Add(new JsonObject { ["name"] = r.Name, ["x"] = r.X, ["y"] = r.Y, ["width"] = r.W, ["height"] = r.H });
        }
        return parts;
    }

    /// <summary>The parts that reach past the exposed pad they are attached to.</summary>
    private static List<string> OffPad(JsonObject inside, JsonArray parts)
    {
        var ring = (inside["attachShape"] as JsonArray ?? []).OfType<JsonArray>().Select(q => (X: (double)q[0]!, Y: (double)q[1]!)).ToList();
        if (ring.Count < 3) return [];
        bool On(double x, double y)
        {
            bool hit = false;
            for (int i = 0, j = ring.Count - 1; i < ring.Count; j = i++)
                if (ring[i].Y > y != ring[j].Y > y && x < ring[i].X + (y - ring[i].Y) * (ring[j].X - ring[i].X) / (ring[j].Y - ring[i].Y)) hit = !hit;
            return hit;
        }
        return [.. parts.OfType<JsonObject>().Where(o =>
        {
            double x = (double)o["x"]!, y = (double)o["y"]!, w = (double)o["width"]! / 2 - 1e-6, d = (double)o["height"]! / 2 - 1e-6;
            return !(On(x - w, y - d) && On(x + w, y - d) && On(x - w, y + d) && On(x + w, y + d));
        }).Select(o => (string)o["name"]!)];
    }

    private const double TrapGap = 0.3e-3;      // between the second harmonic's capacitor and the parts beside it (assumed)
    private static IEnumerable<string> DeviceNames(Inputs inp) => inp.Paths.Select(q => q.Path.Id);

    /// <summary>A device's resonator at the second harmonic: its capacitor, the inductance its wires should have, and its wires; null without one.</summary>
    public static (double C, double L, int Count, double Mil, double At)? Trap(Inputs inp, OutputDesign d, string device)
    {
        if (inp.Trap(device) is not { } r) return null;
        double c = r.C > 0 ? r.C : UsualTrap(inp, d, device);
        return (c, GateTrap.L(c, r.At * 2 * d.Centre), r.Count, r.Mil, r.At);
    }

    public static double UsualTrap(Inputs inp, OutputDesign d, string device) =>
        Math.Max(1, Math.Round(1e13 * GateTrap.Usual(d.Centre, inp.PerMm.Cgs * d.Paths.First(q => q.Name == device).Mm))) / 1e13;

    /// <summary>Arrays on a gate's side: Optimize leaves them to the input's steps.</summary>
    private static bool OnGate(string array) => array.EndsWith(" gate", StringComparison.Ordinal) || array.EndsWith(" 2f0", StringComparison.Ordinal);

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
        if (inp.InPkg == "none" || inp.Package.Trim().Length == 0) return new PackageInput?[inp.Paths.Count];
        var per = inp.PerMm;
        return [.. p4.Design.Paths.Select(q => (Item1: q.Name, Item2: q.Mm)).Select((q, k) =>
        {
            var row = inp.InParts.FirstOrDefault(r => r.Device == q.Item1);
            return PackageInput.Size(per.RinOhmMm / q.Item2, GateC(inp, p4.Design, k) * q.Item2, inp.InPkgR, inp.InPkg == "IPD", inp.InPkgPads, p4.Design.Centre, WireL(p4, state, $"{q.Item1} gate"), row.C, row.L, row.CLead, inp.InputResonance);
        })];
    }

    /// <summary>The capacitance a gate shows per mm where it is matched: Cgs, and Cgd seen through the device's own voltage gain, which is several
    /// times larger. The main device is taken at the drive its match is made at, the peaking device at peak: below its turn-on it has no gain.</summary>
    private static double GateC(Inputs inp, OutputDesign d, int k)
    {
        var per = inp.PerMm;
        bool peaking = k == 1;
        double on = peaking || d.Paths.Count == 1 ? d.Laws[k].TurnOn : 0, i1 = d.PeakCurrents[k] / d.Paths[k].Mm;
        double vg = i1 / (per.Gm * DriveLaw.Fundamental(1, on)), swing = d.Supply(k) - d.Knee, breaks = d.Paths.Count > 1 ? d.PeakingDrive.TurnOn : 0;
        double drive = peaking || inp.JMatch == "at peak" || d.Paths.Count == 1 && inp.JMatch != "between" ? 1 : inp.JMatch == "between" ? Math.Max(breaks, inp.JBetween) : breaks;
        // past the break the main's drain swing stays while its gate swing goes on growing
        return per.Cgs + per.Cgd * (1 + swing / (vg * drive));
    }

    /// <summary>True when the gate wires as drawn are not the ones the input match wants.</summary>
    public static bool GatesStale(Inputs inp, Phase4 p4, JsonNode? state)
        => Designer.Host is not null && _pkg?.Inside is not null && _pkg.Laminate is null
           && InputMatch(inp, p4, state).Select(m => m?.Wanted).Concat(DeviceNames(inp).Select(d => Trap(inp, p4.Design, d)?.L)).Zip(DeviceNames(inp).Select(d => $"{d} gate").Concat(DeviceNames(inp).Select(d => $"{d} 2f0")))
               .Any(q => q.First is { } wanted && Math.Abs((WireL(p4, state, q.Second) ?? 0) / wanted - 1) > 0.05);

    /// <summary>An array's inductance as Simulate wires found it, or null.</summary>
    internal static double? WireL(Phase4 p, JsonNode? state, string array) =>
        state?["p4phys"] is JsonObject ph && (string?)ph["shape"] == Shape(p.Spec) && ph["names"] is JsonArray names && ph["L"] is JsonArray l
        && names.Select(x => (string?)x).ToList().IndexOf(array) is int i and >= 0 && (double)l[i]! > 0 ? (double)l[i]! : null;

    /// <summary>What the input match in the package does, a line a device.</summary>
    public static string InputMatchInfo(Inputs inp, Phase4 p4, JsonNode? state)
    {
        var m = InputMatch(inp, p4, state);
        var traps = DeviceNames(inp).Select(d => (Name: Designer.Cap(d), Trap: Trap(inp, p4.Design, d))).Where(q => q.Trap is not null).Select(q =>
            $"{q.Name} 2nd harmonic: {F(q.Trap!.Value.C * 1e12, "0.#")} pF and {F(q.Trap.Value.L * 1e9, "0.00#")} nH of wire, resonant at {Designer.Fq(q.Trap.Value.At * 2 * p4.Design.Centre)} ({F(q.Trap.Value.At, "0.00")} × 2f0).").ToList();
        if (Laminate.Is(inp.Package) && !ModuleStep.On(inp) && inp.Gate2f0.Any(r => r.On)) traps.Add("2nd harmonic capacitors: Design module puts them in the module.");
        if (m[0] is null) return inp.InPkg == "none" ? string.Join("\n", traps) : "Needs a package type.";
        static string Z(Complex z) => Math.Abs(z.Imaginary) < 0.05 ? $"{F(z.Real, "0.0#")} Ω" : $"{F(z.Real, "0.0#")} {(z.Imaginary < 0 ? "−" : "+")} j{F(Math.Abs(z.Imaginary), "0.0")} Ω";
        var lines = new List<string>();
        foreach (var (name, q) in inp.Paths.Zip(m, (a, b) => (a.Path.Label, b!)))
        {
            bool sized = WireL(p4, state, $"{name.ToLowerInvariant()} gate") is not null;
            lines.Add($"{name}: gate {Z(q.Gate)} to {Z(q.At)}. Gate wires {F(q.WireL * 1e9, "0.00")} nH{(sized ? "" : " wanted")}, C {F(q.CGate * 1e12, "0.#")} pF"
                + (q.HasSeries ? $", L {F(q.Lser * 1e9, "0.00")} nH, C at lead {F(q.CLead * 1e12, "0.#")} pF." : "."));
        }
        lines.AddRange(traps);
        if (WireL(p4, state, $"{inp.First.Path.Id} gate") is null) lines.Add("Press Simulate wires to size the gate wires.");
        return string.Join("\n", lines);
    }

    /// <summary>What packaged Place writes from (DOH-12): the package's frame and the die plan's bars for the picked
    /// arrangement, as the room check takes them. Null without a package type, or when the host gave no inside.</summary>
    public static (PackageFrame Frame, List<PartRect> Parts, string? Misfit)? PackagedPlan(Inputs inp, Heavy h, JsonNode? id)
    {
        Package(inp, h, id);
        if (_pkg?.Inside is not { } inside || _pkg.Leads.Count == 0) return null;
        double mainMm = h.Mm[0], peakMm = h.Mm[^1];
        var arr = ArrOf(inp.Arrangement);
        if (Parts(arr, inside, inp, mainMm, peakMm) is not { } parts) return null;
        var ends = (inside["innerEnds"] as JsonArray ?? []).OfType<JsonObject>().ToDictionary(e => (string)e["name"]!,
            e => ((double)e["x"]!, (double)e["y"]!, (double)e["width"]!, (double)e["height"]!));
        var frame = new PackageFrame(_pkg.Type, _pkg.Leads, _pkg.Pad, ends, (double?)inside["leadTop"] ?? 0.5e-3, _pkg.Lands) { Roles = _pkg.Roles, Laminate = _pkg.Laminate is not null, MouldK = _pkg.MouldK, MouldEr = _pkg.MouldEr, LandEnds = _pkg.LandEnds, PadsOf = _pkg.PadsOf, PadAt = _pkg.PadAt };
        var rects = parts.OfType<JsonObject>().Select(o => new PartRect((string)o["name"]!, (double)o["x"]!, (double)o["y"]!,
            (double)o["width"]!, (double)o["height"]!)).ToList();
        return (frame, rects, _pkg.Misfit.GetValueOrDefault(arr));
    }

    /// <summary>What packaged Place writes for <paramref name="spec"/>: the design's wires and die technology. <paramref name="staging"/>, when it is
    /// given, gets the plain die's technology.</summary>
    public static PackagedSpec Packaged(Inputs inp, Phase4 p4, JsonNode? state, (PackageFrame Frame, List<PartRect> Parts, string? Misfit) plan, PlaceSpec spec, string? staging = null)
    {
        var die = DieTechnology.Of(inp, staging);
        string? artwork = _pkg?.Laminate is { } lam ? Laminate.Artwork(inp, plan.Parts, lam)
            : plan.Frame is { Roles: not null, LandEnds.Count: > 0 } f ? PadVias.Artwork(inp.PcbTechnology, _pkg?.Inside, PackagedPlacement.Middle(f, ProductLine)) : null;
        return new PackagedSpec
        {
            Artwork = artwork, ChipSize = inp.Smt == "none" ? null : inp.Smt, LineLength = plan.Frame.Laminate ? 1e-3 : ProductLine, LineWidth = plan.Frame.Laminate ? Laminate.LineWidth(inp) : 0.2e-3,
            Place = spec, PadTempC = inp.PadTempC, Package = plan.Frame, Parts = plan.Parts, Loops = Loops(p4, state), Em = EmStep.Plan(inp, p4), Shield = ShieldStep.Spec(inp, p4), Body = _pkg?.Body ?? default, Layers = die.Layers, DieTop = DieTechnology.Pads(inp), PortKind = inp.PortKind, BiasLeads = inp.BiasLeads, LeadLoop = inp.GateLoop, Low = inp.Low, LowLoop = LoopMin,
            Wires = inp.Wires.Select(w => (w.Array, w.Count, w.Mil)).Concat(inp.InParts.Select(r => ($"{r.Device} gate", r.Count, r.Mil))).Concat(inp.Gate2f0.Select(r => ($"{r.Device} 2f0", r.Count, r.Mil)))
                .GroupBy(w => w.Item1).ToDictionary(g => g.Key, g => (g.First().Item2, g.First().Item3 * 25.4e-6)),
            Board = Start(inp, p4, spec, state) is { } cut && BoardStep.Refusal(cut, inp) is null && Fed(inp, spec, out var fed) ? BoardStep.Trimmed(cut, fed, state) : null, Combiner = Combiner(inp), UnderLead = plan.Frame.Laminate ? 0 : UnderLead(), GateWidth = GateLine(inp), InputMatch = BoardStep.Gates(inp, InputMatch(inp, p4, state), Start(inp, p4, spec, state), spec.PackagedSplitter, state), Gate2f0 = [.. DeviceNames(inp).Select(d => Trap(inp, p4.Design, d) is { } t ? new GateTrap(t.C) : null)], DrainLines = plan.Frame.Laminate ? [] : DrainLines(inp, p4.Design),
        };
    }

    /// <summary>The board's start for a design that may have one: a DC block typed since the last trim is put in that trim's board, not in a match made anew around it.</summary>
    public static BoardSpec? Start(Inputs inp, Phase4 p4, PlaceSpec spec, JsonNode? state)
        => state?["board"]?["blocks"] is JsonArray a && ((double)a[0]!, (double)a[1]!) is var had && had != inp.GateBlock && Fed(inp, spec, out var split)
           && Board(inp, p4, spec, had) is { } was && !BoardStep.Stale(was, split, state) ? was with { GateBlock = inp.GateBlock } : Board(inp, p4, spec);

    /// <summary>The product's input is designed: matched to one source, or through a splitter where there are two paths.</summary>
    public static bool Fed(Inputs inp, PlaceSpec spec, out SplitterDesign? split)
    {
        split = spec.PackagedSplitter;
        return inp.OnePath ? spec.Packaged is not null : split is not null;
    }

    /// <summary>The amplifier's board as it is cut on the PCB technology; null where the design has no board, or its splitter is not lines.</summary>
    public static BoardSpec? Board(Inputs inp, Phase4 p4, PlaceSpec spec, (double Main, double Peaking)? blocks = null)
    {
        if (inp.PcbTechnology is null || Laminate.Is(inp.Package) || inp.Smt != "none" && inp.Splitter.StartsWith("lumped") || spec.Packaged is not { } packaged || !Fed(inp, spec, out var split) || split is { Kind: not SplitterKind.Wilkinson }) return null;
        var degrees = Degrees(inp);
        double W(double z) => Laminate.Width(inp.PcbTechnology, z);
        Strip Cut(double z, double deg) => new(W(z), Math.Round(deg / degrees(z) * 1e5) / 1e5);
        var starts = DrainLines(inp, p4.Design);
        if (starts.Count < inp.Paths.Count) return null;
        // what is left of each first line after the product's piece of it, which has its own width where the lead's land is wider
        List<Strip> Lines(IReadOnlyList<Element> path, int k)
        {
            var lines = path.Where(e => e.Kind == ElementKind.Line).Select(e => Cut(e.Z0, e.Degrees)).ToList();
            lines[0] = lines[0] with { Length = lines[0].Length - ProductLine - UnderLead() };
            return lines;
        }
        double k2 = split?.PowerRatio ?? 1, k1 = Math.Sqrt(k2), z0 = split?.Z0 ?? 50, centre = split?.Centre ?? p4.Design.Centre;
        // each gate's match, all in lines: what the lead's line shows is the conjugate of what the design feeds it; back along 50 Ω to where that is
        // real and lowest, then a quarter wave to 50 Ω
        var (runs, gates, late) = (new List<Strip>(), new List<Strip>(), new List<double>());
        var loads = new List<Complex>();
        GateDamper[] dampers = [.. inp.Paths.Select(q => q.Path.Id).Select(d => inp.GateDamping.FirstOrDefault(r => r.Device == d) is { Device: not null } r
            ? new GateDamper(r.FeedDeg / 90, r.FeedR > 0 ? r.FeedR : inp.GateFeedR, r.R, 0, 0).At(centre, PaBoard.DamperLines(LineOf(inp)), r.L, r.C) : new GateDamper(1, inp.GateFeedR, 0, 0, 0))];
        foreach (var d in packaged.Devices.OfType<Level1Device>())
        {
            var z = new Complex(Math.Max(d.Input.SourceR, 1e-3), 0);
            foreach (var e in d.Input.Elements.TakeWhile(e => e.Kind != ElementKind.Custom))
            {
                if (e.Kind != ElementKind.Series) return null;
                z += new Complex(e.R, 2 * Math.PI * centre * e.L - (e.C > 0 ? 1 / (2 * Math.PI * centre * e.C) : 0));
            }
            // a leadless package's gate feed is often short and damped, so what it takes in band is part of the match
            if (Leadless)
            {
                var feed = dampers[loads.Count];
                var m = Abcd.Line(80, feed.Feed * Math.PI / 2);
                if (1 / z - (m.C * feed.FeedR + m.D) / (m.A * feed.FeedR + m.B) is { Real: > 0 } rest) z = 1 / rest;
            }
            var load = Complex.Conjugate(z) + new Complex(0, BoardSpec.BlockX(loads.Count == 0 ? (blocks ?? inp.GateBlock).Main : (blocks ?? inp.GateBlock).Peaking, inp.RealChips, centre));
            loads.Add(load);
            var gamma = (load - z0) / (load + z0);
            double at = ((gamma.Phase + Math.PI) / 2 % Math.PI + Math.PI) % Math.PI, vswr = (1 + gamma.Magnitude) / (1 - gamma.Magnitude);
            runs.Add(Cut(z0, Math.Max(at * 180 / Math.PI, 5)));
            gates.Add(Cut(z0 / Math.Sqrt(vswr), 90));
            // how much later the board's gate voltage is than the design's
            late.Add((90 + Math.Atan2(vswr * Math.Sin(at), Math.Cos(at)) * 180 / Math.PI) + load.Phase * 180 / Math.PI);
        }
        double lag = split is null ? 0 : Math.IEEERemainder(split.LineDeg - (late[1] - late[0]), 360);
        var (mostIn, mostOut) = BoardLimits(inp);
        bool joined = p4.Design.Joined;
        var after = p4.Design.Common.Where(e => e.Kind == ElementKind.Line).ToList();
        // one path: the line its lead is soldered to, then the rest of its lines
        var alone = inp.OnePath ? Lines([.. p4.Design.Main.Lines, .. after], 0) : null;
        var made = new BoardSpec
        {
            MostInput = mostIn, MostOutput = mostOut, NodeAtPeaking = !inp.OnePath && inp.NodeAtPeaking, Tapped = Leadless || inp.OnePath, RealChips = inp.RealChips, GateBlock = blocks ?? inp.GateBlock, OutBlock = inp.OutBlock,
            Main = alone is not null ? alone[..1] : joined ? [] : Lines(p4.Design.Main.Lines, 0), Peaking = alone is not null ? [] : Lines(joined ? after.Take(1).ToList() : p4.Design.Peaking.Lines, 1),
            Common = alone is not null ? alone[1..] : [.. after.Skip(joined ? 1 : 0).Select(e => Cut(e.Z0, e.Degrees))],
            Runs = runs, Gates = gates, LagDeg = lag, GateWidths = [.. inp.Paths.Select(_ => GateLine(inp))], Fifty = W(z0), PerDegree = 1 / degrees(z0),
            GateFeed = Cut(80, 90), GateShort = inp.BiasC, GateDamp = inp.GateFeedR, Dampers = dampers, Centre = centre,
            DrainFeeds = inp.OnePath && p4.Design.Main.Bias is { On: true } supply ? [.. Enumerable.Repeat(Cut(supply.Z0, supply.Degrees), Math.Min(2, supply.Lines))] : [],
            Arms = split is null ? [] : [Cut(z0 * Math.Sqrt(k1 * (1 + k2)), 90), Cut(z0 * Math.Sqrt((1 + k2) / (k2 * k1)), 90)],
            Outs = split is null || Math.Abs(k1 - 1) < 0.02 ? [] : [Cut(z0 * Math.Sqrt(k1), 90), Cut(z0 / Math.Sqrt(k1), 90)],
        };
        double within = mostOut - Half();
        if (inp.OutCaps != "never" && !joined && made.Common.Count > 0 && (inp.OutCaps == "always" || PaBoard.OutputLength(made) > within))
        {
            // the lines after the node in one shorter line, with capacitors to ground before the DC block
            var common = (inp.OnePath ? p4.Design.Main.Lines.Skip(1) : []).Concat(p4.Design.Common).Where(e => e.Kind == ElementKind.Line).ToList();
            var paths = new[] { p4.Spec.Low, (p4.Spec.Low + p4.Spec.High) / 2, p4.Spec.High }.Select(f => common.Aggregate(Abcd.Identity, (m, e) => m * Abcd.Line(e.Z0, e.Degrees * f / (e.AtFrequency > 0 ? e.AtFrequency : p4.Spec.Centre) * Math.PI / 180))).ToArray();
            double was = made.Common.Sum(l => l.Length);
            var fits = OutputShunt.Of(paths, z0, p4.Spec.Low, p4.Spec.High, 10, 40, 6e-12).Select(o => (o.Farads, Line: Cut(o.Z0, o.Degrees)))
                .Where(o => o.Line.Length < was && o.Line.Length > 5e-3)
                .Select(o => (o.Farads, o.Line, Over: Math.Max(0, PaBoard.OutputLength(made) - was + o.Line.Length - within))).ToList();
            // no longer than the limit, then no more capacitance than it takes: a picofarad here carries amperes
            if (fits.Count > 0)
            {
                var o = inp.OutCaps == "always" ? fits.OrderBy(q => q.Over).ThenBy(q => q.Line.Length * 1e3 + 2e12 * q.Farads).First() : fits.OrderBy(q => q.Over).ThenBy(q => q.Farads).First();
                made = made with { Common = [o.Line], OutputShunt = o.Farads / 2 };
            }
        }
        if (inp.BoardCaps == "never" || inp.BoardCaps != "always" && Half() + PaBoard.InputLength(made) <= mostIn) return made;
        if (split is null)
        {
            // too long in lines: one short line between two capacitors, the smallest that can be drawn a tenth shorter too
            var one = ShuntMatch.Of(PaBoard.ThroughDamper(made, 0, loads[0], LineOf(inp)), z0, z0, centre, 0.3e-12, 6e-12).Where(m => 0.9 * m.Degrees * made.PerDegree >= 4e-3)
                .Select(m => (Match: m, Over: Math.Max(0, Half() + PaBoard.InputLength(made, m.Degrees * made.PerDegree) - mostIn))).OrderBy(q => q.Over)
                .ThenBy(q => q.Match.Degrees * made.PerDegree * 1e3 + 4e12 * (q.Match.Gate + q.Match.Splitter)).Select(q => (ShuntMatch?)q.Match).FirstOrDefault();
            double Whole(double c) => made.RealChips ? PaBoard.Sold(c, made.Centre) : c;
            // where none can be drawn the lines stay, longer than was asked
            return one is not { } m1 ? inp.BoardCaps == "always" ? made with { Unmatched = loads } : made : made with { Runs = [Cut(z0, m1.Degrees)], Gates = [], Caps = [(Whole(m1.Gate), Whole(m1.Splitter))] };
        }
        // too long in lines: each match in one short line between two capacitors, straight from the splitter's own output resistance
        double rise = GateRise(made);
        List<ShuntMatch> Matches(int k) => [.. ShuntMatch.Of(PaBoard.ThroughDamper(made, k, loads[k], LineOf(inp)), k == 0 ? z0 * k1 : z0 / k1, z0, centre, 0.3e-12, 6e-12)];
        // the trim moves each line by itself, so a pair has to be one that can still be drawn with either a tenth shorter or longer
        double? Way(double m, double p) => PaBoard.Across(m * made.PerDegree, p * made.PerDegree, rise, rise, made.Fifty, PaBoard.Tallest(made, 0), PaBoard.Tallest(made, 1), made.Apart);
        double? Room(double m, double p, double most) =>
            new[] { (0.9, 0.9), (0.9, 1.1), (1.1, 0.9), (1.1, 1.1) }.All(q => Way(q.Item1 * m, q.Item2 * p) is not null) && Way(m, p) is { } way
            && Half() + PaBoard.InputLength(made, way) <= most ? PaBoard.InputLength(made, way) : null;
        var (main, peaking) = (Matches(0), Matches(1));
        var pair = ShuntMatch.Pair(main, peaking, split.LineDeg, (m, p) => Room(m, p, mostIn)) ?? ShuntMatch.Pair(main, peaking, split.LineDeg, (m, p) => Room(m, p, double.PositiveInfinity));
        if (pair is null)
        {
            made = made with { Apart = MostDelay };
            List<ShuntMatch> After(int k, int by) => [.. ShuntMatch.Of(PaBoard.ThroughDamper(made, k, loads[k], LineOf(inp)), k == 0 ? z0 * k1 : z0 / k1, z0, centre, 0.3e-12, 6e-12, by)];
            pair = ShuntMatch.Delayed(After, split.LineDeg, MostDelay / made.PerDegree, (m, p) => Room(m, p, mostIn)) ?? ShuntMatch.Delayed(After, split.LineDeg, MostDelay / made.PerDegree, (m, p) => Room(m, p, double.PositiveInfinity));
        }
        return pair is not { } best ? made with { Unmatched = loads, Asked = (split.PowerRatio, split.LineDeg) } : made with
        {
            Runs = [Cut(z0, best.Main.Degrees), Cut(z0, best.Peaking.Degrees)], Gates = [], Outs = [], LagDeg = 0,
            Caps = [.. new[] { best.Main, best.Peaking }.Select(m => made.RealChips ? (PaBoard.Sold(m.Gate, made.Centre), PaBoard.Sold(m.Splitter, made.Centre)) : (m.Gate, m.Splitter))],
        };
    }

    /// <summary>How far each gate stands from its splitter output across the board, m.</summary>
    public static double GateRise(BoardSpec b) => b.Runs.Count == 1 ? 0 : PaBoard.Rise(LeadPitch() / 2, b.Fifty);

    /// <summary>From the package's centre to where the product's lines end and the board's begin, m.</summary>
    private static double Half() => _pkg is { LandEnds.Count: > 0 } k ? (k.LandEnds.Values.Max(l => l.Y) - k.LandEnds.Values.Min(l => l.Y)) / 2 + ProductLine : 0;

    /// <summary>The longest the board may be either side of the package's centre, m: as typed, or the package's half and a part of a wavelength in 50 Ω line
    /// that grows a tenth for every doubling of the peak power above 100 W. Both parts are assumed.</summary>
    public static (double Input, double Output) BoardLimits(Inputs inp)
    {
        if (inp.PcbTechnology is null) return (inp.BoardIn, inp.BoardOut);
        double wave = 360 / Degrees(inp)(50), more = Math.Clamp(1 + 0.1 * Math.Log2(Math.Max(inp.AveragePower * Math.Pow(10, inp.Distribution.PaprDb / 10), 1) / 100), 0.6, 1.6);
        double Auto(double part) => Math.Ceiling((Half() + part * more * wave) * 2e3) / 2e3;
        return (inp.BoardIn > 0 ? inp.BoardIn : Auto(0.3), inp.BoardOut > 0 ? inp.BoardOut : Auto(0.45));
    }

    /// <summary>The board line each lead has on the packaged product, m: a leadless package's pads take a shorter one, as the lines at them change sooner.</summary>
    private static double ProductLine => Leadless ? 1e-3 : 2.54e-3;
    private const double FromCutout = 50.8e-6, FeedRoom = 3e-3;       // FeedRoom: assumed, where the supply lines leave a single path's first line

    /// <summary>How far each gate and drain line runs under its lead, from the land's outer edge to 2 mil from the cut-out, m: the lead lies on the line
    /// from there, so that is where the line begins. Zero in a package that is soldered on lands of its own.</summary>
    private static double UnderLead() => _pkg?.ToCutout.GetValueOrDefault(Drains(_pkg.Inside).Main) is { } d and > FromCutout ? Math.Round((d - FromCutout) * 1e5) / 1e5 : 0;

    /// <summary>The board line under each gate lead, m wide: as typed, or the widest that fits beside the other device's, the lowest impedance there is
    /// to start an input match from. Never narrower than the lead's land. Zero with no board.</summary>
    public static double GateLine(Inputs inp)
    {
        if (inp.PcbTechnology is null || Laminate.Is(inp.Package)) return 0;
        double most = LeadPitch() is var p and > 0 ? Math.Min(p - LineGap, Leadless ? Beside(Leadless && _pkg!.Roles!.Leads.ContainsKey("G1") ? "G1" : "") : p) : WidestLine, usual = inp.OnePath ? LeadLand() : most;       // one path has all the room there is, and a line as wide as its lead
        return Math.Max(LeadLand(), Math.Min(inp.GateLineMm > 0 ? inp.GateLineMm * 1e-3 : usual, most));
    }

    /// <summary>The widest a line beside the other device's can be, m.</summary>
    public static double WidestAtLead(Inputs inp) => LeadPitch() is var p and > 0 ? Math.Min(p - LineGap, Beside(Drains(_pkg?.Inside).Main)) : WidestLine;

    /// <summary>The widest line on a leadless package's pad that clears the pad beside it, m: such pads stand closer than its lines would like.</summary>
    private static double Beside(string lead)
    {
        if (!Leadless) return double.PositiveInfinity;
        var ends = ((JsonArray)_pkg!.Inside!["innerEnds"]!).OfType<JsonObject>().ToDictionary(e => (string)e["name"]!, e => (X: (double)e["x"]!, Y: (double)e["y"]!, W: (double)e["width"]!));
        if (!ends.TryGetValue(lead, out var at)) return double.PositiveInfinity;
        // pads with no role are in the package's own frame, their y where the roles' x is
        double pad = at.W, near = _pkg.PadsAt.Where(q => Math.Sign(q.Y) == Math.Sign(at.Y) && Math.Abs(q.X - at.X) > 1e-6).Select(q => Math.Abs(q.X - at.X)).DefaultIfEmpty(double.PositiveInfinity).Min();
        return Math.Max(pad, 2 * (near - pad / 2 - 0.25e-3));
    }
    /// <summary>What hides the dies and wires in the package in hand: its mould compound, or the ceramic of its frame and lid.</summary>
    internal static string Cover => _pkg?.MouldK > 0 ? "Mould compound" : "Alumina 96%";
    internal static bool Leadless => _pkg?.Roles is not null;

    /// <summary>The start of each first output line that the product's board holds: as wide as the line is, never narrower than the lead's land.</summary>
    public static IReadOnlyList<(double Width, double Degrees)> DrainLines(Inputs inp, OutputDesign d)
    {
        if (inp.PcbTechnology is null) return [];
        var degrees = Degrees(inp);
        var lines = new List<(double, double)>();
        if (d.Joined)
        {
            if (d.Common.FirstOrDefault(e => e.Kind == ElementKind.Line) is not { } first) return [];
            double wide = Math.Max(LeadLand(), Laminate.Width(inp.PcbTechnology, first.Z0));
            return [(wide, 0), (Math.Round(wide * 1e5) / 1e5, degrees(first.Z0) * ProductLine)];
        }
        foreach (var path in ((StarNetwork)d.Problem().Network).Paths)
        {
            if (path.Count < 2 || path[1].Kind != ElementKind.Line) return [];
            lines.Add((Math.Round(Math.Max(LeadLand(), Laminate.Width(inp.PcbTechnology, path[1].Z0)) * 1e5) / 1e5, degrees(path[1].Z0) * (ProductLine + UnderLead())));
        }
        return lines;
    }

    /// <summary>The board lines as they would be cut on the PCB technology: impedance, width and length.</summary>
    public static JsonObject LineTable(Inputs inp, Phase4 p)
    {
        var rows = new List<string[]>();
        if (inp.PcbTechnology is not null)
        {
            var degrees = Degrees(inp);
            foreach (var (name, lines) in p.Design.Paths.Select((q, k) => (q.Name, p.Design.Joined && k == 0 ? [] : q.Lines)).Append(("after the node", p.Design.Common)))
                foreach (var (l, i) in lines.Where(q => q.Kind == ElementKind.Line).Select((q, i) => (q, i)))
                    rows.Add([inp.OnePath ? $"{i + 1}" : $"{name} {i + 1}", F(l.Z0, "0.0"), F(l.Degrees, "0"), F(Laminate.Width(inp.PcbTechnology, l.Z0) * 1e3, "0.00"), F(l.Degrees / degrees(l.Z0) * 1e3, "0.0")]);
        }
        return Designer.Table(["Board line", "Ω", "°", "Wide mm", "Long mm"], ["", "", "", "", ""], [.. rows]);
    }

    private static string Shape(OutputSpec s) => string.Join("|", OutputOptimizer.Names(s)) + (s.Joined ? "|joined" : "");

    public static Phase4 Compute(Inputs inp, Heavy h, JsonNode? state)
    {
        var (spec, room, lead) = Spec(inp, h, held: Held(state));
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
        var fs = inp.BandRanges.SelectMany(b => Evaluator.Linspace(b.Low, b.High, 5)).ToArray();
        var d = OutputOptimizer.Build(spec, x);
        if (inp.Joined) (d, source) = (InPackage(inp, spec, d, state, shape + "|" + inp.HeavyKey()), "joined in the package");
        else if (inp.OwnLines.Count > 0)
        {
            var (typed, why) = Typed(inp, spec, d, shape + "|" + inp.HeavyKey() + string.Join(",", inp.OwnLines) + string.Join(",", held(state)));
            (d, source) = typed is null ? (d, source + "; " + why) : (typed, "the lines as typed");
        }
        static IEnumerable<string> held(JsonNode? state) => (Held(state) ?? []).Select(h => h.Key + h.Value);
        var (worst, pk, _, g) = OutputOptimizer.Judge(d, fs, true);
        double target = d.SpecifiedPeak / TwoWay.Lambda(inp.OboDb), avg = double.PositiveInfinity;
        var signal = inp.Distribution;
        for (int fi = 0; fi < g.Nf; fi++) avg = Math.Min(avg, g.AverageEfficiency(fi, target, signal).Efficiency);
        var currents = WireHeat.Currents(d, g, signal, target);
        var bb = d.Paths.Select(p =>
        {
            double ish = currents.FirstOrDefault(c => c.Array == $"{p.Name} shunt")?.AverageRf ?? 0;
            return Baseband.Report(p, d.Centre, 1e6, Math.Max(1.3e9, 2.5 * Spacing(inp)), 6000, 1.0, 0, ish, target, avg);
        }).ToArray();
        var sl = d.Paths.Select(p => p.ShuntInductance(d.Centre, d.Centre)).ToArray();
        var notes = new List<string>();
        if (d.Main.Bias.RfCapWarning(d.Centre, spec.Low, spec.High) is { } w) notes.Add(w);
        var res = new Phase4(spec, d, g, source, worst, pk, avg, bb, sl, currents, Spacing(inp), notes, room, lead);
        res = WithPhysical(res, state) is { } phys ? res with { PhysicalAvg = WorstAverage(inp, phys) } : res;
        Temperatures.Settle(inp, h, res, state);
        return res;
    }

    private static (string Key, DriveLaw Law)? _typedLaw;

    /// <summary>The design with its lines as typed, the peaking drive's phase, slope and turn-on fitted to them; or why the rows are not a network.</summary>
    private static (OutputDesign? Design, string? Why) Typed(Inputs inp, OutputSpec spec, OutputDesign d, string key)
    {
        IReadOnlyList<Element> Of(string whose) => [.. inp.OwnLines.Where(l => l.Of == whose).Select(l => Element.Line(l.Z, l.Deg, spec.Centre, spec.LineQ))];
        if (inp.OnePath) return (d with { Main = d.Main with { Lines = Of(inp.First.Path.Id) } }, null);
        var (main, peaking, common) = (Of("main"), Of("peaking"), Of("after the node"));
        if (main.Count != spec.Main.Lines || peaking.Count != spec.Peaking.Lines || common.Count == 0)
            return (null, $"typed lines not used: {spec.Main.Lines} for main, {spec.Peaking.Lines} for peaking and one or more after the node");
        d = d with { Main = d.Main with { Lines = main }, Peaking = d.Peaking with { Lines = peaking }, Common = common };
        return (Driven(spec, d, key), null);
    }

    /// <summary>The peaking drive's phase, slope and turn-on fitted to a network whose lines are given.</summary>
    private static OutputDesign Driven(OutputSpec spec, OutputDesign d, string key)
    {
        if (_typedLaw is { } had && had.Key == key) return d with { PeakingDrive = had.Law };
        var fs = OutputOptimizer.FrequenciesOf(spec, 3);
        double Score(DriveLaw law) { var (worst, pk, mean, _) = OutputOptimizer.Judge(d with { PeakingDrive = law }, fs, false); return worst + 0.15 * mean - 0.25 * Math.Max(0, -spec.PeakToleranceDb - pk); }
        var laws = from phase in Enumerable.Range(0, 24) from slope in new[] { -160.0, -80, 0, 80, 160 } select d.PeakingDrive with { PhaseDeg = 15 * phase, PhaseSlopeDeg = slope };
        var (law, best) = laws.Select(l => (l, s: Score(l))).MaxBy(q => q.s);
        for (double step = 1; step > 0.1; step /= 2)
            foreach (var to in new Func<DriveLaw, double, DriveLaw>[] { (l, s) => l with { PhaseDeg = l.PhaseDeg + 8 * s }, (l, s) => l with { PhaseSlopeDeg = l.PhaseSlopeDeg + 40 * s }, (l, s) => l with { TurnOn = Math.Clamp(l.TurnOn + 0.05 * s, 0.1, 0.8) } })
                foreach (int way in new[] { 1, -1 })
                    while (Score(to(law, way * step)) is var s && s > best + 1e-6) (law, best) = (to(law, way * step), s);
        _typedLaw = (key, law);
        return d with { PeakingDrive = law };
    }

    /// <summary>The line on the passive die, as typed.</summary>
    internal static PackageCombiner? Combiner(Inputs inp) => inp.Joined ? new(inp.IpdWidth, inp.IpdLength, inp.IpdShift) : null;

    /// <summary>The design with its paths joined in the package: the wires as Simulate wires found them (an estimate until then), the line on its die, and the
    /// board's lines after the one lead as typed.</summary>
    private static OutputDesign InPackage(Inputs inp, OutputSpec spec, OutputDesign d, JsonNode? state, string key)
    {
        var ph = state?["p4phys"] is JsonObject o && (string?)o["shape"] == Shape(spec) ? o : null;
        var names = (ph?["names"] as JsonArray ?? []).Select(x => (string?)x).ToList();
        double L(string name, double other) => names.IndexOf(name) is int i and >= 0 ? (double)ph!["L"]![i]! : other;
        double mutual = ph?["M"] is JsonArray m && m.Count > 1 ? (double)m[1]! : 0;
        IReadOnlyList<Element> board = [.. inp.OwnLines.Where(l => l.Of == "after the node").Select(l => Element.Line(l.Z, l.Deg, spec.Centre, spec.LineQ))];
        if (board.Count < 2) board = [Element.Line(20, 40, spec.Centre, spec.LineQ), Element.Line(32, 60, spec.Centre, spec.LineQ)];
        d = PackageCombiner.Join(d, Combiner(inp)!.Elements(spec.Centre, Laminate.Microstrip, 40), (L("main series", 0.7e-9), L("main onward", 0.7e-9), L("peaking series", 0.3e-9)), L("peaking shunt", d.Peaking.ShuntL), mutual, board);
        return Driven(spec, d, string.Join("|", key, d.Main.SeriesL, d.Peaking.ShuntL, mutual, inp.IpdWidth, inp.IpdLength) + string.Join(",", d.Main.Lines.Concat(d.Common)));
    }

    /// <summary>The buttons: Optimize the picked arrangement; Compare runs every arrangement the room allows.</summary>
    public static JsonObject? Act(string action, Inputs inp, Heavy h, JsonNode? id, JsonNode? state, JsonObject set, JsonArray messages)
    {
        if (action is not ("optimize" or "compareArr")) return null;
        var kept = new JsonObject();
        var picked = Spec(inp, h);
        if (action == "optimize")
        {
            const string what = "Optimizing wires, capacitors and board lines over the band";
            Designer.Say(what, 0);
            // in a package: what the wires should be, the wires drawn, then the lines round the wires there are
            bool drawn = Designer.Host is not null && Designer.Staging is not null && _pkg?.Inside is not null && _pkg.Laminate is null && picked.Room is null;
            var r = OutputOptimizer.Search(picked.Spec, inp.Starts, 60, drawn ? 150 : 300, progress: f => Designer.Say(what, drawn ? 0.3 * f : f));
            JsonObject P4(OutputSpec spec, OutputSearch q, JsonObject? held) => new()
            {
                ["shape"] = Shape(spec), ["x"] = new JsonArray([.. q.Best.X.Select(v => (JsonNode)JsonValue.Create(v))]),
                ["spread"] = q.Spread, ["arr"] = inp.Arrangement, ["held"] = held,
            };
            kept["p4"] = P4(picked.Spec, r, null);
            if (drawn)
            {
                var first = state is JsonObject old ? (JsonObject)old.DeepClone() : new JsonObject();
                first["p4"] = kept["p4"]!.DeepClone();
                if (Physical(inp, h, id, first, set, messages, design: true)?["p4phys"] is JsonObject phys)
                {
                    var names = (phys["names"] as JsonArray)!.Select(n => (string)n!).ToList();
                    var held = new JsonObject();
                    for (int k = 0; k < names.Count; k++) if (!OnGate(names[k])) held[names[k]] = (double)phys["L"]![k]!;
                    if (phys["M"] is JsonArray m) foreach (var (q, k) in inp.Paths.Select((q, k) => (q.Path.Id, k))) held[$"{q} mutual"] = (double)m[k]!;
                    var with = Spec(inp, h, held: held).Spec;
                    r = OutputOptimizer.Search(with, inp.Starts, 60, 300, progress: f => Designer.Say(what, 0.4 + 0.6 * f));
                    kept["p4"] = P4(with, r, held);
                    phys["shape"] = Shape(with);
                    kept["p4phys"] = phys.DeepClone();
                    kept["emLoops"] = null;
                }
            }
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
        var paths = d.Paths;
        var off = paths.Where(q => q.HasShunt && !q.Decoupling.On).Select(q => q.Name).ToList();
        if (off.Count > 0)
        {
            var b = p.Baseband[paths[0].Decoupling.On ? paths.Count - 1 : 0];
            if (b.Peaks.FirstOrDefault() is { } first)
                p.Notes.Add($"{string.Join(", ", off)}: with a shunt L and no baseband network, the blocking capacitor and the bias lines resonate at {Designer.Fq(first.Frequency)}.");
        }
        if (state?["p4arrNote"] is JsonValue an && ((string?)an ?? "").Length > 0) p.Notes.Add((string)an!);
        var info = new List<string> { p.Source, p.LeadSource };
        if (p.RoomProblem is { } room) info.Add(char.ToUpperInvariant(room[0]) + room[1..]);
        if (inp.Paths.Any(q => q.BbMode == "by package"))
            info.Add(inp.Package.Trim().Length == 0 ? "Baseband net: on, no package named"
                : $"Baseband net by package: {(_pkg?.Video ?? true ? "on, video leads" : "off, no video leads")}");
        foreach (var (path, (tot, res)) in inp.Paths.Zip(p.ShuntL, (a, b) => (a.Path.Label, b)))
            info.Add(double.IsFinite(tot) && tot < 1e3 * res ? $"{path}: shunt L {F(tot * 1e9, "0.00")} nH, resonant {F(res * 1e9, "0.00")} nH (×{F(tot / res, "0.00")})" : $"{path}: no shunt L");
        if (p.Spec.One is { } one)
        {
            var miss = OutputOptimizer.Loads(d, one, [.. inp.BandRanges.SelectMany(q => new[] { q.Low, (q.Low + q.High) / 2, q.High }).Distinct()]).MaxBy(q => q.Vswr);
            info.Add($"Load wanted {Designer.Z(one.Load)} Ω; furthest at {Designer.Fq(miss.Frequency)}: {Designer.Z(miss.Load)} Ω, VSWR {F(miss.Vswr, "0.00")}");
        }
        else info.Add($"Node {Designer.Z(d.NodeLoad(d.Centre))} Ω at {Designer.Fq(d.Centre)}");
        if (inp.BiasCL <= 0 && inp.BiasLines > 0) info.Add($"RF cap {F(inp.BiasC * 1e12, "0.#")} pF needs {F(Decoupling.SelfLFromResonance(inp.BiasC, d.Centre) * 1e9, "0.000")} nH");
        if (p.PhysicalAvg is not null) info.Add($"Wires simulated: dies and capacitors {F(DieTechnology.Pads(inp) * 1e3, "0.###")} mm high, loops {F(Loop * 1e3, "0.#")} mm, assumed");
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
        for (int k = 0; k < inp.Paths.Count; k++)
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

    /// <summary>One array of <paramref name="n"/> wires for the temperature host call.</summary>
    private static JsonObject HotWires(string array, int n, double mil, double metres, ArrayCurrent c, bool cw, double width, double loop) => new()
    {
        // in moulding compound a wire cools through it too; its mean height is most of its loop over the die
        ["mouldK"] = _pkg?.MouldK ?? 0, ["pitch"] = Math.Max(width - 2 * PadMargin, 0.1e-3) / n, ["height"] = 0.1e-3 + 0.6 * loop,
        ["name"] = $"{array}#{n}", ["diameter"] = mil * 25.4e-6, ["length"] = metres, ["count"] = (double)n, ["material"] = "Gold",
        ["startC"] = 150.0, ["endC"] = 110.0, ["dc"] = cw ? c.PeakDc : c.AverageDc,
        ["rf"] = new JsonArray(new JsonObject { ["freq"] = c.Frequency, ["peak"] = cw ? c.PeakRf : c.AverageRf }),
    };

    /// <summary>The width of the pad an array stands on, m.</summary>
    private static double Width(Inputs inp, Phase4 p, string array) => inp.PathOf(array) is var q ? PackagedPlacement.DiesWidth(p.Design.Paths[q.Path.Index].Mm, inp.DieMmPerMm, Math.Max(1, q.Dies)) : 0;

    /// <summary>The fewest wires of an array that stay under the wire limit, or <see cref="LeastWires"/> where nothing answers.</summary>
    private static int CoolWires(Inputs inp, Phase4 p, JsonNode? id, string array, double mil, double metres, double loop)
    {
        if (p.Currents.FirstOrDefault(q => q.Array == array) is not { } c || Designer.Host is null) return LeastWires;
        bool cw = inp.TempAt == "CW peak";
        const int most = 24;
        try
        {
            var reply = Designer.Host(id, new JsonObject { ["call"] = "temperature", ["traces"] = new JsonArray(),
                ["wires"] = new JsonArray([.. Enumerable.Range(LeastWires, most - LeastWires + 1).Select(n => (JsonNode)HotWires(array, n, mil, metres, c, cw, Width(inp, p, array), loop))]) });
            var t = (reply["wires"] as JsonArray ?? []).OfType<JsonObject>().ToDictionary(o => (string?)o["name"] ?? "", o => o["tempC"] is JsonValue v && v.TryGetValue(out double d) ? d : double.PositiveInfinity);
            for (int n = LeastWires; n <= most; n++) if (t.TryGetValue($"{array}#{n}", out double at) && at <= inp.WireLimit - WireHeadroom) return n;
            return t.Count > 0 ? most : LeastWires;
        }
        catch (InvalidOperationException) { return LeastWires; }
    }
    private const double Clear = 0.90, Loaded = 1.4;   // assumed: how far below the band the output resonates; a device's output capacitance with Cgd and its lead, over Cds
    private const double WireHeadroom = 15;   // °C, assumed: the model's currents run a little over level 1's

    /// <summary>Wire arrays and the drain feed at average power (or CW at peak), through the temperature host call.</summary>
    public static JsonObject Heat(Inputs inp, Phase4 p, JsonNode? id, List<string> worst, JsonNode? state = null)
    {
        var loops = Loops(p, state);
        bool cw = inp.TempAt == "CW peak";
        var wires = new JsonArray();
        var rows = new List<(string Name, int Count, double Mil, double Mm, ArrayCurrent C, bool Shunt)>();
        foreach (var (array, count, mil, mm) in inp.Wires)
        {
            var c = p.Currents.FirstOrDefault(q => q.Array == array);
            if (c is null) continue;
            bool shunt = array.EndsWith("shunt", StringComparison.Ordinal);
            rows.Add((array, count, mil, mm, c, shunt));
            foreach (int n in new[] { count, (int)Math.Ceiling(count * 1.5), 2 * count }) wires.Add(HotWires(array, n, mil, mm * 1e-3, c, cw, Width(inp, p, array), loops.GetValueOrDefault(array, Loop)));
        }
        // the drain feed: its DC, and the RF where the shorted line carries most, V/(Z0 sin θ), per line
        var traces = new JsonArray();
        int lines = Math.Max(1, inp.BiasLines);
        foreach (var (path, k, deg) in inp.Paths.Select(q => (q.Path.Id, q.Path.Index, q.Bias)))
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
        double[] ropt = [.. d.Paths.Select((_, k) => d.Supply(k) / d.PeakCurrents[k])];
        var rows = new List<string[]>();
        var worst = new (double Points, double F)[d.Paths.Count];
        foreach (double f in new[] { p.Spec.Low, d.Centre, p.Spec.High })
            foreach (int n in new[] { 2, 3 })
            {
                var pt = net.At(n * f);
                string cost = "";
                if (n == 2)
                {
                    for (int k = 0; k < d.Paths.Count; k++) if (DrainHarmonics.CostOverCds(pt.Z[k, k], ropt[k], d.Paths[k].Cds, 2 * f) is var over && over > worst[k].Points) worst[k] = (over, f);
                    cost = string.Join(" / ", d.Paths.Select((_, k) => F(DrainHarmonics.Cost(pt.Z[k, k], ropt[k]), "0")));
                }
                rows.Add([$"{Designer.Fq(f)} × {n}", .. d.Paths.Select((_, k) => Designer.Z(pt.Z[k, k])), cost]);
            }
        foreach (var (name, k) in d.Paths.Select((q, k) => (Designer.Cap(q.Name), k)))
            if (worst[k].Points >= 1)
                p.Notes.Add($"{name}, 2nd harmonic, the network costs about {F(worst[k].Points, "0")} point{(Math.Round(worst[k].Points) == 1 ? "" : "s")} more than Cds alone at {Designer.Fq(worst[k].F)}.");
        return Designer.Table(["At", .. d.Paths.Select(q => $"{Designer.Cap(q.Name)} Ω"), "2nd, pts"], [.. Enumerable.Repeat("", d.Paths.Count + 2)], [.. rows]);
    }

    // ── R-doh10-8: the wires made physical (§8.3) ─────────────────────────────────

    private const int LeastWires = 3;

    /// <summary>Gives an array another number of wires, in the table it is a row of: gate rows, those of a 2nd harmonic capacitor and drain rows have one each, and a row number of one means another array in the next.</summary>
    internal static void SetCount(Inputs inp, string array, int count)
    {
        string path = array[..array.IndexOf(' ')];
        if (array.EndsWith(" 2f0", StringComparison.Ordinal)) { int i = inp.Gate2f0.FindIndex(r => r.Device == path); inp.Gate2f0[i] = inp.Gate2f0[i] with { Count = count }; }
        else if (OnGate(array)) { int i = inp.InParts.FindIndex(r => r.Device == path); inp.InParts[i] = inp.InParts[i] with { Count = count }; }
        else { int i = inp.Wires.FindIndex(r => r.Array == array); inp.Wires[i] = inp.Wires[i] with { Count = count }; }
    }
    private const double Loop = 0.3e-3, PadIn = 0.14e-3, PadMargin = 0.1e-3;   // assumed, said on screen
    private static readonly string[] PhysArrays = ["main series", "main shunt", "peaking series", "peaking shunt"];

    /// <summary>
    /// Make physical, then simulate (one button): every wire array of both paths as ONE wBond, so the coupling between the
    /// main's and the peaking device's wires, and between series and shunt wires, is kept. The geometry is the room
    /// check's: wires from each die's drain edge to its lead's inner end and to its Cshunt bar. circuitRF's S-parameter run
    /// of that wBond (the simulate host call; its field solve is the wBond's own) gives each array's inductance and the
    /// coupling between them. The evaluator then takes the self values; coupling between the paths is shown, not evaluated.
    /// </summary>
    /// <param name="design">Part of Optimize: the series wires are what the die plan gives, and only the shunt and gate wires are sized.</param>
    public static JsonObject? Physical(Inputs inp, Heavy h, JsonNode? id, JsonNode? state, JsonObject set, JsonArray messages, bool design = false, bool gatesOnly = false,
        IReadOnlyDictionary<string, double>? grow = null)
    {
        if (Designer.Host is null || Designer.Staging is null) { messages.Add(Designer.Msg("error", "Simulate wires runs inside circuitRF.")); return null; }
        if (_pkg?.Inside is not { } inside) { messages.Add(Designer.Msg("error", "Simulate wires needs a package type.")); return null; }
        string staging = Designer.Staging, pkgType = _pkg.Type;
        var arr = ArrOf(inp.Arrangement);
        double mainMm = h.Mm[0], peakMm = h.Mm[^1];
        if (Parts(arr, inside, inp, mainMm, peakMm) is not { } parts) { messages.Add(Designer.Msg("error", $"{pkgType}: {(inp.OnePath ? "no drain lead" : "fewer than two drain leads")}.")); return null; }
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
            _ when inp.OnePath && name.EndsWith(" series", StringComparison.Ordinal) => p4.Design.Main.SeriesL,
            _ when inp.OnePath && name.EndsWith(" shunt", StringComparison.Ordinal) => p4.Design.Main.ShuntL,
            _ when inp.OnePath && name.EndsWith(" gate", StringComparison.Ordinal) => gates[0]!.Wanted,
            "main series" => p4.Design.Main.SeriesL, "main shunt" => p4.Design.Main.ShuntL,
            "peaking series" => p4.Design.Joined ? p4.Design.Common[0].L : p4.Design.Peaking.SeriesL, "peaking shunt" => p4.Design.Peaking.ShuntL,
            "main gate" => gates[0]!.Wanted, "peaking gate" => gates[1]!.Wanted,
            "main onward" => ((p4.Design.Main.Lines.LastOrDefault(e => e.Kind == ElementKind.Series))?.L) ?? 0,
            _ => Trap(inp, p4.Design, name[..name.IndexOf(' ')])!.Value.L,
        };
        var names = new List<string>();
        List<double> lengths = [], spans = [];
        // a loop asked for as low as possible stays there; what it lacks is made up by the number of wires and the span
        double High(int k) => inp.Low.Contains(names[k]) ? LoopMin : LoopMax;
        JsonArray Build(IReadOnlyList<double> loops)
        {
            var arrays = new JsonArray();
            names.Clear(); lengths.Clear(); spans.Clear();
            foreach (var (path, lead) in inp.Paths.Zip([drains.Main, drains.Peaking], (q, l) => (q.Path.Id, l)))
            {
                var die = rect[$"{path} die"];
                double x0 = (double)die["x"]!, w = (double)die["width"]!, sign = Math.Sign((double)ends[lead]["y"]!);
                double y0 = (double)die["y"]! + sign * ((double)die["height"]! / 2 - PadIn);
                int Count(string kind) => inp.Wires.FirstOrDefault(r => r.Array == $"{path} {kind}").Count;
                bool hasShunt = rect.ContainsKey($"{path} Cshunt");
                PartRect Whole(string whole) { var o = rect[whole]; return new(whole, (double)o["x"]!, (double)o["y"]!, (double)o["width"]!, (double)o["height"]!); }
                PartRect Rect(string part) => Whole($"{path} {part}");
                double aside = hasShunt ? PackagedPlacement.Beside(Rect("die"), Rect("Cshunt")) : 0;
                var share = aside != 0 ? PackagedPlacement.ShareBeside(Math.Max(1, Count("series")), Math.Max(1, Count("shunt")), aside, Leadless, w - 2 * PadMargin)
                    : PackagedPlacement.Share(Math.Max(1, Count("series")), hasShunt ? Math.Max(1, Count("shunt")) : 0);
                // joined in the package: the ends of the two drain pads that face each other hold the wires to the line between the dies
                (double X0, double Y0, double X1, double Y1)[]? into = null, onward = null;
                if (inp.Joined)
                {
                    int Of(string array) => Math.Max(1, inp.Wires.FirstOrDefault(r => r.Array == array).Count);
                    PartRect pd = Whole("peaking die"), side = Whole("peaking Cshunt");
                    var j = PackageCombiner.Feet(Whole("main die"), Whole("main line"), pd, sign, Of("main series"), Of(inp.Wires.Any(r => r.Array == "main onward") ? "main onward" : "main series"), Of("peaking series"), Of("peaking shunt"), PackagedPlacement.Beside(pd, side), PadMargin, PadIn);
                    if (path == "main") (into, onward) = (j.In, j.Onward); else share = (j.Series, j.Shunt);
                }
                var feet = aside != 0 ? PackagedPlacement.Sideways(Rect("die"), Rect("Cshunt"), share.Shunt, w - 2 * PadMargin, sign, PackagedPlacement.EndsKept(Leadless, inp.PathOf(path).Bb, share.Shunt.Length, Rect("Cshunt").H)) : null;
                foreach (var (kind, y1, z1, at) in new[] { ("series", PackagedPlacement.LeadFoot((double)ends[lead]["y"]!, (double)ends[lead]["height"]!, Leadless), leadTop, share.Series),
                                                              ("shunt", rect.TryGetValue($"{path} Cshunt", out var cs) ? (double)cs["y"]! : double.NaN, DieTechnology.Pads(inp), share.Shunt) })
                {
                    if (double.IsNaN(y1) || into is not null) continue;
                    var row = inp.Wires.FirstOrDefault(r => r.Array == $"{path} {kind}");
                    if (row.Count < 1) continue;
                    Add(kind, row.Count, row.Mil, y0, y1, z1, at);
                }
                if (into is not null)
                {
                    var row = inp.Wires.FirstOrDefault(r => r.Array == "main series");
                    Sides("series", row.Mil, into);
                    Sides("onward", row.Mil, onward!);
                }
                double gateY = (double)die["y"]! - sign * ((double)die["height"]! / 2 - PadIn);
                int second = inp.Trap(path)?.Count ?? 0;
                if (rect.TryGetValue($"{path} Cin", out var ci) && inp.InParts.FirstOrDefault(r => r.Device == path) is { Count: > 0 } g)
                {
                    double foot = inp.InPkgPads == 2 ? PackagedPlacement.PadCentre((double)ci["height"]!) : PackagedPlacement.InFoot((double)ci["height"]!);
                    Add("gate", g.Count, g.Mil, gateY, (double)ci["y"]! + sign * foot, DieTechnology.Pads(inp), PackagedPlacement.Share(g.Count, second).Series);
                }
                if (second > 0 && rect.TryGetValue($"{path} C2f0", out var c2))
                    Add("2f0", second, inp.Trap(path)!.Value.Mil, gateY, (double)c2["y"]!, DieTechnology.Pads(inp),
                        PackagedPlacement.Share(inp.InPkg == "none" ? Count("series") : inp.InParts.First(r => r.Device == path).Count, second).Shunt);

                // wires from die to die, wherever their feet are
                void Sides(string kind, double mil, (double X0, double Y0, double X1, double Y1)[] stand)
                {
                    double zt = DieTechnology.Pads(inp) + (loops.Count > names.Count ? loops[names.Count] : Loop), d = mil * 25.4e-6;
                    arrays.Add(new JsonObject
                    {
                        ["Name"] = $"{path} {kind}",      // the line between the dies is the series wires' far end and the onward ones' near one
                        ["StartLanding"] = PackagedPlacement.LandingWord(kind == "onward"), ["EndLanding"] = PackagedPlacement.LandingWord(kind == "series"),
                        ["Wires"] = new JsonArray([.. stand.Select(f => (JsonNode)new JsonObject
                        {
                            ["DiameterNm"] = Nm(d), ["Material"] = "Gold", ["FootLengthNm"] = Nm(2 * d),
                            ["Points"] = new JsonArray([.. BondLoop.Arch((f.X0, f.Y0, DieTechnology.Pads(inp)), (f.X1, f.Y1, DieTechnology.Pads(inp)), zt).Select(p => (JsonNode)Pt(p.X, p.Y, p.Z))]),
                        })]),
                    });
                    names.Add($"{path} {kind}");
                    double span = stand.Average(f => Math.Sqrt((f.X1 - f.X0) * (f.X1 - f.X0) + (f.Y1 - f.Y0) * (f.Y1 - f.Y0)));
                    spans.Add(span);
                    lengths.Add(BondLoop.Length(BondLoop.Arch((0, 0, DieTechnology.Pads(inp)), (span, 0, DieTechnology.Pads(inp)), zt)));
                }

                void Add(string kind, int count, double mil, double y0, double y1, double z1, double[] at)
                {
                    double zt = Math.Max(DieTechnology.Pads(inp), z1) + (loops.Count > names.Count ? loops[names.Count] : Loop);
                    var wires = new JsonArray();
                    if (kind == "shunt" && feet is not null) y0 -= PackagedPlacement.SideFoot(Leadless) * sign;
                    for (int i = 0; i < count; i++)
                    {
                        double x = x0 + (at[i] - 0.5) * (w - 2 * PadMargin), x1 = x, yEnd = y1;
                        if (kind == "shunt" && feet is not null) (x, x1, yEnd) = feet[i];
                        if (kind == "series") x1 = PackagedPlacement.OnLead(x, x0 + (at.Min() - 0.5) * (w - 2 * PadMargin), x0 + (at.Max() - 0.5) * (w - 2 * PadMargin), (double)ends[lead]["x"]!, (double)ends[lead]["width"]!);
                        if (kind == "series" && _pkg!.PadsOf.TryGetValue(lead, out var pads)) x1 = PackageFrame.OnPads(pads, x, x0 + (at.Min() - 0.5) * (w - 2 * PadMargin), x0 + (at.Max() - 0.5) * (w - 2 * PadMargin));
                        double d = mil * 25.4e-6;
                        wires.Add(new JsonObject
                        {
                            ["DiameterNm"] = Nm(d), ["Material"] = "Gold", ["FootLengthNm"] = Nm(2 * d),
                            ["Points"] = new JsonArray([.. BondLoop.Arch((x, y0, DieTechnology.Pads(inp)), (x1, yEnd, z1), zt).Select(p => (JsonNode)Pt(p.X, p.Y, p.Z))]),
                        });
                    }
                    arrays.Add(new JsonObject
                    {
                        ["Name"] = $"{path} {kind}", ["StartLanding"] = PackagedPlacement.LandingWord(false), ["EndLanding"] = PackagedPlacement.LandingWord(z1 != DieTechnology.Pads(inp)), ["Wires"] = wires,
                    });
                    names.Add($"{path} {kind}");
                    // sideways wires differ in length: the middle of them stands for the array
                    var (away, end) = kind == "shunt" && feet is not null ? (feet.Average(q => Math.Abs(q.X1 - q.X0)), feet.Average(q => q.Y1)) : (0, y1);
                    spans.Add(Math.Sqrt(away * away + (end - y0) * (end - y0)));
                    lengths.Add(BondLoop.Length(BondLoop.Arch((0, y0, DieTechnology.Pads(inp)), (away, end, z1), zt)));
                }
            }
            return arrays;
        }
        string stem = inp.OnePath ? "amplifier-wires" : "pa-wires";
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
                ["FormatVersion"] = 1, ["GroundPlaneEnabled"] = true, ["IncludeCapacitance"] = false, ["OvermoldEr"] = _pkg?.MouldEr ?? 1,
                ["ReadoutFrequencyGHz"] = p4.Design.Centre / 1e9, ["OperatingTempC"] = 20, ["Arrays"] = arrays,
            }.ToJsonString());
            var cnl = new System.Text.StringBuilder($"; {pkgType}: every wire array{(inp.OnePath ? "" : " of both paths")}, one segment (PA Designer, Simulate wires)\n");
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
        Build([]);
        // while designing, the series wires are as short as their clearances allow and the network is fitted to them
        bool Free(int k) => inp.Joined && !gatesOnly && !OnGate(names[k]) || design && (gatesOnly ? !OnGate(names[k]) : (names[k].EndsWith("series", StringComparison.Ordinal) || inp.Joined));
        var kept = gatesOnly || grow is not null ? Loops(p4, state) : [];
        var target = names.Select(Old).ToArray();
        var hk = names.Select((_, k) => inp.Low.Contains(names[k]) ? LoopMin : kept.TryGetValue(names[k], out double was) && was > 0 ? was : Free(k) ? inp.ShuntLoop > 0 && names[k].EndsWith("shunt", StringComparison.Ordinal) ? inp.ShuntLoop : inp.DrainLoop : Loop).ToArray();
        if (Solve(hk) is not { } sol) return null;
        if (grow is not null)
        {
            // the loops as they are, some of them longer or shorter by what is asked, H; to a hundredth of a millimetre
            var (was, from, last) = (sol.L, hk, (H: hk, sol.L));
            double Miss(int k) => was[k] + grow.GetValueOrDefault(names[k]) - sol.L[k];
            for (int it = 0; it < 6 && Enumerable.Range(0, hk.Length).Any(k => grow.ContainsKey(names[k]) && Math.Abs(Miss(k)) > 0.005 * was[k]); it++)
            {
                var to = hk.Select((v, k) => !grow.ContainsKey(names[k]) ? v : Math.Round(Math.Clamp(v + Miss(k)
                    / (Math.Abs(v - last.H[k]) > 1e-6 && (sol.L[k] - last.L[k]) / (v - last.H[k]) is > 0 and var slope ? slope : 0.6 * sol.L[k] / (v + Loop)), LoopMin, High(k)) * 1e5) / 1e5).ToArray();
                if (to.SequenceEqual(hk)) break;
                last = (hk, sol.L);
                hk = to;
                if (Solve(hk) is not { } s) return null;
                sol = s;
            }
            return new JsonObject
            {
                ["loops"] = new JsonObject(names.Select((v, k) => KeyValuePair.Create(v, (JsonNode?)hk[k]))), ["was"] = new JsonObject(names.Select((v, k) => KeyValuePair.Create(v, (JsonNode?)from[k]))),
                ["grown"] = new JsonObject(names.Select((v, k) => KeyValuePair.Create(v, (JsonNode?)(sol.L[k] - was[k])))),
            };
        }
        var hPrev = hk.Select((v, k) => Free(k) || High(k) <= LoopMin ? v : v * 2 <= LoopMax ? v * 2 : Math.Max(LoopMin, v / 2)).ToArray();
        if (Solve(hPrev) is not { } solPrev) return null;
        (sol, solPrev) = (solPrev, sol); (hk, hPrev) = (hPrev, hk);   // the files on disk are the last solve's
        // at an end of its range, and wanting to go further
        bool Ended(int k) => hk[k] <= LoopMin && sol.L[k] > target[k] || hk[k] >= High(k) && sol.L[k] < target[k];
        for (int it = 0; it < (design && !gatesOnly ? 14 : names.Any(n => n.EndsWith(" 2f0", StringComparison.Ordinal)) ? 10 : 6) && Enumerable.Range(0, hk.Length).Any(k => !Free(k) && (Math.Abs(sol.L[k] / target[k] - 1) > 0.03 && !Ended(k) || Recount(k, false))); it++)
        {
            bool recounted = false;
            for (int k = 0; k < hk.Length; k++) recounted |= Recount(k, true);
            if (recounted) rect = Parts(arr, inside, inp, mainMm, peakMm)!.OfType<JsonObject>().ToDictionary(o => (string)o["name"]!, o => o);
            if (recounted)
            {
                // another number of wires starts its own secant, a fifth of a loop apart
                hPrev = hk.Select((v, k) => Free(k) || High(k) <= LoopMin ? v : Math.Clamp(v, Math.Min(0.3e-3, LoopMax / 2), Math.Min(1.2e-3, LoopMax / 1.2))).ToArray();   // free ones keep theirs
                if (Solve(hPrev) is not { } s0) return null;
                hk = hPrev.Select((v, k) => Free(k) || High(k) <= LoopMin ? v : 1.2 * v).ToArray();
                if (Solve(hk) is not { } s1) return null;
                (solPrev, sol) = (s0, s1);
                continue;
            }
            var next = new double[hk.Length];
            for (int k = 0; k < hk.Length; k++)
            {
                double slope = hk[k] == hPrev[k] ? 0 : (sol.L[k] - solPrev.L[k]) / (hk[k] - hPrev[k]);
                next[k] = Free(k) ? hk[k] : Math.Clamp(slope > 0 ? hk[k] + (target[k] - sol.L[k]) / slope : hk[k], LoopMin, High(k));
            }
            hPrev = hk; solPrev = sol; hk = next;
            if (Solve(hk) is not { } s2) return null;
            sol = s2;
        }
        // An array whose loop is at an end takes another number of wires while designing: fewer for more inductance (three at least: fewer run hot), more for less.
        // Returns whether it would (or did, with do).
        bool Recount(int k, bool make)
        {
            if (!design || Free(k)) return false;
            bool gate = OnGate(names[k]), second = names[k].EndsWith(" 2f0", StringComparison.Ordinal);
            string path = names[k][..names[k].IndexOf(' ')];
            int at = second ? inp.Gate2f0.FindIndex(r => r.Device == path) : gate ? inp.InParts.FindIndex(r => r.Device == path) : inp.Wires.FindIndex(r => r.Array == names[k]);
            int had = second ? inp.Gate2f0[at].Count : gate ? inp.InParts[at].Count : inp.Wires[at].Count;
            double width = (double)rect[$"{path} die"]["width"]!;
            int dies = Math.Max(1, inp.PathOf(path).Dies), room = PackagedPlacement.WiresThatFit(width, dies, (second ? inp.Gate2f0[at].Mil : gate ? inp.InParts[at].Mil : inp.Wires[at].Mil) * 25.4e-6), pad = room;
            if (second) room /= 2; else if (gate) room -= inp.Trap(path)?.Count ?? 0;
            if (!gate) room -= inp.Wires.FirstOrDefault(r => r.Array == $"{path} series").Count;
            // cool first: enough wires at the length they have, then the inductance by their span
            // a gate row's wires carry little: one of two stays at two
            int cool = gate ? Math.Min(had, LeastWires) : gatesOnly ? LeastWires : Math.Min(room, CoolWires(inp, p4, id, names[k], inp.Wires[at].Mil, lengths[k], hk[k]));
            if (had < cool) { if (make) SetCount(inp, names[k], cool); return true; }
            if (Math.Abs(sol.L[k] / target[k] - 1) <= 0.03 || hk[k] > LoopMin && hk[k] < High(k)) return false;
            if (!gate && !gatesOnly && sol.L[k] < target[k])
            {
                // far enough once the output resonates clear of the band: a longer span lengthens the series wires too, and costs efficiency
                double w1 = 2 * Math.PI * Clear * p4.Spec.Low, wanted = inp.OutRes > 0 ? target[k]   // a resonance asked for is made
                    : 1 / (w1 * w1 * Loaded * p4.Design.Paths[inp.PathOf(path).Path.Index].Cds) + 1 / (w1 * w1 * inp.Cshunt);
                return sol.L[k] < 0.97 * Math.Min(target[k], wanted) && Widen(path, Math.Min(target[k], wanted) / sol.L[k], spans[k], make);
            }
            int want = sol.L[k] < target[k] ? Math.Max(cool, Math.Min(had - 1, (int)(had * sol.L[k] / target[k]))) : Math.Min(room, Math.Max(had + 1, (int)Math.Ceiling(had * sol.L[k] / target[k])));
            if (want < LeastWires || want == had || want > had != sol.L[k] > target[k]) return false;
            if (!make) return true;
            SetCount(inp, names[k], want);
            if (second && inp.InPkg != "none" && inp.InParts.FindIndex(r => r.Device == path) is var fed && inp.InParts[fed].Count > pad - want) inp.InParts[fed] = inp.InParts[fed] with { Count = pad - want };
            return true;
        }
        // The blocking capacitors further from the dies, for a longer shunt wire, as far as the input side leaves room.
        bool Widen(string device, double ratio, double span, bool make)
        {
            if (inp.CapBeside && rect.TryGetValue($"{device} Cshunt", out var aside))
            {
                // beside its die it moves along the pad by itself, as far as the pad goes
                double edge = (inside["attachShape"] as JsonArray ?? []).OfType<JsonArray>().Select(q => Math.Abs((double)q[0]!)).DefaultIfEmpty(0).Max() - PadEdgeGap;
                double left = edge - Math.Abs((double)aside["x"]!) - (double)aside["width"]! / 2;
                double on = Math.Min(Math.Ceiling(Math.Clamp((ratio - 1) * span, 0.05e-3, 0.6e-3) / 0.05e-3 - 1e-9) * 0.05e-3, Math.Floor(left / 0.05e-3) * 0.05e-3);
                if (!(on > 1e-6)) return false;
                if (make) { var q = inp.PathOf(device); q.CapOut = Math.Round((Math.Max(inp.PartGap, q.CapOut) + on) * 1e6) / 1e6; }
                return true;
            }
            double room = double.PositiveInfinity;
            foreach (var (path, lead) in inp.Paths.Zip([drains.Main, drains.Peaking], (q, l) => (q.Path.Id, l)))
            {
                var last = rect.TryGetValue($"{path} Cin", out var ci) || rect.TryGetValue($"{path} C2f0", out ci) ? ci : rect[$"{path} die"];
                double sign = Math.Sign((double)ends[lead]["y"]!), y = sign * (double)last["y"]! - (double)last["height"]! / 2;
                foreach (var e in ends.Values.Where(e => Math.Sign((double)e["y"]!) == -sign && Math.Abs((double)e["x"]! - (double)last["x"]!) < 2e-3))
                    room = Math.Min(room, y - sign * (double)e["y"]! - (double)e["height"]! / 2 - inp.LeadKeep);
            }
            double more = Math.Min(Math.Ceiling(Math.Clamp((ratio - 1) * span, 0.05e-3, 0.6e-3)   // a loop's inductance follows its area
                 / 0.05e-3 - 1e-9) * 0.05e-3, Math.Floor(room / 0.05e-3) * 0.05e-3);
            if (!(more > 1e-6)) return false;
            if (make) inp.PartGap = Math.Round((inp.PartGap + more) * 1e6) / 1e6;
            return true;
        }
        if (design)
        {
            if (!gatesOnly) set["partGap"] = $"{F(inp.PartGap * 1e3, "0.###")} mm";
            if (!gatesOnly && inp.CapBeside) foreach (var q in inp.Paths) set[q.Path.With("capOut")] = $"{F(q.CapOut * 1e3, "0.###")} mm";
            inp.Keep(set, "wires", inp.Wires.Select(r => new JsonArray(r.Array, F(r.Count, "0"), F(r.Mil, "0.###"), F(names.IndexOf(r.Array) is int i and >= 0 ? lengths[i] * 1e3 : r.Mm, "0.##"))));
            if (inp.InPkg != "none")
                SetInParts(inp, set);
            SetTraps(inp, set);
        }
        int n = names.Count;
        var l = sol.L; var z = sol.Z;
        var rows = new JsonArray();
        for (int k = 0; k < n; k++)
        {
            int j = Enumerable.Range(0, n).Where(q => q != k).OrderByDescending(q => Math.Abs(z[k, q].Imaginary / Math.Sqrt(l[k] * l[q]))).DefaultIfEmpty(-1).First();
            double kk = j < 0 ? 0 : z[k, j].Imaginary / w0 / Math.Sqrt(l[k] * l[j]);
            bool off = !design && Math.Abs(l[k] / target[k] - 1) > 0.1;
            if (design) target[k] = l[k];   // the network is fitted to what the wires are
            rows.Add(new JsonArray(names[k], F(lengths[k] * 1e3, "0.00"), F(hk[k] * 1e3, "0.00") + (inp.Low.Contains(names[k]) ? " ALAP" : ""), F(target[k] * 1e9, "0.000"), F(l[k] * 1e9, "0.000") + (off ? " ✗" : ""),
                j < 0 ? "—" : $"{F(kk, "0.00")} to {names[j]}"));
            if (off) messages.Add(Designer.Msg("warning", $"{names[k]}: {F(l[k] * 1e9, "0.00")} nH at a {F(hk[k] * 1e3, "0.0")} mm loop, network wants {F(target[k] * 1e9, "0.00")} nH: " +
                (l[k] > target[k] ? "more or shorter wires" : names[k].EndsWith("shunt", StringComparison.Ordinal) ? "fewer wires, or the blocking capacitor further" : "fewer or longer wires") + "."));
        }
        if (OffPad(inside, parts) is { Count: > 0 } outside)
            messages.Add(Designer.Msg("warning", $"Not wholly on the exposed pad: {string.Join(", ", outside)}. Move the parts or take a larger package."));
        double Mutual(string path)
        {
            int a = names.IndexOf($"{path} series"), b = names.IndexOf($"{path} shunt");
            return a < 0 || b < 0 ? 0 : z[a, b].Imaginary / w0;
        }
        if (!design) messages.Add(Designer.Msg("info", $"Wires made physical: one wBond of {n} arrays, {pkgType}."));
        return new JsonObject
        {
            ["emLoops"] = null,     // a rematch's loops were for the wires before
            ["p4phys"] = new JsonObject
            {
                ["shape"] = Shape(p4.Spec), ["names"] = Designer.Strings(names), ["L"] = new JsonArray([.. l.Select(v => (JsonNode)JsonValue.Create(v))]),
                ["M"] = new JsonArray([.. inp.Paths.Select(q => (JsonNode)Mutual(q.Path.Id))]),
                ["rows"] = rows, ["files"] = $"{stem}.wBond, {stem}.cnl in the staging folder",
            },
        };
    }

    /// <summary>The second harmonic's table as the document keeps it.</summary>
    public static void SetTraps(Inputs inp, JsonObject set)
    {
        if (inp.Gate2f0.Any(r => r.On))
            inp.Keep(set, "gate2f0", inp.Gate2f0.Select(r => new JsonArray(r.Device, r.On ? "true" : "false", $"{F(r.C * 1e12, "0.##")} pF", F(r.Count, "0"), F(r.Mil, "0.###"), F(r.At, "0.##"))));
    }

    /// <summary>The input match's table as the document keeps it.</summary>
    public static void SetInParts(Inputs inp, JsonObject set) =>
        inp.Keep(set, "inParts", inp.InParts.Select(r => new JsonArray(r.Device, $"{F(r.C * 1e12, "0.##")} pF", F(r.Count, "0"), F(r.Mil, "0.###"), $"{F(r.L * 1e9, "0.###")} nH", $"{F(r.CLead * 1e12, "0.##")} pF")));

    /// <summary>The design with the physical wires' self inductances in place of the network's, or null when there are none
    /// for this shape.</summary>
    public static OutputDesign? WithPhysical(Phase4 p, JsonNode? state)
    {
        if (state?["p4phys"] is not JsonObject ph || (string?)ph["shape"] != Shape(p.Spec)) return null;
        if (p.Design.Joined) return p.Design;     // made of them already
        var names = (ph["names"] as JsonArray ?? []).Select(x => (string?)x).ToList();
        var l = (ph["L"] as JsonArray ?? []).Select(x => (double)x!).ToList();
        double Get(string name, double old) => names.IndexOf(name) is int i and >= 0 ? l[i] : old;
        double M(int k) => ph["M"] is JsonArray m && m.Count > k ? (double)m[k]! : 0;
        var d = p.Design;
        return d with { Paths = [.. d.Paths.Select((q, k) => q with { SeriesL = Get($"{q.Name} series", q.SeriesL), ShuntL = Get($"{q.Name} shunt", q.ShuntL), WireM = M(k) })] };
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

    /// <summary>The lowest and the highest a wire's loop is made, m. In a leadless package the wire rises over the die before it falls to a pad level with the
    /// die's own, so it needs the height to clear the die's edge.</summary>
    public static double LoopMin => Leadless ? 0.3e-3 : 0.1e-3;
    /// <summary>How high a loop may stand over a die, m: under the lid of an air cavity, or inside a leadless package's millimetre of mould.</summary>
    public static double LoopMax => Leadless ? 0.6e-3 : 2e-3;

    /// <summary>Make physical's loop height for each array of this shape (m), which packaged Place draws the wires with
    /// (DOH-13); empty when it has not run.</summary>
    /// <param name="rematched">With the drain loops a rematch on 3D made. Without: what the input was matched for, which a rematch leaves as it is.</param>
    public static Dictionary<string, double> Loops(Phase4 p, JsonNode? state, bool rematched = true)
    {
        var d = new Dictionary<string, double>();
        if (state?["p4phys"] is JsonObject ph && (string?)ph["shape"] == Shape(p.Spec) && ph["rows"] is JsonArray r)
            foreach (var row in r.OfType<JsonArray>())
                if ((string?)row[0] is { } name && double.TryParse(((string?)row[2])?.Split(' ')[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double mm)) d[name] = mm * 1e-3;
        // what a rematch on 3D made of them
        if (rematched && d.Count > 0 && state?["emLoops"] is JsonObject em && (string?)em["shape"] == Shape(p.Spec))
            foreach (var (name, v) in (JsonObject)em["loops"]!) if (d.ContainsKey(name)) d[name] = (double)v!;
        return d;
    }

    /// <summary>A rematch's loops as the state keeps them, for <see cref="Loops"/>.</summary>
    public static JsonObject Kept(Phase4 p, JsonNode loops) => new() { ["shape"] = Shape(p.Spec), ["loops"] = loops.DeepClone() };

    /// <summary>The physical wires' table: old and new inductance and the strongest coupling of each array.</summary>
    public static JsonObject PhysTable(JsonNode? state, Phase4 p)
    {
        var rows = new List<string[]>();
        if (state?["p4phys"] is JsonObject ph && (string?)ph["shape"] == Shape(p.Spec) && ph["rows"] is JsonArray r)
            rows.AddRange(r.OfType<JsonArray>().Select(a => a.Select(x => (string?)x ?? "").ToArray()));
        var loops = Loops(p, state);
        foreach (var row in rows) if (loops.TryGetValue(row[0], out double now) && F(now * 1e3, "0.00") is var mm && mm != row[2].Split(' ')[0]) row[2] = $"{row[2]} → {mm} on 3D";
        return Designer.Table(["Array", "Length mm", "Loop mm", "Network nH", "wBond nH", "Strongest k"], ["", "", "", "", "", ""], [.. rows]);
    }

    public static Complex[,] ZFromS(Complex[] s, int n, double z0)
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
        var d = new PlotData(payload).Axis("freq", "Hz", fs);
        foreach (var (q, b) in inp.Paths.Zip(p.Baseband)) d.Real(q.Path.Label, ["freq"], b.Ohms, "Ω");
        var markers = new JsonArray();
        foreach (var (name, b) in inp.Paths.Zip(p.Baseband, (q, b) => (q.Path.Label, b)))
            foreach (var pk in b.Peaks.Where(q => q.Ohms > 1).Take(3)) markers.Add(new JsonObject { ["trace"] = name, ["x"] = pk.Frequency });
        views["baseband"] = d.View(new JsonObject
        {
            ["title"] = "|Z| at the generators; marked: resonances", ["x"] = new JsonObject { ["label"] = "Frequency" }, ["freqUnit"] = Designer.FrequencyUnit,
            ["y"] = new JsonObject { ["label"] = "|Z| (dB re 1 Ω)", ["min"] = -40, ["max"] = 60 },
            ["traces"] = new JsonArray([.. inp.Paths.Select(q => (JsonNode)new JsonObject { ["cube"] = q.Path.Label, ["label"] = q.Path.Label, ["y"] = "db20" })]),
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
