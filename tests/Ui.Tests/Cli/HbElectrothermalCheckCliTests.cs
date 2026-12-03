using System.Diagnostics;
using Xunit.Abstractions;

namespace CircuitRF.Ui.Tests.Cli;

/// <summary>What HB's electrothermal loop would refuse, <c>check</c> refuses first, by the same coded diagnostic.</summary>
public sealed class HbElectrothermalCheckCliTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "crf-et-check-" + Guid.NewGuid().ToString("N")[..12]);
    public void Dispose() { try { Directory.Delete(_root, true); } catch { /* best effort */ } }

    [Theory]
    [InlineData("ThermalDevices=\"D9\" Rth=\"50\"", "hb.electrothermal.unknown-device")]
    [InlineData("ThermalDevices=\"R1\" Rth=\"50\"", "hb.electrothermal.no-dissipation")]
    [InlineData("ThermalDevices=\"D1\" Rth=\"50 60\"", "hb.electrothermal.rth-shape")]
    [InlineData("ThermalDevices=\"D1\" Rth=\"-5\"", "hb.electrothermal.rth-invalid")]
    [InlineData("ThermalDevices=\"D1=F1\" Rth=\"none.thermal.npy\"", "hb.electrothermal.rth-file")]
    [InlineData("ThermalDevices=\"D1\" Rth=\"50\" ThermalMaxIter=0", "hb.electrothermal.bad-setting")]
    [InlineData("ThermalDevices=\"D1\" Rth=\"50\" NumFreqs=2 Tone[1]=1 Tone[2]=1.1", "hb.electrothermal.multitone")]
    public void Check_RefusesWhatTheLoopWould(string keys, string id)
    {
        Directory.CreateDirectory(_root);
        string path = Path.Combine(_root, "et.cnl");
        File.WriteAllText(path, $"Idc:I1 a 0 Idc=1e-3\nDiode:D1 a 0\nR:R1 a 0 R=1e6\nanalysis HB1 type=hb Tone=1 ToneUnit=GHz MaxHarm=3 {keys}\n");
        var check = RunCli("check", path, "--json");
        output.WriteLine(check.StdOut + check.StdErr);
        Assert.Equal(1, check.ExitCode);
        Assert.Contains(id, check.StdOut, StringComparison.Ordinal);
    }

    private static (int ExitCode, string StdOut, string StdErr) RunCli(params string[] args)
    {
        var psi = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        psi.ArgumentList.Add(CliDll());
        foreach (string a in args) psi.ArgumentList.Add(a);
        using var proc = Process.Start(psi)!;
        var outTask = proc.StandardOutput.ReadToEndAsync();
        var errTask = proc.StandardError.ReadToEndAsync();
        proc.WaitForExit();
        return (proc.ExitCode, outTask.GetAwaiter().GetResult(), errTask.GetAwaiter().GetResult());
    }

    private static string CliDll()
    {
        string cliDir = System.Reflection.CustomAttributeExtensions
            .GetCustomAttributes<System.Reflection.AssemblyMetadataAttribute>(typeof(HbElectrothermalCheckCliTests).Assembly)
            .First(a => a.Key == "CliDir").Value!;
        return Path.GetFullPath(Path.Combine(cliDir, "CircuitRF.Cli.dll"));
    }
}
