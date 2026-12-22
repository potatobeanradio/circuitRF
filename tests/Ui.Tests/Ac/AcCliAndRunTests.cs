using System.Diagnostics;
using System.Reflection;
using CircuitRF.Core.Design;
using CircuitRF.Design.Circuit;
using CircuitRF.Render.DataDisplay;
using RfCore.Data;
using RfCore.Export;
using Xunit;

namespace CircuitRF.Ui.Tests.Ac;

/// <summary>brief VCK-4: the AC run through Simulate's path, the verb as a process against it, a sweep around it, the preset plot, and the
/// refusal of a bench with no stimulus.</summary>
public sealed class AcCliAndRunTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("ac-").FullName;
    public void Dispose() { try { Directory.Delete(_dir, recursive: true); } catch { } }

    private const string Rc = """
        Vdc:V1 in 0 Vdc=0 AcMag=Vac
        R:R1 in out R=1 kOhm
        C:C1 out 0 C=1 nF
        Vac = 1
        analysis AC1 type=ac Start=1k Stop=10M Points=13 log
        """;

    private string Write(string name, string text)
    {
        string path = Path.Combine(_dir, name);
        File.WriteAllText(path, text);
        return path;
    }

    private static RunResult Evaluate(string cnl, string analysis)
    {
        var circuit = PreparedCircuit.FromFile(cnl, Path.GetDirectoryName(cnl));
        var plan = CircuitEvaluation.Plan(circuit, new CircuitEvaluationRequest { Analyses = [analysis], Measurements = true });
        return CircuitEvaluation.Execute(plan, null, true, [], null);
    }

    [Fact]
    public void Simulate_RunsTheAc_AndTheVerbExportsTheSameBytes()
    {
        string cnl = Write("rc.cnl", Rc);
        var result = Evaluate(cnl, "AC1");
        Assert.True(result.Status == RunStatus.Success, result.StatusMessage);
        var v = result.Results[0].Data["V"];
        Assert.Equal(["freq", "node"], v.Axes.Select(a => a.Name));
        int o = Array.IndexOf(v.Axes[1].Labels!, "out");
        var f = v.Axes[0].Values;
        for (int k = 0; k < f.Length; k++)
        {
            var h = 1 / new System.Numerics.Complex(1, 2 * Math.PI * f[k] * 1e3 * 1e-9);
            Assert.True((v.ComplexValues[k * v.Axes[1].Length + o] - h).Magnitude < 1e-9);
        }

        string inProcess = Path.Combine(_dir, "in.npy");
        DataSetExporter.Export(result.GroupedResults!, inProcess, ExportFormat.Npy, new ExportOptions(Format: ExportFormat.Npy));
        string viaCli = Path.Combine(_dir, "cli.npy");
        var cli = RunCli("ac", cnl, "-o", viaCli);
        Assert.True(cli.ExitCode == 0, cli.StdErr);
        Assert.Equal(File.ReadAllBytes(inProcess), File.ReadAllBytes(viaCli));
    }

    [Fact]
    public void TheVerb_OverridesTheDirective_AndASweepAroundIt_IsPromoted()
    {
        string cnl = Write("sw.cnl", Rc + "\nanalysis SW1 type=parametric_sweep Var=Vac Inner=AC1 Values=1,2\n");
        string npy = Path.Combine(_dir, "sw.npy");
        var cli = RunCli("ac", cnl, "-a", "AC1", "--start", "10k", "--stop", "1M", "--points", "5", "-o", npy);
        Assert.True(cli.ExitCode == 0, cli.StdErr);
        var v = Evaluate(cnl, "AC1").Results[0].Data["V"];
        Assert.Equal(["Vac", "freq", "node"], v.Axes.Select(a => a.Name));
        Assert.Equal(13, v.Axes[1].Length);   // the library's own run keeps the directive; the verb's override is its own
        Assert.True(File.Exists(npy));
        Assert.Contains("Parametric sweep 'SW1'", cli.StdErr);
        // the override replaces the directive: a bench with no sweep around it runs the 5 points
        var plain = RunCli("ac", Write("plain.cnl", Rc), "--start", "10k", "--stop", "1M", "--points", "5", "--linear");
        Assert.True(plain.ExitCode == 0, plain.StdErr);
        Assert.Contains("5 pts, 1E+04–1E+06 Hz", plain.StdErr);
    }

    [Fact]
    public void ABenchWithNoStimulus_ExitsOne_NamingAcMag()
    {
        var cli = RunCli("ac", Write("none.cnl", Rc.Replace(" AcMag=Vac", "")));
        Assert.Equal(1, cli.ExitCode);
        Assert.Contains("AcMag", cli.StdErr + cli.StdOut);
    }

    [Fact]
    public void ThePreset_PlotsTheFirstLabelledNet_AsMagnitudeAndPhase()
    {
        var ds = Evaluate(Write("rc.cnl", Rc), "AC1").GroupedResults!;
        Assert.True(AcPreset.Available(ds));
        var plots = AcPreset.Build(ds, "rc.npy");
        Assert.Equal(2, plots.Count);
        Assert.Equal(DependentVarFormat.Db, plots[0].Traces[0].YAxis);
        Assert.Equal(DependentVarFormat.Phase, plots[1].Traces[0].YAxis);
        Assert.Equal(AxisScale.Log, plots[0].Axes!.XScale);
        Assert.False(AcPreset.Available(Evaluate(Write("tr.cnl", Rc.Replace("type=ac Start=1k Stop=10M Points=13 log", "type=tran Stop=1u")), "AC1").GroupedResults));
    }

    private static (int ExitCode, string StdOut, string StdErr) RunCli(params string[] args)
    {
        var psi = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        string cliDir = typeof(AcCliAndRunTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "CliDir").Value!;
        psi.ArgumentList.Add(Path.GetFullPath(Path.Combine(cliDir, "CircuitRF.Cli.dll")));
        foreach (string a in args) psi.ArgumentList.Add(a);
        using var proc = Process.Start(psi)!;
        var outTask = proc.StandardOutput.ReadToEndAsync();
        var errTask = proc.StandardError.ReadToEndAsync();
        proc.WaitForExit();
        return (proc.ExitCode, outTask.GetAwaiter().GetResult(), errTask.GetAwaiter().GetResult());
    }
}
