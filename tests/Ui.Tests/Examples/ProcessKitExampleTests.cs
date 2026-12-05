// ================================================================
//  ProcessKitExampleTests.cs — the "Process Kit" example (brief-pk-8 R-pk8-1), on a copy as File ▸ New ▸ Examples makes
//  one: no .generated-cells. Each test is one of the claims its README makes; ProcessKitExampleAuthoring rebuilds the files.
// ================================================================

using System.Text.RegularExpressions;
using CircuitRF.Ui.Tests.Em3d;
using Xunit;

namespace CircuitRF.Ui.Tests.Examples;

public sealed class ProcessKitExampleTests : IDisposable
{
    private readonly string _ws = Directory.CreateTempSubdirectory("crf-process-kit-example-").FullName;

    public ProcessKitExampleTests()
    {
        string from = Path.Combine(PalaceBackendTests.RepoRoot(), "examples", "Process Kit");
        foreach (string file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(from, file);
            if (rel.Split(Path.DirectorySeparatorChar)[0] == ".generated-cells") continue;
            string to = Path.Combine(_ws, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(file, to);
        }
    }

    public void Dispose() { try { Directory.Delete(_ws, true); } catch (IOException) { } }

    private (int Code, string Out, string Err) Cli(params string[] args) => CliProcess.Run(PalaceBackendTests.RepoRoot(), [], args);

    /// <summary>The warnings the README explains, and no other: the unchecked rules, the bench temperature, the sub-cells
    /// checked at the nominal temperature, and the cells that are not benches.</summary>
    private static readonly Regex Stated = new(
        @"rule\(s\) of ""ExampleGaAs"" not checked|Ambient temperature 25 °C|is a one-temperature model, valid at 25 °C"
      + @"|no analysis will dispatch|Global 'temp' could not be resolved");

    /// <summary>The workspace checks with no error — its layout under the kit's design rules included — and every warning
    /// is one the README explains.</summary>
    [Fact]
    public void Check_FindsNoError_AndOnlyTheWarningsTheReadmeExplains()
    {
        var (code, stdout, stderr) = Cli("check", _ws);
        string report = stdout + stderr;
        Assert.True(code == 0, report);
        var warnings = report.Split('\n').Where(l => l.StartsWith("warning:", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(warnings);
        Assert.All(warnings, w => Assert.Matches(Stated, w));
    }

    /// <summary>The amplifier's layout, made by Update Layout from Schematic, matches its schematic.</summary>
    [Fact]
    public void TheAmplifiersLayout_MatchesItsSchematic()
    {
        var (code, stdout, stderr) = Cli("lvs", Path.Combine(_ws, "Amp"));
        Assert.True(code == 0, stdout + stderr);
    }

    /// <summary>The fitted transistor meets the kit's tolerances against the power sweep held out of its fit.</summary>
    [Fact]
    public void TheFittedFet_MeetsTheKitsTolerances()
    {
        var (code, stdout, stderr) = Cli("model", "validate", Path.Combine(_ws, "ExampleGaAs", "fits", "fet-a_4x50.cmc"));
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains("Power sweep_10GHz", stdout);
    }

    /// <summary>Every analysis the two benches declare runs: the stage's DC point is the README's, and the loadpull drives
    /// every load to compression.</summary>
    [Fact]
    public void TheBenchesRun()
    {
        string bench = Path.Combine(_ws, "Amp Bench", "schematic", "Amp Bench.csch");
        var dc = Cli("dc", bench);
        Assert.True(dc.Code == 0, dc.Err);
        double id = double.Parse(Regex.Match(dc.Out, @"Id = ([-0-9.Ee+]+)").Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        Assert.InRange(id, 0.011, 0.012);

        foreach (string verb in new[] { "sparam", "hb" })
        {
            var run = Cli(verb, bench);
            Assert.True(run.Code == 0, verb + ": " + run.Err);
        }

        var lp = Cli("lp", Path.Combine(_ws, "FET Loadpull", "schematic", "FET Loadpull.csch"));
        Assert.True(lp.Code == 0, lp.Err);
        Assert.Contains("37 reached compression", lp.Out);
    }
}
