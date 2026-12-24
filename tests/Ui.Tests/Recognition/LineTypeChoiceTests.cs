// brief-artsch-5-traces-to-line-elements.md §4 — D13's line types and R-as5-2's coplanar reading: the user's
// choice and gap factor decide CPWG against MLIN, the measured gaps are recorded whatever is chosen, a stripline
// is an SLIN, one with coplanar ground a GSLIN, and a line with copper beside it and no plane a CPW.

using System.Linq;
using CircuitRF.Core.Devices;
using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Netlist;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Recognition;
using CircuitRF.Design.Schematic;
using Xunit;
using static CircuitRF.Ui.Tests.Recognition.LineBoards;
using static CircuitRF.Ui.Tests.Recognition.RecognitionBoards;

namespace CircuitRF.Ui.Tests.Recognition;

public sealed class LineTypeChoiceTests
{
    [Fact]
    public void SideGroundAtOneHeightIsCpwgUnderAutoAndMlinWithTheGapUnderMicrostrip()
    {
        var auto = Assert.Single(Lines(Recognize(Coplanar(500), TwoLayer())));
        Assert.Equal(LineElementType.CPWG, auto.Type);
        Assert.Equal(500, auto.Micro("G"), 1.0);

        var microstrip = Assert.Single(Lines(Recognize(Coplanar(500), TwoLayer(),
            new RecognitionOptions { Coplanar = CoplanarReading.Microstrip })));
        Assert.Equal(LineElementType.MLIN, microstrip.Type);
        Assert.Equal(500e-6, microstrip.GapLeft!.Value, 1e-6);
        Assert.Equal(500e-6, microstrip.GapRight!.Value, 1e-6);
    }

    [Fact]
    public void SideGroundAtFiveHeightsIsMlinUnderAutoUntilTheFactorIsSix()
    {
        var auto = Assert.Single(Lines(Recognize(Coplanar(2_500), TwoLayer())));
        Assert.Equal(LineElementType.MLIN, auto.Type);
        Assert.Equal(2_500e-6, auto.GapLeft!.Value, 1e-6);

        var wide = Assert.Single(Lines(Recognize(Coplanar(2_500), TwoLayer(), new RecognitionOptions { CoplanarGapFactor = 6 })));
        Assert.Equal(LineElementType.CPWG, wide.Type);
    }

    [Fact]
    public void AnInnerLineBetweenTwoPlanesIsSlin()
    {
        var line = Assert.Single(Lines(Recognize(InnerLine(), FourLayerStripline())));
        Assert.Equal(LineElementType.SLIN, line.Type);
    }

    [Fact]
    public void AStriplineWithCoplanarGroundIsGslin_AndItsCircuitIsTheCrossSection()
    {
        var result = Recognize(InnerLine(sideGapUm: 300), FourLayerStripline());

        var line = Assert.Single(Lines(result));
        Assert.Equal(LineElementType.GSLIN, line.Type);
        Assert.Equal(300, line.Micro("G"), 1.0);
        Assert.Equal(0, result.Report.Count(RecognitionFindingClass.TlinFallbacks));
        var rows = line.Parameters.Select(p => FormattableString.Invariant($"{p.Key}={p.Value:R}"))
            .Concat(PlanarLineSubstrateInjection.Build(FourLayerStripline(), SymbolKind.Gslin, line.SignalLayer, null).Overrides.Select(o => $"{o.Name}={o.Expression}"));
        var (lib, tb) = new CnlReader().Read("Port:P1 a 0 Num=1 Z=50 Ohm\nPort:P2 b 0 Num=2 Z=50 Ohm\nGSLIN:X a b " + string.Join(" ", rows) + " FieldSolve=yes\n");
        using var nl = new Elaborator(lib).Elaborate(tb);
        double z0 = nl.Components.Select(c => c.Model).OfType<IPlanarLineModel>().Single().LineParameters(1e9).Z0;
        Assert.InRange(z0 / line.Z0!.Value, 0.98, 1.02);
    }

    private static Technology NoPlane()
    {
        var tech = TwoLayer();
        tech.Stackup.Layers[3].IsGroundReference = false;
        tech.Stackup.Bottom = BoundaryCondition.Open;
        return tech;
    }

    [Fact]
    public void ALineWithCopperBesideItAndNoPlaneIsCpw()
    {
        var board = Coplanar(300);
        board.Shapes.RemoveAll(s => s.Layer == Bottom);
        var line = Assert.Single(Lines(Recognize(board, NoPlane())));
        Assert.Equal(LineElementType.CPW, line.Type);
        Assert.Equal(300, line.Micro("G"), 1.0);
    }

    [Theory]
    [InlineData(200.0, 1_200.0, LineElementType.TLIN)]   // beside it on one side only
    [InlineData(200.0, 250.0, LineElementType.GSLIN)]
    public void AStriplineWithUnequalGapsIsGslinOnlyWhereBothAreClose(double left, double right, LineElementType expected)
    {
        var line = Assert.Single(Lines(Recognize(InnerLine(left, right), FourLayerStripline())));
        Assert.Equal(expected, line.Type);
        if (expected == LineElementType.TLIN) Assert.Equal("stripline with coplanar ground on one side", line.Fallback);
    }
}
