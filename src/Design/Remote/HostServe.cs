// brief-em3d-146 D1 — one run by the host's own circuitRF, from this side: what is sent, whether that circuitRF understands it, the
// host's own estimate, the call through `serve`, its progress, and its files back where they belong. It knows no analysis: a circuit, a
// planar or thermal setup, an optimization and a yield run all come through here, each as the tool call an agent on that host would make.

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using CircuitRF.Design.Em3d;
using CircuitRF.Design.Statistics;
using CircuitRF.Design.Workspace;
using CircuitRF.Engine;

namespace CircuitRF.Design.Remote;

/// <summary>One run to make on a host.</summary>
/// <param name="Key">A path that is this run's alone: its folder on the host is named after it.</param>
/// <param name="Title">What the run is called to the user.</param>
/// <param name="Kind">Its word in the host's queue: circuit, planar, thermal, optimizer, yield.</param>
/// <param name="Inputs">What it reads, for the host's platform.</param>
/// <param name="Call">The <c>run</c> tool's arguments; every path in them is as it is here.</param>
public sealed record HostCall(string Key, string Title, string Kind, Func<string, RunInputs> Inputs, JsonObject Call)
{
    /// <summary>What that circuitRF's <c>run</c> must have for this to be asked of it at all: <c>run simulate</c>.</summary>
    public string Needs { get; init; } = "";

    /// <summary>Whether that circuitRF is asked for its estimate before the run takes its place in the queue.</summary>
    public bool Estimates { get; init; } = true;

    public HostAsk Ask { get; init; } = new("circuit", "circuit", 0, 1, 0);

    /// <summary>The run's progress as data, where it has some of its own (the Optimizer's record).</summary>
    public Action<JsonObject>? OnProgress { get; init; }

    /// <summary>Called with the run once it is going, so it can be told to stop, to pause and to go on.</summary>
    public Action<HostServe>? OnStarted { get; init; }

    /// <summary>A file the run rewrites as it goes, and what to do with each copy of it.</summary>
    public (string Name, Action<string> Arrived)? Picture { get; init; }

    /// <summary>A command line for the host's circuitRF in place of <see cref="Call"/>, its verb first: what <c>--host</c> sends.</summary>
    public IReadOnlyList<string>? Verb { get; init; }

    /// <summary>What <see cref="Verb"/> says as it goes.</summary>
    public Action<string>? OnLine { get; init; }

    /// <summary>Files it writes that are not wanted here.</summary>
    public Func<string, bool>? Skip { get; init; }

    /// <summary>Where a file it writes below <see cref="HostServe.Own"/> belongs here: its name there, and its path. Any other file below that
    /// folder is the caller's to read.</summary>
    public IReadOnlyDictionary<string, string> Outputs { get; init; } = new Dictionary<string, string>();

    /// <summary>What the document the run is of is called here, where that is not the file that was sent: the schematic of a netlist.</summary>
    public string? Called { get; init; }

    /// <summary>What else the host must have, looked for before anything is sent: a program the run starts there. Null: nothing is missing.</summary>
    public Func<SshSession, HostApp, CancellationToken, string?>? Check { get; init; }

    /// <summary>Makes here what the host cannot, once nothing is left to ask and before anything is sent, and adds it with
    /// <see cref="RunInputs.Data"/>. False: it could not, and the run is not made.</summary>
    public Func<RunInputs, bool>? Make { get; init; }

    /// <summary>There is another way to make this run on that host, so whatever keeps its circuitRF from doing it is an answer
    /// (<see cref="HostAnswer.Unfit"/>) and nobody is asked anything.</summary>
    public bool Optional { get; init; }

    /// <summary>What this computer keeps of the run, so it can be collected later.</summary>
    public Func<RemoteRunRecord, RemoteRunRecord>? Record { get; init; }
}

/// <summary>What came back.</summary>
public sealed record HostAnswer(JsonObject? Document, string? Refusal)
{
    /// <summary>Every file the run wrote: its name below the run's folder, and where its copy is.</summary>
    public IReadOnlyList<(string Name, string Copy)> Files { get; init; } = [];
    public IReadOnlyList<string> Notes { get; init; } = [];
    public IReadOnlyList<string> Warnings { get; init; } = [];
    public bool Cancelled { get; init; }

    /// <summary>Why the host's circuitRF does not do an <see cref="HostCall.Optional"/> run.</summary>
    public string? Unfit { get; init; }
    public bool RunHere { get; init; }

    /// <summary>It was started there, so a refusal is of how it ended and not of the run.</summary>
    public bool Started { get; init; }
    public RunPlaces Places { get; init; } = new("", []);
    public string Version { get; init; } = "";

    /// <summary>The copies' folder, to be deleted once they are where they belong.</summary>
    public string? Folder { get; init; }

    /// <summary>What a <see cref="HostCall.Verb"/> printed, as it was printed there, and its exit code.</summary>
    public string? Output { get; init; }
    public int Exit { get; init; }

    /// <summary>What it said as it went.</summary>
    public string Words { get; init; } = "";

    public int ExitCode => Output is not null ? Exit : (int?)Document?["exitCode"] ?? 1;

    /// <summary>The run's own words about itself, with this computer's paths in them.</summary>
    public IEnumerable<(string Severity, string Text)> Said => (Document?["diagnostics"] as JsonArray ?? [])
        .Select(d => ((string?)d?["severity"] ?? "", Places.Here((string?)d?["message"] ?? "")));

    /// <summary>Puts every file it wrote where a run here would have written it. One that a run here would not write is left out
    /// (<see cref="RunPlaces.Destination"/>), and <paramref name="warn"/> is told.</summary>
    public IReadOnlyList<string> Publish(Action<string>? warn)
    {
        var written = new List<string>();
        var left = new List<string>();
        foreach (var (name, copy) in Files)
        {
            if (Places.Destination(name) is not { } to)
            {
                // What the host drew for itself is nothing to say.
                if (!("/" + name).Contains("/" + ReservedFolders.GeneratedCells + "/", StringComparison.Ordinal)) left.Add(name);
                continue;
            }
            // One that is open in another program, say, costs that one and not the rest.
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.Move(copy, to, overwrite: true);
                written.Add(to);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { warn?.Invoke($"{to} was not written: {e.Message}"); }
        }
        Clear();
        if (left.Count > 0)
            warn?.Invoke($"The host returned {(left.Count == 1 ? "a file that is" : $"{left.Count} files that are")} no result of this run, and {(left.Count == 1 ? "it was" : "they were")} not copied here: " +
                         string.Join(", ", left.Take(5)) + (left.Count > 5 ? ", …" : "") + ".");
        return written;
    }

    public void Clear()
    {
        try { if (Folder is not null && Directory.Exists(Folder)) Directory.Delete(Folder, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

public sealed class HostServe
{
    /// <summary>The run's files there: what it reads, and beside it what drives it.</summary>
    internal const string In = "in", Control = "ctl";

    /// <summary>Where a result that belongs to nobody but the caller is written, below <see cref="In"/>.</summary>
    public const string Own = ".circuitrf-run";

    private readonly RemoteJob _job;
    private readonly string _step;
    private int _said;

    private HostServe(RemoteJob job, string step) => (_job, _step) = (job, step);

    /// <summary>Tells the run to <c>stop</c>, <c>pause</c> or <c>resume</c>.</summary>
    public void Tell(string action)
    {
        string id = "tell" + ++_said;
        _job.Post("say " + new JsonObject
        {
            ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = "tools/call",
            ["params"] = new JsonObject { ["name"] = "job", ["arguments"] = new JsonObject { ["action"] = action, ["id"] = "run" } },
        }.ToJsonString(), $"say-{_step}-{action}-{_said}");
    }

    /// <summary>Makes the run <paramref name="call"/> on <paramref name="request"/>'s host, and waits for it.</summary>
    public static HostAnswer Run(RemoteRunRequest request, HostCall call, RunControl? control, CancellationToken ct)
    {
        RunInputs? sent = null;
        var answer = Once(request, call with { Inputs = rid => sent = call.Inputs(rid) }, control, ct);
        // R-em3d146-3: a file the run asked for there and that is here was missed. It is sent, once.
        if (request.CollectOnly || answer.Cancelled || answer.RunHere || answer.ExitCode == 0 || sent is null || Missed(answer, sent) is not { Count: > 0 } missed) return answer;
        answer.Clear();
        var again = Once(request, call with { Inputs = rid => { var i = call.Inputs(rid); foreach (string f in missed) i.Also(f); return i; } }, control, ct);
        return again with { Notes = [$"{string.Join(", ", missed.Select(Path.GetFileName))} {(missed.Count == 1 ? "was" : "were")} missing on {request.Host.Display}, and the run was made again with {(missed.Count == 1 ? "it" : "them")}.", .. again.Notes] };
    }

    /// <summary>The files an unsuccessful run's own words name that are here and were not sent.</summary>
    private static List<string> Missed(HostAnswer answer, RunInputs sent)
    {
        if (answer.Places.Pairs.Count == 0) return [];
        string words = string.Join("\n", answer.Said.Select(d => d.Text).Append(answer.Output ?? "").Append(answer.Words));
        return [.. System.Text.RegularExpressions.Regex.Matches(words, "'([^'\n]+)'|\"([^\"\n]+)\"|: +((?:/|[A-Za-z]:\\\\)[^\n]+)").Select(m => (m.Groups[1].Value + m.Groups[2].Value + m.Groups[3].Value).Trim())
                   .Where(t => t.Contains('.') && t.IndexOfAny(Path.GetInvalidPathChars()) < 0)
                   .Select(t => Path.IsPathRooted(t) ? t : answer.Places.HereFrom(t)).OfType<string>().Select(Path.GetFullPath).Where(f => answer.Places.MaySend(f) && File.Exists(f) && !sent.Has(f)).Distinct(StringComparer.Ordinal)];
    }

    private static HostAnswer Once(RemoteRunRequest request, HostCall call, RunControl? control, CancellationToken ct)
    {
        var log = new Em3dRunService.RunLog(control);
        using var host = Em3dHostRun.Open(request, call.Title, call.Key, control, ct, log, out string? refusal);
        if (host is null) return new(null, refusal);
        try
        {
            return request.Collect is { } record ? Collected(host, record, call, log, control, ct) : Started(host, request, call, log, control, ct);
        }
        catch (RemoteRefusalException e) { return new(null, e.Message) { Notes = [.. log.Notes], Warnings = [.. log.Warnings] }; }
        catch (JsonException e) { return Refused($"What this computer kept of the run cannot be read ({e.Message}). Run it again.", log); }
        catch (OperationCanceledException) { return new(null, null) { Cancelled = !request.RunHere, RunHere = request.RunHere, Notes = [.. log.Notes], Warnings = [.. log.Warnings] }; }
    }

    private static HostAnswer Refused(string why, Em3dRunService.RunLog log) => new(null, why) { Notes = [.. log.Notes], Warnings = [.. log.Warnings] };

    private static HostAnswer Started(Em3dHostRun host, RemoteRunRequest request, HostCall call, Em3dRunService.RunLog log, RunControl? control, CancellationToken ct)
    {
        // A 3D run can also be sent solve by solve, which takes a host with sh.
        bool other = call.Optional && !host.Status.IsWindows;
        HostAnswer? Unfit(string why) => other ? new(null, null) { Unfit = why } : null;
        var app = HostApp.Find(host.Session, out string? none, ct);
        if (app is null) return Unfit($"{host.Host} has no circuitRF") ?? Refused(none! + " Install it there (Settings ▸ Remote), or run this on this computer.", log);
        if (call.Needs.Length > 0 && app.Tables.Runs.Count > 0 && !app.Tables.Runs.ContainsKey(call.Needs))
            return Unfit($"its circuitRF {app.Version} cannot do this run") ?? Refused($"circuitRF {app.Version} on {host.Host} is older than this computer's {HostApp.Here} and cannot do this run ('{call.Needs}'). Install {HostApp.Here} there (Settings ▸ Remote), or run this on this computer.", log);

        if (app.Trial(host.Session, ct: ct) is { } bad) return Unfit(bad.TrimEnd('.')) ?? Refused(bad, log);
        if (call.Check?.Invoke(host.Session, app, ct) is { } missing) return Unfit(missing.TrimEnd('.')) ?? Refused(missing, log);

        var inputs = call.Inputs(host.Status.Rid);
        if (inputs.Refusals.Count > 0) return Unfit(string.Join(" ", inputs.Refusals).TrimEnd('.')) ?? Refused($"This run cannot go to {host.Host}. " + string.Join(" ", inputs.Refusals), log);
        if (Kits(host, request, inputs, other, ct) is { } kit) return Unfit(kit) ?? Refused(kit, log);

        string top = host.Status.WorkFolder.TrimEnd('/') + "/" + RemoteJob.KeyFor(call.Key) + "/files/" + In;
        var fit = new HostFit(app.Tables);
        var files = fit.Fit(inputs.Files(top));
        if (other && fit.Gaps.Count > 0) return Unfit($"its circuitRF {app.Version} does not have {string.Join("; ", fit.Gaps.Select(g => g.What))}")!;
        if (Lacking(host, request, call, app, fit, log) is { } lacks) return request.RunHere ? throw new OperationCanceledException() : Refused(lacks, log);
        if (call.Make is { } make)
        {
            if (!make(inputs)) throw new OperationCanceledException();
            files = [.. files, .. inputs.DataFiles];
        }
        // Not every verb makes the folder its output goes in, and one that does not ends with its results lost. So it is there before the run is.
        files = [.. files, .. call.Outputs.Keys.Select(o => o[..o.LastIndexOf('/')]).Where(d => d != Own).Distinct().Select(d => RemoteFile.Of(d + "/.folder", ""))];
        if (app.Version != HostApp.Here) log.Notes.Add($"Ran on {host.Host} with circuitRF {app.Version} (this computer has {HostApp.Here}).");

        var places = inputs.Places(top);
        places = places with
        {
            Pairs = [.. call.Called is { } called && places.Pairs.FirstOrDefault(p => p.Here == inputs.Main) is { } of
                            ? new[] { of with { Here = called } }.Concat(call.Verb is null ? [] : Beside(called, of.There)) : [], .. places.Pairs,
                     .. call.Outputs.Select(o => new RunPlace(o.Value, top + "/" + o.Key, RunPlaceKind.Output))],
        };
        var arguments = (JsonObject)There(call.Call, inputs, top)!;
        string[] verb = [.. (call.Verb ?? []).Select(a => (string)There(a, inputs, top)!)];
        string ask = call.Verb is null ? HostApp.Call("run", arguments) : string.Join("\n", verb);
        RemoteFile[] drive = [RemoteFile.Of("requests.jsonl", ask)];
        host.Fingerprint = RemoteJob.Hash([app.Path, app.Version, ask, .. files.SelectMany(f => new[] { f.Name, Print(f) })]);

        // Written before anything is sent, so there is no moment at which a run is on the host and this computer does not know it.
        request.Record = r =>
        {
            r = r with
            {
                DocumentPath = call.Called ?? inputs.Main,
                Options = new Dictionary<string, string>(r.Options) { ["kind"] = call.Kind, ["verb"] = call.Verb is null ? "" : "1", ["key"] = call.Key },
            };
            if (call.Record is { } keep) r = keep(r);
            r.Write();
            return r;
        };
        var job = host.Job(call.Ask with { Kind = call.Kind });
        string[] more = [.. KitsFolder(host) is { } kits ? new[] { "--kits", kits } : [], .. Allowed(inputs, top)];
        string there = job.Put(In, files, host.CollectOnly, control, ct) + job.Put(Control, drive, host.CollectOnly, control, ct);
        int cores = host.Session.Cores().Count;
        var step = new RemoteStep("run", call.Title, call.Verb is null
            ? ["sh", job.Folder + "/serve.sh", job.FilesFolder + "/" + Control + "/requests.jsonl", top, app.Path, .. more]
            : ["sh", job.Folder + "/verb.sh", job.FilesFolder + "/" + Control + "/stdout", app.Path, .. verb, .. more], In, [])
        {
            Inputs = there, Counts = true,
            // circuitRF takes every processor it sees, so the host's limit is told to it as the number there are.
            Environment = new Dictionary<string, string>(FromProfile(host))
            {
                ["DOTNET_PROCESSOR_COUNT"] = Math.Max(1, cores).ToString(CultureInfo.InvariantCulture), [RemoteSettings.Hosted] = "1",
            },
        };
        host.Note(new()
        {
            ["argv"] = JsonSerializer.Serialize(step.Argv), ["inputs"] = there, ["environment"] = JsonSerializer.Serialize(step.Environment),
            ["places"] = JsonSerializer.Serialize(places), ["fingerprint"] = host.Fingerprint, ["version"] = app.Version,
        });
        if (call.Estimates && call.Verb is null && !job.Joined && Estimate(host, job, call, app, more, arguments, top, control, ct) is { } large)
            return other ? Unfit("the run is too large for it as it is")! : throw new RemoteRefusalException(large);
        return Follow(host, job, step, call, places, app.Version, log, control, ct);
    }

    /// <summary>R-em3d146-7: takes <paramref name="record"/>'s run up again, and brings back what it wrote.</summary>
    public static HostAnswer Collect(RemoteRunRequest request, HostCall? call, RunControl? control, CancellationToken ct)
    {
        var record = request.Collect!;
        string O(string key) => record.Options.GetValueOrDefault(key) ?? "";
        return Run(request, (call ?? new(O("key"), record.Title, O("kind"), _ => throw new InvalidOperationException(), [])) with { Key = O("key"), Verb = O("verb") == "1" ? [] : null }, control, ct);
    }

    private static HostAnswer Collected(Em3dHostRun host, RemoteRunRecord record, HostCall call, Em3dRunService.RunLog log, RunControl? control, CancellationToken ct)
    {
        string O(string key) => record.Options.GetValueOrDefault(key) ?? "";
        if (O("argv").Length == 0) return Refused($"The run '{record.Title}' was not sent whole before circuitRF closed. Run it again.", log);
        host.Fingerprint = O("fingerprint");
        var job = host.Job(call.Ask with { Kind = call.Kind });
        var step = new RemoteStep("run", call.Title, JsonSerializer.Deserialize<string[]>(O("argv"))!, In, [])
        {
            Inputs = O("inputs"), Counts = true, Environment = JsonSerializer.Deserialize<Dictionary<string, string>>(O("environment"))!,
        };
        return Follow(host, job, step, call, JsonSerializer.Deserialize<RunPlaces>(O("places"))!, O("version"), log, control, ct);
    }

    /// <summary>The results a command puts beside the design when it is not told where: beside the schematic here, and there beside the netlist that
    /// was sent for it, which is in another folder.</summary>
    private static IEnumerable<RunPlace> Beside(string called, string netlist)
        => new Func<string, string>[] { StatisticalRun.ResultPathFor, CornerRun.ResultPathFor, DoeRun.ResultPathFor, SensitivityRun.ResultPathFor }
           .Select(f => new RunPlace(f(called), netlist[..(netlist.LastIndexOf('/') + 1)] + Path.GetFileName(f(netlist)), RunPlaceKind.Output));

    /// <summary>
    /// What the account's profile on the host sets that the host's circuitRF finds its solvers by: each solver's variable
    /// (<c>CIRCUITRF_PALACE</c>, …) and the <c>PATH</c>. A run is started without a login, which reads no profile, so without these it would
    /// not find a solver that <c>solver list</c>, typed there, and this computer's own look at the host both find. A Windows host's
    /// circuitRF looks for itself.
    /// </summary>
    internal static IReadOnlyDictionary<string, string> FromProfile(Em3dHostRun host)
    {
        var found = new Dictionary<string, string>(StringComparer.Ordinal);
        if (host.Status.IsWindows) return found;
        foreach (string name in CircuitSolvers.AllTools.Select(t => SolverDiscovery.For(t).EnvironmentVariable).Append(PalaceRun.MpiLauncherVariable).Append("PATH").Distinct())
            if (host.Session.LoginVariable(name) is { } value && !value.Contains('\n')) found[name] = value;
        return found;
    }

    private static string Print(RemoteFile f) { using var s = f.Open(); return Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(s)); }

    /// <summary>A call's arguments with the host's paths in them.</summary>
    private static JsonNode? There(JsonNode? node, RunInputs inputs, string top) => node switch
    {
        JsonObject o => new JsonObject(o.Select(p => KeyValuePair.Create(p.Key, There(p.Value, inputs, top)))),
        JsonArray a => new JsonArray([.. a.Select(i => There(i, inputs, top))]),
        JsonValue v when v.TryGetValue(out string? s) && s.Length > 1 && Path.IsPathRooted(s) && (File.Exists(s) || inputs.Main == s) => top + "/" + inputs.NameOf(s),
        _ => node?.DeepClone(),
    };

    // ── what is asked first ──────────────────────────────────────────────────────────────────

    private static string? KitsFolder(Em3dHostRun host)
    {
        string named = host.Status.Conf.Value("kits_folder");
        if (named.StartsWith("~/", StringComparison.Ordinal)) named = host.Status.Home + named[1..];
        return RemoteHost.Rooted(named) ? named.Replace('\\', '/') : null;
    }

    /// <summary>R-em3d146-14: the host's own copy of a kit when it has the same one, else a copy from here once the user has said it may go.</summary>
    private static string? Kits(Em3dHostRun host, RemoteRunRequest request, RunInputs inputs, bool optional, CancellationToken ct)
    {
        string there = KitsFolder(host) ?? "";
        foreach (var kit in inputs.Kits)
        {
            if (RemoteHost.Rooted(there))
                foreach (string name in new[] { Path.GetFileName(kit.Folder), kit.Name }.Distinct())
                    if (SameKit(host.Session, kit.Folder, there.TrimEnd('/') + "/" + name, ct)) { inputs.KitIsThere(kit, there.TrimEnd('/') + "/" + name); goto next; }
            string allowed = request.Host.Destination + "|" + kit.Name;
            if (!RemoteSettings.Load().KitsSent.Contains(allowed))
            {
                if (optional) return $"it does not have the process kit '{kit.Name}'";
                if (request.SendKit?.Invoke(kit) != true)
                    return $"This run uses the process kit '{kit.Name}', which {host.Host} does not have the same copy of, and a kit's licence may not allow copying it. " +
                           $"Put the kit in {host.Host}'s kits folder (kits_folder in its limits), or allow the copy (--send-kit \"{kit.Name}\" on the command line).";
                if (request.KeepsAnswers) RemoteSettings.Update(s => s.KitsSent.Add(allowed));
            }
            inputs.SendKit(kit);
            next:;
        }
        return null;
    }

    /// <summary>R-em3d146-15: the kits whose programs the user lets run here may run there, for this run; the host's own list is not touched.</summary>
    private static IEnumerable<string> Allowed(RunInputs inputs, string top)
    {
        var trust = CircuitRF.Design.Layout.PCells.Wire.PCellTrustStore.FromRecordedPreferences();
        return inputs.Kits.Where(k => trust.Decide(k.Folder) == CircuitRF.Design.Layout.PCells.Wire.PCellTrustDecision.Allowed).SelectMany(k => new[] { "--trust-kit", inputs.ThereAs(k.Folder, top) });
    }

    /// <summary>The same kit in the same version is the same files: each one's name and length.</summary>
    private static bool SameKit(SshSession session, string here, string there, CancellationToken ct)
    {
        var run = session.Run(["sh", "-c", "cd \"$1\" 2>/dev/null || exit 1; find . -type f ! -path './.git/*' | while IFS= read -r f; do printf '%s %s\\n' $(wc -c < \"$f\") \"${f#./}\"; done", "kit-files", there],
                              timeout: TimeSpan.FromMinutes(2), ct: ct);
        if (!run.Ok) return false;
        var theirs = run.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        var ours = Directory.EnumerateFiles(here, "*", SearchOption.AllDirectories).Select(f => (Path.GetRelativePath(here, f).Replace('\\', '/'), f))
                            .Where(f => !f.Item1.StartsWith(".git/", StringComparison.Ordinal)).Select(f => $"{new FileInfo(f.f).Length} {f.Item1}");
        return theirs.Count > 0 && theirs.SetEquals(ours);
    }

    /// <summary>R-em3d146-9: what the design sets and that circuitRF does not have. Null: the run may go.</summary>
    private static string? Lacking(Em3dHostRun host, RemoteRunRequest request, HostCall call, HostApp app, HostFit fit, Em3dRunService.RunLog log)
    {
        string its = $"circuitRF {app.Version} on {host.Host}";
        if (fit.Blocking.ToList() is { Count: > 0 } blocked)
            return $"This run cannot go to {host.Host}: {its} does not have {string.Join(", ", blocked)}. Run it on this computer, or install circuitRF {HostApp.Here} there (Settings ▸ Remote).";
        if (fit.Ignored.ToList() is not { Count: > 0 } ignored) return null;
        string sentence = $"{its} does not have {(ignored.Count == 1 ? "a setting" : $"{ignored.Count} settings")} this design uses: {string.Join("; ", ignored)}. " +
                          $"Without {(ignored.Count == 1 ? "it" : "them")} the result may differ.";
        string design = RemoteJob.Hash([request.Host.Destination, Path.GetFullPath(call.Key)])[..16], list = RemoteJob.Hash(ignored)[..16];
        if (RemoteSettings.Load().Without.GetValueOrDefault(design) != list)
        {
            var answer = request.Lacks?.Invoke(new(request.Host, app.Version, ignored, sentence));
            if (answer is null) return sentence + " Nothing was sent. To run without " + (ignored.Count == 1 ? "it" : "them") + ", add --host-ignore-unknown.";
            if (answer != RemoteAnswer.Send)
            {
                request.RunHere = answer == RemoteAnswer.RunHere;
                throw new OperationCanceledException();
            }
            if (request.KeepsAnswers) RemoteSettings.Update(s => s.Without[design] = list);
        }
        log.Warnings.Add($"Run on {host.Host} without what its circuitRF {app.Version} does not have: {string.Join("; ", ignored)}.");
        return null;
    }

    /// <summary>R-em3d146-5: the host sizes the run itself, before the run takes its place in the queue.</summary>
    /// <returns>Why the run can never go there: it is larger than that computer allows.</returns>
    private static CircuitRF.Diagnostics.Diagnostic? Estimate(Em3dHostRun host, RemoteJob job, HostCall call, HostApp app, string[] more, JsonObject arguments, string top, RunControl? control, CancellationToken ct)
    {
        control?.BeginStage($"asking {host.Host} how large the run is");
        var dry = (JsonObject)arguments.DeepClone();
        dry["dryRun"] = true;
        if (call.Kind != "circuit") dry.Remove("output");
        // Only the run itself is told that it was sent here: without this the estimate would go where that account sends its own runs.
        if (app.Tables.Runs.GetValueOrDefault("run " + (string?)dry["analysis"])?.Contains("host") == true) dry["host"] = RemoteSettings.Local;
        byte[] text = System.Text.Encoding.UTF8.GetBytes(HostApp.Call("run", dry));
        string[] env = [.. FromProfile(host).Select(v => v.Key + "=" + v.Value)];
        var run = host.Session.Run([.. env.Length > 0 ? ["env", .. env] : Array.Empty<string>(), app.Path, "serve", "--root", top, .. more], cwd: top, timeout: TimeSpan.FromMinutes(5), input: s => s.Write(text), ct: ct);
        var document = run.Text.Split('\n').Where(l => l.StartsWith(Reply, StringComparison.Ordinal)).Select(l => HostApp.Document(JsonNode.Parse(l)?["result"])).FirstOrDefault();
        var (memory, seconds, size) = HostEstimate.Of(document);
        var ask = host.Expected(call.Ask with { Kind = call.Kind, MemoryBytes = memory ?? call.Ask.MemoryBytes, ExpectedSeconds = seconds ?? 0, Size = size ?? call.Ask.Size });
        if (ask.MemoryBytes > host.Memory.Bytes && memory is not null)
            return RemoteDiagnostics.TooLarge(host.Host, MachineMemory.Format(ask.MemoryBytes), MachineMemory.Format(host.Memory.Bytes));
        job.Need(ask, ct);
        return null;
    }

    internal const string Reply = "{\"jsonrpc\":\"2.0\",\"id\":\"run\",";

    // ── while it runs ────────────────────────────────────────────────────────────────────────

    private static HostAnswer Follow(Em3dHostRun host, RemoteJob job, RemoteStep step, HostCall call, RunPlaces places, string version, Em3dRunService.RunLog log, RunControl? control, CancellationToken ct)
    {
        JsonObject? document = null;
        var other = new Queue<string>();
        string logFile = Path.Combine(Path.GetTempPath(), "crf-host-" + Guid.NewGuid().ToString("N")[..8] + ".log");
        bool heard = false, told = false;
        using var picture = call.Picture is { } p ? new PictureCopy(job, p.Name, p.Arrived) : null;
        try
        {
            control?.BeginStage($"starting on {host.Host}");
            var ended = host.Run(job, step, "circuitRF", logFile, control, ct, line =>
            {
                if (call.Verb is not null || !line.StartsWith('{'))
                {
                    if (line.Length > 0) { other.Enqueue(line); if (other.Count > 20) other.Dequeue(); }
                    if (call.Verb is not null) call.OnLine?.Invoke(places.Here(line));
                    return;
                }
                JsonNode? message;
                try { message = JsonNode.Parse(line); } catch (JsonException) { return; }
                if (line.StartsWith(Reply, StringComparison.Ordinal)) document = HostApp.Document(message!["result"]);
                else if ((string?)message?["method"] == "notifications/progress" && message["params"] is JsonObject said)
                {
                    if (!heard) { heard = true; call.OnStarted?.Invoke(new(job, step.Name)); }
                    control?.Show(Progress(said));
                    if (said["circuitrf"] is JsonObject data) call.OnProgress?.Invoke(data);
                }
            }, onTick: () =>
            {
                picture?.Look();
                // Finish now and keep what there is: a planar sweep's Stop.
                if (!told && heard && control?.StopRequested == true) { told = true; new HostServe(job, step.Name).Tell("stop"); }
            });
            if (ended.Cancelled) throw new OperationCanceledException(ct);
            if (ended.Stopped is { } stopped) return Refused(stopped.Words ?? $"The run was stopped on {host.Host}.", log) with { Started = true };
            string? printed = null;
            if (call.Verb is not null)
            {
                var read = job.Link.Ask(c => host.Session.Run(["cat", job.FilesFolder + "/" + Control + "/stdout"], timeout: TimeSpan.FromMinutes(10), ct: c), ct);
                printed = read.Text;
            }
            else if (document is null)
                return Refused($"circuitRF on {host.Host} ended without an answer (exit code {ended.ExitCode}). " + string.Join(" ", other.TakeLast(5)), log) with { Started = true };

            string copies = Directory.CreateTempSubdirectory("crf-host-").FullName;
            var wrote = job.List(In, ["."], ct, newerThan: ".print").Select(f => (Relative: f.Relative.StartsWith("./", StringComparison.Ordinal) ? f.Relative[2..] : f.Relative, f.Length))
                           .Where(f => f.Relative != ".print" && !Path.GetFileName(f.Relative).EndsWith(".lock", StringComparison.Ordinal) && call.Skip?.Invoke(f.Relative) != true).ToList();
            if (job.Bring(In, wrote, copies, control, $"copying the results from {host.Host}", ct) is { } why)
            {
                Directory.Delete(copies, recursive: true);
                return Refused($"The run finished on {host.Host}, and its results could not be copied here ({why}). {host.Kept()}", log) with { Started = true };
            }
            host.Finished();
            string own = places.Top + "/" + Own + "/";
            var asked = places.Pairs.Where(p => p.There.StartsWith(own, StringComparison.Ordinal)).Select(p => p.There).ToList();
            bool Wanted(string name) => call.Verb is null || places.Top + "/" + name is var f && (!f.StartsWith(own, StringComparison.Ordinal) || asked.Any(a => f == a || f.StartsWith(a + "/", StringComparison.Ordinal)));
            return new(document, null)
            {
                Words = string.Join("\n", other.Select(places.Here)),
                Files = [.. wrote.Where(f => Wanted(f.Relative)).Select(f => (f.Relative, Path.Combine(copies, f.Relative.Replace('/', Path.DirectorySeparatorChar))))],
                Folder = copies, Places = places, Output = printed, Exit = ended.ExitCode, Version = version, Notes = [.. log.Notes], Warnings = [.. log.Warnings],
            };
        }
        finally { try { File.Delete(logFile); } catch (IOException) { } }
    }

    private static RunProgress Progress(JsonObject said)
    {
        static long N(JsonNode? n) => n is JsonValue v && v.TryGetValue(out long l) ? l : 0;
        long done = N(said["progress"]), total = N(said["total"]);
        return said["circuitrf"] is JsonObject d
            ? new((string?)d["stage"] ?? "", done, total, N(d["completed"]), N(d["total"]), (string?)d["unit"] ?? "", (string?)d["detail"] ?? "")
            : new((string?)said["message"] ?? "", done, total);
    }

    /// <summary>Brings a file back whenever the host has rewritten it, one copy at a time: a slow connection skips some and never falls behind.</summary>
    private sealed class PictureCopy(RemoteJob job, string name, Action<string> arrived) : IDisposable
    {
        private readonly string _folder = Directory.CreateTempSubdirectory("crf-host-").FullName;
        private readonly CancellationTokenSource _over = new();
        private DateTimeOffset _next = DateTimeOffset.Now;
        private Task? _copy;
        private string _last = "";

        public void Look()
        {
            if (_copy is { IsCompleted: false } || DateTimeOffset.Now < _next) return;
            _next = DateTimeOffset.Now.AddSeconds(2);
            _copy = Task.Run(() =>
            {
                try
                {
                    var run = job.Link.Session.Run(["sh", "-c", "[ -f \"$1\" ] && cksum < \"$1\" | tr ' ' _ && echo && cat \"$1\"", "sum", job.FilesFolder + "/" + In + "/" + name], ct: _over.Token);
                    int at = Array.IndexOf(run.Stdout, (byte)'\n');
                    if (!run.Ok || at < 0 || System.Text.Encoding.ASCII.GetString(run.Stdout, 0, at) is var print && print == _last) return;
                    _last = print;
                    string to = Path.Combine(_folder, Path.GetFileName(name));
                    File.WriteAllBytes(to, run.Stdout[(at + 2)..]);
                    arrived(to);
                }
                catch (Exception e) when (e is IOException or OperationCanceledException or UnauthorizedAccessException) { }
            });
        }

        public void Dispose()
        {
            _over.Cancel();
            try { _copy?.Wait(TimeSpan.FromSeconds(5)); } catch (AggregateException) { }
            try { Directory.Delete(_folder, recursive: true); } catch (IOException) { }
        }
    }
}

/// <summary>What a dry run's answer says the run needs.</summary>
internal static class HostEstimate
{
    public static (long? MemoryBytes, long? Seconds, double? Size) Of(JsonObject? document)
    {
        var result = document?["result"];
        if (result?["simulate"]?["Estimate"] is JsonObject circuit)
            return ((long?)circuit["MemoryBytes"], null, (double?)circuit["Points"]);
        if ((result?["check"]?["documents"] as JsonArray)?.Select(d => d?["em"]).OfType<JsonObject>().FirstOrDefault() is { } planar)
        {
            double points = (double?)planar["points"] ?? 1;
            double? a = (double?)planar["factorSecondsPerPoint"], b = (double?)planar["directVerticalSecondsPerPoint"];
            return ((long?)planar["memoryBytes"], a is null && b is null ? null : (long)(((a ?? 0) + (b ?? 0)) * points), (double?)planar["unknowns"]);
        }
        if (result?["explain"]?["em3d"] is JsonObject solid && solid["size"] is JsonArray sizes)
        {
            string solver = (string?)solid["solver"] ?? "";
            var own = sizes.OfType<JsonObject>().Where(r => solver.Contains((string?)r["backend"] ?? "?", StringComparison.OrdinalIgnoreCase)).ToList();
            return own.Count == 0 ? (null, null, null) : (own.Max(r => (long?)r["memoryBytes"]), null, own.Max(r => (double?)r["unknowns"] ?? (double?)r["elements"]));
        }
        return (null, null, null);
    }
}
