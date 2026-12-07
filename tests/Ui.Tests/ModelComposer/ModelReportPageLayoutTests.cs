using System.Text.Json.Nodes;
using CircuitRF.Design.Modeling;
using CircuitRF.Render.DataDisplay;
using RfCore;
using Xunit;

namespace CircuitRF.Ui.Tests.ModelComposer;

/// <summary>
/// Model Composer review 3: a report section's plots are re-flowed to fill the room the page has for them. Six DC plots in
/// the display's two columns took half a landscape page; three columns of two fill it.
/// </summary>
public sealed class ModelReportPageLayoutTests
{
    [Fact]
    public void SixPlots_OnALandscapeRegion_FillItInThreeColumns()
    {
        var plots = Enumerable.Range(0, 6).Select(k => new PlacedPlot
        {
            Plot = new Plot(PlotType.Rect, FreqUnit.GHz),
            ViewLeft = 24 + k % 2 * 424, ViewTop = 24 + k / 2 * 314, ViewWidth = 400, ViewHeight = 290, LogicalWidth = 400,
        }).ToList();
        const float width = 720, height = 540;

        var (placed, _) = ModelReportPages.Arrange(plots, width, height);

        Assert.Equal(3, placed.Select(p => p.ViewLeft).Distinct().Count());
        double right = placed.Max(p => p.ViewLeft + p.ViewWidth), bottom = placed.Max(p => p.ViewTop + p.ViewHeight);
        Assert.True(right > 0.95 * width && right <= width + 0.01, $"right edge {right}");
        Assert.True(bottom > 0.95 * height && bottom <= height + 0.01, $"bottom edge {bottom}");
    }

    /// <summary>A report over every measured bias: a tab whose plots would draw too small on one page continues on further
    /// pages, each holding an even number (a bias's S21 and its Smith chart together), in order; a few plots stay on one.</summary>
    [Fact]
    public void ManyPlots_ContinueOnFurtherPages_InPairs_FewStayOnOne()
    {
        static List<PlacedPlot> Plots(int n) => [.. Enumerable.Range(0, n).Select(k => new PlacedPlot
        {
            Plot = new Plot(k % 2 == 0 ? PlotType.Rect : PlotType.Smith, FreqUnit.GHz), ViewLeft = 0, ViewTop = 0, ViewWidth = 400, ViewHeight = 290, LogicalWidth = 400,
        })];
        const float width = 720, height = 540;

        Assert.Single(ModelReportPages.Paged(Plots(6), width, height));

        var many = Plots(60);
        var pages = ModelReportPages.Paged(many, width, height);
        Assert.True(pages.Count > 1);
        Assert.All(pages.SkipLast(1), p => Assert.True(p.Count % 2 == 0 && ModelReportPages.Arrange(p, width, height).Size >= ModelReportPages.MinPlotSize));
        Assert.Equal(many, pages.SelectMany(p => p));
    }

    /// <summary>Every measured S bias is the document's <c>"SBiases": "all"</c>, read and written back; another word is refused.</summary>
    [Fact]
    public void EveryBias_RoundTripsAsAll()
    {
        var o = ReportOptions.Parse(JsonNode.Parse("""{ "SBiases": "all" }""")!, "Report");
        Assert.True(o.SEveryBias);
        Assert.Equal("all", (string?)o.ToJson()["SBiases"]);
        Assert.Throws<CmcFormatException>(() => ReportOptions.Parse(JsonNode.Parse("""{ "SBiases": "some" }""")!, "Report"));
    }
}
