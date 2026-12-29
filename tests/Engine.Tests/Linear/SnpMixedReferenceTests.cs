using System.Globalization;
using System.Numerics;
using CircuitRF.Core.Design;
using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Netlist;
using CircuitRF.Engine.Transient;
using RfCore;

namespace CircuitRF.Engine.Tests.Linear;

/// <summary>
/// Issue #155: a Touchstone 2 file whose ports have different <c>[Reference]</c> impedances is the network it describes wherever a
/// circuit reads it. Each file here holds a resistor network whose answer is known, referred to 25 Ω at port 1 and 100 Ω at port 2.
/// </summary>
public sealed class SnpMixedReferenceTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("snp-refs-").FullName;
    public void Dispose() { try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } }

    /// <summary>100 Ω to ground, 50 Ω through, 200 Ω to ground.</summary>
    private string Pi => Write("pi.ts", 15.0 / 41, 16.0 / 41, -13.0 / 41);

    /// <summary>100 Ω in series: it has no impedance matrix, so it takes the stamp's other form.</summary>
    private string Series => Write("series.ts", 7.0 / 9, 4.0 / 9, 1.0 / 9);

    private string Write(string name, double s11, double s21, double s22)
    {
        string path = Path.Combine(_dir, name);
        string row = string.Create(CultureInfo.InvariantCulture, $"{s11:R} 0 {s21:R} 0 {s21:R} 0 {s22:R} 0");
        File.WriteAllText(path, "[Version] 2.1\n# Hz S RI R 25\n[Number of Ports] 2\n[Two-Port Data Order] 12_21\n[Number of Frequencies] 4\n" +
            $"[Reference] 25 100\n[Matrix Format] Full\n[Network Data]\n0 {row}\n2e9 {row}\n3e9 {row}\n4e9 {row}\n[End]\n");
        return path;
    }

    private static (ElaboratedNetlist Nl, TestBench Tb) Read(string cnl)
    {
        var (lib, tb) = new CnlReader().Read(cnl);
        return (new Elaborator(lib).Elaborate(tb), tb);
    }

    private static void SIs(string parts, double s11, double s21, double s22)
    {
        var s = SParameterEngine.Run(Read("Port:P1 a 0 Num=1 Z=50 Ohm\nPort:P2 b 0 Num=2 Z=50 Ohm\n" + parts).Nl, [2e9, 2.5e9])["S"];
        for (int f = 0; f < 2; f++)
            foreach (var (i, j, want) in new[] { (0, 0, s11), (0, 1, s21), (1, 0, s21), (1, 1, s22) })
                Assert.True(((Complex)s[f, i, j] - want).Magnitude < 1e-9, $"S{i + 1}{j + 1} = {s[f, i, j]}, expected {want}");
    }

    [Fact]
    public void AnSnP_IsTheNetworkInItsFile()
    {
        SIs($"SnP:X a b NumPorts=2 File=\"{Pi}\"\n", -1.0 / 37, 16.0 / 37, 3.0 / 37);
        SIs($"SnP:X a b NumPorts=2 File=\"{Series}\"\n", 0.5, 0.5, 0.5);
    }

    [Fact]
    public void ADeembed_UndoesTheNetworkInItsFile() =>
        SIs($"R:R1 a 0 R=100 Ohm\nR:R2 a m R=50 Ohm\nR:R3 m 0 R=200 Ohm\nDeembed:D m b NumPorts=2 File=\"{Pi}\"\n", 0, 1, 0);

    [Fact]
    public void ATransient_StepsTheNetworkInItsFile()
    {
        var (nl, tb) = Read($"Vdc:V1 a 0 Vdc=1\nSnP:X a b NumPorts=2 File=\"{Pi}\"\nR:RL b 0 R=200 Ohm\nanalysis TR1 type=tran Stop=1n Step=10p\n");
        var r = new TransientEngine(nl).Run(TransientRunner.Resolve(tb.Analyses.OfType<TransientAnalysis>().Single(), nl.ResolvedGlobals));
        Assert.Equal(2.0 / 3, r.V[^1][Array.IndexOf(r.NodeNames, "b")], 6);   // 50 Ω into 200 ∥ 200
    }

    [Fact]
    public void AFilesNoiseRows_AreKept()
    {
        string path = Path.Combine(_dir, "noisy.ts");
        File.WriteAllText(path, File.ReadAllText(Pi).Replace("[Number of Frequencies] 4\n", "[Number of Frequencies] 4\n[Number of Noise Frequencies] 1\n")
            .Replace("[End]", "[Noise Data]\n2e9 1.5 0.3 40 12\n[End]"));
        var was = TouchstoneCache.Get(path);
        var one = TouchstoneCache.GetOneReference(path);
        Assert.Equal([25.0, 100.0], was.Z0PerPort!.Select(z => z.Real));   // the file's own data is left as it was read
        Assert.Null(one.Z0PerPort);
        Assert.Equal(was.NoiseParameters.Single(), one.NoiseParameters.Single());
    }
}
