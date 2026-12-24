// brief-pk-2-process-kit-folder.md — a process kit folder, a workspace designing on one (referenced, never copied), a
// published device placed and run, the passives taking the kit's stackup, and a moved kit repaired by adding it again.
// The kit is invented: the shipped GaAs technology with its MIM dielectric changed so the kit's stackup is recognisable,
// and the Model Composer example's FET as its one device.

using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using CircuitRF.Core.Netlist;
using CircuitRF.Design.Cells;
using CircuitRF.Design.Layout;
using CircuitRF.Design.ProcessKits;
using CircuitRF.Design.Schematic;
using CircuitRF.Design.Symbol;
using CircuitRF.Design.VendorLibraries;
using CircuitRF.Design.VendorLibraries.ModelLibrary;
using CircuitRF.Design.Workspace;
using CircuitRF.Engine;
using CircuitRF.Core.Elaboration;
using Xunit;

namespace CircuitRF.Ui.Tests.ProcessKits;

public sealed class Pk2ProcessKitFolderTests : IDisposable
{
    private const string Kit = "ExampleProcess";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "crf-pk2-" + Guid.NewGuid().ToString("N")[..12]);

    public Pk2ProcessKitFolderTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { /* best effort */ } }

    /// <summary>The invented kit, with FET-A published as a library part.</summary>
    private string MakeKit(string? at = null)
    {
        string kit = at ?? Path.Combine(_dir, Kit);
        var made = CircuitRF.Design.ProcessKits.ProcessKits.Create(kit, Kit, "mmic-GaAs_2LM_100um");
        string cmodel = Path.Combine(made.ModelsDir, "fet-a.cmodel");
        File.Copy(Path.Combine(RepoRoot(), "examples", "Model Composer", "synthetic-gan", "gan_4x125.cmodel"), cmodel);

        var tech = TechPersistence.LoadFromFile(made.CtechPath);
        tech.Stackup.Layers.First(l => l.Name == "MIM Dielectric").Epsr = 7.5;   // the kit's own, so its use is visible
        tech.Devices =
        [
            new ProcessDevice
            {
                Name = "FET-A", Kind = "Fet", Terminals = ["G", "D", "S", "T"], Model = "models/fet-a.cmodel",
                Parameters = [new ProcessDeviceParameter { Name = "NOF", Instance = "N", Default = 4, Min = 2, Max = 8, Step = 2 }],
            },
        ];
        TechPersistence.SaveToFile(made.CtechPath, tech);

        var source = ModelCellFromModel.Open(cmodel, out string? why) ?? throw new InvalidOperationException(why);
        using var staged = ModelCellFromModel.Stage(source);
        var published = ModelLibraryExport.Export(staged.CellDir,
            new ExportOptions { LibraryDir = kit, Category = CircuitRF.Design.ProcessKits.ProcessKits.DevicesCategory, PartNumber = "FET-A" });
        Assert.True(published.Succeeded, published.Refusal);
        return kit;
    }

    private static EditableComponent PlacedFet(int fingers)
    {
        var c = new EditableComponent
        {
            InstanceName = "X1", Symbol = SymbolKind.Generic,
            CellRef = VendorModelRefs.RefFor(Kit, CircuitRF.Design.ProcessKits.ProcessKits.DevicesCategory + "/FET-A"),
        };
        c.Parameters.Add(new EditableParameter { Name = "N", Expression = fingers.ToString(CultureInfo.InvariantCulture) });
        return c;
    }

    // ── R-pk2-5 ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void NewProcessKit_CreatesAKit_AndIsKitTellsItFromAWorkspaceAndAnEmptyFolder()
    {
        string kit = Path.Combine(_dir, "Made");
        var run = RunCli("new", "process-kit", kit, "--from", "mmic-GaAs_2LM_100um");
        Assert.Equal(0, run.ExitCode);
        Assert.True(CircuitRF.Design.ProcessKits.ProcessKits.IsKit(kit));
        Assert.Equal("Made", TechPersistence.LoadFromFile(Path.Combine(kit, "Made.ctech")).Name);

        string ws = WorkspaceCreate.Create(_dir, "ws", WorkspaceCreate.DefaultTechnologyId).WorkspaceDir;
        string empty = Directory.CreateDirectory(Path.Combine(_dir, "empty")).FullName;
        Assert.False(CircuitRF.Design.ProcessKits.ProcessKits.IsKit(ws));
        Assert.False(CircuitRF.Design.ProcessKits.ProcessKits.IsKit(empty));

        Assert.Equal(1, RunCli("new", "process-kit", kit).ExitCode);        // already a kit
        var full = RunCli("new", "process-kit", ws);                        // not empty: refused, naming what is there
        Assert.Equal(1, full.ExitCode);
        Assert.Contains(".cws", full.StdOut + full.StdErr, StringComparison.Ordinal);
    }

    // ── R-pk2-6, R-pk2-3 ────────────────────────────────────────────────────────────────────

    [Fact]
    public void AWorkspaceOnTheKit_PlacesItsDevice_AndADcRunConverges()
    {
        string kit = MakeKit();
        var ws = WorkspaceCreate.Create(_dir, "ws", null, processKitDir: kit);
        Assert.Equal(Path.Combine(kit, Kit + ".ctech"), ws.TechPath);
        Assert.False(Directory.Exists(Path.Combine(ws.WorkspaceDir, "tech")));              // referenced, not copied

        // The palette lists the device: the kit is a part library under its name.
        var cws = WorkspacePersistence.LoadFromFile(ws.CwsPath);
        Assert.Contains(cws.VendorLibraries!, r => r.Name == Kit);
        Assert.Contains(VendorLibraryIndex.Build(kit).Entries, e => e.Part == "FET-A");

        string schDir = Directory.CreateDirectory(Path.Combine(ws.WorkspaceDir, "amp", "schematic")).FullName;
        var r = NetExtractor.Extract(Terminated(schDir, PlacedFet(4)), "tb", DiskCellResolver.Instance);
        Assert.Null(r.RunRefusal);
        Assert.Empty(r.PartRefusals);
        var placed = Assert.Single(r.TestBench.Instances, i => i.InstanceName == "X1");
        Assert.Contains(r.Library.Find(placed.Reference)!.Instances, i => i.Reference == "ComposedFET");
        var dc = NonlinearDcEngine.Run(new Elaborator(r.Library).Elaborate(r.TestBench));
        Assert.True(dc.Converged);

        // R-pk2-3: the kit's validated range and step, checked on the placed part.
        Assert.Empty(CircuitRF.Design.ProcessKits.ProcessKits.InstanceProblems([PlacedFet(4)], schDir));
        var off = Assert.Single(CircuitRF.Design.ProcessKits.ProcessKits.InstanceProblems([PlacedFet(5)], schDir));
        Assert.Contains("step of 2", off.Message, StringComparison.Ordinal);
        Assert.Contains("2 to 8", off.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A workspace created on a kit that is ALSO in the libraries handed to New Workspace, under another name — the user's
    /// own list remembers a kit by its folder's name, the kit adds itself under its own — references the kit once. Twice
    /// listed every one of its parts twice.
    /// </summary>
    [Fact]
    public void AKitAlsoInTheNewWorkspaceLibraries_IsReferencedOnce()
    {
        string kit = MakeKit();
        var ws = WorkspaceCreate.Create(_dir, "ws", null, vendorLibraries: [("remembered-name", kit)], processKitDir: kit);
        var refs = WorkspacePersistence.LoadFromFile(ws.CwsPath).VendorLibraries ?? [];
        Assert.Single(refs);
    }

    // ── R-pk2-7, R-pk2-4 ────────────────────────────────────────────────────────────────────

    [Fact]
    public void OnTheKit_AMimcapAndASpiralSimulate_OnTheKitsStackup()
    {
        string kit = MakeKit();
        var ws = WorkspaceCreate.Create(_dir, "ws", null, processKitDir: kit);
        string dir = Directory.CreateDirectory(Path.Combine(ws.WorkspaceDir, "passives")).FullName;
        string cnl = Path.Combine(dir, "t.cnl");
        File.WriteAllText(cnl, "Port:P1 a 0 Num=1 Z=50 Ohm\nPort:P2 b 0 Num=2 Z=50 Ohm\n"
                             + "MIMCAP:C1 a b W=50um L=50um\nSPIRAL:L1 b 0 N=2.5 W=10um S=10um Din=100um\n");

        var (lib, tb) = CnlTechnologyBinding.ReadFile(cnl);
        Assert.Equal("6.8", tb.Instances.Single(i => i.Reference == "MIMCAP").Overrides.Single(o => o.Name == "Er").Expression);
        var s = SParameterEngine.Run(new Elaborator(lib).Elaborate(tb), [1e9, 5e9]).Cubes["S"].ComplexValues;
        Assert.All(s, v => Assert.True(double.IsFinite(v.Real) && double.IsFinite(v.Imaginary)));
        Assert.Contains(s, v => v.Magnitude > 1e-3 && v.Magnitude < 1 - 1e-3);

        // What an EM run of a layout here reads its stackup from: the kit's technology, by the workspace default.
        var (resolution, _) = TechnologyResolver.ResolveForDocument(null, Path.Combine(dir, "line.clay"), null, new TechnologyCache());
        Assert.Equal(Path.Combine(kit, Kit + ".ctech"), resolution.ResolvedPath);
    }

    // ── R-pk2-8 ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void AMovedKit_AddedAgainUnderItsName_RepairsTheWorkspace_WithNoSchematicEdit()
    {
        string kit = MakeKit();
        string wsDir = Path.Combine(_dir, "ws");
        Assert.Equal(0, RunCli("new", "workspace", wsDir, "--process-kit", kit).ExitCode);
        string reference = PlacedFet(4).CellRef!;
        string schDir = Directory.CreateDirectory(Path.Combine(wsDir, "amp", "schematic")).FullName;
        Assert.NotNull(VendorModelRefs.Resolve(reference, schDir, wsDir, out _));

        string moved = Path.Combine(_dir, "moved", Kit);
        Directory.CreateDirectory(Path.GetDirectoryName(moved)!);
        Directory.Move(kit, moved);
        Assert.Null(VendorModelRefs.Resolve(reference, schDir, wsDir, out _));

        Assert.Equal(0, RunCli("import", "library", moved, "--into", wsDir, "--name", Kit).ExitCode);
        var cws = WorkspacePersistence.LoadFromFile(Path.Combine(wsDir, WorkspacePersistence.FileName));
        Assert.Equal(Path.Combine(moved, Kit + ".ctech"), WorkspaceRefs.ResolveExternalRef(cws.DefaultTechRef!, wsDir));
        Assert.NotNull(VendorModelRefs.Resolve(reference, schDir, wsDir, out string? refusal));
        Assert.Null(refusal);
    }

    // ── A kit added to a workspace that already exists ──────────────────────────────────────

    [Fact]
    public void AnExistingWorkspace_TakesTheKitThroughThePdkDoor_AndADifferentTechnologyIsAnsweredNotReplaced()
    {
        string kit = MakeKit();
        // Every folder door classifies first: a process kit must not reach the foundry-kit reader.
        Assert.Equal(VendorLibraryRefs.FolderKind.ProcessKit, VendorLibraryRefs.Classify(kit).Kind);

        string wsDir = Path.Combine(_dir, "ws");
        Assert.Equal(0, RunCli("new", "workspace", wsDir, "--tech", "mmic-GaAs_2LM_100um").ExitCode);
        string cwsPath = Path.Combine(wsDir, WorkspacePersistence.FileName);
        string before = WorkspacePersistence.LoadFromFile(cwsPath).DefaultTechRef!;

        var asked = RunCli("import", "pdk", kit, "--into", wsDir);
        Assert.Equal(1, asked.ExitCode);
        Assert.Contains("--keep-technology", asked.StdErr);
        Assert.Null(WorkspacePersistence.LoadFromFile(cwsPath).VendorLibraries);   // a refusal writes nothing

        Assert.Equal(0, RunCli("import", "pdk", kit, "--into", wsDir, "--keep-technology").ExitCode);
        var kept = WorkspacePersistence.LoadFromFile(cwsPath);
        Assert.Equal(before, kept.DefaultTechRef);
        Assert.Contains(kept.VendorLibraries!, r => r.Name == Kit);

        Assert.Equal(0, RunCli("import", "pdk", kit, "--into", wsDir, "--technology").ExitCode);
        var taken = WorkspacePersistence.LoadFromFile(cwsPath);
        Assert.Equal(Path.Combine(kit, Kit + ".ctech"), WorkspaceRefs.ResolveExternalRef(taken.DefaultTechRef!, wsDir));
        Assert.Single(taken.VendorLibraries!, r => r.Name == Kit);
    }

    /// <summary>A zipped kit is a process kit whatever its folder is called and whatever macOS zips beside it, and it unpacks without that.</summary>
    [Theory]
    [InlineData("Delivery-1.2/", "Delivery-1.2")]
    [InlineData("", "sent")]   // the kit's files at the archive's top
    public void AZippedKit_IsTakenAsTheProcessKitItHolds(string folder, string unpacksAs)
    {
        string kit = MakeKit(), zip = Path.Combine(_dir, "sent.zip");
        using (var to = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create))
            foreach (string file in Directory.GetFiles(kit, "*", SearchOption.AllDirectories))
            {
                string inside = folder + Path.GetRelativePath(kit, file).Replace('\\', '/');
                System.IO.Compression.ZipFileExtensions.CreateEntryFromFile(to, file, inside);
                using var fork = new StreamWriter(to.CreateEntry("__MACOSX/" + inside.Insert(inside.LastIndexOf('/') + 1, "._")).Open());
                fork.Write("fork");
            }
        Assert.Equal((Kit, unpacksAs), ProcessKitArchive.Find(zip).Select(k => (k.Name, k.FolderName)).Single());

        string wsDir = Path.Combine(_dir, "ws");
        Assert.Equal(0, RunCli("new", "workspace", wsDir, "--tech", "none").ExitCode);
        var run = RunCli("import", "pdk", zip, "--into", wsDir);
        Assert.True(run.ExitCode == 0, run.StdErr);

        string unpacked = Path.Combine(wsDir, "kits", unpacksAs);
        static IEnumerable<string> Files(string dir) => Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(dir, f)).Order();
        Assert.Equal(Files(kit), Files(unpacked));
        var cws = WorkspacePersistence.LoadFromFile(Path.Combine(wsDir, WorkspacePersistence.FileName));
        Assert.Equal(Path.Combine(unpacked, Kit + ".ctech"), WorkspaceRefs.ResolveExternalRef(cws.DefaultTechRef!, wsDir) ?? Path.GetFullPath(Path.Combine(wsDir, cws.DefaultTechRef!)));
        Assert.Contains(cws.VendorLibraries!, r => r.Name == Kit);
        Assert.Null(cws.PdkRefs);
        Assert.Equal(1, RunCli("import", "pdk", zip, "--into", wsDir, "--technology").ExitCode);   // never over a folder already there
    }

    // ── helpers ─────────────────────────────────────────────────────────────────────────────

    /// <summary>The component with a 50 Ω termination on every pin (the model-library tests' own fixture shape).</summary>
    private static SchematicEditModel Terminated(string schDir, EditableComponent comp)
    {
        var model = new SchematicEditModel { SchematicDirectory = schDir };
        model.Components.Add(comp);
        var res = CellSymbolResolver.Resolve(comp.ExternalSymbolRef!, schDir);
        Assert.NotNull(res.Symbol);
        int port = 0;
        foreach (var pin in res.Symbol!.Pins.OrderBy(p => p.PortIndex))
        {
            double px = pin.LocalX + comp.X, py = pin.LocalY + comp.Y;
            port++;
            var term = new EditableComponent { InstanceName = $"P{port}", Symbol = SymbolKind.Term, X = px, Y = py + 200 };
            term.Parameters.Add(new EditableParameter { Name = "Num", Expression = port.ToString(CultureInfo.InvariantCulture) });
            term.Parameters.Add(new EditableParameter { Name = "Z", Expression = "50" });
            model.Components.Add(term);
            model.Components.Add(new EditableComponent { InstanceName = $"G{port}", Symbol = SymbolKind.Ground, X = px, Y = py + 400 });
        }
        return model;
    }

    private sealed record CliRun(int ExitCode, string StdOut, string StdErr);

    private static CliRun RunCli(params string[] args)
    {
        var psi = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = RepoRoot(), RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
        };
        string cliDir = typeof(Pk2ProcessKitFolderTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
                                                         .First(a => a.Key == "CliDir").Value!;
        psi.ArgumentList.Add(Path.GetFullPath(Path.Combine(cliDir, "CircuitRF.Cli.dll")));
        foreach (string a in args) psi.ArgumentList.Add(a);
        using var proc = Process.Start(psi)!;
        var outTask = proc.StandardOutput.ReadToEndAsync();
        var errTask = proc.StandardError.ReadToEndAsync();
        proc.WaitForExit();
        return new CliRun(proc.ExitCode, outTask.GetAwaiter().GetResult(), errTask.GetAwaiter().GetResult());
    }

    private static string RepoRoot()
    {
        string dir = AppContext.BaseDirectory;
        while (dir is { Length: > 0 } && !File.Exists(Path.Combine(dir, "circuitRF.slnx")))
            dir = Path.GetDirectoryName(dir) ?? "";
        return dir;
    }
}
