using System.Diagnostics;
using CircuitRF.Design.Em3d;
using CircuitRF.Design.Em3d.Wsl;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.Remote;
using CircuitRF.Design.ThreeD;
using CircuitRF.Engine.Em3d;
using CircuitRF.Ui.Tests.Em3d;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Ui.Tests.Remote;

/// <summary>Whose solvers a run on a host needs: the host's, for every setup of the document, said before anything is meshed; and none
/// of this computer's but Gmsh, which meshes here for Palace and needs no Linux subsystem on Windows.</summary>
[Collection("RemoteHost")]
public sealed class RemoteSolversTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "crf-remote-" + Guid.NewGuid().ToString("N")[..8]);
    private FakeHost? _host;
    private Action _restore = () => { };

    public void Dispose()
    {
        _restore();
        _host?.Dispose();
        try { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    /// <summary>Windows' subsystem as a computer that never enabled it would have it, counting who asks.</summary>
    private sealed class NoSubsystem : IWsl
    {
        public int Asked;
        public bool Available { get { Asked++; return false; } }
        public WslOutput Run(IReadOnlyList<string> arguments, TimeSpan timeout) { Asked++; return new(-1, [], [], "not enabled"); }
        public ProcessStartInfo StartInfo(IReadOnlyList<string> arguments) { Asked++; return new("wsl.exe"); }
        public string WindowsPath(string distribution, string linuxPath) { Asked++; return linuxPath; }
    }

    private void SolvesThereAlone(SolverTool tool, Em3dSolverId id, Action<EmSetup> settings)
    {
        var program = SolverDiscovery.For(tool);
        string there = program.Find(out _)!.Path;
        var (directories, spack, subsystem, read) = (program.SearchDirectories, program.SpackRoots, program.Subsystem, program.ReadEnvironment);
        _restore = () => (program.SearchDirectories, program.SpackRoots, program.Subsystem, program.ReadEnvironment) = (directories, spack, subsystem, read);
        _host = new FakeHost(solversHere: false);
        _host.Profile(program.EnvironmentVariable, there);
        var wsl = new NoSubsystem();
        (program.SearchDirectories, program.SpackRoots, program.Subsystem, program.ReadEnvironment) = ([], [], null, _ => null);
        Assert.Null(program.Find(out _));
        program.Subsystem = wsl;

        string cem = PalaceBackendTests.SmallWorkspace(_root, "a");
        var setup = EmSetupPersistence.LoadFromFile(cem);
        setup.Solver3D = id;
        settings(setup);
        EmSetupPersistence.SaveToFile(cem, setup);
        var source = EmSetupResolver.Resolve(cem, setup.LayoutRef, Path.Combine(Path.GetDirectoryName(cem)!, ".cws"), new TechnologyCache()).Source;
        var r = EmRunService.Run(setup, source, Path.Combine(Path.GetDirectoryName(cem)!, "results"), maxCores: 2,
                                 target: new EmRunTarget { SetupPath = cem, Remote = new RemoteRunRequest(_host.Host) });
        foreach (string n in (r.Notes ?? []).Concat(r.Warnings).Concat(r.Error is { } e ? [e] : [])) output.WriteLine(n);
        Assert.Equal(EmRunStatus.Ok, r.Status);
        Assert.True(File.Exists(r.SnpPath));
        Assert.Equal(0, wsl.Asked);
    }

    [PalaceFact]
    [Trait("Category", "Benchmark")]
    public void Palace_NeedsOnlyGmshHere_AndNoLinuxSubsystem() => SolvesThereAlone(SolverTool.Palace, Em3dSolverId.Palace, _ => { });

    [EmergeFact]
    [Trait("Category", "Benchmark")]
    public void Emerge_NeedsNothingHere()
        => SolvesThereAlone(SolverTool.Emerge, Em3dSolverId.Emerge, s => s.Emerge = new CemEmerge { Quality = PalaceQuality.Draft });

    [OpenEmsFact]
    [Trait("Category", "Benchmark")]
    public void OpenEms_NeedsNothingHere() => SolvesThereAlone(SolverTool.OpenEms, Em3dSolverId.OpenEms, s => s.OpenEms = new CemOpenEms());

    /// <summary>A view with three solves and a host with no solver: the one that is run is refused, and the other two are named with it.</summary>
    [RemoteFact]
    public void EverySolveInTheView_IsCheckedOnTheHost_BeforeAnyIsMeshed()
    {
        _host = new FakeHost();
        Directory.CreateDirectory(_root);
        const long um = 1000;
        EmSetup Setup(string name, Em3dSolverChoice solver) => new() { Name = name, Solver3D = solver };
        string c3d = Path.Combine(_root, "v.c3d");
        C3dPersistence.SaveToFile(c3d, new C3dDocument
        {
            Objects = [new C3dBox { Name = "block", Material = "Copper", Min = new C3dPoint3(0, 0, 0), Size = new C3dPoint3(20 * um, 20 * um, 20 * um) }],
            Setups = [.. new[]
            {
                Setup("first", Em3dSolverId.OpenEms), Setup("second", Em3dSolverId.Emerge),
                Setup("third", Em3dSolverChoice.Compare([Em3dSolverId.OpenEms, Em3dSolverId.Emerge], Em3dSolverId.Emerge)),
            }.Select(EmSetupPersistence.ToEmbedded)],
        });

        foreach (string[] how in new[] { new[] { "--dry-run" }, [] })
        {
            using var p = Process.Start(new ProcessStartInfo("dotnet",
                [typeof(CircuitRF.Cli.CliEntry).Assembly.Location.Replace(".Verbs.dll", ".dll"), "em", c3d, "--setup", "first", "--host", _host.Host.Destination, .. how])
                { RedirectStandardOutput = true, RedirectStandardError = true })!;
            var error = p.StandardError.ReadToEndAsync();
            string text = p.StandardOutput.ReadToEnd() + error.Result;
            p.WaitForExit();
            output.WriteLine(text);
            Assert.Equal(1, p.ExitCode);
            Assert.Contains("openEMS was not found on ", text);
            Assert.Contains("EMerge was not found on ", text);
            Assert.Matches("'second'.*'third' cannot run on", text);
            Assert.DoesNotContain("not found here", text);
        }
    }
}
