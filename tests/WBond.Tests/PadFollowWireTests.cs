// A wire whose feet a bond pad moves: re-shaped to the new feet, its loop kept; and the pads its ends are stuck to, and
// a group's switch that lets go of them, survive the file.

using CircuitRF.WBond;

namespace CircuitRF.WBond.Tests;

public sealed class PadFollowWireTests
{
    [Fact]
    public void MovedFeet_TurnAndStretchTheArch_KeepingItsHeight()
    {
        // An arch along x, 100 long, its top 50 up at the middle; the end moved to (0, 200): turned 90° and twice the span.
        List<Point3> arch = [new(0, 0, 0), new(50, 0, 50), new(100, 0, 0)];
        var moved = WireEdits.MoveFeet(arch, new Point3(0, 0, 0), new Point3(0, 200, 0));
        Assert.Equal([new(0, 0, 0), new(0, 100, 50), new(0, 200, 0)], moved);
    }

    [Fact]
    public void PadBonds_AndAGroupThatDoesNotFollow_RoundTrip()
    {
        var wire = new Wire { Points = [new(0, 0, 0), new(100, 0, 0)], StartPad = new PadBond("U1/BP1", -5, 7) };
        var design = new WBondDesign();
        design.Arrays.Add(new WireArray { Name = "A", Wires = [wire], FollowPads = false });

        var back = WBondIo.Read(WBondIo.Write(design));
        Assert.False(back.Arrays[0].FollowPads);
        Assert.Equal(new PadBond("U1/BP1", -5, 7), back.Arrays[0].Wires[0].StartPad);
        Assert.Null(back.Arrays[0].Wires[0].EndPad);
    }
}
