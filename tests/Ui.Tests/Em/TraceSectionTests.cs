// What the impedance review shows and suggests at a cut: a finding is marked on its trace, bends and all; the section kept with a cut
// solves to the cut's own number, on a trace at any angle; the width it suggests meets the target when it is drawn; and a differential
// pair is found, told from a bus, and judged on its differential impedance, which the Line Calculator's solver agrees with.

using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Engine.Mom.LineSolver;

namespace CircuitRF.Ui.Tests.Em;

public class TraceSectionTests
{
    private static readonly LayerKey Top = new(1, 0), Gnd = new(2, 0);
    private const int Dbu = LayoutUnits.DefaultDbuPerMicron;
    private static long Um(double um) => (long)Math.Round(um * Dbu);

    private static Technology Tech() => new()
    {
        Name = "section",
        Layers = [new LayerDef { Key = Top, Name = "Top", Purpose = "conductor" }, new LayerDef { Key = Gnd, Name = "Plane", Purpose = "conductor" }],
        Stackup = new Stackup
        {
            Top = BoundaryCondition.Open, Bottom = BoundaryCondition.Open,
            Layers =
            [
                new StackupLayer { Kind = StackupKind.Conductor, Name = "Top", ThicknessDbu = Um(35), SigmaSm = 5.8e7, DrawingLayers = [Top] },
                new StackupLayer { Kind = StackupKind.Dielectric, Name = "Core", ThicknessDbu = Um(200), Epsr = 4.2 },
                new StackupLayer { Kind = StackupKind.Conductor, Name = "Plane", ThicknessDbu = Um(35), SigmaSm = 5.8e7, DrawingLayers = [Gnd] },
            ],
        },
    };

    private static RectShape Rect(LayerKey layer, double x1, double y1, double x2, double y2) =>
        new() { Layer = layer, X1 = Um(x1), Y1 = Um(y1), X2 = Um(x2), Y2 = Um(y2) };

    private static PathShape Path(double width, params double[] xy) => new() { Layer = Top, Width = Um(width), Xy = [.. xy.Select(Um)] };

    private static readonly RectShape Plane = Rect(Gnd, -20000, -20000, 20000, 20000);

    private static TraceImpedanceReport Analyze(double target, double? pairs, params LayoutShape[] shapes) =>
        TraceImpedanceAnalysis.Analyze(shapes, Tech(), Dbu, new TraceImpedanceOptions { TargetOhms = target, DifferentialOhms = pairs, Layers = [Top] });

    [Fact]
    public void AFindingOnABentTrace_IsMarkedOnItsCopper()
    {
        var report = Analyze(30, null, Path(300, -8000, 0, 0, 0, 0, 9000), Plane);

        var trace = Assert.Single(report.AllTraces);
        var issue = Assert.Single(trace.Issues);
        // Half way between its ends is millimetres off the copper
        Assert.True(issue.X > Um(-160) || issue.Y < Um(160), $"{issue.X}, {issue.Y}");
        Assert.InRange(Math.Min(Math.Abs(issue.X), Math.Abs(issue.Y)), 0, Um(150));
        Assert.Contains(trace.Along(issue), p => Math.Abs(p.X) < Um(400) && Math.Abs(p.Y) < Um(400));
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(1, 1)]
    [InlineData(-1, 2)]
    public void ASection_SolvesToItsCutsOwnImpedance_AtAnyAngle(double dx, double dy)
    {
        double l = 6000 / Math.Sqrt(dx * dx + dy * dy);
        var trace = Assert.Single(Analyze(30, null, Path(300, -dx * l, -dy * l, dx * l, dy * l), Plane).AllTraces);
        var st = trace.CutOf(trace.Issues[0], 30)!;

        Assert.Equal(300e-6, st.Section!.WidthM, 2e-6);
        Assert.Equal(st.Z0!.Value, st.Section.SolveOhms()!.Value, 0.3);
        // The Line Calculator's solver, on the cross-section that is drawn
        Assert.Equal(st.Z0.Value, CrossSectionBemSolver.QuickImpedance(st.Section.Drawing.Problem, 1e9).Z0, 0.01 * st.Z0.Value);
    }

    [Fact]
    public void TheSuggestedWidth_MeetsTheTargetOnceDrawn()
    {
        LayoutShape[] Board(double w) => [Path(w, -6000, 0, 6000, 0), Rect(Top, -6000, 450, 6000, 3000), Rect(Top, -6000, -3000, 6000, -450), Plane];
        var report = Analyze(50, null, Board(200));
        var trace = report.AllTraces.Single(t => t.WidthMax < Um(250));

        var fix = trace.CutOf(null, 50)!.Section!.SuggestWidth(50, LayoutUnit.Um);

        Assert.NotNull(fix.WidthM);
        var drawn = Analyze(50, null, Board(fix.WidthM!.Value * 1e6)).AllTraces.Single(t => t.WidthMax < Um(600));
        Assert.Equal(50, drawn.Z0Mean!.Value, 0.5);
        Assert.Equal(fix.Ohms!.Value, drawn.Z0Mean.Value, 0.5);
    }

    /// <summary>The cut that stands for a trace is one that was checked, never one inside the clearance round its via.</summary>
    [Fact]
    public void TheWorstCut_IsOneThatWasChecked()
    {
        var trace = Analyze(50, null, Path(300, -6000, 0, 6000, 0), Plane).AllTraces.First();
        var far = trace.Stations[^1] with { Z0 = 90, Checked = false };
        var seen = trace with { Stations = [.. trace.Stations.Take(trace.Stations.Count - 1), far] };
        Assert.NotEqual(90, seen.CutOf(null, 50)!.Z0);
    }

    /// <summary>The Line Calculator opens on the line the cut is, and says what it leaves out.</summary>
    [Fact]
    public void ACut_OpensAsTheNearestLine()
    {
        TraceLineMatch Of(params LayoutShape[] board)
        {
            var trace = Analyze(50, null, board).AllTraces.First(t => t.WidthMax < Um(400));
            var cut = trace.CutOf(null, 50)!;
            var (match, why) = TraceLineMatch.Of(cut.Section!, cut.Z0!.Value, 1e9);
            Assert.True(match is not null, why);
            return match!;
        }

        var line = Path(300, -6000, 0, 6000, 0);
        var bare = Of(line, Plane);
        var beside = Of(line, Rect(Top, -6000, 250, 6000, 3000), Rect(Top, -6000, -3000, 6000, -250), Plane);
        var oneSide = Of(line, Rect(Top, -6000, 250, 6000, 3000), Plane);

        Assert.Equal(LineCalcPart.Microstrip, bare.Part);
        Assert.InRange(bare.Vswr, 1, 1.01);
        Assert.Equal(LineCalcPart.GroundedCoplanar, beside.Part);
        Assert.Equal(100e-6, beside.Values["G"], 2e-6);
        Assert.InRange(beside.Vswr, 1, 1.01);
        Assert.Empty(beside.LeftOut);
        Assert.NotEmpty(oneSide.LeftOut);
    }

    private static LayoutShape[] Pair(string? p = null, string? n = null)
    {
        // Two strips 150 µm wide and 150 µm apart round a 45° bend
        PathShape Strip(double off, string? net)
        {
            double k = off * Math.Tan(Math.PI / 8);
            var s = Path(150, -8000, off, k * -1, off, 5000 - off / Math.Sqrt(2), 5000 + off / Math.Sqrt(2));
            s.Net = net;
            return s;
        }
        return [Strip(150, p), Strip(-150, n), Plane];
    }

    /// <summary>A trace that does not pass has its worst cut drawn on a page of its own, in both styles.</summary>
    [Fact]
    public void TheReport_DrawsTheCutsThatDoNotPass()
    {
        LayoutShape[] board = [Path(300, -6000, 0, 6000, 0), Plane];
        int Pages(double target) => CircuitRF.Render.TraceImpedanceReportDocument.PageCount(Analyze(target, null, board), CircuitRF.Render.TraceImpedanceReportStyle.Summary);

        Assert.Equal(Pages(55) + 1, Pages(30));
        Assert.NotEmpty(CircuitRF.Render.TraceImpedanceReportDocument.Pdf(Analyze(30, null, board), CircuitRF.Render.TraceImpedanceReportStyle.Summary));
    }

    [Fact]
    public void APair_IsJudgedOnItsDifferentialImpedance()
    {
        var alone = Analyze(50, null, Pair()).AllTraces.ToList();
        var paired = Analyze(50, 100, Pair()).AllTraces.ToList();

        Assert.Equal(2, alone.Count);
        Assert.All(alone, t => { Assert.False(t.IsDifferential); Assert.NotNull(t.PairWith); Assert.Contains(t.Notes, n => n.Contains("pair")); });
        Assert.All(paired, t => Assert.Equal(100, t.TargetOhms));
        var section = paired[0].Stations[paired[0].Stations.Count / 4].Section!;
        Assert.True(section.IsPair);
        Assert.Equal(150e-6, section.SpacingM!.Value, 3e-6);
        double other = CrossSectionBemSolver.QuickImpedance(section.Drawing.Problem, 1e9).ZDiff;
        Assert.Equal(other, paired[0].Z0Mean!.Value, 0.015 * other);
        // Its partner taken for ground reads far too high for half of it
        Assert.True(2 * alone[0].Z0Mean > 1.03 * paired[0].Z0Mean);
    }

    /// <summary>Where one runs on past the other the cut is still judged as the pair's, and what is shown and mended is where both are.</summary>
    [Fact]
    public void ATracePastItsPartner_IsStillThePairs()
    {
        var report = Analyze(50, 80, Path(150, -6000, 0, 6000, 0), Path(150, -6000, 300, 4000, 300), Plane);
        var trace = report.AllTraces.First(t => t.Stations.Any(s => s.Section!.IsApart));
        var apart = trace.Stations.First(s => s.Section!.IsApart);

        Assert.Equal(apart.Z0!.Value, apart.Section!.SolveOhms()!.Value, 1e-6 * apart.Z0.Value);
        Assert.True(trace.CutOf(null, 80)!.Section!.IsPair);
        Assert.True(trace.CutOf(trace.Issues.First(i => i.Kind == TraceIssueKind.OutOfTolerance), 80)!.Section!.IsPair);
        Assert.Contains("Zdiff", trace.FixFor(apart, report)!);
    }

    [Fact]
    public void ThreeAlikeSideBySide_AreABus_UnlessTheirNetsSayOtherwise()
    {
        LayoutShape[] Bus(string? a, string? b, string? c)
        {
            var s = new[] { Path(150, -6000, 0, 6000, 0), Path(150, -6000, 300, 6000, 300), Path(150, -6000, 600, 6000, 600) };
            (s[0].Net, s[1].Net, s[2].Net) = (a, b, c);
            return [.. s, Plane];
        }

        Assert.DoesNotContain(Analyze(50, 100, Bus(null, null, null)).AllTraces, t => t.IsDifferential);
        Assert.Equal(2, Analyze(50, 100, Bus("CLK", "D_P", "D_N")).AllTraces.Count(t => t.IsDifferential));
    }
}
