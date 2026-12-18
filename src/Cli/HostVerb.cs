using System.Text.Json;
using System.Text.Json.Nodes;
using CircuitRF.Design.Circuit;
using CircuitRF.Design.Em3d;
using CircuitRF.Design.Remote;
using CircuitRF.Design.Schematic;
using CircuitRF.Design.Workspace;
using CircuitRF.Engine;

namespace CircuitRF.Cli;

/// <summary>
/// <c>--host &lt;host&gt;</c> on a verb that simulates a circuit (brief-em3d-146 R-em3d146-19; <c>cli.md</c> §48.3): the same command line, run
/// by the host's own circuitRF. What it printed is printed here, with this computer's paths in it; its files land where this command would
/// have put them; its exit code is this command's.
///
/// <para>It knows no verb. A file an argument names is sent, with everything it reads (<see cref="RunInputs"/>); a schematic goes as the netlist a
/// run extracts from it; the file <c>-o</c> names is written there under its own name and brought to where it was asked for.</para>
/// </summary>
internal static class HostVerb
{
    /// <summary>The verbs that take <c>--host</c>. <c>em</c> has its own, which knows a planar, a thermal and a 3D setup apart.</summary>
    private static readonly HashSet<string> Verbs = new(StringComparer.OrdinalIgnoreCase)
        { "simulate", "hb", "env", "envelope", "lp", "loadpull", "lpp", "loadpull_pursuit", "pursuit", "sparam", "dc", "tran", "transient", "osc", "dpd", "predistortion", "opt", "yield" };

    /// <summary>Whether <paramref name="verb"/> takes <c>--host</c> here; the tool catalog offers the host options on exactly these.</summary>
    internal static bool Takes(string verb) => Verbs.Contains(verb);

    private static readonly HashSet<string> Writes = new(StringComparer.Ordinal) { "-o", "--output", "--export", "--history", "--save" };

    /// <summary>What changes the design itself, which a run on a host never does (R-em3d146-29).</summary>
    private static readonly HashSet<string> Changes = new(StringComparer.Ordinal) { "--apply", "--save-preset", "--save-corner", "--write" };

    [ThreadStatic] private static string? _workspace;

    /// <summary>Runs the command on its host. Null: it is for this computer, and <paramref name="args"/> no longer names one.</summary>
    public static int? Run(ref string[] args)
    {
        if (args.Length == 0 || !Verbs.Contains(args[0]) || args.Any(a => a is "--help" or "-h")) return null;
        var left = new List<string>();
        var kits = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? flag = null;
        bool ignore = false;
        for (int i = 0; i < args.Length; i++)
            if (args[i] == "--host" && i + 1 < args.Length) flag = args[++i];
            else if (args[i] == "--send-kit" && i + 1 < args.Length) kits.Add(args[++i]);
            else if (args[i] == "--host-ignore-unknown") ignore = true;
            else left.Add(args[i]);
        var host = RemoteSettings.Load().Resolve(flag, RemoteWork.Circuit, out string? refusal);
        string[] given = args;
        args = [.. left];
        if (host is null && refusal is null) return null;

        JsonRun.TakeFlags([.. given]);                    // a refusal is the document --json asked for
        JsonRun.Verb = args[0].ToLowerInvariant();
        if (refusal is not null) return JsonRun.Finish(JsonRun.Fail(CliDiagnostics.RemoteArgs($"{args[0]}: {refusal}")));
        if (args.FirstOrDefault(Changes.Contains) is { } change)
            return JsonRun.Finish(JsonRun.Fail(CliDiagnostics.RemoteArgs($"{args[0]}: {change} changes the design, which a run on another computer never does. Leave it out, or add --host local.")));
        if (args.Contains("--kits"))
            return JsonRun.Finish(JsonRun.Fail(CliDiagnostics.RemoteArgs($"{args[0]}: --kits names a folder of this computer. On a host, kits_folder in its limits says where its kits are.")));

        args = CliEntry.TakeHostWorkspace(args, out string? named, out string? root);
        if (named is not null && root is null) return JsonRun.Finish(JsonRun.Fail(CliDiagnostics.HostWorkspaceNotAWorkspace(named)));
        int at = Array.FindIndex(args, 1, a => !a.StartsWith('-') && File.Exists(a) && DocumentKinds.Classify(a) is DocumentKind.Netlist or DocumentKind.Schematic);
        if (at < 0) return JsonRun.Finish(JsonRun.Fail(CliDiagnostics.InputRequired(args[0], ".cnl or .csch")));

        string input = Path.GetFullPath(args[at]);
        _workspace = root;
        JsonRun.InputPath = input;
        HostCircuit what;
        try { what = Circuit(input); }
        catch (Exception e) when (e is IOException or InvalidOperationException or InvalidDataException or JsonException)
        {
            return JsonRun.Finish(JsonRun.Fail(CliDiagnostics.RunFailed($"Netlist read failed: {e.Message}")));
        }

        string[] verb = [.. args];
        verb[at] = what.NetlistPath;
        var outputs = new Dictionary<string, string>(StringComparer.Ordinal);      // the name there → the path asked for
        for (int i = 1; i < verb.Length; i++)
            if (Writes.Contains(verb[i - 1]))
            {
                string name = $"{HostServe.Own}/{outputs.Count}/{Path.GetFileName(verb[i])}";
                outputs[name] = Path.GetFullPath(verb[i]);
                verb[i] = name;
            }
            else if (i != at && verb[i].Length > 1 && File.Exists(verb[i])) verb[i] = Path.GetFullPath(verb[i]);

        return Send(host!, what, verb, outputs, ignore, kits, args[0], "circuit", RemoteWork.Circuit, "run " + (args[0] == "simulate" ? "simulate" : ""),
                    (call, plan) => rid => HostCircuitRun.Inputs(what, plan?.HasEm == true, rid, Extra(verb, at)));
    }

    private static IEnumerable<string> Extra(string[] verb, int at) => verb.Where((a, i) => i > 0 && i != at && Path.IsPathRooted(a) && File.Exists(a));

    /// <summary>A path as a run on a host takes it: a schematic as the netlist it extracts to, beside its workspace's <c>.cws</c>.</summary>
    internal static HostCircuit Circuit(string input)
    {
        if (DocumentKinds.Classify(input) != DocumentKind.Schematic) return new HostCircuit(input, null, null) { Title = Path.GetFileNameWithoutExtension(input) };
        string? workspace = HostWorkspaceOf(input);
        var (text, _, _, extracted) = SchematicCircuit.CnlTextAndFilesOf(input, workspace);
        if (extracted.RunRefusal is { } why) throw new InvalidOperationException(why);
        string folder = SchematicCircuit.ReferenceBaseOf(input, workspace)!;
        return new HostCircuit(Path.Combine(folder, Path.GetFileNameWithoutExtension(input) + ".cnl"), text, input) { Title = Path.GetFileNameWithoutExtension(input) };
    }

    private static string? HostWorkspaceOf(string input) => WorkspaceRootFinder.WorkspaceDirOf(Path.GetDirectoryName(input)) ?? _workspace;

    internal static int Send(RemoteHost host, HostCircuit what, string[] verb, Dictionary<string, string> outputs, bool ignore, HashSet<string> kits, string name, string kind, RemoteWork work,
                             string needs, Func<HostCall?, RunPlan?, Func<string, RunInputs>> inputs)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(RunHost.Cancellation);
        ConsoleCancelEventHandler interrupt = (_, e) => { e.Cancel = true; stop.Cancel(); };
        if (RunHost.Control is null) Console.CancelKeyPress += interrupt;
        try
        {
            Console.Error.WriteLine($"[circuitRF] running on: {host.Display}");
            RunPlan? plan = null;
            CircuitRunEstimate? estimate = null;
            if (work == RemoteWork.Circuit)
            {
                string folder = Path.GetDirectoryName(what.NetlistPath)!;
                var circuit = what.NetlistText is { } text ? PreparedCircuit.FromText(text, folder, folder) : PreparedCircuit.FromFile(what.NetlistPath, folder);
                circuit.SourcePath = what.SourcePath ?? what.NetlistPath;
                int a = Array.FindIndex(verb, v => v is "-a" or "--analysis"), e = Array.IndexOf(verb, "--em");
                plan = CircuitEvaluation.Plan(circuit, new CircuitEvaluationRequest
                {
                    Analyses = a >= 0 && a + 1 < verb.Length ? [verb[a + 1]] : null, Em = e >= 0 && e + 1 < verb.Length ? verb[e + 1] == "on" : null,
                });
                estimate = CircuitRunEstimate.Of(plan);
                plan.Discard();
            }
            // Headless there is nobody to ask: a run that must wait is sent and waits, and an earlier one that is still going is not stopped.
            var request = new RemoteRunRequest(host)
            {
                Work = work, KeepsAnswers = false, Replace = _ => false, SendKit = k => kits.Contains(k.Name), Lacks = ignore ? _ => RemoteAnswer.Send : null,
            };
            var control = new RunControl
            {
                Token = stop.Token, MinReportIntervalMs = 1000, Progress = new Line(),
                Notes = n => Console.Error.WriteLine((n.Warning ? "Warning: " : "[circuitRF] ") + n.Text),
            };
            var call = new HostCall(what.Key[..^".simulate".Length] + "." + string.Join(' ', verb), what.Title, kind, inputs(null, plan), [])
            {
                Verb = verb, Outputs = outputs, Called = what.SourcePath, Needs = needs.Trim() == "run" ? "" : needs, OnLine = Console.Error.WriteLine,
                Ask = new(kind, $"{kind} {name}", estimate?.Points ?? 0, 1, estimate?.MemoryBytes ?? 0),
            };
            var answer = HostServe.Run(request, call, control, stop.Token);
            if (answer.Cancelled) return JsonRun.Finish(130);
            if (answer.Refusal is { } why) return JsonRun.Finish(JsonRun.Fail(CliDiagnostics.RemoteFailed(why)));
            return Publish(answer);
        }
        finally { if (RunHost.Control is null) Console.CancelKeyPress -= interrupt; }
    }

    /// <summary>Following a run taken up again. Interrupted, it goes on there, as it did before anybody collected it: <c>remote stop</c> ends it.</summary>
    internal static RemoteRunRequest Collecting(RemoteRunRecord record)
    {
        var request = new RemoteRunRequest(record.Host) { Collect = record, Work = record.Work };
        request.LeaveRunning();
        return request;
    }

    /// <summary><c>remote collect</c> of a run by the host's own circuitRF: a command's output and files, or a window's circuit run.</summary>
    internal static int Collect(RemoteRunRecord record)
    {
        Console.Error.WriteLine($"[circuitRF] collecting '{record.Title}' from {record.Host.Display}");
        var control = new RunControl { Token = RunHost.Cancellation, MinReportIntervalMs = 1000, Progress = new Line() };
        if (record.Options.GetValueOrDefault("verb") != "1") return Simulate.Collect(record, control);
        var answer = HostServe.Collect(Collecting(record), null, control, control.Token);
        if (answer.Cancelled) return 130;
        return answer.Refusal is { } why ? JsonRun.Fail(CliDiagnostics.RemoteFailed(why)) : Publish(answer);
    }

    /// <summary>Puts the files where they belong, prints what the command printed there, and returns its exit code.</summary>
    internal static int Publish(HostAnswer answer)
    {
        answer.Publish(w => JsonRun.Report(CliDiagnostics.RemoteWarning(w)));
        var places = answer.Places;
        // The command there names its outputs by the short paths it was given, which is how it prints them.
        string own = places.Top + "/" + HostServe.Own + "/";
        var outputs = places.Pairs.Where(p => p.There.StartsWith(own, StringComparison.Ordinal)).ToDictionary(p => p.There[(places.Top.Length + 1)..], p => p.Here, StringComparer.Ordinal);
        string printed = answer.Output!;
        if (JsonRun.Enabled)
        {
            try
            {
                var json = JsonNode.Parse(printed)!;
                Place(json, outputs, places);
                printed = json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n";
            }
            catch (JsonException) { }
            JsonRun.Stdout.Write(printed);
        }
        else Console.Out.Write(Text(printed, outputs, places));
        JsonRun.Reset();
        return answer.Exit;
    }

    private static string Text(string s, Dictionary<string, string> outputs, RunPlaces places)
    {
        s = places.Here(s);
        foreach (var (there, here) in outputs) s = s.Replace(there, here, StringComparison.Ordinal);
        return s;
    }

    private static void Place(JsonNode node, Dictionary<string, string> outputs, RunPlaces places)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (string key in o.Select(p => p.Key).ToList())
                    if (o[key] is JsonValue v && v.TryGetValue(out string? s)) { if (Text(s, outputs, places) is var t && t != s) o[key] = t; }
                    else if (o[key] is { } child) Place(child, outputs, places);
                break;
            case JsonArray a:
                for (int i = 0; i < a.Count; i++)
                    if (a[i] is JsonValue v && v.TryGetValue(out string? s)) { if (Text(s, outputs, places) is var t && t != s) a[i] = t; }
                    else if (a[i] is { } child) Place(child, outputs, places);
                break;
        }
    }

    /// <summary>The other end of a panel's run: <c>opt</c> or <c>yield</c>, started by the circuitRF that sent it
    /// (<see cref="HostStudy"/>). What it answers is a file beside the run's own, which that circuitRF reads.</summary>
    public static int Study(string netlist)
    {
        try
        {
            if (HostedStudy.Run(netlist, RunHost.Cancellation, RunHost.Observer, RunHost.Offer) is { } refusal) return JsonRun.Fail(refusal);
        }
        catch (OperationCanceledException) { JsonRun.Report(CliDiagnostics.ServeCancelled(JsonRun.Verb ?? "run")); return 130; }
        return 0;
    }

    /// <summary>The run's progress as a line on standard error, at most one a second.</summary>
    private sealed class Line : IProgress<RunProgress>
    {
        private string _last = "";
        public void Report(RunProgress p)
        {
            string s = Serve.McpServer.ProgressMessage(p.StageTotal > 1 ? p : p with { StageTotal = 0 });
            if (s.Length == 0 || s == _last) return;
            _last = s;
            if (RunHost.Observer is { } observer) observer(p); else Console.Error.WriteLine($"[circuitRF] {s}");
        }
    }
}
