using CircuitRF.Ui.Views.Shared;

namespace CircuitRF.Ui.Tests;

/// <summary>
/// The document toolbars' size is dragged by hand, so the limits are what stop a stray drag from
/// leaving them unusable: never smaller than the default, never past twice it, and a drag that ends
/// just above the default lands exactly on it.
/// </summary>
public class ToolbarSizeTests
{
    [Theory]
    [InlineData(0.3, 1.0)]
    [InlineData(1.03, 1.0)]
    [InlineData(1.5, 1.5)]
    [InlineData(7.0, 2.0)]
    [InlineData(double.NaN, 1.0)]
    public void Clamp_KeepsTheSizeInRange(double dragged, double kept) =>
        Assert.Equal(kept, ToolbarSize.Clamp(dragged));
}
