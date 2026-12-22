using CircuitRF.Design.Remote.Hosted;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using CircuitRF.Engine.Em3d;

namespace CircuitRF.Design.Remote;

/// <summary>
/// One remote host, as circuitRF asks things of it (brief-em3d-145 R-em3d145-1). Every question is one <c>ssh</c>, which is why
/// the questions come in batches and why what a host says about itself is kept. A connection the user's own SSH configuration
/// keeps open is used like any other.
/// </summary>
public sealed class SshSession(RemoteHost host) : ILinuxSession
{
    /// <summary>How long one short question may take, its connection included.</summary>
    public static readonly TimeSpan ExecTimeout = TimeSpan.FromSeconds(60);

    private readonly Lock _gate = new();
    private readonly HashSet<string> _there = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _texts = new(StringComparer.Ordinal);
    private Dictionary<string, string>? _login;
    private HostStatus? _status;

    public RemoteHost Host => host;

    /// <summary>What a Windows host said of its solvers.</summary>
    internal System.Collections.Concurrent.ConcurrentDictionary<string, string> Answers { get; } = new(StringComparer.Ordinal);

    public string Name => host.Display;
    public string Where => "on " + host.Display;
    public string CacheKey => "ssh:" + host.Destination;

    // ── commands ─────────────────────────────────────────────────────────────────────────────

    LinuxOutput ILinuxSession.Exec(IReadOnlyList<string> argv, string? cwd, TimeSpan? timeout) => Run(argv, cwd, timeout);

    public LinuxCommand Stream(IReadOnlyList<string> argv, string? cwd = null)
    {
        string marker = RemoteCommand.NewMarker();
        var psi = new ProcessStartInfo(SshProgram.Find() ?? "ssh")
        {
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            UseShellExecute = false, CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (string a in RemoteCommand.SshArguments(host, HostedLine.Is(host) ? HostedLine.For(marker, cwd, argv) : RemoteCommand.Line(marker, cwd, argv))) psi.ArgumentList.Add(a);
        return new(psi, marker);
    }

    /// <summary>Runs <paramref name="argv"/> on the host and waits for it.</summary>
    /// <param name="input">Writes the command's standard input; none: it reads an empty one.</param>
    public SshOutput Run(IReadOnlyList<string> argv, string? cwd = null, TimeSpan? timeout = null, Action<Stream>? input = null,
                         CancellationToken ct = default)
    {
        bool known = HostedLine.Is(host);
        var run = Once(argv, cwd, timeout, input, ct);
        // Its shell knew no sh: asked again in the words of a Windows host, as it is from now on.
        if (known || run.Connection is not { Trouble: SshTrouble.Windows }) return run;
        HostedLine.Found(host);
        return Once(argv, cwd, timeout, input, ct);
    }

    private SshOutput Once(IReadOnlyList<string> argv, string? cwd, TimeSpan? timeout, Action<Stream>? input, CancellationToken ct)
    {
        if (SshProgram.Find() is null) return new(-1, [], [], SshFailure.NoProgram);
        var command = Stream(argv, cwd);
        Process? p;
        try { p = Process.Start(command.Start); }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException)
        {
            return new(-1, [], [], new(SshTrouble.NoProgram, $"The ssh program could not be started ({e.Message})."));
        }
        if (p is null) return new(-1, [], [], SshFailure.NoProgram);
        using (p)
        {
            var limit = timeout ?? ExecTimeout;
            using var over = new CancellationTokenSource(limit);
            using var both = CancellationTokenSource.CreateLinkedTokenSource(ct, over.Token);
            using var stop = both.Token.Register(() => Kill(p));
            var o = new MemoryStream();
            var e = new MemoryStream();
            // The command's input is written once the command has printed its marker. Until then the account's own startup files are
            // running, and one that reads its standard input takes the start of what was meant for the command: a cut archive.
            using var begun = new ManualResetEventSlim(input is null);
            var copyOut = CopyOut(p.StandardOutput.BaseStream, o, command.Marker, begun);
            var copyErr = p.StandardError.BaseStream.CopyToAsync(e, CancellationToken.None);
            try
            {
                if (input is not null) WaitHandle.WaitAny([begun.WaitHandle, both.Token.WaitHandle]);
                input?.Invoke(p.StandardInput.BaseStream);
                p.StandardInput.Close();
            }
            // The other end went away while it was being written to: its exit says why.
            catch (IOException) { try { p.StandardInput.Dispose(); } catch (IOException) { } }
            catch { Kill(p); throw; }
            p.WaitForExit();
            // A connection the user's configuration keeps open may hold the streams after ssh itself has ended.
            try { Task.WaitAll([copyOut, copyErr], TimeSpan.FromSeconds(5)); }
            catch (AggregateException) { }
            ct.ThrowIfCancellationRequested();
            byte[] outBytes = Taken(o), errBytes = Taken(e);
            if (over.IsCancellationRequested)
                return new(-1, [], [], new(SshTrouble.NotAnswering, $"{host.Display} did not answer within {limit.TotalSeconds:0} s."));
            return Read(p.ExitCode, outBytes, errBytes, command.Marker!);
        }

        static byte[] Taken(MemoryStream m) { try { lock (m) return m.ToArray(); } catch (ObjectDisposedException) { return []; } }
    }

    /// <summary>Copies a command's output into <paramref name="to"/>, and sets <paramref name="begun"/> once its marker is there, or once
    /// the output has ended without it.</summary>
    internal static async Task CopyOut(Stream from, MemoryStream to, string? marker, ManualResetEventSlim begun)
    {
        var buffer = new byte[81920];
        try
        {
            int n;
            while ((n = await from.ReadAsync(buffer).ConfigureAwait(false)) > 0)
            {
                lock (to)
                {
                    to.Write(buffer, 0, n);
                    if (!begun.IsSet && (marker is null || RemoteCommand.After(to.GetBuffer().AsSpan(0, (int)to.Length), marker) >= 0)) begun.Set();
                }
            }
        }
        catch (Exception x) when (x is IOException or ObjectDisposedException) { }
        finally { try { begun.Set(); } catch (ObjectDisposedException) { } }
    }

    /// <summary>What an ended <c>ssh</c> means: the command's own output after the marker, or why the connection failed.</summary>
    internal SshOutput Read(int exit, byte[] stdout, byte[] stderr, string marker)
    {
        int at = RemoteCommand.After(stdout, marker), errAt = RemoteCommand.After(stderr, marker);
        if (at < 0)
        {
            string said = Encoding.UTF8.GetString(stderr) + (exit == 255 ? "" : "\n" + Encoding.UTF8.GetString(stdout));
            return new(exit, [], [], exit == 255 ? SshFailure.Read(host, said) : SshFailure.NoCommands(host, said));
        }
        byte[] text = stdout[at..], words = errAt < 0 ? stderr : stderr[errAt..];
        return new(exit, text, words, exit == 255 ? SshFailure.LostTo(host) : null);
    }

    internal static void Kill(Process p)
    {
        try { if (!p.HasExited) p.Kill(entireProcessTree: true); }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception or NotSupportedException) { }
    }

    /// <summary>Runs one of circuitRF's own scripts with nothing staged: its text goes in on standard input.</summary>
    public SshOutput Script(string name, IReadOnlyList<string>? arguments = null, CancellationToken ct = default)
    {
        if (HostedLine.Is(host)) return Run(["sh", name, .. arguments ?? []], ct: ct);
        byte[] text = Encoding.UTF8.GetBytes(RemoteScripts.Standalone(name));
        var run = Once(["sh", "-s", "--", .. arguments ?? []], null, null, s => s.Write(text), ct);
        if (run.Connection is not { Trouble: SshTrouble.Windows }) return run;
        HostedLine.Found(host);
        return Script(name, arguments, ct);
    }

    // ── what the host says about itself ──────────────────────────────────────────────────────

    /// <summary>The host's state now: memory, processors, limits, queue. Asked afresh each time and remembered for the rest.</summary>
    public HostStatus? Status(out SshFailure? failure, CancellationToken ct = default)
    {
        var run = Script("info.sh", ct: ct);
        failure = run.Connection;
        if (failure is not null) return null;
        var read = HostStatus.Parse(host, run.Text);
        lock (_gate) return _status = read;
    }

    private HostStatus? Known(out string? why)
    {
        why = null;
        lock (_gate) if (_status is { } s) return s;
        var read = Status(out var failure);
        why = failure?.Sentence;
        return read;
    }

    public string? Home(out string? why) => Known(out why)?.Home;

    /// <summary>What one run may use: the processors there are, or fewer when the host's own limits say so.</summary>
    public PhysicalCoreReading Cores()
        => Known(out _) is not { } s ? new(1, false, $"{host.Display} did not say how many processors it has")
         : s.Conf.Number("max_cores", 0) is >= 1 and var most && most < s.Cores.Count ? new((int)most, true, $"max_cores in {host.Display}'s limits")
         : s.Cores;

    public long? MemoryBytes() => Known(out _)?.MemoryBytes;

    // ── files ────────────────────────────────────────────────────────────────────────────────

    public IReadOnlySet<string> Existing(IReadOnlyList<string> paths)
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        var ask = new List<string>();
        lock (_gate) foreach (string p in paths) { if (_there.Contains(p)) found.Add(p); else ask.Add(p); }
        if (ask.Count == 0) return found;
        var run = Run(["sh", "-c", "for p do if [ -e \"$p\" ]; then printf '%s\\n' \"$p\"; fi; done", "exists", .. ask]);
        foreach (string line in run.Text.Split('\n').Where(l => l.Length > 0)) found.Add(line);
        // Only a yes is kept: what is missing may be installed a minute later.
        lock (_gate) _there.UnionWith(found);
        return found;
    }

    public IReadOnlyList<string> Directories(IReadOnlyList<string> paths)
        => [.. Run(["sh", "-c", "for d do for e in \"$d\"/*/; do if [ -d \"$e\" ]; then printf '%s\\n' \"${e%/}\"; fi; done; done", "folders", .. paths])
               .Text.Split('\n').Where(l => l.Length > 0)];

    public IReadOnlyDictionary<string, string> ReadTexts(IReadOnlyList<string> paths)
    {
        var read = new Dictionary<string, string>(StringComparer.Ordinal);
        var ask = new List<string>();
        lock (_gate) foreach (string p in paths) { if (_texts.TryGetValue(p, out string? t)) read[p] = t; else ask.Add(p); }
        if (ask.Count == 0) return read;
        var run = Run(["sh", "-c", "for p do if [ -f \"$p\" ] && [ -r \"$p\" ]; then printf '%s %s\\n' $(wc -c < \"$p\") \"$p\"; cat \"$p\"; fi; done", "texts", .. ask]);
        foreach (var (path, bytes) in Framed(run.Stdout)) read[path] = Encoding.UTF8.GetString(bytes);
        lock (_gate) foreach (string p in ask) if (read.TryGetValue(p, out string? t)) _texts[p] = t;
        return read;
    }

    /// <summary><c>size name</c> and then that many bytes, over and over.</summary>
    private static IEnumerable<(string Name, byte[] Bytes)> Framed(byte[] all)
    {
        int at = 0;
        while (at < all.Length)
        {
            int end = Array.IndexOf(all, (byte)'\n', at);
            if (end < 0) yield break;
            string head = Encoding.UTF8.GetString(all, at, end - at);
            int space = head.IndexOf(' ');
            if (space < 0 || !int.TryParse(head[..space], out int size) || end + 1 + size > all.Length) yield break;
            yield return (head[(space + 1)..], all[(end + 1)..(end + 1 + size)]);
            at = end + 1 + size;
        }
    }

    public string? WriteText(string path, string text)
    {
        byte[] bytes = new UTF8Encoding(false).GetBytes(text);
        var run = Run(["sh", "-c", "umask 077; mkdir -p \"${1%/*}\" && cat > \"$1.new\" && mv -f \"$1.new\" \"$1\"", "write-text", path], input: s => s.Write(bytes));
        lock (_gate) { _texts.Remove(path); if (run.Ok) _there.Add(path); }
        return run.Ok ? null : run.Failure ?? run.Message;
    }

    public LinuxOutput RemoveTree(string path)
    {
        if (!path.StartsWith('/') || path.TrimEnd('/').Count(c => c == '/') < 2)
            throw new ArgumentException($"refusing to remove '{path}': not a path circuitRF made.", nameof(path));
        lock (_gate) _there.RemoveWhere(p => p.StartsWith(path, StringComparison.Ordinal));
        return Run(["rm", "-rf", "--", path]);
    }

    // ── a login shell's view ─────────────────────────────────────────────────────────────────

    public string? OnLoginPath(string command)
    {
        var candidates = (LoginVariable("PATH") ?? "").Split(':').Where(d => d.StartsWith('/')).Distinct()
                                                      .Select(d => d.TrimEnd('/') + "/" + command).ToList();
        var there = candidates.Count == 0 ? (IReadOnlySet<string>)new HashSet<string>() : Existing(candidates);
        return candidates.FirstOrDefault(there.Contains);
    }

    /// <summary>The environment of a login shell, asked once: that is the only shell that reads the profile files a user's own
    /// <c>PATH</c> additions live in. What the profile prints is cut off by a marker of its own.</summary>
    public string? LoginVariable(string name)
    {
        Dictionary<string, string>? login;
        lock (_gate) login = _login;
        if (login is null)
        {
            string marker = RemoteCommand.NewMarker();
            var run = Run(["sh", "-c",
                "case \"$SHELL\" in */bash|*/zsh|*/ksh) s=$SHELL ;; *) s=bash; command -v bash >/dev/null 2>&1 || s=sh ;; esac; exec \"$s\" -lc \"$1\" \"$2\"",
                "sh", "printf \"\\n%s\\n\" \"$0\"; env", marker]);
            login = new(StringComparer.Ordinal);
            int at = RemoteCommand.After(run.Stdout, marker);
            if (at >= 0)
                foreach (string line in Encoding.UTF8.GetString(run.Stdout[at..]).Split('\n'))
                    if (line.IndexOf('=') is > 0 and var i) login.TryAdd(line[..i], line[(i + 1)..]);
            if (run.Failure is null) lock (_gate) _login = login;
        }
        return login.TryGetValue(name, out string? value) && value.Length > 0 ? value : null;
    }
}
