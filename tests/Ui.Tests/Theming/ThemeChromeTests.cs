using CircuitRF.Render;
using CircuitRF.Ui.Theming;
using Xunit;

namespace CircuitRF.Ui.Tests.Theming;

public sealed class ThemeChromeTests
{
    /// <summary>The Default theme leaves the window to the system: its accent colours the toolbar buttons, tabs and check boxes.</summary>
    [Fact]
    public void Default_ReplacesNoWindowColour()
    {
        foreach (var theme in new[] { ColorTheme.BuiltIn, ThemeResolver.Resolve("Default") })
            foreach (var variant in new[] { ColorVariant.Light, ColorVariant.Dark })
            {
                Assert.All(ColorRole.Optional, role => Assert.Null(theme.Stated(role, variant)));
                Assert.Empty(ThemeChrome.Keys(theme, variant));
            }
    }

    [Fact]
    public void Matrix_StatesEveryWindowAndPlotColour_InBothVariants()
    {
        var matrix = ThemeResolver.Resolve("Matrix");
        foreach (var variant in new[] { ColorVariant.Light, ColorVariant.Dark })
        {
            Assert.All(ColorRole.Optional, role => Assert.NotNull(matrix.Stated(role, variant)));
            Assert.Contains("SystemAccentColor", ThemeChrome.Keys(matrix, variant).Keys);
        }
    }
}
