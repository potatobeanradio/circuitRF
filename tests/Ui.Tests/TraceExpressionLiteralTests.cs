using CircuitRF.Render.DataDisplay;
using RfCore.Data;
using Xunit;

namespace CircuitRF.Ui.Tests;

public sealed class TraceExpressionLiteralTests
{
    private static DataSet Data(string axisName)
    {
        var ds = new DataSet();
        ds.Add("X", new DataCube([new Axis(axisName, [0, 1, 2, 3])], new double[] { 10, 20, 30, 40 }));
        return ds;
    }

    [Fact]
    public void AxisNameIsLiteralEvenWhenTheSameCubeIsReadOutsideTheString()
    {
        var ds = Data("pair");
        ds.Add("pair", new DataCube([new Axis("sample", [0, 1])], new double[] { 2, 3 }));
        bool ok = TraceExpression.TryEvaluateValue(
            "value_at(X, 1.5, \"pair\") + pair[0]", ds, out var result, out var error);

        Assert.True(ok, error);
        Assert.Equal(27d, result.AsReal());
    }

    [Fact]
    public void QuotedLinkIsLiteralAndUnquotedLinkStillBinds()
    {
        var ds = Data("@cursor");
        using var scope = LinkScope.Enter(null, name => new LinkOperandValue(name == "bias" ? 2 : 100));
        bool ok = TraceExpression.TryEvaluateValue(
            "value_at(X, 1.5, \"@cursor\") + @bias", ds, out var result, out var error);

        Assert.True(ok, error);
        Assert.Equal(27d, result.AsReal());
    }

    [Fact]
    public void HistogramModeSurvivesACubeWithTheSameName()
    {
        var ds = Data("sample");
        ds.Add("percent", new DataCube([new Axis("sample", [0, 1])], new double[] { 2, 3 }));
        bool ok = TraceExpression.TryEvaluate(
            "histogram(X, 2, \"percent\")", ds, PlotType.Rect,
            out _, out _, out var values, out _, out _, out _, out var error);

        Assert.True(ok, error);
        Assert.Equal(new double[] { 50, 50 }, values!);
    }
}
