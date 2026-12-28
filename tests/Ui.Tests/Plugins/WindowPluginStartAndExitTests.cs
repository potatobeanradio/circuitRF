using System;
using System.IO;
using System.Threading.Tasks;
using CircuitRF.Design.Plugins;
using CircuitRF.Ui.Messages;
using CircuitRF.Ui.Tests.Layout.PCells;
using CircuitRF.Ui.ViewModels;
using Xunit;

namespace CircuitRF.Ui.Tests.Plugins;

/// <summary>A window plugin's session as Messages tells it: why it closed, with its last stderr lines and its log.</summary>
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
            var (level, text, file) = WorkspaceViewModel.WindowPluginEnded(entry.Manifest, failure, session.ExitCode);

            Assert.Equal(MessageLevel.Warning, level);
            Assert.Contains("exit code 3", failure.Sentence);
            Assert.StartsWith($"{entry.Manifest.Name}: {failure.Sentence}", text);
            for (int n = 1; n <= 3; n++) Assert.Contains($"crash line {n}", text);
            Assert.Equal(Path.Combine(scratch, "state", "logs", $"plugin-{entry.Manifest.Id}.log"), file);
            Assert.Contains("crash line 3", File.ReadAllText(file!));
        }
        finally { AppDataRoot.RedirectTo(null); }
    }
}
