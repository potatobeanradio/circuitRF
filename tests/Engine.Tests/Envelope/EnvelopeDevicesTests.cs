using System.Numerics;
using CircuitRF.Core.Design;
using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Netlist;
using CircuitRF.Engine.Envelope;
using CircuitRF.Engine.HarmonicBalance;
using Xunit;

namespace CircuitRF.Engine.Tests.Envelope;

/// <summary>An envelope run's own device pass (<see cref="EnvelopeDevices"/>) against harmonic balance's, which it stands in for.</summary>
public sealed class EnvelopeDevicesTests
{
    [Theory]
    [InlineData("DrainLag=true GateLag=true")]
    [InlineData("DrainLag=false GateLag=false")]
    public void SpectraAndDerivatives_AreHarmonicBalances(string switches)
    {
        var (lib, tb) = new CnlReader().Read($"""
            ComposedFET:X1 g d 0 File="{EnvelopeSegmentMemoryTests.CmodelPath()}" N=8 {switches}
            R:RG g 0 R=50
            R:RD d 0 R=50
            """);
        using var nl = new Elaborator(lib).Elaborate(tb);
        int[] ifNodes = new HbLinearExtractor(nl, new AnalysisSettings()).InterfaceNodes;
        int n = ifNodes.Length, d = Array.IndexOf(ifNodes, nl.Nodes.IndexOf("X1.di")), g = Array.IndexOf(ifNodes, nl.Nodes.IndexOf("X1.gi"));
        const int K = 3, Samples = 64;
        var v = new Complex[n, K + 1];
        for (int a = 0; a < n; a++) for (int k = 1; k <= K; k++) v[a, k] = new Complex(0.05 * (a + 1) / k, 0.02 * (k - a));
        v[g, 0] = -0.2; v[d, 0] = 8; v[d, 1] = new Complex(-5, 1);

        var devices = EnvelopeDevices.For(nl, ifNodes, n, K, Samples, v);
        Assert.NotNull(devices);
        var (i, q, dg, dc, _) = HbNewton.EvaluateNonlinear(v, n, K, Samples, nl, ifNodes);
        var i1 = new Complex[n, K + 1]; var q1 = new Complex[n, K + 1];
        devices.Values(v, i1, q1);
        Assert.True(devices.ValuesAlone);
        Same(i, i1, 1e-11); Same(q, q1, 1e-11);
        Assert.Contains(i.Cast<Complex>(), x => x.Magnitude > 1e-3);

        const double alpha = 1e9;
        var g1 = new Complex[n, n, devices.JacobianHarmonics + 1]; var c1 = new Complex[n, n, devices.JacobianHarmonics + 1];
        devices.Jacobian(v, alpha, g1, c1);
        var gs = (Complex[,,])dg.Clone();
        for (int a = 0; a < n; a++) for (int b = 0; b < n; b++) for (int k = 0; k < gs.GetLength(2); k++) gs[a, b, k] += alpha * dc[a, b, k];
        Same(gs, g1, 1e-4); Same(dc, c1, 1e-4);
    }

    private static void Same(Array want, Array got, double tolerance)
    {
        double most = want.Cast<Complex>().Max(x => x.Magnitude);
        foreach (var (x, y) in want.Cast<Complex>().Zip(got.Cast<Complex>())) Assert.True((x - y).Magnitude <= tolerance * most, $"{x} vs {y} of {most}");
    }
}
