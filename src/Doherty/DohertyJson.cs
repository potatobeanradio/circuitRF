using System.Text.Json;
using System.Text.Json.Nodes;

namespace CircuitRF.Doherty;

/// <summary>Everything one headless evaluation needs: the problem, the grid, the signal and the bandwidth conditions.</summary>
public sealed record DohertyRequest
{
    public required DohertyProblem Problem { get; init; }
    public required double[] Frequencies { get; init; }
    public required double[] Drives { get; init; }
    public SignalDistribution Signal { get; init; } = SignalDistribution.ClippedRayleigh(8);
    public IReadOnlyList<(double Low, double High)> Bands { get; init; } = [];
    public BandwidthRule Rule { get; init; } = new();
    /// <summary>Rated W/mm, output loss and roll-off for the power ledger; none leaves the ledger out.</summary>
    public (double Density, double LossDb, double RollOffDb)? Process { get; init; }
}

/// <summary>The JSON description a headless run takes, and the JSON it returns. Values are base SI (Hz, W, V, A, Ω, H,
/// F); angles are degrees. A description either lists devices, drives and a network, or names a family and its spec.</summary>
public static class DohertyJson
{
    public static DohertyRequest Read(string json)
    {
        var root = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })?.AsObject()
                   ?? throw new FormatException("The description is not a JSON object.");
        DohertyProblem problem = root["family"] is { } fam
            ? ReadFamily((string?)fam ?? "", root)
            : ReadExplicit(root);

        double[] fs = root["grid"]?["frequencies"] is { } fn ? Axis(fn) : [problem.Centre];
        double[] xs = root["grid"]?["drives"] is { } dn ? Axis(dn) : Evaluator.Linspace(0.02, 1, 50);
        var signal = root["signal"] is JsonObject so
            ? (so["ratio"] is JsonArray ra && so["weight"] is JsonArray wa
                ? SignalDistribution.FromHistogram([.. ra.Select(v => (double)v!)], [.. wa.Select(v => (double)v!)], Str(so, "description") ?? "histogram")
                : SignalDistribution.ClippedRayleigh(Num(so, "paprDb", problem.OboDb)))
            : SignalDistribution.ClippedRayleigh(problem.OboDb);
        var bands = root["bands"] is JsonArray ba
            ? ba.Select(b => ((double)b![0]!, (double)b[1]!)).ToList()
            : [];
        var rule = new BandwidthRule { BackoffDb = problem.OboDb };
        if (root["bandwidth"] is JsonObject bw)
            rule = rule with
            {
                BackoffDb = Num(bw, "backoffDb", problem.OboDb),
                EfficiencyFloor = Num(bw, "floor", 0.60),
                PeakToleranceDb = bw["peakToleranceDb"] is null ? 1.0 : Num(bw, "peakToleranceDb", 1.0),
                Reference = Str(bw, "reference") switch
                {
                    "actualPeak" => BackoffReference.ActualPeak,
                    "fixedDrive" => BackoffReference.FixedDrive,
                    _ => BackoffReference.SpecifiedPeak,
                },
                FixedDrive = Num(bw, "fixedDrive", problem.Drives.Count > 1 ? problem.Drives[1].TurnOn : 0),
            };
        (double, double, double)? process = root["process"] is JsonObject po
            ? (Num(po, "density", 10), Num(po, "lossDb", 0.5), Num(po, "rollOffDb", 0.5))
            : null;
        return new DohertyRequest { Problem = problem, Frequencies = fs, Drives = xs, Signal = signal, Bands = bands, Rule = rule, Process = process };
    }

    private static DohertyProblem ReadFamily(string family, JsonObject o)
    {
        if (family != "twoWay") throw new FormatException($"Unknown family '{family}'; the families are: twoWay.");
        var s = new TwoWaySpec();
        s = s with
        {
            Centre = Num(o, "centre", s.Centre),
            PeakPower = o["averagePower"] is not null
                ? Num(o, "averagePower", 0) * Math.Pow(10, Num(o, "oboDb", s.OboDb) / 10)
                : Num(o, "peakPower", s.PeakPower),
            OboDb = Num(o, "oboDb", s.OboDb),
            Vdd = Num(o, "vdd", s.Vdd),
            Knee = Num(o, "knee", s.Knee),
            Alpha = o["alpha"] is null ? null : Num(o, "alpha", 1),
            SupplyRatio = Num(o, "supplyRatio", s.SupplyRatio),
            PeakingLaw = Law(Str(o, "peakingLaw") ?? "classC"),
            NodeSwing = Num(o, "nodeSwing", s.NodeSwing),
            HalfWavePeakingPath = o["halfWavePeakingPath"] is { } h && (bool)h,
            PeakingLineFactor = Num(o, "peakingLineFactor", s.PeakingLineFactor),
            MatchSections = (int)Num(o, "matchSections", 0),
            MatchPositions = o["matchPositions"] is JsonArray mp ? [.. mp.Select(v => (double)v!)] : null,
            Termination = Num(o, "termination", s.Termination),
            PhaseSlopeDeg = Num(o, "phaseSlopeDeg", 0),
            PhaseModulationDeg = Num(o, "phaseModulationDeg", 0),
            LineQ = Num(o, "lineQ", 0),
        };
        return TwoWay.Classic(s);
    }

    private static DohertyProblem ReadExplicit(JsonObject o)
    {
        double centre = Num(o, "centre", double.NaN);
        if (double.IsNaN(centre)) throw new FormatException("'centre' (Hz) is required.");
        var devices = (o["devices"] as JsonArray ?? throw new FormatException("'devices' is required."))
            .Select(d => (IDevice)new IdealDevice(Str(d!.AsObject(), "name") ?? "device", Num(d.AsObject(), "vdd", 0), Num(d.AsObject(), "knee", 0), Num(d.AsObject(), "peakCurrent", 0)))
            .ToList();
        var drives = (o["drives"] as JsonArray ?? throw new FormatException("'drives' is required."))
            .Select(d =>
            {
                var x = d!.AsObject();
                return new DriveLaw
                {
                    Law = Law(Str(x, "law") ?? "classB"),
                    TurnOn = Num(x, "turnOn", 0),
                    PhaseDeg = Num(x, "phaseDeg", 0),
                    PhaseScales = x["phaseScales"] is not { } ps || (bool)ps,
                    PhaseSlopeDeg = Num(x, "phaseSlopeDeg", 0),
                    PhaseModulationDeg = Num(x, "phaseModulationDeg", 0),
                };
            }).ToList();
        var net = o["network"]?.AsObject() ?? throw new FormatException("'network' is required.");
        var paths = (net["paths"] as JsonArray ?? throw new FormatException("'network.paths' is required."))
            .Select(p => (IReadOnlyList<Element>)Elements(p as JsonArray)).ToList();
        var load = net["load"]?.AsObject() ?? throw new FormatException("'network.load' is required.");
        var term = new Termination(Num(load, "r", double.NaN), Num(load, "x", 0), Num(load, "xSlope", 0));
        if (double.IsNaN(term.R)) throw new FormatException("'network.load.r' (Ω) is required.");
        return new DohertyProblem
        {
            Name = Str(o, "name") ?? "",
            Centre = centre,
            Devices = devices,
            Drives = drives,
            Network = new StarNetwork(paths, Elements(load["chain"] as JsonArray), term, centre),
            SpecifiedPeak = Num(o, "specifiedPeak", double.NaN) is var sp && !double.IsNaN(sp) ? sp : throw new FormatException("'specifiedPeak' (W) is required."),
            OboDb = Num(o, "oboDb", 8),
        };
    }

    private static List<Element> Elements(JsonArray? a)
    {
        var list = new List<Element>();
        if (a is null) return list;
        foreach (var n in a)
        {
            var e = n!.AsObject();
            list.Add((Str(e, "kind") ?? "") switch
            {
                "line" => Element.Line(Num(e, "z0", double.NaN), Num(e, "deg", double.NaN), Num(e, "at", 0), Num(e, "q", 0)),
                "series" => Element.SeriesBranch(Num(e, "r", 0), Num(e, "l", 0), Num(e, "c", 0)),
                "shunt" => Element.ShuntBranch(Num(e, "r", 0), Num(e, "l", 0), Num(e, "c", 0)),
                "transformer" => Element.IdealTransformer(Num(e, "ratio", 1)),
                var k => throw new FormatException($"Unknown element kind '{k}'; the kinds are line, series, shunt and transformer."),
            });
        }
        return list;
    }

    private static ConductionLaw Law(string s) => s switch
    {
        "classB" => ConductionLaw.ClassB,
        "linear" => ConductionLaw.Linear,
        "classC" => ConductionLaw.ClassC,
        _ => throw new FormatException($"Unknown law '{s}'; the laws are classB, linear and classC."),
    };

    private static double[] Axis(JsonNode n) => n switch
    {
        JsonArray a => [.. a.Select(v => (double)v!)],
        JsonObject o => Evaluator.Linspace(Num(o, "start", 0), Num(o, "stop", 0), (int)Num(o, "count", 1)),
        _ => [(double)n],
    };

    private static double Num(JsonObject o, string key, double fallback) => o[key] is { } v ? (double)v : fallback;

    private static string? Str(JsonObject o, string key) => o[key] is { } v ? (string?)v : null;

    /// <summary>The evaluation of a request, as JSON: the grid itself, both §9.2 views at each frequency, the D-5
    /// bandwidth and band results with their conditions, and the power ledger when a process is given.</summary>
    public static JsonObject Run(DohertyRequest r) => Result(r, Evaluator.Solve(r.Problem, r.Frequencies, r.Drives));

    public static JsonObject Result(DohertyRequest r, Grid g)
    {
        var p = r.Problem;
        JsonArray PerPoint(Func<int, int, double> f)
        {
            var a = new JsonArray();
            for (int fi = 0; fi < g.Nf; fi++)
            {
                var row = new JsonArray();
                for (int xi = 0; xi < g.Nx; xi++) row.Add(Clean(f(fi, xi)));
                a.Add(row);
            }
            return a;
        }

        var devices = new JsonArray();
        for (int k = 0; k < g.Nd; k++)
        {
            int kk = k;
            devices.Add(new JsonObject
            {
                ["name"] = p.Devices[k].Name,
                ["level"] = p.Devices[k].Level,
                ["swingLimit"] = p.Devices[k].SwingLimit,
                ["peakCurrent"] = p.Devices[k].PeakCurrent,
                ["swingRatio"] = PerPoint((fi, xi) => g.SwingRatio(fi, xi, kk)),
                ["currentRatio"] = PerPoint((fi, xi) => g.CurrentRatio(fi, xi, kk)),
                ["loadRe"] = PerPoint((fi, xi) => g.LoadAt(fi, xi, kk).Real),
                ["loadIm"] = PerPoint((fi, xi) => g.LoadAt(fi, xi, kk).Imaginary),
                ["pdc"] = PerPoint((fi, xi) => g.DevicePdc[g.Index(fi, xi) * g.Nd + kk]),
            });
        }

        JsonArray View(ViewPoint[] v) => [.. v.Select(x => (JsonNode)new JsonObject
        {
            ["frequency"] = x.Frequency, ["power"] = x.Power, ["peakPower"] = x.PeakPower,
            ["headroomDb"] = Clean(x.HeadroomDb), ["lacksHeadroom"] = x.LacksHeadroom,
            ["efficiency"] = x.Efficiency, ["reached"] = x.Reached,
            ["averageEfficiency"] = x.AverageEfficiency, ["averageDelivered"] = x.AverageDelivered,
        })];

        var bw = Bandwidth.Contiguous(g, p.Centre, r.Rule);
        var o = new JsonObject
        {
            ["centre"] = p.Centre,
            ["specifiedPeak"] = p.SpecifiedPeak,
            ["oboDb"] = p.OboDb,
            ["signal"] = r.Signal.Description,
            ["frequencies"] = new JsonArray([.. g.Frequencies.Select(v => (JsonNode)v)]),
            ["drives"] = new JsonArray([.. g.Drives.Select(v => (JsonNode)v)]),
            ["pout"] = PerPoint((fi, xi) => g.Pout[g.Index(fi, xi)]),
            ["pdc"] = PerPoint((fi, xi) => g.Pdc[g.Index(fi, xi)]),
            ["efficiency"] = PerPoint(g.Efficiency),
            ["gainDb"] = PerPoint(g.GainDb),
            ["phaseDeg"] = PerPoint(g.PhaseDeg),
            ["clipLoss"] = PerPoint((fi, xi) => g.ClipLoss[g.Index(fi, xi)]),
            ["devices"] = devices,
            ["atOutputPower"] = View(EfficiencyViews.AtOutputPower(g, r.Signal, r.Rule.PeakToleranceDb)),
            ["atBackoffFromActualPeak"] = View(EfficiencyViews.AtBackoffFromActualPeak(g, r.Signal)),
            ["bandwidth"] = new JsonObject
            {
                ["fraction"] = bw.Fraction, ["low"] = bw.Low, ["high"] = bw.High, ["centre"] = bw.Centre,
                ["limitedBy"] = bw.LimitedBy, ["conditions"] = bw.Conditions,
            },
        };
        if (r.Bands.Count > 0)
        {
            var b = Bandwidth.WorstInBands(g, r.Bands, r.Rule);
            o["bands"] = new JsonObject
            {
                ["worstEfficiency"] = Clean(b.WorstEfficiency), ["worstEfficiencyAt"] = b.WorstEfficiencyAt,
                ["worstPeakDb"] = Clean(b.WorstPeakDb), ["worstPeakAt"] = b.WorstPeakAt, ["pass"] = b.Pass, ["conditions"] = b.Conditions,
            };
        }
        if (r.Process is { } pr && p.Devices.Count == 2)
        {
            var led = PowerLedger.TwoWay(p.SpecifiedPeak, pr.Density, pr.LossDb, pr.RollOffDb,
                p.Devices[1].PeakCurrent / p.Devices[0].PeakCurrent, p.Drives[1]);
            o["powerLedger"] = new JsonObject
            {
                ["rows"] = new JsonArray([.. led.Rows.Select(x => (JsonNode)new JsonObject
                {
                    ["step"] = x.Step, ["addsDb"] = x.AddsDb, ["peripheryMm"] = x.PeripheryMm,
                    ["wPerMmAtConnector"] = x.WPerMmAtConnector, ["source"] = x.Source == LedgerSource.Estimate ? "estimate" : "calculated",
                })]),
                ["mainMm"] = led.MainMm, ["peakingMm"] = led.PeakingMm,
            };
        }
        return o;
    }

    private static JsonNode? Clean(double v) => double.IsFinite(v) ? JsonValue.Create(v) : null;
}
