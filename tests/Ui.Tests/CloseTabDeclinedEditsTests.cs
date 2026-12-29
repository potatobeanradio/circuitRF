// CloseTabDeclinedEditsTests.cs — closing a schematic or layout tab: Don't Save drops the edits, and sub-cells edited from the
// tab are asked about by name, saved or dropped with it.

using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Plugins;
using CircuitRF.Design.Schematic;
using CircuitRF.Ui.Commands;
using CircuitRF.Ui.Layout;
using CircuitRF.Ui.Schematic;
using CircuitRF.Ui.ViewModels;
using Dock.Model.Core;
using Xunit;

namespace CircuitRF.Ui.Tests;

[Collection(UserStateDirectoryCollection.Name)]
public sealed class CloseTabDeclinedEditsTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "crf-close-" + Guid.NewGuid().ToString("N")[..12]);
    private readonly WorkspaceViewModel _ws;

    public CloseTabDeclinedEditsTests()
    {
        Directory.CreateDirectory(_tmp);
        AppDataRoot.RedirectTo(Path.Combine(_tmp, "state"));
        _ws = new WorkspaceViewModel();
    }

    public void Dispose()
    {
        AppDataRoot.RedirectTo(null);
        try { Directory.Delete(_tmp, true); } catch { /* best effort */ }
    }

    private sealed class AddResistor(SchematicEditModel model) : IUiCommand
    {
        private readonly EditableComponent _r = new() { InstanceName = "R1", Symbol = SymbolKind.Resistor };
        public string Description => "Edit";
        public void Execute() => model.Components.Add(_r);
        public void Undo() => model.Components.Remove(_r);
    }

    private static void Edit(SchematicViewModel vm) => vm.UndoRedo.Execute(new AddResistor(vm.EditModel));

    private string Csch(string name)
    {
        string path = Path.Combine(_tmp, name + ".csch");
        SchematicPersistence.SaveToFile(path, new SchematicEditModel(), name);
        return path;
    }

    private SchematicDocument Open(string path)
    {
        _ws.OpenOrActivateSchematic(path);
        return _ws.ActiveSchematicDocument!;
    }

    private void CloseDeclined(SchematicDocument doc)
    {
        _ws.DiscardDockableForClose(doc);
        doc.Factory!.CloseDockable(doc);
    }

    [Fact]
    public void DontSave_DropsTheEdits_AndReopeningShowsTheFile()
    {
        string path = Csch("top");
        var doc = Open(path);
        Edit(doc.ViewModel);
        Assert.True(_ws.HasAnyDirtyWork());

        CloseDeclined(doc);
        Assert.False(_ws.HasAnyDirtyWork());
        Assert.Equal("circuitRF", _ws.WindowTitle);

        var again = Open(path);
        Assert.Empty(again.ViewModel.EditModel.Components);
        Assert.False(again.IsDirty);
    }

    /// <summary>Pushed into or popped back out of, an edited sub-cell is the closing tab's to ask about, and goes with it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnEditedSubCell_IsAskedAbout_WithAnOrphanTab(bool poppedOut)
    {
        string sub = Csch("sub");
        await _ws.NewScratchSchematicCommand.ExecuteAsync(null);
        var top = _ws.ActiveSchematicDocument!;
        var session = _ws.GetOrCreateSession(sub);
        top.PushIn(session, "X1");
        Edit(session);
        if (poppedOut) _ws.PopOutOf(top);

        Assert.False(top.HasOwnUnsavedWork);
        Assert.Equal([sub], _ws.UnsavedSubCellsOf(top));
        Assert.Equal([sub], _ws.UnsavedFiles());   // a plugin is told the cell's file, not its parent's

        CloseDeclined(top);
        Assert.False(_ws.HasAnyDirtyWork());
        Assert.Empty(_ws.UnsavedFiles());
        Assert.Empty(_ws.GetOrCreateSession(sub).EditModel.Components);
    }

    /// <summary>What a plugin is given of an open schematic has the edits not yet saved, its own and those of a cell under it, and saves nothing.</summary>
    [Fact]
    public void APluginsCopyOfASchematic_HasTheUnsavedEdits()
    {
        string path = Csch("top");
        Edit(Open(path).ViewModel);
        var front = _ws.OpenSchematicForPlugin(null)!;
        Assert.Equal(path, front.Path);
        Assert.Equal([("R1", "R", 1), ("R1", "R", 2)], front.Pins.Select(p => ((string)p!["instance"]!, (string)p["type"]!, (int)p["pin"]!)));
        Assert.All(front.Pins, p => Assert.Contains((string)p!["net"]!, front.Cnl));
        Assert.Empty(CircuitRF.Design.Plugins.PluginSchematic.FromFile(path, null).Pins);

        string repo = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(repo, "VERSION"))) repo = Path.GetDirectoryName(repo)!;
        string from = Path.Combine(repo, "examples", "Hierarchy"), ws = Path.Combine(_tmp, "ws");
        foreach (string f in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(ws, Path.GetRelativePath(from, f)))!);
            File.Copy(f, Path.Combine(ws, Path.GetRelativePath(from, f)));
        }
        string bench = Path.Combine(ws, "Bench", "schematic", "Bench.csch"), saved = CircuitRF.Design.Plugins.PluginSchematic.FromFile(bench, ws).Cnl;
        Assert.Equal(saved, _ws.OpenSchematicForPlugin(bench)!.Cnl);
        Edit(_ws.GetOrCreateSession(Path.Combine(ws, "Board", "schematic", "Board.csch")));
        Assert.NotEqual(saved, _ws.OpenSchematicForPlugin(bench)!.Cnl);
        Assert.Equal(saved, CircuitRF.Design.Plugins.PluginSchematic.FromFile(bench, ws).Cnl);
    }

    /// <summary>A plugin's <c>open</c> brings an open document forward and does not read it again; with <c>reload</c> it is read
    /// again in its own tab and place, and with <c>focus: false</c> the document in front stays there.</summary>
    [Fact]
    public async Task APluginsOpen_ReadsAnOpenDocumentAgainOnlyWithReload_InItsPlace()
    {
        string a = Csch("a"), b = Csch("b");
        var first = Open(a);
        var front = Open(b);
        var strip = (IDock)first.Owner!;
        int at = strip.VisibleDockables!.IndexOf(first);
        var model = new SchematicEditModel();
        model.Components.Add(new EditableComponent { InstanceName = "R1", Symbol = SymbolKind.Resistor });
        SchematicPersistence.SaveToFile(a, model, "a");

        Assert.Equal((null, false), await _ws.OpenForPluginAsync(new PluginOpen(a, Reload: false, Focus: false)));
        Assert.Same(first, strip.ActiveDockable);
        Assert.Empty(first.ViewModel.EditModel.Components);

        Open(b);
        Assert.Equal((null, true), await _ws.OpenForPluginAsync(new PluginOpen(a, Reload: true, Focus: false)));
        var again = Assert.Single(strip.VisibleDockables!.OfType<SchematicDocument>(), d => d.FilePath == a);
        Assert.NotSame(first, again);
        Assert.Single(again.ViewModel.EditModel.Components);
        Assert.Equal(at, strip.VisibleDockables!.IndexOf(again));
        Assert.Same(front, strip.ActiveDockable);

        Assert.Equal((null, true), await _ws.OpenForPluginAsync(new PluginOpen(a, Reload: true, Focus: true)));
        Assert.Equal(a, ((SchematicDocument)strip.ActiveDockable!).FilePath);
    }

    /// <summary><c>reload</c> on a document with unsaved changes is refused, and the changes stay.</summary>
    [Fact]
    public async Task APluginsOpen_WithReload_LeavesUnsavedChangesAlone()
    {
        string a = Csch("a");
        var doc = Open(a);
        Edit(doc.ViewModel);

        var (error, reloaded) = await _ws.OpenForPluginAsync(new PluginOpen(a, Reload: true, Focus: false));
        Assert.Equal("a.csch has unsaved changes in circuitRF, so it was not read again.", error);
        Assert.False(reloaded);
        Assert.Same(doc, _ws.ActiveSchematicDocument);
        Assert.True(doc.IsDirty);
        Assert.Single(doc.ViewModel.EditModel.Components);
    }

    /// <summary><c>reload</c> of a document whose file is gone is refused: closing the tab would lose the last copy.</summary>
    [Fact]
    public async Task APluginsOpen_WithReload_KeepsTheTabOfADeletedFile()
    {
        string a = Csch("a");
        var doc = Open(a);
        File.Delete(a);

        Assert.Equal(("a.csch is not on disk, so it was not read again.", false), await _ws.OpenForPluginAsync(new PluginOpen(a, Reload: true, Focus: false)));
        Assert.Same(doc, _ws.FindOpenDocument(a));
        Assert.NotNull((await _ws.OpenForPluginAsync(new PluginOpen(Path.Combine(_tmp, "none.clay"), Reload: false, Focus: false))).Error);
    }

    [Fact]
    public async Task SavingOnClose_WritesTheSubCell()
    {
        string sub = Csch("sub");
        await _ws.NewScratchSchematicCommand.ExecuteAsync(null);
        var top = _ws.ActiveSchematicDocument!;
        top.PushIn(_ws.GetOrCreateSession(sub), "X1");
        Edit(top.ActiveViewModel);
        _ws.PopOutOf(top);

        Assert.True(await _ws.SaveSubCellsForClose(top, null!));
        Assert.Empty(_ws.UnsavedSubCellsOf(top));
        Assert.Single(SchematicPersistence.LoadFromFile(sub).model.Components);
    }

    /// <summary>A sub-cell open in a tab of its own is that tab's to ask about, and keeps its edits when the parent closes.</summary>
    [Fact]
    public void ASubCellAnotherTabHolds_IsNotAskedAbout_NorDropped()
    {
        string sub = Csch("sub");
        var own = Open(sub);
        var top = Open(Csch("top"));
        top.PushIn(own.ViewModel, "X1");
        Edit(own.ViewModel);

        Assert.Empty(_ws.UnsavedSubCellsOf(top));
        CloseDeclined(top);
        Assert.True(own.IsDirty);
        Assert.Same(own.ViewModel, _ws.GetOrCreateSession(sub));
    }

    /// <summary>Declining a sub-cell's own tab drops its edits, though a parent tab was once pushed into it.</summary>
    [Fact]
    public void DontSaveOnTheSubCellsOwnTab_DropsIt_WhenAParentWasPoppedOutOfIt()
    {
        string sub = Csch("sub");
        var top = Open(Csch("top"));
        var session = _ws.GetOrCreateSession(sub);
        top.PushIn(session, "X1");
        Edit(session);
        _ws.PopOutOf(top);
        CloseDeclined(Open(sub));

        Assert.Empty(_ws.UnsavedSubCellsOf(top));
        Assert.False(_ws.HasAnyDirtyWork());
    }

    /// <summary>A tab's own edits are still unsaved while a clean sub-cell is on screen.</summary>
    [Fact]
    public async Task OwnEdits_CountWhilePushedIntoACleanSubCell()
    {
        await _ws.NewScratchSchematicCommand.ExecuteAsync(null);
        var top = _ws.ActiveSchematicDocument!;
        Edit(top.ViewModel);
        top.PushIn(_ws.GetOrCreateSession(Csch("sub")), "X1");

        Assert.False(top.IsDirty);
        Assert.True(top.HasOwnUnsavedWork);
        Assert.True(_ws.HasAnyDirtyWork());
    }

    [Fact]
    public void ALayoutTab_KeepsItsPoppedOutEditedSubCell()
    {
        LayoutEditorViewModel Vm(string name)
        {
            string path = Path.Combine(_tmp, name + ".clay");
            LayoutPersistence.SaveToFile(path, new LayoutView());
            return new LayoutEditorViewModel(LayoutPersistence.LoadFromFile(path), path);
        }
        var top = new LayoutDocument("top", Vm("top"));
        var sub = Vm("sub");
        top.PushIn(sub, "X1");
        sub.IsDirty = true;
        top.PopOut();
        Assert.Equal([sub], top.SubCellSessions);
        Assert.False(top.HasOwnUnsavedWork);
    }

    [Theory]
    [InlineData("amp", true, new string[0], "Save 'amp' before closing?")]
    [InlineData("amp", true, new[] { "/w/bias/schematic/bias.csch" }, "Save 'amp' and its sub-cell 'bias' before closing?")]
    [InlineData("amp", false, new[] { "/w/a.csch", "/w/b.csch" }, "Save 'a', 'b', edited inside 'amp', before closing?")]
    public void ThePrompt_NamesTheSubCells(string label, bool own, string[] subs, string expected)
        => Assert.Equal(expected, WorkspaceViewModel.ClosePromptMessage(label, own, subs));
}
