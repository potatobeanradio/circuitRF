using System.Linq;
using CircuitRF.Core.Packages;
using CircuitRF.Design.Layout.Drawings;
using Xunit;

namespace CircuitRF.Ui.Tests.Render;

/// <summary><c>render --drawing … --turn 90</c>: a leadless package laid out with its gates at the left, drawn with them at the bottom.</summary>
public class AssemblyPlanTurnTests
{
    [Fact]
    public void AQuarterTurn_TakesTheLeftSideToTheBottom_AndEverythingOnItAlong()
    {
        var die = new AssemblyPart(1, "X1", "die", "", new(-2, 1, -1, 3), 0.1, 0, 270, [new("G", new(-1.9, 1.2, -1.6, 2.8))]);
        var foot = new AssemblyFoot("X1 pad G", die, die.Pads[0].Box, 0.1, 0.2, 0.1, 0.1);
        var plan = new AssemblyPlan("p", PackageBodies.Find("DFN-7x10-10")!, [die],
            [new("A", "A", 0.025, "Gold", foot, foot with { On = "Lead 2", Part = null }, 0, 0, 1, 0.2, 1.1, [[(-1.8, 2, 0.1), (-3, 2, 0)]])]);

        var t = plan.Turned();
        Assert.All(plan.Package.Leads.Zip(t.Package.Leads).Where(q => q.First.Side == SmtSide.Left), q =>
        {
            Assert.Equal(SmtSide.Bottom, q.Second.Side);
            Assert.True(q.Second.Plan.All(v => v.Y < 0));
            Assert.Equal(q.Second.CentreMm, (q.Second.Plan.Min(v => v.X) + q.Second.Plan.Max(v => v.X)) / 2);
        });
        Assert.Equal((plan.Package.BodyYMm, plan.Package.BodyXMm), (t.Package.BodyXMm, t.Package.BodyYMm));
        Assert.Equal((new MmBox(-3, -2, -1, -1), 0.0), (t.Parts[0].Box, t.Parts[0].Turn));
        Assert.Same(t.Parts[0], t.Wires[0].From.Part);                                     // a wire's end stays on its part
        Assert.True(t.Wires[0].From.Pad!.Value.Has(t.Wires[0].Wires[0][0].X, t.Wires[0].Wires[0][0].Y));

        var round = t.Turned().Turned().Turned();
        Assert.Equal(plan.Parts[0].Box, round.Parts[0].Box);
        Assert.Equal(plan.Package.Leads.Select(l => (l.Side, l.CentreMm)), round.Package.Leads.Select(l => (l.Side, l.CentreMm)));
    }
}
