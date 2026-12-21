using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using CircuitRF.Design.Circuit;
using CircuitRF.Design.Em3d;
using CircuitRF.Design.Em3d.Install;
using CircuitRF.Engine;
using Xunit;

namespace CircuitRF.Ui.Tests.Em3d;

// ══════════════════════════════════════════════════════════════════════════════════════════════
//  brief VCK-1 — VACASK's discovery and install recipes. Nothing here downloads or builds: the programs are stub scripts that
//  answer as the real 0.3.4 does (what it printed was recorded from upstream's own Linux package, 2026-12-20), and the
//  macOS build's recipe is checked for what it refuses before it fetches anything.
// ══════════════════════════════════════════════════════════════════════════════════════════════

public sealed class VacaskInstallTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "crf-vacask-" + Guid.NewGuid().ToString("N")[..10]);

    public VacaskInstallTests() => Directory.CreateDirectory(_tmp);

    public void Dispose()
    {
        try { Directory.Delete(_tmp, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    // What `vacask -dp` printed, from the real program.
    private static string DumpPaths(string compiler) =>
        "This is vacask 0.3.4.\n(c)2023-2026 EDA Lab FE Uni-Lj, Arpad Buermen\nhttps://codeberg.org/arpadbuermen/VACASK\n" +
        "  OpenMP parallel processing\n\nAvailable CPUs:     1\n\nSimulator binary:   /x/bin/vacask\nModule path:\n  /x/lib/vacask/mod\n" +
        (compiler.Length > 0 ? "OpenVAF-Reloaded compiler: " + compiler + "\n" : "OpenVAF-Reloaded compiler not found.\n") +
        "\nNo input file specified.\n";

    private string Stub(string name, string output, int exitCode = 0)
    {
        string path = Path.Combine(_tmp, name);
        File.WriteAllText(path, "#!/bin/sh\ncat <<'EOF'\n" + output + "\nEOF\nexit " + exitCode + "\n");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }

    private SolverDiscovery Isolated(string command)
    {
        var d = SolverDiscovery.Create(SolverTool.Vacask);
        d.PreferredCommand  = () => null;
        d.ReadEnvironment   = name => name == "PATH" ? _tmp : null;
        d.CandidateCommands = [command];
        d.SearchDirectories = [];
        d.SpackRoots        = [];
        d.CondaBases        = [];
        d.InstallRoots      = [Path.Combine(_tmp, "solvers")];
        d.CacheDirectory    = Path.Combine(_tmp, "cache");
        return d;
    }

    // ── R-vck1-1: the banner, the compiler, a copy that does not run ───────────────────────────────

    [Fact]
    public void Discovery_ReadsTheBanner_NamesTheCompiler_AndReportsACopyThatDoesNotRunAsBroken()
    {
        if (OperatingSystem.IsWindows()) return;   // the stubs are shell scripts

        // The version is the banner's, because 0.3.4 has no --version; the full stop that ends the sentence is not part of it.
        Assert.Equal("0.3.4", SolverDiscovery.ParseVersion(SolverTool.Vacask, DumpPaths(""))!.Version);
        Assert.Null(SolverDiscovery.ParseVersion(SolverTool.Vacask, "** ngspice-47 : Circuit level simulation program"));

        string compiler = Stub("openvaf-r", "OpenVAF-Reloaded osdi_0.5_20260820-7-gde9c640b");
        Stub("vacask", DumpPaths(compiler));
        var found = Isolated("vacask").Find(out _);
        Assert.NotNull(found);
        Assert.Equal("0.3.4", found!.Version);
        Assert.True(found.Validated);
        Assert.Equal(compiler, found.Compiler!.Path);
        Assert.Equal("OpenVAF-Reloaded osdi_0.5_20260820-7-gde9c640b", found.Compiler.Version);
        Assert.Contains("Verilog-A compiler: found at " + compiler, SolverDiscovery.Vacask.DescribeForSettings(found, []));

        // No compiler: usable, and the row says what that costs.
        Stub("vacask", DumpPaths(""));
        found = Isolated("vacask").Find(out _);
        Assert.NotNull(found);
        Assert.Null(found!.Compiler);
        Assert.Contains("circuitRF's own Verilog-A devices cannot run", SolverDiscovery.Vacask.DescribeForSettings(found, []));

        // A copy that fails to start is broken, said so, and is not found.
        Stub("vacask", "./vacask: error while loading shared libraries: libklu.so.2: cannot open shared object file", 127);
        var d = Isolated("vacask");
        Assert.Null(d.Find(out var rejected));
        Assert.Contains("did not run: ./vacask: error while loading shared libraries: libklu.so.2", string.Join(" ", rejected));

        // Something else with that name is not VACASK.
        Stub("vacask", "usage: vacask [options]");
        Assert.Null(Isolated("vacask").Find(out rejected));
        Assert.Contains("which is not VACASK", string.Join(" ", rejected));
    }

    // ── R-vck1-1: the C-library floor, read from the program before it is started ───────────────────

    [Fact]
    public void TheCLibraryFloorIsReadFromTheProgram_AndACopyAboveItIsRefusedWithWhatItNeeds()
    {
        string elf = Path.Combine(_tmp, "fake-elf");
        var bytes = new byte[] { 0x7F, (byte)'E', (byte)'L', (byte)'F' }
            .Concat(Encoding.ASCII.GetBytes("\0GLIBC_2.2.5\0GLIBC_2.39\0GLIBC_2.34\0GLIBC_PRIVATE\0")).ToArray();
        File.WriteAllBytes(elf, bytes);
        Assert.Equal(new Version(2, 39), LinuxLibc.Needed(elf));

        Assert.Equal("it needs glibc 2.39 or newer, and this computer has 2.35", LinuxLibc.Refusal(elf, new Version(2, 35)));
        Assert.Null(LinuxLibc.Refusal(elf, new Version(2, 39)));
        Assert.Null(LinuxLibc.Refusal(elf, new Version(2, 41)));

        string text = Path.Combine(_tmp, "script");
        File.WriteAllText(text, "#!/bin/sh\n# GLIBC_9.99\n");
        Assert.Null(LinuxLibc.Needed(text));   // not an ELF: no floor to read
    }

    // ── R-vck1-2/3: the recipes ─────────────────────────────────────────────────────────────────────

    [Fact]
    public void TheRecipes_PinUpstreamsRelease_ChecksumEveryDownload_AndSayWhatEachPlatformDoes()
    {
        var all = SolverRecipes.All.Where(r => r.Tool == SolverTool.Vacask).ToList();
        string[] ids = ["vacask-0.3.4-linux-x64", "vacask-0.3.4-macos-arm64", "vacask-0.3.4-macos-x64",
                        "vacask-0.3.4-windows-arm64", "vacask-0.3.4-windows-x64"];
        Assert.Equal(ids, all.Select(r => r.Id).Order(StringComparer.Ordinal));

        foreach (var r in all)
            foreach (var s in r.Sources.Where(s => s.FetchedBy == "circuitRF"))
            {
                Assert.Matches("^[0-9a-f]{64}$", s.Sha256 ?? "");
                Assert.StartsWith("https://codeberg.org/arpadbuermen/VACASK/releases/download/_0.3.4/", s.Url);
            }

        var winArm = all.Single(r => r.Id == "vacask-0.3.4-windows-arm64");
        Assert.True(winArm.Emulated);
        Assert.Equal(all.Single(r => r.Id == "vacask-0.3.4-windows-x64").Sources[0].Sha256, winArm.Sources[0].Sha256);   // the x64 archive
        Assert.False(all.Single(r => r.Id == "vacask-0.3.4-windows-x64").Emulated);
        Assert.EndsWith("_linux-x86_64.tar.gz", all.Single(r => r.Id == "vacask-0.3.4-linux-x64").Sources[0].Url);

        // Linux arm64: by hand, naming upstream's instructions.
        Assert.Null(SolverRecipes.For(SolverTool.Vacask, null, RecipePlatform.Linux, RecipeArchitecture.Arm64, SolverRecipes.All));
        Assert.Contains("codeberg.org/arpadbuermen/VACASK", SolverRecipes.ByHand(SolverTool.Vacask));

        // macOS: a build, both commits pinned and checked, generic code, and nothing run through a shell or outside the home.
        foreach (var mac in all.Where(r => r.Platform == RecipePlatform.MacOS))
        {
            Assert.True(SolverInstaller.BuildsFromSource(mac));
            Assert.Equal(2, mac.Steps.Count(s => s.Expect is { Length: 40 }));
            Assert.Contains(mac.Steps, s => s.Arguments.Contains("-DOPENVAF_OPTIONS=--target_cpu generic"));
            Assert.Contains("c1a1c84f1b2b9aa71c0cddf06e555441434db7b7", mac.Steps.Select(s => s.Expect));
            Assert.Contains("de9c640b0744847d5555006c9cae7b656fd99360", mac.Steps.Select(s => s.Expect));
            Assert.Equal("${home}/prefix/bin/vacask", mac.Program);
            var plan = new SolverInstaller(Path.Combine(_tmp, "solvers")).ResolvedPlan(mac, "/HOME", new System.Collections.Generic.Dictionary<string, string> { ["git"] = "/usr/bin/git", ["cargoDir"] = "/c" });
            Assert.DoesNotContain(plan, l => l.Contains("sudo") || l.Contains("brew install"));
            Assert.All(mac.Steps.Where(s => s.Command == "/bin/rm"), s => Assert.All(s.Arguments.Skip(1), a => Assert.StartsWith("${home}/", a)));
        }
    }

    // ── Gate 5: the macOS build refuses before it fetches anything, and names each remedy ───────────

    [Fact]
    public void WithHomebrewAbsent_TheMacBuildRefusesBeforeFetching_AndNamesEveryRemedy()
    {
        string absent = Path.Combine(_tmp, "no-homebrew");
        string text = SolverRecipes.ShippedText["vacask-0.3.4-macos-arm64.json"].Replace("/opt/homebrew", absent, StringComparison.Ordinal);
        var recipe = SolverRecipes.Parse(text, out string? error);
        Assert.True(recipe is not null, error);

        string root = Path.Combine(_tmp, "solvers");
        var installer = new SolverInstaller(root) { Discovery = t => SolverDiscovery.Create(t) };
        var check = installer.CheckPrerequisites(recipe!);
        Assert.False(check.Ok);
        Assert.Contains(check.Missing, m => m.Contains("Homebrew's llvm@18"));
        Assert.Contains(check.Missing, m => m.Contains("Homebrew's tomlplusplus"));
        Assert.Contains("brew install llvm@18 cmake ninja bison flex suite-sparse openblas boost tomlplusplus", check.Commands);
        Assert.Contains(check.Commands, c => c.Contains("brew.sh"));   // Homebrew itself, which is the first thing missing

        var outcome = installer.Install(recipe!);
        Assert.Equal(InstallStatus.Refused, outcome.Status);
        Assert.Contains("nothing was downloaded", outcome.Report);
        Assert.Contains("brew install llvm@18", outcome.Report);
        string home = installer.HomeFor(recipe!);
        Assert.False(Directory.Exists(home));
        Assert.False(Directory.Exists(SolverHomes.Partial(home)));
        Assert.False(Directory.Exists(Path.Combine(home, "downloads")));
    }

    // ── Gate 4 (cancel): a cancelled build leaves no home and no record ───────────────────────────────

    [Fact]
    public void ACancelledBuild_RemovesWhatItBuilt_WhenTheRecipeSaysSo_AndOtherwiseLeavesItForTheNextAttempt()
    {
        if (OperatingSystem.IsWindows()) return;   // the long step is /bin/sleep
        string Json(bool discard) => $$"""
            {
              "id": "vacask-0.3.4-linux-x64", "tool": "vacask", "version": "0.3.4", "platform": "linux", "architecture": "x64",
              "layout": "in-place", "layoutNote": "a test's build", "discardOnCancel": {{(discard ? "true" : "false")}},
              "sources": [ { "url": "https://example.invalid/x.git", "fetchedBy": "git", "checksumNote": "a test" } ],
              "prerequisites": [],
              "steps": [
                { "name": "Leave something", "kind": "write", "path": "${home}/src/left-behind", "lines": ["x"] },
                { "name": "Wait", "kind": "run", "command": "/bin/sleep", "arguments": ["60"] }
              ],
              "program": "${home}/prefix/bin/vacask",
              "measured": { "minutes": null, "diskGB": null, "source": "a test" },
              "knownFailures": []
            }
            """;
        foreach (bool discard in new[] { true, false })
        {
            string root = Path.Combine(_tmp, "solvers-" + discard);
            var recipe = SolverRecipes.Parse(Json(discard), out string? error);
            Assert.True(recipe is not null, error);
            Assert.Equal(discard, recipe!.DiscardOnCancel);
            var installer = new SolverInstaller(root) { Discovery = t => SolverDiscovery.Create(t) };

            using var cts = new System.Threading.CancellationTokenSource();
            var control = new RunControl { Token = cts.Token, Progress = new Inline(p => { if (p.Stage == "Wait") cts.CancelAfter(200); }) };
            var outcome = installer.Install(recipe, control);

            Assert.Equal(InstallStatus.Cancelled, outcome.Status);
            string home = installer.HomeFor(recipe);
            Assert.False(File.Exists(Path.Combine(home, SolverHomes.RecordFile)), "a cancelled build published a record");
            Assert.Equal(!discard, Directory.Exists(home));   // gone at once, or waiting for the next attempt as every other recipe's does
            Assert.Empty(SolverHomes.Published(SolverTool.Vacask, [root]));
        }
    }

    // ── R-vck1-5: the registry ──────────────────────────────────────────────────────────────────────

    [Fact]
    public void VacaskIsListedBesideNgspice_WithItsOwnToolIdAndEnvironmentVariable()
    {
        Assert.Equal([SolverTool.Ngspice, SolverTool.Vacask], CircuitSolvers.Tools);
        Assert.Contains(SolverTool.Vacask, CircuitSolvers.AllTools);
        Assert.Equal("vacask", SolverHomes.ToolId(SolverTool.Vacask));
        Assert.Equal(SolverTool.Vacask, SolverHomes.ToolFromId("VACASK"));
        Assert.Equal("CIRCUITRF_VACASK", SolverDiscovery.Vacask.EnvironmentVariable);
        Assert.Equal(["vacask"], SolverDiscovery.Vacask.CandidateCommands);
        Assert.Null(VacaskLocator.Find() is { } p && !File.Exists(p.Path) ? p : null);   // whatever is found is a real file
    }
}

file sealed class Inline(Action<RunProgress> report) : IProgress<RunProgress>
{
    public void Report(RunProgress value) => report(value);
}
