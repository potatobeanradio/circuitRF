using System.Text.Json.Nodes;
using Xunit;

namespace CircuitRF.Ui.Tests;

// The document tab's Save As Cell / Save As View in New Workspace… (NewWorkspaceFromCell). The source is a copy of the
// shipped Hierarchy example — Bench's schematic places Board, Board's schematic and layout place Pad, Board's 3D view
// places its own layout, Assembly and Launch are unrelated — so every claim is about which of those files arrive.
[Collection(CellStatGlobalsCollection.Name)]
public sealed class NewWorkspaceFromCellTests : IDisposable
{
    private readonly string _root;
    private readonly string _ws;
    private readonly string _out;

    public NewWorkspaceFromCellTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "crf_nwfc_" + Guid.NewGuid().ToString("N")[..8]);
        _ws   = Path.Combine(_root, "Hierarchy");
        _out  = Path.Combine(_root, "out");
        CopyTree(Path.Combine(RepoRoot(), "examples", "Hierarchy"), _ws);
        Directory.CreateDirectory(_out);
        WorkspaceRootFinder.InvalidateCache();
    }

    public void Dispose()
    {
        WorkspaceRootFinder.InvalidateCache();
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    [Fact]
    public void ViewOfASchematic_CarriesItsPlacedCellsSymbolsAndSchematics_AndNothingElse()
    {
        var r = NewWorkspaceFromCell.Create(Path.Combine(_ws, "Bench", "schematic", "Bench.csch"),
                                            NewWorkspaceScope.View, _out, "Shared");

        Assert.Equal(
            ["Bench/.ccell", "Bench/schematic/Bench.csch",
             "Board/.ccell", "Board/schematic/Board.csch", "Board/symbol/Board.csym",
             "Pad/.ccell", "Pad/schematic/Pad.csch", "Pad/symbol/Pad.csym"],
            Relative(r));
        Assert.Equal(Path.Combine(r.WorkspaceDir, "Bench", "schematic", "Bench.csch"), r.DocumentPath);
        Assert.Null(WorkspacePersistence.LoadFromFile(r.CwsPath).DefaultTechRef);   // no layout: no technology
    }

    [Fact]
    public void WholeCell_CarriesEveryViewTheTechnologyAndItsMaterialLibrary_ButNotUnplacedCells()
    {
        var r = NewWorkspaceFromCell.Create(Path.Combine(_ws, "Board", "layout", "Board.clay"),
                                            NewWorkspaceScope.Cell, _out, "Shared");

        var files = Relative(r);
        Assert.Contains("Board/3d/Board.c3d", files);
        Assert.Contains("Board/layout/Board.clay", files);
        Assert.Contains("Pad/layout/Pad.clay", files);
        Assert.Contains("tech/pcb-2layer_RO4350B_20mil_1oz.ctech", files);
        Assert.Contains("tech/generic-materials.cmat", files);
        Assert.DoesNotContain(files, f => f.StartsWith("Launch/") || f.StartsWith("Assembly/") || f.StartsWith("Bench/"));
        Assert.Equal("tech/pcb-2layer_RO4350B_20mil_1oz.ctech", WorkspacePersistence.LoadFromFile(r.CwsPath).DefaultTechRef);
    }

    [Fact]
    public void FromACellRow_CarriesWhatTheTabsCellItemCarries_AndOpensThePrimarySchematic()
    {
        var fromTab = NewWorkspaceFromCell.Create(Path.Combine(_ws, "Board", "layout", "Board.clay"),
                                                  NewWorkspaceScope.Cell, _out, "FromTab");
        var fromRow = NewWorkspaceFromCell.CreateFromCell(Path.Combine(_ws, "Board"), _out, "FromRow");

        Assert.Equal(Relative(fromTab), Relative(fromRow));
        Assert.Equal(Path.Combine(fromRow.WorkspaceDir, "Board", "schematic", "Board.csch"), fromRow.DocumentPath);
    }

    [Fact]
    public void ViewOfALayout_CarriesTheSameNamedSetupAndWireBondDesign_NotAnotherSetup()
    {
        string em = Path.Combine(_ws, "Board", "em");
        Directory.CreateDirectory(em);
        File.WriteAllText(Path.Combine(em, "Board.cem"), """{ "FormatVersion": 1, "Name": "Board", "LayoutRef": "Board/layout/Board.clay" }""");
        File.WriteAllText(Path.Combine(em, "Other.cem"), """{ "FormatVersion": 1, "Name": "Other", "LayoutRef": "Board/layout/Board.clay" }""");
        File.WriteAllText(Path.Combine(_ws, "Board", "layout", "Board.wBond"), """{ "FormatVersion": 1 }""");

        var r = NewWorkspaceFromCell.Create(Path.Combine(_ws, "Board", "layout", "Board.clay"),
                                            NewWorkspaceScope.View, _out, "Shared");

        var files = Relative(r);
        Assert.Contains("Board/em/Board.cem", files);
        Assert.Contains("Board/layout/Board.wBond", files);
        Assert.DoesNotContain("Board/em/Other.cem", files);
        Assert.DoesNotContain("Board/3d/Board.c3d", files);
    }

    [Fact]
    public void AnOutsideFileIsCopiedInAndRepointed_AndOnlyTheKitsAndLibrariesUsedAreReferenced()
    {
        Directory.CreateDirectory(Path.Combine(_root, "shared"));
        File.WriteAllText(Path.Combine(_root, "shared", "dut.s2p"), "# GHz S MA R 50\n1 0 0 1 0 1 0 0 0\n");
        foreach (var kit in new[] { "KitA", "KitB", "LibX", "LibY" }) Directory.CreateDirectory(Path.Combine(_root, "kits", kit));

        string bench = Path.Combine(_ws, "Bench", "schematic", "Bench.csch");
        var doc = JsonNode.Parse(File.ReadAllText(bench))!;
        doc["Components"]!.AsArray().Add(JsonNode.Parse("""{ "InstanceName": "S1", "Parameters": [ { "Name": "File", "Value": "../shared/dut.s2p" } ] }"""));
        doc["Components"]!.AsArray().Add(JsonNode.Parse("""{ "InstanceName": "R1", "CellRef": "pdk://KitA/res" }"""));
        doc["Components"]!.AsArray().Add(JsonNode.Parse("""{ "InstanceName": "U1", "Parameters": [ { "Name": "File", "Value": "vendorlib://LibX/part.lib" } ] }"""));
        File.WriteAllText(bench, doc.ToJsonString());

        var cws = WorkspacePersistence.LoadFromFile(Path.Combine(_ws, ".cws"));
        cws.PdkRefs = [new() { Provider = "KitA", Path = Path.Combine(_root, "kits", "KitA") },
                       new() { Provider = "KitB", Path = Path.Combine(_root, "kits", "KitB") }];
        cws.VendorLibraries = [new() { Name = "LibX", Path = Path.Combine(_root, "kits", "LibX") },
                               new() { Name = "LibY", Path = Path.Combine(_root, "kits", "LibY") }];
        WorkspacePersistence.SaveToFile(Path.Combine(_ws, ".cws"), cws);

        var r = NewWorkspaceFromCell.Create(bench, NewWorkspaceScope.View, _out, "Shared");

        Assert.Contains("external/dut.s2p", Relative(r));
        Assert.Contains("\"external/dut.s2p\"", File.ReadAllText(r.DocumentPath));
        var made = WorkspacePersistence.LoadFromFile(r.CwsPath);
        Assert.Equal(["KitA"], made.PdkRefs!.Select(k => k.Provider));
        Assert.Equal(["LibX"], made.VendorLibraries!.Select(l => l.Name));
    }

    [Fact]
    public void ADestinationInsideTheSourceWorkspace_IsRefusedAndNothingIsWritten()
    {
        Assert.Throws<ArgumentException>(() => NewWorkspaceFromCell.Create(
            Path.Combine(_ws, "Bench", "schematic", "Bench.csch"), NewWorkspaceScope.Cell, _ws, "Inner"));
        Assert.False(Directory.Exists(Path.Combine(_ws, "Inner")));
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static List<string> Relative(NewWorkspaceFromCellResult r) =>
        [.. r.CopiedFiles.Select(f => Path.GetRelativePath(r.WorkspaceDir, f).Replace('\\', '/')).Order(StringComparer.Ordinal)];

    private static void CopyTree(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var f in Directory.EnumerateFiles(from)) File.Copy(f, Path.Combine(to, Path.GetFileName(f)));
        foreach (var d in Directory.EnumerateDirectories(from)) CopyTree(d, Path.Combine(to, Path.GetFileName(d)));
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "circuitRF.slnx"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }
}
