// brief-em3d-146 M3 — an Optimizer or a Yield run on another computer. The whole run is there: it is sent as its verb, with the netlist
// and the options this circuitRF would have run it with, and nothing goes back and forth for each trial. Here stays the run object the
// panel made, which checked the setup and which the panel's Stop and Pause go to; HostStudy stands in for its Run. HostedStudy is the
// other end, the same call in the host's own circuitRF.

using System.Text.Json.Nodes;
using CircuitRF.Core.Design;
using CircuitRF.Design.Em3d;
using CircuitRF.Design.Layout.Em.ParametricEm;
using CircuitRF.Design.Optimization;
using CircuitRF.Design.Remote;
using CircuitRF.Design.Statistics;
using CircuitRF.Design.VendorLibraries;
using CircuitRF.Diagnostics;
using CircuitRF.Engine;
using RfCore.Data;
using RfCore.Export;

namespace CircuitRF.Design.Circuit;

/// <summary>What is sent beside the netlist.</summary>
internal sealed record StudyFile
{
    /// <summary>Beside the netlist's other files, and nowhere near the design's own.</summary>
    public const string Name = HostServe.Own + "/study.json", Answer = HostServe.Own + "/result.json", Picture = HostServe.Own + "/picture.npy";

    /// <summary>optimize, trials, corners, center, doe or sensitivity.</summary>
    public string Kind { get; init; } = "";

    /// <summary>run; for the Optimizer also snap and sensitivity, on <see cref="From"/>.</summary>
    public string Do { get; init; } = "run";

    /// <summary>The options' own type, as <see cref="RunWire"/> writes it.</summary>
    public JsonNode? Options { get; init; }
    public JsonNode? From { get; init; }

    /// <summary>What the netlist's text cannot say (<see cref="PreparedCircuit.PartTunables"/>, <see cref="PreparedCircuit.SourcePath"/>).</summary>
    public IReadOnlyList<VendorPartTunable> Parts { get; init; } = [];
    public string? Source { get; init; }

    /// <summary><see cref="PreparedCircuit.StartsAt"/>.</summary>
    public IReadOnlyDictionary<string, string>? Start { get; init; }

    /// <summary>The values the run varies as the drawing had them when it was sent.</summary>
    public IReadOnlyDictionary<string, string>? Drawn { get; init; }

    /// <summary>The name of the results file the run writes; null: it writes none.</summary>
    public string? Writes { get; init; }
}

/// <summary>What came back.</summary>
/// <param name="Result">Null: the user chose this computer after all.</param>
/// <param name="Full">The Optimizer's best point with every enabled analysis.</param>
public sealed record StudyAnswer<T>(T? Result, DataSet? Full = null) where T : class;

/// <summary>What a panel asks whoever knows the hosts: where this run goes.</summary>
/// <param name="Verb">optimize or yield.</param>
/// <param name="Stage">Told what the run is waiting for, until it is going.</param>
/// <param name="Drawn">The values the run varies, as the drawing has them.</param>
/// <param name="Same">The host an earlier run of the panel was on, for more work on that run's result. Null: the one that is chosen now.</param>
public sealed record HostStudyAsk(PreparedCircuit Circuit, string Verb, CancellationToken Cancellation, Action<string> Stage, IReadOnlyDictionary<string, string>? Drawn = null, RemoteHost? Same = null);

/// <summary>One run on one host, from here.</summary>
public sealed class HostStudy(RemoteRunRequest request, HostCircuit what, RunControl? control)
{
    public RemoteHost Host => request.Host;

    /// <summary>A sentence about the run, beside its result: that it ran with another version, say.</summary>
    public Action<bool, string>? Say { get; init; }

    /// <summary>Told what the panel says in place of a stage: that the run is going there, and on how many cores.</summary>
    public Action<string>? Stage { get; init; }

    /// <summary>The values the run varies as the drawing had them when it was sent, which may be days ago.</summary>
    public IReadOnlyDictionary<string, string>? Drawn { get; init; }

    /// <summary>The run is over here, or left to go on there.</summary>
    public Action? Over { get; init; }

    private static string KindOf(object options) => options switch
    {
        OptimizationOptions => "optimize", StatisticalOptions => "trials", CornerOptions => "corners",
        CenteringOptions => "center", DoeOptions => "doe", SensitivityOptions => "sensitivity",
        _ => throw new ArgumentException(options.GetType().Name),
    };

    /// <summary>Makes the run and waits for it.</summary>
    /// <typeparam name="T">The run's result.</typeparam>
    /// <typeparam name="P">Its progress.</typeparam>
    /// <param name="options">What the run here was made with.</param>
    /// <param name="writes">Where its results file belongs.</param>
    /// <param name="hold">The run here: its Stop and Pause are passed on. Null: it has neither.</param>
    /// <param name="progress">Each of the run's own reports, all of them, in order.</param>
    /// <param name="picture">The best point's or the trials' data as they are now; the host's newest when the last one has arrived.</param>
    public StudyAnswer<T> Run<T, P>(PreparedCircuit circuit, object options, string? writes, RunHold? hold, Action<P>? progress, Action<DataSet>? picture,
                                    string @do = "run", OptimizationResult? from = null) where T : class
    {
        var wire = new RunWire();
        var sent = what.NetlistText is null && circuit.Text is { } asRead ? what with { NetlistText = asRead } : what;
        string kind = KindOf(options), top = Path.GetDirectoryName(Path.GetFullPath(what.NetlistPath))!;
        bool optimizer = kind == "optimize";
        var study = new StudyFile
        {
            Kind = kind, Do = @do, Options = wire.Node(options), From = from is null ? null : wire.Node(from), Parts = circuit.PartTunables,
            Source = circuit.SourcePath, Start = circuit.StartsAt, Drawn = Drawn, Writes = writes is null ? null : Path.GetFileName(writes),
        };
        (study.Options as JsonObject)?.Remove("ResultPath");
        string text = wire.Text(study);
        bool em = circuit is { Tb: { } tb, Lib: { } lib } && AnalysisChain.RunnableTops(tb).Any(t => EmModelSwitch.IsEm(t, tb, lib));

        HostServe? there = null;
        var waiting = new Queue<string>();
        void Tell(string order) { lock (waiting) if (there is null) waiting.Enqueue(order); else there.Tell(order); }
        if (hold is not null) hold.Told += Tell;
        try
        {
            var call = new HostCall(what.Key, what.Title, optimizer ? "optimizer" : "yield", rid =>
            {
                var inputs = HostCircuitRun.Inputs(sent, em, rid);
                inputs.AlsoText(Path.Combine(top, StudyFile.Name), text);
                return inputs;
            }, new JsonObject { ["analysis"] = optimizer ? "optimize" : "yield", ["path"] = Path.GetFullPath(what.NetlistPath), ["result"] = "summary" })
            {
                // Told apart from an older circuitRF, which has the analysis and would run it as the netlist alone says.
                Needs = "job pause", Estimates = false, Called = what.SourcePath,
                Ask = new(optimizer ? "optimizer" : "yield", kind, circuit.Tb?.Analyses.Count ?? 0, 1, 0),
                Outputs = writes is null ? new Dictionary<string, string>() : new Dictionary<string, string> { [HostServe.Own + "/" + Path.GetFileName(writes)] = Path.GetFullPath(writes) },
                Skip = f => f == StudyFile.Picture || f.StartsWith(StudyFile.Picture, StringComparison.Ordinal) || ("/" + f).Contains("/em-cache/", StringComparison.Ordinal)
                            || ("/" + f).Contains($"/{Snp2leModels.CacheFolder}/", StringComparison.Ordinal),
                OnStarted = run => { lock (waiting) { there = run; while (waiting.TryDequeue(out string? order)) run.Tell(order); } },
                OnProgress = data =>
                {
                    if (data["data"] is not JsonObject own) return;
                    if (own["cores"] is JsonValue cores) Stage?.Invoke($"On {request.Host.Display}, {(int)cores} core{((int)cores == 1 ? "" : "s")}");
                    // What a run by EM is doing between its reports; an older circuitRF there says nothing of it.
                    if (own["stage"] is JsonValue stage) Stage?.Invoke((string)stage!);
                    if (own["said"] is JsonValue said) Say?.Invoke(false, (string)said!);
                    if (own["held"] is JsonValue held) hold?.Holding((bool)held);
                    if (own["progress"] is { } p && wire.Read<P>(p) is { } report) progress?.Invoke(report);
                },
                Picture = picture is null ? null : (StudyFile.Picture, file => { if (Data(file) is { } data) picture(data); }),
                Record = r => r with
                {
                    WorkspaceCws = what.WorkspaceCws, DocumentText = sent.NetlistText, SetupText = text, ResultsRoot = top,
                    Options = new Dictionary<string, string>(r.Options) { ["study"] = kind, ["do"] = @do, ["label"] = what.Title, ["results"] = what.ResultsKey, ["file"] = what.ResultsFile ?? "", ["writes"] = writes ?? "", ["netlist"] = what.NetlistPath },
                },
            };
            var answer = request.Collect is null ? HostServe.Run(request, call, control, control?.Token ?? CancellationToken.None)
                                                 : HostServe.Collect(request, call, control, control?.Token ?? CancellationToken.None);
            request.NotRun = answer is { Refusal: not null, Started: false };
            return Read<T>(answer);
        }
        finally
        {
            if (hold is not null) { hold.Told -= Tell; hold.Holding(false); }
            Over?.Invoke();
        }
    }

    private StudyAnswer<T> Read<T>(HostAnswer answer) where T : class
    {
        try
        {
            foreach (string n in answer.Notes) Say?.Invoke(false, n);
            foreach (string w in answer.Warnings) Say?.Invoke(true, w);
            if (answer.RunHere) return new(null);
            if (answer.Cancelled) return new(HostedStudy.Ended<T>("Cancelled", null));
            if (answer.Refusal is { } refusal) return new(HostedStudy.Ended<T>("Refused", Said(refusal)));
            if (answer.Files.FirstOrDefault(f => f.Name == StudyFile.Answer).Copy is not { } copy || JsonNode.Parse(File.ReadAllText(copy)) is not JsonObject document)
            {
                string said = string.Join(" ", answer.Said.Where(d => d.Severity == "error").Select(d => d.Text));
                return new(HostedStudy.Ended<T>("Refused", Said(said.Length > 0 ? said : $"circuitRF on {request.Host.Display} gave no account of the run.")));
            }
            var wire = new RunWire(Path.GetDirectoryName(copy));
            var result = wire.Read<T>(document["result"], answer.Places);
            var full = wire.Read<DataSet>(document["full"]);
            (answer with { Files = [.. answer.Files.Where(f => !f.Name.StartsWith(HostServe.Own + "/", StringComparison.Ordinal) || answer.Places.HereFrom(f.Name) is { } to && !to.Contains(HostServe.Own, StringComparison.Ordinal))] }).Publish(w => Say?.Invoke(true, w));
            return new(result, full);
        }
        finally { answer.Clear(); }
    }

    private static Diagnostic Said(string sentence)
        => Diagnostic.Create("remote-host", DiagnosticSeverity.Error, "{sentence}", ("sentence", sentence));

    private static DataSet? Data(string file)
    {
        try { return DataSetImporter.Import(file).DataSet; }
        catch (Exception e) when (e is IOException or InvalidDataException or FormatException) { return null; }
    }

    /// <summary>The run a record is of, as the panel takes it up: its circuit, as it was sent.</summary>
    public static PreparedCircuit CircuitOf(RemoteRunRecord record)
    {
        string netlist = record.Options.GetValueOrDefault("netlist") ?? record.DocumentPath, dir = Path.GetDirectoryName(netlist)!;
        var study = new RunWire().Read<StudyFile>(JsonNode.Parse(record.SetupText))!;
        return Whole(PreparedCircuit.FromText(record.DocumentText ?? File.ReadAllText(netlist), dir, dir), study);
    }

    /// <summary><see cref="Drawn"/> of a run sent earlier.</summary>
    public static IReadOnlyDictionary<string, string>? DrawnOf(RemoteRunRecord record) => new RunWire().Read<StudyFile>(JsonNode.Parse(record.SetupText))?.Drawn;

    internal static PreparedCircuit Whole(PreparedCircuit circuit, StudyFile study)
    {
        if (study.Parts.Count > 0) circuit = circuit.With(study.Parts);
        if (study.Start is { } start) circuit = circuit.StartingAt(start, out _) ?? circuit;
        if (study.Source is not null) circuit.SourcePath = study.Source;
        return circuit;
    }

    /// <summary>The options it was sent with, for the same kind of run.</summary>
    public static T? OptionsOf<T>(RemoteRunRecord record)
        => new RunWire().Read<StudyFile>(JsonNode.Parse(record.SetupText)) is { } study ? new RunWire().Read<T>(study.Options) : default;
}

/// <summary>The same run in the host's own circuitRF, inside its <c>opt</c> or <c>yield</c> verb.</summary>
public static class HostedStudy
{
    /// <summary>This verb was started for a run another circuitRF sent: it makes that run, and nothing the command line says.</summary>
    public static bool IsHere => Environment.GetEnvironmentVariable(RemoteSettings.Hosted) is { Length: > 0 } && File.Exists(StudyFile.Name);

    /// <param name="offer">Told of the run's Pause, Resume and Stop before it begins.</param>
    /// <returns>The run's own sentence when it was refused.</returns>
    public static Diagnostic? Run(string netlist, CancellationToken ct, Action<RunProgress>? observer, Action<RunHold>? offer)
    {
        string own = Path.GetFullPath(HostServe.Own);
        var plain = new RunWire();
        var study = plain.Read<StudyFile>(JsonNode.Parse(File.ReadAllText(StudyFile.Name)))!;
        string? writes = study.Writes is null ? null : Path.Combine(own, study.Writes);
        var circuit = HostStudy.Whole(PreparedCircuit.FromFile(netlist, Path.GetDirectoryName(Path.GetFullPath(netlist))), study);

        long at = 0;
        void Tell(string line, JsonObject data, long total = 0) => observer?.Invoke(new RunProgress(line, at, total) { Data = data });
        void Report<P>(P p, string line, long done, long total) { at = done; Tell(line, new() { ["progress"] = plain.Node(p) }, total); }
        Tell("starting", new() { ["cores"] = Engine.Em3d.PhysicalCores.Current.Count });
        var picture = new Picture();
        T Held<T>(RunHold hold, Func<T> run)
        {
            hold.HeldChanged += held => { if (held) picture.Flush(); Tell(held ? "paused" : "going on", new() { ["held"] = held }); };
            offer?.Invoke(hold);
            return run();
        }

        object? result = null;
        DataSet? full = null, data = null;
        switch (study.Kind)
        {
            case "optimize":
            {
                var sinceSaid = System.Diagnostics.Stopwatch.StartNew();
                var run = OptimizationRun.Create(circuit, plain.Read<OptimizationOptions>(study.Options)! with
                {
                    Cancellation = ct,
                    EmActivity = a =>
                    {
                        if (a.Progress is not null && sinceSaid.ElapsedMilliseconds < 1000) return;
                        sinceSaid.Restart();
                        var data = new JsonObject { ["stage"] = a.Text };
                        if (a.Outcome is not null) data["said"] = "Optimizer: " + a.Text;
                        Tell(a.Text, data);
                    },
                    Progress = p =>
                    {
                        if (p.BestData is { } best) picture.Show(best);
                        Report(p with { BestData = null }, $"iteration {p.Iteration}: best cost {p.BestCost:G4}", p.Iteration, 0);
                    },
                });
                if (plain.Read<OptimizationResult>(study.From) is { } from) run.Adopt(from);
                if (study.Do == "sensitivity") { result = run.Sensitivity(ct: ct); break; }
                var best = Held(run.Hold, () => study.Do == "snap" ? run.SnapAndPolish(ct) : run.Run());
                full = WholeBest(circuit, run, best, ct);
                result = best;
                break;
            }
            case "trials":
            {
                StatisticalRun? run = null;
                run = StatisticalRun.Create(circuit, plain.Read<StatisticalOptions>(study.Options)! with
                {
                    Cancellation = ct, ResultPath = writes, Publish = picture.Show,
                    Progress = new Inline<StatisticalProgress>(p => Report(p, $"{p.Trials} trials", p.Trials, run!.Settings.EffectiveTrials)),
                });
                var done = Held(run.Hold, run.Run);
                (result, data) = (done, done.WrittenPath is null ? null : done.Data);
                break;
            }
            case "corners":
            {
                var run = CornerRun.Create(circuit, plain.Read<CornerOptions>(study.Options)! with
                {
                    Cancellation = ct, ResultPath = writes, Progress = new Inline<CornerProgress>(p => Report(p, $"{p.Done} of {p.Total} corners", p.Done, p.Total)),
                });
                var done = run.Run();
                (result, data) = (done, done.WrittenPath is null ? null : done.Data);
                break;
            }
            case "center":
            {
                var run = CenteringRun.Create(circuit, plain.Read<CenteringOptions>(study.Options)! with
                {
                    Cancellation = ct, ResultPath = writes, Progress = p => Report(p, $"{p.Stage}: iteration {p.Iteration}", p.Iteration, 0),
                });
                var done = Held(run.Hold, run.Run);
                (result, data) = (done, done.WrittenPath is null ? null : done.Verified?.Data);
                break;
            }
            case "doe":
            {
                var run = DoeRun.Create(circuit, plain.Read<DoeOptions>(study.Options)! with
                {
                    Cancellation = ct, ResultPath = writes, Progress = p => Report(p, $"{p.Done} of {p.Total} runs", p.Done, p.Total),
                });
                var done = Held(run.Hold, run.Run);
                (result, data) = (done, done.WrittenPath is null ? null : done.Data);
                break;
            }
            case "sensitivity":
            {
                var run = SensitivityRun.Create(circuit, plain.Read<SensitivityOptions>(study.Options)! with
                {
                    Cancellation = ct, ResultPath = writes, Progress = p => Report(p, $"{p.Done} of {p.Total} simulations", p.Done, p.Total),
                });
                var done = Held(run.Hold, run.Run);
                (result, data) = (done, done.WrittenPath is null ? null : done.Data);
                break;
            }
            default: return Diagnostic.Create("run-sent", DiagnosticSeverity.Error, "This circuitRF does not know the run '{kind}' it was sent.", ("kind", study.Kind));
        }
        ct.ThrowIfCancellationRequested();

        // The results file is written already, and is the result's data.
        var wire = new RunWire(own, data is null ? null : (data, study.Writes!));
        File.WriteAllText(StudyFile.Answer, new JsonObject { ["result"] = result is null ? null : wire.Node(result), ["full"] = full is null ? null : wire.Node(full) }.ToJsonString(RunWire.Plain));
        return null;
    }

    /// <summary>The Optimizer's best point once more with every enabled analysis, so every plot is of it. Null: there is none, or it did not evaluate.</summary>
    public static DataSet? WholeBest(PreparedCircuit circuit, OptimizationRun run, OptimizationResult? result, CancellationToken ct)
    {
        if (result is not { Outcome: OptimizationOutcome.GoalsMet or OptimizationOutcome.GoalsUnmet, BestValues.Count: > 0 } || ct.IsCancellationRequested) return null;
        DataSet? full = null;
        try
        {
            // As the run evaluated (brief-sdl-7): an em=off run's best point is plotted by circuit models, not solved by EM.
            var rr = CircuitEvaluation.Evaluate(circuit, new CircuitEvaluationRequest { Tunables = result.BestValues, Em = run.EvaluatesEm });
            if (rr.Status == RunStatus.Success) full = rr.GroupedResults;
        }
        catch { /* the result stands without its plots */ }
        // A front is written beside the best point's plots, so a Data Display can draw it as a scatter.
        if (full is not null && result.History is { } h && h.ContainsGroup(OptimizationRun.ParetoGroup)) full.CopyGroupFrom(h, OptimizationRun.ParetoGroup);
        return full;
    }

    /// <summary>A result that is only how it ended. Every run's result has an Outcome of these names, a Refusal and a FinishReason.</summary>
    internal static T? Ended<T>(string outcome, Diagnostic? why)
    {
        var wire = new RunWire();
        return wire.Read<T>(new JsonObject { ["Outcome"] = outcome, ["FinishReason"] = why?.Render() ?? outcome.ToLowerInvariant(), ["Refusal"] = why is null ? null : wire.Node(why) });
    }

    private sealed class Inline<T>(Action<T> report) : IProgress<T> { public void Report(T value) => report(value); }

    /// <summary>The best point or the trials so far, in a file written whole and at most every two seconds.</summary>
    private sealed class Picture
    {
        private readonly System.Diagnostics.Stopwatch _since = new();
        private DataSet? _waiting, _last;

        public void Show(DataSet data)
        {
            if (ReferenceEquals(data, _last)) return;
            _waiting = data;
            if (!_since.IsRunning || _since.Elapsed >= TimeSpan.FromSeconds(2)) Flush();
        }

        public void Flush()
        {
            if (_waiting is not { } data) return;
            (_waiting, _last) = (null, data);
            string next = StudyFile.Picture + ".new";
            using (var file = File.Create(next)) DataSetExporter.ExportNpy(data, file);
            File.Move(next, StudyFile.Picture, overwrite: true);
            _since.Restart();
        }
    }
}
