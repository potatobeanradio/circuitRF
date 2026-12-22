// The panel's parameters as the library's inputs. Nothing is computed here but unit conversion and defaults.
using System.Globalization;
using System.Text.Json.Nodes;
using CircuitRF.Doherty;

namespace CircuitRF.Doherty.Plugin;

/// <summary>One row of the bands table: the name picked (or "typed") and the edges, with the row's problem if any.</summary>
internal sealed record BandRow(string Band, double Low, double High, string LowText, string HighText, string? Problem);

/// <summary>One candidate row.</summary>
internal sealed record CandidateRow(string Name, ArchitectureSpec Spec, bool On, JsonArray Cells);

/// <summary>One row of the chain table (§7.1): a segment of a path, listed from the device outwards.</summary>
internal sealed record ChainRow(string Path, string Segment, string State, string Is, double Value, double Deg, string Extra, bool Access);

internal sealed class Inputs
{
    public JsonObject Raw = new();
    public double Power, OboDb, PaprDb, AclrDbc, EvmPercent, Floor, TolDb, Vswr, WireLimit, TraceRise;
    public string PowerIs = "average", Signal = "NR 100 MHz", Together = "one band at a time", InputMode = "", Stages = "final only", Build = "", Package = "", Baseband = "", TempAt = "";
    public List<BandRow> Bands = [];
    public string ProcessName = "48 V GaN", Supplies = "one";
    public double Vdd, Density, RoptMm, Imax, Cds;
    public double LossDb, RollOffDb, SdDensity, SdLoss, SdRollOff, Confidence;
    public string RollOffFrom = "estimate", Compression = "neither";
    public bool DieRow;
    public List<DieProduct> Products = [];
    public int MaxPar;
    public double Oversize, CapMm;
    public List<double> Existing = [];
    public string? ExistingProblem;
    public string AlphaMode = "classic", Branch = "auto", Law = "class C", Path = "direct", CentreMode = "best", Knee = "ideal";
    /// <summary>§6.5's family (DOH-14) and, for the three-way, its devices' sizes (relative peak currents).</summary>
    public string Family = "two-way";
    public double[] Sizes3 = [21, 39, 54];
    public string? Sizes3Problem;
    public ArchitectureFamily FamilyOf(string f) => f == "3-way tapped" ? ArchitectureFamily.ThreeWayTapped : ArchitectureFamily.TwoWay;
    public double Alpha, Nu, ThetaPm, Node, Slope, F0;
    public int Sections, TryRow, LoadRow;
    public List<CandidateRow> Candidates = [];
    public bool Compare;
    public double GainDb, FinalEff, InterstageDb, DriverDensity;
    // DOH-13: the driver's width (0: from the budget), the load slider (0 max η, 1 max P), and a Doherty driver by reference.
    public double DrvMm, DrvLoad = 0.3;
    public JsonObject? DriverDoc;
    public double Drive, F;
    public string View92 = "at output power";
    // Phase 3 (DOH-5): the level-1 device per mm, the input match, the dies and the output chain.
    public double GmMm, CgsMm, CgdMm, RinMm, RoffMm, GateL, DrainL, GateBridge;
    public int MainDies, PeakDies;
    public string InMatch = "Cgs only";
    public List<ChainRow> Chain = [];
    // Phase 3 (DOH-6): the nonlinear model, its scaling and the level-2 extraction.
    public double? DeviceMaxFingers;
    public string LoadPullFile = "";
    public double LoadPullMm;
    public string Model = "", Device = "", Leads = "scale with fingers", Levels = "ideal only";
    public int FingerStep = 2, ExLoads = 4, ExPoints = 14;
    public double MainVgs = -2.6, PeakVgs = -7, MainSwing = 6.5, PeakSwing = 12;
    // Phase 4 (DOH-10): the arrangement, Cshunt and the baseband network, bias lines, wires and the search.
    public string Arrangement = "series and shunt wires", Room = "from package", BbMainMode = "by package", BbPeakMode = "by package";
    /// <summary>The parts inside the package, for the room check: die length along the lead per mm of gate, the die's and a
    /// capacitor bar's depth (m).</summary>
    public double DieMmPerMm = 0.1, DieDepth = 0.9e-3, CapDepth = 0.5e-3;
    public double Cshunt = 100e-12, DecC = 10e-9, DecSelf, DecOwnR, DecR = 0.5, DecL = 0.3e-9, RfLimit = 30;
    public bool CshuntFree, BbMain = true, BbPeak = true, BiasFree;
    public int BiasLines = 2, Starts = 6;
    public double BiasZ = 30, BiasMain = 90, BiasPeak = 90, BiasC = 12e-12, BiasCL, FeedW = 0.5e-3, LimGain = 3, LimPm, SpreadCds;
    public List<BasebandCap> BbCaps = [];
    // phase 4, input (DOH-11)
    public string JMatch = "at break point", Splitter = "Wilkinson + line";
    // phase 5 (DOH-12)
    public string PlaceName = "Doherty";
    public bool KeepInStep;
    public string Bench = "Drive-up";
    // phase 6 (DOH-15): the DPD bench's learning iterations and linearizer model
    public int DpdIter = 1;
    public string DpdModel = "MP";
    public double JBetween = 0.7, JHold, JMaxDrive = 10, BiasScale = 1, VtSigma = 0.1, EtBias;
    public bool TwoDrives;
    public List<(string Array, int Count, double Mil, double Mm)> Wires = [];
    /// <summary>The phase-4 parameters: they change nothing in phases 1 to 3, so they stay out of <see cref="HeavyKey"/>.</summary>
    public static readonly string[] Phase4Keys = ["arrangement", "room", "dieLen", "dieDepth", "capDepth", "cshunt", "cshuntFree", "bbMain", "bbPeak", "decC", "decSelf", "decOwnR", "decR", "decL",
        "rfLimit", "biasLines", "biasZ", "biasMain", "biasPeak", "biasFree", "biasC", "biasCL", "bbCaps", "feedW", "wires", "starts", "limGain", "limPm", "spreadCds",
        "jMatch", "jBetween", "jHold", "jMaxDrive", "splitter", "twoDrives", "biasScale", "vtSigma", "etBias", "drvMm", "drvLoad", "driverDoc", "dpdIter", "dpdModel"];

    public double AveragePower => PowerIs == "peak" ? Power / TwoWay.Lambda(OboDb) : Power;
    public double PeakPower => AveragePower * TwoWay.Lambda(OboDb);
    public double SupplyRatio => Supplies == "one" ? 1 : Nu;

    /// <summary>The signal's PAPR: NR at 8 dB, 9 dB when more than one band is on the air at once (§5); CW 0; or typed.</summary>
    public double SignalPapr => Signal switch
    {
        "CW" => 0,
        "Typed PAPR" => PaprDb,
        _ => Together == "simultaneous" && Bands.Count > 1 ? 9 : 8,
    };

    public SignalDistribution Distribution => SignalPapr <= 0 ? SignalDistribution.Cw : SignalDistribution.ClippedRayleigh(SignalPapr);

    public ProcessSpec Process => ProcessName switch
    {
        "48 V GaN" => ProcessSpec.Gan48 with { MaxCurrentPerMm = Imax > 0 ? Imax : null },
        "28 V GaN" => ProcessSpec.Gan28 with { MaxCurrentPerMm = Imax > 0 ? Imax : null },
        _ => new ProcessSpec("Typed process", Vdd, Density, RoptMm, Cds, Imax > 0 ? Imax : null),
    };

    public BandwidthRule Rule => new() { BackoffDb = OboDb, EfficiencyFloor = Floor / 100, PeakToleranceDb = TolDb };

    public List<(double Low, double High)> BandRanges => [.. Bands.Where(b => b.Problem is null).Select(b => (b.Low, b.High))];

    /// <summary>The level-1 device per mm; Cds comes from the process.</summary>
    public PerMm PerMm => new() { Gm = GmMm, Cgs = CgsMm * 1e-12, Cgd = CgdMm * 1e-12, Cds = Process.CdsPfPerMm * 1e-12, RinOhmMm = RinMm, RoffOhmMm = RoffMm };

    public ArchitectureContext Context => new(AveragePower, Process, BandRanges, Distribution, Rule);

    /// <summary>The architecture the phase 2 controls describe.</summary>
    public ArchitectureSpec Architecture => new()
    {
        Name = "present",
        Family = FamilyOf(Family),
        Currents = Sizes3,
        OboDb = OboDb,
        Alpha = AlphaMode == "classic" ? null : Alpha,
        SupplyRatio = SupplyRatio,
        Branch = Branch switch { "θ < 90°" => 1, "θ > 90°" => -1, _ => 0 },
        PhaseDistortionDeg = ThetaPm,
        PeakingLaw = Law == "linear" ? ConductionLaw.Linear : ConductionLaw.ClassC,
        Path = Path == "180°" ? PeakingPath.HalfWave : PeakingPath.Direct,
        NodeSwing = Node,
        NodeSlope = Slope,
        MatchSections = Sections,
        Centre = CentreMode == "typed" ? F0 : null,
        Knee = Knee == "with knee",
    };

    public static Inputs Read(JsonObject p)
    {
        var o = new Inputs { Raw = p };
        o.Power = Q(p, "power", 100); o.PowerIs = S(p, "powerIs", "average"); o.OboDb = Q(p, "obo", 8);
        o.Signal = S(p, "signal", "NR 100 MHz"); o.PaprDb = Q(p, "papr", 8); o.Together = S(p, "together", "one band at a time");
        o.AclrDbc = Q(p, "aclr", -45); o.EvmPercent = R(p, "evm", 3.5); o.Floor = R(p, "floor", 60); o.TolDb = Q(p, "tol", 1);
        o.InputMode = S(p, "input", ""); o.Stages = S(p, "stages", "final only"); o.Build = S(p, "build", ""); o.Vswr = R(p, "vswr", 1);
        o.Package = S(p, "package", ""); o.Baseband = S(p, "baseband", ""); o.WireLimit = R(p, "wireLimit", 225); o.TraceRise = R(p, "traceRise", 40);
        o.TempAt = S(p, "tempAt", "average power");
        if (p["bands"] is JsonArray bands)
            foreach (var r in bands.OfType<JsonObject>())
            {
                string name = S(r, "band", "typed");
                double lo = Q(r, "low", 0), hi = Q(r, "high", 0);
                string? why = null;
                if (name != "typed" && CellularBands.Find(name) is { } known) (lo, hi) = known;
                else if (hi <= lo) why = "High must be above Low";
                o.Bands.Add(new BandRow(name, lo, hi, Mhz(lo), Mhz(hi), why));
            }
        o.ProcessName = S(p, "process", "48 V GaN"); o.Vdd = Q(p, "vdd", 48); o.Density = R(p, "density", 10); o.RoptMm = R(p, "roptmm", 80);
        o.Imax = R(p, "imax", 0); o.Cds = R(p, "cds", 0.35); o.Supplies = S(p, "supplies", "one");
        o.LossDb = Q(p, "loss", 0.5); o.RollOffFrom = S(p, "rolloffFrom", "estimate"); o.RollOffDb = Q(p, "rolloff", 0.5);
        o.Compression = S(p, "compression", "neither"); o.DieRow = B(p, "dieRow", false);
        o.SdDensity = R(p, "sdDensity", 5); o.SdLoss = Q(p, "sdLoss", 0.12); o.SdRollOff = Q(p, "sdRolloff", 0.2); o.Confidence = R(p, "confidence", 80);
        if (p["products"] is JsonArray prods)
            foreach (var r in prods.OfType<JsonObject>())
                o.Products.Add(new DieProduct(S(r, "name", "P"), Q(r, "power", 100), Q(r, "obo", 8), (int)R(r, "priority", 1)));
        o.MaxPar = (int)R(p, "maxPar", 2); o.Oversize = R(p, "oversize", 20); o.CapMm = R(p, "capMm", 50);
        foreach (var t in S(p, "existing", "").Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries))
            if (double.TryParse(t.Replace("mm", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out double mm) && mm > 0) o.Existing.Add(mm);
            else o.ExistingProblem = $"'{t}' is not a size in mm";
        o.AlphaMode = S(p, "alphaMode", "classic"); o.Alpha = R(p, "alpha", 1.51); o.Nu = R(p, "nu", 1); o.Branch = S(p, "branch", "auto");
        o.ThetaPm = R(p, "thetaPm", 0); o.Law = S(p, "law", "class C"); o.Path = S(p, "path", "direct"); o.Node = R(p, "node", 1);
        o.Slope = R(p, "slope", 0); o.Sections = (int)R(p, "sections", 2); o.CentreMode = S(p, "centreMode", "best"); o.F0 = Q(p, "f0", 2e9);
        o.Knee = S(p, "knee", "ideal"); o.TryRow = (int)R(p, "tryRow", 1); o.LoadRow = (int)R(p, "loadRow", 1);
        o.Compare = B(p, "compare", true);
        o.Family = S(p, "family", "two-way");
        var sz = S(p, "sizes3", "21, 39, 54").Split([',', ';', '+', ' '], StringSplitOptions.RemoveEmptyEntries)
            .Select(t => double.TryParse(t.Replace("mm", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : -1).ToArray();
        if (sz.Length == 3 && sz.All(v => v > 0)) o.Sizes3 = sz;
        else o.Sizes3Problem = "Sizes: three numbers, e.g. 21, 39, 54";
        if (p["candidates"] is JsonArray cands)
            foreach (var r in cands.OfType<JsonObject>())
            {
                double a = R(r, "alpha", 0);
                var spec = o.Architecture with
                {
                    Name = S(r, "name", "candidate"), OboDb = Q(r, "obo", 8), Alpha = a > 0 ? a : null,
                    SupplyRatio = Math.Max(1, R(r, "nu", 1)), Path = S(r, "path", "direct") == "180°" ? PeakingPath.HalfWave : PeakingPath.Direct,
                    NodeSwing = R(r, "node", 1), NodeSlope = R(r, "slope", 0), MatchSections = (int)R(r, "sections", 2), Centre = null,
                    Family = o.FamilyOf(S(r, "family", "two-way")), FirstTurnOn = null, SecondTurnOn = null,
                };
                var cells = new JsonArray(spec.Name, Text(r, "obo"), Num(a), Num(R(r, "nu", 1)), S(r, "path", "direct"), Num(R(r, "node", 1)),
                    Num(R(r, "slope", 0)), Num(R(r, "sections", 2)), B(r, "on", true) ? "true" : "false", S(r, "family", "two-way"));
                o.Candidates.Add(new CandidateRow(spec.Name, spec, B(r, "on", true), cells));
            }
        o.GainDb = Q(p, "gain", 14); o.FinalEff = R(p, "finalEff", 0); o.InterstageDb = Q(p, "interstage", 0.5); o.DriverDensity = R(p, "driverDensity", 10);
        o.DrvMm = R(p, "drvMm", 0); o.DrvLoad = R(p, "drvLoad", 0.3); o.DriverDoc = p["driverDoc"] as JsonObject;
        o.GmMm = R(p, "gmMm", 0.25); o.CgsMm = R(p, "cgsMm", 1.2); o.CgdMm = R(p, "cgdMm", 0.04); o.RinMm = R(p, "rinMm", 12.5); o.RoffMm = R(p, "roffMm", 0);
        o.InMatch = S(p, "inMatch", "Cgs only");
        // X8: a device parameter (DOH-6b) — the model file it places, and what it is; a plain path is still read.
        o.Model = p["model"] is JsonValue mv && mv.TryGetValue<string>(out var ms) ? ms.Trim()
                : p["model"] is JsonObject mo && mo["model"] is JsonValue mov ? ((string?)mov ?? "").Trim() : "";
        if (p["model"] is JsonObject dev)
            o.Device = $"{(string?)dev["source"]} {(string?)dev["name"]}{(dev["kit"] is JsonValue k ? $" ({(string?)k})" : "")}"
                       + (dev["intrinsic"] is JsonArray ins ? ", intrinsic " + string.Join(" ", ins.Select(n => (string?)n)) : "");
        if (p["model"] is JsonObject dv && dv["size"] is JsonArray sizes
            && sizes.OfType<JsonObject>().FirstOrDefault(z => (string?)z["instance"] == "N") is { } nz && nz["max"] is JsonValue mx)
            o.DeviceMaxFingers = (double)mx;
        o.LoadPullFile = p["lp"] is JsonValue lv && lv.TryGetValue<string>(out var ls) ? ls.Trim() : "";
        o.LoadPullMm = R(p, "lpMm", 0);
        o.Leads = S(p, "leads", "scale with fingers"); o.Levels = S(p, "levels", "ideal only");
        o.FingerStep = Math.Max(1, (int)R(p, "fingerStep", 2)); o.ExLoads = Math.Max(1, (int)R(p, "exLoads", 4)); o.ExPoints = Math.Max(3, (int)R(p, "exPoints", 14));
        o.MainVgs = Q(p, "mainVgs", -2.6); o.PeakVgs = Q(p, "peakVgs", -7); o.MainSwing = Q(p, "mainSwing", 6.5); o.PeakSwing = Q(p, "peakSwing", 12);
        o.MainDies = (int)R(p, "mainDies", 2); o.PeakDies = (int)R(p, "peakDies", 2);
        o.GateL = R(p, "gateL", 0.1); o.DrainL = R(p, "drainL", 0.05); o.GateBridge = R(p, "gateBridge", 0);
        if (p["chain"] is JsonArray chain)
            foreach (var r in chain.OfType<JsonObject>())
                o.Chain.Add(new ChainRow(S(r, "path", "main"), S(r, "segment", "segment"), S(r, "state", "free"), S(r, "is", "series L"),
                    R(r, "value", 0), R(r, "deg", 0), S(r, "extra", ""), B(r, "access", false)));
        o.Arrangement = S(p, "arrangement", o.Arrangement); o.Room = S(p, "room", o.Room);
        o.Cshunt = Q(p, "cshunt", 100e-12); o.CshuntFree = B(p, "cshuntFree", false);
        o.BbMainMode = S(p, "bbMain", "by package"); o.BbPeakMode = S(p, "bbPeak", "by package");
        o.BbMain = o.BbMainMode != "off"; o.BbPeak = o.BbPeakMode != "off";   // "by package" is settled by Networks.Package
        o.DieMmPerMm = R(p, "dieLen", 0.1); o.DieDepth = Q(p, "dieDepth", 0.9e-3); o.CapDepth = Q(p, "capDepth", 0.5e-3);
        o.DecC = Q(p, "decC", 10e-9); o.DecSelf = Q(p, "decSelf", 0); o.DecOwnR = Q(p, "decOwnR", 0); o.DecR = Q(p, "decR", 0.5); o.DecL = Q(p, "decL", 0.3e-9);
        o.RfLimit = R(p, "rfLimit", 30);
        o.JMatch = S(p, "jMatch", o.JMatch); o.JBetween = R(p, "jBetween", 0.7); o.JHold = R(p, "jHold", 0); o.JMaxDrive = R(p, "jMaxDrive", 10);
        o.Splitter = S(p, "splitter", o.Splitter); o.TwoDrives = B(p, "twoDrives", false); o.BiasScale = R(p, "biasScale", 1); o.VtSigma = R(p, "vtSigma", 0.1); o.EtBias = R(p, "etBias", 0);
        o.PlaceName = S(p, "placeName", o.PlaceName); o.KeepInStep = B(p, "keepInStep", false); o.Bench = S(p, "bench", o.Bench);
        o.DpdIter = Math.Clamp((int)R(p, "dpdIter", 1), 1, 3); o.DpdModel = S(p, "dpdModel", o.DpdModel);
        o.BiasLines = (int)R(p, "biasLines", 2); o.BiasZ = Q(p, "biasZ", 30); o.BiasMain = R(p, "biasMain", 90); o.BiasPeak = R(p, "biasPeak", 90);
        o.BiasFree = B(p, "biasFree", false); o.BiasC = Q(p, "biasC", 12e-12); o.BiasCL = Q(p, "biasCL", 0); o.FeedW = Q(p, "feedW", 0.5e-3);
        if (p["bbCaps"] is JsonArray caps)
            foreach (var r in caps.OfType<JsonObject>()) o.BbCaps.Add(new BasebandCap(Q(r, "c", 10e-6), Q(r, "l", 0.3e-9), Q(r, "r", 0.01)));
        else o.BbCaps.Add(new BasebandCap(10e-6));
        if (p["wires"] is JsonArray wires)
            foreach (var r in wires.OfType<JsonObject>()) o.Wires.Add((S(r, "array", "main series"), (int)R(r, "count", 12), R(r, "dia", 2), R(r, "len", 2)));
        else o.Wires.AddRange([("main series", 12, 2, 2), ("main shunt", 6, 2, 2.5), ("peaking series", 16, 2, 2), ("peaking shunt", 8, 2, 2.5)]);
        o.Starts = Math.Max(1, (int)R(p, "starts", 6)); o.LimGain = R(p, "limGain", 3); o.LimPm = R(p, "limPm", 0); o.SpreadCds = R(p, "spreadCds", 0);
        o.Drive = R(p, "drive", 1); o.F = Q(p, "f", 2e9); o.View92 = S(p, "view92", "at output power");
        return o;
    }

    /// <summary>The key of everything a cursor does not change: the parameters less the cursors and the view switches.</summary>
    public string HeavyKey()
    {
        var c = (JsonObject)Raw.DeepClone();
        foreach (var k in new[] { "drive", "f", "view92", "tryRow", "loadRow", "bench" }.Concat(Phase4Keys)) c.Remove(k);
        return c.ToJsonString();
    }

    public static string Mhz(double hz) => (hz / 1e6).ToString("0.###", CultureInfo.InvariantCulture) + " MHz";

    private static JsonNode Num(double v) => JsonValue.Create(v.ToString("0.####", CultureInfo.InvariantCulture))!;

    private static string Text(JsonObject r, string key) => r[key] is JsonObject q && q["text"] is JsonValue t ? (string)t! : (r[key]?.ToJsonString() ?? "");

    /// <summary>A quantity: circuitRF's <c>{value}</c>, a number, or a string written as a number with an optional SI
    /// prefix and unit (<c>"0 dB"</c>, <c>"2.4 GHz"</c>). Any other string is refused naming the key: read as absent, a
    /// hand-driven "0 dB" was silently replaced by the default.</summary>
    public static double Q(JsonObject p, string key, double fallback) => p[key] switch
    {
        JsonObject q when q["value"] is JsonValue v && v.TryGetValue<double>(out double d) => d,
        JsonValue v when v.TryGetValue<double>(out double d) => d,
        JsonValue v when v.TryGetValue<string>(out var t) => string.IsNullOrWhiteSpace(t) ? fallback
            : TryQuantity(t, out double d) ? d
            : throw new ArgumentException($"{key}: \"{t}\" is not a quantity. Send a number in base SI or e.g. \"2.4 GHz\"."),
        _ => fallback,
    };

    private static readonly string[] Units = ["Hz", "Ohm", "Ω", "dB", "W", "V", "A", "F", "H", "m", "s", "deg", "°", "K"];

    /// <summary>A number with an optional SI prefix and one of circuitRF's units; a bare prefix or an unknown unit fails.</summary>
    public static bool TryQuantity(string text, out double value)
    {
        value = 0;
        var t = text.Trim();
        int i = 0;
        while (i < t.Length && (char.IsDigit(t[i]) || t[i] is '.' or '+' or '-' or 'e' or 'E')) i++;
        // back off an 'e' that starts a unit rather than an exponent
        while (i > 0 && t[i - 1] is 'e' or 'E' or '+' or '-' && !double.TryParse(t[..i], NumberStyles.Float, CultureInfo.InvariantCulture, out _)) i--;
        if (!double.TryParse(t[..i], NumberStyles.Float, CultureInfo.InvariantCulture, out double n)) return false;
        var u = t[i..].Trim();
        if (u.Length == 0 || Units.Contains(u)) { value = n; return true; }
        double scale = u[0] switch
        {
            'f' => 1e-15, 'p' => 1e-12, 'n' => 1e-9, 'u' or 'µ' => 1e-6, 'm' => 1e-3, 'k' => 1e3, 'M' => 1e6, 'G' => 1e9, 'T' => 1e12, _ => 0,
        };
        if (scale == 0 || u.Length < 2 || !Units.Contains(u[1..]) || u[1..] is "dB" or "deg" or "°") return false;
        value = n * scale;
        return true;
    }

    public static double R(JsonObject p, string key, double fallback) => p[key] is JsonValue v && v.TryGetValue<double>(out double d) ? d : Q(p, key, fallback);

    public static string S(JsonObject p, string key, string fallback) => p[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : fallback;

    public static bool B(JsonObject p, string key, bool fallback) => p[key] is JsonValue v && v.TryGetValue<bool>(out bool b) ? b
        : p[key] is JsonValue s && s.TryGetValue<string>(out var t) ? t == "true" : fallback;
}
