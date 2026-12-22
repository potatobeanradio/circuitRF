// Owner round, 2026-08-11 — the EM Setup panel's decluttering, plus the two behavioural changes
// that arrived with it: EM results stop colliding with a schematic's .npy, and a port's coordinate
// is printed in the LAYOUT's own display unit.
//
// The note-removal tests are deliberately phrased as ABSENCE checks against the exact sentence the
// owner asked to be gone, with a non-vacuity guard beside each (the extraction really did happen, so
// a test cannot pass by nothing having been produced at all).

using System.Numerics;
using System.Xml.Linq;
using CircuitRF.Engine.Mom;
using CircuitRF.Ui.Layout;
using CircuitRF.Ui.Layout.Em;
using CircuitRF.Ui.Renderers;
using CircuitRF.Ui.Theming;
using SkiaSharp;

namespace CircuitRF.Ui.Tests.Em;

public class EmPanelDeclutterTests
{
    private const int Dbu = LayoutUnits.DefaultDbuPerMicron;
    private static readonly LayerKey TopCopper = new(1, 0);

    private static long Mm(double mm) => (long)Math.Round(mm * 1000 * Dbu);

    private static RectShape Line() =>
        new() { Layer = TopCopper, X1 = 0, Y1 = 0, X2 = Mm(20), Y2 = Mm(2.9) };

    private static LabelShape Port(string text, double xMm, double yMm) =>
        new() { Layer = TopCopper, X = Mm(xMm), Y = Mm(yMm), Text = text, Height = Mm(0.5), IsPort = true };

    private static PlanarProblem Problem(params LayoutShape[] shapes)
    {
        var r = PlanarExtractor.Extract(shapes, StarterTechnologies.Pcb2Layer(), Dbu, 10e9);
        Assert.True(r.Ok, r.Refusal);
        return r.Problem!;
    }

    // ── The three notes the owner asked to be gone ────────────────────────────────────────────

    [Fact]
    public void CrossSection_NoLongerReports_IgnoredLabelsAndBitmaps()
    {
        LayoutShape[] shapes =
        [
            Line(),
            new LabelShape { Layer = TopCopper, X = Mm(5), Y = Mm(1), Text = "silkscreen", Height = Mm(0.5) },
        ];

        var r = CrossSectionExtractor.Extract(shapes, StarterTechnologies.Pcb2Layer(), Dbu,
                                              new EmExtractionSettings());

        Assert.True(r.Ok, r.Refusal);                       // non-vacuity: the label WAS classified
        Assert.DoesNotContain(r.Notes, n => n.Contains("label/bitmap", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(r.Notes, n => n.Contains("annotation is not artwork", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Flatten_NoLongerClaims_TheLayoutItselfIsUnchanged()
    {
        // A layout whose metal is entirely inside a placed instance is the case that produces the
        // note at all — an unresolvable CellRef still counts the instance, which is enough here.
        var view = new LayoutView { DbuPerMicron = Dbu };
        view.Shapes.Add(Line());
        view.Instances.Add(new LayoutInstance { CellRef = "nowhere", X = 0, Y = 0, Mag = 1.0 });

        var r = EmGeometry.Flatten(view, Path.Combine(Path.GetTempPath(), "x.clay"));

        Assert.NotEmpty(r.Notes);                           // non-vacuity: it did have something to say
        Assert.DoesNotContain(r.Notes, n => n.Contains("layout itself is unchanged", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void PortNotes_NoLongerRestate_TheDeEmbeddingReferencePlane()
    {
        LayoutShape[] shapes = [Line(), Port("1", 0, 1.45), Port("2", 20, 1.45)];
        var r = EmPortExtraction.Extract(shapes, Problem(shapes), Dbu);

        Assert.True(r.Ok, r.Refusal);
        Assert.Equal(2, r.Ports.Count);                     // non-vacuity: both ports resolved
        Assert.NotEmpty(r.Notes);
        Assert.DoesNotContain(r.Notes, n => n.Contains("reference plane", StringComparison.OrdinalIgnoreCase));
    }

    // ── A port's coordinate is in the LAYOUT's own display unit ───────────────────────────────

    [Theory]
    [InlineData(LayoutUnit.Mil,  "mil")]
    [InlineData(LayoutUnit.Mm,   "mm")]
    [InlineData(LayoutUnit.Um,   "µm")]
    public void PortNotes_PrintCoordinatesInTheLayoutsOwnDisplayUnit(LayoutUnit unit, string suffix)
    {
        LayoutShape[] shapes = [Line(), Port("1", 0, 1.45), Port("2", 20, 1.45)];
        var r = EmPortExtraction.Extract(shapes, Problem(shapes), Dbu, null, unit);

        Assert.True(r.Ok, r.Refusal);
        Assert.Contains(r.Notes, n => n.Contains(suffix, StringComparison.Ordinal));
    }

    [Fact]
    public void PortNotes_OnAMilLayout_DoNotPrintMicrons()
    {
        LayoutShape[] shapes = [Line(), Port("1", 0, 1.45), Port("2", 20, 1.45)];
        var r = EmPortExtraction.Extract(shapes, Problem(shapes), Dbu, null, LayoutUnit.Mil);

        Assert.True(r.Ok, r.Refusal);
        // The µ glyph appears nowhere else in a port note, so its absence is a clean signal.
        Assert.DoesNotContain(r.Notes, n => n.Contains('µ'));
    }

    // ── The .npy no longer collides with a schematic's ────────────────────────────────────────

    [Fact]
    public void EmNpyKey_DiffersFromTheSchematicKeyOfTheSameName()
    {
        // The reported collision: cell "MLin" has a schematic AND an EM setup created beside it, both
        // named after the cell, and results/ is one flat shared folder.
        string schematicKey = CircuitRF.Ui.Schematic.RunResultsWriter.SchematicKey(
            Path.Combine("ws", "MLin", "schematic", "MLin.csch"), "scratch");

        var setup = new EmSetup { Name = "MLin", LayoutRef = "MLin/layout/MLin.clay" };

        Assert.Equal("MLin", schematicKey);
        Assert.NotEqual(schematicKey, EmRunService.ResolveNpyKey(setup));
    }

    [Fact]
    public void EmSnpKeep_TheirUnsuffixedName_SoSchematicReferencesSurvive()
    {
        // Only the .npy moved. The .snp is what a schematic references by path, and renaming it would
        // orphan every existing reference — the whole reason ResolveResultKey stayed as it was.
        var setup = new EmSetup { Name = "MLin", LayoutRef = "MLin/layout/MLin.clay" };
        string root = Path.Combine(Path.GetTempPath(), "results");

        Assert.Equal("MLin", EmRunService.ResolveResultKey(setup));
        Assert.Equal(Path.Combine(root, "MLin.s2p"), EmRunService.ResolveSnpPath(root, setup, 2));
    }

    // ── The panel's two new derived strings ───────────────────────────────────────────────────

    [Fact]
    public void PortsHelpText_FollowsTheChosenKernel_AndNeverRestatesTheReferencePlane()
    {
        var vm = new EmSetupEditorViewModel(
            Path.Combine(Path.GetTempPath(), "x.cem"),
            new EmSetup { Name = "x" });

        vm.SelectedKernel = EmAnalysisKind.CrossSection;
        string a = vm.PortsHelpText;
        vm.SelectedKernel = EmAnalysisKind.Planar;
        string b = vm.PortsHelpText;

        Assert.NotEqual(a, b);
        Assert.Contains("no meshed port", a, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Port tool", b, StringComparison.OrdinalIgnoreCase);
        foreach (string s in new[] { a, b })
            Assert.DoesNotContain("reference plane", s, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AnalysisLevelsSummary_AnswersTheQuestionTheCollapsedListWould()
    {
        var vm = new EmSetupEditorViewModel(
            Path.Combine(Path.GetTempPath(), "x.cem"),
            new EmSetup { Name = "x" });

        // No layout resolves here, so there are no rows — the "none selected" wording still has to be
        // a sentence rather than a bare "0 of 0".
        Assert.Contains("Analysis levels", vm.AnalysisLevelsSummary, StringComparison.Ordinal);
        Assert.Contains("every level with artwork", vm.AnalysisLevelsSummary, StringComparison.Ordinal);
    }

    // ── No heading is ever left standing over nothing ─────────────────────────────────────────

    [Fact]
    public void HasNotes_GatesTheNotesHeadingWithItsOwnList()
    {
        var vm = new EmSetupEditorViewModel(
            Path.Combine(Path.GetTempPath(), "x.cem"),
            new EmSetup { Name = "x" });

        Assert.False(vm.HasNotes);                       // no layout resolves: nothing to say
        Assert.False(vm.ShowNotesGroup);                 // so no Notes heading over an empty box
        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        vm.Notes = ["something"];
        Assert.True(vm.HasNotes);
        Assert.True(vm.ShowNotesGroup);
        Assert.Contains(nameof(vm.ShowNotesGroup), raised);
    }

    [Fact]
    public void CrossSectionSubgroup_IsGatedOnTheReadback_HeadingIncluded()
    {
        // Readback is the cross-section kernel's own product and is null for a full-wave setup, so
        // the whole block — header, summary and grid — has to hang off one gate. AXAML cannot be
        // exercised headlessly here (this suite constructs no Avalonia controls), so the wiring is
        // pinned by reading the markup, the same fallback this repo already uses elsewhere.
        string xaml = File.ReadAllText(RepoFile("src/Ui/Views/Layout/EmSetupEditorView.axaml"));

        int block = xaml.IndexOf("Text=\"Cross-section\"", StringComparison.Ordinal);
        Assert.True(block > 0, "the Cross-section subgroup heading is gone");

        // The nearest enclosing StackPanel before the heading must carry the Readback gate.
        int panel = xaml.LastIndexOf("<StackPanel", block, StringComparison.Ordinal);
        Assert.True(panel > 0);
        string open = xaml[panel..block];
        Assert.Contains("ViewModel.Readback", open, StringComparison.Ordinal);
        Assert.Contains("IsNotNull", open, StringComparison.Ordinal);
    }

    // ── Header geometry: two "…" buttons of one size, and a bottom-aligned button cluster ─────

    [Fact]
    public void BothEllipsisPickers_ShareOneStyle_SoTheyCannotDriftApartInSize()
    {
        string xaml = File.ReadAllText(RepoFile("src/Ui/Views/Layout/EmSetupEditorView.axaml"));

        // One style definition, and both buttons wearing it — rather than two hand-matched sets of
        // Width/Height/Padding, which is what drifts the next time one of them is touched.
        Assert.Contains("Selector=\"Button.ellipsis\"", xaml, StringComparison.Ordinal);
        foreach (string name in new[] { "ChangeLayoutButton", "BrowseSnpOutputButton" })
        {
            int at = xaml.IndexOf($"Name=\"{name}\"", StringComparison.Ordinal);
            Assert.True(at > 0, $"{name} is gone");
            int end = xaml.IndexOf("/>", at, StringComparison.Ordinal);
            Assert.Contains("Classes=\"ellipsis\"", xaml[at..end], StringComparison.Ordinal);
        }
    }

    [Fact]
    public void TheButtonCluster_IsTopRightAligned_SoItLandsOnTheOutputFileRow()
    {
        // UPDATED TWICE, not loosened. The requirement has not moved since 2026-08-12 (owner: "move
        // the Mesh, Simulate, Undo, Redo, Save and Save As buttons up one row so they are on the
        // same row as the Output file, and have them hug the right side"); what has moved is HOW the
        // right-hand half is expressed, and this test was still reading for the old spelling.
        //
        // It asserted a header Grid with the cluster in `Grid.Column="1"` carrying
        // HorizontalAlignment="Right". The 2026-09-09 header work replaced that Grid with
        // ShrinkThenOverflowPanel — because a Grid gets the shrink order right and the POSITION
        // wrong, laying the buttons on top of the Output file box at a narrow window. That panel
        // places its SECOND child at the right edge itself, so the attribute the test was reading
        // for is gone by design and its absence is correct rather than a regression.
        //
        // So the right-hand half is now asserted as the panel's own contract (content first, buttons
        // second), and the two halves that are still this test's own are asserted unchanged: the TOP
        // alignment, and the row order it depends on.
        var doc = XDocument.Load(RepoFile("src/Ui/Views/Layout/EmSetupEditorView.axaml"));

        var panel = doc.Descendants()
            .SingleOrDefault(e => e.Name.LocalName == "ShrinkThenOverflowPanel");
        Assert.True(panel is not null, "the header row is no longer a ShrinkThenOverflowPanel, so "
                                     + "nothing is placing the button cluster at the right edge");

        var children = panel!.Elements().ToList();
        Assert.Equal(2, children.Count);

        // Second child — the trailing block, which the panel hugs to the right edge and never draws
        // over the content.
        var cluster = children[1];
        Assert.Equal("StackPanel", cluster.Name.LocalName);
        Assert.Equal("Horizontal", cluster.Attribute("Orientation")?.Value);
        Assert.Contains(cluster.Descendants(), e => e.Attribute("Name")?.Value == "MeshButton");

        // Top rather than a margin: the identity block's FIRST row is the output-file row, so
        // aligning to the top of the block lands on it with no number to go stale.
        Assert.Equal("Top", cluster.Attribute("VerticalAlignment")?.Value);

        // Output file ABOVE the layout reference — that ordering is what makes top-alignment land on
        // the output-file row rather than on Change Layout. Read from the identity block itself, in
        // document order, rather than from raw string offsets.
        var identity = children[0];
        var pickers = identity.Descendants()
            .Select(e => e.Attribute("Name")?.Value)
            .Where(n => n is "BrowseSnpOutputButton" or "ChangeLayoutButton")
            .ToList();
        Assert.Equal(["BrowseSnpOutputButton", "ChangeLayoutButton"], pickers);
    }

    [Fact]
    public void TheAnalysisType_SitsBesideTheSolver_AndTheNotesGroupIsOneColumn()
    {
        // The analysis-type picker is the Solver group's RIGHT column, in a real two-column Grid —
        // a WrapPanel only saves height while both blocks happen to fit side by side; in a docked
        // panel it reflows to one column and the group comes out TALLER.
        string xaml = File.ReadAllText(RepoFile("src/Ui/Views/Layout/EmSetupEditorView.axaml"));

        int solver = xaml.IndexOf("Classes=\"grouphdr\" Text=\"Solver\"", StringComparison.Ordinal);
        Assert.True(solver > 0);
        int grid = xaml.IndexOf("<Grid ColumnDefinitions=\"*,*\"", solver, StringComparison.Ordinal);
        Assert.Contains("ColumnSpacing", xaml[grid..(grid + 120)], StringComparison.Ordinal);
        // The combo binds the per-setup list (an embedded setup offers no "None"), not the static one it once did.
        int solverCombo = xaml.IndexOf("ViewModel.Solver3DChoiceList", grid, StringComparison.Ordinal);
        int rightColumn = xaml.IndexOf("Grid.Column=\"1\"", grid, StringComparison.Ordinal);
        int kindCombo   = xaml.IndexOf("EmSetupEditorViewModel.AnalysisKindChoices", StringComparison.Ordinal);
        int gridEnd     = xaml.IndexOf("</Grid>", kindCombo, StringComparison.Ordinal);
        Assert.InRange(solverCombo, grid, rightColumn);
        Assert.InRange(kindCombo, rightColumn, gridEnd);

        // The group it came from is renamed Notes and splits nothing: the notes take the full width.
        Assert.DoesNotContain("Classes=\"grouphdr\" Text=\"Analysis\"", xaml, StringComparison.Ordinal);
        int notes     = xaml.IndexOf("Classes=\"grouphdr\" Text=\"Notes\"", StringComparison.Ordinal);
        int notesEnd  = xaml.IndexOf("</Border>", notes, StringComparison.Ordinal);
        Assert.True(notes > gridEnd, "the Notes group is not below the Solver group");
        string group  = xaml[notes..notesEnd];
        Assert.DoesNotContain("<Grid ColumnDefinitions=\"*,*\"", group, StringComparison.Ordinal);
        Assert.Contains("ViewModel.HasNotes", group, StringComparison.Ordinal);
    }

    // ── The conformal overlay renders as CUT CELLS at ordinary zoom ───────────────────────────

    /// <summary>A taper — oblique edges, which is what conformal boundary cells are FOR. A Manhattan
    /// rectangle is bit-identical between the two models (R-cut-2) and could not tell them apart.</summary>
    private static LayoutView TaperLayout()
    {
        var view = new LayoutView { DbuPerMicron = Dbu };
        view.Shapes.Add(new PolygonShape
        {
            Layer = TopCopper,
            Xy    = [0, 0, Mm(20), Mm(2), Mm(20), Mm(4), 0, Mm(3)],
        });
        return view;
    }

    private static PlanarMeshReport TaperMesh(PlanarBoundaryCells boundary)
    {
        var r = PlanarExtractor.Extract(TaperLayout().Shapes, StarterTechnologies.Pcb2Layer(), Dbu, 10e9);
        Assert.True(r.Ok, r.Refusal);
        return SurfaceMesher.Mesh(
            r.Problem!, PlanarMeshSettings.Default with { BoundaryCells = boundary },
            PlanarEdgeReference.ConductorWidth, null);
    }

    private static int MeshPixels(LayoutView view, PlanarMeshReport mesh)
    {
        var bb = Bbox.Empty;
        foreach (var s in view.Shapes) bb = bb.Union(LayoutGeometry.BboxOf(s));
        var vp = LayoutViewport.ZoomToFit(bb, 900, 480, 0.05);

        using var surface = SKSurface.Create(new SKImageInfo((int)vp.Width, (int)vp.Height));
        LayoutRenderer.Draw(surface.Canvas, view, StarterTechnologies.Pcb2Layer(), vp,
            new LayoutRenderOptions
            {
                Theme = LayoutRenderTheme.Light, ShowGrid = false,
                ShowPlanarMesh = true, PlanarMesh = mesh,
            });

        using var img = surface.Snapshot();
        using var bmp = SKBitmap.FromImage(img);
        var want = LayoutRenderTheme.Light.PlanarMeshCell;
        int n = 0;
        for (int y = 0; y < bmp.Height; y++)
            for (int x = 0; x < bmp.Width; x++)
            {
                var c = bmp.GetPixel(x, y);
                if (Math.Abs(c.Red - want.Red) < 45 && Math.Abs(c.Green - want.Green) < 45
                                                    && Math.Abs(c.Blue - want.Blue) < 45) n++;
            }
        return n;
    }

    [Fact]
    public void ConformalMesh_DrawsRealCutCells_AtTheZoomThatFitsTheDesign()
    {
        // The direct oracle for the owner's report (2026-08-11): the decimated branch draws GRID
        // rectangles and ignores every cut, and it was firing at the ordinary fit-the-design zoom
        // because it keyed off the globally SMALLEST cell edge — a refined rim sliver well below the
        // typical grid step.
        //
        // Gated on the decision rather than on pixels ON PURPOSE. A pixel comparison of conformal
        // against staircase cannot separate "the cuts were drawn" from "the cell set differs":
        // conformal MERGES sliver cells, so even the two decimated pictures differ, and a first
        // version of this test passed against the unfixed code for exactly that reason.
        var view = TaperLayout();
        var mesh = TaperMesh(PlanarBoundaryCells.Conformal);

        var bb = Bbox.Empty;
        foreach (var s in view.Shapes) bb = bb.Union(LayoutGeometry.BboxOf(s));
        var vp = LayoutViewport.ZoomToFit(bb, 900, 480, 0.05);
        double scaleUm = vp.Zoom * Dbu;      // device px per DBU -> per micron

        Assert.False(LayoutRenderer.WouldDecimatePlanarMesh(mesh, scaleUm),
                     "the conformal mesh is still being decimated at the fit-the-design zoom");

        // Non-vacuity in BOTH directions: the fixture is genuinely graded (so the old minimum-based
        // rule really would have decimated here), and zooming far enough out still decimates, so the
        // fix widened the readable range rather than deleting the branch.
        Assert.True(mesh.MinCellEdgeM * scaleUm * 1e6 < 2.5,
                    "the fixture is not graded enough to exercise the bug");
        Assert.True(LayoutRenderer.WouldDecimatePlanarMesh(mesh, scaleUm / 50),
                    "the decimated branch no longer fires at any zoom");
    }

    [Fact]
    public void ConformalAndStaircase_BothRender_AtTheFitZoom()
    {
        // Weaker than the decision gate above, but it drives the REAL renderer end to end, which the
        // decision gate does not — a branch chosen correctly and then drawn by broken code would
        // still show up here as nothing painted.
        var view = TaperLayout();
        Assert.True(MeshPixels(view, TaperMesh(PlanarBoundaryCells.Staircase)) > 0);
        Assert.True(MeshPixels(view, TaperMesh(PlanarBoundaryCells.Conformal)) > 0);
    }

    [Fact]
    public void ConformalMesh_HasCutCellsToDraw_SoTheOracleAboveIsNotVacuous()
    {
        var mesh = TaperMesh(PlanarBoundaryCells.Conformal);
        int cut = mesh.Mesh.Cells.Count(c => c.IsCut);
        Assert.True(cut > 0, "the fixture produced no cut cells, so it cannot test conformal drawing");
        Assert.DoesNotContain(TaperMesh(PlanarBoundaryCells.Staircase).Mesh.Cells, c => c.IsCut);
    }

    [Fact]
    public void AFailedRun_PostsTheErrorLAST_AndNoNotesAfterIt()
    {
        // Owner request, 2026-08-11: on a failure the error must be the last line, with no pile of
        // info under it, and no second "not solved" line restating it in weaker words.
        //
        // WorkspaceViewModel cannot be constructed headlessly (its constructor stands up a Dock
        // factory and posts to the UI thread), so this is a source scan — the same fallback this
        // repo already uses for view-model-only wiring. What it pins is ORDER, which is the whole
        // of the fix.
        string src = File.ReadAllText(RepoFile("src/Ui/ViewModels/WorkspaceViewModel.cs"));

        int start = src.IndexOf(
            "if (result.Status is EmRunStatus.NoLayout or EmRunStatus.Refused or EmRunStatus.EngineError)",
            StringComparison.Ordinal);
        Assert.True(start > 0, "the EM failure branch is gone");
        // The branch returns the run's outcome (false) since the run method became a bool; a bare "return;" is a later
        // method's, and a block cut there ran on into the success path, which posts the notes this pins away.
        int end = src.IndexOf("            return false;", start, StringComparison.Ordinal);
        Assert.True(end > start);
        string block = src[start..end];

        // The engine's descriptive notes are not posted on this path at all.
        Assert.DoesNotContain("result.Notes", block, StringComparison.Ordinal);

        // Owner report, 2026-08-11: the two live rows both said the same sentence, so the panel
        // showed one message twice. Both rows must be resolved (each carries a bar), so the fix is
        // that they say DIFFERENT things — never the same string.
        var completes = System.Text.RegularExpressions.Regex
            .Matches(block, @"(?:stage|sweep)Live\.Complete\([^,]+,\s*\$?""([^""]*)""")
            .Select(m => m.Groups[1].Value)
            .ToList();
        Assert.Equal(2, completes.Count);
        Assert.NotEqual(completes[0], completes[1]);

        // Warnings and per-file errors come BEFORE the run's own error, which is posted last. Each sentence goes
        // through PostEmSentence (brief-em3d-97: a row naming .wslconfig gains an action), at its own level.
        int warnings = block.IndexOf("PostEmSentence(Messages, MessageLevel.Warning, result, w,", StringComparison.Ordinal);
        int fileErrs = block.IndexOf("PostEmSentence(Messages, MessageLevel.Error, result, e,", StringComparison.Ordinal);
        int theError = block.IndexOf("Messages.Error(result.Error", StringComparison.Ordinal);
        Assert.True(warnings > 0 && fileErrs > warnings, "warnings must still be reported, first");
        Assert.True(theError > fileErrs, "the run's own error must be posted last");

        // And nothing after it but the offer to run here what a remote host did not (R-em3d146-18), which is an action.
        Assert.DoesNotContain("Messages.", block[(theError + "Messages.Error(result.Error".Length)..]
                                  .Replace("Messages.PostAction(MessageLevel.Info, $\"{label} '{setup.Name}' was not run on", "", StringComparison.Ordinal),
                              StringComparison.Ordinal);

        // The retired second line. Comment-only lines are stripped first — this repo has been caught
        // by exactly this before: the code's own note explaining that a string is GONE contains the
        // string, so an unstripped absence scan fails on its own documentation.
        Assert.DoesNotContain("not solved", StripCommentLines(src), StringComparison.Ordinal);
    }

    private static string StripCommentLines(string source)
        => string.Join('\n', source.Split('\n').Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal)));

    private static string RepoFile(string relative)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "circuitRF.slnx")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, relative);
    }

    // ── The Simulate/Cancel messages ──────────────────────────────────────────────────────────

    [Fact]
    public void RunStartText_NamesThePointCount_AndWhetherAdaptiveActuallyApplies()
    {
        var on  = new EmSetup { Name = "x", AdaptiveSampling = true };
        var off = new EmSetup { Name = "x", AdaptiveSampling = false };

        string p = ViewModels.WorkspaceViewModel.EmRunStartText(on, 101, EmAnalysisKind.Planar);
        Assert.Contains("101", p, StringComparison.Ordinal);
        Assert.Contains("solves a subset", p, StringComparison.OrdinalIgnoreCase);

        Assert.Contains("is off", ViewModels.WorkspaceViewModel.EmRunStartText(off, 101, EmAnalysisKind.Planar),
                        StringComparison.OrdinalIgnoreCase);

        // The cross-section kernel is closed-form per point, so claiming adaptive sampling is in play
        // would be false — it says so instead.
        Assert.Contains("does not apply",
                        ViewModels.WorkspaceViewModel.EmRunStartText(off, 101, EmAnalysisKind.CrossSection),
                        StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// <b>Owner report, 2026-09-11: "why does it think it needs an extra 75 points?"</b> It did not.
    /// The far field posts its own progress row with its own denominator — one PATTERN per solved
    /// point, no new frequencies — and it sat under a sweep row reading "75 point(s) solved", so the
    /// two 75s read as 150 points. The resonance search, the only block that adds a frequency at
    /// all, had not started.
    ///
    /// <para>The blocks are now NAMED before they run, in the order they run. Short clauses, and no
    /// duration in any of them — a full-wave point's cost belongs to the machine.</para>
    /// </summary>
    [Fact]
    public void RunStartText_NamesTheBlocksThatFollowTheSweep_AndQuotesNoDuration()
    {
        var setup = new EmSetup
        {
            Name = "patch", AdaptiveSampling = true,
            RadiationPattern = true, ResonanceSearch = true,
        };

        string t = ViewModels.WorkspaceViewModel.EmRunStartText(setup, 81, EmAnalysisKind.Planar);

        // The far field solves nothing, and that is the sentence the report was missing.
        Assert.Contains("far field", t, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("per SOLVED point", t, StringComparison.Ordinal);
        Assert.Contains("no new frequencies", t, StringComparison.OrdinalIgnoreCase);

        // The search is the ONLY block that adds frequencies, and its cap is named up front so its
        // own counter cannot be read as unbounded.
        Assert.Contains("resonance search", t, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("only block that adds frequencies", t, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(PlanarResonanceSettings.Default.MaxAddedPoints.ToString(),
                        t, StringComparison.Ordinal);

        // No duration, in any spelling. The machine decides that, not us.
        foreach (string banned in new[] { " s ", "second", "minute", "hour", "~" })
            Assert.DoesNotContain(banned, t, StringComparison.OrdinalIgnoreCase);

        // Both blocks are off by default, and a setup with neither says nothing about either.
        string bare = ViewModels.WorkspaceViewModel.EmRunStartText(
            new EmSetup { Name = "x", AdaptiveSampling = true }, 81, EmAnalysisKind.Planar);
        Assert.DoesNotContain("far field", bare, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("resonance search", bare, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The one combination the panel can express and the engine declines: the search seeds itself
    /// from the interpolant adaptive sampling builds. The engine already warns; the start line says
    /// it BEFORE the run rather than after, because that is when it can still be acted on.
    /// </summary>
    [Fact]
    public void RunStartText_SaysTheSearchIsOffWhenAdaptiveIsOff()
    {
        var setup = new EmSetup { Name = "x", AdaptiveSampling = false, ResonanceSearch = true };
        string t = ViewModels.WorkspaceViewModel.EmRunStartText(setup, 81, EmAnalysisKind.Planar);

        Assert.Contains("resonance search is off", t, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("needs adaptive", t, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Owner report, 2026-08-29: the started line hedged with "will be used if the full-wave analysis
    /// is chosen" on a run that was already under way. The kernel is RESOLVED by the time the line is
    /// posted, so the line states an outcome — and where that outcome contradicts the checkbox, it
    /// gives the reason in the same sentence.
    /// </summary>
    [Fact]
    public void RunStartText_NeverHedges_AndSaysWhyWhenItContradictsTheCheckbox()
    {
        var auto = new EmSetup { Name = "x", AnalysisKind = EmAnalysisKind.Auto, AdaptiveSampling = true };

        string planar = ViewModels.WorkspaceViewModel.EmRunStartText(auto, 101, EmAnalysisKind.Planar);
        Assert.Contains("is on", planar, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("if the full-wave analysis is chosen", planar, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("will be used if", planar, StringComparison.OrdinalIgnoreCase);

        // Ticked, but the registry chose kernel A: say so, say every point is solved, and say why.
        string cross = ViewModels.WorkspaceViewModel.EmRunStartText(auto, 101, EmAnalysisKind.CrossSection);
        Assert.Contains("is on", cross, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("full-wave analysis only", cross, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("cross-section", cross, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("every point is solved", cross, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("if the full-wave analysis is chosen", cross, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Designer feedback round 11 — a Palace run was told it was "the cross-section analysis": the panel's kernel is a
    /// planar setup's. A 3D setup says what its own solver does with the sweep, whatever the planar box says.</summary>
    [Fact]
    public void RunStartText_ForA3DSetup_SaysWhatItsSolverDoes()
    {
        var palace = new EmSetup { Name = "Launch Palace", AdaptiveSampling = true, Solver3D = Em3dSolverId.Palace,
                                   Palace = new CemPalace { Quality = PalaceQuality.Draft } };
        string t = ViewModels.WorkspaceViewModel.EmRunStartText(palace, 5, EmAnalysisKind.CrossSection);
        Assert.DoesNotContain("cross-section", t, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Palace builds the sweep adaptively (tolerance 0.001, the Draft preset's)", t, StringComparison.Ordinal);
        palace.Solver3D = Em3dSolverId.OpenEms;
        Assert.Contains("openEMS runs once in the time domain",
                        ViewModels.WorkspaceViewModel.EmRunStartText(palace, 5, EmAnalysisKind.CrossSection), StringComparison.Ordinal);
    }
}
