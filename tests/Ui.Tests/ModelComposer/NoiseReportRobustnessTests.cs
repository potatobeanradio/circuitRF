using System.Globalization;
using CircuitRF.Core.Devices.Composed;
using CircuitRF.Design.Modeling;
using CircuitRF.Render.DataDisplay;
using RfCore.Data;
using RfCore.Export;
using Xunit.Abstractions;

namespace CircuitRF.Ui.Tests.ModelComposer;

/// <summary>
/// A report and a comparison over noise data that is damaged or out of reach end as a written folder, a readable
/// <c>report.npy</c> and a PDF — the path Generate, Export PDF and <c>model report --pdf</c> take — never an exception.
/// The <c>.npy</c> read-back is the case an unreadable header once crashed Export PDF on.
/// </summary>
public sealed class NoiseReportRobustnessTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("noise-robust-").FullName;
    public void Dispose() { try { Directory.Delete(_dir, recursive: true); } catch { } }

    private static string Example()
    {
        for (string? d = AppContext.BaseDirectory; d is not null; d = Path.GetDirectoryName(d))
            if (File.Exists(Path.Combine(d, "circuitRF.slnx")))
                return Path.Combine(d, "examples", "Model Composer", "synthetic-gan", "gan_4x125.cmodel");
        throw new DirectoryNotFoundException("repository root");
    }

    private static readonly ReportOptions NoiseOnly = ReportOptions.Default with
    {
        Dc = false, Thermal = false, Charge = false, CapacitanceSlices = false, SParams = false, PaModes = false, LargeSignal = false,
    };

    /// <summary>Each case: the noise file's lines and the sources the Noise step lists for it.</summary>
    public static TheoryData<string> Cases => new()
    {
        "nonfinite", "zero-rn", "gamma-at-and-past-one", "zero-and-negative-frequency", "duplicate-frequency",
        "unreachable-current", "one-reachable-one-not", "missing-file", "touchstone-without-noise", "malformed-row",
        "nothing-usable",
    };

    /// <summary>The cases where no bias can be compared at all.</summary>
    private static readonly HashSet<string> NoneUsable =
        ["unreachable-current", "missing-file", "touchstone-without-noise", "malformed-row", "nothing-usable"];

    private string Setup(string name)
    {
        string cmc = ExportFixture.Document();
        string dir = Path.GetDirectoryName(cmc)!;
        void Lines(string file, params string[] lines) => File.WriteAllLines(Path.Combine(dir, file), lines);
        const string ok = "-0.5 20 6e9 0.8 0.6 40 12";
        NoiseSource[] sources = [new("noise.txt", Fingers: 4, UnitWidth: 125e-6)];
        switch (name)
        {
            case "nonfinite": Lines("noise.txt", "-0.5 20 2e9 NaN 0.6 30 12", "-0.5 20 6e9 Infinity 0.6 40 -Infinity", ok); break;
            case "zero-rn": Lines("noise.txt", "-0.5 20 2e9 0.5 0.6 30 0", ok); break;
            case "gamma-at-and-past-one": Lines("noise.txt", "-0.5 20 2e9 0.5 1 30 12", "-0.5 20 4e9 0.5 1.7 30 12", ok); break;
            case "zero-and-negative-frequency": Lines("noise.txt", "-0.5 20 0 0.5 0.6 30 12", "-0.5 20 -2e9 0.5 0.6 30 12", ok); break;
            case "duplicate-frequency": Lines("noise.txt", ok, ok, "-0.5 20 6e9 0.9 0.5 45 11"); break;
            case "unreachable-current":
                Lines("noise.txt", ok);
                sources = [new("noise.txt", -0.5, 20, 4, 125e-6, 50.0)];   // 50 A: no gate voltage draws it
                break;
            case "one-reachable-one-not":
                Lines("noise.txt", ok); Lines("far.txt", ok);
                sources = [new("noise.txt", Fingers: 4, UnitWidth: 125e-6), new("far.txt", -0.5, 20, 4, 125e-6, 50.0)];
                break;
            case "missing-file": sources = [new("absent.txt", Fingers: 4, UnitWidth: 125e-6)]; break;
            case "touchstone-without-noise":
                Lines("dev.s2p", "# GHz S MA R 50", "6 0.5 -40 2 120 0.05 30 0.6 -20");
                sources = [new("dev.s2p", -0.5, 20, 4, 125e-6)];
                break;
            case "malformed-row": Lines("noise.txt", ok, "-0.5 20 7e9 0.8 0.6"); break;
            case "nothing-usable": Lines("noise.txt", "-0.5 20 2e9 NaN 0.6 30 12", "-0.5 20 6e9 0.8 1.2 40 12"); break;
        }
        CmcFile.Write(cmc, NoiseFit.WithSettings(CmcFile.Read(cmc), new NoiseFitSettings(sources)));
        return cmc;
    }

    /// <summary>The section reads as a result: no NaN or infinity in a line, a table cell or a score, and the reason
    /// given when nothing could be compared.</summary>
    private static void Readable(ReportSection noise, string name)
    {
        string text = string.Join("\n", noise.Lines.Concat(noise.Scores.Select(r => r.Result))
            .Concat(noise.ResultTables.Concat(noise.ConditionTables).SelectMany(tb => tb.Rows.SelectMany(r => r))));
        Assert.DoesNotContain("NaN", text);
        Assert.DoesNotContain("Infinity", text);
        if (NoneUsable.Contains(name)) Assert.Equal(ModelValidationReport.NoneCompared, noise.Lines[0]);
        if (name is "nonfinite" or "zero-rn" or "gamma-at-and-past-one" or "zero-and-negative-frequency" or "duplicate-frequency" or "nothing-usable")
            Assert.Contains(noise.Lines, l => l.Contains("left out"));
    }

    /// <summary>The steps after Generate, as the window and the CLI take them; the <c>.npy</c> read back as Export PDF reads it.</summary>
    private void WriteAndDraw(ModelReport report, string name)
    {
        string folder = Path.Combine(_dir, name);
        var written = ModelValidationReport.Write(report, folder);
        string cdd = ModelReportDisplayPreset.WriteDocument(report, folder);
        foreach (string npy in written.Where(f => f.EndsWith(".npy", StringComparison.OrdinalIgnoreCase)))
            DataSetImporter.Import(npy);
        string pdf = ModelReportDisplayPreset.WritePdf(cdd, Path.Combine(_dir, name + ".pdf"));
        byte[] bytes = File.ReadAllBytes(pdf);
        Assert.True(bytes.Length > 1000 && bytes.AsSpan(0, 5).SequenceEqual("%PDF-"u8), $"{name}: not a PDF");
        Assert.Contains("%%EOF", System.Text.Encoding.ASCII.GetString(bytes, Math.Max(0, bytes.Length - 64), Math.Min(64, bytes.Length)));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Report_DamagedNoiseData_WritesAReadableFolderAndPdf(string name)
    {
        string cmc = Setup(name);
        var report = ModelValidationReport.Generate(cmc, Example(), NoiseOnly);
        var noise = report.Sections.Single(s => s.Name == "Noise");
        foreach (string line in noise.Lines) output.WriteLine(line);
        Readable(noise, name);
        WriteAndDraw(report, name);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Compare_DamagedNoiseData_WritesAReadableFolderAndPdf(string name)
    {
        string cmc = Setup(name);
        var m = CmodelFile.Read(Example());
        string b = Path.Combine(_dir, "b.cmodel");
        CmodelFile.Write(m with { Core = m.Core with { Noise = new ModelNoise(null, NoiseValue.Of(1500)) } }, b);
        var o = NoiseOnly with { FrequencyHz = 6e9, Vgs = -0.5, Vds = 20 };
        var report = ModelComparison.Generate(cmc, Example(), b, o);
        var noise = report.Sections.Single(s => s.Name == "Noise");
        foreach (string line in noise.Lines) output.WriteLine(line);
        Readable(noise, name);
        WriteAndDraw(report, "compare-" + name);
    }
}
