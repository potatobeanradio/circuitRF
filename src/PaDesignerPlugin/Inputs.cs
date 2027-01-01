// The panel's parameters as the library's inputs. Nothing is computed here but unit conversion and defaults.
using System.Globalization;
using System.Text.Json.Nodes;
using CircuitRF.PaDesign;

namespace CircuitRF.PaDesign.Plugin;

/// <summary>One row of the bands table: the name picked (or "typed") and the edges, with the row's problem if any.</summary>
internal sealed record BandRow(string Band, double Low, double High, string LowText, string HighText, string? Problem);

/// <summary>One candidate row.</summary>
internal sealed record CandidateRow(string Name, ArchitectureSpec Spec, bool On, JsonArray Cells);

/// <summary>One row of one path's candidates.</summary>
internal sealed record ClassRow(string Name, double IdqOfMax, double Load, double CompressionDb, double Vdd, bool On, JsonArray Cells);

/// <summary>One row of the chain table (§7.1): a segment of a path, listed from the device outwards.</summary>
internal sealed record ChainRow(string Path, string Segment, string State, string Is, double Value, double Deg, string Extra, bool Access);

/// <summary>What one path of the amplifier is set to on its own: its device, its bias and the parts beside its die.</summary>
internal sealed class PathInputs(PaPath path)
{
    public readonly PaPath Path = path;
    /// <summary>The drain supply and the gate bias, V, and the most the gate swings in the level-2 extraction, V.</summary>
    public double Vdd, Vgs, Swing;
    /// <summary>The gate periphery as typed, mm; 0 where the power sizes it.</summary>
    public double Mm;
    public int Dies;
    /// <summary>The bias lines' length, degrees; the blocking capacitor's distance sideways from its die and back from it, m.</summary>
    public double Bias, CapOut, CapBack;
    /// <summary>Whether it has a baseband network, as chosen and as settled (<see cref="Networks.Package"/>).</summary>
    public string BbMode = "by package";
    public bool Bb = true;

    /// <summary>A class AB device takes the first bias, a class-C one the second.</summary>
    public void Read(JsonObject p)
    {
        bool c = Path.Index == 1;
        Vgs = Inputs.Q(p, Path.Own("Vgs"), c ? -7 : -2.6); Swing = Inputs.Q(p, Path.Own("Swing"), c ? 12 : 6.5); Dies = (int)Inputs.R(p, Path.Own("Dies"), 2);
        Bias = Inputs.R(p, Path.With("bias"), 90); CapOut = Inputs.Q(p, Path.With("capOut"), 0); CapBack = Inputs.Q(p, Path.With("capBack"), 0);
        BbMode = Inputs.S(p, Path.With("bb"), "by package"); Bb = BbMode != "off";      // "by package" is settled by Networks.Package
    }
}

/// <summary>One plane of the Load-pull step: whether it is pulled, its grid, how it is drawn, and its ranges as typed or <c>auto</c>.</summary>
internal sealed record PullRow(PullPlane Plane, bool On, bool SmithGrid, bool SmithPlot, string Z0, string R, string X);

/// <summary>What the Load-pull step is asked for.</summary>
internal sealed record PullInputs
{
    public bool On { get; init; }
    /// <summary>The devices, by their cells' suffix.</summary>
    public string[] Tags { get; init; } = [];
    public PullRow[] Rows { get; init; } = [];
    public string Bias { get; init; } = "As designed";
    public double Vgs { get; init; }
    public string Frequencies { get; init; } = "Band centre";
    public string List { get; init; } = "";
    public double CompressionDb { get; init; } = 3;
    public string Harmonics { get; init; } = "As the design";
    public string H2 { get; init; } = "";
    public string H3 { get; init; } = "";
    public bool Matched { get; init; }
    public double BackoffDb { get; init; } = 5;
    public bool On3d { get; init; }

    private static PullPlane Plane(string s) => s switch { "Die" => PullPlane.Die, "Connector" => PullPlane.Connector, _ => PullPlane.Package };

    public static PullInputs Read(JsonObject p, bool one)
    {
        PullRow[] rows = [.. (p["pullPlanes"] as JsonArray ?? []).OfType<JsonObject>().Select(r =>
        {
            bool smith = Inputs.S(r, "grid", "Impedance") == "Smith";
            string plot = Inputs.S(r, "plot", "As grid");
            return new PullRow(Plane(Inputs.S(r, "plane", "Package")), Inputs.B(r, "on", true), smith, plot == "As grid" ? smith : plot == "Smith", Inputs.S(r, "z0", "auto").Trim(), Inputs.S(r, "r", "auto").Trim(), Inputs.S(r, "x", "auto").Trim());
        })];
        return new()
        {
            On = Inputs.B(p, "pullOn", false), Rows = [.. rows.DistinctBy(r => r.Plane)],
            Tags = Inputs.S(p, one ? "pullDeviceFinal" : "pullDevice", one ? "Final" : "Main") switch { "Driver" => ["driver"], "Peaking" => ["peak"], "Both" => ["main", "peak"], "Final" => ["final"], _ => ["main"] },
            Bias = Inputs.S(p, one ? "pullBiasFinal" : "pullBias", "As designed"), Vgs = Inputs.Q(p, "pullVgs", -2.6), Frequencies = Inputs.S(p, "pullFreq", "Band centre"), List = Inputs.S(p, "pullList", ""),
            CompressionDb = Math.Clamp(Inputs.Q(p, "pullComp", 3), 0.1, 10), Harmonics = Inputs.S(p, "pullHarm", "As the design"), H2 = Inputs.S(p, "pullH2", ""), H3 = Inputs.S(p, "pullH3", ""),
            Matched = Inputs.S(p, "pullSource", "The design's") == "Matched", On3d = Inputs.S(p, "pullModel", "Equations") == "3D EM", BackoffDb = Math.Clamp(Inputs.Q(p, "pullBackoff", 5), 0, 20),
        };
    }
}

internal sealed class Inputs
{
    /// <summary>The type of amplifier, and each of its paths (<see cref="PaPath"/>).</summary>
    public readonly AmplifierType Type;
    public readonly IReadOnlyList<PathInputs> Paths;
    public Inputs(AmplifierType type = AmplifierType.Doherty) { Type = type; Paths = [.. PaPath.Of(type).Select(p => new PathInputs(p))]; }
    /// <summary>The type a request's parameters are for.</summary>
    public static AmplifierType TypeOf(JsonObject p) => S(p, "amplifier", "Doherty") == "Single path" ? AmplifierType.SinglePath : AmplifierType.Doherty;
    /// <summary>The tables with a row or rows for each path. One path has its own, with no column that says whose a row is.</summary>
    private static readonly string[] PathTables = ["chain", "wires", "alap", "ownLines", "inParts", "gate2f0", "gateDamping"];
    /// <summary>With those, the tables a single path has one of its own of.</summary>
    private static readonly string[] OwnTables = [.. PathTables, "moduleParts"];
    public static string TableOf(AmplifierType type, string table) => type == AmplifierType.Doherty || !OwnTables.Contains(table) ? table : table + "Final";
    /// <summary>Such a table's name whichever type it is for.</summary>
    public static string TableName(string table) => OwnTables.FirstOrDefault(t => table == t + "Final") ?? table;
    /// <summary>The path that works at every drive: a Doherty's main, or the one path there is.</summary>
    public PathInputs First => Paths[0];
    public bool OnePath => Type == AmplifierType.SinglePath;

    /// <summary>Writes a table's rows as this design's panel has them: with one path they name no device.</summary>
    public void Keep(JsonObject set, string table, IEnumerable<JsonArray> rows)
    {
        var kept = new JsonArray();
        foreach (var r in rows)
        {
            if (OnePath && table == "wires") r[0] = ((string?)r[0])![(First.Path.Id.Length + 1)..];
            else if (OnePath && PathTables.Contains(table)) r.RemoveAt(0);
            kept.Add((JsonNode)r);
        }
        set[TableOf(Type, table)] = kept;
    }

    /// <summary>The path a device or array name starts with.</summary>
    public PathInputs PathOf(string name) => Paths.First(q => name.StartsWith(q.Path.Id, StringComparison.Ordinal));
    /// <summary>A Doherty's second path.</summary>
    public PathInputs Peaking => Paths[1];
    public JsonObject Raw = new();
    public double Power, OboDb, PaprDb, AclrDbc, EvmPercent, Floor, TolDb, Vswr, WireLimit, TraceRise;
    /// <summary>A source on each input, for the research benches; otherwise one, through the splitter.</summary>
    public bool TwoInputs => InputMode.StartsWith("two", StringComparison.Ordinal);
    public string PowerIs = "average", Signal = "NR 100 MHz", Together = "one band at a time", InputMode = "", Stages = "final only", Form = "", Package = "", Pads = "", TempAt = "";
    public List<BandRow> Bands = [];
    public string ProcessName = "48 V GaN";
    /// <summary>The device sizes as typed, main first: two for a two-way, three for a three-way (<see cref="Ratio"/>).</summary>
    public string RatioText = "1:1.5";
    public double[] Ratio = [1, 1.5];
    public string? RatioProblem;
    /// <summary>What an older document said another way, and rails that follow their process: sent back so the panel shows them.</summary>
    public readonly JsonObject Moved = new();
    public double Vdd, Density, RoptMm, Imax, Cds;
    public double LossDb, RollOffDb, SdDensity, SdLoss, SdRollOff, Confidence;
    public string RollOffFrom = "estimate", Compression = "neither";
    public bool DieRow;
    public List<DieProduct> Products = [];
    public int MaxPar;
    public double Oversize, CapMm;
    public List<double> Existing = [];
    public string? ExistingProblem;
    public string Branch = "auto", Law = "class C", Path = "direct", CentreMode = "best", Knee = "with knee";
    /// <summary>§6.5's three-way (DOH-14): three sizes typed.</summary>
    public bool ThreeWay => Ratio.Length == 3;
    public double ThetaPm, Node, Slope, F0;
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
    public string InMatch = "Cgs only";
    public List<ChainRow> Chain = [];
    // Phase 3 (DOH-6): the nonlinear model, its scaling and the level-2 extraction.
    public double? DeviceMaxFingers;
    public string LoadPullFile = "";
    public double LoadPullMm;
    public string Model = "", Device = "", Leads = "scale with fingers", Levels = "ideal only";
    public int FingerStep = 2, ExLoads = 4, ExPoints = 14;
    // Phase 4 (DOH-10): the arrangement, Cshunt and the baseband network, bias lines, wires and the search.
    /// <summary>The blocking capacitor beside the die and not between it and the lead; the output lines met on the peaking device's axis.</summary>
    public bool CapBeside, NodeAtPeaking;
    /// <summary>The main's drain reaches the peaking die inside the package, over a line on a passive die this wide and long, m; one output lead.</summary>
    /// <summary>Whether a device has shunt wires to a blocking capacitor: not with a count of 0.</summary>
    public bool Shunts(string path) => !Wires.Any(w => w.Array == $"{path} shunt" && w.Count == 0);
    public bool Joined;
    public double IpdWidth = 0.2e-3, IpdLength = 1.5e-3, IpdShift, ShuntLoop;
    /// <summary>The output lines as typed: whose, Ω, and degrees at the centre; none for the optimized ones.</summary>
    public List<(string Of, double Z, double Deg)> OwnLines = [];
    public string Arrangement = "series and shunt wires", Room = "from package";
    /// <summary>The parts inside the package, for the room check: die length along the lead per mm of gate, the die's and a
    /// capacitor bar's depth (m).</summary>
    public double DieMmPerMm = 0.1, DieDepth = 0.9e-3, CapDepth = 0.5e-3;
    /// <summary>The height of a die drawn in the package's 3D view (m), its technology and the board's as the workspace, circuitRF or a
    /// file names them (empty: a plain die of that height, the workspace's own board), and what feeds the board's edge.</summary>
    public double DieThick = 0.1e-3;
    /// <summary>The longest the board may be from the package's centre toward its input and its output, m (0: <see cref="Networks.BoardLimits"/>), and
    /// whether the input matches take capacitors to ground.</summary>
    public double BoardIn, BoardOut;
    /// <summary>The least gain at average power the amplifier is wanted to have, dB.</summary>
    public double GainGoal = 15;
    public string BoardCaps = "as needed", OutCaps = "as needed";
    public double[] GateBlocks = [];
    public (double Main, double Peaking) GateBlock => (GateBlocks[0], GateBlocks[^1]);
    public double OutBlock;
    /// <summary>The board's chip capacitors with their own resistance and inductance.</summary>
    public bool RealChips;
    /// <summary>The most the gain may fall from its highest to the signal's peak, dB, where Design board trims on the model; 0 leaves it free.</summary>
    public double BoardAmAm;
    /// <summary>Each path has to be unconditionally stable on the board: the report passes or fails it.</summary>
    public bool PathStable = true;
    /// <summary>The loss at a path's input that may be counted on to make it unconditionally stable, dB.</summary>
    public double PathLoss;
    /// <summary>Whether the report gives emission outside the channel, its limit in dBm/MHz, and how far past the channel's edge, MHz.</summary>
    public bool Emission = true;
    public double EmissionLimit = -13, EmissionOffset = 4;
    /// <summary>The width of one finger of the picked model, m; 0 for the model's own.</summary>
    public double FingerW;
    public string DieTech = "", PcbTech = "", PortKind = "sheet", BiasLeads = "bent", Smt = "none", DrawingUnits = "technology";
    public JsonObject? DieTechnology, PcbTechnology;
    /// <summary>One die (form factor MMIC): its size, m, 0 for as small as it can be; what its matches are made of; the blocks not on it; and, once
    /// designed, its values in the page's units and the bench's full drive, dBm.</summary>
    public double DieW, DieH, DieDrive;
    /// <summary>A Doherty die's peaking gate voltage once designed, V; 0 for the one the device has.</summary>
    public double DieGate;
    /// <summary>What its splitter gives the peaking path over the main one, dB; null for the design's own, 4 dB at most.</summary>
    public double? DieSplit;
    /// <summary>How the die is tested: on probes, in a leadless package or on a board; its wires, m, and the line and stub of each RF side on the board.</summary>
    public string Mount = MountStep.Probes, MountType = MountStep.Shortest;
    public double MountWire = 25.4e-6, MountLoop = 0.1e-3;
    public MountBump MountBump = MountBump.All[0];
    public MountMatch MountIn, MountOut;
    public string FloorHow = FloorSpec.Straight, PadSet = FloorStep.Own, DieMesh = "Quick";
    /// <summary>How far each block of the die was moved from its place in the arrangement, m, and what it was turned by, degrees.</summary>
    public readonly Dictionary<string, (double X, double Y)> FloorMoved = [];
    public readonly Dictionary<string, double> FloorTurned = [];
    public readonly List<DiePad> PadRows = [];
    public double PadPitch = DieFloor.Pitch;
    public string DieOut = "Automatic", DieIn = "Automatic";
    public List<string> DieOff = [];
    public List<(string Part, double Value)> DieParts = [];
    public double Cshunt = 120e-12, DecC = 10e-9, DecSelf, DecOwnR, DecR = 0.5, DecL = 0.3e-9, RfLimit = 30;
    public bool CshuntFree, BiasFree;
    public int BiasLines = 2, Starts = 6;
    public double BiasZ = 30, BiasC = 12e-12, BiasCL, FeedW = 0.5e-3, LimGain = 3, LimPm, SpreadCds;
    public List<BasebandCap> BbCaps = [];
    // phase 4, input (DOH-11)
    public string JMatch = "at break point", Splitter = "Wilkinson + line";
    // phase 5 (DOH-12)
    public string PlaceName = "Doherty";
    public bool KeepInStep;
    public string Bench = "Drive-up", EmHow = "One solve";
    public string EmBond = "Ribbon per array";
    public bool EmWires = true;
    /// <summary>Whether the first rematch on 3D leaves the design as it is and makes a second version (<see cref="Versions"/>).</summary>
    public bool KeepEquations = true;
    /// <summary>The metal cover over the board: how high it is inside, how far its walls stand off, their thickness, and the vias under them (a pitch of 0 is chosen), m.</summary>
    public bool Shield;
    public double ShieldHeight = 6e-3, ShieldMargin = 3e-3, ShieldWall = 1e-3, ShieldPitch, ShieldDrill = 0.3e-3;
    /// <summary>What the report, and what Run DPD and Run average, simulate the amplifier on: the 3D EM result, or its equations.</summary>
    public bool DpdEm;
    /// <summary>Equations, 3D EM or Both.</summary>
    public string ReportShows = EmStep.EqModel;
    /// <summary>The frequency the 3D elements are sized at, Hz.</summary>
    public double EmMesh = 3e9;
    // phase 6 (DOH-15): the DPD bench's learning iterations and linearizer model
    public int DpdIter = 1;
    public string DpdModel = "DVR", DpdLearn = "ILA", DpdAt = "Band";
    /// <summary>The NR carrier the envelope and DPD benches play, MHz, and the peak to average ratio DPD holds it to, dB (0: from the powers).</summary>
    public double CarrierMHz = 100, DpdCfr;
    public double JBetween = 0.7, JHold, JMaxDrive = 10, BiasScale = 1, VtSigma = 0.1, EtBias;
    public bool TwoDrives;
    public List<(string Array, int Count, double Mil, double Mm)> Wires = [];
    /// <summary>The rows whose wires are typed as 0: as many as fit on the die, by the array's name, or the device's with "gate".</summary>
    public readonly HashSet<string> Filled = [];
    /// <summary>A laminate module's parts, each by its name in the module's cell, in pF, nH, Ω and mm; empty until Design module.</summary>
    public List<(string Part, double Value)> ModuleParts = [];
    /// <summary>The Pinout page: the pinout chosen, its table, and what they make of the module's pins.</summary>
    public string Pinout = PinoutStep.Standard;
    public List<(string Pin, string Net)> PinRows = [];
    public IReadOnlyList<ModulePin> ModulePins = PaModule.Pins;
    /// <summary>The driver's gate bias, V (0: the main's), and the line-up's available input power at full drive, dBm.</summary>
    /// <summary>Run average plays one OFDM symbol in place of a slot.</summary>
    public bool AverageOverSymbol;
    public double DrvVgs, ModuleDrive;
    /// <summary>The input match inside the package: none, a T match or an IPD, the resistance it raises the gate to, and each device's part
    /// (a value of 0 is worked out) and gate wires.</summary>
    public string InPkg = "none";
    public double InPkgR = 5;
    /// <summary>Bond pads on the part: 1 or 2.</summary>
    public int InPkgPads = 1;
    public List<(string Device, double C, int Count, double Mil, double L, double CLead)> InParts = [];
    /// <summary>The second harmonic's resonator at each gate, in the package: its capacitor (0 is worked out), its wires, and where it resonates
    /// over 2f0.</summary>
    public List<(string Device, bool On, double C, int Count, double Mil, double At)> Gate2f0 = [];
    /// <summary>Tune on model chooses its capacitor and its resonance.</summary>
    public bool Gate2Free = true;
    /// <summary>The device's resonator, where it has one: in a package or in a module; a bare die has no place for it.</summary>
    public (string Device, bool On, double C, int Count, double Mil, double At)? Second(string device) =>
        Gate2f0.FindIndex(r => r.Device == device && r.On) is int i and >= 0 && Package.Trim().Length > 0 && (!Laminate.Is(Package) || ModuleStep.On(this)) ? Gate2f0[i] : null;
    /// <summary>The same in a package with leads or lands, where Simulate wires sizes its wires. A module has its own (<see cref="ModuleSpec.Gate2f0"/>).</summary>
    public (string Device, bool On, double C, int Count, double Mil, double At)? Trap(string device) => Laminate.Is(Package) ? null : Second(device);
    /// <summary>The wire arrays built as low as possible, by the die plan's names; "main lead" is what runs from a gate lead.</summary>
    public readonly SortedSet<string> Low = new(StringComparer.Ordinal);
    /// <summary>The same for every wire of a laminate module.</summary>
    public bool ModuleLow;
    /// <summary>The names on the drawings, and the arrays they are.</summary>
    private static readonly (string Group, string Array)[] LowGroups = [("g1", "lead"), ("g2", "gate"), ("g3", "2f0"), ("d1", "series"), ("d2", "shunt"), ("d3", "onward")];
    /// <summary>What steadies each gate on the board: the bias line's length, degrees, its resistor, and a resistor in the input line with the inductor
    /// and capacitor that carry the band past it; zeros for none.</summary>
    public List<(string Device, double FeedDeg, double FeedR, double R, double L, double C)> GateDamping = [];
    /// <summary>The phase-4 parameters: they change nothing in phases 1 to 3, so they stay out of <see cref="HeavyKey"/>.</summary>
    public static readonly string[] Phase4Keys = ["pullOn", "pullDevice", "pullDeviceFinal", "pullPlanes", "pullBias", "pullBiasFinal", "pullVgs", "pullFreq", "pullList", "pullComp", "pullHarm", "pullH2", "pullH3", "pullSource", "pullBackoff", "pullModel", "capOutFinal", "capBackFinal", "ownLinesFinal", "bbFinal", "biasFinal", "wiresFinal", "jMatchFinal", "jHoldFinal", "alapFinal", "inPartsFinal", "gate2f0Final", "arrangement", "room", "dieLen", "dieDepth", "capDepth", "capAt", "capOutMain", "capOutPeak", "capBackMain", "capBackPeak", "nodeAt", "ownLines", "leadKeep", "partGap", "inGap", "gateLoop", "drainLoop", "boardIn", "boardOut", "boardCaps", "boardChips", "boardAmAm", "outRes", "inRes", "cshunt", "cshuntFree", "bbMain", "bbPeak", "decC", "decSelf", "decOwnR", "decR", "decL",
        "rfLimit", "biasLines", "biasZ", "biasMain", "biasPeak", "biasFree", "biasC", "biasCL", "bbCaps", "feedW", "wires", "starts", "limGain", "limPm", "spreadCds",
        "jMatch", "jBetween", "jHold", "jMaxDrive", "splitter", "twoDrives", "biasScale", "vtSigma", "etBias", "drvMm", "drvLoad", "drvVgs", "moduleDrive", "moduleParts", "modulePartsFinal", "moduleLow", "alap", "pinout", "pins", "driverDoc", "dpdIter", "avgOver", "dpdOn", "reportOn", "dpdModel", "dpdLearn", "dpdAt", "dpdCfr", "carrier",
        "dieThick", "dieTech", "pcbTech", "portKind", "biasLeads", "inPkg", "inPads", "inPkgR", "inParts", "gate2f0", "gate2Free",
        "dieTemp", "dieTempPeak", "dieTempFinal", "dieTempDriver", "padTo", "dieFrom", "sinkTemp", "solderLimit", "solderUm", "solderK", "sinkMm", "sinkMetal"];

    /// <summary>Whether the gate peripheries are typed: both, or none (the power sizes them).</summary>
    public bool SizesTyped => Paths.All(q => q.Mm > 0) && !ThreeWay;
    /// <summary>The back-off asked for. With typed sizes <see cref="OboDb"/> is how far the average is below what the devices can make.</summary>
    public double AskedOboDb = 8;
    /// <summary>The die plan's clearances, m, and the two resonances of the packaged devices, Hz (0: chosen).</summary>
    /// <summary>Resistance added in series with each gate, Ω·mm: it steadies the device and widens its input.</summary>
    public double GateRMm, GateFeedR;
    /// <summary>The peaking die's own, 0 for the main's.</summary>
    public double GateRPeakMm;
    /// <summary>Tune leaves the package's input capacitors as typed.</summary>
    public bool KeepInputC;
    /// <summary>The die temperature at the average power, °C, and the peaking input's power over the main's that Tune on model splits for.</summary>
    public double TuneRatio, TuneGainDb;
    /// <summary>The dies' temperatures, °C: each path's and, in a line-up, the driver's. As typed, or each from its own heat (<see cref="Temperatures"/>), which sets the wire feet's too.</summary>
    public double[] DieC = [100, 100, 100];
    public bool OwnHeat;
    /// <summary>A die that has no temperature of its own yet, as in a document from before each had one: it takes the main's.</summary>
    public bool[] DieAsMain = [false, true, true];
    public double DieTempC => DieC[0];
    /// <summary>Each path's die and the driver's, as a bench has them.</summary>
    public DieTemperatures DieTemps => new(DieC[0], DieC[Paths.Count - 1], DieC[^1]) { Driven = Lineup };
    public bool Lineup => ModuleStep.On(this);
    /// <summary>The dies' temperatures in words: one where they are all the same.</summary>
    public string DiesSaid => OnePath ? !Lineup || DieC[1] == DieC[0] ? $"{DieC[0]:0} °C" : $"final {DieC[0]:0} °C, driver {DieC[1]:0} °C" : DieC[1] == DieC[0] && (!Lineup || DieC[2] == DieC[0]) ? $"{DieC[0]:0} °C" : $"main {DieC[0]:0} °C, peaking {DieC[1]:0} °C{(Lineup ? $", driver {DieC[2]:0} °C" : "")}";
    /// <summary>Under a leadless package's pad: a copper coin in the board in place of its plated holes.</summary>
    public bool Coin;
    public double PadTempC = PackagedPlacement.PadTempC;
    /// <summary>The metal under the board, °C, which its traces' heating stands on.</summary>
    public double BoardTempC = 85;
    /// <summary>The heat sink at its hot end, °C, <see cref="SinkMm"/> below the flange's solder, and the most that solder may reach.</summary>
    public double SinkC = 85, SolderLimitC = 105, DieLimitC = 225, SolderUm = 50, SolderK = 58, SinkMm = 3;
    public string SinkMetal = "copper";
    /// <summary>The board line under each gate lead, mm wide; 0 is the widest that fits.</summary>
    public double GateLineMm;
    public double LeadKeep = 1e-3, PartGap = 0.3e-3, InGap = 0.6e-3, GateLoop = 0.3e-3, DrainLoop = 0.5e-3, OutRes, InRes;
    public double InputResonance => InRes > 0 ? InRes : 1.12 * BandRanges.Max(b => b.High);

    public double AveragePower => PowerIs == "peak" ? Power / TwoWay.Lambda(OboDb) : Power;
    public double PeakPower => AveragePower * TwoWay.Lambda(OboDb);
    /// <summary>Peaking drain swing over the main's; a three-way runs on the main's supply.</summary>
    public double SupplyRatio => OnePath || ThreeWay || Math.Abs(Peaking.Vdd - First.Vdd) < 1e-9 ? 1 : RatedProcess.At(Peaking.Vdd).Swing / RatedProcess.At(First.Vdd).Swing;
    /// <summary>The classic peaking size for a main of 1: the one whose efficiency peak is at <paramref name="oboDb"/>.</summary>
    public double ClassicRatio(double oboDb) => TwoWay.ClassicAlpha(oboDb, SupplyRatio);

    /// <summary>α of a typed ratio; null, the classic, within 1 % of it.</summary>
    public static double? AlphaFor(double[] ratio, double oboDb, double nu)
        => ratio.Length == 2 && ratio[1] / ratio[0] is var a && Math.Abs(a / TwoWay.ClassicAlpha(oboDb, nu) - 1) > 0.01 ? a : null;

    /// <summary>A ratio as typed: "1:2", "1:2:2", or "2" for 1:2.</summary>
    public static double[]? ReadRatio(string text)
    {
        var v = text.Split([':', ',', ';', '/', '+', ' '], StringSplitOptions.RemoveEmptyEntries)
            .Select(t => double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : -1).ToArray();
        if (v.Length == 1) v = [1, v[0]];
        return v.Length is 2 or 3 && v.All(x => x > 0) && v.Skip(1).All(x => x / v[0] is >= 0.2 and <= 5) ? v : null;
    }

    public static string RatioOf(double alpha) => "1:" + alpha.ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>The signal's PAPR: NR at 8 dB, 9 dB when more than one band is on the air at once (§5); CW 0; or typed.</summary>
    public double SignalPapr => Signal switch
    {
        "CW" => 0,
        "Typed PAPR" => PaprDb,
        _ => Together == "simultaneous" && Bands.Count > 1 ? 9 : 8,
    };

    public SignalDistribution Distribution => SignalPapr <= 0 ? SignalDistribution.Cw : SignalDistribution.ClippedRayleigh(SignalPapr);

    /// <summary>The process on the peaking device's rail, which every phase works from; the main's swing is that over <see cref="SupplyRatio"/>.</summary>
    public ProcessSpec Process => RatedProcess.At(OnePath || ThreeWay ? First.Vdd : Peaking.Vdd);
    public ProcessSpec MainProcess => RatedProcess.At(First.Vdd);

    public ProcessSpec RatedProcess => ProcessName switch
    {
        "48 V GaN" => ProcessSpec.Gan48 with { MaxCurrentPerMm = Imax > 0 ? Imax : null },
        "28 V GaN" => ProcessSpec.Gan28 with { MaxCurrentPerMm = Imax > 0 ? Imax : null },
        _ => new ProcessSpec("Typed process", Vdd, Density, RoptMm, Cds, Imax > 0 ? Imax : null),
    };

    public BandwidthRule Rule => new() { BackoffDb = OboDb, EfficiencyFloor = Floor / 100, PeakToleranceDb = TolDb };

    public List<(double Low, double High)> BandRanges => [.. Bands.Where(b => b.Problem is null).Select(b => (b.Low, b.High))];

    /// <summary>The level-1 device per mm; Cds comes from the process.</summary>
    public PerMm PerMm => new() { Gm = GmMm, Cgs = CgsMm * 1e-12, Cgd = CgdMm * 1e-12, Cds = Process.CdsPfPerMm * 1e-12, RinOhmMm = RinMm + GateRMm, RoffOhmMm = RoffMm };

    public ArchitectureContext Context => new(AveragePower, Process, BandRanges, Distribution, Rule);

    /// <summary>Load and Class of an amplifier with one path: its bias over the most current (0 to 1), the load slider, the compression at the peak and the phase of
    /// the drain's second harmonic; the most heat a millimetre may carry, W.</summary>
    /// <summary>The gate voltages the amplifier's stability is judged at: a Doherty's with its peaking device in class AB and in class C, one path's as set, pinched off and
    /// with its quiescent current raised. The parameter is the bench's, <see cref="Short"/> how a message says it. How far either way is assumed.</summary>
    public (string Name, string Short, double Vgs)[] BiasStates => OnePath
        ? [("As biased", "as biased", First.Vgs), ("Pinched off", "pinched off", First.Vgs - 1.5), ("Quiescent current raised", "with more quiescent current", First.Vgs + 0.3)]
        : [("Peaking in class AB, as the main", "AB", First.Vgs), ("Peaking in class C, as it runs", "C", Peaking.Vgs)];
    public string BiasParam => OnePath ? "Vg_final" : "Vg_peak";
    public double IdqOfMax, LoadAt = 0.7, PeakCompDb = 3, SecondDeg = 180, MaxHeat;
    /// <summary>The bias above threshold over the rated gate swing.</summary>
    public double Quiescent => SinglePath.BiasFor(IdqOfMax);
    /// <summary>One path's candidates: class, load, compression and supply.</summary>
    public List<ClassRow> Classes = [];
    /// <summary>The Load-pull step's settings.</summary>
    public PullInputs Pull = new();

    /// <summary>The architecture the phase 2 controls describe.</summary>
    public ArchitectureSpec Architecture => OnePath ? new()
    {
        Name = "present", Family = ArchitectureFamily.SinglePath, OboDb = OboDb, MatchSections = Sections, Centre = CentreMode == "typed" ? F0 : null,
        Knee = Knee == "with knee", Quiescent = Quiescent,
    } : new()
    {
        Name = "present",
        Family = ThreeWay ? ArchitectureFamily.ThreeWayTapped : ArchitectureFamily.TwoWay,
        Currents = ThreeWay ? Ratio : null,
        OboDb = OboDb,
        Alpha = AlphaFor(Ratio, OboDb, SupplyRatio),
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
        var o = new Inputs(TypeOf(p)) { Raw = p };
        string whose = o.First.Path.Id;
        JsonArray? Rows(string table) => p[TableOf(o.Type, table)] as JsonArray;
        o.Power = Q(p, "power", 100); o.PowerIs = S(p, "powerIs", "average"); o.OboDb = Q(p, "obo", 8);
        bool one = o.OnePath;
        o.Signal = S(p, "signal", "NR 100 MHz"); o.PaprDb = Q(p, "papr", 8); o.Together = S(p, "together", "one band at a time");
        o.AclrDbc = Q(p, "aclr", -45); o.EvmPercent = R(p, "evm", 3.5); o.Floor = one ? R(p, "floorFinal", 25) : R(p, "floor", 60); o.TolDb = Q(p, "tol", 1);
        o.InputMode = S(p, "input", ""); o.Stages = S(p, "stages", "final only"); o.Form = S(p, "form", "") is var form && form == "not chosen" ? "" : form; o.Vswr = R(p, "vswr", 1);
        o.Package = S(p, "package", "") is var pkg && pkg == "none" ? "" : pkg; o.Pads = S(p, "pads", ""); o.Pinout = S(p, "pinout", PinoutStep.Standard); o.PinRows = PinoutStep.Rows(p); o.ModulePins = one ? PaModule.PinsOfOne : PinoutStep.Module(o.Pinout, o.PinRows);
        if (o.Pinout == PinoutStep.Typed && PaDesign.Pinout.PadText(o.PinRows) is { Length: > 0 } onPads && !Laminate.Is(o.Package)) o.Pads = onPads; o.WireLimit = R(p, "wireLimit", 225); o.TraceRise = R(p, "traceRise", 40);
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
        o.Imax = R(p, "imax", 0); o.Cds = R(p, "cds", 0.35);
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
        if (one)
        {
            // the signal's own peak over its average says how far the average sits below the peak
            o.OboDb = Math.Max(0, o.SignalPapr); o.ReadClass(p);
        }
        else { o.Rails(p); o.Sizes(p); }
        foreach (var q in o.Paths) q.Mm = R(p, q.Path.Own("Mm"), 0);
        o.AskedOboDb = o.OboDb;
        if (o.SizesTyped && !one)
        {
            // the devices are loaded for their own rating, so the average sits this far below it and the efficiency peak goes with the sizes
            double nu = o.SupplyRatio, peak = o.Process.Density * (o.First.Mm / nu + o.Peaking.Mm);
            o.Ratio = [o.First.Mm, o.Peaking.Mm];
            if (o.PowerIs == "peak") { o.Power /= TwoWay.Lambda(o.OboDb); o.PowerIs = "average"; }
            if (peak > o.Power) o.OboDb = 10 * Math.Log10(peak / o.Power);
        }
        o.Branch = S(p, "branch", "auto");
        o.ThetaPm = R(p, "thetaPm", 0); o.Law = S(p, "law", "class C"); o.Path = S(p, "path", "direct"); o.Node = R(p, "node", 1);
        o.Slope = R(p, "slope", 0); o.Sections = (int)R(p, "sections", 2); o.CentreMode = S(p, "centreMode", "best"); o.F0 = Q(p, "f0", 2e9);
        o.Knee = S(p, "knee", "with knee"); o.TryRow = (int)R(p, "tryRow", 1); o.LoadRow = (int)R(p, "loadRow", 1);
        o.Compare = B(p, "compare", true);
        if (!one && p["candidates"] is JsonArray cands)
            foreach (var r in cands.OfType<JsonObject>())
            {
                double obo = Q(r, "obo", 8), nu = Math.Clamp(R(r, "nu", 1), 0.2, 5);
                string text = S(r, "alpha", "").Trim();
                // "0" was the classic ratio before a ratio was typed as one
                double[]? parts = text is "" or "0" ? null : ReadRatio(text);
                parts ??= [1, Math.Round(TwoWay.ClassicAlpha(obo, nu), 2)];
                if (!text.Contains(':') || ReadRatio(text) is null) { text = parts.Length == 2 ? RatioOf(parts[1] / parts[0]) : string.Join(":", parts); o.CandidatesMoved = true; }
                bool three = parts.Length == 3;
                var spec = o.Architecture with
                {
                    Name = S(r, "name", "candidate"), OboDb = obo, Alpha = AlphaFor(parts, obo, nu), Currents = three ? parts : null,
                    SupplyRatio = three ? 1 : nu, Path = S(r, "path", "direct") == "180°" ? PeakingPath.HalfWave : PeakingPath.Direct,
                    NodeSwing = R(r, "node", 1), NodeSlope = R(r, "slope", 0), MatchSections = (int)R(r, "sections", 2), Centre = null,
                    Family = three ? ArchitectureFamily.ThreeWayTapped : ArchitectureFamily.TwoWay, FirstTurnOn = null, SecondTurnOn = null,
                };
                var cells = new JsonArray(spec.Name, Text(r, "obo"), text, Num(nu), S(r, "path", "direct"), Num(R(r, "node", 1)),
                    Num(R(r, "slope", 0)), Num(R(r, "sections", 2)), B(r, "on", true) ? "true" : "false");
                o.Candidates.Add(new CandidateRow(spec.Name, spec, B(r, "on", true), cells));
            }
        o.GainDb = Q(p, "gain", 14); o.FinalEff = R(p, "finalEff", 0); o.InterstageDb = Q(p, "interstage", 0.5); o.DriverDensity = R(p, "driverDensity", 10);
        o.DrvMm = R(p, "drvMm", 0); o.DrvLoad = R(p, "drvLoad", 0.3); o.DrvVgs = R(p, "drvVgs", 0); o.ModuleDrive = R(p, "moduleDrive", 27);
        foreach (var r in (Rows("moduleParts") ?? []).OfType<JsonObject>()) if (R(r, "value", 0) is > 0 and var v && PaModule.ValuesOf(one).Any(q => q.Name == S(r, "part", "")) && o.ModuleParts.All(q => q.Part != S(r, "part", ""))) o.ModuleParts.Add((S(r, "part", ""), v)); o.DriverDoc = p["driverDoc"] as JsonObject;
        o.GmMm = R(p, "gmMm", 0.25); o.CgsMm = R(p, "cgsMm", 1.2); o.CgdMm = R(p, "cgdMm", 0.04); o.RinMm = R(p, "rinMm", 12.5); o.RoffMm = R(p, "roffMm", 0);
        o.InMatch = o.OnePath ? "at peak" : S(p, "inMatch", "Cgs only");
        // X8: a device parameter (DOH-6b) — the model file it places, and what it is; a plain path is still read.
        o.Model = p["model"] is JsonValue mv && mv.TryGetValue<string>(out var ms) ? ms.Trim()
                : p["model"] is JsonObject mo && mo["model"] is JsonValue mov ? ((string?)mov ?? "").Trim() : "";
        if (p["model"] is JsonObject dev)
            o.Device = $"{(string?)dev["source"]} {(string?)dev["name"]}{(dev["kit"] is JsonValue k ? $" ({(string?)k})" : "")}"
                       + (dev["intrinsic"] is JsonArray ins ? ", intrinsic " + string.Join(" ", ins.Select(n => (string?)n)) : "");
        if (p["model"] is JsonObject dv && dv["size"] is JsonArray sizes
            && sizes.OfType<JsonObject>().FirstOrDefault(z => (string?)z["instance"] == "N") is { } nz && nz["max"] is JsonValue mx)
            o.DeviceMaxFingers = (double)mx;
        o.Pull = PullInputs.Read(p, one);
        o.LoadPullFile = p["lp"] is JsonValue lv && lv.TryGetValue<string>(out var ls) ? ls.Trim() : "";
        o.LoadPullMm = R(p, "lpMm", 0);
        o.Leads = S(p, "leads", "scale with fingers"); o.Levels = S(p, "levels", "ideal only");
        o.FingerW = Q(p, "fingerW", 0); o.FingerStep = Math.Max(1, (int)R(p, "fingerStep", 2)); o.ExLoads = Math.Max(1, (int)R(p, "exLoads", 4)); o.ExPoints = Math.Max(3, (int)R(p, "exPoints", 14));
        foreach (var path in o.Paths) path.Read(p);
        o.GateL = R(p, "gateL", 0.1); o.DrainL = R(p, "drainL", 0.05); o.GateBridge = R(p, "gateBridge", 0);
        if (Rows("chain") is JsonArray chain)
            foreach (var r in chain.OfType<JsonObject>())
                o.Chain.Add(new ChainRow((o.Type == AmplifierType.Doherty ? S(r, "path", "main") : S(r, "path", "output") == "input" ? whose + " in" : whose), S(r, "segment", "segment"), S(r, "state", "free"), S(r, "is", "series L"),
                    R(r, "value", 0), R(r, "deg", 0), S(r, "extra", ""), B(r, "access", false)));
        o.Arrangement = Was(S(p, "arrangement", o.Arrangement), ArrangementWords); o.Room = Was(S(p, "room", o.Room), RoomWords);
        o.DieThick = Q(p, "dieThick", 0.1e-3); o.PortKind = S(p, "portKind", o.PortKind); o.BiasLeads = S(p, "biasLeads", o.BiasLeads); o.DrawingUnits = S(p, "drawingUnits", o.DrawingUnits); o.Emission = B(p, "emission", true); o.EmissionLimit = R(p, "emissionLimit", -13); o.EmissionOffset = R(p, "emissionOffset", 4); o.PathStable = B(p, "pathStable", true); o.BoardAmAm = R(p, "boardAmAm", 0); o.RealChips = S(p, "boardChips", "ideal") == "real"; o.BoardIn = Q(p, "boardIn", 0); o.BoardOut = Q(p, "boardOut", 0); o.BoardCaps = S(p, "boardCaps", o.BoardCaps); o.GateBlocks = [.. o.Paths.Select(q => Q(p, q.Path.With("gateBlock"), 0))]; o.OutBlock = Q(p, "outBlock", 0); o.OutCaps = S(p, "outCaps", o.OutCaps); o.GainGoal = Q(p, "gainGoal", 15); o.PathLoss = Q(p, "pathLoss", 0);
        o.DieTechnology = p["dieTech"] as JsonObject; o.DieTech = TechText(p["dieTech"]); o.PcbTech = TechText(p["pcbTech"]); o.PcbTechnology = p["pcbTech"] as JsonObject;
        o.Cshunt = Q(p, "cshunt", 120e-12); o.CshuntFree = B(p, "cshuntFree", false);
        o.DieMmPerMm = R(p, "dieLen", 0.1); o.DieDepth = Q(p, "dieDepth", 0.9e-3); o.CapDepth = Q(p, "capDepth", 0.5e-3); o.CapBeside = S(p, "capAt", "before the die") == "beside the die"; o.Joined = S(p, "combiner", "on the board") == "in the package"; o.IpdWidth = R(p, "ipdWidth", 0.2) * 1e-3; o.IpdLength = R(p, "ipdLength", 1.5) * 1e-3; o.IpdShift = R(p, "ipdShift", 0) * 1e-3; o.NodeAtPeaking = o.Joined || S(p, "nodeAt", "main") == "peaking";
        o.DieW = Q(p, "dieW", 0); o.DieH = Q(p, "dieH", 0); o.DieDrive = R(p, "dieDrive", 0); o.DieGate = o.OnePath ? 0 : R(p, "dieGate", 0); o.DieSplit = double.TryParse(S(p, "dieSplit", ""), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double ds) ? Math.Clamp(ds, -3, 4) : null; o.DieOut = S(p, "dieOut", o.DieOut); o.DieIn = S(p, "dieIn", o.DieIn);
        FloorStep.Read(p, o);
        MountStep.Read(p, o);
        if (!o.OnePath && o.FloorHow == FloorSpec.Folded) o.FloorHow = FloorSpec.Straight;
        o.DieMesh = S(p, "dieMesh", "Quick");
        foreach (var r in (Rows(o.OnePath ? "dieWhere" : "dieWhere2") ?? []).OfType<JsonObject>()) if (S(r, "where", "Die") != "Die" && (o.OnePath ? PaDie.Blocks : PaDie.DohertyBlocks).Any(b => b.Group == S(r, "block", "")) && !o.DieOff.Contains(S(r, "block", ""))) o.DieOff.Add(S(r, "block", ""));
        foreach (var r in (Rows("dieParts") ?? []).OfType<JsonObject>())
            if (R(r, "value", 0) is > 0 and var v && DieStep.Values.Any(q => q.Name == S(r, "part", "")) && o.DieParts.All(q => q.Part != S(r, "part", ""))) o.DieParts.Add((S(r, "part", ""), v));
        o.GateRMm = R(p, "gateR", 0); o.GateRPeakMm = R(p, "gateRPeak", 0); o.GateFeedR = Q(p, "gateFeedR", 2);
        if (one) { o.DieAsMain = [false, R(p, "dieTempDriver", 0) == 0]; o.DieC = [R(p, "dieTempFinal", 100), R(p, o.DieAsMain[1] ? "dieTempFinal" : "dieTempDriver", 100)]; }
        else { o.DieAsMain = [false, R(p, "dieTempPeak", 0) == 0, R(p, "dieTempDriver", 0) == 0]; o.DieC = [R(p, "dieTemp", 100), R(p, o.DieAsMain[1] ? "dieTemp" : "dieTempPeak", 100), R(p, o.DieAsMain[2] ? "dieTemp" : "dieTempDriver", 100)]; }
        o.OwnHeat = S(p, "dieFrom", "Typed") is "Own heat" or "heat sink"; o.Coin = S(p, "padTo", "plated holes") == "copper coin"; o.TuneRatio = R(p, "tuneRatio", 1); o.TuneGainDb = Q(p, "tuneGain", 15); o.GateLineMm = R(p, "gateLine", 0); o.LeadKeep = Q(p, "leadKeep", 1e-3); o.PartGap = Q(p, "partGap", 0.3e-3); o.InGap = Q(p, "inGap", 0.6e-3); o.GateLoop = Q(p, "gateLoop", 0.3e-3); o.DrainLoop = Q(p, "drainLoop", 0.5e-3); o.ShuntLoop = Q(p, "shuntLoop", 0); o.OutRes = Q(p, "outRes", 0); o.InRes = Q(p, "inRes", 0);
        o.BoardTempC = o.SinkC = R(p, "sinkTemp", 85); o.SolderLimitC = R(p, "solderLimit", 105); o.DieLimitC = R(p, "dieLimit", 225); o.SolderUm = R(p, "solderUm", 50); o.SolderK = R(p, "solderK", 58);
        o.SinkMm = R(p, "sinkMm", 3); o.SinkMetal = S(p, "sinkMetal", o.SinkMetal);
        o.DecC = Q(p, "decC", 10e-9); o.DecSelf = Q(p, "decSelf", 0); o.DecOwnR = Q(p, "decOwnR", 0); o.DecR = Q(p, "decR", 0.5); o.DecL = Q(p, "decL", 0.3e-9);
        o.RfLimit = R(p, "rfLimit", 30);
        o.JMatch = one ? S(p, "jMatchFinal", "at peak") : S(p, "jMatch", o.JMatch); o.JBetween = R(p, "jBetween", 0.7); o.JHold = one ? R(p, "jHoldFinal", 10) : R(p, "jHold", 0); o.JMaxDrive = R(p, "jMaxDrive", 10);
        o.Splitter = S(p, "splitter", o.Splitter); o.Smt = S(p, "smt", o.Smt); o.TwoDrives = B(p, "twoDrives", false); o.BiasScale = R(p, "biasScale", 1); o.VtSigma = R(p, "vtSigma", 0.1); o.EtBias = R(p, "etBias", 0);
        o.PlaceName = one ? S(p, "placeNameFinal", "Amplifier") : S(p, "placeName", o.PlaceName); o.KeepInStep = B(p, "keepInStep", false); o.Bench = S(p, one ? "benchFinal" : "bench", o.Bench); o.EmHow = S(p, "emHow", o.EmHow); o.EmWires = B(p, "emWires", true); o.KeepEquations = B(p, "keepEq", true); o.Shield = B(p, "emShield", false); o.ShieldHeight = Q(p, "shieldHeight", 3e-3); o.ShieldMargin = Q(p, "shieldMargin", 3e-3); o.ShieldWall = Q(p, "shieldWall", 1e-3); o.ShieldPitch = Q(p, "shieldPitch", 0); o.ShieldDrill = Q(p, "shieldDrill", 0.3e-3); o.EmBond = S(p, "emBond", o.EmBond); o.EmMesh = Q(p, "emMesh", o.EmMesh); o.ReportShows = EmStep.Shows(S(p, "reportOn", o.ReportShows)); o.DpdEm = S(p, "dpdOn", EmStep.OnEquations) == EmStep.On3dEm;
        o.DpdIter = Math.Clamp((int)R(p, "dpdIter", 1), 1, 3); o.DpdModel = S(p, "dpdModel", o.DpdModel); o.DpdLearn = S(p, "dpdLearn", o.DpdLearn); o.DpdAt = S(p, "dpdAt", o.DpdAt); o.AverageOverSymbol = S(p, "avgOver", "Slot") == "Symbol"; o.DpdCfr = Q(p, "dpdCfr", 0); o.CarrierMHz = double.TryParse(S(p, "carrier", "20 MHz").Split(' ')[0], System.Globalization.CultureInfo.InvariantCulture, out double wide) ? wide : 20;
        o.BiasLines = (int)R(p, "biasLines", 2); o.BiasZ = Q(p, "biasZ", 30);
        o.BiasFree = B(p, "biasFree", false); o.BiasC = Q(p, "biasC", 12e-12); o.BiasCL = Q(p, "biasCL", 0); o.FeedW = Q(p, "feedW", 0.5e-3);
        o.InPkg = S(p, "inPkg", "none"); o.InPkgR = Q(p, "inPkgR", 5);
        o.InPkgPads = S(p, "inPads", "by type") switch { "1" => 1, "2" => 2, _ => PackageInput.UsualPads(o.InPkg == "IPD") };
        o.KeepInputC = B(p, "keepInputC", false);
        if (Rows("gateDamping") is JsonArray damping)
            foreach (var r in damping.OfType<JsonObject>())
                o.GateDamping.Add((S(r, "device", whose), Math.Clamp(R(r, "deg", 90), 15, 120), Q(r, "rf", 0), Q(r, "r", 0), Q(r, "l", 0), Q(r, "c", 0)));
        if (Rows("inParts") is JsonArray inParts)
            foreach (var r in inParts.OfType<JsonObject>())
                { if (R(r, "count", 8) < 1) o.Filled.Add(S(r, "device", whose) + " gate"); o.InParts.Add((S(r, "device", whose), Q(r, "c", 0), R(r, "count", 8) is >= 1 and var wires0 ? (int)wires0 : 8, R(r, "dia", 2), Q(r, "l", 0), Q(r, "cl", 0))); }
        o.Gate2Free = B(p, "gate2Free", true);
        if (Rows("ownLines") is JsonArray typed)
            o.OwnLines = [.. typed.OfType<JsonObject>().Select(r => (S(r, "of", whose), R(r, "z", 50), R(r, "deg", 30)))];
        foreach (var r in (Rows("alap") ?? []).OfType<JsonObject>()) foreach (var (g, array) in LowGroups) if (B(r, g, false)) o.Low.Add($"{S(r, "device", whose)} {array}");
        o.ModuleLow = B(p, "moduleLow", false);
        if (Rows("gate2f0") is JsonArray traps)
            foreach (var r in traps.OfType<JsonObject>())
                o.Gate2f0.Add((S(r, "device", whose), B(r, "on", false), Q(r, "c", 0), (int)Math.Max(1, R(r, "count", 8)), R(r, "dia", 2), Math.Clamp(R(r, "at", 1.1), 0.5, 2)));
        foreach (string device in o.Paths.Select(q => q.Path.Id))
            if (o.InParts.All(r => r.Device != device)) o.InParts.Add((device, 0, 8, 2, 0, 0));
        if (p["bbCaps"] is JsonArray caps)
            foreach (var r in caps.OfType<JsonObject>()) o.BbCaps.Add(new BasebandCap(Q(r, "c", 10e-6), Q(r, "l", 0.3e-9), Q(r, "r", 0.01)));
        else o.BbCaps.Add(new BasebandCap(10e-6));
        if (Rows("wires") is JsonArray wires)
            foreach (var r in wires.OfType<JsonObject>())
            {
                string array = o.Type == AmplifierType.Doherty ? S(r, "array", "main series") : $"{whose} {S(r, "array", "series")}";
                bool fill = R(r, "count", 12) < 1 && array.EndsWith("series", StringComparison.Ordinal);
                if (fill) o.Filled.Add(array);
                o.Wires.Add((array, fill ? array == whose + " series" ? 12 : 16 : (int)R(r, "count", 12), R(r, "dia", 2), R(r, "len", 2)));
            }
        else foreach (var q in o.Paths) o.Wires.AddRange([($"{q.Path.Id} series", q.Path.Index == 0 ? 12 : 16, 2, 2), ($"{q.Path.Id} shunt", 8, 2, 2.5)]);
        o.Starts = Math.Max(1, (int)R(p, "starts", 6)); o.LimGain = R(p, "limGain", 3); o.LimPm = R(p, "limPm", 0); o.SpreadCds = R(p, "spreadCds", 0);
        o.Drive = R(p, "drive", 1); o.F = Q(p, "f", 2e9); o.View92 = S(p, "view92", "at output power");
        return o;
    }

    public bool CandidatesMoved;

    /// <summary>One path's supply, bias, load and candidates.</summary>
    private void ReadClass(JsonObject p)
    {
        double rated = RatedProcess.Supply;
        First.Vdd = Q(p, "finalVdd", rated);
        if (Math.Abs(First.Vdd - Vdd) < 1e-9) First.Vdd = rated;          // at the old process's rating: it goes to the new one's
        if (Math.Abs(First.Vdd - Q(p, "finalVdd", rated)) > 1e-9) Moved["finalVdd"] = Volts(First.Vdd);
        double least = RatedProcess.Knee + 0.05 * RatedProcess.Swing;
        if (RatedProcess.Swing > 0 && First.Vdd < least) { RailProblem = ("finalVdd", $"Below the {RatedProcess.Knee.ToString("0.#", CultureInfo.InvariantCulture)} V knee"); First.Vdd = least; }
        double typed = R(p, "idq", 4.8);
        IdqOfMax = S(p, "idqIn", "% of Imax") == "mA/mm" ? OfMax(typed / 1000) : typed / 100;
        IdqOfMax = Math.Clamp(IdqOfMax, 0, 0.49);
        LoadAt = Math.Clamp(R(p, "loadAt", 0.7), 0, 1); PeakCompDb = Math.Clamp(Q(p, "peakComp", 3), 0.5, 6); SecondDeg = R(p, "h2Phase", 180); MaxHeat = R(p, "maxHeat", 1.5);
        foreach (var r in (p["classes"] as JsonArray ?? []).OfType<JsonObject>())
        {
            double idq = Math.Clamp(R(r, "idq", 4.8), 0, 49), load = Math.Clamp(R(r, "load", 0.7), 0, 1), comp = Math.Clamp(Q(r, "comp", 3), 0.5, 6), vdd = Math.Max(least, Q(r, "vdd", rated));
            bool on = B(r, "on", true); string name = S(r, "name", "candidate");
            Classes.Add(new(name, idq / 100, load, comp, vdd, on, ClassCells(name, idq / 100, load, comp, vdd, on)));
        }
    }

    public static JsonArray ClassCells(string name, double idqOfMax, double load, double compressionDb, double vdd, bool on = true) =>
        new(name, Num(100 * idqOfMax), Num(load), $"{compressionDb.ToString("0.##", CultureInfo.InvariantCulture)} dB", Volts(vdd), on ? "true" : "false");

    /// <summary>A quiescent current in A/mm over the most current, which rises with it.</summary>
    private double OfMax(double perMm)
    {
        double lo = 0, hi = 0.49;
        for (int i = 0; i < 50; i++) { double m = 0.5 * (lo + hi); if (SinglePath.Bias(SinglePath.BiasFor(m), Process).PerMm < perMm) lo = m; else hi = m; }
        return hi;
    }

    /// <summary>The two drain supplies. A document from before them says one supply, the process's own, or a main lowered by a ratio; and a
    /// rail that was at the old process's rating goes to the new one's.</summary>
    private void Rails(JsonObject p)
    {
        double rated = RatedProcess.Supply, shown = Vdd;
        First.Vdd = Q(p, "mainVdd", rated); Peaking.Vdd = Q(p, "peakVdd", rated);
        string was = S(p, "supplies", "rails");
        if (was != "rails")
        {
            Peaking.Vdd = First.Vdd = rated;
            if (was != "one" && S(p, "family", "") != "3-way tapped") First.Vdd = Math.Round(RatedProcess.Knee + RatedProcess.Swing / R(p, "nu", 1), 1);
            Moved["supplies"] = "rails";
        }
        else
        {
            if (Math.Abs(First.Vdd - shown) < 1e-9) First.Vdd = rated;
            if (Math.Abs(Peaking.Vdd - shown) < 1e-9) Peaking.Vdd = rated;
        }
        if (Math.Abs(First.Vdd - Q(p, "mainVdd", rated)) > 1e-9) Moved["mainVdd"] = Volts(First.Vdd);
        if (Math.Abs(Peaking.Vdd - Q(p, "peakVdd", rated)) > 1e-9) Moved["peakVdd"] = Volts(Peaking.Vdd);
        double least = RatedProcess.Knee + 0.05 * RatedProcess.Swing;
        if (RatedProcess.Swing > 0 && Math.Min(First.Vdd, Peaking.Vdd) < least)
        {
            RailProblem = (First.Vdd < least ? "mainVdd" : "peakVdd", $"Below the {RatedProcess.Knee.ToString("0.#", CultureInfo.InvariantCulture)} V knee");
            First.Vdd = Math.Max(First.Vdd, least); Peaking.Vdd = Math.Max(Peaking.Vdd, least);
        }
    }

    public (string Param, string Text)? RailProblem;

    public static string Volts(double v) => v.ToString("0.##", CultureInfo.InvariantCulture) + " V";

    /// <summary>The typed ratio, or what a document from before it said: classic or a typed α, or a three-way's sizes.</summary>
    private void Sizes(JsonObject p)
    {
        RatioText = S(p, "ratio", "1:1.5").Trim();
        string mode = S(p, "alphaMode", "ratio"), family = S(p, "family", "by ratio");
        string? was = family == "3-way tapped" ? string.Join(":", S(p, "sizes3", "21, 39, 54").Split([',', ';', '+', ' '], StringSplitOptions.RemoveEmptyEntries).Select(t => t.Replace("mm", "")))
            : mode == "classic" ? RatioOf(ClassicRatio(OboDb)) : mode == "typed" ? "1:" + R(p, "alpha", 1.51).ToString("0.###", CultureInfo.InvariantCulture) : null;
        if (was is not null && ReadRatio(was) is not null) { RatioText = was; Moved["ratio"] = was; }
        if (mode != "ratio") Moved["alphaMode"] = "ratio";
        if (family != "by ratio") Moved["family"] = "by ratio";
        if (ReadRatio(RatioText) is { } r) Ratio = r;
        else RatioProblem = "e.g. 1:1, 1:1.5 or 1:2:2";
    }

    /// <summary>The key of everything a cursor does not change: the parameters less the cursors and the view switches.</summary>
    public string HeavyKey()
    {
        var c = (JsonObject)Raw.DeepClone();
        foreach (var k in new[] { "drive", "f", "view92", "tryRow", "loadRow", "bench", "benchFinal", "pathStable", "pathLoss", "gainGoal", "emission", "emissionLimit", "emissionOffset" }.Concat(Phase4Keys)) c.Remove(k);
        // What the plugin itself sends back (the best centre, a preset's values, an older document's words) comes in again with the next
        // change: it is the same design, not one to work out again.
        foreach (var k in new[] { "supplies", "nu", "alphaMode", "alpha", "family", "sizes3" }) c.Remove(k);
        if (CentreMode == "best") c.Remove("f0");
        if (Signal != "Typed PAPR") c.Remove("papr");
        if (ProcessName != "Typed") foreach (var k in new[] { "vdd", "density", "roptmm", "cds" }) c.Remove(k);
        if (OnePath) { c["finalVdd"] = First.Vdd; return c.ToJsonString(); }
        c["mainVdd"] = First.Vdd; c["peakVdd"] = Peaking.Vdd; c["ratio"] = string.Join(":", Ratio);
        c["candidates"] = new JsonArray([.. Candidates.Select(x => (JsonNode)x.Cells.DeepClone())]);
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

    /// <summary>What the pages call each arrangement and room, and the words the state of a saved design was keyed with.</summary>
    public static readonly (string Shown, string Kept)[] ArrangementWords =
        [("series wires", "series wires only"), ("shunt L", "series and shunt wires"), ("shunt L plus T match", "shunt wires and Cmatch")];
    public static readonly (string Shown, string Kept)[] RoomWords = [("blocking and T match", "Cshunt and Cmatch"), ("blocking only", "Cshunt only")];
    private static string Was(string text, (string Shown, string Kept)[] words) => words.FirstOrDefault(w => w.Shown == text).Kept ?? text;
    public static string Shown(string kept) => ArrangementWords.Concat(RoomWords).FirstOrDefault(w => w.Kept == kept).Shown ?? kept;

    /// <summary>A technology as circuitRF delivers one, by the text that names it; a plain text is that text.</summary>
    private static string TechText(JsonNode? n) => n is JsonObject o ? (string?)o["ref"] ?? "" : n is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";

    public static string S(JsonObject p, string key, string fallback) => p[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : fallback;

    public static bool B(JsonObject p, string key, bool fallback) => p[key] is JsonValue v && v.TryGetValue<bool>(out bool b) ? b
        : p[key] is JsonValue s && s.TryGetValue<string>(out var t) ? t == "true" : fallback;
}
