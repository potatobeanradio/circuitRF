using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using CircuitRF.Core.Matching;
using CircuitRF.Design.Matching;
using CircuitRF.Design.Smith;
using CircuitRF.Render.DataDisplay;
using CircuitRF.Render.Smith;
using CircuitRF.Ui.Matching;
using CircuitRF.Ui.Schematic;
using CircuitRF.Ui.Smith;
using CircuitRF.Ui.ViewModels;
using SkiaSharp;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Ui.Tests.Match;

/// <summary>
/// The Match Designer's Smith panel, its "Open in Smith Chart" cascade, and the node callouts both it
/// and the Smith Chart tool draw. Every number is checked against something that did not produce it:
/// the schematic copy-and-paste route, a hand immittance walk, or the designer's own engine run.
/// </summary>
public sealed class MatchDesignerSmithTests(ITestOutputHelper output)
{
    private static MatchDesignerViewModel Open(MatchDesign? design = null)
    {
        var model = new SchematicEditModel();
        var comp = new EditableComponent { InstanceName = "MN1", Symbol = SymbolKind.Match };
        foreach (var dp in ComponentTypeRegistry.DefaultParameters(SymbolKind.Match, 0))
            comp.Parameters.Add(new EditableParameter
            {
                Name = dp.Name, Expression = dp.Expression, Unit = dp.Unit,
                ShowOnSchematic = dp.ShowOnSchematic, Dimension = dp.Dimension,
            });
        if (design is not null)
            comp.Parameters.First(p => p.Name == "Design").Expression = MatchEmbedding.Encode(design);
        model.Components.Add(comp);
        var designer = new MatchDesignerViewModel();
        designer.SetTarget(new SchematicViewModel(model), comp);
        designer.WaitForAnalysis();
        return designer;
    }

    /// <summary>The impedance Term 2 looks into, from the designer's own engine run: Γ = S22 against
    /// R2, so Z = R2 (1 + S22) / (1 − S22).</summary>
    private static (Complex Z, Complex S22, Complex S11) EngineOutput(MatchNetwork network, double f)
    {
        var snp = MatchDesignerViewModel.RunResponse(network, [f]);
        var s = snp[0];
        var s22 = s[1, 1];
        return (network.R2 * (1 + s22) / (1 - s22), s22, s[0, 0]);
    }

    /// <summary>The walk by hand: from Term 1's resistance, add each series impedance, or each shunt
    /// admittance (a DC-blocked shunt inductor is its series L–C branch), in drawing order.</summary>
    private static List<Complex> HandWalk(MatchNetwork network, double f)
    {
        double w = 2 * Math.PI * f;
        var z = new Complex(network.R1, 0);
        var nodes = new List<Complex> { z };
        foreach (var e in MatchLadderLayout.DisplayOrder(network.Elements))
        {
            var ze = e.Type == ElementType.L ? new Complex(0, w * e.Value) : new Complex(0, -1 / (w * e.Value));
            if (e.IsShunt && e.DcBlock > 0) ze += new Complex(0, -1 / (w * e.DcBlock));
            z = e.IsShunt ? 1 / (1 / z + 1 / ze) : z + ze;
            nodes.Add(z);
        }
        return nodes;
    }

    private static double Vswr(Complex a, Complex b)
    {
        double s = ((b - a) / (b + Complex.Conjugate(a))).Magnitude;
        return (1 + s) / (1 - s);
    }

    // ══ 1. the cascade is the copy-and-paste route's ══════════════════════════

    [Fact]
    public void TheCascade_EqualsWhatCopyAsSchematicThenSmithPasteProduces()
    {
        var designer = Open();
        designer.Settings.SignificantDigits = 9;   // the copy writes the DISPLAYED value
        var network = designer.Rebuild!.Network!;
        var doc = designer.SmithChartDocumentDesign()!;

        var copy  = MatchSchematicCopy.Build(designer.Ladder);
        var paste = SmithPasteRecognizer.Recognize(copy.Components, copy.Wires, mirrored: false,
                                                   doc.DesignFrequencyHz);
        Assert.Null(paste.Refusal);
        var pasted = paste.Elements!;

        Assert.Equal(pasted.Count, doc.Elements.Count);
        for (int i = 0; i < pasted.Count; i++)
        {
            var (a, b) = (doc.Elements[i], pasted[i]);
            output.WriteLine($"{a.Name}: {a.Placement} {a.Kind} L={a.Values.LHenry:G9} C={a.Values.CFarad:G9}");
            Assert.Equal(b.Name, a.Name);
            Assert.Equal(b.Kind, a.Kind);
            Assert.Equal(b.Placement, a.Placement);
            Assert.Equal(b.ActiveParameter, a.ActiveParameter);
            Assert.Equal(b.Values.LHenry, a.Values.LHenry, b.Values.LHenry * 1e-8);
            Assert.Equal(b.Values.CFarad, a.Values.CFarad, b.Values.CFarad * 1e-8);
        }

        // The terminations: the copied Term 1 is the generator, Term 2 the chart's reference.
        double TermZ(int end)
        {
            var t = copy.Components.Single(c => c.InstanceName == MatchSchematicCopy.TerminationName(end));
            var z = t.Parameters.Single(p => p.Name == "Z");
            return double.Parse(z.Expression, CultureInfo.InvariantCulture) * MatchValueFormat.Scale(z.Unit);
        }
        Assert.All(doc.Generator.Rows, r => Assert.Equal(TermZ(1), r.ResistanceOhm, 1e-9));
        Assert.All(doc.Generator.Rows, r => Assert.Equal(0.0, r.ReactanceOhm));
        Assert.Equal(TermZ(2), doc.Chart.Z0Ohm, 1e-9);
        Assert.Equal(network.R1, TermZ(1), 1e-9);
        Assert.Equal(network.R2, TermZ(2), 1e-9);

        // The band centre is the design frequency, with the outer edges either side of it.
        var (lo, hi) = designer.Design.Effective.Outer;
        Assert.Equal(new[] { lo, designer.SmithCentreHz, hi }, doc.Generator.Rows.Select(r => r.FrequencyHz));
        Assert.Equal(designer.SmithCentreHz, doc.DesignFrequencyHz);
        Assert.Null(doc.Refusal());

        // And the document's walk at the design frequency is the panel's.
        var panel = designer.SmithScene;
        var docNodes = SmithCascade.Evaluate(doc, doc.DesignFrequencyHz);
        Assert.Equal(panel.Nodes.Count, docNodes.Length);
        for (int k = 0; k < docNodes.Length; k++)
            Assert.True((docNodes[k].Z - panel.Nodes[k].Z).Magnitude <= 1e-9 * docNodes[k].Z.Magnitude);
        Assert.Equal(panel.Trajectories.Count, SmithCascade.Trajectories(doc, doc.DesignFrequencyHz, g => (g.Real, g.Imaginary)).Count);
        designer.Dispose();
    }

    [Fact]
    public void ADcBlockedShuntInductor_IsTheSmithToolsShuntSeriesLcBranch()
    {
        var l = new MatchElement { Name = "L2", Type = ElementType.L, IsShunt = true, Value = 3e-9, DcBlock = 47e-12 };
        var c = new MatchElement { Name = "C1", Type = ElementType.C, IsShunt = false, Value = 2e-12 };
        var d = SmithMatchCascade.FromMatch([c, l], 50, 10, [2e9]);

        Assert.Equal(SmithElementKind.C, d.Elements[0].Kind);
        Assert.Equal(SmithPlacement.Series, d.Elements[0].Placement);
        Assert.Equal(SmithElementKind.Slc, d.Elements[1].Kind);
        Assert.Equal(SmithPlacement.Shunt, d.Elements[1].Placement);
        Assert.Equal(3e-9, d.Elements[1].Values.LHenry);
        Assert.Equal(47e-12, d.Elements[1].Values.CFarad);

        // Its node is the hand walk's: series L–C to ground.
        var network = new MatchNetwork { R1 = 50, R2 = 10, Elements = [c, l] };
        var hand = HandWalk(network, 2e9);
        var nodes = SmithCascade.Evaluate(d, 2e9);
        for (int k = 0; k < hand.Count; k++)
            Assert.True((hand[k] - nodes[k].Z).Magnitude <= 1e-9 * hand[k].Magnitude, $"node {k}");
    }

    // ══ 2. the walk is the immittance arithmetic, and lands on the engine's answer ══

    [Fact]
    public void TheNodes_AreTheHandImmittanceWalk_AndTheLastIsTheEnginesOutputImpedance()
    {
        var designer = Open();
        var network = designer.Rebuild!.Network!;
        double f0 = designer.SmithCentreHz;
        Assert.Equal(designer.Design.Omega0 / (2 * Math.PI), f0, 1e-6);

        var hand  = HandWalk(network, f0);
        var nodes = designer.SmithScene.Nodes;
        Assert.Equal(hand.Count, nodes.Count);
        for (int k = 0; k < hand.Count; k++)
        {
            output.WriteLine($"node {k}: hand {hand[k]:G6}  panel {nodes[k].Z:G6}");
            Assert.True((hand[k] - nodes[k].Z).Magnitude <= 1e-9 * hand[k].Magnitude, $"node {k}");
        }

        var (zOut, s22, s11) = EngineOutput(network, f0);
        double vswr = Vswr(zOut, nodes[^1].Z);
        output.WriteLine($"engine Zout {zOut:G6}, last node {nodes[^1].Z:G6}, VSWR between them {vswr:G9}");
        Assert.True(vswr < 1 + 1e-6, $"VSWR {vswr}");
        Assert.True((designer.SmithScene.NodeGamma[^1] - s22).Magnitude < 1e-6);
        // Lossless: |S22| = |S11|, so the last node's |Γ| is the designer's own match at f0.
        Assert.Equal(s11.Magnitude, designer.SmithScene.NodeGamma[^1].Magnitude, 1e-6);
        designer.Dispose();
    }

    // ══ 3. the panel follows a transform slider ═══════════════════════════════

    [Fact]
    public void MovingATransformSlider_MovesThePath_AndTheEndStaysTheDesignersMatch()
    {
        var designer = Open();
        Assert.NotEmpty(designer.Transforms);
        designer.LinkTransforms = false;
        double f0 = designer.SmithCentreHz;

        var before = designer.SmithScene.Nodes.Select(n => n.Z).ToArray();
        var endBefore = designer.SmithScene.NodeGamma[^1];
        double s11Before = EngineOutput(designer.Rebuild!.Network!, f0).S11.Magnitude;
        var plotBefore = designer.SmithPlot.Traces.ToArray();

        designer.BeginTransformDrag();
        designer.SetTransformN(0, designer.Transforms[0].N * 1.05);
        // Live during the drag: the panel has already moved, before the release.
        var during = designer.SmithScene.Nodes.Select(n => n.Z).ToArray();
        designer.EndTransformDrag();

        Assert.Equal(before.Length, during.Length);
        double moved = before.Zip(during, (a, b) => (a - b).Magnitude / a.Magnitude).Max();
        output.WriteLine($"largest relative node move {moved:G4}");
        Assert.True(moved > 1e-3, "no node moved");
        Assert.NotSame(plotBefore[0], designer.SmithPlot.Traces[0]);

        // Whatever the transform did to the network, the panel's end is the engine's S22 for it…
        var network = designer.Rebuild!.Network!;
        var (_, s22, s11) = EngineOutput(network, f0);
        Assert.True((designer.SmithScene.NodeGamma[^1] - s22).Magnitude < 1e-6);
        // …and a Norton transform is exact, so the match at f0 is what it was: the end point has not
        // moved, and neither has |S11(f0)| (this Chebyshev design sits on a ripple peak there, 0.15).
        var hand = HandWalk(network, f0);
        output.WriteLine($"|S11(f0)| before {s11Before:G6}, after {s11.Magnitude:G6}");
        Assert.Equal(s11Before, s11.Magnitude, 1e-6);
        Assert.True((designer.SmithScene.NodeGamma[^1] - endBefore).Magnitude < 1e-6);
        Assert.True((hand[^1] - designer.SmithScene.Nodes[^1].Z).Magnitude <= 1e-9 * hand[^1].Magnitude);
        designer.Dispose();
    }

    // ══ 4. the band-edge fan ends where the designer's response says ══════════

    [Fact]
    public void TheBandEdgePaths_EndOnTheDesignersS22_AtTheOuterEdges()
    {
        var designer = Open();
        designer.SmithBandEdges = true;
        var network = designer.Rebuild!.Network!;
        var (lo, hi) = designer.Design.Effective.Outer;
        var d = designer.SmithPanelDesign!;
        Assert.Equal(3, d.Generator.Rows.Count);

        int elements = d.Elements.Count;
        foreach (double f in new[] { lo, hi })
        {
            string label = SmithPlotBuilder.FrequencyLabel(f);
            var fan = designer.SmithPlot.Traces.Where(t => t.CubeName?.EndsWith(" @ " + label, StringComparison.Ordinal) == true).ToList();
            Assert.Equal(elements, fan.Count);
            Assert.All(fan, t => Assert.Equal(LineType.Dashed, t.Properties.LineType));

            var curves = SmithPlotBuilder.AddPathsAt(SmithPlotBuilder.NewChartPlot(), d, f, (400, 400));
            var end = curves[^1].Gamma[^1];
            var (_, s22, s11) = EngineOutput(network, f);
            output.WriteLine($"{label}: fan end {end:G5}, S22 {s22:G5}, |S11| {s11.Magnitude:G5}");
            Assert.True((end - s22).Magnitude < 1e-6);
            Assert.Equal(s11.Magnitude, end.Magnitude, 1e-6);

            // The load point the table row puts there agrees too.
            var load = designer.SmithScene.LoadPoints.Single(p => p.Label == label);
            Assert.True((load.Gamma - s22).Magnitude < 1e-6);
        }

        designer.SmithBandEdges = false;
        Assert.DoesNotContain(designer.SmithPlot.Traces, t => t.CubeName?.Contains(" @ ", StringComparison.Ordinal) == true);
        designer.Dispose();
    }

    // ══ 5. callouts ═══════════════════════════════════════════════════════════

    [Fact]
    public void ACallout_SaysTheNodesImpedance_NormalisedOrInOhms()
    {
        var z = new Complex(10, -20);
        Assert.Equal(new[] { "z = 0.2 − j0.4" }, SmithNodeCallouts.Lines(z, 50, SmithNodeCallout.Z, false));
        Assert.Equal(new[] { "z = 0.2 − j0.4", "y = 1 + j2" }, SmithNodeCallouts.Lines(z, 50, SmithNodeCallout.ZAndY, false));
        Assert.Equal(new[] { "Z = 10 − j20 Ω", "Y = 20 + j40 mS" }, SmithNodeCallouts.Lines(z, 50, SmithNodeCallout.ZAndY, true));
        Assert.Empty(SmithNodeCallouts.Lines(z, 50, SmithNodeCallout.Off, false));
        Assert.Equal(new[] { "z = 0 + j0", "y = ∞" }, SmithNodeCallouts.Lines(Complex.Zero, 50, SmithNodeCallout.ZAndY, false));

        // On the designer's own walk: each callout is the hand-walked node, formatted.
        var designer = Open();
        var hand = HandWalk(designer.Rebuild!.Network!, designer.SmithCentreHz);
        double z0 = designer.SmithPanelDesign!.Chart.Z0Ohm;
        Assert.Equal(designer.Rebuild!.Network!.R2, z0);
        for (int k = 0; k < hand.Count; k++)
        {
            var text = SmithNodeCallouts.Lines(designer.SmithScene.Nodes[k].Z, z0, SmithNodeCallout.Z, true)[0];
            var zn = hand[k];
            string sign = zn.Imaginary < -1e-9 * zn.Magnitude ? "−" : "+";
            string expected = $"Z = {MatchValueFormat.Significant(zn.Real, 3)} {sign} j{MatchValueFormat.Significant(Math.Abs(zn.Imaginary) < 1e-9 * zn.Magnitude ? 0 : Math.Abs(zn.Imaginary), 3)} Ω";
            output.WriteLine($"node {k}: {text}");
            Assert.Equal(expected, text);
        }
        designer.Dispose();
    }

    [Fact]
    public void Callouts_DrawOnlyWhenOn()
    {
        var designer = Open();
        var scene = designer.SmithScene;
        var plot  = designer.SmithPlot;

        SKBitmap Render(SmithNodeCallout mode)
        {
            var bmp = new SKBitmap(400, 400);
            using var canvas = new SKCanvas(bmp);
            canvas.Clear(SKColors.White);
            var tf = PlotRenderer.BuildTransforms(plot, (400, 400));
            SmithNodeCallouts.Draw(canvas, tf, RenderTheme.Light, scene, 50, mode, false, markNodes: true);
            return bmp;
        }

        using var off = Render(SmithNodeCallout.Off);
        using var on  = Render(SmithNodeCallout.ZAndY);
        int changed = 0;
        for (int y = 0; y < 400; y++)
            for (int x = 0; x < 400; x++)
            {
                Assert.Equal(SKColors.White, off.GetPixel(x, y));
                if (on.GetPixel(x, y) != SKColors.White) changed++;
            }
        output.WriteLine($"{changed} pixels drawn for {scene.Nodes.Count} callouts");
        Assert.True(changed > 200 * scene.Nodes.Count);
        designer.Dispose();
    }

    // ══ 6. the Smith tool's setting: stored only when on, one undo step ═══════

    private static string RepoRoot([CallerFilePath] string here = "")
    {
        var dir = Path.GetDirectoryName(here);
        while (dir is not null && !File.Exists(Path.Combine(dir, "CLAUDE.md")))
            dir = Path.GetDirectoryName(dir);
        return dir!;
    }

    [Fact]
    public void ACsmithWithCalloutsOff_RoundTripsByteIdentical_AndOnIsStored()
    {
        // A shipped document written before callouts existed opens with them off…
        var example = SmithDesignIo.LoadFromFile(Path.Combine(RepoRoot(), "examples", "Smith Chart", "Gate match.csmith"));
        Assert.Equal(SmithNodeCallout.Off, example.Chart.Callouts);
        Assert.False(example.Chart.CalloutsInOhms);

        // …and writes nothing new, so a load-and-save is byte-identical.
        string text = SmithDesignIo.Serialize(example);
        Assert.DoesNotContain("Callouts", text, StringComparison.Ordinal);
        Assert.Equal(text, SmithDesignIo.Serialize(SmithDesignIo.Deserialize(text)));

        // On is stored, and read back.
        example.Chart.Callouts = SmithNodeCallout.ZAndY;
        example.Chart.CalloutsInOhms = true;
        string on = SmithDesignIo.Serialize(example);
        Assert.Contains("\"Callouts\": \"ZAndY\"", on, StringComparison.Ordinal);
        var back = SmithDesignIo.Deserialize(on);
        Assert.Equal(SmithNodeCallout.ZAndY, back.Chart.Callouts);
        Assert.True(back.Chart.CalloutsInOhms);
        Assert.Equal(on, SmithDesignIo.Serialize(back));
    }

    [Fact]
    public void TheSmithToolsCalloutToggle_IsOneUndoStep()
    {
        var vm = new SmithChartViewModel(SmithMatchCascade.FromMatch(
            [new MatchElement { Name = "C1", Type = ElementType.C, IsShunt = true, Value = 1e-12 }], 50, 25, [1e9]));
        int entries = vm.UndoRedo.Entries.Count();
        Assert.False(vm.CalloutsOn);

        vm.SetCalloutsCommand.Execute("ZAndY");
        Assert.True(vm.CalloutsOn);
        Assert.True(vm.IsCalloutsZAndY);
        Assert.Equal(entries + 1, vm.UndoRedo.Entries.Count());

        vm.SetCalloutsCommand.Execute("ZAndY");   // the same choice again is not an edit
        Assert.Equal(entries + 1, vm.UndoRedo.Entries.Count());

        vm.UndoRedo.Undo();
        Assert.False(vm.CalloutsOn);
        Assert.Equal(SmithNodeCallout.Off, vm.Design.Chart.Callouts);
    }

    // ══ the button ═══════════════════════════════════════════════════════════

    [Fact]
    public void OpenInSmithChart_IsOffered_OnlyForABuildableNetwork()
    {
        var designer = Open();
        Assert.True(designer.CanOpenInSmithChart);
        var doc = designer.SmithChartDocumentDesign()!;
        Assert.Equal(designer.InstanceName, doc.Name);
        Assert.Equal(designer.SmithCallouts, doc.Chart.Callouts);
        // The document opens as the Smith Chart tool opens it, with nothing refused.
        var vm = new SmithChartViewModel(doc);
        Assert.False(vm.HasRefusal);
        Assert.Equal(doc.Elements.Count, vm.Scene.Trajectories.Count);
        designer.Dispose();
    }
}
