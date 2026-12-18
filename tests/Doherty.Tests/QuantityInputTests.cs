using System.Text.Json.Nodes;
using CircuitRF.Doherty.Plugin;

namespace CircuitRF.Doherty.Tests;

/// <summary>A quantity sent as a string must be read or refused: read as absent, a hand-driven "0 dB" silently became the
/// parameter's default.</summary>
public class QuantityInputTests
{
    [Fact]
    public void QuantityString_IsReadOrRefused_NeverAbsent()
    {
        var p = new JsonObject { ["a"] = "0 dB", ["b"] = "2.4 GHz", ["c"] = "fast" };
        Assert.Equal(0, Inputs.Q(p, "a", 7));
        Assert.Equal(2.4e9, Inputs.Q(p, "b", 7), 3);
        Assert.Contains("c:", Assert.Throws<ArgumentException>(() => Inputs.Q(p, "c", 7)).Message);
    }
}
