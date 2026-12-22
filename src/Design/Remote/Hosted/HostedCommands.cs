// What a Windows host is asked to do, by the names of the scripts that do it elsewhere (Scripts/*.sh says what each prints), and of the short
// commands given in place. They print bytes, not a console's text: a file goes through here unchanged.

using System.Diagnostics;
using System.Formats.Tar;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using CircuitRF.Design.Em3d;
using CircuitRF.Engine.Em3d;

namespace CircuitRF.Design.Remote.Hosted;

/// <summary>One solver as the host's own circuitRF finds it.</summary>
/// <param name="Distribution">The Linux subsystem distribution it is in. A circuitRF that does not say it cannot stop a solve there.</param>
internal sealed record HostedSolver(string Name, string? Path, string? Version, string? Companion, string? Release, string? Refusal, string? Warning, string? Distribution = null, IReadOnlyList<string>? Tried = null);

public static class HostedCommands
{
    private static readonly Stream Out = Console.OpenStandardOutput(), Error = Console.OpenStandardError(), In = Console.OpenStandardInput();
    private static readonly UTF8Encoding Utf8 = new(false);

    private static void Say(string line) => Say(Out, line);
    private static void Say(Stream to, string line) { to.Write(Utf8.GetBytes(line + "\n")); to.Flush(); }
    private static int Fail(string why, int code = 1) { Say(Error, why); return code; }

    private static readonly Dictionary<string, Func<string[], int>> All = new(StringComparer.Ordinal)
    {
        ["true"] = _ => 0, ["info"] = _ => Info(), ["check"] = _ => Check(), ["app"] = _ => App(), ["trial"] = Trial, ["stay"] = Stay,
        ["launch"] = Launch, ["supervisor"] = a => HostedSupervisor.Run(a[0]), ["follow"] = Follow, ["order"] = Order, ["peek"] = Peek, ["runs"] = Runs, ["lost"] = Lost,
        ["serve"] = Serve, ["verb"] = Verb, ["solvers"] = Solvers, ["stayer"] = Stayer,
        ["put-run"] = PutRun, ["put-files"] = PutFiles, ["put-step"] = PutStep, ["tar"] = _ => Tar(), ["list"] = List, ["mesh-look"] = MeshLook,
        ["exists"] = a => Each(a, p => { if (Path.Exists(p)) Say(p); }), ["folders"] = a => Each(a, Folders), ["texts"] = a => Each(a, Text), ["write-text"] = WriteText,
        ["kit-files"] = KitFiles, ["sum"] = Sum, ["cat"] = a => { Copy(a[0]); return 0; },
    };

    /// <summary>Whether <paramref name="name"/> is one of these, rather than a program.</summary>
    internal static bool Knows(string name) => All.ContainsKey(name);

    /// <summary><c>circuitrf remote hosted &lt;word&gt;</c>.</summary>
    public static int Run(string word)
    {
        if (HostedCall.Unpack(word) is not { Argv.Count: > 0 } call) return Fail("That is not a command of circuitRF's.", 64);
        Em3d.Wsl.WslExe.InLogin = true;
        if (call.Marker.Length > 0) { Say(Out, "\n" + call.Marker); Say(Error, "\n" + call.Marker); }
        try
        {
            if (call.Cwd.Length > 0) { if (!Directory.Exists(call.Cwd)) return 97; Directory.SetCurrentDirectory(call.Cwd); }
            if (All.TryGetValue(call.Argv[0], out var act)) return act([.. call.Argv.Skip(1)]);
            using var p = Process.Start(new ProcessStartInfo(call.Argv[0], call.Argv.Skip(1)) { UseShellExecute = false })!;
            p.WaitForExit();
            return p.ExitCode;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidDataException or IndexOutOfRangeException)
        {
            return Fail(e.Message);
        }
    }

    // ── files ────────────────────────────────────────────────────────────────────────────────

    private static int Each(string[] paths, Action<string> act) { foreach (string p in paths) act(p); return 0; }

    private static void Folders(string d)
    {
        if (Directory.Exists(d)) foreach (string e in Directory.GetDirectories(d)) Say(HostedSystem.Slashed(e));
    }

    private static void Copy(string path) { using var f = HostedFiles.Open(path); f.CopyTo(Out); Out.Flush(); }

    private static void Text(string path)
    {
        if (!File.Exists(path)) return;
        byte[] bytes = File.ReadAllBytes(path);
        Say($"{bytes.Length} {path}");
        Out.Write(bytes);
        Out.Flush();
    }

    private static int WriteText(string[] a)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(a[0])!);
        using (var f = File.Create(a[0] + ".new")) In.CopyTo(f);
        File.Move(a[0] + ".new", a[0], overwrite: true);
        return 0;
    }

    private static void Unpack(string folder)
    {
        Directory.CreateDirectory(folder);
        using var z = new GZipStream(In, CompressionMode.Decompress);
        TarFile.ExtractToDirectory(z, folder, overwriteFiles: true);
    }

    private static int PutRun(string[] a)
    {
        string job = a[0], now = HostedSystem.Now.ToString(CultureInfo.InvariantCulture);
        Directory.CreateDirectory(job);
        File.Delete(job + "/print");
        Unpack(job);
        File.WriteAllText(job + "/created", now + "\n");
        File.WriteAllText(job + "/contact", now + "\n");
        File.WriteAllText(job + "/print", a[1] + "\n");
        return 0;
    }

    private static int PutFiles(string[] a)
    {
        string to = $"{a[0]}/files/{a[1]}";
        if (!HostedFiles.Remove(to) && Directory.Exists(to)) return Fail($"{to} is in use by another program.");
        Unpack(to);
        File.WriteAllText(to + "/.print", a[2] + "\n");
        return 0;
    }

    private static int PutStep(string[] a)
    {
        string step = $"{a[0]}/{a[1]}";
        HostedFiles.Remove(step);
        Directory.CreateDirectory(step);
        Directory.CreateDirectory($"{a[0]}/{a[2]}");
        Unpack(a[0]);
        File.WriteAllText(step + "/print", a[3] + "\n");
        return 0;
    }

    /// <summary>The files named on standard input, one a line, as an archive.</summary>
    private static int Tar()
    {
        using var names = new StreamReader(In, Utf8);
        using (var tar = new TarWriter(Out, TarEntryFormat.Gnu, leaveOpen: true))
            while (names.ReadLine() is { } name)
                if (name.Length > 0)
                {
                    using var f = HostedFiles.Open(name);
                    tar.WriteEntry(new GnuTarEntry(TarEntryType.RegularFile, name) { DataStream = f });
                }
        Out.Flush();
        return 0;
    }

    private static IEnumerable<string> Under(string name)
        => File.Exists(name) ? [name] : !Directory.Exists(name) ? []
         : Directory.EnumerateFiles(name, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }).Select(HostedSystem.Slashed);

    private static int List(string[] a)
    {
        DateTime after = a[0].Length > 0 && File.Exists(a[0]) ? File.GetLastWriteTimeUtc(a[0]) : DateTime.MinValue;
        foreach (string f in a.Skip(1).SelectMany(Under))
            if (File.GetLastWriteTimeUtc(f) > after) Say($"{new FileInfo(f).Length} {f}");
        return 0;
    }

    private static int KitFiles(string[] a)
    {
        if (!Directory.Exists(a[0])) return 1;
        foreach (string f in Under(a[0]))
            if (HostedSystem.Slashed(Path.GetRelativePath(a[0], f)) is var name && !name.StartsWith(".git/", StringComparison.Ordinal)) Say($"{new FileInfo(f).Length} {name}");
        return 0;
    }

    private static int MeshLook(string[] a)
    {
        string files = a[0] + "/files";
        foreach (string f in Under(files).Where(f => f.EndsWith("/" + a[1], StringComparison.Ordinal)))
        {
            string folder = HostedSystem.Slashed(Path.GetDirectoryName(f)!), name = folder[(files.Length + 1)..];
            if (!name.StartsWith("in/", StringComparison.Ordinal) || File.Exists(folder + "/" + a[2])) Say($"{new FileInfo(f).Length} {name}");
        }
        return 0;
    }

    private static int Sum(string[] a)
    {
        if (!File.Exists(a[0])) return 1;
        byte[] bytes;
        using (var f = HostedFiles.Open(a[0])) { var m = new MemoryStream(); f.CopyTo(m); bytes = m.ToArray(); }
        Say(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)) + "\n");
        Out.Write(bytes);
        Out.Flush();
        return 0;
    }

    // ── the computer ─────────────────────────────────────────────────────────────────────────

    private static int Info() { foreach (string l in InfoLines()) Say(l); return 0; }

    /// <summary>One look at this computer, in the words of info.sh.</summary>
    internal static IEnumerable<string> InfoLines()
    {
        string arch = System.Runtime.InteropServices.RuntimeInformation.OSArchitecture == System.Runtime.InteropServices.Architecture.Arm64 ? "arm64" : "x86_64";
        yield return "home " + HostedSystem.Home;
        yield return "user " + Environment.UserName;
        yield return "system Windows " + arch;
        if (PhysicalCores.Current is { Count: > 0 } cores) yield return "physical " + cores.Count;
        yield return "logical " + Environment.ProcessorCount;
        foreach (var (who, path) in new[] { ("admin", HostedQueue.AdminConf), ("user", HostedQueue.UserConf) })
        {
            yield return $"file {who} {path}";
            foreach (string l in HostedFiles.Read(path).Split('\n').Where(l => l.Length > 0)) yield return $"{who} {l.TrimEnd('\r')}";
        }
        var conf = HostedQueue.Conf();
        var (total, available) = HostedSystem.Memory();
        yield return $"memory {total} {available} {HostedQueue.Cap(conf, total)} {HostedQueue.Reserve(conf, total)}";
        string work = HostedQueue.WorkFolder(conf);
        yield return "work " + work;
        yield return "writable " + (Writable(work) ? 1 : 0);
        var (size, free) = Disk(work);
        yield return $"disk {size} {free}";
        var (queue, shared) = HostedQueue.Folder();
        yield return $"queue {(shared ? 1 : 0)} {queue}";
        yield return "clock " + HostedSystem.Now;
        foreach (var t in HostedQueue.Locked(HostedQueue.Tickets)) yield return $"ticket {t.Number} {t.Line} {(t.Mine ? 1 : 0)}";
        foreach (string l in Lines(HostedQueue.Own + "/history").TakeLast(200)) yield return "past " + l;
    }

    private static bool Writable(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            string probe = $"{folder}/.try{Environment.ProcessId}";
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    internal static (long Size, long Free) Disk(string path)
    {
        try { var d = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))!); return (d.TotalSize / 1024, d.AvailableFreeSpace / 1024); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return (0, 0); }
    }

    private static int Check() { Say(CheckText()); return 0; }

    internal static string CheckText()
    {
        bool admin = false;
        string sshd = "unknown", keys = HostedSystem.Home + "/.ssh/authorized_keys";
        if (OperatingSystem.IsWindows())
        {
            using var me = System.Security.Principal.WindowsIdentity.GetCurrent();
            admin = new System.Security.Principal.WindowsPrincipal(me).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
            sshd = Process.GetProcessesByName("sshd").Length > 0 ? "active" : "inactive";
            // The one file Windows reads for every account that may act as administrator.
            string forAdmins = HostedSystem.Slashed(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)) + "/ssh/administrators_authorized_keys";
            if (admin && File.Exists(forAdmins)) keys = forAdmins;
        }
        int n = Lines(keys).Count(l => l.Trim() is { Length: > 0 } t && t[0] != '#');
        return $"os windows\nuid 1\n{(admin ? "admin Administrators\n" : "")}sshd {sshd}\nkeys {n}";
    }

    private static int App()
    {
        string self = HostedSystem.Self, named = HostedQueue.Conf() is var c && (c.Admin.GetValueOrDefault("circuitrf") ?? c.User.GetValueOrDefault("circuitrf")) is { Length: > 0 } n
            ? HostedQueue.Expand(n) : "";
        if (named.Length > 0 && !named.Equals(self, StringComparison.OrdinalIgnoreCase))
            Say(Version(named) is { } v ? $"app {v} {named}" : $"named {named}");
        else Say($"app {HostApp.Here} {self}");
        return 0;
    }

    private static string? Version(string program)
    {
        if (!File.Exists(program)) return null;
        var (code, text, _) = Ask(program, ["--version"]);
        return code == 0 && text.Trim().Split('\n')[^1].Trim() is { Length: > 0 } v && char.IsAsciiDigit(v[0]) ? v : null;
    }

    private static (int Code, string Out, string Error) Ask(string program, IReadOnlyList<string> arguments)
    {
        var psi = new ProcessStartInfo(program, arguments) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        psi.Environment[RemoteSettings.Hosted] = "1";
        using var p = Process.Start(psi)!;
        p.StandardInput.Close();
        var error = p.StandardError.ReadToEndAsync();
        string said = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, said, error.GetAwaiter().GetResult());
    }

    private static int Trial(string[] a)
    {
        string folder = $"{HostedQueue.Own}/trial-{Environment.ProcessId}";
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllText(folder + "/trial.cnl", "Vdc:V1 a 0 Vdc=1 V\nR:R1 a b R=100 Ohm\nR:R2 b 0 R=300 Ohm\nanalysis DC1 type=dc\n");
            var (code, said, error) = Ask(a[0], ["dc", folder + "/trial.cnl", "-o", folder + "/trial.npy"]);
            if (code != 0) return Fail(string.Join('\n', (said + error).Trim().Split('\n').TakeLast(5)));
            Copy(folder + "/trial.npy");
            return 0;
        }
        finally { HostedFiles.Remove(folder); }
    }

    private static int Stay(string[] a)
    {
        string d = a[1];
        if (a[0] == "begin")
        {
            Directory.CreateDirectory(d);
            if (HostedSystem.Detach(["stayer", d]) is { } why) return Fail(why);
            if (!Wait(100, () => File.Exists(d + "/pid") && HostedFiles.Held(d + "/alive"))) return Fail("a program could not be started");
            Say("begun");
            return 0;
        }
        bool there = HostedFiles.Held(d + "/alive");
        Say(there ? "stayed" : "ended");
        if (there) HostedSystem.Stop(d + "/pid");
        HostedFiles.Remove(d);
        return 0;
    }

    private static int Stayer(string[] a)
    {
        using var hold = HostedFiles.Hold(a[0] + "/alive");
        using (var me = Process.GetCurrentProcess()) HostedFiles.Put(a[0] + "/pid", HostedSystem.Named(me));
        Thread.Sleep(TimeSpan.FromMinutes(2));
        return 0;
    }

    private static int Solvers(string[] a)
    {
        var tool = Enum.Parse<SolverTool>(a[0]);
        var r = SolverDiscovery.For(tool).Check(a.Skip(1).Select(Enum.Parse<SolverCapability>).ToHashSet());
        Say(JsonSerializer.Serialize(new HostedSolver(r.Name, r.Installation?.Path, r.Installation?.Version, r.Installation?.Companion, r.Installation?.Release, r.Refusal, r.Warning, r.Installation?.Distribution, r.Rejected)));
        return 0;
    }

    // ── runs ─────────────────────────────────────────────────────────────────────────────────

    internal static string[] Lines(string path) => HostedFiles.Read(path) is { Length: > 0 } t ? [.. t.Split('\n').Select(l => l.TrimEnd('\r'))] : [];

    internal static Dictionary<string, string> Facts(string path)
        => Lines(path).Select(l => l.Split('=', 2)).Where(f => f.Length == 2).GroupBy(f => f[0]).ToDictionary(g => g.Key, g => g.First()[1]);

    /// <summary>Whether a folder is one circuitRF made for a run, which is asked before anything is deleted.</summary>
    internal static bool Ours(string folder) => Path.GetFileName(folder) is { Length: > 0 } n && n.All(char.IsAsciiHexDigitLower) && File.Exists(folder + "/job.conf");

    private static bool Wait(int tenths, Func<bool> done)
    {
        for (int i = 0; i < tenths; i++) { if (done()) return true; Thread.Sleep(100); }
        return done();
    }

    private static int Launch(string[] a)
    {
        string j = a[0];
        if (HostedFiles.Held(j + "/alive")) { Say("started"); return 0; }
        File.WriteAllText(j + "/orders", "");          // a new supervisor takes no order given to an earlier one
        HostedFiles.Remove(j + "/state");
        foreach (string s in Steps(j)) HostedFiles.Remove(s + "/ordered");
        if (HostedSystem.Detach(["supervisor", j]) is { } why) return Fail(why);
        if (!Wait(150, () => File.Exists(j + "/state") && HostedFiles.Held(j + "/alive"))) return Fail("the supervisor did not start");
        Say("started");
        return 0;
    }

    private static IEnumerable<string> Steps(string j) => Directory.Exists(j + "/steps") ? Directory.GetDirectories(j + "/steps").Select(HostedSystem.Slashed).Order(StringComparer.Ordinal) : [];

    private static int Order(string[] a)
    {
        string j = a[0], number = a[1], order = a[2];
        if (!File.Exists(j + "/job.conf")) return 3;
        FileStream? one = null;
        while ((one = HostedFiles.Hold(j + "/ordering")) is null) Thread.Sleep(20);
        using (one)
        {
            var sent = Lines(j + "/sent").ToList();
            // A step begun again is answered again.
            if (order.StartsWith("step ", StringComparison.Ordinal) && sent.RemoveAll(l => l.StartsWith($"say-{order[5..]}-", StringComparison.Ordinal)) > 0)
                File.WriteAllText(j + "/sent", string.Concat(sent.Select(l => l + "\n")));
            if (sent.Contains(number)) return 0;
            HostedFiles.Append(j + "/sent", number + "\n");
            HostedFiles.Append(j + "/orders", order + "\n");
            if (a.Length > 3 && a[3].Length > 0) File.WriteAllText($"{j}/steps/{a[3]}/ordered", "");
        }
        return 0;
    }

    private static int Peek(string[] a)
    {
        string j = a[0];
        if (!File.Exists(j + "/job.conf")) { Say("none"); return 0; }
        HostedFiles.Put(j + "/contact", HostedSystem.Now.ToString(CultureInfo.InvariantCulture));
        Say("print " + HostedFiles.Read(j + "/print"));
        Say("alive " + (HostedFiles.Held(j + "/alive") ? 1 : 0));
        Say("boot " + (HostedFiles.Read(j + "/boot") == HostedSystem.Boot() ? 1 : 0));
        Say("state " + HostedFiles.Read(j + "/state"));
        if (Directory.Exists(j + "/files"))
            foreach (string d in Directory.GetDirectories(j + "/files"))
                if (File.Exists(d + "/.print")) Say($"put {Path.GetFileName(d)} {HostedFiles.Read(d + "/.print")}");
        foreach (string s in Steps(j).Where(s => File.Exists(s + "/print")))
            Say($"step {Path.GetFileName(s)} {HostedFiles.Read(s + "/print")} " +
                (File.Exists(s + "/exit") ? "done " + HostedFiles.Read(s + "/exit") : File.Exists(s + "/group") ? "running" : File.Exists(s + "/ordered") ? "ordered" : "staged"));
        return 0;
    }

    private static int Runs(string[] a)
    {
        if (!Directory.Exists(a[0])) return 0;
        foreach (string d in Directory.GetDirectories(a[0]).Select(HostedSystem.Slashed).Where(Ours))
        {
            string Or0(string f) => HostedFiles.Read(d + f) is { Length: > 0 } t ? t : "0";
            Say($"run {Path.GetFileName(d)} {(HostedFiles.Held(d + "/alive") ? 1 : 0)} {Or0("/created")} {Or0("/finished")} {(HostedFiles.Read(d + "/boot") == HostedSystem.Boot() ? 1 : 0)}");
            Say("state " + HostedFiles.Read(d + "/state"));
            foreach (string l in Lines(d + "/job.conf")) Say("job " + l);
            foreach (string s in Steps(d).Where(s => File.Exists(s + "/exit"))) Say($"step {Path.GetFileName(s)} {HostedFiles.Read(s + "/exit")}");
        }
        return 0;
    }

    private static int Lost(string[] a)
    {
        string j = a[0];
        if (!File.Exists(j + "/job.conf")) return 0;
        if (!Ours(j)) return Fail("not a folder circuitRF made");
        if (HostedFiles.Held(j + "/alive"))
        {
            HostedFiles.Append(j + "/orders", "stop\n");
            Wait(150, () => HostedFiles.Read(j + "/state") is "stopped" or "ended");
            HostedSystem.Stop(j + "/pid");
            Wait(30, () => !HostedFiles.Held(j + "/alive"));
        }
        if (HostedFiles.Read(j + "/boot") == HostedSystem.Boot())
            foreach (string s in Steps(j))
            {
                if (File.Exists(s + "/group") && !File.Exists(s + "/code")) HostedSystem.Stop(s + "/group");
                HostedSubsystem.Stop(s);
            }
        return HostedFiles.Remove(j) ? 0 : Fail($"{j} could not be removed: a program there still uses it.");
    }

    /// <summary>What a step says, as it says it: follow.sh's own lines.</summary>
    private static int Follow(string[] a)
    {
        string j = a[0], exit = $"{j}/steps/{a[1]}/exit";
        var files = Enumerable.Range(0, (a.Length - 2) / 2).Select(i => (Path: $"{j}/{a[2 + 2 * i]}", At: long.Parse(a[3 + 2 * i], CultureInfo.InvariantCulture))).ToArray();
        string? last = null;
        var buffer = new byte[1 << 20];
        for (int quiet = 0, missing = 0; ; quiet++, Thread.Sleep(500))
        {
            if (!File.Exists(j + "/job.conf")) { Say("G"); return 0; }
            HostedFiles.Put(j + "/contact", HostedSystem.Now.ToString(CultureInfo.InvariantCulture));
            // Asked before the files are read, so a step that has ended has said everything that is read below.
            string? over = File.Exists(exit) ? HostedFiles.Read(exit) : null;
            for (int i = 0; i < files.Length; i++)
            {
                if (!File.Exists(files[i].Path)) continue;
                using var f = HostedFiles.Open(files[i].Path);
                if (f.Length <= files[i].At) continue;
                f.Position = files[i].At;
                for (int n; (n = f.Read(buffer)) > 0;)
                {
                    Say($"D {i + 1} {n}");
                    Out.Write(buffer, 0, n);
                    Out.Flush();
                    files[i].At += n;
                    quiet = 0;
                }
            }
            if (over is not null) { Say("X " + over); return 0; }
            string state = HostedFiles.Read(j + "/state");
            if (state != last || quiet >= 4) { Say($"H {HostedSystem.Now} {(HostedFiles.Read(j + "/used") is { Length: > 0 } u ? u : "0")} {state}"); (last, quiet) = (state, 0); }
            if (HostedFiles.Held(j + "/alive")) missing = 0;
            else if (++missing >= 4) { Say("L"); return 0; }
        }
    }

    // ── the steps a run is made of ───────────────────────────────────────────────────────────

    private static ProcessStartInfo Program(string path, IEnumerable<string> arguments)
        => new(path, arguments) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, StandardOutputEncoding = Utf8, StandardInputEncoding = Utf8 };

    /// <summary>One run asked through <c>serve</c>: the requests, then whatever arrives here, until the run has its answer.</summary>
    private static int Serve(string[] a)
    {
        var psi = Program(a[2], ["serve", "--root", a[1], .. a.Skip(3)]);
        psi.RedirectStandardError = true;
        using var p = Process.Start(psi)!;
        var errors = new Queue<string>();
        p.ErrorDataReceived += (_, e) => { if (e.Data is { } l) lock (errors) { errors.Enqueue(l); if (errors.Count > 20) errors.Dequeue(); } };
        p.BeginErrorReadLine();
        var feed = new Thread(() =>
        {
            try
            {
                using (var r = File.OpenRead(a[0])) r.CopyTo(p.StandardInput.BaseStream);
                p.StandardInput.BaseStream.Flush();
                var buffer = new byte[4096];
                for (int n; (n = In.Read(buffer)) > 0;) { p.StandardInput.BaseStream.Write(buffer, 0, n); p.StandardInput.BaseStream.Flush(); }
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { }
        }) { IsBackground = true };
        feed.Start();
        bool answered = false;
        while (p.StandardOutput.ReadLine() is { } line)
        {
            Say(line);
            if (answered || !line.StartsWith("{\"jsonrpc\":\"2.0\",\"id\":\"run\",", StringComparison.Ordinal)) continue;
            answered = true;
            try { p.StandardInput.Close(); } catch (IOException) { }
        }
        p.WaitForExit();
        if (answered) return 0;
        lock (errors) foreach (string l in errors) Say("serve: " + l);
        return p.ExitCode is 0 ? 70 : p.ExitCode;
    }

    private static int Verb(string[] a)
    {
        using var p = Process.Start(Program(a[1], a.Skip(2)))!;
        p.StandardInput.Close();
        using (var to = new FileStream(a[0], FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete)) p.StandardOutput.BaseStream.CopyTo(to);
        p.WaitForExit();
        return p.ExitCode;
    }
}
