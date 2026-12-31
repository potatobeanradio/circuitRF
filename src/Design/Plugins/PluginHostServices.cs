using System.Text.Json.Nodes;
using CircuitRF.Core.Design;
using CircuitRF.Design.Circuit;
using CircuitRF.Design.Em3d;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.Schematic;

namespace CircuitRF.Design.Plugins;

/// <summary>
/// circuitRF's own command-line verbs, run in THIS process (brief-plg-4 §1) — what a host call that is "the same run
/// <c>circuitRF sparam</c> performs" or "as <c>explain --json</c> spells it" is handed to. The verbs live in
/// <c>src/Cli</c>, above this project, so the caller that starts a session supplies them (<c>PluginVerbs</c> there);
/// a session given none answers those calls with a refusal.
/// </summary>
public interface IPluginVerbs
{
    /// <summary>
    /// Runs <paramref name="argv"/> exactly as <c>circuitRF &lt;argv&gt; --json --result summary</c> would, with state
    /// of its own, and returns its exit code and its document. Cancelling <paramref name="ct"/> stops the run at its
    /// next work boundary (exit 130). <paramref name="exportDataTo"/>, when given, also writes the run's data set there
    /// through the exporter <c>-o out.npy</c> writes with. <paramref name="progress"/> hears how much of the run is done and how much there is, on the run's thread.
    /// </summary>
    PluginVerbRun Run(IReadOnlyList<string> argv, string? exportDataTo, CancellationToken ct, Action<long, long>? progress = null);

    /// <summary>An <c>em</c> run that asks <paramref name="memory"/> where it is estimated past the memory it has, true to run it anyway.</summary>
    PluginVerbRun Run(IReadOnlyList<string> argv, CancellationToken ct, Func<Em3dMemoryVerdict, bool> memory) => Run(argv, null, ct);

    /// <summary>A run whose analysis asks <paramref name="ask"/> before it goes on past a limit, true to run it anyway.</summary>
    PluginVerbRun Run(IReadOnlyList<string> argv, string? exportDataTo, CancellationToken ct, Action<long, long>? progress, Func<PluginQuestion, bool> ask) => Run(argv, exportDataTo, ct, progress);
}

/// <summary>A verb's exit code and its <c>--json</c> document (null only when it wrote none).</summary>
public sealed record PluginVerbRun(int ExitCode, JsonObject? Document);

/// <summary>
/// The host calls (brief-plg-4 §2, <c>plugins.md</c> §7): each answers a <c>host</c> message with the body of its
/// <c>hostReply</c> — the fields, or <c>error</c> with a sentence — and holds no logic of its own. <c>simulate</c>, a
/// <c>reference</c> and an expression in a document are the CLI's verbs; a technology, a substrate and a cell are the
/// objects a parameter of that kind delivers (<see cref="PluginParams.ResolveValue"/>); a line is
/// <see cref="LineCalculator.ModelSweep"/>, the elaborated part. A source scan holds that shut.
/// </summary>
public sealed partial class PluginHostServices(string stagingDir, string? workspaceDir, IPluginVerbs? verbs)
{
    /// <summary>The refusal for an EM analysis or a <c>.cem</c>: a plugin update must not start a run measured in minutes.</summary>
    public const string EmRefused = "EM runs are placed and run by the user.";
    public const string LoadpullRefused = "Loadpull runs are placed and run by the user.";
    public const string EnvelopeRefused = "Envelope runs are started from a button.";
    public const string DpdRefused = "DPD runs are started from a button.";
    public const string SimulatingText = "circuitRF is simulating…";
    public static readonly IReadOnlyList<string> Calls = ["simulate", "resolve", "evaluate", "lineModel", "temperature", "deviceCurrent", "read", "package", "cell", "unsaved", "schematic", "lvs", "outline", "help", "requirements", "report"];

    public const string RequirementsRefused = "A plugin's packages are checked and upgraded from a button.";

    /// <summary>The plugin the calls are answered for, or null when none is named: <c>requirements</c> is about its own packages.</summary>
    public PluginIdentity? Plugin { get; init; }
    /// <summary>Asks the person before a call reaches the network; null refuses it.</summary>
    public Func<PluginQuestion, CancellationToken, Task<bool>>? Ask { get; init; }

    /// <summary>Asks about an EM run estimated past the memory it has, as Simulate does; true runs it anyway. Null: such a run is not started.</summary>
    public Func<Em3dMemoryVerdict, bool>? AskMemory { get; init; }

    /// <summary>What an analysis asks before it goes on past a limit, as Simulate asks it; true runs it anyway. Null: it is refused.</summary>
    public Func<PluginQuestion, bool>? AskRun { get; init; }

    /// <summary>The user's own memory limit for a solver, bytes, read at each run.</summary>
    public Func<long?>? MemoryLimitBytes { get; init; }
    /// <summary>The files open here with changes not yet saved; null where there is no window to ask.</summary>
    public Func<CancellationToken, Task<IReadOnlyList<string>>>? UnsavedFiles { get; init; }

    /// <summary>Asks about files with changes not yet saved that a run is about to read as last saved: Save, Use Saved or Cancel. False for Cancel, and for a save that was not made.</summary>
    public Func<IReadOnlyList<string>, CancellationToken, Task<bool>>? AskUnsaved { get; init; }
    /// <summary>A schematic as the window has it, with the edits not yet saved: the file given, or the one in front for null. Null where
    /// there is no window to ask.</summary>
    public Func<string?, CancellationToken, Task<PluginSchematic?>>? OpenSchematic { get; init; }
    /// <summary>Opens the plugin's documentation at a page, or at its first for null; answers why it could not. Null where there is no window.</summary>
    public Func<string?, Task<string?>>? ShowHelp { get; init; }
    /// <summary>Where pip's output goes.</summary>
    public Action<string>? Log { get; init; }

    /// <summary>The 20·log10(e) a neper is in decibels.</summary>
    private const double DbPerNeper = 8.685889638065035;

    /// <summary>
    /// Answers <paramref name="call"/>. <paramref name="budget"/> bounds a <c>simulate</c> (the deadline of the request it
    /// arrived inside); past it the run is stopped and the reply says so. Cancelling <paramref name="ct"/> — the request
    /// was cancelled — stops it too. Never throws for anything a plugin can send.
    /// </summary>
    /// <param name="fromButton">The call was made inside an <c>action</c> (a button) — or by a person, as <c>plugin host</c>
    /// is. X5 (DOH-12): only then may <c>simulate</c> start a loadpull or an EM run; an update never does.</param>
    /// <param name="ownWindow">The call was made by a plugin's own window, inside no request.</param>
    /// <param name="bar">Where on the busy bar the run is, and what it is doing, for a call that gave its part of the bar.</param>
    public JsonObject Answer(JsonObject call, TimeSpan? budget, CancellationToken ct, bool fromButton = false, bool ownWindow = false, Action<double, string?>? bar = null)
    {
        string? name = Text(call, "call");
        var part = Part(call, bar);
        try
        {
            var reply = name switch
            {
                "simulate"  => Simulate(call, budget, ct, fromButton, part),
                "resolve"   => Resolve(call, ct),
                "evaluate"  => Evaluate(call, ct),
                "lineModel" => LineModel(call),
                "temperature" => Temperature(call),
                "deviceCurrent" => DeviceCurrent(call),
                "read"      => Read(call),
                "package"   => Package(call),
                "cell"      => Cell(call),
                "unsaved"   => Unsaved(call, fromButton, ct),
                "schematic" => Schematic(call, ct),
                "lvs"       => Lvs(call, ct),
                "outline"   => Outline(call),
                "solvers"   => Solvers(),
                "picture"   => Picture(call, ct),
                "help"      => Help(call, fromButton || ownWindow),
                "requirements" => Requirements(call, ct, fromButton),
                "report"    => Report(call, ct, fromButton, part),
                null        => Error($"A host message names its call: {string.Join(", ", Calls)}."),
                _           => Error($"'{name}' is not a host call this circuitRF answers; it answers {string.Join(", ", Calls)}."),
            };
            // a short run says nothing on the way, and its part of the bar is done all the same
            if (reply["error"] is null) part?.Invoke(1, 1);
            return reply;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return Error($"The {name} call failed: {e.Message}");
        }
    }

    // ── read (DOH-6b) ────────────────────────────────────────────────────────────

    /// <summary>A measured or exported loadpull file (<c>.spl</c>, <c>.lpcwave</c>, <c>.satwave</c>, <c>.sat</c>,
    /// <c>.cst</c>) staged as the <c>.npy</c> a run writes, read by the reader the Data Display opens it with — so a
    /// plugin needs no reader of its own for a format circuitRF already reads.</summary>
    private JsonObject Read(JsonObject call)
    {
        if (Text(call, "path") is not { } named) return Error("read names the file as path.");
        string full = Path.GetFullPath(named, workspaceDir ?? stagingDir);
        if (!File.Exists(full)) return Error($"{named} does not exist.");
        if (RfCore.Loadpull.LoadpullFiles.Classify(full) is null)
            return Error($"read reads a loadpull file ({string.Join(", ", RfCore.Loadpull.LoadpullFiles.Extensions)}); {Path.GetFileName(full)} is not one.");
        RfCore.Data.DataSet data;
        try { data = RfCore.Loadpull.LoadpullFiles.Read(full); }
        catch (FormatException e) { return Error($"{Path.GetFileName(full)} could not be read: {e.Message}"); }
        string npy = Path.Combine(stagingDir, Path.GetFileNameWithoutExtension(full) + ".read.npy");
        using (var fs = File.Create(npy)) RfCore.Export.DataSetExporter.ExportNpy(data, fs);
        var reply = new JsonObject { ["result"] = npy, ["cubes"] = new JsonArray([.. data.Cubes.Keys.Select(n => (JsonNode)JsonValue.Create(n)!)]) };
        if (RfCore.Loadpull.LoadpullFiles.StatedReferencePlane(data) is { } plane) reply["plane"] = plane;
        return reply;
    }

    // ── unsaved ──────────────────────────────────────────────────────────────────

    /// <summary>The files a plugin would read from disk as they were before the user's latest edits. <c>known</c> is false where no
    /// window is asked (<c>plugin run</c>, <c>plugin host</c>): an empty list there says nothing. With <c>ask</c>, the files and folders a
    /// run is about to read, the user is asked about those of them first, and <c>go</c> is whether to run.</summary>
    private JsonObject Unsaved(JsonObject call, bool fromButton, CancellationToken ct)
    {
        IReadOnlyList<string>? Files() => UnsavedFiles?.Invoke(ct).GetAwaiter().GetResult();
        var files = Files();
        bool? go = null;
        if (call["ask"] is JsonArray ask)
        {
            string[] read = [.. ask.Select(a => (string?)a).OfType<string>().Select(a => Path.GetFullPath(a, workspaceDir ?? stagingDir).TrimEnd(Path.DirectorySeparatorChar))];
            string[] old = [.. (files ?? []).Where(f => read.Any(r => f.Equals(r, StringComparison.OrdinalIgnoreCase) || f.StartsWith(r + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))];
            go = old.Length == 0 || fromButton && AskUnsaved is not null && AskUnsaved(old, ct).GetAwaiter().GetResult();
            if (old.Length > 0) files = Files();
        }
        var reply = new JsonObject
        {
            ["known"] = files is not null,
            ["files"] = new JsonArray([.. (files ?? []).Select(f => (JsonNode)JsonValue.Create(f)!)]),
        };
        if (go is { } answer) reply["go"] = answer;
        return reply;
    }

    // ── schematic ────────────────────────────────────────────────────────────────

    /// <summary>A schematic's netlist, staged, and the net on each of its pins. From the window where there is one, so edits not yet
    /// saved are in it (<c>live</c>); otherwise from its file, by the run of <c>circuitRF netlist</c> that also loads the design's kits.</summary>
    private JsonObject Schematic(JsonObject call, CancellationToken ct)
    {
        string? file = null;
        if (Text(call, "path") is { } named)
        {
            if (Document(named) is not { } full) return Error($"{named} is not in the workspace.");
            if (PluginSchematic.FileOf(full) is not { } csch) return Error($"{named} is not a schematic, or a cell with one.");
            file = csch;
        }

        PluginSchematic? taken;
        if (OpenSchematic is { } ask)
        {
            taken = ask(file, ct).GetAwaiter().GetResult();
            if (taken is null) return Error("No schematic is in front. Name one as path.");
        }
        else
        {
            if (file is null) return Error("schematic names its schematic as path: there is no window to take the open one from.");
            if (verbs is null) return Error("This circuitRF cannot read a schematic for a plugin here.");
            var run = verbs.Run(["netlist", file, .. (string[])(workspaceDir is null ? [] : ["--workspace", workspaceDir])], null, ct);
            if (run.ExitCode != 0)
                return Error(Diagnostics(run.Document).OfType<JsonObject>().Select(m => Text(m, "text")).FirstOrDefault(t => t is not null)
                             ?? $"{Path.GetFileName(file)} could not be read.");
            taken = PluginSchematic.FromFile(file, workspaceDir);
        }

        string staged = Path.Combine(stagingDir, (taken.Path is { } p ? Path.GetFileNameWithoutExtension(p) : "untitled") + ".schematic.cnl");
        File.WriteAllText(staged, taken.Cnl);
        return new JsonObject
        {
            ["live"] = OpenSchematic is not null, ["path"] = taken.Path, ["cnl"] = staged, ["base"] = taken.Base, ["pins"] = taken.Pins,
            ["messages"] = new JsonArray([.. taken.Problems.Select(t => (JsonNode)new JsonObject { ["severity"] = "warning", ["text"] = t })]),
        };
    }

    // ── help ─────────────────────────────────────────────────────────────────────

    /// <summary>The plugin's own documentation (<see cref="PluginDocs"/>), opened as a Help button opens it.</summary>
    private JsonObject Help(JsonObject call, bool asked)
    {
        if (ShowHelp is not { } show) return Error("There is no window here to open help from.");
        if (!asked) return Error("Help is opened from a button.");
        return show(Text(call, "page")).GetAwaiter().GetResult() is { } why ? Error(why) : new JsonObject { ["opened"] = true };
    }

    // ── report ──────────────────────────────────────────────────────────────────

    /// <summary>A deck of slides made into a vector PDF by the <c>report</c> verb and put in the workspace (the staging folder where there is
    /// none): <c>deck</c> as <c>circuitRF report</c> reads it, <c>name</c> the file's name without its extension.</summary>
    private JsonObject Report(JsonObject call, CancellationToken ct, bool fromButton, Action<long, long>? part)
    {
        if (!fromButton) return Error("A report is written from a button.");
        if (verbs is null) return Error("This circuitRF cannot write a report for a plugin here.");
        if (call["deck"] is not JsonObject deck) return Error("report gives its slides as deck.");
        string name = Text(call, "name") ?? "report";
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Contains('/') || name.Contains('\\') || name.StartsWith('.')) return Error($"'{name}' is not a file name.");
        string json = Path.Combine(stagingDir, name + ".deck.json");
        string pdf = Path.Combine(workspaceDir is not null && Directory.Exists(workspaceDir) ? workspaceDir : stagingDir, name + ".pdf");
        File.WriteAllText(json, deck.ToJsonString());
        var run = verbs.Run(["report", json, "-o", pdf], null, ct, part);
        var messages = Diagnostics(run.Document);
        if (run.ExitCode == 130) return Error("The report was stopped.", messages);
        if (run.ExitCode != 0)
            return Error(messages.OfType<JsonObject>().OrderByDescending(m => Text(m, "severity") == "error").Select(m => Text(m, "text")).FirstOrDefault(t => t is not null)
                         ?? $"circuitRF report failed (exit code {run.ExitCode}).", messages);
        return new JsonObject { ["report"] = pdf, ["messages"] = messages };
    }

    // ── requirements ────────────────────────────────────────────────────────────

    /// <summary>
    /// The plugin's own packages (brief S2L-4 R-s2l4-6): <c>check</c> says the installed version and the newest, <c>upgrade</c> installs the
    /// newest where it breaks no other plugin (<see cref="PluginPythonEnvironment"/>). Both reach the network, so both need a button and
    /// ask first; a no is <c>declined</c>, not an error.
    /// </summary>
    private JsonObject Requirements(JsonObject call, CancellationToken ct, bool fromButton)
    {
        if (!fromButton) return Error(RequirementsRefused);
        if (Plugin is not { } plugin) return Error("requirements is answered for a Python plugin; this call names none.");
        if (Text(call, "package") is not { } package) return Error("requirements names a package.");
        bool upgrade = Text(call, "action") == "upgrade";
        if (!upgrade && Text(call, "action") != "check") return Error("requirements takes action check or upgrade.");
        if (Ask is null) return Error("There is nobody to ask before reaching the network. Use the plugin's window.");

        var question = upgrade
            ? new PluginQuestion($"Upgrade {package}?", $"The newest {package} is downloaded and installed for {plugin.Name}.", "Upgrade")
            : new PluginQuestion($"Check for a newer {package}?", "This asks the package index, over the network.", "Check");
        if (!Ask(question, ct).GetAwaiter().GetResult()) return new JsonObject { ["declined"] = true };

        Action<string> log = Log ?? (_ => { });
        var state = (upgrade ? PluginPythonEnvironment.UpgradeAsync(plugin, package, log, ct)
                             : PluginPythonEnvironment.CheckAsync(plugin, package, log, ct)).GetAwaiter().GetResult();
        if (state.Refusal is { } why) return Error(why);
        return new JsonObject { ["installed"] = state.Installed, ["newest"] = state.Newest, ["newer"] = state.Newer };
    }

    // ── simulate ────────────────────────────────────────────────────────────────

    private JsonObject Simulate(JsonObject call, TimeSpan? budget, CancellationToken ct, bool fromButton, Action<long, long>? part)
    {
        if (Text(call, "cnl") is not { } named) return Error("simulate names its staged netlist as cnl.");
        var (path, outside) = PluginStaging.Resolve(stagingDir, named);
        if (outside is not null) return Error(Capital(outside));
        string ext = Path.GetExtension(path!).ToLowerInvariant();
        if (ext is ".cem" or ".c3d" && !fromButton) return Error(EmRefused);
        // a view the plugin placed is solved where it stands, so its results are the ones the application shows
        if (ext is ".cem" or ".c3d") return Document(named) is { } view ? Em(view, call, budget, ct) : Error($"{named} is not in the staging folder or the workspace.");
        if (ext != ".cnl") return Error($"simulate runs a staged .cnl; {Path.GetFileName(path)} is not one.");
        if (!File.Exists(path)) return Error($"{named} is not in the staging folder.");
        if (verbs is null) return Error("This circuitRF cannot simulate for a plugin here.");

        // read, not yet bound: the technology its lines and vias name their layers in is given to it below
        TestBench tb;
        try { (_, tb) = CnlTechnologyBinding.ReadUnbound(path!); }
        catch (Exception e) when (e is not OutOfMemoryException) { return Error($"{Path.GetFileName(path)} could not be read: {e.Message}"); }

        // DOH-16: the staging folder lies in no workspace, so a staged line resolved no technology and took the
        // standalone default substrate, not the board the same netlist takes in the session's workspace. A staged
        // netlist naming no technology of its own is given the workspace's default, written into the file, so the run
        // and anyone who opens the file read the board the workspace resolves.
        // A call may name the board itself (apiVersion 5): one of the workspace's, one circuitRF has or a .ctech anywhere.
        string? techPath = null;
        if (Text(call, "technology") is { Length: > 0 } board)
        {
            techPath = PluginTechnologies.PathOf(board, workspaceDir, stagingDir);
            if (techPath is null) return Error($"{board} is not a technology in the workspace, one circuitRF has, or a .ctech file.");
        }
        else if (CircuitRF.Design.Workspace.WorkspaceRootFinder.FindAncestorCws(Path.GetDirectoryName(path!)) is null) techPath = DefaultTechnologyPath();
        if (tb.Technology is not { Length: > 0 } && techPath is not null)
            File.WriteAllText(path!, $"technology \"{techPath.Replace('\\', '/')}\"\n\n" + File.ReadAllText(path!));

        // The analysis: the one named, else the file's only chain. A named inner analysis runs its sweep, as every
        // run verb runs it.
        var tops = AnalysisChain.RunnableTops(tb);
        Analysis top;
        if (Text(call, "analysis") is { } wanted)
        {
            if (tb.Analyses.FirstOrDefault(a => a.Name.Equals(wanted, StringComparison.OrdinalIgnoreCase)) is not { } a)
                return Error($"{Path.GetFileName(path)} has no analysis named {wanted}; it has {Names(tb.Analyses)}.");
            top = AnalysisChain.PromoteToRunnableTop(a, tb);
        }
        else if (tops.Count == 1) top = tops[0];
        else return Error(tops.Count == 0
            ? $"{Path.GetFileName(path)} has no analysis to run."
            : $"{Path.GetFileName(path)} has {tops.Count} analyses ({Names(tops)}); name one as analysis.");

        if (!fromButton && tb.Analyses.Any(a => ChainSelector.ChainContains(top, a.Name, tb) && a.Model == AnalysisModel.Em)) return Error(EmRefused);
        var base_ = ChainSelector.BaseOfChain(top, tb);
        string? verb = base_ switch
        {
            SParameterAnalysis       => "sparam",
            DcAnalysis               => "dc",
            HarmonicBalanceAnalysis  => "hb",
            TransientAnalysis        => "tran",
            LoadpullAnalysis         => "lp",
            LoadpullPursuitAnalysis  => "lpp",
            EnvelopeAnalysis         => "env",
            DpdAnalysis              => "dpd",
            _                        => null,
        };
        if (base_ is LoadpullAnalysis or LoadpullPursuitAnalysis && !fromButton) return Error(LoadpullRefused);
        if (base_ is EnvelopeAnalysis && !fromButton) return Error(EnvelopeRefused);
        if (base_ is DpdAnalysis && !fromButton) return Error(DpdRefused);
        if (verb is null) return Error($"simulate runs S-parameter, DC, harmonic-balance and transient analyses; {top.Name} is none of them.");

        // sparam and dc take no analysis name: they run the file's first chain of their kind, so that must be this one.
        if (verb is "sparam" or "dc")
        {
            Func<Analysis, bool> isBase = verb == "sparam" ? a => a is SParameterAnalysis : a => a is DcAnalysis;
            var chosen = ChainSelector.Select(tb, null, isBase, verb, "").Selected;
            if (!ReferenceEquals(chosen, top))
                return Error($"circuitRF {verb} runs a file's first {verb} analysis, which in {Path.GetFileName(path)} is {chosen?.Name}; stage {top.Name} in a file of its own.");
        }

        string stem = Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path) + "." + top.Name);
        string npy = stem + ".npy";
        // A plain S-parameter run writes its Touchstone file beside the netlist, as `circuitRF sparam x.cnl` does; a
        // swept one has no Touchstone form. Everything else is written by -o.
        bool touchstone = verb == "sparam" && top is SParameterAnalysis;
        var argv = new List<string> { verb, path! };
        if (verb is "hb" or "tran" or "lp" or "lpp" or "env" or "dpd") argv.AddRange(["--analysis", top.Name]);
        if (!touchstone) argv.AddRange(["-o", npy]);
        // the envelope, DPD and transient verbs resolve nothing from a workspace and take no --workspace
        if (verb is not ("env" or "dpd" or "tran") && workspaceDir is not null && Directory.Exists(workspaceDir)) argv.AddRange(["--workspace", workspaceDir]);

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (budget is { } b && b > TimeSpan.Zero && b != Timeout.InfiniteTimeSpan) limit.CancelAfter(b);
        // a yes given for one run of a series answers the next ones: the call says force, the reply forced
        bool forced = false, force = call["force"] is JsonValue fv && fv.TryGetValue(out bool wantedF) && wantedF;
        var run = verbs.Run(argv, touchstone ? npy : null, limit.Token, part, q => forced = force || (AskRun?.Invoke(q) ?? false));

        var messages = Diagnostics(run.Document);
        if (run.ExitCode == 130 || (run.ExitCode != 0 && limit.IsCancellationRequested))
            return Error(ct.IsCancellationRequested
                ? "The simulation was stopped."
                : $"The simulation did not finish within {Describe(budget!.Value)}, so it was stopped. A run this long belongs behind an action.",
                messages);
        // 2: some points did not converge, and the rest are written with NaN at those. A call that says partial takes them.
        bool partial = run.ExitCode == 2 && call["partial"] is JsonValue pv && pv.TryGetValue(out bool wanted2) && wanted2 && File.Exists(npy);
        if (run.ExitCode != 0 && !partial)
        {
            // with no error among them, a run that did not converge is explained by the message that says so, not by whichever warning came first
            string?[] said = [.. messages.OfType<JsonObject>().Select(m => Text(m, "text")).Where(t => t is not null)];
            return Error(messages.OfType<JsonObject>().Where(m => Text(m, "severity") == "error").Select(m => Text(m, "text")).FirstOrDefault(t => t is not null)
                         ?? (run.ExitCode == 2
                             ? said.FirstOrDefault(t => t!.Contains("converge", StringComparison.OrdinalIgnoreCase) || t.Contains("stopped", StringComparison.OrdinalIgnoreCase)) ?? $"{top.Name} did not converge at every point."
                             : said.FirstOrDefault() ?? $"circuitRF {verb} failed (exit code {run.ExitCode})."), messages);
        }

        var reply = new JsonObject { ["result"] = npy };
        if (partial) reply["partial"] = true;
        if (forced) reply["forced"] = true;
        if (touchstone && Outputs(run.Document, "touchstone").FirstOrDefault() is { } snp) reply["touchstone"] = snp;
        // a load-pull the user can open: the same run, as the interchange file a measurement is
        if (verb == "lp" && Text(call, "loadpullFile") is { } spl)
        {
            var (to, refused) = PluginStaging.Resolve(stagingDir, spl);
            if (refused is not null) return Error(Capital(refused));
            RfCore.Data.DataSet data;
            using (var fs = File.OpenRead(npy)) data = RfCore.Export.DataSetImporter.ImportNpy(fs);
            string? group = data.Groups.FirstOrDefault(g => data.CubesIn(g).ContainsKey("GammaLoad"));
            if (group is not null) { RfCore.Loadpull.SplWriter.WriteSpl(data, to!, group); reply["loadpullFile"] = to; }
        }
        reply["cubes"] = Cubes(run.Document);
        reply["messages"] = messages;
        return reply;
    }

    // ── resolve ─────────────────────────────────────────────────────────────────

    private JsonObject Resolve(JsonObject call, CancellationToken ct)
    {
        string? what = Text(call, "what");
        string? name = Text(call, "name");
        switch (what)
        {
            case "technology":
            {
                string? text = name ?? DefaultTechnologyPath();
                if (text is null) return Error("The workspace names no default technology; name one.");
                return Param(PluginParamKind.Technology, text);
            }
            case "substrate":
            {
                string? text = SubstrateText(call["name"]);
                if (text is null) return Error("resolve substrate names a conductor, as \"conductor : technology\" or the substrate a parameter delivered.");
                return Param(PluginParamKind.Substrate, text);
            }
            case "cell":
                return name is null ? Error("resolve cell names the cell.") : Param(PluginParamKind.Cell, name);
            case "device":
                return name is null ? Error("resolve device names the device: a .cmodel, a device cell, or \"device : kit\".") : Param(PluginParamKind.Device, name);
            case "reference":
            {
                if (Text(call, "ref") is not { } reference) return Error("resolve reference names the reference as ref.");
                if (verbs is null) return Error("This circuitRF cannot resolve a reference for a plugin here.");
                string? from = Text(call, "from") is { } f ? Document(f) : WorkspaceCws();
                if (from is null) return Error("resolve reference resolves from a document in the workspace or the staging folder, named as from.");
                var run = verbs.Run(["explain", from, "--ref", reference], null, ct);
                if (run.Document?["result"]?["explain"] is not JsonObject explained)
                    return Error(Diagnostics(run.Document).OfType<JsonObject>().Select(m => Text(m, "text")).FirstOrDefault(t => t is not null)
                                 ?? "The reference could not be resolved.");
                return new JsonObject { ["resolved"] = explained.DeepClone(), ["messages"] = Diagnostics(run.Document) };
            }
            default:
                return Error("resolve resolves a technology, a substrate, a cell, a device or a reference, named as what.");
        }

        JsonObject Param(PluginParamKind kind, string text)
        {
            var (node, error) = PluginParams.ResolveValue(Synthetic(kind), text, new PluginParamContext(workspaceDir));
            return error is not null ? Error(Capital(error)) : new JsonObject { ["resolved"] = node };
        }
    }

    // ── evaluate ────────────────────────────────────────────────────────────────

    private JsonObject Evaluate(JsonObject call, CancellationToken ct)
    {
        if (Text(call, "expr") is not { } expr) return Error("evaluate names its expression as expr.");
        string unit = Text(call, "unit") ?? "";
        if (unit.Length > 0 && PluginParams.UnitRefusal(unit) is { } bad) return Error(bad);

        // In a document: the expression engine in that document's resolved scope, as `explain --expr` evaluates it.
        if (Text(call, "path") is { } named)
        {
            if (verbs is null) return Error("This circuitRF cannot evaluate in a document for a plugin here.");
            if (Document(named) is not { } path) return Error($"{named} is not a document in the workspace or the staging folder.");
            var run = verbs.Run(["explain", path, "--expr", expr], null, ct);
            if (run.Document?["result"]?["explain"]?["expression"] is not JsonObject value)
                return Error(Diagnostics(run.Document).OfType<JsonObject>().Select(m => Text(m, "text")).FirstOrDefault(t => t is not null)
                             ?? $"'{expr}' could not be evaluated.");
            return new JsonObject
            {
                ["value"] = (value["real"] ?? value["complex"] ?? value["bool"])?.DeepClone(),
                ["unit"]  = unit,
                ["kind"]  = value["kind"]?.DeepClone(),
                ["text"]  = value["text"]?.DeepClone(),
            };
        }

        // Otherwise as a quantity parameter's text is: a workspace has no variables of its own, so numbers, SI prefixes,
        // units and functions.
        var (result, error) = PluginParams.EvaluateQuantity(expr, unit, null);
        return error is not null ? Error(Capital(error)) : new JsonObject { ["value"] = result, ["unit"] = unit };
    }

    // ── lineModel ───────────────────────────────────────────────────────────────

    private JsonObject LineModel(JsonObject call)
    {
        // "line", not the brief's "type": every message's "type" is its envelope's, so a host message cannot carry another.
        string? component = Text(call, "line") switch
        {
            "microstrip" => "MLIN",
            "stripline"  => "SLIN",
            "cpwg"       => "CPWG",
            "cpw"        => "CPW",
            _            => null,
        };
        if (component is null) return Error("lineModel names its line as microstrip, stripline, cpwg or cpw.");
        if (SubstrateText(call["substrate"]) is not { } text) return Error("lineModel names its substrate, as \"conductor : technology\" or the substrate a parameter delivered.");
        if (Number(call, "width") is not { } width) return Error("lineModel names its width in metres.");
        double? gap = Number(call, "gap");
        var freqs = call["freq"] switch
        {
            JsonArray a => a.Select(n => PluginValueFormat.TryNumber(n, out double d) ? d : double.NaN).ToList(),
            JsonValue v when PluginValueFormat.TryNumber(v, out double d) => [d],
            _ => new List<double>(),
        };
        if (freqs.Count == 0) return Error("lineModel names its frequencies in hertz, as freq.");
        if (freqs.Any(f => !double.IsFinite(f) || f <= 0)) return Error("lineModel's freq is a positive number of hertz, or a list of them.");

        int sep = text.IndexOf(" : ", StringComparison.Ordinal);
        string conductor = text[..sep].Trim(), techText = text[(sep + 3)..].Trim();
        if (TechnologyResolver.LoadForPath(Path.GetFullPath(techText, workspaceDir ?? stagingDir)) is not { } tech)
            return Error($"{techText} is not a technology circuitRF can read.");

        var (points, warnings, refusal) = LineCalculator.ModelSweep(tech, conductor, component, width, gap, freqs);
        if (points is null) return Error(refusal!);
        return new JsonObject
        {
            ["z0"]          = Array(points.Select(p => p.Z0)),
            ["eeff"]        = Array(points.Select(p => p.Eeff)),
            ["alphaDbPerM"] = Array(points.Select(p => p.AlphaNpPerM * DbPerNeper)),
            ["messages"]    = new JsonArray([.. warnings.Select(w => (JsonNode)new JsonObject { ["severity"] = "warning", ["text"] = w })]),
        };
    }

    /// <summary>A host message's JSON, read from text (<c>circuitRF plugin host</c>): the object, or null and why.</summary>
    public static JsonObject? ParseCall(string text, out string? error)
    {
        error = null;
        try
        {
            if (JsonNode.Parse(text) is JsonObject o) return o;
            error = "the call is a JSON object.";
        }
        catch (System.Text.Json.JsonException e) { error = $"the call is not JSON: {e.Message}"; }
        return null;
    }

    // ── temperature ─────────────────────────────────────────────────────────────

    /// <summary>X9 (brief DOH-9): wires and traces, by the solves the wBond and the line parts run.</summary>
    private static JsonObject Temperature(JsonObject call)
    {
        try { return ConductorTemperatureCall.Answer(call); }
        catch (ArgumentException e) { return Error(e.Message); }
    }

    /// <summary>A composed FET's channel current along a waveform, and its IV curves with the traps held as the waveform holds them.</summary>
    private JsonObject DeviceCurrent(JsonObject call)
    {
        try { return DeviceCurrentCall.Answer(call, workspaceDir); }
        catch (Exception e) when (e is ArgumentException or IOException or InvalidOperationException or FormatException or InvalidDataException or UnauthorizedAccessException) { return Error(e.Message); }
    }

    /// <summary>X7 (DOH-12): read a placed cell's named values, or change them where they are still what the plugin
    /// expects — a different value is returned as a conflict and kept. One restore point before any change.</summary>
    private JsonObject Cell(JsonObject call)
    {
        try { return PlacedCellValues.Answer(call, workspaceDir, $"Update {Text(call, "cell")} from a plugin"); }
        catch (ArgumentException e) { return Error(e.Message); }
    }

    private static JsonObject Package(JsonObject call)
    {
        try { return PackageCall.Answer(call); }
        catch (ArgumentException e) { return Error(e.Message); }
    }

    /// <summary>X5 (DOH-12): an EM run from a button — <c>circuitRF em</c> on a <c>.cem</c> or <c>.c3d</c>, staged or in the workspace
    /// (<c>setup</c> names an embedded one), or its dry run with <c>dryRun</c>. Results are written where the verb writes
    /// them; the reply carries the verb's report.</summary>
    private JsonObject Em(string path, JsonObject call, TimeSpan? budget, CancellationToken ct)
    {
        if (verbs is null) return Error("This circuitRF cannot simulate for a plugin here.");
        var argv = new List<string> { "em", path };
        if (Text(call, "setup") is { } setup) argv.AddRange(["--setup", setup]);
        if (call["dryRun"] is JsonValue dv && dv.TryGetValue<bool>(out bool dry) && dry) argv.Add("--dry-run");
        if (MemoryLimitBytes?.Invoke() is { } bytes) argv.AddRange(["--memory-limit", (bytes / Em3dMemoryLimit.BytesPerGb).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)]);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (budget is { } b && b > TimeSpan.Zero && b != Timeout.InfiniteTimeSpan) limit.CancelAfter(b);
        // the question a run of the user's own asks, with the plugin's way out of it beside the others
        bool otherwise = false;
        var run = verbs.Run(argv, limit.Token, verdict =>
        {
            var asked = verdict with { Otherwise = Text(call, "otherwise") };
            bool on = AskMemory?.Invoke(asked) ?? false;
            otherwise = asked.Choice.Otherwise;
            return on;
        });
        var messages = Diagnostics(run.Document);
        if (run.ExitCode == 130 || (run.ExitCode != 0 && limit.IsCancellationRequested))
            return Error(ct.IsCancellationRequested ? "The simulation was stopped." : $"The EM run did not finish within {Describe(budget!.Value)}, so it was stopped.", messages);
        if (run.ExitCode != 0)
        {
            var no = Error(messages.OfType<JsonObject>().OrderByDescending(m => Text(m, "severity") == "error").Select(m => Text(m, "text")).FirstOrDefault(t => t is not null)
                           ?? $"circuitRF em failed (exit code {run.ExitCode}).", messages);
            if ((run.Document?["diagnostics"] as JsonArray ?? []).OfType<JsonObject>().Any(d => Text(d, "id") is { } id && Em3dRunService.OfMemory(id))) no["reason"] = "memory";
            if (otherwise) no["otherwise"] = true;
            return no;
        }
        var reply = new JsonObject { ["report"] = run.Document?.DeepClone(), ["messages"] = messages };
        if (Outputs(run.Document, "touchstone").FirstOrDefault() is { } file) reply["touchstone"] = file;
        if (Outputs(run.Document, "npy").FirstOrDefault() is { } npy) reply["result"] = npy;      // a run without S-parameters, resonances, has only this
        return reply;
    }

    // ── helpers ─────────────────────────────────────────────────────────────────

    /// <summary>A substrate as the picker spells it: the text itself, the object a <c>substrate</c> parameter delivered,
    /// or a conductor alone on the workspace's default technology.</summary>
    private string? SubstrateText(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject o when Text(o, "signal") is { } signal && Text(o, "technology") is { } tech:
                return $"{signal} : {tech}";
            case JsonValue v when v.TryGetValue<string>(out var s) && s.Trim().Length > 0:
                if (s.Contains(" : ", StringComparison.Ordinal)) return s.Trim();
                return DefaultTechnologyPath() is { } t ? $"{s.Trim()} : {t}" : null;
            default:
                return null;
        }
    }

    private string? WorkspaceCws()
        => workspaceDir is null ? null : CircuitRF.Design.Workspace.WorkspaceRootFinder.FindAncestorCws(workspaceDir);

    /// <summary>The workspace's default technology, as <see cref="TechnologyResolver"/> resolves it for the workspace.</summary>
    private string? DefaultTechnologyPath()
        => WorkspaceCws() is { } cws
            ? TechnologyResolver.ResolveForDocument(null, null, cws, new TechnologyCache()).Resolution.ResolvedPath
            : null;

    /// <summary>A document a plugin may ask about or open: in its staging folder, or in the workspace. Null for anything
    /// else, or for nothing there.</summary>
    public string? Document(string named)
    {
        if (PluginStaging.Resolve(stagingDir, named) is { Path: { } staged } && (File.Exists(staged) || Directory.Exists(staged))) return staged;
        if (workspaceDir is null) return null;
        string full = Path.GetFullPath(named, workspaceDir);
        string root = Path.GetFullPath(workspaceDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return (full + Path.DirectorySeparatorChar).StartsWith(root, OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase)
               && (File.Exists(full) || Directory.Exists(full)) ? full : null;
    }

    private static PluginParam Synthetic(PluginParamKind kind)
        => new(kind.ToString().ToLowerInvariant(), kind, null, null, [], null, null, null, []) { Anywhere = kind == PluginParamKind.Technology };   // one of circuitRF's own by its id, as a picker offers it

    /// <summary>A verb's diagnostics as a plugin's messages.</summary>
    private static JsonArray Diagnostics(JsonObject? document)
    {
        var list = new JsonArray();
        if (document?["diagnostics"] is JsonArray d)
            foreach (var n in d.OfType<JsonObject>())
                list.Add(new JsonObject
                {
                    ["severity"] = Text(n, "severity") is "error" or "warning" ? Text(n, "severity") : "info",
                    ["text"]     = Text(n, "message") ?? "",
                });
        return list;
    }

    private static IEnumerable<string> Outputs(JsonObject? document, string kind)
        => (document?["outputs"] as JsonArray ?? []).OfType<JsonObject>()
            .Where(o => Text(o, "kind") == kind).Select(o => Text(o, "path")).OfType<string>()
            .Select(p => Path.GetFullPath(p));

    /// <summary>The run's cube names, group-qualified when they are in a group, as the document's shape lists them.</summary>
    private static JsonArray Cubes(JsonObject? document)
    {
        var names = new JsonArray();
        if (document?["result"]?["shape"]?["groups"] is JsonObject groups)
            foreach (var (group, cubes) in groups)
                if (cubes is JsonObject c)
                    foreach (var (cube, _) in c) names.Add(group.Length == 0 ? cube : $"{group}/{cube}");
        return names;
    }

    private static JsonObject Error(string sentence, JsonArray? messages = null)
    {
        var o = new JsonObject { ["error"] = sentence };
        if (messages is { Count: > 0 }) o["messages"] = messages;
        return o;
    }

    private static string? Text(JsonObject o, string key)
        => o[key] is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s : null;

    private static double? Number(JsonObject o, string key)
        => PluginValueFormat.TryNumber(o[key], out double d) && double.IsFinite(d) ? d : null;

    private static JsonArray Array(IEnumerable<double> values) => new([.. values.Select(v => (JsonNode)JsonValue.Create(v))]);

    private static string Names(IEnumerable<Analysis> analyses) => string.Join(", ", analyses.Select(a => a.Name));

    private static string Capital(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    private static string Describe(TimeSpan t)
        => t.TotalMinutes >= 1 ? $"{t.TotalMinutes:0.#} min" : $"{t.TotalSeconds:0.#} s";
}
