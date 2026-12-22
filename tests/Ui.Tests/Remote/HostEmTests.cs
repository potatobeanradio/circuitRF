using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CircuitRF.Design.Em3d;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.Remote;
using CircuitRF.Design.ThreeD;
using CircuitRF.Design.Workspace;
using CircuitRF.Engine;
using CircuitRF.Ui.Tests.Em3d;
using CircuitRF.Ui.Tests.ModelComposer;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Ui.Tests.Remote;

/// <summary>brief-em3d-146 M2 — planar, thermal and whole 3D EM runs by the host's own circuitRF, through the fake host.</summary>
[Collection("RemoteHost")]
public sealed class HostEmTests(ITestOutputHelper o) : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("crf-here-").FullName;

    public void Dispose() { try { Directory.Delete(_root, recursive: true); } catch (IOException) { } }

    /// <summary>The same example twice, below two folders: one run here, one sent.</summary>
    private string Example(string name, string side)
    {
        string from = Path.Combine(ModelCliFixture.RepoRoot(), "examples", name), to = Path.Combine(_root, side, name);
        foreach (string f in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        {
            string dest = Path.Combine(to, Path.GetRelativePath(from, f));
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(f, dest);
        }
        return to;
    }

    private static EmRunResult Planar(string ws, string cem, FakeHost? fake, Action<EmSetup>? change = null)
    {
        string path = Path.Combine(ws, cem);
        var setup = EmSetupPersistence.LoadFromFile(path);
        change?.Invoke(setup);
        string clay = EmSetupResolver.ResolveLayoutPath(path, setup.LayoutRef, Path.Combine(ws, ".cws"))!;
        var view = LayoutPersistence.LoadFromFile(clay);
        var (tech, _) = TechnologyResolver.ResolveForDocument(view.TechRef, clay, Path.Combine(ws, ".cws"), new TechnologyCache());
        var request = fake is null ? null : new RemoteRunRequest(fake.Host) { Work = RemoteWork.Planar };
        return EmRunService.Run(setup, new EmLayoutSource(clay, view, tech.Tech, view.DbuPerMicron), Path.Combine(ws, "results"), target: new() { SetupPath = path, Remote = request });
    }

    private static EmRunResult View(string ws, string c3d, string name, RemoteRunRequest? remote, RunControl? control = null)
    {
        string path = Path.Combine(ws, c3d);
        var document = C3dPersistence.LoadFromFile(path);
        var setup = C3dSetups.ForRun(C3dSetups.Select(document, name).Setup!, path);
        return EmRunService.RunThreeDView(setup, document, path, Path.Combine(ws, ".cws"), Path.Combine(ws, "results"), control?.Token ?? default, control,
                                          target: new() { SetupPath = path, EmbeddedSetup = name, Remote = remote });
    }

    /// <summary>What a results folder says, less when it was written, which run wrote it and where.</summary>
    private static SortedDictionary<string, string> Tree(string ws)
    {
        var all = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (string f in Directory.GetFiles(ws, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(ws, f), ext = Path.GetExtension(f);
            all[rel] = ext switch
            {
                ".npy" => new FileInfo(f).Length.ToString(),       // its numbers are compared as cubes
                ".cemr" => Regex.Replace(File.ReadAllText(f), "\"(Stamp|Written|Host)\": [^\n]*", ""),
                _ when Regex.IsMatch(ext, @"^\.s\d+p$") => string.Join("\n", File.ReadLines(f).Where(l => !Regex.IsMatch(l, "^!.*(written|stamp|run)", RegexOptions.IgnoreCase))),
                _ => File.ReadAllText(f).Replace(ws, "", StringComparison.Ordinal),
            };
        }
        return all;
    }

    private void Same(string here, string there, params string[] notCompared)
    {
        var (a, b) = (Tree(here), Tree(there));
        Assert.Equal(a.Keys, b.Keys);
        foreach (var (name, text) in a)
            if (!notCompared.Any(name.EndsWith)) Assert.True(text == b[name], $"{name}\n{text[..Math.Min(2000, text.Length)]}\n----\n{b[name][..Math.Min(2000, b[name].Length)]}");
    }

    private static void SameData(EmRunResult here, EmRunResult there)
    {
        Assert.True(there.Status == EmRunStatus.Ok, there.Error);
        Assert.Equal(here.Data!.Groups, there.Data!.Groups);
        foreach (string g in here.Data.Groups)
            foreach (var (name, cube) in here.Data.CubesIn(g).Where(c => !c.Key.StartsWith("__", StringComparison.Ordinal)))
            {
                var other = there.Data.CubesIn(g)[name];
                Assert.Equal(cube.DataKind, other.DataKind);
                if (cube.DataKind == RfCore.Data.DataKind.Real) Assert.Equal(cube.RealValues, other.RealValues); else Assert.Equal(cube.ComplexValues, other.ComplexValues);
            }
    }

    /// <summary>Gate 1, planar: the same files, and what the panel draws over the artwork. The setup is as the window has it, not as it is saved,
    /// and the cell its result goes into is made here.</summary>
    [RemoteFact]
    [Trait("Category", "Benchmark")]
    public void APlanarRun_GivesTheSameFiles_HereAndFromTheHost()
    {
        using var fake = new FakeHost(solversHere: false);
        HostCircuitTests.Install(fake);
        string a = Example("Port Types", "a"), b = Example("Port Types", "b"), cem = Path.Combine("Microstrip", "em", "Edge · Planar.cem");
        static void Change(EmSetup s)
        {
            s.CreateSnpSchematic = true;
            s.Frequency = new CircuitRF.Core.Design.FrequencySpec("2", "4", 2, CircuitRF.Core.Design.SweepKind.Linear, "GHz", "GHz");
        }
        var here = Planar(a, cem, null, Change);
        var there = Planar(b, cem, fake, Change);
        Assert.True(here.Status == EmRunStatus.Ok, here.Error);
        SameData(here, there);
        Same(a, b);
        Assert.Equal(here.Warnings, there.Warnings);
        static string Untimed(string note) => Regex.Replace(note, @"\d[\d.,]* ?(m?s|min)\b|\d+ core|this machine's \d+|Judged against .*?% of it", "");   // times, and each computer's own cores and memory
        Assert.Equal(here.Notes!.Select(Untimed), there.Notes!.Select(Untimed));
        Assert.Equal(here.SnpSchematic!.Outcome, there.SnpSchematic!.Outcome);
        Assert.Equal((here.KernelName, here.Kind), (there.KernelName, there.Kind));
        Assert.Equal(here.CurrentDensity!.Magnitude, there.CurrentDensity!.Magnitude);
        Assert.Equal(here.PlanarMesh!.Mesh.Cells.Select(c => c.ToString()), there.PlanarMesh!.Mesh.Cells.Select(c => c.ToString()));
        Assert.Equal(here.PlanarPorts!.Select(p => p.ReferencePlaneM), there.PlanarPorts!.Select(p => p.ReferencePlaneM));
        Assert.Equal("lab-box", EmResultRecord.Load(there.RecordPath!).Record!.Solver.Host);
        Assert.Empty(Directory.GetDirectories(Path.Combine(fake.Home, ".circuitrf", "runs")));
        Assert.Empty(RemoteRunRecord.All());
    }

    /// <summary>Gate 1, thermal, with the currents of a circuit simulated on the way, and gate 9: circuitRF is closed while the host solves, and
    /// the result collected later is the one the run would have had. A host with no circuitRF refuses the run before anything is sent.</summary>
    [RemoteTheory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Category", "Benchmark")]
    public void AThermalRun_LeftGoing_GivesTheSameFiles_HereAndFromTheHost(bool windows)
    {
        if (Gmsh is not { } gmsh) return;
        using var fake = new FakeHost(solversHere: false, windows: windows);
        string a = Example("Thermal Output Wires", "a"), b = Example("Thermal Output Wires", "b"), c3d = Path.Combine("Output", "3d", "Output.c3d");
        foreach (string ws in new[] { a, b })
        {
            string amp = Path.Combine(ws, "Amplifier", "schematic", "Amplifier.csch"), all = File.ReadAllText(amp);
            string two = Regex.Replace(all, "(\"PsaStepOrCount\": )10\\b", "${1}2");
            Assert.NotEqual(all, two);
            File.WriteAllText(amp, two);
            Directory.CreateDirectory(Path.Combine(ws, "results"));
            File.WriteAllText(Path.Combine(ws, "results", "Output EM.palace.s2p"), Series());     // the EM result the circuit reads
        }
        Assert.Contains("has no circuitRF", View(b, c3d, "FromHB", new(fake.Host) { Work = RemoteWork.Thermal }).Error);
        Assert.DoesNotContain(fake.Log, l => l.Contains("tar -xzf"));
        HostCircuitTests.Install(fake);
        fake.Profile("CIRCUITRF_GMSH", "/nowhere/gmsh");
        Assert.Contains("Gmsh", View(b, c3d, "FromHB", new(fake.Host) { Work = RemoteWork.Thermal }).Error);
        Assert.DoesNotContain(fake.Log, l => l.Contains("tar -xzf"));
        fake.Profile("CIRCUITRF_GMSH", gmsh);

        var here = View(a, c3d, "FromHB", null);
        Assert.True(here.Status == EmRunStatus.Ok, here.Error);
        using var close = new CancellationTokenSource();
        var request = new RemoteRunRequest(fake.Host) { Work = RemoteWork.Thermal };
        var left = View(b, c3d, "FromHB", request, new RunControl { Token = close.Token, MinReportIntervalMs = 0, Progress = new RemotePalaceTests.Immediate(p => { if (p.Stage.Contains("olv")) { request.LeaveRunning(); close.Cancel(); } }) });
        Assert.True(left.Status == EmRunStatus.Cancelled, left.Status + " " + left.Error);
        var record = Assert.Single(RemoteRunRecord.All());
        var there = Em3dCollect.Run(record, null);
        SameData(here, there);
        Same(a, b, "status.json", ".log");
        Assert.Empty(RemoteRunRecord.All());
        Assert.Empty(Directory.GetDirectories(Path.Combine(fake.Home, ".circuitrf", "runs")));
        // As after a run here: complete, and not out of date.
        var document = C3dPersistence.LoadFromFile(Path.Combine(b, c3d));
        var setup = C3dSetups.ForRun(C3dSetups.Select(document, "FromHB").Setup!, Path.Combine(b, c3d));
        Assert.True(C3dSolveStatus.AllCurrent(C3dSolveStatus.OfRun(setup, "FromHB", document, Path.Combine(b, c3d), Path.Combine(b, "results"))));
    }

    /// <summary>A copper block heated on top, with a mesh-convergence check, and a submodel of it: about 2 s.</summary>
    private string Block(string side)
    {
        const long um = 1000;
        string ws = Path.Combine(_root, side), path = Path.Combine(ws, "Cell", "3d", "Cell.c3d");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        TechPersistence.SaveToFile(Path.Combine(ws, "tech.ctech"), new Technology { Name = "tech", Materials = [new TechMaterial { Name = "Copper", Sigma20 = 5.8e7, ThermalK = 400 }] });
        WorkspacePersistence.SaveToFile(Path.Combine(ws, ".cws"), new CwsFile { DefaultTechRef = "tech.ctech" });
        System.Text.Json.JsonElement Setup(string name, CemThermal t) => EmSetupPersistence.ToEmbedded(new EmSetup { Name = name, Problem3D = CircuitRF.Engine.Em3d.Em3dProblemType.Thermal, Thermal = t });
        C3dPersistence.SaveToFile(path, new C3dDocument
        {
            Objects = [new C3dBox { Name = "block", Material = "Copper", Min = new C3dPoint3(0, 0, 0), Size = new C3dPoint3(1000 * um, 1000 * um, 200 * um) }],
            HeatSources = [new C3dHeatSource { Name = "fingers", Power = "1", Sheet = new C3dHeatSheet
                { Plane = C3dPlane.XY, Offset = 200 * um, Rect = new() { Min = new C3dPoint2(450 * um, 450 * um), Size = new C3dPoint2(100 * um, 100 * um) } } }],
            MeshRegions = [new C3dMeshRegion { Name = "near", Min = new(300 * um, 300 * um, 50 * um), Size = new(400 * um, 400 * um, 200 * um), SizeUm = 50 }],
            Setups =
            [
                Setup("Whole", new CemThermal { Boundaries = [new CemThermalBoundary { Face = "block/zmin", Kind = ThermalBoundaryKind.FixedT, TempC = "25" }], Mesh = new CemThermalMesh { Check = true } }),
                Setup("Sub", new CemThermal { Submodel = new CemThermalSubmodel { From = "Whole", Region = "near" } }),
            ],
        });
        return ws;
    }

    /// <summary>A host without Gmsh solves on meshes made here and sent: the submodel's own, its whole model's, and that one's convergence check's.
    /// The answer is the one a run here has, and the mesh here is the one it was solved on.</summary>
    [RemoteTheory]
    [InlineData("Sub", false)]
    [InlineData("Whole", true)]
    [Trait("Category", "Benchmark")]
    public void AThermalRun_OnAHostWithoutGmsh_IsMeshedHere(string name, bool windows)
    {
        using var fake = new FakeHost(windows: windows);
        if (Gmsh is null) return;
        HostCircuitTests.Install(fake);
        fake.Profile("CIRCUITRF_GMSH", "/nowhere/gmsh");
        string a = Block("a"), b = Block("b"), c3d = Path.Combine("Cell", "3d", "Cell.c3d");
        var here = View(a, c3d, name, null);
        Assert.True(here.Status == EmRunStatus.Ok, here.Error);
        var there = View(b, c3d, name, new(fake.Host) { Work = RemoteWork.Thermal });
        SameData(here, there);
        Assert.Contains("The mesh was made on this computer and sent: lab-box has no Gmsh", there.Notes![0]);
        Assert.Contains("the mesh was sent with the run", there.Notes[1]);
        IEnumerable<string> Check(EmRunResult r) => r.Notes!.SkipWhile(n => !n.Contains("every element size"));
        Assert.Equal(Check(here), Check(there));
        Assert.Equal(name == "Whole", Check(here).Any());
        string path = Path.Combine(b, c3d);
        var document = C3dPersistence.LoadFromFile(path);
        var setup = C3dSetups.ForRun(C3dSetups.Select(document, name).Setup!, path);
        Assert.Equal(Em3dMeshCurrency.Current, CircuitRF.Design.Thermal.ThermalRunService.MeshCurrency(setup, document, path, Path.Combine(b, ".cws"), Path.Combine(b, "results")));
    }

    /// <summary>An older circuitRF on the host makes the run as it always did where there is Gmsh beside it. Only without one is it refused, with
    /// what to do about it, and nothing is sent.</summary>
    [RemoteFact]
    [Trait("Category", "Benchmark")]
    public void AnOlderCircuitRf_WithGmsh_Runs_AndWithoutOneIsRefused()
    {
        using var fake = new FakeHost();
        if (Gmsh is not { } gmsh) return;
        HostCircuitTests.Install(fake, says: "sed s/thermalMesh/nothing/");
        string ws = Block("a"), c3d = Path.Combine("Cell", "3d", "Cell.c3d");
        fake.Profile("CIRCUITRF_GMSH", "/nowhere/gmsh");
        Assert.Contains("cannot use a mesh made on this computer", View(ws, c3d, "Whole", new(fake.Host) { Work = RemoteWork.Thermal }).Error);
        Assert.DoesNotContain(fake.Log, l => l.Contains("tar -xzf"));
        Assert.False(Directory.Exists(Path.Combine(ws, "results")));
        fake.Profile("CIRCUITRF_GMSH", gmsh);
        var there = View(ws, c3d, "Whole", new(fake.Host) { Work = RemoteWork.Thermal });
        Assert.True(there.Status == EmRunStatus.Ok, there.Error);
        Assert.DoesNotContain(there.Notes!, n => n.Contains("made on this computer"));
    }

    /// <summary>Two computers may write a number's last digit differently, and that is still the same geometry. Nothing else is.</summary>
    [Fact]
    public void ASentMeshIsOfTheSameGeometry_ToTheLastDigit()
    {
        const string geo = "p1 = newp; Point(p1) = {70.71067811865476, -1.2E-16, 5};\nPhysical Volume(\"a 1\", 3) = {s12[]};\n";
        Assert.True(PalaceRun.SameScript(geo, geo.Replace("65476", "65474").Replace("-1.2E-16", "0")));
        Assert.False(PalaceRun.SameScript(geo, geo.Replace("70.71067811865476", "70.711")));
        Assert.False(PalaceRun.SameScript(geo, geo.Replace(", 3)", ", 4)")));
        Assert.False(PalaceRun.SameScript(geo, geo.Replace("s12", "s13")));
        Assert.False(PalaceRun.SameScript(geo, geo + "Coherence;\n"));
    }

    /// <summary>Gate 1, 3D: a host with circuitRF, the solver and Gmsh makes the whole run, and this computer needs neither program. One without
    /// circuitRF gets the solves by themselves, and the run says which it was and why.</summary>
    [PalaceFact]
    [Trait("Category", "Benchmark")]
    public void A3DRun_IsMadeWholeOnTheHost_OrStepByStep_AndSaysWhich()
    {
        EmRunResult Run(string cem, FakeHost? fake) => Whole(cem, fake);
        string palace = SolverDiscovery.For(SolverTool.Palace).Find(out _)!.Path, gmsh = Gmsh!;
        var here = Run(PalaceBackendTests.SmallWorkspace(_root, "here"), null);
        Assert.Equal(EmRunStatus.Ok, here.Status);
        using (var fake = new FakeHost(mac: OperatingSystem.IsMacOS()))
        {
            fake.Profile("CIRCUITRF_PALACE", palace);
            var steps = Run(PalaceBackendTests.SmallWorkspace(_root, "steps"), fake);
            Assert.Equal(EmRunStatus.Ok, steps.Status);
            Assert.Contains("lab-box has no circuitRF", steps.Notes![0]);
            Assert.Equal(RemotePalaceTests.Numbers(here.SnpPath!), RemotePalaceTests.Numbers(steps.SnpPath!));
        }
        using (var fake = new FakeHost(solversHere: false))
        {
            HostCircuitTests.Install(fake);
            fake.Profile("CIRCUITRF_PALACE", palace);
            fake.Profile("CIRCUITRF_GMSH", gmsh);
            var whole = Run(PalaceBackendTests.SmallWorkspace(_root, "whole"), fake);
            Assert.True(whole.Status == EmRunStatus.Ok, whole.Error);
            Assert.Contains("The whole run was made on lab-box", whole.Notes![0]);
            Assert.Equal(RemotePalaceTests.Numbers(here.SnpPath!), RemotePalaceTests.Numbers(whole.SnpPath!));
            Assert.Equal("lab-box", EmResultRecord.Load(whole.RecordPath!).Record?.Solver.Host);
            Assert.Contains("! circuitRF-EM solved on: lab-box", File.ReadAllText(whole.SnpPath!));
            fake.Memory(2.1, 2.1);      // too little for it, by the host's own estimate
            var large = Run(PalaceBackendTests.SmallWorkspace(_root, "large"), fake);
            Assert.Equal(EmRunStatus.Refused, large.Status);
            Assert.Empty(Directory.GetDirectories(Path.Combine(fake.Home, ".circuitrf", "runs")));
        }
        using (var fake = new FakeHost(solversHere: false, windows: true))
        {
            Subsystem(fake, palace, gmsh);
            var whole = Run(PalaceBackendTests.SmallWorkspace(_root, "windows"), fake);
            Assert.True(whole.Status == EmRunStatus.Ok, whole.Error);
            Assert.Contains(whole.Notes!, n => n.Contains("the Linux subsystem distribution 'Ubuntu'"));
            Assert.Equal(RemotePalaceTests.Numbers(here.SnpPath!), RemotePalaceTests.Numbers(whole.SnpPath!));
            Assert.Empty(Directory.GetDirectories(Path.Combine(fake.Home, ".circuitrf", "runs")));
        }
    }

    private EmRunResult Whole(string cem, FakeHost? fake, RunControl? control = null)
    {
        string ws = Path.GetDirectoryName(cem)!;
        var setup = EmSetupPersistence.LoadFromFile(cem);
        var source = EmSetupResolver.Resolve(cem, setup.LayoutRef, Path.Combine(ws, ".cws"), new TechnologyCache()).Source;
        var r = EmRunService.Run(setup, source, Path.Combine(ws, "results"), control?.Token ?? default, control, maxCores: 2,
                                 target: new() { SetupPath = cem, Remote = fake is null ? null : new(fake.Host) { Work = RemoteWork.Em3d } });
        foreach (string n in (r.Notes ?? []).Concat(r.Warnings).Append(r.Error ?? "")) o.WriteLine(n);
        return r;
    }

    /// <summary>Gives a Windows host circuitRF, Gmsh, and a Linux subsystem with Palace in it.</summary>
    private static void Subsystem(FakeHost fake, string palace, string gmsh)
    {
        HostCircuitTests.Install(fake);
        fake.Profile("CIRCUITRF_GMSH", gmsh);
        fake.Profile("CRF_FAKE_WSL_PALACE", palace);
        fake.Profile(CircuitRF.Design.Em3d.Wsl.WslExe.Variable, Path.Combine(fake.Root, "bin", "wsl"));
    }

    /// <summary>On a Windows host Palace runs in the Linux subsystem, where the end of the Windows program that started it does not reach: its memory
    /// is counted there, and a stop ends it there. Without one, the run is refused with what to install.</summary>
    [PalaceFact]
    [Trait("Category", "Benchmark")]
    public void PalaceOnAWindowsHost_IsCountedAndStopped_InItsLinuxSubsystem()
    {
        string palace = SolverDiscovery.For(SolverTool.Palace).Find(out _)!.Path, cem = PalaceBackendTests.SmallWorkspace(_root, "stopped");
        using var fake = new FakeHost(solversHere: false, windows: true);
        HostCircuitTests.Install(fake);
        fake.Profile("CIRCUITRF_GMSH", Gmsh!);
        string none = Whole(cem, fake).Error!;
        Assert.Contains("circuitrf solver install palace", none);
        Subsystem(fake, palace, Gmsh!);

        string runs = Path.Combine(fake.Home, ".circuitrf", "runs");
        using var stop = new CancellationTokenSource();
        int group = 0;
        long used = 0;
        Environment.SetEnvironmentVariable(CircuitRF.Design.Em3d.Wsl.WslExe.Variable, Path.Combine(fake.Root, "bin", "wsl"));
        try
        {
            var run = Whole(cem, fake, new RunControl
            {
                Token = stop.Token, MinReportIntervalMs = 0,
                Progress = new RemotePalaceTests.Immediate(_ =>
                {
                    if (stop.IsCancellationRequested || !Directory.Exists(runs)) return;
                    if (Directory.GetFiles(runs, CircuitRF.Design.Em3d.Wsl.WslPalaceRunner.PidFile, SearchOption.AllDirectories) is not [var pid]) return;
                    string step = Path.GetDirectoryName(Directory.GetDirectories(runs, "subsystem", SearchOption.AllDirectories).Single())!;
                    FakeHost.Until(() => (used = CircuitRF.Design.Remote.Hosted.HostedSubsystem.UsedKb(step)) > 20_000, 10);
                    group = int.Parse(File.ReadAllText(pid));
                    stop.Cancel();
                }),
            });
            Assert.Equal(EmRunStatus.Cancelled, run.Status);
        }
        finally { Environment.SetEnvironmentVariable(CircuitRF.Design.Em3d.Wsl.WslExe.Variable, null); }
        Assert.True(used > 20_000, $"{used} KB");
        Assert.True(group > 1);
        bool Alive()
        {
            using var kill = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("/bin/kill", ["-0", "--", "-" + group]) { RedirectStandardError = true })!;
            kill.WaitForExit();
            return kill.ExitCode == 0;
        }
        Assert.True(FakeHost.Until(() => !Alive(), 3));
        Assert.True(FakeHost.Until(() => Directory.GetDirectories(runs).Length == 0), string.Join("\n", Directory.GetDirectories(runs)));
    }

    /// <summary>The circuitRF a run was sent to holds it to that computer's limit itself, with nobody there to ask: the estimate made before it was
    /// sent may have been none. The thermal one has a figure of its own now, not an EM solve's of the same geometry.</summary>
    [Fact]
    public void ARunSentHere_IsRefusedPastTheHostsLimit()
    {
        var limit = Em3dMemoryScope.OfHost("1000000")!;
        Assert.Equal((1_024_000_000, true), (limit.Bytes, limit.Firm));
        Assert.Null(Em3dMemoryScope.OfHost(null));

        var warnings = new List<string>();
        var dense = new CircuitRF.Engine.Mom.PlanarRunSize(20_000, 10_000, false, 2 * limit.Bytes);
        Assert.Contains("cannot run there", PlanarMemoryCheck.Admitter(_ => true, warnings, limit.Bytes, firm: true)(dense));
        // One whose memory is not known runs, as it did: the host watches it.
        Assert.Null(PlanarMemoryCheck.Admitter(null, warnings, limit.Bytes, firm: true)(new(20_000, 10_000, true, null) { PastMachineCeiling = true, CeilingUnknowns = 9_000 }));
        Assert.Single(warnings);

        string c3d = Path.Combine(Example("Thermal Die to Heatsink", "die"), "Die to Heatsink", "3d", "Die to Heatsink.c3d");
        var (exit, text, _) = Cli(null, "em", c3d, "--setup", "Steady", "--dry-run", "--json");
        Assert.Equal(0, exit);
        var (memory, _, _) = HostEstimate.Of(System.Text.Json.Nodes.JsonNode.Parse(text)!.AsObject());
        Assert.InRange(memory ?? 0, 100_000_000, 1_000_000_000);
        if (Gmsh is null) return;
        var (refused, _, why) = Cli("100000", "em", c3d, "--setup", "Steady");
        Assert.Equal(1, refused);
        Assert.Contains("cannot run there", why);
    }

    private static (int Exit, string Out, string Error) Cli(string? limitKb, params string[] args)
    {
        var psi = new System.Diagnostics.ProcessStartInfo("dotnet", [CircuitRF.Ui.Tests.Em.EmCliVerbTests.CliDll(), .. args]) { RedirectStandardOutput = true, RedirectStandardError = true };
        if (limitKb is not null) psi.Environment[Em3dMemoryScope.HostVariable] = limitKb;
        using var p = System.Diagnostics.Process.Start(psi)!;
        var error = p.StandardError.ReadToEndAsync();
        string text = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, text, error.Result);
    }

    private static string? Gmsh => SolverDiscovery.Gmsh.Find(out _)?.Path;

    /// <summary>A short series path, as an EM run of the output would give.</summary>
    private static string Series() => "# GHz S RI R 50\n" + string.Concat(Enumerable.Range(0, 81).Select(k =>
    {
        var z = new System.Numerics.Complex(0.03, 2 * Math.PI * 0.5 * k * 0.15);
        var (s11, s21) = (z / (z + 100), 100 / (z + 100));
        return FormattableString.Invariant($"{0.5 * k} {s11.Real} {s11.Imaginary} {s21.Real} {s21.Imaginary} {s21.Real} {s21.Imaginary} {s11.Real} {s11.Imaginary}\n");
    }));
}
