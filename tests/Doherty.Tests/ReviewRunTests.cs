using System.Text.Json.Nodes;
using CircuitRF.Doherty.Plugin;
using Xunit;

namespace CircuitRF.Doherty.Tests;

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

    /// <summary>The last figures of a computed value differ between computers; a design opened on another one is still the design.</summary>
    [Fact]
    public void ADesignsKey_IgnoresRounding_AndSeesAChange()
    {
        static string Key(string length) => CircuitStep.DesignOf($"  MLIN:TL1 a b W=1.2 mm L={length} mm\n");
        Assert.Equal(Key("14.356789012345678"), Key("14.356789012345681"));
        Assert.NotEqual(Key("14.356789012345678"), Key("14.36"));
    }
}
