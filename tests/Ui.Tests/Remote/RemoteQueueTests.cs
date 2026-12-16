using CircuitRF.Design.Remote;
using Xunit;

namespace CircuitRF.Ui.Tests.Remote;

/// <summary>brief-em3d-145 R-em3d145-19…26 — the host's queue, its limits and its estimates: the scripts that keep it, run by the fake host.</summary>
[Collection("RemoteHost")]
public sealed class RemoteQueueTests : IDisposable
{
    private const long Gb = 1_000_000_000;

    private readonly FakeHost _h = new();
    private readonly CancellationTokenSource _leave = new();
    private readonly List<Thread> _threads = [];

    public void Dispose()
    {
        _leave.Cancel();
        foreach (var t in _threads) t.Join();
        _h.Dispose();
    }

    private string[] Said => File.Exists(Path.Combine(_h.Home, "said")) ? File.ReadAllLines(Path.Combine(_h.Home, "said")) : [];

    private void Conf(string text) => _h.Set("home/.config/circuitrf/host.conf", text);

    private HostStatus Status => _h.Session.Status(out _)!;

    /// <summary>Sends a job that writes its letter when it starts and again when it ends, which is when the file <c>go-x</c> is there.</summary>
    private RemoteJob Send(char letter, long memoryGb = 4, long seconds = 3600, int cores = 2)
    {
        var job = new RemoteJob(new RemoteLink(_h.Session, null, _ => { }), Status.WorkFolder, new string(letter, 8));
        job.Open(new(new HostAsk("test", "test 1", 100, cores, memoryGb * Gb, seconds), "p"), _ => true, false, null, default);
        int before = Status.Jobs.Count;
        var t = new Thread(() =>
        {
            try { job.Run(Step(letter), new RemoteStepWatch(), false, null, _leave.Token); }
            catch (OperationCanceledException) { }
        });
        t.Start();
        _threads.Add(t);
        Assert.True(FakeHost.Until(() => Status.Jobs.Count > before), $"{letter} did not reach the queue");
        return job;
    }

    private static RemoteStep Step(char letter)
        => new("solve", "The solve", ["sh", "-c", $"echo $CIRCUITRF_HOST_MEMORY_KB > $HOME/cap; echo {letter} >> $HOME/said; while [ ! -f $HOME/go-{letter} ]; do sleep 0.1; done; echo result {letter}; echo {letter}. >> $HOME/said"], "", []) { Counts = true };

    /// <summary>The job's program ends. Nobody collects it: the queue goes on without that.</summary>
    private void Finish(char letter) { File.WriteAllText(Path.Combine(_h.Home, "go-" + letter), ""); Says(letter + "."); }

    private void Says(string line) => Assert.True(FakeHost.Until(() => Said.Contains(line)), $"'{line}' was not said: {string.Join(' ', Said)}");

    private void SaysNothingMore(int lines) { Thread.Sleep(2500); Assert.Equal(lines, Said.Length); }

    /// <summary>What info.sh's grep leaves of an x64 host's /proc/cpuinfo: no blank lines. Two threads a core, and cores are what a solver is given.</summary>
    [Fact]
    public void AnX64HostsCores_AreCountedFromWhatTheScriptSends()
    {
        string cpu = string.Concat(Enumerable.Range(0, 32).Select(i => $"cpu processor\t: {i}\ncpu physical id\t: {i / 8 % 2}\ncpu core id\t\t: {i % 8}\n"));
        Assert.Equal(16, HostStatus.Parse(new RemoteHost("me@lab-box"), "system Linux x86_64\n" + cpu + "logical 32\n").Cores.Count);
    }

    /// <summary>The order to stop a step is of that step: one that still waits its turn is never started, and the one running goes on. And a
    /// program is told the memory runs may have there, which a circuitRF among them judges its run by.</summary>
    [RemoteFact]
    [Trait("Category", "Benchmark")]
    public void AStepStoppedWhileItWaits_IsNeverStarted()
    {
        Send('a');
        Says("a");
        var b = Send('b');
        b.Order("kill solve", null, default);
        b.Order("kill other", null, default);
        Finish('a');
        Send('c');
        Says("c");
        Assert.DoesNotContain("b", Said);
        Assert.Equal(Status.CapBytes, 1024 * long.Parse(File.ReadAllText(Path.Combine(_h.Home, "cap"))));
    }

    [RemoteFact]
    [Trait("Category", "Benchmark")]
    public void Jobs_RunOneAtATimeInOrder_AndNeverWaitForAnybodyToCollect()
    {
        foreach (char c in "abcd") Send(c);
        // One whose supervisor dies while waiting blocks nobody.
        var dies = _h.Processes("supervisor.sh").First(p => p.Contains("bbbbbbbb"));
        System.Diagnostics.Process.GetProcessById(int.Parse(dies.TrimStart().Split(' ')[0])).Kill();
        // Moved to the end by whoever sent it.
        new RemoteJob(new RemoteLink(_h.Session, null, _ => { }), Status.WorkFolder, "cccccccc").Order("later", null, default);
        Assert.True(FakeHost.Until(() => Status.Waiting.Count() == 2));
        Thread.Sleep(1500);
        foreach (char c in "adc") { Says(c.ToString()); Finish(c); }
        Assert.Equal(["a", "a.", "d", "d.", "c", "c."], Said);
        Assert.True(FakeHost.Until(() => Status.Past.Count == 3));
        // Collected long after the queue went on: what it said and how it ended are there.
        var late = new List<string>();
        var first = new RemoteJob(new RemoteLink(_h.Session, null, _ => { }), Status.WorkFolder, "aaaaaaaa");
        first.Open(new(new HostAsk("test", "test 1", 100, 2, 4 * Gb, 3600), "p"), _ => false, true, null, default);
        Assert.True(first.Joined);
        Assert.Equal(0, first.Run(Step('a'), new RemoteStepWatch { OnLine = late.Add }, true, null, default).ExitCode);
        Assert.Equal(["result a"], late);
        // What other accounts can read of the queue: numbers and kinds, no name and no path.
        Send('e');
        string shared = string.Concat(Directory.GetFiles(Status.QueueFolder, "*", SearchOption.AllDirectories).Select(f => Path.GetFileName(f) + (f.EndsWith(".ticket") ? File.ReadAllText(f) : "")));
        Assert.Contains("running", shared);
        Assert.DoesNotContain("eeeeeeee", shared);
        Assert.DoesNotContain(_h.Home, shared);
    }

    /// <summary>Each limit holds a second job back, and raising it on the host lets that job start where it waits.</summary>
    [Theory]
    [InlineData("max_jobs = 1", "max_jobs = 2", 4, 3600)]
    [InlineData("max_jobs = 2\nmax_cores = 3", "max_jobs = 2\nmax_cores = 4", 4, 3600)]
    [InlineData("max_jobs = 2\nmax_memory_gb = 39", "max_jobs = 2\nmax_memory_gb = 40", 20, 3600)]
    [InlineData("max_jobs = 2\nmemory_reserve_gb = 25", "max_jobs = 2\nmemory_reserve_gb = 15", 20, 3600)]
    [InlineData("max_small_jobs = 0", "max_small_jobs = 1", 1, 60)]
    [Trait("Category", "Benchmark")]
    public void ALimit_HoldsAJobBack_UntilTheHostRaisesIt(string before, string after, long memoryGb, long seconds)
    {
        if (OperatingSystem.IsWindows()) return;
        Conf(before);
        Send('a', memoryGb, 3600);
        Says("a");
        Send('b', memoryGb, seconds);
        SaysNothingMore(1);
        Conf(after);
        Says("b");
    }

    [RemoteFact]
    [Trait("Category", "Benchmark")]
    public void AJobWithNoEstimate_RunsAlone_AndASmallOneRunsBesideALargeOne()
    {
        Conf("max_jobs = 3");
        Send('a', 10);
        Says("a");
        Send('b', memoryGb: 0, seconds: 0);
        Send('c', 1, 60);
        Says("c");
        Finish('c');
        Finish('a');
        Says("b");
        Assert.Equal(["a", "c", "c.", "a.", "b"], Said);
    }

    [RemoteFact]
    [Trait("Category", "Benchmark")]
    public void MemoryGoneWhenItsTurnComes_TheJobWaitsForIt()
    {
        Send('a');
        Says("a");
        Send('b', 30);
        _h.Memory(64, 20);       // somebody else's program took it
        Finish('a');
        SaysNothingMore(2);
        _h.Memory(64, 60);
        Says("b");
    }

    [RemoteFact]
    public void Accept_And_WorkFolder_AreTheHosts()
    {
        Conf($"accept = no\nwork_folder = {_h.Home}/big disk/runs\n");
        Assert.False(Status.Conf.Accepts);
        Assert.Equal($"{_h.Home}/big disk/runs", Status.WorkFolder);
        Assert.StartsWith($"{_h.Home}/big disk/runs/", Send('a').Folder);
        Says("a");
    }

    [Fact]
    public void AnEstimate_IsTheSumOfWhatIsKnown_AndNeverAGuess()
    {
        HostJob Job(int n, bool running, long expected, long started = 0) => new(n, running, 10 * Gb, 0, 4, expected, started, 0, "palace", false);
        var host = new HostStatus(new("me@lab-box", "lab-box")) { MemoryBytes = 64 * Gb, AvailableBytes = 60 * Gb, CapBytes = 57 * Gb, ReserveBytes = 6 * Gb, Clock = 10_000,
            Past = [new(1, "palace 0.18", 100_000, 4, 8 * Gb, 600), new(2, "palace 0.18", 1_000_000, 4, 40 * Gb, 9000)] };
        var ask = new HostAsk("palace", "palace 0.18", 200_000, 4, 10 * Gb, 1200);

        // Running since 100 s of 700, then 2000 s: 600 + 2000.
        var known = HostForecast.For(host with { Jobs = [Job(1, true, 700, 9_900), Job(2, false, 2000)] }, ask);
        Assert.Equal((2600, false, 1, 1), ((int)known.Start.Seconds, known.Start.AtLeast, known.Ahead, known.Running));
        Assert.Equal("about 44 min", known.Start.ToString());
        // One nobody can time makes it "at least", and alone "unknown".
        Assert.Equal("at least 34 min", HostForecast.For(host with { Jobs = [Job(1, true, 0, 9_900), Job(2, false, 2000)] }, ask).Start.ToString());
        Assert.Equal("unknown", HostForecast.For(host with { Jobs = [Job(1, true, 0, 9_900)] }, ask).Start.ToString());
        // With no history there is no time, and the sentence says so.
        Assert.Equal((0, 0), HostForecast.FromPast([], "palace 0.18", 200_000, 4));
        Assert.Contains("unknown", HostReport.Queue(host with { Jobs = [Job(1, true, 0, 9_900)] }));
    }
}
