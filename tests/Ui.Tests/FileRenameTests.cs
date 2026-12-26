using System.Text.Json.Nodes;
using CircuitRF.Design.ThreeD;
using CircuitRF.Ui.Layout;
using CircuitRF.Ui.Schematic;
using CircuitRF.Ui.ViewModels;
using Dock.Model.Core;
using Xunit;

namespace CircuitRF.Ui.Tests;

/// <summary>Rename and Duplicate on a .ctech, a .cmat and a Touchstone file (issue 142).</summary>
[Collection(CellStatGlobalsCollection.Name)]
public sealed class FileRenameTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "crf-rename-" + Guid.NewGuid().ToString("N")[..8]);
    private string Ws(string name) => Path.Combine(_root, name);

    public void Dispose()
    {
        WorkspaceRootFinder.InvalidateCache();
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private string Write(string path, string text)
    {
        string full = Path.Combine(_root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
        return full;
    }

    private JsonNode Read(string path) => JsonNode.Parse(File.ReadAllText(Path.Combine(_root, path)))!;

    private static MoveRewriteResult Rename(string old, string stem, params string[] open)
    {
        WorkspaceRootFinder.InvalidateCache();
        var result = WorkspaceFileRename.Rename(WorkspaceFileRename.Prepare(old, open), WorkspaceFileRename.Sibling(old, stem));
        Assert.Empty(result.Failures);
        return result;
    }

    [Fact]
    public void ATechnology_IsFollowedInEveryOpenWorkspace_AndOnlyWhereItIsThatFile()
    {
        string tech = Write("a/tech/board.ctech", """{"Name":"board"}""");
        Write("a/.cws", """{"DefaultTechRef":"tech/board.ctech"}""");
        Write("a/Amp/layout/Amp.clay", """{"TechRef":"../../tech/board.ctech"}""");
        Write("a/Amp/schematic/Amp.csch", """{"TechRef":"../../tech/board.ctech"}""");
        Write("a/Amp/3d/Amp.c3d", """{"TechRef":"../../tech/board.ctech"}""");

        // Open beside it: one layout on a's file, and one on its OWN file of the same name.
        string own = Write("b/tech/board.ctech", """{"Name":"board"}""");
        Write("b/.cws", """{"DefaultTechRef":"tech/board.ctech"}""");
        Write("b/Own/layout/Own.clay", """{"TechRef":"../../tech/board.ctech"}""");
        Write("b/Far/layout/Far.clay", """{"TechRef":"../../../a/tech/board.ctech"}""");

        // Not open.
        Write("c/.cws", "{}");
        string closed = Write("c/X/layout/X.clay", """{"TechRef":"../../../a/tech/board.ctech"}""");
        string closedText = File.ReadAllText(closed);

        var result = Rename(tech, "RO4350", Ws("a"), Ws("b"));

        Assert.Equal("tech/RO4350.ctech", Read("a/.cws")["DefaultTechRef"]!.GetValue<string>());
        foreach (string f in new[] { "a/Amp/layout/Amp.clay", "a/Amp/schematic/Amp.csch", "a/Amp/3d/Amp.c3d" })
            Assert.Equal("../../tech/RO4350.ctech", Read(f)["TechRef"]!.GetValue<string>());
        Assert.Equal("../../../a/tech/RO4350.ctech", Read("b/Far/layout/Far.clay")["TechRef"]!.GetValue<string>());
        Assert.Equal(5, result.RewrittenFiles.Count);

        Assert.Equal("tech/board.ctech", Read("b/.cws")["DefaultTechRef"]!.GetValue<string>());
        Assert.Equal("../../tech/board.ctech", Read("b/Own/layout/Own.clay")["TechRef"]!.GetValue<string>());
        Assert.True(File.Exists(own));
        Assert.Equal(closedText, File.ReadAllText(closed));

        // Its Name was the file's, so it follows; from b it is somebody else's file.
        Assert.Equal("RO4350", Read("a/tech/RO4350.ctech")["Name"]!.GetValue<string>());
        Assert.NotNull(WorkspaceFileRename.WhyNotRename(Path.Combine(_root, "a/tech/RO4350.ctech"), Ws("b")));
        Assert.Null(WorkspaceFileRename.WhyNotRename(Path.Combine(_root, "a/tech/RO4350.ctech"), Ws("a")));
    }

    [Fact]
    public void AMaterialLibrary_IsFollowedByTechnologiesAndWireBonds()
    {
        string cmat = Write("a/tech/metals.cmat", "{}");
        Write("a/.cws", "{}");
        Write("a/tech/board.ctech", """{"Name":"board","MaterialLibraries":["generic.cmat","metals.cmat"]}""");
        Write("a/Amp/schematic/Amp.csch",
              """{"Components":[{"Symbol":"WBond","Parameters":[{"Name":"MaterialLibrary","Expression":"\"../../tech/metals.cmat\""}]}]}""");

        Rename(cmat, "wire", Ws("a"));

        Assert.Equal(["generic.cmat", "wire.cmat"], Read("a/tech/board.ctech")["MaterialLibraries"]!.AsArray().Select(n => n!.GetValue<string>()));
        Assert.Equal("\"../../tech/wire.cmat\"",
            Read("a/Amp/schematic/Amp.csch")["Components"]![0]!["Parameters"]![0]!["Expression"]!.GetValue<string>());
    }

    [Fact]
    public void ATouchstone_IsFollowedByEveryDocumentThatUsesIt()
    {
        string snp = Write("a/data/amp.s2p", "# GHz S MA R 50\n");
        string full = JsonValue.Create(snp)!.ToJsonString();
        Write("a/.cws", """{"KnownFiles":["data/amp.s2p","data/other.s2p"]}""");
        Write("a/T/schematic/T.csch",
              """{"Components":[{"Symbol":"Snp","Parameters":[{"Name":"File","Expression":"data/amp.s2p"}]},{"Symbol":"Snp","Parameters":[{"Name":"File","Expression":"\"data/amp.s2p\""}]}]}""");
        Write("a/T.cdd", $$"""{"SelectedDataSource":{{full}},"SourceAliases":{"run.npy":"run",{{full}}:"amp"},"Tabs":[{"Plots":[{"Traces":[{"SourcePath":{{full}},"Expression":"amp..S(1,1)"}]}]}]}""");
        Write("a/m.csmith", """{"Elements":[{"FileRef":"data/amp.s2p"}],"Overlays":[{"SourceKind":"CubeRef","Source":"HB1.V"}]}""");
        Write("a/m.cmc", """{"Steps":[{"Sources":["data/amp.s2p","data/*.s2p"]}]}""");
        Write("a/m.charm", """{"Embedding":{"S2pIn":"data/amp.s2p"}}""");
        Write("a/m.cchain", """{"Stages":[{"Part":"SnP","Parameters":{"File":"data/amp.s2p"}}]}""");

        Rename(snp, "pa", Ws("a"));

        string now = Path.Combine(_root, "a", "data", "pa.s2p");
        Assert.Equal(["data/pa.s2p", "data/other.s2p"], Read("a/.cws")["KnownFiles"]!.AsArray().Select(n => n!.GetValue<string>()));
        var parts = Read("a/T/schematic/T.csch")["Components"]!;
        Assert.Equal("data/pa.s2p", parts[0]!["Parameters"]![0]!["Expression"]!.GetValue<string>());
        Assert.Equal("\"data/pa.s2p\"", parts[1]!["Parameters"]![0]!["Expression"]!.GetValue<string>());

        var cdd = Read("a/T.cdd");
        Assert.Equal(now, cdd["SelectedDataSource"]!.GetValue<string>());
        Assert.Equal(["run.npy", now], cdd["SourceAliases"]!.AsObject().Select(kv => kv.Key));
        Assert.Equal("amp", cdd["SourceAliases"]![now]!.GetValue<string>());   // the name expressions use
        Assert.Equal(now, cdd["Tabs"]![0]!["Plots"]![0]!["Traces"]![0]!["SourcePath"]!.GetValue<string>());

        Assert.Equal("data/pa.s2p", Read("a/m.csmith")["Elements"]![0]!["FileRef"]!.GetValue<string>());
        Assert.Equal("HB1.V", Read("a/m.csmith")["Overlays"]![0]!["Source"]!.GetValue<string>());
        Assert.Equal("data/pa.s2p", Read("a/m.cmc")["Steps"]![0]!["Sources"]![0]!.GetValue<string>());
        Assert.Equal("data/pa.s2p", Read("a/m.charm")["Embedding"]!["S2pIn"]!.GetValue<string>());
        Assert.Equal("data/pa.s2p", Read("a/m.cchain")["Stages"]![0]!["Parameters"]!["File"]!.GetValue<string>());
    }

    [Fact]
    public void AFinished3DRun_StaysCurrent_WhenItsTechnologyIsRenamed()
    {
        Write("a/.cws", "{}");
        string tech = Path.Combine(_root, "a", "tech", "board.ctech");
        Directory.CreateDirectory(Path.GetDirectoryName(tech)!);
        var t = StarterTechnologies.Pcb2Layer();
        t.Name = "board";
        TechPersistence.SaveToFile(tech, t);
        string view = Path.Combine(_root, "a", "Amp", "3d", "Amp.c3d");
        Directory.CreateDirectory(Path.GetDirectoryName(view)!);
        C3dPersistence.SaveToFile(view, new C3dDocument { TechRef = "../../tech/board.ctech" });
        string run = Path.Combine(_root, "a", "results", "Amp Setup1");
        WorkspaceRootFinder.InvalidateCache();
        C3dRunInputs.Take(C3dPersistence.LoadFromFile(view), view, [tech]).KeepIn(run);
        Assert.False(C3dRunDocument.Check(run, C3dPersistence.LoadFromFile(view), view)!.Stale);

        Rename(tech, "RO4350", Ws("a"));

        Assert.False(C3dRunDocument.Check(run, C3dPersistence.LoadFromFile(view), view)!.Stale);
    }

    [Fact]
    public void ADuplicate_IsBesideTheOriginal_WithItsOwnName_AndNeverOverwrites()
    {
        string tech = Write("a/tech/board.ctech", """{"Name":"My board"}""");
        string stem = WorkspaceFileRename.CopyStem(tech);
        string copy = WorkspaceFileRename.Sibling(tech, stem);
        WorkspaceFileRename.Duplicate(tech, copy);
        Assert.Equal("board_copy", Read("a/tech/board_copy.ctech")["Name"]!.GetValue<string>());
        Assert.Equal("My board", Read("a/tech/board.ctech")["Name"]!.GetValue<string>());
        Assert.Equal("board_copy2", WorkspaceFileRename.CopyStem(tech));
        Assert.Throws<IOException>(() => WorkspaceFileRename.Duplicate(tech, copy));
    }

    /// <summary>The open tabs follow the rename, and none of them is left with unsaved changes.</summary>
    [Fact]
    public void OpenDocuments_FollowTheRename_AndStayClean() => OneThread.Run(async () =>
    {
        Write("a/.cws", """{"DefaultTechRef":"tech/board.ctech"}""");
        string tech = Path.Combine(_root, "a", "tech", "board.ctech");
        Directory.CreateDirectory(Path.GetDirectoryName(tech)!);
        TechPersistence.SaveToFile(tech, StarterTechnologies.Pcb2Layer());
        string named  = Path.Combine(_root, "a", "named.clay");     // names the technology
        string follow = Path.Combine(_root, "a", "follow.clay");    // follows the workspace default
        string sch    = Path.Combine(_root, "a", "s.csch");
        LayoutPersistence.SaveToFile(named, new LayoutView { TechRef = "tech/board.ctech" });
        LayoutPersistence.SaveToFile(follow, new LayoutView());
        SchematicPersistence.SaveToFile(sch, new SchematicEditModel { TechRef = "tech/board.ctech" });
        WorkspaceRootFinder.InvalidateCache();

        var shell = new WorkspaceViewModel { CurrentWorkspacePath = Path.Combine(_root, "a", ".cws") };
        var tabs = Tabs(shell);
        foreach (string f in new[] { tech, named, follow, sch }) shell.OpenDocumentByPath(f);
        for (int i = 0; i < 200 && tabs.Count < 4; i++) await Task.Delay(10);
        Assert.Equal(new[] { tech, named, follow, sch }.Order(), tabs.Keys.Order());

        string renamed = WorkspaceFileRename.Sibling(tech, "RO4350");
        await shell.RenameFileToAsync(tech, renamed);

        Assert.Equal(new[] { renamed, named, follow, sch }.Order(), tabs.Keys.Order());
        Assert.False(shell.HasAnyDirtyWork());
        Assert.Equal(renamed, WorkspaceViewModel.RenamableTabFile(tabs[renamed]));   // the tab menu's Rename… and Duplicate…
        Assert.Null(WorkspaceViewModel.RenamableTabFile(tabs[named]));
        Assert.DoesNotContain(tabs.Values, d => d.Title?.StartsWith('•') == true);
        foreach (string clay in new[] { named, follow })
            Assert.Equal(renamed, ((LayoutDocument)tabs[clay]).ViewModel.ResolvedTechPath);
    });

    private static Dictionary<string, IDockable> Tabs(WorkspaceViewModel shell)
        => (Dictionary<string, IDockable>)typeof(WorkspaceViewModel)
            .GetField("_openDocsByPath", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(shell)!;

    /// <summary>Runs the shell's asynchronous work on one thread, as the application's UI thread does.</summary>
    private sealed class OneThread : SynchronizationContext
    {
        private readonly System.Collections.Concurrent.BlockingCollection<(SendOrPostCallback, object?)> _queue = [];
        public override void Post(SendOrPostCallback d, object? state) => _queue.Add((d, state));

        public static void Run(Func<Task> work)
        {
            var before = Current;
            var context = new OneThread();
            SetSynchronizationContext(context);
            try
            {
                var task = work();
                while (!task.IsCompleted)
                    if (context._queue.TryTake(out var next, 20)) next.Item1(next.Item2);
                task.GetAwaiter().GetResult();
            }
            finally { SetSynchronizationContext(before); }
        }
    }
}
