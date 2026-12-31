using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using CircuitRF.Design.Plugins;
using CircuitRF.Ui.Plugins;
using Xunit;

namespace CircuitRF.Ui.Tests.Plugins;

/// <summary>
/// DOH-3's one permanent test (X1): a plugin document changed through every parameter kind and a state the plugin owns,
/// saved, closed, reopened and undone, gives back the same document. It runs the window's own pieces with no window —
/// the panel controller, the undo history and the one document writer the window and <c>plugin run</c> share — against
/// a fake plugin, so what breaks here is the round trip and nothing else.
/// </summary>
public class PluginDocumentRoundTripTests
{
    private static readonly PluginManifest Manifest = PluginManifestReader.Read("""
        { "apiVersion": 2, "id": "t.doc", "name": "Doc Test", "version": "1",
          "run": { "python": { "entry": "x.py" } }, "kind": "panel",
          "document": { "extension": ".ctest", "name": "Test design" },
          "params": [
            { "name": "q",   "kind": "quantity", "unit": "Hz", "default": "1 GHz" },
            { "name": "n",   "kind": "int", "default": 1 },
            { "name": "r",   "kind": "real", "default": 0.5, "min": 0, "max": 1, "control": "slider", "step": 0.1 },
            { "name": "b",   "kind": "bool", "default": false },
            { "name": "s",   "kind": "string", "default": "a" },
            { "name": "c",   "kind": "choice", "options": ["x", "y"], "default": "x" },
            { "name": "t",   "kind": "table", "columns": [ { "name": "id", "kind": "string" }, { "name": "z", "kind": "quantity", "unit": "Ohm", "default": "50 Ohm" } ],
              "default": [["m", "50 Ohm"]] },
            { "name": "ref", "kind": "document" },
            { "name": "out", "kind": "readout" }
          ] }
        """).Manifest!;

    /// <summary>A plugin that returns no state for an update and counts a <c>bump</c> action into its state.</summary>
    private sealed class Fake : IPluginPanelSession
    {
        public JsonObject? LastParams;
        public event Action<PluginProgress>? Progress { add { } remove { } }
        public event Action<PluginFailure>? Ended { add { } remove { } }
        public PluginFailure? Fatal => null;
        public string StagingDirectory => Path.GetTempPath();
        public Task<PluginOutcome<PluginHello>> HelloAsync(CancellationToken ct = default) => Task.FromResult(PluginOutcome<PluginHello>.Of(new PluginHello(2)));
        public Task<PluginOutcome<PluginReply>> UpdateAsync(JsonObject p, CancellationToken ct = default) => UpdateAsync(p, null, ct);
        public Task<PluginOutcome<PluginReply>> UpdateAsync(JsonObject p, JsonNode? state, CancellationToken ct = default) { LastParams = p; return Reply(null); }
        public Task<PluginOutcome<PluginReply>> ActionAsync(string name, JsonObject p, CancellationToken ct = default) => ActionAsync(name, p, null, ct);
        public Task<PluginOutcome<PluginReply>> ActionAsync(string name, JsonObject p, JsonNode? state, CancellationToken ct = default)
            => Reply(new JsonObject { ["bumps"] = ((state as JsonObject)?["bumps"]?.GetValue<int>() ?? 0) + 1 });
        public Task<PluginOutcome<PluginReply>> EventAsync(string v, string k, JsonObject f, JsonObject p, CancellationToken ct = default) => Reply(null);
        public Task<PluginOutcome<PluginPlaced>> CommitAsync(JsonObject p, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> SettledAsync(TimeSpan within) => Task.FromResult(true);
        public Task ByeAsync() => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        private static Task<PluginOutcome<PluginReply>> Reply(JsonNode? state)
            => Task.FromResult(PluginOutcome<PluginReply>.Of(new PluginReply(new JsonObject(), new JsonObject(), [], new JsonObject(), null)
               { HasState = state is not null, State = state }));
    }

    [Fact]
    public async Task SavedClosedReopenedAndUndone_ThroughEveryKind_GivesTheSameDocument()
    {
        string dir = Directory.CreateTempSubdirectory("crf-doh3-").FullName;
        try
        {
            string other = Path.Combine(dir, "other.ctest"), path = Path.Combine(dir, "main.ctest");
            PluginDocument.Write(other, Manifest, new Dictionary<string, string> { ["s"] = "the other" }, null);
            var clock = DateTime.UtcNow;
            var gate = new object();

            (PluginPanelController C, PluginDocumentHistory H, Fake F) Open(PluginDocumentContent? doc, string? at)
            {
                var fake = new Fake();
                var c = new PluginPanelController(Manifest, () => PluginOutcome<IPluginPanelSession>.Of(fake), new PluginPanelOptions
                {
                    Debounce = TimeSpan.FromMilliseconds(1), Post = a => { lock (gate) a(); },
                    Initial = doc?.Texts, InitialState = doc?.State, DocumentPath = at,
                });
                // A step per change: the clock moves on further than the coalescing window each time it is read.
                var h = new PluginDocumentHistory(c, () => clock = clock.AddSeconds(10));
                c.Open();
                return (c, h, fake);
            }

            var (c1, h1, f1) = Open(null, path);
            await Settle(c1);
            var start = c1.Snapshot();

            var edits = new (string Name, string Text)[]
            {
                ("q", "2.4 GHz"), ("n", "7"), ("r", "0.8"), ("b", "true"), ("s", "hello"), ("c", "y"),
                ("t", PluginParams.TableText([["m", "25 Ohm"], ["p", "12.5 Ohm"]])), ("ref", "other.ctest"),
            };
            foreach (var (name, text) in edits) { c1.SetValue(name, text); await Settle(c1); }
            h1.MarkBoundary();
            c1.RunAction("bump");
            await Settle(c1);
            Assert.Equal(1, c1.DocumentState?["bumps"]?.GetValue<int>());
            Assert.Equal("the other", f1.LastParams?["ref"]?["params"]?["s"]?.GetValue<string>());   // the other document's content is sent
            int undone = 0;
            while (h1.CanUndo) { h1.Undo(); undone++; }
            await Settle(c1);
            Assert.Equal(edits.Length + 1, undone);   // one step per kind, and one for the action's state
            Assert.True(c1.Snapshot().SameAs(start), "undoing every step did not give back the new document");
            while (h1.CanRedo) h1.Redo();
            await Settle(c1);
            var edited = c1.Snapshot();
            Assert.Equal(1, edited.State?["bumps"]?.GetValue<int>());

            PluginDocument.Write(path, Manifest, edited.Values, edited.State);
            h1.MarkSaved();
            Assert.False(h1.IsDirty);
            string bytes = File.ReadAllText(path);
            await c1.CloseAsync();

            var (read, error) = PluginDocument.Read(path);
            Assert.Null(error);
            var (c2, h2, _) = Open(PluginDocument.Against(read!, Manifest), path);
            await Settle(c2);
            Assert.True(c2.Snapshot().SameAs(edited), "the reopened document differs from the saved one");
            Assert.False(h2.IsDirty);

            foreach (var (name, _) in edits) { c2.SetValue(name, PluginParams.DefaultText(Manifest.Params.First(p => p.Name == name))); await Settle(c2); }
            Assert.True(h2.IsDirty);
            while (h2.CanUndo) h2.Undo();
            await Settle(c2);
            Assert.True(c2.Snapshot().SameAs(edited), "undo after reopening did not give back the saved document");
            Assert.False(h2.IsDirty);
            var again = c2.Snapshot();
            Assert.Equal(bytes, PluginDocument.Serialize(Manifest, again.Values, again.State));
            await c2.CloseAsync();
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    /// <summary>Another type of document: what the types share is kept, what only the new one has starts from its defaults, and one undo brings all of it back.</summary>
    [Fact]
    public async Task AnotherTypeKeepsWhatIsShared_AndOneUndoBringsTheRestBack()
    {
        var m = PluginManifestReader.Read("""
            { "apiVersion": 6, "id": "t.types", "name": "Types", "version": "1", "run": { "python": { "entry": "x.py" } }, "kind": "panel",
              "document": { "extension": ".ttt", "name": "T" },
              "params": [ { "name": "k", "kind": "choice", "options": ["one", "two"], "default": "one", "documentType": true },
                { "name": "both", "kind": "int", "default": 1 }, { "name": "second", "kind": "int", "default": 2, "for": { "k": ["two"] } } ] }
            """).Manifest!;
        var c = new PluginPanelController(m, () => PluginOutcome<IPluginPanelSession>.Of(new Fake()), new PluginPanelOptions
        {
            Debounce = TimeSpan.FromMilliseconds(1), Post = a => a(), Initial = new Dictionary<string, string> { ["both"] = "7", ["second"] = "5" },
        });
        var h = new PluginDocumentHistory(c);
        c.Open();
        await Settle(c);
        c.SetValue("k", "two");
        await Settle(c);
        Assert.Equal(("7", "2"), (c.Value("both"), c.Value("second")));
        h.Undo();
        Assert.Equal(("one", "7", "5", false), (c.Value("k"), c.Value("both"), c.Value("second"), h.CanUndo));
        await c.CloseAsync();
    }

    private static async Task Settle(PluginPanelController c)
    {
        await Task.Delay(30);
        for (int i = 0; i < 200 && c.State.InFlight; i++) await Task.Delay(10);
        await Task.Delay(10);
    }
}
