using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using CircuitRF.Design.Plugins;
using CircuitRF.Ui.Messages;
using CircuitRF.Ui.Tests.Layout.PCells;
using CircuitRF.Ui.ViewModels;
using Xunit;

namespace CircuitRF.Ui.Tests.Plugins;

/// <summary>A window plugin's session as Messages tells it: that it is starting, how far it has got, and why it
/// closed, with its last stderr lines and its log.</summary>
[Collection(AppDataRootCollection.Name)]
public sealed class WindowPluginStartAndExitTests
{
    [PythonFact]
    public async Task ACrashAfterHello_IsAWarningWithItsLastStderrLines_AndLinksItsLog()
    {
        string scratch = PluginTestKit.NewScratch();
        AppDataRoot.RedirectTo(Path.Combine(scratch, "state"));
        try
        {
            var entry = PluginTestKit.Example("window");
            var log = WorkspaceViewModel.PluginLog.Open(entry.Manifest!.Id);
            var started = PluginSession.Start(entry, PluginTestKit.Allowed(entry, scratch, "crash") with { Log = log.Write });
            Assert.True(started.Ok, started.Failure?.Sentence);
            await using var session = started.Value!;
            var ended = new TaskCompletionSource<PluginFailure>(TaskCreationOptions.RunContinuationsAsynchronously);
            session.Ended += f => ended.TrySetResult(f);
            Assert.True((await session.HelloAsync()).Ok);

            var failure = await ended.Task.WaitAsync(TimeSpan.FromSeconds(30));
            log.Dispose();
            await session.ByeAsync();   // as PluginWindows does at once on Ended: the process object is disposed
            var (level, text, file) = WorkspaceViewModel.WindowPluginEnded(entry.Manifest, failure, session.ExitCode);

            Assert.Equal(3, session.ExitCode);
            Assert.Equal(MessageLevel.Warning, level);
            Assert.Contains("exit code 3", failure.Sentence);
            Assert.StartsWith(failure.Sentence, text);   // it names the plugin itself, so no "<name>: " in front
            Assert.DoesNotContain($"{entry.Manifest.Name}: {entry.Manifest.Name}", text);
            for (int n = 1; n <= 3; n++) Assert.Contains($"crash line {n}", text);
            Assert.Equal(Path.Combine(scratch, "state", "logs", $"plugin-{entry.Manifest.Id}.log"), file);
            Assert.Contains("crash line 3", File.ReadAllText(file!));
        }
        finally { AppDataRoot.RedirectTo(null); }
    }

    /// <summary>What a plugin prints reaches Messages as short plain lines: no colour codes, no control or direction characters.</summary>
    [Fact]
    public void StderrInMessages_IsPlainAndShort()
    {
        var failure = new PluginFailure(PluginFailureKind.Exited, "Own Window closed (exit code 1).", ["\u001b[31mred\u001b[0m \u202Etxt\a\0 " + new string('x', 1000)]);
        string text = WorkspaceViewModel.WindowPluginEnded(PluginTestKit.Example("window").Manifest!, failure, 1).Text;
        string line = text.Split('\n')[1].Trim();
        Assert.StartsWith("red txt xxx", line);
        Assert.Equal(301, line.Length);
    }

    [PythonFact]
    public async Task AWindowPluginsProgress_ReachesItsSubscriber_BeforeHelloAndAfter()
    {
        var entry = PluginTestKit.Example("window");
        var started = PluginSession.Start(entry, PluginTestKit.Allowed(entry, PluginTestKit.NewScratch(), "progress", "stay"));
        Assert.True(started.Ok, started.Failure?.Sentence);
        await using var session = started.Value!;
        var seen = new List<PluginProgress>();
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        session.Progress += p => { lock (seen) seen.Add(p); if (p.Fraction is >= 1) ready.TrySetResult(); };

        Assert.True((await session.HelloAsync()).Ok);
        lock (seen) Assert.Equal("Opening the window", Assert.Single(seen).Text);   // read before hello's answer, on one reader
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(30));
        lock (seen) Assert.Equal(2, seen.Count);
    }

    [PythonFact]
    public async Task CancellingASlowStart_StopsWaitingForHello_AndEndsTheProcess()
    {
        var entry = PluginTestKit.Example("window");
        var started = PluginSession.Start(entry, PluginTestKit.Allowed(entry, PluginTestKit.NewScratch(), "slow", "stay"));
        Assert.True(started.Ok, started.Failure?.Sentence);
        var session = started.Value!;
        using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));   // what the row's Cancel does: stop, then bye
        var clock = Stopwatch.StartNew();
        var hello = await session.HelloAsync(stop.Token);
        Assert.Equal(PluginFailureKind.Cancelled, hello.Failure?.Kind);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(1.5), $"hello was waited for: {clock.Elapsed}");
        await session.ByeAsync();
        Assert.True(session.HasExited);
    }

    /// <summary>The row stays up past hello only for a plugin that said something before it, and then waits for
    /// fraction 1, a placed or open, or the end. A clear never settles it, and nothing feeds it once settled.</summary>
    [Fact]
    public void TheStartingRow_StaysUpPastHelloOnlyForAPluginThatSentProgress()
    {
        var quiet = new WorkspaceViewModel.WindowPluginStart();
        Assert.True(quiet.Hello());
        Assert.False(quiet.Progress(1, null));

        var talking = new WorkspaceViewModel.WindowPluginStart();
        Assert.False(talking.Progress(null, "Opening the window"));
        Assert.False(talking.Hello());
        Assert.False(talking.Progress(null, null));   // circuitRF's own "Simulating" ending
        Assert.False(talking.Progress(0.5, null));
        Assert.True(talking.Progress(1, null));
        Assert.False(talking.Settle());

        var placing = new WorkspaceViewModel.WindowPluginStart();
        placing.Progress(null, "Opening the window");
        placing.Hello();
        Assert.True(placing.Settle());   // its first placed or open, or its end

        var readyEarly = new WorkspaceViewModel.WindowPluginStart();
        Assert.False(readyEarly.Progress(1, "Ready"));
        Assert.True(readyEarly.Hello());
    }
}
