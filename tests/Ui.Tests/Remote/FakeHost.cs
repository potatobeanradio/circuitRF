using System.Diagnostics;
using System.Runtime.CompilerServices;
using CircuitRF.Design.Remote;
using Xunit;

namespace CircuitRF.Ui.Tests.Remote;

/// <summary>The remote tests share this process's environment (which ssh is found, which fake host it reaches, where the per-user state is), so they run one at a time.</summary>
[CollectionDefinition("RemoteHost", DisableParallelization = true)]
public sealed class RemoteHostCollection;

/// <summary>A test that needs the fake host: a shell script standing in for <c>ssh</c>, which Windows has no shell for.</summary>
public sealed class RemoteTheoryAttribute : TheoryAttribute
{
    public RemoteTheoryAttribute() { if (OperatingSystem.IsWindows()) Skip = "The fake ssh is a shell script."; }
}

public sealed class RemoteFactAttribute : FactAttribute
{
    public RemoteFactAttribute() { if (OperatingSystem.IsWindows()) Skip = "The fake ssh is a shell script."; }
}

/// <summary>
/// brief-em3d-145's fake host: <c>fake-host/ssh</c> runs the remote command in a local shell, in a home folder of its own,
/// with what a Linux machine has and this one may not (flock, setsid, free) beside it. No network.
/// </summary>
public sealed class FakeHost : IDisposable
{
    private readonly string? _ssh = Environment.GetEnvironmentVariable(SshProgram.Variable);
    private readonly IReadOnlyList<TimeSpan> _pace = RemoteLink.Pace;
    private readonly string? _state = Environment.GetEnvironmentVariable(CircuitRF.Design.UserStateDirectory.EnvironmentVariable);

    public string Root { get; } = Path.Combine(Path.GetTempPath(), "crf-host-" + Guid.NewGuid().ToString("N")[..8]);
    public string Home => Path.Combine(Root, "home");
    public RemoteHost Host { get; } = new("me@lab-box", "lab-box");
    public SshSession Session => new(Host);

    public static string Source([CallerFilePath] string here = "") => Path.Combine(Path.GetDirectoryName(here)!, "fake-host");

    /// <param name="solversHere">False: this computer's installed solvers are not found here, as on one that only sends runs away.</param>
    public FakeHost(long memoryGb = 64, long availableGb = 60, bool solversHere = true, bool mac = false, bool windows = false)
    {
        foreach (string d in new[] { "home", "pids", "etc/circuitrf", "bin" }) Directory.CreateDirectory(Path.Combine(Root, d));
        foreach (string f in Directory.GetFiles(Path.Combine(Source(), "programs")))
        {
            string to = Path.Combine(Root, "bin", Path.GetFileName(f));
            File.Copy(f, to);
            MakeExecutable(to);
        }
        Memory(memoryGb, availableGb);
        // The sh of Debian and Ubuntu, which takes less than the bash that is sh here.
        if (!mac && File.Exists("/bin/dash")) File.CreateSymbolicLink(Path.Combine(Root, "bin", "sh"), "/bin/dash");
        // A Mac has none of these: what circuitRF gives it instead is what runs.
        if (mac)
        {
            foreach (string f in new[] { "flock", "setsid", "free", "nproc", "loginctl" }) File.Delete(Path.Combine(Root, "bin", f));
            File.WriteAllText(Path.Combine(Root, "system"), "Darwin\n");
        }
        CircuitRF.Design.Remote.Hosted.HostedLine.Forget(Host);       // one fake host after another has the same name
        if (windows) File.WriteAllText(Path.Combine(Root, "windows"), "");
        File.WriteAllText(Path.Combine(Root, "env"), "SHELL=/bin/bash; export SHELL\n");
        string ssh = Path.Combine(Root, "ssh");
        File.Copy(Path.Combine(Source(), "ssh"), ssh);
        MakeExecutable(ssh);
        Environment.SetEnvironmentVariable(SshProgram.Variable, ssh);
        Environment.SetEnvironmentVariable("CRF_FAKE_HOST", Root);
        // This computer's own state is a folder here too, and its installed solvers stay found.
        string solvers = CircuitRF.Design.Em3d.Install.SolverHomes.DefaultRoot, state = Path.Combine(Root, "this-computer");
        Directory.CreateDirectory(state);
        if (solversHere && Directory.Exists(solvers)) Directory.CreateSymbolicLink(Path.Combine(state, "solvers"), solvers);
        Environment.SetEnvironmentVariable(CircuitRF.Design.UserStateDirectory.EnvironmentVariable, state);
        RemoteLink.Pace = [TimeSpan.FromMilliseconds(200)];
    }

    public static void MakeExecutable(string path)
    {
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, (UnixFileMode)0b111_101_101);
    }

    /// <summary>The host's memory, total and available, in GB of 10^9 bytes.</summary>
    public void Memory(double total, double available)
    {
        string f = Path.Combine(Root, "memory");
        File.WriteAllText(f + ".new", $"{(long)(total * 1e9)} {(long)(available * 1e9)}\n");
        File.Move(f + ".new", f, overwrite: true);
    }

    /// <summary>A file that changes how the host answers: <c>down</c>, <c>fail</c>, <c>noise</c>, <c>system</c>. Null removes it.</summary>
    public void Set(string file, string? text)
    {
        string f = Path.Combine(Root, file);
        Directory.CreateDirectory(Path.GetDirectoryName(f)!);
        if (text is null) File.Delete(f); else File.WriteAllText(f, text);
    }

    public string[] Log => File.Exists(Path.Combine(Root, "log")) ? File.ReadAllLines(Path.Combine(Root, "log")) : [];

    /// <summary>Every connection open now is cut.</summary>
    public int Cut()
    {
        int n = 0;
        foreach (string f in Directory.GetFiles(Path.Combine(Root, "pids")))
        {
            using var k = Process.Start("/bin/kill", ["-TERM", Path.GetFileName(f)]);
            k.WaitForExit();
            if (k.ExitCode == 0) n++;
            File.Delete(f);
        }
        return n;
    }

    /// <summary>Names a program of this computer's as the host's, as an account's profile there would.</summary>
    public void Profile(string variable, string value)
        => File.AppendAllText(Path.Combine(Root, "env"), $"{variable}='{value}'; export {variable}\n");

    /// <summary>Sets a variable in the account's <c>.profile</c>, which only a login shell reads: not the commands a run is started by.</summary>
    public void LoginProfile(string variable, string value)
        => File.AppendAllText(Path.Combine(Home, ".profile"), $"{variable}='{value}'; export {variable}\n");

    public string WriteProgram(string relative, string text)
    {
        string f = Path.Combine(Home, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(f)!);
        File.WriteAllText(f, text);
        MakeExecutable(f);
        return f;
    }

    /// <summary>The processes whose command line names something in this host's folders.</summary>
    public IReadOnlyList<string> Processes(string containing = "")
    {
        using var ps = Process.Start(new ProcessStartInfo("/bin/ps", ["-Ao", "pid,command"]) { RedirectStandardOutput = true })!;
        string text = ps.StandardOutput.ReadToEnd();
        ps.WaitForExit();
        return [.. text.Split('\n').Where(l => l.Contains(Root) && l.Contains(containing))];
    }

    public static bool Until(Func<bool> done, int seconds = 20)
    {
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed.TotalSeconds < seconds) { if (done()) return true; Thread.Sleep(50); }
        return done();
    }

    public void Dispose()
    {
        // What the panels remember of the choice is this process's, so it goes back to this computer too.
        if (RemoteSettings.Load().HostFor(RemoteWork.Em3d) is not null) RemoteSettings.Update(s => s.Choose(RemoteWork.Em3d, null));
        Environment.SetEnvironmentVariable(SshProgram.Variable, _ssh);
        Environment.SetEnvironmentVariable("CRF_FAKE_HOST", null);
        Environment.SetEnvironmentVariable(CircuitRF.Design.UserStateDirectory.EnvironmentVariable, _state);
        RemoteLink.Pace = _pace;
        // The supervisors first, then what each was running: its command line need not name this folder, and without its supervisor it runs forever.
        string runs = Path.Combine(Home, ".circuitrf", "runs");
        string[] steps = Directory.Exists(runs) ? [.. Directory.GetFiles(runs, "group", SearchOption.AllDirectories).Select(f => File.ReadAllText(f).Trim()).Where(g => g.Length > 1)] : [];
        foreach (string line in Processes())
            try { Process.GetProcessById(int.Parse(line.TrimStart().Split(' ')[0])).Kill(); }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        foreach (string group in steps)
            using (var kill = Process.Start(new ProcessStartInfo("/bin/kill", ["-KILL", "--", "-" + group]) { RedirectStandardError = true })!) kill.WaitForExit();
        try { Directory.Delete(Root, recursive: true); } catch (IOException) { }
    }
}
