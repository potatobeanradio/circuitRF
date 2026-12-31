using System.Numerics;
using System.Text.Json.Nodes;
using CircuitRF.PaDesign.Plugin;
using Xunit;

namespace CircuitRF.PaDesign.Tests;

/// <summary>The report after a review asks for the same benches, and gets the review's runs unless a file they read has changed.</summary>
[Collection("designer host")]
public class ReviewRunTests
{
    [Fact]
    public void TheSameBench_IsSimulatedOnce_UntilAFileItReadsIsWritten()
    {
        var (host, staging) = (Designer.Host, Designer.Staging);
        string at = Directory.CreateTempSubdirectory("review").FullName, model = Path.Combine(at, "fet.cmodel");
        try
        {
            File.WriteAllText(model, "a");
            Npy.Write(Path.Combine(at, "r.npy"), "x", "", [1, 2], ("y", [3, 4]));
            int asked = 0;
            Designer.Staging = at;
            Designer.Host = (_, _) => { asked++; return new JsonObject { ["result"] = "r.npy" }; };
            var inp = Inputs.Read([]);
            string bench = $"ComposedFET:M1 d g s File=\"{model}\"\n";
            var first = ReviewStep.Run(inp, null, bench, "one", []);
            Assert.Same(first, ReviewStep.Run(inp, null, bench, "two", []));
            Assert.Equal(1, asked);
            File.SetLastWriteTimeUtc(model, DateTime.UtcNow.AddMinutes(1));
            Assert.NotSame(first, ReviewStep.Run(inp, null, bench, "three", []));
            Assert.Equal(2, asked);
        }
        finally
        {
            (Designer.Host, Designer.Staging) = (host, staging);
            Directory.Delete(at, true);
        }
    }

    /// <summary>A capacitor and its wires across a gate's source short it where they resonate, and the page names that frequency.</summary>
    [Fact]
    public void AGatesSource_IsLowestWhereItsSecondHarmonicCapacitorResonates()
    {
        const double f0 = 2e9, at = 1.1 * 2 * f0, c = 10e-12;
        double[] f = [.. Enumerable.Range(0, 801).Select(i => 1.6e9 + i * 5.5e6)];
        Complex Z(double x)
        {
            double w = 2 * Math.PI * x;
            Complex trap = new(0.05, w * GateTrap.L(c, at) - 1 / (w * c)), rest = new(1, w * 0.4e-9);
            return trap * rest / (trap + rest);
        }
        var g = new ReviewStep.GateSource("Main", f, [.. f.Select(Z)]);
        Assert.InRange(g.Lowest(f0)!.Value / at, 0.99, 1.01);
        Assert.Equal(0, (g.At(2 * f0) - Z(2 * f0)).Magnitude, 1e-3);
    }

    /// <summary>The last figures of a computed value differ between computers; a design opened on another one is still the design.</summary>
    [Fact]
    public void ADesignsKey_IgnoresRounding_AndSeesAChange()
    {
        static string Key(string length) => CircuitStep.DesignOf($"  MLIN:TL1 a b W=1.2 mm L={length} mm\n");
        Assert.Equal(Key("14.356789012345678"), Key("14.356789012345681"));
        Assert.NotEqual(Key("14.356789012345678"), Key("14.36"));
    }
}
