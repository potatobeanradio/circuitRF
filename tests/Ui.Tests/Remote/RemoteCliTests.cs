using System.Diagnostics;
using System.Text.Json;
using CircuitRF.Design.Em3d;
using CircuitRF.Design.Remote;
using CircuitRF.Ui.Tests.Em3d;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Ui.Tests.Remote;

/// <summary>brief-em3d-145 — <c>em --host</c> and the <c>remote</c> verb, as a process, against the fake host.</summary>
[Collection("RemoteHost")]
public sealed class RemoteCliTests(ITestOutputHelper output) : IDisposable
{
    private readonly FakeHost _host = new();
    private readonly string _root = Path.Combine(Path.GetTempPath(), "crf-remote-" + Guid.NewGuid().ToString("N")[..8]);

    public void Dispose()
    {
        _host.Dispose();
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private static Process Start(params string[] args)
        => Process.Start(new ProcessStartInfo("dotnet", [typeof(CircuitRF.Cli.CliEntry).Assembly.Location.Replace(".Verbs.dll", ".dll"), .. args])
        { RedirectStandardOutput = true, RedirectStandardError = true })!;

    private (int Exit, string Out) Cli(params string[] args)
    {
        using var p = Start(args);
        var error = p.StandardError.ReadToEndAsync();
        string text = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        output.WriteLine($"$ circuitrf {string.Join(' ', args)}\n{text}{error.Result}");
        return (p.ExitCode, text + error.Result);
    }

    [PalaceFact]
    [Trait("Category", "Benchmark")]
    public void ARunStartedHere_IsListedCollectedAndStopped()
    {
        _host.Profile("CIRCUITRF_PALACE", SolverDiscovery.For(SolverTool.Palace).Find(out _)!.Path);
        RemoteSettings.Update(s => { s.Add(_host.Host); s.Choose(RemoteWork.Em3d, _host.Host); });
        string cem = PalaceBackendTests.SmallWorkspace(_root, "a");

        // The choice in Settings is used with no flag, and an estimate is judged on that computer.
        var dry = Cli("em", cem, "--dry-run");
        Assert.Equal(0, dry.Exit);
        Assert.Contains("On lab-box: ", dry.Out);

        void LeaveOne(string until = "(Palace on lab-box)")
        {
            using var em = Start("em", cem, "--cores", "2");
            var lines = new List<string>();
            em.ErrorDataReceived += (_, e) => { lock (lines) lines.Add(e.Data ?? ""); };
            em.BeginErrorReadLine();
            Assert.True(FakeHost.Until(() => { lock (lines) return lines.Any(l => l.Contains(until)); }, 60), string.Join('\n', lines));
            em.Kill(entireProcessTree: true);
            em.WaitForExit();
        }
        // Closed while it was being sent, and collected all the same.
        LeaveOne();
        var done = Cli("remote", "collect", "ms");
        Assert.Equal(0, done.Exit);
        Assert.Contains(".s2p", done.Out);
        Assert.Contains("No run started", Cli("remote", "runs").Out);

        File.Delete(Directory.GetFiles(Path.GetDirectoryName(cem)!, "*.msh", SearchOption.AllDirectories).First());
        LeaveOne("unknowns");
        Assert.Contains("ms: running", Cli("remote", "runs").Out);
        Assert.Equal(1, Cli("remote", "remove", "ms").Exit);          // it is going: only stop ends it
        Assert.Equal(0, Cli("remote", "stop", "all").Exit);
        Assert.True(FakeHost.Until(() => _host.Processes("palace").Count == 0));
        Assert.Empty(RemoteRunRecord.All());
    }

    [RemoteFact]
    public void TheHostsLimitsAreChangedFromHere_AndTheAdministratorsStand()
    {
        _host.Set("etc/host.conf", "max_memory_gb = 40\n");
        string host = _host.Host.Destination;
        Assert.Equal(0, Cli("remote", "config", "--host", host, "max_jobs=2", "accept=no").Exit);
        var (exit, text) = Cli("remote", "config", "--host", host, "--json");
        Assert.Equal(0, exit);
        var limits = JsonDocument.Parse(text).RootElement.GetProperty("result").GetProperty("remote").GetProperty("limits");
        Assert.Equal("2", limits.GetProperty("max_jobs").GetProperty("value").GetString());
        Assert.Equal("administrator", limits.GetProperty("max_memory_gb").GetProperty("from").GetString());
        Assert.Equal(1, Cli("remote", "config", "--host", host, "max_memory_gb=60").Exit);
        Assert.Contains("takes no new runs", Cli("remote", "status", "--host", host).Out);
    }
}
