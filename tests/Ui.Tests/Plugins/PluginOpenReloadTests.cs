using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CircuitRF.Design.Plugins;
using Xunit;

namespace CircuitRF.Ui.Tests.Plugins;

/// <summary>
/// A window plugin's <c>open</c> carries <c>reload</c> and <c>focus</c> to the window, and its answer says <c>reloaded</c>
/// when the window read the document again. The window's side is <c>CloseTabDeclinedEditsTests.APluginsOpen_…</c>.
/// </summary>
[Collection(AppDataRootCollection.Name)]   // gate 6 runs the same plugin, and one instance runs at a time
public class PluginOpenReloadTests
{
    [PythonAndGitFact]
    public async Task OpenCarriesReloadAndFocus_AndTheAnswerSaysReloaded()
    {
        var entry = PluginTestKit.Example("window");
        var asked = new List<PluginOpen>();
        var options = PluginTestKit.Allowed(entry, PluginTestKit.NewScratch(), "reload") with
        {
            WindowOpen = open =>
            {
                lock (asked) asked.Add(open);
                return Task.FromResult<(string?, bool)>((null, open.Reload));
            },
        };
        try
        {
            var started = PluginWindows.Start(entry, options);
            Assert.True(started.Ok, started.Failure?.Sentence);
            var ended = new TaskCompletionSource<PluginFailure>(TaskCreationOptions.RunContinuationsAsynchronously);
            started.Value!.Ended += f => ended.TrySetResult(f);
            Assert.True((await started.Value.HelloAsync()).Ok);

            var tail = (await ended.Task.WaitAsync(TimeSpan.FromSeconds(30))).StderrTail;
            Assert.Equal([(false, true), (true, false)], asked.Select(o => (o.Reload, o.Focus)));
            Assert.All(asked, o => Assert.Equal("a.clay", Path.GetFileName(o.Path)));
            Assert.Contains(tail, l => l.StartsWith("open: ") && l.Contains("openReply") && !l.Contains("reloaded"));
            Assert.Contains(tail, l => l.StartsWith("reload: ") && l.Contains("\"reloaded\": true"));
        }
        finally
        {
            PluginWindows.CloseAll();
        }
    }
}
