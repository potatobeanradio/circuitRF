using System.Text;
using CircuitRF.Design.Remote;
using CircuitRF.Engine;
using Xunit;

namespace CircuitRF.Ui.Tests.Remote;

/// <summary>brief-em3d-145 gates 2 to 6 and 9: the connection, the supervisor, and a run that outlives the connection to it.</summary>
[Collection("RemoteHost")]
public sealed class RemoteJobTests
{
    private static RemoteJobFacts Facts(string print = "p1", long memory = 1_000_000_000, long seconds = 0)
        => new(new HostAsk("test", "test 1", 100, 2, memory, seconds), print);

    private static RemoteJob Job(FakeHost h, string key = "aaaa", List<RunNote>? notes = null)
    {
        var session = h.Session;
        var status = session.Status(out var failure);
        Assert.Null(failure);
        return new RemoteJob(new RemoteLink(session, null, notes is null ? null : notes.Add), status!.WorkFolder, key);
    }

    private static RemoteStep Step(string script, string name = "solve", params RemoteFile[] files)
        => new(name, "The solve", ["sh", "-c", script], "", files);

    private static (RemoteStepResult Result, List<string> Lines) Run(RemoteJob job, RemoteStep step, CancellationToken ct = default)
    {
        var lines = new List<string>();
        return (job.Run(step, new RemoteStepWatch { OnLine = lines.Add }, false, null, ct), lines);
    }

    [RemoteFact]
    public void Quoting_EveryArgumentArrivesUnchanged()
    {
        using var h = new FakeHost();
        string[] args = ["a b", "it's", "\"q\"", "$HOME", "`id`", "a;b", "x\ny", "", "-n", "*", "\\", "é"];
        var run = h.Session.Run(["sh", "-c", "for a do printf '%s\\0' \"$a\"; done", "sh", .. args]);
        Assert.Equal(args, run.Text.Split('\0')[..^1]);
        var made = h.Session.Run(["mkdir", "-p", Path.Combine(h.Home, "a 'b' $c")]);
        Assert.True(made.Ok);
        Assert.Equal(Path.Combine(h.Home, "a 'b' $c"), h.Session.Run(["pwd"], cwd: Path.Combine(h.Home, "a 'b' $c")).Text.Trim().Replace("/private", ""));
        Assert.Null(RemoteHost.Parse("-oProxyCommand=x", null, out string? why));
        Assert.Contains("option", why);
    }

    [RemoteFact]
    public void Noise_FromALoginScriptChangesNothing()
    {
        using var h = new FakeHost();
        h.Set("noise", "Welcome to lab-box!\nmem 12\nno newline at the end");
        var job = Job(h);
        job.Open(Facts(), _ => true, false, null, default);
        var (result, lines) = Run(job, Step("cat in.txt; printf 'x\\n' > out.txt", "solve", RemoteFile.Of("in.txt", "hello\n")));
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(["hello"], lines);
        string to = Path.Combine(h.Root, "back");
        Assert.Null(job.Bring("", job.List("", ["out.txt"], default), to, null, "", default));
        Assert.Equal("x\n", File.ReadAllText(Path.Combine(to, "out.txt")));
    }

    /// <summary>Issue 132: a startup file of the account that reads its standard input takes nothing of what is sent.</summary>
    [RemoteFact]
    public void AStartupFileThatReadsInput_TakesNothingOfWhatIsSent()
    {
        using var h = new FakeHost();
        h.Set("eats", "");
        var job = Job(h);
        job.Open(Facts(), _ => true, false, null, default);
        job.Put("in", [RemoteFile.Of("a.txt", "hello\n")], false, null, default);
        Assert.Equal("hello\n", File.ReadAllText(Path.Combine(job.FilesFolder, "in", "a.txt")));
    }

    /// <summary>Issue 132: a file that cannot be read here is named, and is not taken for a lost connection, which would leave the host a cut archive.</summary>
    [Fact]
    public void AFileThatCannotBeReadHere_IsNamed()
    {
        string gone = Path.Combine(Path.GetTempPath(), "crf-gone-" + Guid.NewGuid().ToString("N"), "mesh.msh");
        var e = Assert.Throws<RemoteRefusalException>(() => RemoteJob.Pack(Stream.Null, [new RemoteFile("mesh.msh", gone)], new CopyProgress(null, 0), "lab-box"));
        Assert.Contains(gone, e.Message);
        Assert.Equal("gzip: stdin: unexpected end of file; tar: Unexpected EOF in archive",
                     RemoteJob.Reason("gzip: stdin: unexpected end of file\ntar: Unexpected EOF in archive\ntar: Error is not recoverable: exiting now\n"));
    }

    [RemoteFact]
    public void EachConnectionFailure_HasItsOwnSentence()
    {
        using var h = new FakeHost();
        foreach (var (said, trouble, fix) in new[]
        {
            ("ssh: Could not resolve hostname lab-box: nodename nor servname provided, or not known", SshTrouble.NotFound, "Check the name"),
            ("ssh: connect to host lab-box port 22: Connection refused", SshTrouble.NotAnswering, "Check that it is on"),
            ("No ED25519 host key is known for lab-box and you have requested strict checking.\nHost key verification failed.", SshTrouble.HostKeyUnknown, "accept the key"),
            ("@ WARNING: REMOTE HOST IDENTIFICATION HAS CHANGED! @\nHost key verification failed.", SshTrouble.HostKeyChanged, "ssh-keygen -R lab-box"),
            ("me@lab-box: Permission denied (publickey,password).", SshTrouble.Authentication, "SSH key"),
        })
        {
            h.Set("fail", said + "\n");
            Assert.Null(h.Session.Status(out var failure));
            Assert.Equal(trouble, failure!.Trouble);
            Assert.Contains(fix, failure.Sentence);
        }
        Assert.Contains("runs Windows", SshFailure.NoCommands(h.Host, "'sh' is not recognized as an internal or external command,\r\noperable program or batch file.\r\n").Sentence);
        h.Set("fail", null);
        h.Set("system", "FreeBSD\n");
        Assert.Contains("64-bit Linux", h.Session.Status(out _)!.Unusable);
        Environment.SetEnvironmentVariable(SshProgram.Variable, "/nowhere/ssh");
        Assert.Null(h.Session.Status(out var none));
        Assert.Equal(SshTrouble.NoProgram, none!.Trouble);
        Assert.Contains("OpenSSH Client", SshProgramOnWindows());

        static string SshProgramOnWindows()
        {
            Environment.SetEnvironmentVariable(SshProgram.Variable, null);
            return (string)typeof(SshProgram).GetMethod("NotFoundOn", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.Invoke(null, [true])!;
        }
    }

    [RemoteFact]
    [Trait("Category", "Benchmark")]
    public void AStepIsStartedOnce_AndJoinedAfterThat()
    {
        using var h = new FakeHost();
        string count = Path.Combine(h.Home, "count");
        var step = Step($"echo x >> {count}; echo one; sleep 1; echo two; exit 3");
        var job = Job(h);
        job.Open(Facts(), _ => true, false, null, default);
        string mesh = job.Put("a", [RemoteFile.Of("mesh", "m")], false, null, default);
        var first = Run(job, step);
        Assert.Equal((3, "-"), (first.Result.ExitCode, first.Result.Why));

        // The same run from a circuitRF started again: joined, and everything it said is read again.
        var again = Job(h);
        again.Open(Facts(), _ => throw new InvalidOperationException(), false, null, default);
        Assert.Equal(mesh, again.Put("a", [RemoteFile.Of("mesh", "m")], true, null, default));
        Assert.True(again.Joined);
        var second = Run(again, step);
        Assert.Equal(["one", "two"], second.Lines);
        Assert.Equal(3, second.Result.ExitCode);
        Assert.Single(File.ReadAllLines(count));

        // Changed inputs never join it.
        var other = Job(h);
        other.Open(Facts("p2"), _ => true, false, null, default);
        Assert.False(other.Joined);
        Run(other, step);
        Assert.Equal(2, File.ReadAllLines(count).Length);
        Assert.Throws<RemoteRefusalException>(() => Job(h).Open(Facts("p1"), _ => true, true, null, default));
    }

    [RemoteFact]
    [Trait("Category", "Benchmark")]
    public void ConnectionLostMidRun_TheRunGoesOnAndNothingIsMissed()
    {
        using var h = new FakeHost();
        var notes = new List<RunNote>();
        var job = Job(h, notes: notes);
        job.Open(Facts(), _ => true, false, null, default);
        var lines = new List<string>();
        var cut = new Thread(() =>
        {
            FakeHost.Until(() => { lock (lines) return lines.Count >= 3; });
            h.Set("down", "");
            h.Cut();
            Thread.Sleep(1500);
            h.Set("down", null);
        });
        cut.Start();
        var result = job.Run(Step("i=0; while [ $i -lt 12 ]; do echo line $i; i=$((i+1)); sleep 0.25; done"),
                             new RemoteStepWatch { OnLine = l => { lock (lines) lines.Add(l); } }, false, null, default);
        cut.Join();
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(Enumerable.Range(0, 12).Select(i => $"line {i}"), lines);
        Assert.Contains(notes, n => n.Text.Contains("was lost"));
        Assert.Contains(notes, n => n.Text.Contains("Connected to lab-box again"));
    }

    [RemoteFact]
    [Trait("Category", "Benchmark")]
    public void Cancel_LeavesNoProcessAndNoFolder()
    {
        using var h = new FakeHost();
        var job = Job(h);
        job.Open(Facts(), _ => true, false, null, default);
        using var stop = new CancellationTokenSource();
        // A program that ignores TERM, and a child in a process group of its own as an MPI launcher's ranks are.
        string child = h.WriteProgram("rank.sh", "#!/bin/sh\ntrap '' TERM\nwhile :; do sleep 0.2; done\n");
        Assert.ThrowsAny<OperationCanceledException>(() => job.Run(Step($"trap '' TERM; echo up; {child} & wait; while :; do sleep 0.2; done"),
            new RemoteStepWatch { OnLine = _ => stop.Cancel() }, false, null, stop.Token));
        Assert.NotEmpty(h.Processes("rank.sh"));
        Assert.Null(job.TryRemove());
        Assert.Empty(h.Processes("rank.sh"));
        Assert.Empty(h.Processes("supervisor.sh"));
        Assert.False(Directory.Exists(job.Folder));
    }

    /// <summary>A step sent again with other inputs while its first start still runs: that one is asked to end, has the time to, and nothing it
    /// does on its way out is taken for the new one's.</summary>
    [RemoteFact]
    public void AStepSentAgain_EndsTheFirstStartCleanly_AndAnswersForItself()
    {
        using var h = new FakeHost();
        var job = Job(h);
        job.Open(Facts(), _ => true, false, null, default);
        using var stop = new CancellationTokenSource();
        string ended = Path.Combine(h.Home, "ended");
        Assert.ThrowsAny<OperationCanceledException>(() => job.Run(Step($"trap 'sleep 1; echo x > {ended}; exit 7' TERM; echo up; while :; do sleep 0.1; done"),
            new RemoteStepWatch { OnLine = _ => stop.Cancel() }, false, null, stop.Token));
        var (result, lines) = Run(job, Step("echo new"));
        Assert.Equal((0, "-"), (result.ExitCode, result.Why));
        Assert.Equal(["new"], lines);
        Assert.True(File.Exists(ended));
    }

    [RemoteFact]
    public void AFileArrives_WhateverItsNameIs()
    {
        using var h = new FakeHost();
        var job = Job(h);
        job.Open(Facts(), _ => true, false, null, default);
        string[] names = [new string('n', 120) + ".s2p", string.Concat(Enumerable.Repeat("a folder of some thirty letters/", 9)) + "x.lib", "Verstärker µ.lib"];
        job.Put("in", [.. names.Select(n => RemoteFile.Of(n, "x"))], false, null, default);
        Assert.All(names, n => Assert.True(File.Exists(Path.Combine(job.FilesFolder, "in", n)), n));
    }

    /// <summary>A Mac is a host with nothing added to it: what it says of itself, a program that outlives its login, files both ways, and a stop
    /// that reaches a child in a process group of its own, which a Mac's ps cannot name by session.</summary>
    [RemoteFact]
    [Trait("Category", "Benchmark")]
    public void AMacIsAHost()
    {
        if (!OperatingSystem.IsMacOS()) return;
        using var h = new FakeHost(mac: true);
        var test = RemoteTest.Run(h.Session);
        Assert.Null(test.Refusal);
        Assert.True(test.Outlives);
        var s = test.Status!;
        Assert.Equal(CircuitRF.Design.Em3d.MachineMemory.PhysicalBytes, s.MemoryBytes);
        Assert.InRange(s.AvailableBytes, 1, s.MemoryBytes);
        Assert.Equal(CircuitRF.Engine.Em3d.PhysicalCores.Current.Count, s.Cores.Count);
        Assert.All(RemoteCheck.Run(h.Session, _ => []).Take(2), i => Assert.Equal(CheckState.Ok, i.State));

        var job = Job(h);
        job.Open(Facts(), _ => true, false, null, default);
        var (result, _) = Run(job, Step("cat in.txt > out.txt", "solve", RemoteFile.Of("in.txt", "hello\n")));
        Assert.Equal(0, result.ExitCode);
        string to = Path.Combine(h.Root, "back");
        Assert.Null(job.Bring("", job.List("", ["out.txt"], default), to, null, "", default));
        Assert.Equal("hello\n", File.ReadAllText(Path.Combine(to, "out.txt")));

        using var stop = new CancellationTokenSource();
        string rank = h.WriteProgram("rank.pl", "#!/usr/bin/perl\nsetpgrp(0, 0); $SIG{TERM} = 'IGNORE'; sleep 1 while 1;\n");
        Assert.ThrowsAny<OperationCanceledException>(() => job.Run(Step($"{rank} & sleep 0.5; echo up; wait", "ranks"),
            new RemoteStepWatch { OnLine = _ => stop.Cancel() }, false, null, stop.Token));
        Assert.NotEmpty(h.Processes("rank.pl"));
        Assert.Null(job.TryRemove());
        Assert.Empty(h.Processes("rank.pl"));
        Assert.Empty(h.Processes("supervisor.sh"));
    }

    [RemoteFact]
    [Trait("Category", "Benchmark")]
    public void LeftAlone_TheRunStopsItselfAndItsFolderGoes()
    {
        using var h = new FakeHost();
        h.Set("env", File.ReadAllText(Path.Combine(h.Root, "env")) + "CIRCUITRF_IDLE_SECONDS=1; export CIRCUITRF_IDLE_SECONDS\n");
        var job = Job(h);
        job.Open(Facts(), _ => true, false, null, default);
        using var leave = new CancellationTokenSource();
        Assert.ThrowsAny<OperationCanceledException>(() => job.Run(Step("echo up; exec sleep 600"),
            new RemoteStepWatch { OnLine = _ => leave.Cancel() }, false, null, leave.Token));
        Assert.Contains(h.Processes("supervisor.sh"), _ => true);
        // The limits are read by the run already there: 0.00003 days is under three seconds.
        h.Set("home/.config/circuitrf/host.conf", "unattended_days = 0.00003\n");
        string exit = Path.Combine(job.Folder, "steps", "solve", "exit");
        Assert.True(FakeHost.Until(() => File.Exists(exit)));
        Assert.Equal("unattended", File.ReadAllText(exit).Split(' ')[1]);
        h.Set("home/.config/circuitrf/host.conf", "keep_results_days = 0.00003\n");
        Assert.True(FakeHost.Until(() => !Directory.Exists(job.Folder)));
        Assert.True(FakeHost.Until(() => h.Processes("supervisor.sh").Count == 0));
    }
}
