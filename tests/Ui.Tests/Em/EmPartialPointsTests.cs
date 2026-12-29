// A sweep's partial file must hold the network the finished file holds, whatever the ports' references are (issue #155).

using System;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Engine;
using NumFlat;
using RfCore;
using Xunit;

namespace CircuitRF.Ui.Tests.Em;

public sealed class EmPartialPointsTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("crf-partial-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    /// <summary>100 Ω to ground at port 1, 200 Ω at port 2, 50 Ω between them, in 25 and 100 Ω and in 50 and 50 Ω.</summary>
    [Theory]
    [InlineData(25, 100, 0.36585365853658536, 0.39024390243902440, -0.31707317073170732)]
    [InlineData(50, 50, -0.027027027027027029, 0.43243243243243246, 0.081081081081081086)]
    public void ThePartialFile_ReadAt50Ohm_IsTheNetwork(double z1, double z2, double s11, double s21, double s22)
    {
        var s = new Mat<Complex>(2, 2);
        s[0, 0] = s11; s[0, 1] = s21; s[1, 0] = s21; s[1, 1] = s22;
        string path = Path.Combine(_dir, "net.partial.s2p");

        EmPartialPoints.Writer(path, [z1, z2])([(2e9, s), (3e9, s)]);

        var read = RFNetwork.SToS(TouchstoneIO.ReadFile(path), 50);
        Assert.Equal(2, read.Frequencies.Length);
        foreach (var m in read.Matrices)
        {
            Assert.Equal(0, (m[0, 0] - -1.0 / 37).Magnitude, 6);
            Assert.Equal(0, (m[1, 0] - 16.0 / 37).Magnitude, 6);
            Assert.Equal(0, (m[1, 1] - 3.0 / 37).Magnitude, 6);
        }
    }

    [Fact]
    public void AnInterruptedRun_LeavesThePointsTheFinishedRunWrites()
    {
        var setup = PlanarRunTests.NewSetup();
        setup.PortZ0s = [new Complex(25, 0), new Complex(100, 0)];
        setup.Frequency = new Core.Design.FrequencySpec("4", "6", 3, Core.Design.SweepKind.Linear, "GHz", "GHz");
        setup.AdaptiveSampling = false;
        var source = PlanarRunTests.Source(PlanarRunTests.NewLayout());

        using var stop = new CancellationTokenSource();
        string cut = Path.Combine(_dir, "cut"), whole = Path.Combine(_dir, "whole");
        var stopped = EmRunService.Run(setup, source, cut, stop.Token, new RunControl
        {
            Token = stop.Token,
            Notes = n => { if (n.Text.Contains(".partial.s2p")) stop.Cancel(); },
        });
        Assert.Equal(EmRunStatus.Cancelled, stopped.Status);
        var partial = TouchstoneIO.ReadFile(Assert.Single(Directory.GetFiles(cut, "*.partial.s2p", SearchOption.AllDirectories)));

        var done = EmRunService.Run(setup, source, whole);
        Assert.Equal(EmRunStatus.Ok, done.Status);
        Assert.Empty(Directory.GetFiles(whole, "*.partial.*", SearchOption.AllDirectories));
        var final = TouchstoneIO.ReadFile(done.SnpPath!);

        Assert.Equal(final.Z0, partial.Z0);
        Assert.InRange(partial.Frequencies.Length, 1, 2);
        for (int k = 0; k < partial.Frequencies.Length; k++)
        {
            int at = Array.FindIndex(final.Frequencies, f => Math.Abs(f - partial.Frequencies[k]) < 1);
            for (int i = 0; i < 2; i++)
                for (int j = 0; j < 2; j++)
                    Assert.Equal(0, (final.Matrices[at][i, j] - partial.Matrices[k][i, j]).Magnitude, 6);
        }
    }
}
