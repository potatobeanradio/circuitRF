// Holds one run on a Windows host, with or without a connection to it: supervisor.sh, in the same files and by the same orders, which are
// described there. It ends by itself when nobody has connected for unattended_days, and takes the folder away keep_results_days after the run.

using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace CircuitRF.Design.Remote.Hosted;

internal sealed class HostedSupervisor(string job)
{
    private FileStream? _alive, _ticketLock;
    private string _queue = "", _kind = "", _what = "";
    private long _memory, _seconds, _size, _used, _peak, _left, _started, _finished, _asked, _linuxKb;
    private Task<long> _linux = Task.FromResult(0L);
    private int _cores, _done;
    private int? _number;
    private readonly List<string> _want = [];
    private bool _stop, _kill, _end, _later;
    private string? _current, _folder;
    private StreamWriter? _input;

    private string At(string name) => job + "/" + name;
    private static long Now => HostedSystem.Now;
    private void State(string state) => HostedFiles.Put(At("state"), state);
    private static long Long(string text) => long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long v) ? v : 0;

    public static int Run(string job) => new HostedSupervisor(job).Run();

    private int Run()
    {
        if (!File.Exists(At("job.conf"))) return 64;
        // Whoever asks whether a supervisor is there holds the file for that moment, so one refusal is not yet another supervisor.
        for (int i = 0; (_alive = HostedFiles.Hold(At("alive"))) is null; i++)
            if (i == 20) return 0;        // another supervisor already holds this run
            else Thread.Sleep(50);
        HostedFiles.Put(At("boot"), HostedSystem.Boot());
        using (var me = Process.GetCurrentProcess()) HostedFiles.Put(At("pid"), HostedSystem.Named(me));
        var facts = HostedCommands.Facts(At("job.conf"));
        string F(string k) => facts.GetValueOrDefault(k, "");
        (_kind, _what, _memory, _cores, _seconds, _size) = (F("kind"), F("what"), Long(F("mem_kb")), (int)Long(F("cores")), Long(F("secs")), Long(F("size")));
        if (!File.Exists(At("orders"))) File.WriteAllText(At("orders"), "");
        if (!File.Exists(At("contact"))) HostedFiles.Put(At("contact"), Now.ToString(CultureInfo.InvariantCulture));
        Directory.CreateDirectory(HostedQueue.Own);
        Sweep();
        State("idle");
        bool first = false;
        while (true)
        {
            if (!File.Exists(At("job.conf"))) { Drop(); return 0; }        // its folder was removed
            ReadOrders();
            if (_stop) break;
            if (_want.Count > 0)
            {
                if (_number is null)
                {
                    if (!WaitTurn(first)) break;
                    first = true;
                    if (_want.Count == 0) continue;
                }
                string step = _want[0];
                _want.RemoveAt(0);
                _left = 0;
                Step(step);
                if (_stop) break;
                State("idle");
                continue;
            }
            if (_end) break;
            long contact = Contact;
            if (_number is not null)
            {
                // The queue moves on once a step is done, and never waits for anybody to collect: see supervisor.sh.
                if (Now - _finished >= Hold || _finished - contact > 5) { Drop(); State("parked"); }
                Thread.Sleep(250);
            }
            else Thread.Sleep(1000);
            if (_finished == 0) _finished = contact;
            if (PastKeeping(Math.Max(contact, _finished))) { Drop(); return Away(); }
        }
        Drop();
        State(_stop ? "stopped" : "ended");
        HostedFiles.Put(At("finished"), Now.ToString(CultureInfo.InvariantCulture));
        while (File.Exists(At("job.conf")))
        {
            if (PastKeeping(Long(HostedFiles.Read(At("finished"))))) return Away();
            if (HostedQueue.Conf().Number("keep_results_days", 7) == 0) return 0;
            Thread.Sleep(TimeSpan.FromSeconds(5));
        }
        return 0;
    }

    private static long Hold => long.TryParse(Environment.GetEnvironmentVariable("CIRCUITRF_HOLD_SECONDS"), out long v) ? v : 10;
    private long Contact => Long(HostedFiles.Read(At("contact")));
    private static bool PastKeeping(long since) => HostedQueue.Conf().Number("keep_results_days", 7) is > 0 and var days && Now - since > days * 86400;

    private int Away()
    {
        _alive?.Dispose();
        if (HostedCommands.Ours(job)) HostedFiles.Remove(job);
        return 0;
    }

    /// <summary>Folders whose supervisor ended with the machine are past keeping when their own time is.</summary>
    private void Sweep()
    {
        foreach (string d in Directory.GetDirectories(Path.GetDirectoryName(job)!).Select(HostedSystem.Slashed))
            if (d != job && HostedCommands.Ours(d) && !HostedFiles.Held(d + "/alive")
                && PastKeeping(Long(HostedFiles.Read(d + "/finished") is { Length: > 0 } f ? f : HostedFiles.Read(d + "/contact"))))
                HostedFiles.Remove(d);
    }

    // ── orders ───────────────────────────────────────────────────────────────────────────────

    private void ReadOrders()
    {
        string[] lines = HostedCommands.Lines(At("orders"));
        for (; _done < lines.Length; _done++)
        {
            string line = lines[_done], rest = line[(line.IndexOf(' ') + 1)..];
            switch (line.Split(' ')[0])
            {
                case "step": _want.Remove(rest); _want.Add(rest); break;
                case "say":
                    try { _input?.Write(rest + "\n"); _input?.Flush(); }
                    catch (IOException) { }         // the program has ended, or reads no more
                    break;
                case "abort": if (_folder is not null && _current == rest) File.WriteAllText(_folder + "/ABORT", ""); break;
                case "kill":
                    if (_current == rest) _kill = true;
                    else { _want.Remove(rest); HostedFiles.Remove(At($"steps/{rest}/ordered")); }
                    break;
                case "later": _later = true; break;
                case "left": _left = Long(rest.Split('.')[0]) is > 0 and var l ? Now + l : 0; if (_started != 0) Ticket(); break;
                case "need" when rest.Split(' ') is [var m, var c, var s, var size, ..]:
                    (_memory, _cores, _seconds, _size) = (Long(m), (int)Long(c), Long(s), Long(size));
                    if (_number is not null) Ticket();
                    break;
                case "end": _end = true; break;
                case "stop": _stop = true; break;
            }
        }
    }

    // ── the queue ────────────────────────────────────────────────────────────────────────────

    private HostedTicket Mine => new(_number!.Value, _started != 0 ? "running" : "waiting", _memory, _used, _cores, _seconds, _started, _left, _kind.Length > 0 ? _kind : "-", true);
    private void Ticket() { if (_number is { } n) HostedFiles.Put($"{_queue}/{n}.ticket", Mine.Line); }

    private void Take(bool first) => HostedQueue.Locked(folder =>
    {
        _queue = folder;
        var taken = Directory.GetFiles(folder, "*.ticket").Select(f => int.TryParse(Path.GetFileNameWithoutExtension(f), out int n) ? n : 1000000000).Append(1000000000).ToList();
        _number = first ? taken.Min() - 1 : taken.Max() + 1;
        _ticketLock = HostedFiles.Hold($"{folder}/{_number}.lock");
        File.WriteAllText($"{HostedQueue.Own}/mine-{_number}", "");
        Ticket();
        return 0;
    });

    private void Drop()
    {
        if (_number is not { } n) return;
        _ticketLock?.Dispose();
        foreach (string f in new[] { $"{_queue}/{n}.ticket", $"{_queue}/{n}.lock", $"{HostedQueue.Own}/mine-{n}" }) HostedFiles.Remove(f);
        (_number, _started, _ticketLock) = (null, 0, null);
    }

    /// <summary>True with a place; false when the run is over.</summary>
    private bool WaitTurn(bool first)
    {
        Take(first);
        for (int said = -1; ; Thread.Sleep(1000))
        {
            ReadOrders();
            if (_stop || _end && _want.Count == 0) { Drop(); return false; }
            if (_later) { _later = false; Drop(); Take(false); }
            int ahead = 0;
            bool mine = HostedQueue.Locked(folder =>
            {
                var (total, available) = HostedSystem.Memory();
                if (!HostedQueue.MayStart(Mine, HostedQueue.Tickets(folder), HostedQueue.Conf(), total, available, out ahead)) return false;
                _started = Now;
                Ticket();
                return true;
            });
            if (mine) return true;
            if (said != ahead) { said = ahead; State($"waiting {ahead}"); }
        }
    }

    // ── one step ─────────────────────────────────────────────────────────────────────────────

    private void Step(string name)
    {
        string s = At("steps/" + name);
        HostedCall? call = null;
        try { call = JsonSerializer.Deserialize<HostedCall>(HostedFiles.Read(s + "/cmd.json")); }
        catch (JsonException) { }
        if (call is null) return;
        string cwd = HostedFiles.Read(s + "/cwd") is { Length: > 0 } w ? w : ".";
        (_current, _folder) = (name, At(cwd));
        Directory.CreateDirectory(_folder);
        foreach (string old in new[] { "/exit", "/code", "/group" }) HostedFiles.Remove(s + old);
        HostedFiles.Remove(_folder + "/ABORT");
        long began = Now, ticks = 0;
        (_kill, _peak, _used, _linux, _linuxKb, _asked) = (false, 0, 0, Task.FromResult(0L), 0, began);
        var (total, _) = HostedSystem.Memory();
        long floor = Math.Clamp(total / 50, 131072, 1953125);
        string why = "-", detail = "";
        int code;
        using var output = new FileStream(s + "/out", FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
        Process p;
        try { p = Start(call, _folder, HostedSubsystem.Folder(s)); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            output.Write(System.Text.Encoding.UTF8.GetBytes($"The program did not start: {e.Message}\n"));
            Finish(s, began, 127, "-", "");
            _want.Clear();
            return;
        }
        using (p)
        {
            Task Copy(Stream from) => Task.Run(() =>
            {
                var buffer = new byte[1 << 16];
                for (int n; (n = from.Read(buffer)) > 0;) lock (output) { output.Write(buffer, 0, n); output.Flush(); }
            });
            var said = Task.WhenAll(Copy(p.StandardOutput.BaseStream), Copy(p.StandardError.BaseStream));
            (_input = p.StandardInput).NewLine = "\n";
            HostedFiles.Put(s + "/group", HostedSystem.Named(p));
            State("running " + name);
            HostedSystem.StayAwake(true);
            while (!p.WaitForExit(500))
            {
                ReadOrders();
                ticks++;
                if (_stop) why = "stop";
                else if (_kill) why = "kill";
                else if (ticks % 2 == 0) (why, detail) = Over(p, s, floor, began);
                if (ticks % 10 == 0) Ticket();
                if (why == "-") continue;
                HostedSystem.Stop(p);
                p.WaitForExit(10_000);
                break;
            }
            HostedSystem.StayAwake(false);
            // However it ended: what it had going in the Linux subsystem does not end with it.
            HostedSubsystem.Stop(s);
            // A program it left behind may hold the streams open after it.
            said.Wait(TimeSpan.FromSeconds(5));
            code = p.HasExited ? p.ExitCode : -1;
            _input = null;
        }
        Finish(s, began, code, why, detail);
        (_used, _folder, _kill, _current) = (0, null, false, null);
        // A step that failed, or was stopped, leaves nothing for the ones after it.
        if (why != "kill" && (why != "-" || code != 0))
        {
            foreach (string other in _want) HostedFiles.Remove(At($"steps/{other}/ordered"));
            _want.Clear();
        }
        if (why == "unattended") _stop = true;
        // One line for each finished job: what it was, how big, what it took. No name and no path.
        if (why == "-" && code == 0 && File.Exists(s + "/counts"))
            HostedFiles.Append(HostedQueue.Own + "/history", string.Create(CultureInfo.InvariantCulture, $"{_finished} {_what} {_size} {_cores} {_peak} {_finished - began}\n"));
    }

    private void Finish(string s, long began, int code, string why, string detail)
    {
        _finished = Now;
        HostedFiles.Put(At("finished"), _finished.ToString(CultureInfo.InvariantCulture));
        HostedFiles.Put(s + "/code", code.ToString(CultureInfo.InvariantCulture));
        HostedFiles.Put(s + "/exit", string.Create(CultureInfo.InvariantCulture, $"{code} {why} {_peak} {_finished - began} {_finished} {detail}"));
    }

    /// <summary>What ends a running step: the memory, the disk, or nobody asking after it.</summary>
    private (string Why, string Detail) Over(Process p, string step, long floor, long began)
    {
        // The Linux subsystem is asked through a program of its own, so not at every look, and nothing waits for the answer.
        if (_linux.IsCompletedSuccessfully) _linuxKb = _linux.Result;
        if (_linux.IsCompleted && Now - _asked >= 5) (_linux, _asked) = (Task.Run(() => HostedSubsystem.UsedKb(step)), Now);
        _used = HostedSystem.UsedKb(p) + _linuxKb;
        _peak = Math.Max(_peak, _used);
        HostedFiles.Put(At("used"), _used.ToString(CultureInfo.InvariantCulture));
        long available = HostedSystem.Memory().Available;
        if (available < floor) return ("memory", $"{available} {floor}");
        var conf = HostedQueue.Conf();
        if (HostedQueue.Most(conf) is { } most && _used > most) return ("memory", $"{_used} {most}");
        var (size, free) = HostedCommands.Disk(job);
        if (size > 0 && Math.Min(size / 20, 9765625) is var least && free < least) return ("disk", $"{free} {least}");
        return conf.Number("unattended_days", 3) is > 0 and var days && Now - Math.Max(Contact, began) > days * 86400 ? ("unattended", "") : ("-", "");
    }

    private static Process Start(HostedCall call, string folder, string subsystem)
    {
        var argv = HostedCall.Named(call.Argv);
        bool own = HostedCommands.Knows(argv[0]);
        var psi = new ProcessStartInfo(own ? HostedSystem.Self : argv[0])
        {
            WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        if (own) { foreach (string a in new[] { "remote", HostedCall.Noun, new HostedCall("", "", argv).Pack() }) psi.ArgumentList.Add(a); }
        else foreach (string a in argv.Skip(1)) psi.ArgumentList.Add(a);
        foreach (string name in call.Clear ?? [])
            foreach (string k in psi.Environment.Keys.Where(k => name.EndsWith('*') ? k.StartsWith(name[..^1], StringComparison.OrdinalIgnoreCase) : k.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList())
                psi.Environment.Remove(k);
        foreach (var (k, v) in call.Environment ?? new Dictionary<string, string>()) psi.Environment[k] = v;
        // A circuitRF refuses what is larger, once it has the mesh that says so.
        psi.Environment[Em3d.Em3dMemoryScope.HostVariable] = HostedQueue.Cap(HostedQueue.Conf(), HostedSystem.Memory().Total).ToString(CultureInfo.InvariantCulture);
        psi.Environment[HostedSubsystem.Variable] = subsystem;
        return Process.Start(psi)!;
    }
}
