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

    /// <summary>Gate 1, 3D: a host with circuitRF, the solver and Gmsh makes the whole run, and this computer needs neither program. One without
    /// circuitRF gets the solves by themselves, and the run says which it was and why.</summary>
    [PalaceFact]
    [Trait("Category", "Benchmark")]
    public void A3DRun_IsMadeWholeOnTheHost_OrStepByStep_AndSaysWhich()
    {
        EmRunResult Run(string cem, FakeHost? fake)
        {
            string ws = Path.GetDirectoryName(cem)!;
            var setup = EmSetupPersistence.LoadFromFile(cem);
            var source = EmSetupResolver.Resolve(cem, setup.LayoutRef, Path.Combine(ws, ".cws"), new TechnologyCache()).Source;
            var r = EmRunService.Run(setup, source, Path.Combine(ws, "results"), default, null, maxCores: 2,
                                     target: new() { SetupPath = cem, Remote = fake is null ? null : new(fake.Host) { Work = RemoteWork.Em3d } });
            foreach (string n in (r.Notes ?? []).Concat(r.Warnings).Append(r.Error ?? "")) o.WriteLine(n);
            return r;
        }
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
