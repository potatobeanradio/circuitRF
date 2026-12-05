// brief-pk-1-process-fields-and-validator.md — the four process fields of a .ctech (Sources, Stated, UncheckedRules,
// Devices) and the checks on them. One test per claim, on an invented process derived from the shipped GaAs technology.

using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Reference;
using CircuitRF.Diagnostics;
using Xunit;

namespace CircuitRF.Ui.Tests.ProcessKits;

public sealed class Pk1ProcessFieldsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "crf-pk1-" + Guid.NewGuid().ToString("N"));

    public Pk1ProcessFieldsTests() => Directory.CreateDirectory(Path.Combine(_dir, "models"));
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { /* best effort */ } }

    /// <summary>
    /// The invented process. Derived values from the shipped stackup: the MIM dielectric (εr 6.8, 0.2 µm) gives
    /// 301 pF/mm²; Metal1 (4.1e7 S/m, 3 µm) gives 8.13 mΩ/sq; the resistor film states 50 Ω/sq. "Metal1 sheet" is
    /// planted at 9.5 mΩ/sq — 14 % from the derived value, beyond the 10 % tolerated — and is the one disagreement.
    /// </summary>
    private static Technology Invented()
    {
        var tech = ShippedTechnologies.Load("mmic-GaAs_2LM_100um");
        tech.Name = "Example process";
        tech.Sources = new()
        {
            ["Layers[Metal1].Key"]                  = "Example design manual §1, layer table",
            ["Stackup.Layers[GaAs]"]                = "Example design manual §7, substrate table",
            ["Materials[Gold].Sigma20"]             = "Example model handbook §12, metal table",
            ["DrcRules[Metal1 Min Width].ValueDbu"] = "Example design manual §5, table Metal 1, row M1.1",
            ["Stated[MIM density]"]                 = "Example design manual §6, capacitor table",
        };
        tech.Stated =
        [
            new() { Name = "MIM density",    Quantity = "CapacitanceDensity", Of = "MIM Dielectric", Value = 301,    Unit = "pF/mm2" },
            new() { Name = "Resistor sheet", Quantity = "SheetResistance",    Of = "Resistor",       Value = 50,     Unit = "Ohm/sq" },
            new() { Name = "Metal1 sheet",   Quantity = "SheetResistance",    Of = "Metal1",         Value = 0.0095, Unit = "Ohm/sq" },
        ];
        tech.UncheckedRules =
        [
            new() { Name = "TF.9", Text = "Resistor squares (length over width) 0.5 min.",   Layers = ["Resistor"], Reason = "NoRuleKind" },
            new() { Name = "M2.4", Text = "Where the second resistor film is used, Metal2 spacing to it 6 min.", Layers = ["Metal2"], Reason = "Conditional" },
            new() { Name = "GA.5", Text = "Each gate finger is fed from the gate bus on one side only.", Reason = "Prose" },
        ];
        tech.Devices =
        [
            new()
            {
                Name = "FET-A", Kind = "Fet", Terminals = ["G", "D", "S", "T"],
                Parameters =
                [
                    new() { Name = "NOF", Default = 4,  Min = 2,  Max = 8,   Step = 2, Description = "Number of fingers" },
                    new() { Name = "UGW", Default = 50, Min = 25, Max = 100, Unit = "um", Description = "Unit gate width" },
                ],
                ValidatedSizes = [new() { ["NOF"] = 2, ["UGW"] = 50 }, new() { ["NOF"] = 4, ["UGW"] = 100 }],
                Model = "models/fet-a.cmodel",
            },
        ];
        return tech;
    }

    private string Write(Technology tech)
    {
        File.Copy(Path.Combine(RepoRoot(), "examples", "Model Composer", "synthetic-gan", "gan_4x125.cmodel"),
                  Path.Combine(_dir, "models", "fet-a.cmodel"), overwrite: true);
        string path = Path.Combine(_dir, "process.ctech");
        TechPersistence.SaveToFile(path, tech);   // writes the shipped material library beside it, as a save does
        return path;
    }

    private IReadOnlyList<TechProblem> Analyze(Technology tech)
        => TechValidation.Analyze(TechPersistence.LoadFromFile(Write(tech)), Path.Combine(_dir, "process.ctech"));

    // ── R-pk1-7 — additive ──────────────────────────────────────────────────────────────────

    [Fact]
    public void TheProcessFieldsRoundTrip_AndATechnologyWithoutThemWritesNoneOfThem()
    {
        string once = TechPersistence.Serialize(Invented());
        Assert.Equal(once, TechPersistence.Serialize(TechPersistence.Deserialize(once)));

        string plain = TechPersistence.Serialize(ShippedTechnologies.Load("mmic-GaAs_2LM_100um"));
        foreach (string key in new[] { "\"Sources\"", "\"Stated\"", "\"UncheckedRules\"", "\"Devices\"" })
            Assert.DoesNotContain(key, plain, StringComparison.Ordinal);
    }

    // ── R-pk1-8 — the validator ─────────────────────────────────────────────────────────────

    [Fact]
    public void TheInventedProcess_ReportsOnlyThePlantedDisagreement_WithBothNumbers()
    {
        var problems = Analyze(Invented()).Where(p => p.Id?.StartsWith("tech.process.", StringComparison.Ordinal) == true).ToList();
        var above = problems.Where(p => p.Severity != DiagnosticSeverity.Info).ToList();
        var d = Assert.Single(above);
        Assert.Equal(TechValidation.Ids.StatedDisagrees, d.Id);
        Assert.Contains("0.0095 Ohm/sq", d.Message, StringComparison.Ordinal);
        Assert.Contains("0.00813 Ohm/sq", d.Message, StringComparison.Ordinal);

        var summary = Assert.Single(problems, p => p.Id == TechValidation.Ids.ProcessSummary);
        Assert.Contains("3 NOT checked", summary.Message, StringComparison.Ordinal);
        Assert.Contains("1 with a model", summary.Message, StringComparison.Ordinal);
    }

    public static TheoryData<string, string> Mutations => new()
    {
        { "source-path",      TechValidation.Ids.SourceUnresolved },
        { "source-unnamed",   TechValidation.Ids.SourceUnnamedList },
        { "stated-unit",      TechValidation.Ids.StatedUnresolved },
        { "rule-reason",      TechValidation.Ids.UncheckedRuleInvalid },
        { "rule-layer",       TechValidation.Ids.UncheckedRuleUnknownLayer },
        { "device-twice",     TechValidation.Ids.DeviceDuplicate },
        { "device-kind",      TechValidation.Ids.DeviceInvalid },
        { "device-step",      TechValidation.Ids.DeviceParameterRange },
        { "device-model",     TechValidation.Ids.DeviceModelMissing },
        { "device-terminals", TechValidation.Ids.DeviceModelTerminals },
        { "device-data",      TechValidation.Ids.DeviceDataMissing },
    };

    [Theory]
    [MemberData(nameof(Mutations))]
    public void EachFault_IsReportedOnce_UnderItsOwnId(string mutation, string id)
    {
        var tech = Invented();
        var fet = tech.Devices![0];
        switch (mutation)
        {
            case "source-path":      tech.Sources!["Stackup.Layers[NoSuchLayer].ThicknessDbu"] = "x"; break;
            case "source-unnamed":   tech.Sources!["Stackup.Layers[Metal1].DrawingLayers[x]"] = "x"; break;
            case "stated-unit":      tech.Stated![0].Unit = "pF/cm2"; break;
            case "rule-reason":      tech.UncheckedRules![0].Reason = "Unknown"; break;
            case "rule-layer":       tech.UncheckedRules![0].Layers = ["No Such Layer"]; break;
            case "device-twice":     tech.Devices!.Add(new() { Name = "FET-A", Kind = "Diode", Terminals = ["A", "C"] }); break;
            case "device-kind":      fet.Kind = "Transistor"; break;
            case "device-step":      fet.Parameters![0].Default = 3; break;
            case "device-model":     fet.Model = "models/missing.cmodel"; break;
            case "device-terminals": fet.Terminals = ["G", "D", "S"]; break;
            case "device-data":      fet.FitData = ["data/dciv"]; break;
        }
        var hits = Analyze(tech).Where(p => p.Id == id).ToList();
        Assert.Single(hits);
    }

    // ── R-pk1-9, R-pk1-10, R-pk1-11 — check, explain, reference ─────────────────────────────

    [Fact]
    public void Check_WarnsAndPasses_OrFailsOnAnError()
    {
        string path = Write(Invented());
        var ok = RunCli("check", path, "--json");
        Assert.Equal(0, ok.ExitCode);
        Assert.Contains(TechValidation.Ids.StatedDisagrees, ok.StdOut, StringComparison.Ordinal);
        Assert.Contains(TechValidation.Ids.ProcessSummary, ok.StdOut, StringComparison.Ordinal);

        var broken = Invented();
        broken.Devices![0].Kind = "Transistor";
        var bad = RunCli("check", Write(broken), "--json");
        Assert.Equal(1, bad.ExitCode);
    }

    [Fact]
    public void ExplainSources_ListsAnUnsourcedValueAsUnsourced()
    {
        var run = RunCli("explain", Write(Invented()), "--sources");
        Assert.Equal(0, run.ExitCode);
        Assert.Contains("unsourced Stackup.Layers[MIM Dielectric].ThicknessDbu", run.StdOut, StringComparison.Ordinal);
        Assert.Contains("sourced Stackup.Layers[GaAs].ThicknessDbu", run.StdOut, StringComparison.Ordinal);
    }

    [Fact]
    public void Reference_ServesTheMethodPage_AndTheTechnologyTopicNamesTheFields()
    {
        Assert.NotNull(ReferenceLibrary.Find("process-kits"));
        var run = RunCli("reference", "technology");
        Assert.Equal(0, run.ExitCode);
        foreach (string field in new[] { "Sources", "Stated", "UncheckedRules", "Devices", "reference process-kits" })
            Assert.Contains(field, run.StdOut, StringComparison.Ordinal);
    }

    // ── helpers ─────────────────────────────────────────────────────────────────────────────

    private sealed record CliRun(int ExitCode, string StdOut, string StdErr);

    private static CliRun RunCli(params string[] args)
    {
        var psi = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = RepoRoot(), RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
        };
        string cliDir = typeof(Pk1ProcessFieldsTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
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
