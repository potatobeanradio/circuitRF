using CircuitRF.Design.Schematic;
using Xunit;

namespace CircuitRF.Ui.Tests;

/// <summary>BONDPAD's symbol is drawn at the pad's own W to L ratio, about a pin that never moves.</summary>
public sealed class BondPadSymbolTests
{
    private static EditableComponent Pad(string w, string l, string unit = "µm")
    {
        var c = new EditableComponent { Symbol = SymbolKind.BondPad, InstanceName = "BP1" };
        c.Parameters.Add(new EditableParameter { Name = "W", Expression = w, Unit = unit });
        c.Parameters.Add(new EditableParameter { Name = "L", Expression = l, Unit = unit });
        return c;
    }

    // L runs along x. The short side keeps the square's 160 until the long one reaches three times it; then the short one narrows.
    [Theory]
    [InlineData("100", "100", 160, 160)]
    [InlineData("100", "200", 320, 160)]
    [InlineData("150", "100", 160, 240)]
    [InlineData("100", "600", 480, 80)]
    [InlineData("100", "nope", 160, 160)]
    public void TheOutlineFollowsWAndL_AndThePinStaysAtTheCentre(string w, string l, double across, double up)
    {
        var pad = Pad(w, l);
        var symbol = pad.ToRenderComponent().InstanceSymbol!;
        var outline = symbol.Primitives.OfType<RoundedRectPrimitive>().First();
        Assert.Equal((across, up), (outline.W, outline.H));
        var pin = Assert.Single(symbol.Pins);
        Assert.Equal((0.0, 0.0), (pin.LocalX, pin.LocalY));

        // what is hit-tested and framed is what is drawn
        var (minX, minY, maxX, maxY) = pad.ComputeGlyphBb();
        Assert.InRange(maxX - minX, across, across + 40);
        Assert.InRange(maxY - minY, up, up + 40);
    }
}
