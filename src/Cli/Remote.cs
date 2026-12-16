using System.Text.Json.Nodes;
using CircuitRF.Design.Em3d;
using CircuitRF.Design.Remote;

namespace CircuitRF.Cli;

/// <summary>
/// <c>circuitrf remote &lt;check|status|config|runs|mesh|collect|stop|later|remove&gt;</c> — brief-em3d-145: a remote computer runs are sent
/// to. ONE verb with nouns. It owns nothing but its arguments and its printing: each noun calls the <c>src/Design/Remote</c>
/// function Settings ▸ Remote calls, and <c>collect</c> is <see cref="Em3dCollect"/>, which opening the workspace calls.
/// Exit codes: 0 done, 1 refused, failed or a required step of <c>check</c> missing, 130 cancelled.
/// </summary>
internal static class Remote
{
    private static readonly string[] Nouns = ["check", "status", "config", "runs", "mesh", "collect", "stop", "later", "remove"];

    public static int Run(string[] args, Func<RemoteRunRecord, int> collect)
    {
        string noun = args.Length > 0 ? args[0].ToLowerInvariant() : "";
        // What a Windows host is asked to do by the computer a run comes from. It is for circuitRF alone, so nothing lists it.
        if (noun == CircuitRF.Design.Remote.Hosted.HostedCall.Noun && args.Length == 2) return CircuitRF.Design.Remote.Hosted.HostedCommands.Run(args[1]);
        if (!Nouns.Contains(noun))
        {
            JsonRun.Report(CliDiagnostics.RemoteArgs(noun.Length == 0 ? $"remote: say what to do: {string.Join(", ", Nouns)}."
                                                                     : $"remote: there is nothing called '{noun}'. Known: {string.Join(", ", Nouns)}."));
            Console.Error.WriteLine("Usage: circuitrf remote check   [--host <host>]");
            Console.Error.WriteLine("       circuitrf remote status  [--host <host>|local]");
            Console.Error.WriteLine("       circuitrf remote config  [--host <host>|local] [key=value ...]");
            Console.Error.WriteLine("       circuitrf remote runs    [--host <host>]");
            Console.Error.WriteLine("       circuitrf remote mesh|collect|stop|later|remove [--host <host>] <run>|all");
            return 1;
        }
        JsonRun.Verb = "remote " + noun;
        string? host = null;
        var rest = new List<string>();
        for (int i = 1; i < args.Length; i++)
        {
            if (args[i] == "--host" && i + 1 < args.Length) host = args[++i];
            else if (args[i] == "--set" && noun == "config" && i + 1 < args.Length) rest.Add(args[++i]);
            else if (args[i].StartsWith('-')) return JsonRun.Fail(CliDiagnostics.RunUnknownOption("remote " + noun, args[i]));
            else rest.Add(args[i]);
        }

        // `check` alone looks at the computer it runs on: it is how a host is set up from the host itself.
        bool here = host is not null ? RemoteSettings.IsLocal(host) : noun == "check";
        if (here && noun is not ("check" or "status" or "config"))
            return JsonRun.Fail(CliDiagnostics.RemoteArgs($"remote {noun}: runs on this computer are not kept in a queue. Name another computer with --host."));
        SshSession? session = null;
        if (!here)
        {
            if (Host(host, out string? why) is not { } h) return JsonRun.Fail(CliDiagnostics.RemoteArgs($"remote {noun}: {why}"));
            session = new SshSession(h);
        }
        var ct = RunHost.Cancellation;
        if (noun == "check") return rest.Count > 0 ? Extra(noun, rest[0]) : Check(session, ct);

        SshFailure? failure = null;
        var status = session is null ? ThisHost.Status() : session.Status(out failure, ct);
        if (status is null)
            return JsonRun.Fail(CliDiagnostics.RemoteFailed(failure?.Sentence ?? "This computer could not be asked what it has."));
        return noun switch
        {
            "status" => rest.Count > 0 ? Extra(noun, rest[0]) : Status(status),
            "config" => Config(session, status, rest),
            _ => Runs(session!, status, noun, rest, collect, ct),
        };
    }

    private static int Extra(string noun, string text) => JsonRun.Fail(CliDiagnostics.RemoteArgs($"remote {noun}: '{text}' is not an option here."));

    /// <summary>The host named, the one 3D EM runs use, or the only one saved.</summary>
    private static RemoteHost? Host(string? flag, out string? why)
    {
        var settings = RemoteSettings.Load();
        if (settings.Resolve(flag, RemoteWork.Em3d, out why) is { } h) return h;
        if (why is not null) return null;
        if (settings.Hosts is [var only]) return only;
        why = settings.Hosts.Count == 0 ? "no host is saved. Name one with --host, as you would type it after ssh, or add it in Settings ▸ Remote."
            : $"say which host with --host: {string.Join(", ", settings.Hosts.Select(x => x.Display))}.";
        return null;
    }

    // ── check ─────────────────────────────────────────────────────────────────────────────────

    private static int Check(SshSession? session, CancellationToken ct)
    {
        var items = Em3dHostSolvers.CheckHost(session, ct);
        var json = new JsonArray();
        Console.WriteLine($"Host: {session?.Host.Display ?? "this computer"}");
        foreach (var i in items)
        {
            string state = i.State switch { CheckState.Ok => "ok", CheckState.Missing => "missing", _ => "not checked" };
            Console.WriteLine($"  {state,-12}{i.Name}: {i.Detail}{(i.State == CheckState.Ok || i.Required ? "" : " Not required.")}");
            if (i.Fix is { } fix) Console.WriteLine($"  {"",-12}{(i.Administrator ? "as administrator: " : "")}{fix}");
            json.Add(new JsonObject
            {
                ["step"] = i.Id, ["name"] = i.Name, ["state"] = state, ["detail"] = i.Detail, ["fix"] = i.Fix, ["required"] = i.Required,
                ["administrator"] = i.Administrator,
            });
        }
        bool ready = !items.Any(i => i.Required && i.State == CheckState.Missing);
        Console.WriteLine(ready ? "Ready: runs can be sent here." : "Not ready: what is marked missing comes first.");
        JsonRun.Remote = new JsonObject { ["host"] = session?.Host.Display ?? "local", ["ready"] = ready, ["check"] = json };
        return ready ? 0 : 1;
    }

    // ── status ────────────────────────────────────────────────────────────────────────────────

    private static int Status(HostStatus s)
    {
        Console.WriteLine($"{s.Host.Display}: {HostReport.Machine(s)}");
        Console.WriteLine("  " + HostReport.Queue(s));
        foreach (string line in HostReport.Jobs(s)) Console.WriteLine("  " + line);
        if (s.Unusable is { } bad) JsonRun.Report(CliDiagnostics.RemoteWarning(bad));
        foreach (string p in s.Conf.Problems) JsonRun.Report(CliDiagnostics.RemoteWarning(p));
        JsonRun.Remote = StatusJson(s);
        return 0;
    }

    internal static JsonObject StatusJson(HostStatus s)
    {
        var now = HostReport.Now(s);
        JsonObject Job(HostJob j, int place) => new()
        {
            ["kind"] = j.Kind, ["mine"] = j.Mine, ["state"] = j.Running ? "running" : "waiting", ["place"] = j.Running ? null : place,
            ["memoryBytes"] = j.MemoryBytes > 0 ? j.MemoryBytes : null, ["usedBytes"] = j.UsedBytes > 0 ? j.UsedBytes : null, ["cores"] = j.Cores,
            ["elapsedSeconds"] = j.Running ? Math.Max(0, s.Clock - j.StartedAt) : null, ["expectedSeconds"] = j.ExpectedSeconds > 0 ? j.ExpectedSeconds : null,
            ["leftSeconds"] = j.Running && j.LeftUntil > 0 ? Math.Max(0, j.LeftUntil - s.Clock) : null,
        };
        int place = 0;
        return new JsonObject
        {
            ["host"] = s.Host.Display, ["destination"] = s.Host.Destination, ["cores"] = s.Cores.Count, ["memoryBytes"] = s.MemoryBytes,
            ["availableBytes"] = s.AvailableBytes, ["runsMayUseBytes"] = s.CapBytes, ["diskFreeBytes"] = s.DiskFreeBytes,
            ["accepts"] = s.Conf.Accepts, ["unusable"] = s.Unusable,
            ["jobs"] = new JsonArray([.. s.Running.Select(j => (JsonNode)Job(j, 0)), .. s.Waiting.Select(j => (JsonNode)Job(j, ++place))]),
            // A job sent now: null where nobody can say, and "at least" where part of it is unknown.
            ["start"] = new JsonObject { ["seconds"] = now.Start.Unknown ? null : now.Start.Seconds, ["atLeast"] = now.Start.AtLeast },
        };
    }

    // ── config ────────────────────────────────────────────────────────────────────────────────

    private static int Config(SshSession? session, HostStatus s, List<string> sets)
    {
        var conf = s.Conf;
        if (sets.Count > 0)
        {
            var changes = new List<KeyValuePair<string, string>>();
            foreach (string set in sets)
            {
                int eq = set.IndexOf('=');
                if (eq <= 0) return JsonRun.Fail(CliDiagnostics.RemoteArgs($"remote config: '{set}' is not key=value. An empty value (key=) puts the default back."));
                changes.Add(new(set[..eq].Trim(), set[(eq + 1)..].Trim()));
            }
            if (conf.Change(session, changes) is { } refusal) return JsonRun.Fail(CliDiagnostics.RemoteFailed(refusal));
            s = (session is null ? ThisHost.Status() : session.Status(out _)) ?? s;
            conf = s.Conf;
            Console.WriteLine($"Changed {conf.UserPath} on {s.Host.Display}. It applies to jobs already there too.");
        }
        foreach (string p in conf.Problems) JsonRun.Report(CliDiagnostics.RemoteWarning(p));
        var keys = new JsonObject();
        Console.WriteLine($"Limits of {s.Host.Display}:");
        foreach (var k in HostConf.Keys)
        {
            string from = conf.Locked(k.Name) ? "administrator" : conf.User.ContainsKey(k.Name) ? "set" : "default";
            Console.WriteLine($"  {k.Name} = {conf.Value(k.Name)}{(from == "administrator" ? $"   (set in {HostConf.AdminPath})" : from == "default" ? "   (default)" : "")}");
            Console.WriteLine($"      {k.Meaning}");
            keys[k.Name] = new JsonObject { ["value"] = conf.Value(k.Name), ["from"] = from, ["default"] = k.Shown, ["meaning"] = k.Meaning };
        }
        JsonRun.Remote = new JsonObject { ["host"] = s.Host.Display, ["limits"] = keys, ["file"] = conf.UserPath };
        return 0;
    }

    // ── the runs ──────────────────────────────────────────────────────────────────────────────

    /// <summary>Copies the mesh of each run here, whether or not it has ended. With 'all', a run with none yet is said and passed over.</summary>
    private static int Mesh(IReadOnlyList<RemoteRunRow> chosen, bool all, string host, CancellationToken ct)
    {
        var brought = new JsonArray();
        int exit = 0;
        foreach (var r in chosen)
        {
            string title = r.Record.Title;
            var found = HostMesh.Look(r.Record, out var failure, ct);
            if (failure is not null) return JsonRun.Fail(CliDiagnostics.RemoteFailed(failure.Sentence));
            if (found is null)
            {
                string none = HostMesh.RunDirectories(r.Record).Count == 0 ? $"{title}: this run makes no mesh file." : $"{title} has no mesh on {host} now: the run is {r.Words}.";
                if (all) Console.WriteLine(none); else exit = JsonRun.Fail(CliDiagnostics.RemoteFailed(none));
                continue;
            }
            if (HostMesh.Bring(r.Record, found, null, ct) is { } why) { exit = JsonRun.Fail(CliDiagnostics.RemoteFailed($"{title}: the mesh was not copied ({why.TrimEnd('.')}).")); continue; }
            Console.WriteLine(found.Path);
            brought.Add(new JsonObject { ["run"] = r.Id, ["title"] = title, ["mesh"] = found.Path, ["bytes"] = found.Length });
        }
        JsonRun.Remote = new JsonObject { ["host"] = host, ["mesh"] = brought };
        return exit;
    }

    private static int Runs(SshSession session, HostStatus status, string noun, List<string> named, Func<RemoteRunRecord, int> collect, CancellationToken ct)
    {
        if (RemoteRuns.List(session, status, out var failure, ct) is not { } rows) return JsonRun.Fail(CliDiagnostics.RemoteFailed(failure!.Sentence));
        string host = session.Host.Display;
        if (noun == "runs")
        {
            if (named.Count > 0) return Extra(noun, named[0]);
            Console.WriteLine(rows.Count == 0 ? $"No run started from this computer is on {host}." : $"Runs on {host} started from this computer:");
            foreach (var r in rows) Console.WriteLine($"  {r.Id}  {r.Record.Started.ToLocalTime():yyyy-MM-dd HH:mm}  {r.Record.Title}: {r.Words}");
            JsonRun.Remote = new JsonObject { ["host"] = host, ["runs"] = Json(rows) };
            return 0;
        }
        if (named.Count != 1) return JsonRun.Fail(CliDiagnostics.RemoteArgs($"remote {noun}: name one run, as 'remote runs' lists it, or all."));
        var chosen = RemoteRuns.Named(rows, named[0]);
        if (chosen.Count == 0 && named[0] != "all")
            return JsonRun.Fail(CliDiagnostics.RemoteArgs($"remote {noun}: no run started from this computer is called '{named[0]}' on {host}. 'remote runs' lists them."));
        if (named[0] != "all" && chosen.Count > 1)
            return JsonRun.Fail(CliDiagnostics.RemoteArgs($"remote {noun}: '{named[0]}' names {chosen.Count} runs: {string.Join(", ", chosen.Select(r => r.Id))}."));
        if (noun == "mesh") return Mesh(chosen, named[0] == "all", host, ct);
        // 'all' means those the word can apply to; a run named is told why it cannot be.
        bool Applies(RemoteRunRow r) => noun switch
        {
            "stop" => r.State is RemoteRunState.Running or RemoteRunState.Waiting,
            "later" => r.State is RemoteRunState.Waiting,
            "collect" => r.CanCollect,
            _ => r.State is not (RemoteRunState.Running or RemoteRunState.Waiting),
        };
        if (noun == "collect" && named[0] != "all" && chosen is [{ Followed: true } followed])
            return JsonRun.Fail(CliDiagnostics.RemoteArgs($"remote collect: another circuitRF on this computer is following {followed.Record.Title}, and brings its results back itself."));
        if (named[0] != "all" && chosen.FirstOrDefault(r => !Applies(r)) is { } cannot)
            return JsonRun.Fail(CliDiagnostics.RemoteArgs($"remote {noun}: {cannot.Record.Title} is {cannot.Words}." +
                                                          (noun == "remove" ? " 'remote stop' ends it and removes it." : "")));
        chosen = [.. chosen.Where(Applies)];
        int exit = 0;
        foreach (var r in chosen)
        {
            if (noun == "collect")
            {
                int one = collect(r.Record);
                exit = Math.Max(exit, one);
                if (one == 130) break;
                continue;
            }
            string? bad = noun == "later" ? RemoteRuns.Later(r.Record, ct) is { Ok: false } o ? o.Failure ?? o.Message : null : RemoteRuns.Remove(r.Record, ct)?.Sentence;
            if (bad is not null) { exit = JsonRun.Fail(CliDiagnostics.RemoteFailed($"{r.Record.Title}: {bad}")); continue; }
            Console.WriteLine($"{r.Record.Title}: {(noun == "stop" ? "stopped, and removed" : noun == "later" ? "moved behind your other runs" : "removed")} from {host}."
                              .Replace("other runs from", "other runs on"));
        }
        if (chosen.Count == 0) Console.WriteLine($"Nothing to {noun} on {host}.");
        if (noun != "collect") JsonRun.Remote = new JsonObject { ["host"] = host, [noun] = Json(chosen) };
        return exit;
    }

    private static JsonArray Json(IEnumerable<RemoteRunRow> rows) => new([.. rows.Select(r => (JsonNode)new JsonObject
    {
        ["id"] = r.Id, ["setup"] = r.Record.Title, ["document"] = r.Record.DocumentPath, ["started"] = r.Record.Started.ToString("o"),
        ["state"] = r.State.ToString().ToLowerInvariant(), ["detail"] = r.Words, ["finished"] = r.Finished?.ToString("o"),
    })]);
}
