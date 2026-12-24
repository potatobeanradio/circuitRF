using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.Layout.Em.LineSolver;
using CircuitRF.Render;
using CircuitRF.Ui.Controls;
using CircuitRF.Ui.LineCalc;
using Xunit;

namespace CircuitRF.Ui.Tests;

/// <summary>The Line Calculator's cross-section dragged by the mouse.</summary>
public class LineDragTests
{
    private static LineCalcViewModel Open(LineCalcPart part)
    {
        var calc = new LineCalcViewModel { Element = LineCalcElements.Of(part), Editing = true, Snapping = false };
        return calc;
    }

    /// <summary>Whatever is taken hold of stays under the mouse, and every grip names a dimension there is a box for.</summary>
    [Fact]
    public void EveryGripOfEveryLineFollowsTheMouse()
    {
        int tried = 0;
        foreach (var element in LineCalcElements.All.Where(e => e.HasField))
            foreach (double centres in new[] { 0, 0.03 })
            {
                var values = element.Physical.Concat(element.Electrical).Concat(element.Substrate).ToDictionary(b => b.Key, b => b.Default);
                bool open = element.Details.HasFlag(LineDetailUse.Cover), cut = element.Details.HasFlag(LineDetailUse.Cutout);
                var details = LineBoardDetails.Bare with { Neighbour = element.Part == LineCalcPart.Coaxial ? 0 : centres };
                if (open) details = details with { Cover = LineCover.SolderMask, CoverH = 1e-4, CoverEr = 3.5, Shield = 3e-3 };
                if (cut) details = details with { LowerH = 1e-3, LowerEr = 4, Cutout = 9e-3 };
                var section = element.Section(new(values), details);
                Assert.NotEmpty(section.Grips);
                for (int i = 0; i < section.Grips.Count; i++)
                    foreach (bool up in new[] { false, true })
                    {
                        var grip = section.Grips[i];
                        if ((up ? grip.Up : grip.Across) is not { } key) continue;
                        const double by = 1e-6;
                        double change = by * (up ? grip.UpGain : grip.AcrossGain);
                        var (moved, there) = (new Dictionary<string, double>(values), details);
                        switch (key)
                        {
                            case "Centres": there = details with { Neighbour = details.Neighbour + change }; break;
                            case "CoverH": there = details with { CoverH = details.CoverH + change }; break;
                            case "Shield": there = details with { Shield = details.Shield + change }; break;
                            case "LowerH": there = details with { LowerH = details.LowerH + change }; break;
                            case "Cutout": there = details with { Cutout = details.Cutout + change }; break;
                            default: Assert.True(values.ContainsKey(key), $"{element.Part} has no {key}"); moved[key] += change; break;
                        }
                        var now = element.Section(new(moved), there).Grips[i];
                        double went = grip.Shape == CrossSectionGripShape.Round ? now.Radius - grip.Radius
                            : up ? now.Y0 - grip.Y0 : (now.X0 + now.X1 - grip.X0 - grip.X1) / 2;
                        Assert.True(Math.Abs(went - by) < 0.01 * by, $"{element.Part} {key} ({grip.Shape}, {i}): the mouse went {by}, the line {went}");
                        tried++;
                    }
            }
        Assert.True(tried > 150, $"{tried} tried");
    }

    /// <summary>However far the mouse goes, the line stops before metal meets metal, as the solver has it.</summary>
    [Fact]
    public void NoDragMakesTwoConductorsMeet()
    {
        int tried = 0;
        foreach (var element in LineCalcElements.All.Where(e => e.HasField))
            foreach (bool two in element.Part is LineCalcPart.Microstrip or LineCalcPart.GroundedCoplanar or LineCalcPart.CoupledMicrostrip or LineCalcPart.BroadsideMicrostrip ? new[] { false, true } : [false])
            {
                var calc = Open(element.Part);
                if (element.Details.HasFlag(LineDetailUse.Cover)) { calc.Shield = true; calc["Shield"].Text = "3"; }
                if (element.Details.HasFlag(LineDetailUse.Cutout)) { calc["LowerH"].Text = "1"; calc["Cutout"].Text = "9"; }
                if (two) (calc.Curve, calc.Tab) = (element.IsPair ? LineCalcPlot.NextPair : LineCalcPlot.NextLine, 1);
                Assert.Equal(two, calc.ShowsNeighbour);
                int grips = calc.Section!.Grips.Count;
                for (int i = 0; i < grips; i++)
                    foreach (var (dx, dy) in new[] { (-0.1, 0.0), (0.1, 0.0), (0.0, -0.1), (0.0, 0.1), (0.002, 0.002) })
                    {
                        var grip = calc.Section!.Grips[i];
                        if ((dx != 0 && grip.Across is null) || (dy != 0 && grip.Up is null && grip.Shape != CrossSectionGripShape.Pin)) continue;
                        ILineDrag drag = calc;
                        drag.Begin(grip);
                        // Straight there, and then on: neither may step over what is in the way
                        drag.Move(dx / 7, dy / 7);
                        drag.Move(dx, dy);
                        Assert.False(calc.IsError, calc.Status);
                        string what = $"{element.Part}{(two ? " twice" : "")}, {grip.Across}{grip.Up} dragged by {dx}, {dy}";
                        Assert.True(Apart(calc.Section!), what);
                        drag.End(cancel: true);
                        Assert.True(Apart(calc.Section!), what + " and put back");
                        tried++;
                    }
            }
        Assert.True(tried > 200, $"{tried} tried");
    }

    private static bool Apart(LineCrossSection section)
    {
        var problem = section.Problem;
        if (section.Bore is not null)
            return problem.SignalConductors[0].Outline.Max(p => Math.Sqrt(p.X * p.X + p.Y * p.Y))
                < problem.GroundConductors.SelectMany(c => c.Outline).Min(p => Math.Sqrt(p.X * p.X + p.Y * p.Y)) * Math.Cos(Math.PI / 32);
        var metal = problem.SignalConductors.Concat(problem.GroundConductors).Select(c => (
            X0: c.Outline.Min(p => p.X), X1: c.Outline.Max(p => p.X), Y0: c.Outline.Min(p => p.Y), Y1: c.Outline.Max(p => p.Y))).ToList();
        double floor = problem.BottomGround?.Y ?? double.NegativeInfinity, roof = problem.TopGround?.Y ?? double.PositiveInfinity;
        return metal.All(m => m.X1 > m.X0 && m.Y1 > m.Y0 && m.Y0 > floor && m.Y1 < roof)
            && metal.SelectMany((a, i) => metal.Skip(i + 1).Select(b => (a, b))).All(p => p.a.X1 < p.b.X0 || p.b.X1 < p.a.X0 || p.a.Y1 < p.b.Y0 || p.b.Y1 < p.a.Y0);
    }

    [Fact]
    public async Task ADragWritesTheBoxAndEscapePutsItBack()
    {
        var calc = Open(LineCalcPart.Microstrip);
        await calc.Settled;
        string was = calc["W"].Text, z = calc.Results[0].Field;
        var edge = calc.Section!.Grips.First(g => g is { Across: "W", AcrossGain: > 0 });
        ILineDrag drag = calc;

        drag.Begin(edge);
        drag.Move(0.5e-3, 0);
        Assert.Equal(double.Parse(was) + 1, double.Parse(calc["W"].Text), 2);
        Assert.True(calc.HoldsView);
        drag.End(cancel: true);
        await calc.Settled;
        Assert.Equal((was, z), (calc["W"].Text, calc.Results[0].Field));

        // Metal is never dragged through itself, and what is let go is solved
        drag.Begin(edge);
        drag.Move(-1, 0);
        Assert.True(calc["W"].Value > 0);
        drag.Move(0.5e-3, 0);
        drag.End(cancel: false);
        await calc.Settled;
        Assert.NotEqual(z, calc.Results[0].Field);
        Assert.False(calc.IsError);
    }

    /// <summary>A coaxial line's pin goes with the mouse any way in its shell, slides along it past the end, and is the same line all round.</summary>
    [Fact]
    public async Task APinGoesAnyWay()
    {
        var calc = Open(LineCalcPart.Coaxial);
        await calc.Settled;
        string z = "";
        foreach (var (x, y) in new[] { (0.3e-3, 0.0), (-0.3e-3, 0.0), (0.0, 0.3e-3), (0.0, -0.3e-3) })
        {
            ILineDrag drag = calc;
            var pin = calc.Section!.Grips.First(g => g.Shape == CrossSectionGripShape.Pin);
            var from = calc.Section.PinOffset;
            drag.Begin(pin);
            drag.Move(x - from.X, y - from.Y);
            drag.End(cancel: false);
            await calc.Settled;
            Assert.Equal((x, y), (Math.Round(calc.Section.PinOffset.X, 6), Math.Round(calc.Section.PinOffset.Y, 6)));
            Assert.Equal("0.3", calc["Offset"].Text);
            z = z.Length == 0 ? calc.Results[0].Field : z;
            Assert.Equal(z, calc.Results[0].Field);
        }
        ILineDrag far = calc;
        far.Begin(calc.Section!.Grips.First(g => g.Shape == CrossSectionGripShape.Pin));
        far.Move(-0.1, 0.1);
        Assert.True(Apart(calc.Section!) && calc.Section!.PinOffset is { X: < 0, Y: > 0 });
        far.End(cancel: true);
        await calc.Settled;
        Assert.Equal(-0.3e-3, calc.Section!.PinOffset.Y, 9);
    }

    /// <summary>A drawing made larger has its field solved finer over the same window, and a small one is left alone.</summary>
    [Fact]
    public async Task ALargerDrawingHasAFinerField()
    {
        var calc = Open(LineCalcPart.Microstrip);
        calc.FieldShown = calc.FieldChoices[1];
        await calc.Settled;
        var before = calc.FieldMap!;
        calc.DrawnAt(340, 180);
        await Task.Delay(400);
        await calc.Settled;
        Assert.Same(before, calc.FieldMap);
        calc.DrawnAt(600, 500);
        await Task.Delay(400);
        await calc.Settled;
        Assert.Equal((400, 333), (calc.FieldMap!.Nx, calc.FieldMap.Ny));
        Assert.Equal((before.XMin, before.XMax, before.YMin, before.YMax), (calc.FieldMap.XMin, calc.FieldMap.XMax, calc.FieldMap.YMin, calc.FieldMap.YMax));
    }

    /// <summary>A shell dragged wide is solved to its edge, though the drawing keeps its scale.</summary>
    [Fact]
    public async Task AFieldCoversAShellDraggedWide()
    {
        var calc = Open(LineCalcPart.Coaxial);
        calc.FieldShown = calc.FieldChoices[1];
        await calc.Settled;
        double before = calc.FieldMap!.XMax;
        ILineDrag drag = calc;
        drag.Begin(calc.Section!.Grips.First(g => g is { Shape: CrossSectionGripShape.Round, Across: "D" }));
        drag.Move(before, 0);
        drag.End(cancel: false);
        await calc.Settled;
        double shell = calc.Section!.Bore!.Radius;
        Assert.True(calc.HoldsView && shell > before);
        Assert.True(calc.FieldMap!.XMax >= shell && calc.FieldMap.XMin <= -shell && calc.FieldMap.YMax >= shell && calc.FieldMap.YMin <= -shell);
    }

    /// <summary>A drag's first picture is the coarsest; the rest are as fine as the computer keeps up with, and settle.</summary>
    [Theory]
    [InlineData(1, 4)]     // milliseconds for a grid of 60 rows
    [InlineData(9, 3)]
    [InlineData(18, 2)]
    [InlineData(35, 1)]
    [InlineData(300, 0)]
    public void ThePictureIsAsFineAsTheComputerIsFast(double unit, int settles)
    {
        var pace = new LineFieldPace();
        Assert.Same(LineFieldPace.Details[0], pace.Next);
        void Solve() => pace.Took(TimeSpan.FromMilliseconds(unit * pace.Next.Cost));
        Solve();
        for (int i = 0; i < 20; i++) { Assert.Same(LineFieldPace.Details[settles], pace.Next); Solve(); }

        // Slower all at once, as when something else starts: coarser on the next picture
        if (settles > 0) { pace.Took(TimeSpan.FromSeconds(1)); Assert.Same(LineFieldPace.Details[0], pace.Next); }
        // and finer again once that is over
        for (int i = 0; i < 20; i++) Solve();
        Assert.Same(LineFieldPace.Details[settles], pace.Next);
    }

    /// <summary>The same distance in two units rounds alike when the units are a power of ten apart, and always to at most three digits.</summary>
    [Theory]
    [InlineData(3.0372, "3.05")]
    [InlineData(3037.2, "3050")]
    [InlineData(0.0372, "0.037")]
    [InlineData(0, "0")]
    public void SnappingRounds(double value, string text) => Assert.Equal(text, LineCalcViewModel.Rounded(value, 0, snap: true));
}
