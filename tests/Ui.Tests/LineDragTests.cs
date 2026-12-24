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

    /// <summary>A strip goes past the other to either side, over it and under it, and what is not held stays where it is.</summary>
    [Theory]
    [InlineData(LineCalcPart.CoupledMicrostrip, false)]
    [InlineData(LineCalcPart.CoupledMicrostrip, true)]
    [InlineData(LineCalcPart.CoupledGroundedCoplanar, false)]
    [InlineData(LineCalcPart.CoupledStripline, false)]
    [InlineData(LineCalcPart.BroadsideMicrostrip, false)]
    [InlineData(LineCalcPart.BroadsideMicrostrip, true)]
    [InlineData(LineCalcPart.BroadsideStripline, false)]
    [InlineData(LineCalcPart.Microstrip, true)]
    public void AStripGoesPastTheOther(LineCalcPart part, bool two)
    {
        var calc = Open(part);
        if (two) (calc.Curve, calc.Tab) = (calc.Element.IsPair ? LineCalcPlot.NextPair : LineCalcPlot.NextLine, 1);
        bool stacked = calc.Element.Physical.Any(b => b.Key == "O");
        ILineDrag drag = calc;
        CrossSectionGrip Strip(int k) => calc.Section!.Grips.First(g => g.Strip == k);
        int strips = calc.Section!.Problem.SignalConductors.Count;
        for (int k = 0; k < strips; k++)
            foreach (int side in new[] { 1, -1, -1, 1 })
                foreach (int up in stacked ? new[] { 0, 1, -1 } : [0])
                {
                    var (held, other) = (Strip(k), Strip(Strip(k).Against));
                    double? roof = calc.Section!.Problem.TopGround?.Y;
                    double w = held.X1 - held.X0, t = held.Y1 - held.Y0, x = other.X0 + side * 1.7 * w, y = up == 0 ? held.Y0 : other.Y0 + up * 2.5 * t;
                    if (y < 0.1 * t) continue;   // no room left over the plane
                    drag.Begin(held);
                    drag.Move((x - held.X0) / 3, (y - held.Y0) / 3);
                    drag.Move(x - held.X0, y - held.Y0);
                    string what = $"{part} strip {k} to {side}, {up}";
                    Assert.True(Apart(calc.Section!), what);
                    Assert.True(Math.Abs(Strip(k).X0 - x) < 0.06 * w, $"{what}: at {Strip(k).X0}, the mouse at {x}");
                    Assert.True(Math.Abs(Strip(k).Y0 - y) < 0.2 * t, $"{what}: at height {Strip(k).Y0}, the mouse at {y}");
                    Assert.Equal((other.X0, other.Y0), (Strip(other.Strip).X0, Strip(other.Strip).Y0), Near);
                    if (roof is { } lid) Assert.Equal(lid, calc.Section!.Problem.TopGround!.Y, 9);
                    // The solver's conductor is the one the grip is on
                    Assert.Equal(Strip(k).X0, calc.Section!.Problem.SignalConductors[k].Outline[0].X, 9);
                    drag.End(cancel: false);
                }
    }

    /// <summary>Each of two stacked strips has a level to take it up and down by, past the other as the strip itself goes.</summary>
    [Theory]
    [InlineData(LineCalcPart.BroadsideMicrostrip)]
    [InlineData(LineCalcPart.BroadsideStripline)]
    public void TheLevelOfAStripGoesPastTheOther(LineCalcPart part)
    {
        var calc = Open(part);
        ILineDrag drag = calc;
        CrossSectionGrip Strip(int k) => calc.Section!.Grips.First(g => g.Strip == k);
        foreach (int k in new[] { 0, 1 })
            foreach (int up in new[] { 1, -1 })
            {
                int at = calc.Section!.Grips.ToList().FindIndex(g => g.Carries == k);
                var (level, held, other) = (calc.Section.Grips[at], Strip(k), Strip(1 - k));
                Assert.Equal(held.Y0, level.Y0, 12);
                double to = other.Y0 + up * 0.08e-3;
                drag.Begin(level);
                drag.Move(1e-3, (to - level.Y0) / 2);   // sideways means nothing to a level
                drag.Move(1e-3, to - level.Y0);
                Assert.Equal(held.X0, Strip(k).X0, 9);
                Assert.Equal(to, Strip(k).Y0, 5);
                Assert.Equal((Strip(k).Y0, k), (calc.Section.Grips[at].Y0, calc.Section.Grips[at].Carries));   // still the one held
                Assert.Equal(other.Y0, Strip(1 - k).Y0, 9);
                Assert.True(Apart(calc.Section));
                drag.End(cancel: true);
            }
    }

    /// <summary>A plane or a shield over the line stays where it is, whatever else is dragged up or down, and moves when it is itself dragged.</summary>
    [Theory]
    [InlineData(LineCalcPart.Microstrip, true)]
    [InlineData(LineCalcPart.CoupledMicrostrip, true)]
    [InlineData(LineCalcPart.BroadsideMicrostrip, true)]
    [InlineData(LineCalcPart.GroundedCoplanar, true)]
    [InlineData(LineCalcPart.Stripline, false)]
    [InlineData(LineCalcPart.OffsetStripline, false)]
    [InlineData(LineCalcPart.CoupledStripline, false)]
    [InlineData(LineCalcPart.BroadsideStripline, false)]
    public void WhatIsOverTheLineStaysPut(LineCalcPart part, bool shield)
    {
        var calc = Open(part);
        if (shield) { calc.Shield = true; calc["Shield"].Text = "3"; }
        if (calc.Element.Details.HasFlag(LineDetailUse.Cutout)) { calc["LowerH"].Text = "1"; calc["Cutout"].Text = "9"; }
        var texts = calc.Physical.Concat(calc.Board).Select(b => b.Text).ToList();
        double lid = calc.Section!.Problem.TopGround!.Y;
        int tried = 0;
        for (int i = 0; i < calc.Section!.Grips.Count; i++)
        {
            var grip = calc.Section.Grips[i];
            bool itself = grip.Shape == CrossSectionGripShape.Level && double.IsInfinity(grip.X0) && grip.Y0 == lid;
            // A strip midway between two planes is measured by one height, which is the planes'
            if (grip.Up is null || (grip.Up is "H" or "T" && part == LineCalcPart.Stripline && !itself)) continue;
            ILineDrag drag = calc;
            drag.Begin(grip);
            foreach (double by in new[] { 1e-5, 3e-5, -2e-5, 1 })
            {
                drag.Move(0, by);
                Assert.True(Apart(calc.Section!), $"{part} {grip.Up} by {by}");
                double now = calc.Section!.Problem.TopGround!.Y;
                if (itself) Assert.NotEqual(lid, now); else Assert.Equal(lid, now, 9);
            }
            drag.End(cancel: true);
            Assert.Equal(texts, calc.Physical.Concat(calc.Board).Select(b => b.Text));
            if (shield) Assert.Equal("3", calc["Shield"].Text);
            tried++;
        }
        Assert.True(tried >= 2);
    }

    private static readonly EqualityComparer<(double X, double Y)> Near =
        EqualityComparer<(double X, double Y)>.Create((a, b) => Math.Abs(a.X - b.X) < 1e-9 && Math.Abs(a.Y - b.Y) < 1e-9);

    /// <summary>A line taken sideways is the same line, and escape puts it back.</summary>
    [Fact]
    public async Task ALineTakenSidewaysIsTheSameLine()
    {
        var calc = Open(LineCalcPart.GroundedCoplanar);
        calc.FieldShown = calc.FieldChoices[1];
        await calc.Settled;
        var (z, was, ground) = (calc.Results[0].Field, calc.Section!.Grips.First(g => g.Strip == 0), calc.Section.Problem.GroundConductors[0].Outline[0].X);
        ILineDrag drag = calc;
        drag.Begin(was);
        drag.Move(-1.3e-3, 0);
        drag.End(cancel: false);
        await calc.Settled;
        var now = calc.Section!.Grips.First(g => g.Strip == 0);
        Assert.Equal((was.X0 - 1.3e-3, z), (now.X0, calc.Results[0].Field));
        Assert.Equal(ground - 1.3e-3, calc.Section.Problem.GroundConductors[0].Outline[0].X, 9);
        drag.Begin(now);
        drag.Move(2e-3, 0);
        drag.End(cancel: true);
        Assert.Equal(now.X0, calc.Section!.Grips.First(g => g.Strip == 0).X0, 12);
    }

    /// <summary>Metal too thin for its mesh has no answer, which is said and does not end the program.</summary>
    [Fact]
    public void WhatTheSolverCannotSolveIsRefused()
    {
        var e = LineCalcElements.Of(LineCalcPart.BroadsideMicrostrip);
        var v = e.Physical.Concat(e.Electrical).Concat(e.Substrate).ToDictionary(b => b.Key, b => b.Default);
        (v["W"], v["T"], v["Hs"]) = (6 * v["W"], 0, 0.1 * v["Hs"]);
        var why = Assert.Throws<TransmissionLineException>(() => e.AnalyzeField(new(v), LineBoardDetails.Bare, draft: true));
        Assert.Contains("no answer", why.Message);
        Assert.Throws<TransmissionLineException>(() => LineCalcElement.Guard<int>(() => throw new InvalidOperationException("not positive definite")));
    }

    /// <summary>The formula, the plot and the tolerances follow the mouse before it is let go, for a formula in closed form and for one that is a solve.</summary>
    [Theory]
    [InlineData(LineCalcPart.Microstrip)]
    [InlineData(LineCalcPart.CoupledStripline)]
    public async Task EveryNumberFollowsTheMouse(LineCalcPart part)
    {
        var calc = Open(part);
        await calc.Settled;
        async Task Until(Func<bool> done, string what)
        {
            for (int i = 0; i < 1000 && !done(); i++) await Task.Delay(20);
            Assert.True(done(), what);
        }
        foreach (int tab in new[] { 1, 2 })
        {
            calc.Tab = tab;
            await calc.Studied;
            double Plotted() => calc.Plot.Traces.Count == 0 ? 0 : calc.Plot.Traces[0].Points.Last().Y;
            var (formula, field, plotted, table) = (calc.Results[0].Formula, calc.Results[0].Field, Plotted(), calc.Tolerances);
            ILineDrag drag = calc;
            var edge = calc.Section!.Grips.First(g => g is { Across: "W", AcrossGain: > 0 });
            drag.Begin(edge);
            drag.Move(0.4 * calc["W"].Value!.Value, 0);
            await Until(() => calc.Results[0].Formula != formula && calc.Results[0].Field != field, "results");
            if (tab == 1) await Until(() => Plotted() != plotted, "plot"); else await Until(() => !ReferenceEquals(table, calc.Tolerances), "tolerances");
            drag.End(cancel: true);
            await calc.Settled;
            await calc.Studied;
            Assert.Equal((formula, field), (calc.Results[0].Formula, calc.Results[0].Field));
        }
    }

    /// <summary>With Hs zero or less the strips are beside each other: the formula and the field solver agree as they do above it, on the board as on
    /// a schematic's part, and at one height they are the line whose strips are side by side.</summary>
    [Theory]
    [InlineData(LineCalcPart.BroadsideMicrostrip, LineCalcPart.CoupledMicrostrip, 0.2e-3)]
    [InlineData(LineCalcPart.BroadsideStripline, LineCalcPart.CoupledStripline, 0.435e-3)]
    public void StripsBesideEachOtherHaveANegativeHs(LineCalcPart part, LineCalcPart level, double h)
    {
        const double t = 0.035e-3;
        static double Vswr(double a, double b) => RfCore.RfHelpers.VswrFromZ(a, b);
        static Dictionary<string, double> Values(LineCalcElement e) => e.Physical.Concat(e.Electrical).Concat(e.Substrate).ToDictionary(b => b.Key, b => b.Default);
        var e = LineCalcElements.Of(part);
        var v = Values(e);
        (v["W"], v["O"], v["T"]) = (0.4e-3, 0.6e-3, t);
        foreach (double hs in new[] { 0, -0.02e-3, -t, -0.08e-3 })
        {
            v["Hs"] = hs;
            var (formula, field) = (e.Analyze(new(v)).Electrical, e.AnalyzeField(new(v), LineBoardDetails.Bare).Electrical);
            foreach (string z in new[] { "Ze", "Zo" }) Assert.True(Vswr(formula[z], field[z]) < 1.02, $"{part} Hs {hs} {z}: {formula[z]}, {field[z]}");
            if (hs != -t) continue;
            var side = LineCalcElements.Of(level);
            var w = Values(side);
            foreach (var (key, value) in v) if (w.ContainsKey(key)) w[key] = value;
            (w["S"], w["H"]) = (0.2e-3, h);
            var flat = side.AnalyzeField(new(w), LineBoardDetails.Bare).Electrical;
            foreach (string z in new[] { "Ze", "Zo" }) Assert.True(Vswr(flat[z], field[z]) < 1.001, $"{part} {z}: {field[z]}, side by side {flat[z]}");
        }
        (v["Hs"], v["Ze"], v["Zo"]) = (-t, 48, 40);
        var found = e.Synthesize(new(v), null);
        Assert.True(found["O"] > found["W"]);
        (v["Hs"], v["O"]) = (-0.02e-3, 0.4e-3);
        Assert.Contains("overlap", Assert.Throws<TransmissionLineException>(() => e.Analyze(new(v))).Message);
        Assert.Contains("overlap", Assert.Throws<TransmissionLineException>(() => e.AnalyzeField(new(v), LineBoardDetails.Bare)).Message);
    }

    /// <summary>A strip clear of the other sideways can be put at its height, settles there, and goes on past it.</summary>
    [Theory]
    [InlineData(LineCalcPart.BroadsideMicrostrip, 0)]
    [InlineData(LineCalcPart.BroadsideStripline, 0)]
    [InlineData(LineCalcPart.BroadsideMicrostrip, 1)]
    [InlineData(LineCalcPart.BroadsideStripline, 1)]
    public void StackedStripsCanBeLevel(LineCalcPart part, int k)
    {
        var calc = Open(part);
        calc.Snapping = true;
        ILineDrag drag = calc;
        CrossSectionGrip Strip(int i) => calc.Section!.Grips.First(g => g.Strip == i);
        var (held, other) = (Strip(k), Strip(1 - k));
        double t = held.Y1 - held.Y0, aside = (k == 0 ? 1 : -1) * 0.2e-3;
        drag.Begin(held);
        foreach (double off in new[] { 0.6, 0.1, -0.6 })
        {
            drag.Move(aside, other.Y0 + off * t - held.Y0);
            Assert.True(Math.Abs(other.Y0 + (off == 0.1 ? 0 : off * t) - Strip(k).Y0) < 0.03 * t);
            Assert.Equal((other.X0, other.Y0), (Strip(1 - k).X0, Strip(1 - k).Y0), Near);
            Assert.True(calc["Hs"].Value < 0);
            Assert.Same(LineCalcElements.Of(part), calc.Element);
        }
        // Pushed into the other at its height it goes over it, and never through
        for (int i = 10; i >= -10; i--)
        {
            drag.Move(aside * i / 5, other.Y0 - held.Y0);
            Assert.True(Apart(calc.Section!), $"{i}");
        }
        drag.End(cancel: true);
        Assert.True(calc["Hs"].Value > 0);
    }

    /// <summary>A stripline's strip leaves the middle of its planes, which stay, and is then the line off centre has two heights for.</summary>
    [Fact]
    public void AStriplineGoesOffCentre()
    {
        var calc = Open(LineCalcPart.Stripline);
        ILineDrag drag = calc;
        var (held, lid) = (calc.Section!.Grips.First(g => g.Strip == 0), calc.Section.Problem.TopGround!.Y);
        foreach (var grip in new[] { held, calc.Section.Grips.First(g => g.Carries == 0) })
            foreach (double by in new[] { 0.1e-3, -0.1e-3 })
            {
                drag.Begin(grip);
                drag.Move(0, by);
                Assert.True(Math.Abs(calc.Section.Grips.First(g => g.Strip == 0).Y0 - held.Y0 - by) < 1e-6);
                Assert.Equal(lid, calc.Section.Problem.TopGround!.Y, 9);
                Assert.Equal(LineCalcPart.Stripline, calc.Element.Part);
                drag.Move(0, 20 * by);
                Assert.True(Apart(calc.Section));   // stopped at the plane
                drag.End(cancel: true);
            }
        static Dictionary<string, double> Values(LineCalcElement e) => e.Physical.Concat(e.Electrical).Concat(e.Substrate).ToDictionary(b => b.Key, b => b.Default);
        var (one, two) = (LineCalcElements.Of(LineCalcPart.Stripline), LineCalcElements.Of(LineCalcPart.OffsetStripline));
        var (v, w) = (Values(one), Values(two));
        (v["Offset"], v["W"]) = (0.1e-3, 0.2e-3);
        foreach (string key in new[] { "W", "T", "Er", "F" }) w[key] = v[key];
        double half = (v["H"] - v["T"]) / 2;
        (w["Ha"], w["Hb"]) = (half - 0.1e-3, half + 0.1e-3);
        Assert.Equal(two.Analyze(new(w)).Electrical["Z0"], one.Analyze(new(v)).Electrical["Z0"], 6);
        Assert.Equal(two.AnalyzeField(new(w), LineBoardDetails.Bare).Electrical["Z0"], one.AnalyzeField(new(v), LineBoardDetails.Bare).Electrical["Z0"], 6);
    }

    /// <summary>An axis whose Autoscale is off keeps its range while the line is dragged, and a curve of another quantity is still seen.</summary>
    [Fact]
    public async Task ThePlotKeepsTheRangeTheUserSet()
    {
        var calc = Open(LineCalcPart.Microstrip);
        calc.Tab = 1;
        await calc.Settled;
        await calc.Studied;
        (calc.Plot.AutoscaleX, calc.Plot.AutoscaleY) = (false, false);
        var set = calc.Plot.Axes.Window = new(1, 20, 5, 60);
        double before = calc.Plot.Traces[0].Points.Last().Y;
        calc["W"].Text = "1";
        await calc.Settled;
        await calc.Studied;
        Assert.NotEqual(before, calc.Plot.Traces[0].Points.Last().Y);
        Assert.Equal(set, calc.Plot.Axes.Window);
        calc.Curve = "Loss";
        await calc.Studied;
        Assert.Equal((set.X, set.Width), (calc.Plot.Axes.Window.X, calc.Plot.Axes.Window.Width));
        Assert.True(calc.Plot.Axes.Window.Height < 60);
        Assert.False(calc.Plot.AutoscaleY);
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
