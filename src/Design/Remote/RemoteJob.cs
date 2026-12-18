using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Formats.Tar;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using CircuitRF.Engine;

namespace CircuitRF.Design.Remote;

/// <summary>One file sent with a run: a file here, or its bytes. <paramref name="Name"/> is its path in the run's files.</summary>
public sealed record RemoteFile(string Name, string? Path, byte[]? Bytes = null)
{
    public static RemoteFile Of(string name, string text) => new(name, null, new UTF8Encoding(false).GetBytes(text));

    public long Length => Bytes?.LongLength ?? new FileInfo(Path!).Length;

    public Stream Open() => Bytes is { } b ? new MemoryStream(b, writable: false) : new FileStream(Path!, FileMode.Open, FileAccess.Read, FileShare.Read);

    internal string Hash()
    {
        using var s = Open();
        return Convert.ToHexStringLower(SHA256.HashData(s));
    }
}

/// <summary>One program of a run, started on the host by its supervisor.</summary>
/// <param name="Name">Its folder's name there: letters and digits.</param>
/// <param name="Label">What it is called to the user: "The solve", "Port 2 of 4".</param>
/// <param name="Folder">The folder it runs in, under the run's files; empty: the files themselves.</param>
/// <param name="Files">What it needs beyond what was already put there.</param>
public sealed record RemoteStep(string Name, string Label, IReadOnlyList<string> Argv, string Folder, IReadOnlyList<RemoteFile> Files)
{
    /// <summary>What <see cref="RemoteJob.Put"/> said of the inputs it reads: changed inputs make it a different step.</summary>
    public string Inputs { get; init; } = "";

    public IReadOnlyDictionary<string, string> Environment { get; init; } = new Dictionary<string, string>();
    public IReadOnlyList<string> Clear { get; init; } = [];

    /// <summary>Folders beside it that are removed before it starts.</summary>
    public IReadOnlyList<string> Fresh { get; init; } = [];

    /// <summary>Whether its time and memory are kept for later estimates.</summary>
    public bool Counts { get; init; }

    internal string Script => string.Concat(Fresh.Select(f => "rm -rf " + RemoteCommand.Quote(f) + "\n")) + RemoteCommand.Script(Argv, Environment, Clear);

    internal string Print(string job) => RemoteJob.Hash([job, Inputs, Name, Folder, Script, .. Files.OrderBy(f => f.Name, StringComparer.Ordinal).SelectMany(f => new[] { f.Name, f.Hash() })]);
}

/// <summary>What the reader of a step's output is told, all of it on the thread that asked for the step.</summary>
public sealed class RemoteStepWatch
{
    /// <summary>Each line the program prints.</summary>
    public Action<string>? OnLine { get; init; }

    /// <summary>Its place in the queue: how many wait before it.</summary>
    public Action<int>? OnWaiting { get; init; }

    public Action? OnStarted { get; init; }

    /// <summary>The memory it uses now.</summary>
    public Action<long>? OnUsed { get; init; }

    public Action? OnTick { get; init; }

    /// <summary>Files the program writes as it goes, streamed into files here: the name under the run's files, the path here.</summary>
    public IReadOnlyList<(string Remote, string Local)> Files { get; init; } = [];
}

/// <summary>How a step ended.</summary>
/// <param name="Why"><c>-</c>: by itself. Otherwise what ended it: stop, kill, memory, disk, unattended, restart, gone.</param>
/// <param name="Detail">The figures behind <paramref name="Why"/>, in KB.</param>
public sealed record RemoteStepResult(int ExitCode, string Why, long PeakBytes, long Seconds, DateTimeOffset? EndedAt, string Detail)
{
    public bool Cancelled { get; init; }

    public bool ByItself => Why == "-";
}

/// <summary>What a run says of itself when its folder is first made on the host.</summary>
public sealed record RemoteJobFacts(HostAsk Ask, string Fingerprint);

/// <summary>
/// brief-em3d-145 — one run on a host: its folder there, the supervisor that holds it, and the one path by which a step is
/// started or joined (R-em3d145-14). It names no solver.
/// </summary>
public sealed class RemoteJob(RemoteLink link, string workFolder, string key)
{
    /// <summary>The run's folder: a hash of this computer's name and the run directory, so two computers, or two setups, never share one.</summary>
    public static string KeyFor(string runDirectory)
        => Hash([System.Environment.MachineName, Path.GetFullPath(runDirectory).TrimEnd('\\', '/')])[..16];

    internal static string Hash(IEnumerable<string> parts)
        => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\0', parts))));

    public string Key => key;
    public string Folder { get; } = workFolder.TrimEnd('/') + "/" + key;
    public string FilesFolder => Folder + "/files";
    public RemoteLink Link => link;

    private int _order;
    private string _print = "";

    // ── where it stands ──────────────────────────────────────────────────────────────────────

    internal sealed record StepState(string Name, string Print, string State, RemoteStepResult? Result);

    internal sealed record JobState(bool Exists, string Print, bool Alive, bool SameBoot, string State, IReadOnlyList<StepState> Steps,
                                    IReadOnlyDictionary<string, string> Inputs)
    {
        public bool Busy => Alive && (State.StartsWith("running", StringComparison.Ordinal) || State.StartsWith("waiting", StringComparison.Ordinal)
                                      || Steps.Any(s => s.State is "running" or "ordered"));
    }

    internal static JobState Read(string text)
    {
        if (text.Trim() is "none" or "") return new(false, "", false, true, "", [], new Dictionary<string, string>());
        string print = "", state = "";
        bool alive = false, boot = true;
        var steps = new List<StepState>();
        var inputs = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string line in text.Split('\n'))
        {
            string[] f = line.Split(' ', 2);
            string rest = f.Length > 1 ? f[1] : "";
            switch (f[0])
            {
                case "print": print = rest.Trim(); break;
                case "alive": alive = rest.Trim() == "1"; break;
                case "boot": boot = rest.Trim() == "1"; break;
                case "state": state = rest.Trim(); break;
                case "put" when rest.Split(' ') is [var folder, var hash, ..]: inputs[folder] = hash; break;
                case "step":
                    string[] s = rest.Split(' ', 4);
                    if (s.Length >= 3) steps.Add(new(s[0], s[1], s[2], s[2] == "done" && s.Length > 3 ? ReadExit(s[3]) : null));
                    break;
            }
        }
        return new(true, print, alive, boot, state, steps, inputs);
    }

    /// <summary><c>code why peak seconds time detail</c>.</summary>
    internal static RemoteStepResult ReadExit(string text)
    {
        string[] f = text.Trim().Split(' ', 6);
        long N(int i) => i < f.Length && long.TryParse(f[i], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long v) ? v : 0;
        return new((int)N(0), f.Length > 1 ? f[1] : "-", N(2) * 1024, N(3), N(4) > 0 ? DateTimeOffset.FromUnixTimeSeconds(N(4)).ToLocalTime() : null,
                   f.Length > 5 ? f[5] : "");
    }

    internal JobState Look(CancellationToken ct) => Read(link.Ask(c => link.Session.Script("peek.sh", [Folder], c), ct).Text);

    // ── starting, or joining ─────────────────────────────────────────────────────────────────

    /// <summary>Whether this run was already there when it was opened.</summary>
    public bool Joined { get; private set; }

    /// <summary>
    /// Makes the run's folder on the host, or joins the one that is there for the same inputs.
    /// </summary>
    /// <param name="replace">Asked before an earlier, different run that is still going is stopped. False leaves it.</param>
    /// <param name="joinOnly">Collecting: nothing is started, and a run that is not there is a refusal that says so.</param>
    public void Open(RemoteJobFacts facts, Func<string, bool> replace, bool joinOnly, RunControl? control, CancellationToken ct)
    {
        _print = facts.Fingerprint;
        var there = Look(ct);
        if (there.Exists && there.Print == _print) { Joined = true; return; }
        if (joinOnly)
            throw new RemoteRefusalException(!there.Exists
                ? RemoteDiagnostics.Gone(link.Host) : RemoteDiagnostics.AnotherRun(link.Host));
        if (there.Exists)
        {
            if (there.Busy && !replace($"An earlier run of this setup, with different inputs, is still going on {link.Host}. Stop it and start this one?"))
                throw new RemoteRefusalException(RemoteDiagnostics.EarlierRunGoesOn(link.Host));
            Remove(ct);
        }
        var ask = facts.Ask;
        string conf = string.Create(CultureInfo.InvariantCulture,
            $"kind={Word(ask.Kind)}\nwhat={Word(ask.What)}\nmem_kb={(ask.MemoryBytes + 1023) / 1024}\ncores={ask.Cores}\nsecs={ask.ExpectedSeconds}\nsize={ask.Size:0}\n");
        RemoteFile[] all =
        [
            RemoteFile.Of("job.conf", conf),
            .. RemoteScripts.Staged.Select(s => RemoteFile.Of(s, RemoteScripts.Text(s))),
        ];
        // The fingerprint goes in last, so a folder the connection was lost in the middle of is never taken for a whole one.
        Send("put-run", "umask 077; mkdir -p \"$1\" && chmod 700 \"$1\" && cd \"$1\" && rm -f print && tar -xzf - && date +%s > created && cp created contact && printf '%s\\n' \"$2\" > print",
             [Folder, _print], all, control, ct);
        Launch(ct);
    }

    /// <summary>
    /// Puts <paramref name="files"/> in <paramref name="folder"/> of the run's files, once: a folder that already holds exactly
    /// these is left as it is. What it returns stands for them in a step (<see cref="RemoteStep.Inputs"/>).
    /// </summary>
    public string Put(string folder, IReadOnlyList<RemoteFile> files, bool joinOnly, RunControl? control, CancellationToken ct)
    {
        string print = Hash(files.OrderBy(f => f.Name, StringComparer.Ordinal).SelectMany(f => new[] { f.Name, f.Hash() }));
        var there = Look(ct);
        if (there.Inputs.GetValueOrDefault(folder) == print) return print;
        // A run circuitRF was closed in the middle of sending is sent the rest: its record has everything it was built from.
        if (joinOnly && !there.Exists)
            throw new RemoteRefusalException(RemoteDiagnostics.Gone(link.Host));
        string label = control?.Stage ?? "";
        Send("put-files", "umask 077; cd \"$1\" && rm -rf \"files/$2\" && mkdir -p \"files/$2\" && cd \"files/$2\" && tar -xzf - && printf '%s\\n' \"$3\" > .print",
             [Folder, folder, print], files, control, ct);
        if (label.Length > 0) control?.BeginStage(label);
        return print;
    }

    /// <summary>The run's needs, better known: its mesh is made. What it was given its place for is not taken back.</summary>
    public void Need(HostAsk ask, CancellationToken ct)
        => Order(NeedOrder(ask), null, ct);

    internal static string NeedOrder(HostAsk ask)
        => string.Create(CultureInfo.InvariantCulture, $"need {(ask.MemoryBytes + 1023) / 1024} {ask.Cores} {ask.ExpectedSeconds} {ask.Size:0}");

    private static string Word(string text) => string.Concat(text.Where(c => char.IsAsciiLetterOrDigit(c) || c is ' ' or '.' or '-' or '+' or '_')).Trim();

    private void Launch(CancellationToken ct)
    {
        var run = link.Ask(c => link.Session.Run(["sh", Folder + "/launch.sh", Folder], ct: c), ct);
        if (!run.Ok) throw new RemoteRefusalException(RemoteDiagnostics.NotStarted(link.Host, run.Message.Split('\n')[^1].Trim()));
    }

    /// <summary>Sends <paramref name="files"/> as one archive into <paramref name="script"/>, again if the connection is lost on the way.</summary>
    private void Send(string name, string script, IReadOnlyList<string> arguments, IReadOnlyList<RemoteFile> files, RunControl? control, CancellationToken ct)
    {
        long total = files.Sum(f => f.Length);
        var run = link.Ask(c =>
        {
            var progress = new CopyProgress(control, total);
            control?.BeginStage($"sending the run to {link.Host}", progress.TotalMb, "MB");
            return link.Session.Run(["sh", "-c", script, name, .. arguments], timeout: TimeSpan.FromHours(12), input: s => Pack(s, files, progress, link.Host), ct: c);
        }, ct);
        if (run.Ok) return;
        string said = run.Message;
        throw new RemoteRefusalException(said.Contains("No space left", StringComparison.OrdinalIgnoreCase) || said.Contains("quota", StringComparison.OrdinalIgnoreCase)
            ? RemoteDiagnostics.DiskFull(link.Host, Folder) : RemoteDiagnostics.NotSent(link.Host, Folder, Reason(said)));
    }

    /// <summary>What a failed command said, without the closing line tar adds to every fatal error, which names none of them.</summary>
    internal static string Reason(string said)
    {
        string[] lines = [.. said.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0)];
        var told = lines.Where(l => !l.Contains("Error is not recoverable", StringComparison.Ordinal) && !l.Contains("Child returned status", StringComparison.Ordinal)).ToArray();
        return told.Length > 0 ? string.Join("; ", told.TakeLast(2)) : lines.LastOrDefault() ?? "";
    }

    /// <exception cref="RemoteRefusalException">A file could not be read here, or changed while it was read. Not an
    /// <see cref="IOException"/>, which is what a lost connection throws: the archive the host has is then cut short, and the run must
    /// not be taken for one that was.</exception>
    internal static void Pack(Stream to, IReadOnlyList<RemoteFile> files, CopyProgress progress, string host)
    {
        using var zip = new GZipStream(to, CompressionLevel.Fastest, leaveOpen: true);
        using var tar = new TarWriter(zip, TarEntryFormat.Gnu);
        foreach (var f in files)
        {
            Stream read;
            long length;
            try { read = f.Open(); length = read.Length; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                throw new RemoteRefusalException(RemoteDiagnostics.NotRead(host, f.Path ?? f.Name, e.Message.TrimEnd('.')));
            }
            using (read)
            {
                long counted = 0;
                var counting = new CountingStream(read, n => { counted += n; progress.Add(n); }) { Failed = e => new RemoteRefusalException(RemoteDiagnostics.NotRead(host, f.Path ?? f.Name, e.Message.TrimEnd('.'))) };
                // The one format every tar reads that has no limit on a name: ustar takes no file name over 100 characters.
                tar.WriteEntry(new GnuTarEntry(TarEntryType.RegularFile, f.Name)
                {
                    DataStream = counting, Mode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
                    // Long ago, whatever the two clocks say: a file the run writes there is then always the newer one.
                    ModificationTime = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero),
                });
                // Its header gave the length it had when it was opened. Any other number of bytes after it is an archive no tar can read past.
                if (counted != length)
                    throw new RemoteRefusalException(RemoteDiagnostics.NotRead(host, f.Path ?? f.Name, "it changed while it was being sent"));
            }
        }
    }

    /// <summary>
    /// Starts <paramref name="step"/> or joins it: the same inputs, running or finished, are joined, and anything else is
    /// started. A dropped connection, a restarted circuitRF and a run that was never interrupted all come through here.
    /// </summary>
    /// <param name="then">Steps the host goes on to by itself once this one has succeeded, with or without a connection. Each is joined by
    /// its own call afterwards.</param>
    public RemoteStepResult Run(RemoteStep step, RemoteStepWatch watch, bool joinOnly, RunControl? control, CancellationToken ct, IReadOnlyList<RemoteStep>? then = null)
    {
        string print = step.Print(_print);
        var there = Look(ct);
        var mine = there.Steps.FirstOrDefault(s => s.Name == step.Name);
        bool same = mine is { } m && m.Print == print;
        bool ordered = same && mine!.State is "running" or "ordered";
        if (same && mine!.Result is null && ordered && !there.Alive)
        {
            // Its supervisor is gone with the step unfinished.
            if (joinOnly) return new(-1, there.SameBoot ? "gone" : "restart", 0, 0, null, "");
            link.Notes?.Invoke(new(true, there.SameBoot ? $"The run on {link.Host} had stopped without finishing; {Lower(step.Label)} was started again."
                                                        : $"{link.Host} was restarted while the run was going; {Lower(step.Label)} was started again."));
            ordered = false;
        }
        bool alive = there.Alive;
        if (!ordered && !(same && mine!.State == "done"))
        {
            if (joinOnly && !there.Exists) return new(-1, "gone", 0, 0, null, "");
            if (mine is { State: "running" or "ordered" } && alive)
            {
                Order("kill " + step.Name, null, ct);
                // Its folder is made anew below. Before it has ended, what it still writes there would be taken for the new one's.
                for (int i = 0; i < 60 && Look(ct) is { Alive: true } now && now.Steps.Any(s => s.Name == step.Name && s.State is "running" or "ordered"); i++)
                    ct.WaitHandle.WaitOne(250);
            }
            Begin(step, print);
        }
        foreach (var s in then ?? [])
            if (there.Steps.FirstOrDefault(x => x.Name == s.Name) is not { } x || x.Print != s.Print(_print) || x.State != "done" && !(x.State is "running" or "ordered" && there.Alive))
                Begin(s, s.Print(_print));
        return Follow(step, watch, ct);

        void Begin(RemoteStep step, string print)
        {
            string at = step.Folder.Length == 0 ? "files" : "files/" + step.Folder, dir = "steps/" + step.Name;
            RemoteFile[] files =
            [
                RemoteFile.Of(dir + "/cmd.sh", step.Script),
                // The same, for a host with no sh.
                RemoteFile.Of(dir + "/cmd.json", System.Text.Json.JsonSerializer.Serialize(new Hosted.HostedCall("", "", step.Argv, step.Environment, step.Clear))), RemoteFile.Of(dir + "/cwd", at + "\n"),
                .. step.Counts ? new[] { RemoteFile.Of(dir + "/counts", "") } : [],
                .. step.Files.Select(f => f with { Name = at + "/" + f.Name }),
            ];
            string label = control?.Stage ?? "";
            Send("put-step", "umask 077; cd \"$1\" && rm -rf \"$2\" && mkdir -p \"$2\" \"$3\" && tar -xzf - && printf '%s\\n' \"$4\" > \"$2/print\"", [Folder, dir, at, print], files, control, ct);
            if (label.Length > 0) control?.BeginStage(label);
            if (!alive) Launch(ct);
            alive = true;
            Order("step " + step.Name, step.Name, ct);
        }
    }

    private static string Lower(string label) => label.Length > 0 ? char.ToLowerInvariant(label[0]) + label[1..] : label;

    // ── orders ───────────────────────────────────────────────────────────────────────────────

    private readonly string _session = Guid.NewGuid().ToString("N")[..8];

    /// <summary>Gives the supervisor one order. Sent again after a lost connection, it is still the one order.</summary>
    public void Order(string order, string? step, CancellationToken ct)
    {
        string number = $"{_session}-{Interlocked.Increment(ref _order)}";
        link.Ask(c => link.Session.Run(["sh", $"{Folder}/order.sh", Folder, number, order, step ?? ""], ct: c), ct);
    }

    private readonly BlockingCollection<(string Order, string Number)> _orders = [];
    private Task? _sender;

    /// <summary>Gives an order without waiting for it to arrive: what a program's running output decides must not hold that output up.</summary>
    /// <param name="number">What makes a repeat the same order, where it can be given again by a circuitRF started later.</param>
    public void Post(string order, string? number = null)
    {
        _orders.Add((order, number ?? $"{_session}-{Interlocked.Increment(ref _order)}"));
        _sender ??= Task.Run(() =>
        {
            foreach (var (o, n) in _orders.GetConsumingEnumerable())
                for (int i = 0; link.Session.Run(["sh", $"{Folder}/order.sh", Folder, n, o, ""]).Connection is not null; i++)
                    Thread.Sleep(RemoteLink.Pace[Math.Min(i, RemoteLink.Pace.Count - 1)]);
        });
    }

    // ── following ────────────────────────────────────────────────────────────────────────────

    /// <summary>A connection silent for this long is gone: the host says something every two seconds.</summary>
    internal static TimeSpan Silence { get; set; } = TimeSpan.FromSeconds(45);

    private sealed record Frame(char Kind, string Text, int File = 0, byte[]? Bytes = null);

    private RemoteStepResult Follow(RemoteStep step, RemoteStepWatch watch, CancellationToken ct)
    {
        string[] names = ["steps/" + step.Name + "/out", .. watch.Files.Select(f => "files/" + f.Remote)];
        var offsets = new long[names.Length];
        foreach (var (_, local) in watch.Files) { Directory.CreateDirectory(Path.GetDirectoryName(local)!); File.WriteAllBytes(local, []); }
        var partial = new MemoryStream();
        bool started = false;
        int waiting = -1;
        bool killed = false;
        (DateTimeOffset From, DateTimeOffset To)? away = null;

        void Text(byte[] bytes)
        {
            int at = 0;
            while (at < bytes.Length)
            {
                int end = Array.IndexOf(bytes, (byte)'\n', at);
                if (end < 0) { partial.Write(bytes, at, bytes.Length - at); return; }
                partial.Write(bytes, at, end - at);
                string line = Encoding.UTF8.GetString(partial.GetBuffer(), 0, (int)partial.Length).TrimEnd('\r');
                partial.SetLength(0);
                at = end + 1;
                Say(line);
            }
        }
        void Say(string line)
        {
            if (killed) return;
            try { watch.OnLine?.Invoke(line); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // Its reader has what it wanted: the step ends, the run does not.
                killed = true;
                Post("kill " + step.Name);
            }
        }

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var args = new List<string> { "sh", Folder + "/follow.sh", Folder, step.Name };
            for (int i = 0; i < names.Length; i++) { args.Add(names[i]); args.Add(offsets[i].ToString(CultureInfo.InvariantCulture)); }
            var command = link.Session.Stream(args);
            SshFailure? failure = null;
            RemoteStepResult? ended = null;
            bool lost = false;
            using (var p = Start(command, out failure))
            {
                if (p is not null)
                {
                    using var stop = ct.Register(() => SshSession.Kill(p));
                    using var frames = new BlockingCollection<Frame>(64);
                    using var done = new CancellationTokenSource();
                    var errors = p.StandardError.ReadToEndAsync(CancellationToken.None);
                    bool reached = false;
                    var reader = Task.Run(() =>
                    {
                        try
                        {
                            var s = new BufferedStream(p.StandardOutput.BaseStream, 1 << 16);
                            if (!RemoteCommand.Skip(s, command.Marker)) return;
                            reached = true;
                            while (Next(s) is { } f) frames.Add(f, done.Token);
                        }
                        catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException or InvalidOperationException) { }
                        finally { try { frames.CompleteAdding(); } catch (ObjectDisposedException) { } }
                    }, CancellationToken.None);
                    var heard = DateTimeOffset.Now;
                    var looked = heard;
                    while (ended is null && !lost)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (frames.TryTake(out var frame, 100))
                        {
                            heard = DateTimeOffset.Now;
                            if (link.AwaySince is { } since) away = (since, DateTimeOffset.Now);
                            link.Heard();
                            switch (frame.Kind)
                            {
                                case 'D' when frame.File == 1: Text(frame.Bytes!); offsets[0] += frame.Bytes!.Length; break;
                                case 'D':
                                    using (var to = new FileStream(watch.Files[frame.File - 2].Local, FileMode.Append, FileAccess.Write, FileShare.ReadWrite)) to.Write(frame.Bytes!);
                                    offsets[frame.File - 1] += frame.Bytes!.Length;
                                    break;
                                case 'H':
                                    string[] h = frame.Text.Split(' ', 4);
                                    string state = h.Length > 2 ? h[2] : "";
                                    if (state == "waiting")
                                    {
                                        int ahead = int.TryParse(h.Length > 3 ? h[3] : "", out int a) ? a : 0;
                                        if (ahead != waiting) watch.OnWaiting?.Invoke(waiting = ahead);
                                    }
                                    else if (state == "running")
                                    {
                                        if (!started) { started = true; watch.OnStarted?.Invoke(); }
                                        if (long.TryParse(h[1], out long used) && used > 0) watch.OnUsed?.Invoke(used * 1024);
                                    }
                                    break;
                                case 'X': ended = ReadExit(frame.Text); break;
                                case 'L': lost = true; break;
                                case 'G': ended = new(-1, "gone", 0, 0, null, ""); break;
                            }
                        }
                        else if (frames.IsCompleted) break;
                        try { watch.OnTick?.Invoke(); }
                        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { if (!killed) { killed = true; Post("kill " + step.Name); } }
                        var now = DateTimeOffset.Now;
                        if (now - heard > Silence || now - looked > RemoteLink.Slept) break;
                        looked = now;
                    }
                    done.Cancel();
                    SshSession.Kill(p);
                    try { reader.Wait(TimeSpan.FromSeconds(5)); errors.Wait(TimeSpan.FromSeconds(5)); } catch (AggregateException) { }
                    if (ended is null && !lost)
                        failure = reached ? SshFailure.LostTo(link.Session.Host)
                                          : SshFailure.Read(link.Session.Host, errors.IsCompletedSuccessfully ? errors.Result : "");
                }
            }
            if (ended is not null)
            {
                if (partial.Length > 0) { Say(Encoding.UTF8.GetString(partial.ToArray())); partial.SetLength(0); }
                if (away is { } a && ended.ByItself && ended.EndedAt is { } at && at > a.From && at < a.To && ended.ExitCode == 0)
                    link.Notes?.Invoke(new(false, $"{step.Label} finished at {at:HH:mm}, while {link.Host} was out of reach."));
                return ended with { Cancelled = killed };
            }
            if (lost)
            {
                var there = Look(ct);
                var mine = there.Steps.FirstOrDefault(s => s.Name == step.Name);
                if (mine?.Result is not null) continue;             // it ended in the same moment
                return new(-1, !there.Exists ? "gone" : there.SameBoot ? "gone" : "restart", 0, 0, null, "");
            }
            link.Away(failure ?? SshFailure.LostTo(link.Session.Host), ct);
        }
    }

    private static Process? Start(LinuxCommand command, out SshFailure? failure)
    {
        failure = null;
        try
        {
            var p = Process.Start(command.Start);
            p?.StandardInput.Close();
            return p;
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or IOException)
        {
            failure = new(SshTrouble.NoProgram, $"The ssh program could not be started ({e.Message}).");
            return null;
        }
    }

    private static Frame? Next(Stream s)
    {
        var line = new StringBuilder();
        int b;
        while ((b = s.ReadByte()) >= 0 && b != '\n') line.Append((char)b);
        if (b < 0) return null;
        string text = line.ToString();
        if (text.Length == 0) return new('-', "");
        string rest = text.Length > 2 ? text[2..] : "";
        if (text[0] != 'D') return new(text[0], rest);
        string[] f = rest.Split(' ');
        var bytes = new byte[int.Parse(f[1], CultureInfo.InvariantCulture)];
        s.ReadExactly(bytes);
        return new('D', rest, int.Parse(f[0], CultureInfo.InvariantCulture), bytes);
    }

    // ── bringing files back ──────────────────────────────────────────────────────────────────

    /// <summary>Every file under <paramref name="names"/> in <paramref name="folder"/> of the run's files, by its path there and its size.</summary>
    public IReadOnlyList<(string Relative, long Length)> List(string folder, IReadOnlyList<string> names, CancellationToken ct, string? newerThan = null)
    {
        var run = link.Ask(c => link.Session.Run(
            ["sh", "-c", "n=$1; shift; if [ -n \"$n\" ]; then find \"$@\" -type f -newer \"$n\" 2>/dev/null; else find \"$@\" -type f 2>/dev/null; fi | while IFS= read -r f; do printf '%s %s\\n' $(wc -c < \"$f\") \"$f\"; done", "list", newerThan ?? "", .. names],
            cwd: At(folder), timeout: TimeSpan.FromMinutes(10), ct: c), ct);
        return [.. run.Text.Split('\n').Select(l => l.Split(' ', 2)).Where(f => f.Length == 2)
                       .Select(f => (f[1], long.TryParse(f[0], out long n) ? n : -1)).Where(f => f.Item2 >= 0 && Inside(f.Item1))];
    }

    /// <summary>Whether a name the host gave stays below the folder it is put in, whichever separator either computer writes.</summary>
    internal static bool Inside(string name) => !Path.IsPathRooted(name) && !RemoteHost.Rooted(name) && !name.Split('/', '\\').Contains("..");

    private string At(string folder) => folder.Length == 0 ? FilesFolder : FilesFolder + "/" + folder;

    /// <summary>
    /// Brings <paramref name="files"/> of <paramref name="folder"/> into <paramref name="to"/>, each under its own name there, checked one by one against the
    /// listing. A connection lost on the way starts the copy again; null, or why the files could not be had.
    /// </summary>
    public string? Bring(string folder, IReadOnlyList<(string Relative, long Length)> files, string to, RunControl? control, string label, CancellationToken ct)
    {
        if (files.Count == 0) return null;
        var names = files.Select(f => f.Relative).ToList();
        string list = string.Concat(names.Select(n => n + "\n"));
        for (int tries = 0; ; )
        {
            var progress = new CopyProgress(control, files.Sum(f => f.Length));
            control?.BeginStage(label, progress.TotalMb, "MB");
            string? why = TarStream.Receive(link.Session.Stream(["tar", "-cf", "-", "-T", "-"], At(folder)), to, names, progress, ct,
                                            s => s.Write(Encoding.UTF8.GetBytes(list)))
                          ?? TarStream.Mismatch(to, files);
            if (why is null) { progress.Finish(); return null; }
            // Whether it was the connection is asked of the host itself: if it answers, the copy had its own trouble.
            var ask = link.Session.Run(["true"], ct: ct);
            if (ask.Connection is { } failure) { link.Away(failure, ct); continue; }
            link.Heard();
            if (++tries >= 3) return why;
        }
    }

    // ── ending ───────────────────────────────────────────────────────────────────────────────

    /// <summary>Stops whatever of the run is going and deletes its folder. The connection's failure when the host is out of reach.</summary>
    public SshFailure? TryRemove(CancellationToken ct = default) => link.Session.Script("lost.sh", [Folder], ct).Connection;

    private void Remove(CancellationToken ct) => link.Ask(c => link.Session.Script("lost.sh", [Folder], c), ct);
}
