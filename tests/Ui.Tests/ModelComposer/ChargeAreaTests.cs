using CircuitRF.Design.Modeling;
using Xunit;

namespace CircuitRF.Ui.Tests.ModelComposer;

public sealed class ChargeAreaTests
{
    /// <summary>S measured at one drain voltage lands within microvolts of it after de-embedding: a hull of many vertices
    /// that is still one line, and no area of the bias plane.</summary>
    [Fact]
    public void OneDrainVoltage_SpansNoArea_WhateverItsVertexCount()
    {
        double[] vgs = [.. Enumerable.Range(0, 20).Select(k => -6 + 0.37 * k)];
        var sliver = ChargeData.Of([.. vgs.Select((v, k) => (v, 4e-5 * Math.Sin(k)))], Zero(20), Zero(20), Zero(20), Zero(20));
        Assert.True(sliver.Domain.Polygon.Count >= 3);
        Assert.False(sliver.SpansArea);

        var area = ChargeData.Of([.. vgs.Select((v, k) => (v, 0.5 * (k % 3)))], Zero(20), Zero(20), Zero(20), Zero(20));
        Assert.True(area.SpansArea);
    }

    private static double[] Zero(int n) => new double[n];
}
