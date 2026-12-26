using System;
using System.Collections.Generic;
using CircuitRF.Ui.Diagnostics.Fixtures;

namespace CircuitRF.Ui.Diagnostics;

/// <summary>
/// Every user-doc figure that is a capture of the live interface, one row each.
///
/// <para>The shape is deliberately the same as <see cref="SymbolArtworkGenerator.Catalog"/>, because
/// that is the property which has kept the symbol generator alive for a year: <b>adding a figure is
/// one row</b>, and there is nowhere else to remember to touch.</para>
///
/// <para><b><see cref="Row.Id"/> is a contract.</b> It is the file stem AND the
/// <c>{{ui: …}}</c> key a documentation page cites. Renaming one breaks a page — and breaks it
/// loudly, because an unresolvable placeholder fails generation.</para>
///
/// <para><b>Every row states an explicit capture size.</b> There is no natural-size fallback: a
/// control captured on its own has no size of its own, and an unsized capture is an empty one.</para>
/// </summary>
public static class FigureCatalog
{
    /// <summary>One figure.</summary>
    /// <param name="Id">File stem and placeholder key.</param>
    /// <param name="Build">Puts the interface into the state worth photographing.</param>
    /// <param name="Width">Capture width, in device-independent pixels. Excludes any window frame.</param>
    /// <param name="Height">Capture height. Excludes any window frame.</param>
    /// <param name="Chrome">A synthetic window frame, or null for a bare panel.</param>
    /// <param name="Caption">The figure caption written under the picture.</param>
    /// <param name="MustContainPopup">
    /// True when this figure declares a popup. Generation fails if the popup contributed nothing —
    /// "the menu silently did not render" is otherwise indistinguishable from "the menu is closed".
    /// </param>
    /// <param name="Static">
    /// <b>Committed, and NOT rebuilt by an ordinary regeneration.</b> For the one kind of figure this
    /// factory's premise does not cover: a picture whose content is not a function of the interface
    /// alone, but of a simulation nobody should be made to re-run. The antenna pattern figures are
    /// that — a radiation pattern is a post-process of solved currents, and the sweep behind them is
    /// 45.7 s optimised and 5 min 11 s unoptimised for an answer that does not change (owner,
    /// 2026-09-12: keep the picture, not the dataset).
    ///
    /// <para>The <see cref="Build"/> is still here and still correct, so the figure remains
    /// reproducible rather than orphaned — <c>--rebuild-static</c> runs it, and the fixture says what
    /// it needs. Everything else about the row is unchanged: the caption is still the catalog's, the
    /// placeholder still resolves through it, and <c>DocsFactoryTests</c> still requires both
    /// variants to exist and to carry ink. What changes is only who wrote the file and when.</para>
    /// </param>
    public readonly record struct Row(
        string Id,
        Func<FigureScene> Build,
        int Width,
        int Height,
        WindowFrame? Chrome,
        string Caption,
        bool MustContainPopup = false,
        bool Static = false);

    public static readonly IReadOnlyList<Row> Catalog =
    [
        // ── The workspace: the window everything else in this catalog lives inside ──
        // 1400x900 rather than the shell's own 1200x800 default: the six panels are all real, and
        // at 1200 the document column is narrower than the schematic in it.

        new("workspace-overview", DocWorkspaceFixtures.Overview, 1400, 900,
            WindowFrame.Titled("Amplifier Design — circuitRF"),
            "The workspace window: a schematic open in the document area, the Project, Properties, "
          + "Library and Messages panels around it, and a layout waiting in the second tab."),

        new("workspace-regions", DocWorkspaceFixtures.Regions, 1400, 900,
            WindowFrame.Titled("Amplifier Design — circuitRF"),
            "The same window with each region numbered."),

        // A CROP of the same window rather than a panel of its own (see FigureCrop): the thing being
        // photographed is 11 px wide, and in workspace-overview above it is four pixels of orange a
        // reader cannot find. No chrome — it is the inside of a window, not a window.
        new("editable-reference-tab", DocWorkspaceFixtures.EditableReferenceTab, 460, 46, null,
            "Two open documents, one of them opened out of a workspace this one references with "
          + "editing allowed. The pencil beside its name says that saving it writes into that other "
          + "project. A tab with no pencil is an ordinary document of this workspace."),

        new("schematic-editor", DocFixtures.SchematicEditor, 1100, 700,
            WindowFrame.Titled("circuitRF — FET S-Parameters"),
            "The schematic editor with the shipped FET S-parameter test bench open."),

        new("schematic-context-menu", DocFixtures.SchematicContextMenu, 1100, 700,
            WindowFrame.Titled("circuitRF — FET S-Parameters"),
            "Right-clicking a component opens its context menu.",
            MustContainPopup: true),

        new("library-palette", DocSchematicFixtures.LibraryPalette, 280, 620, null,
            "The Library Palette on the All category: every built-in component, four tiles to a row "
          + "at the width the default dock layout gives the left column."),

        // 520x386 and 520x616 are the two dialogs' OWN declared sizes less the synthetic title bar
        // (SetupAnalysesDialog is 520x420; AnalysisEditorDialog is 520 wide and sizes to content up
        // to MaxHeight 650). A capture at any other size shows a dialog no reader's build opens.
        new("analyses-setup", DocSchematicFixtures.SetupAnalyses, 520, 386,
            WindowFrame.Titled("Setup Analyses"),
            "Simulate > Setup Analyses on a test bench carrying two analyses: a DC operating point "
          + "and a harmonic-balance run wrapped in a Pin drive sweep."),

        new("analysis-editor-hb", DocSchematicFixtures.HbAnalysisEditor, 520, 616,
            WindowFrame.Titled("Edit Analysis"),
            "The analysis editor on that harmonic-balance analysis: the type, the tone, the harmonic "
          + "order, and the parametric sweep that wraps it. The dialog sizes to its content up to "
          + "650 px and scrolls past that, which is why the sweep rows run off the bottom."),

        // The DPD analysis editor on the shipped DPD examples, one tab each (the dialog is 520 wide).
        new("dpd-editor-setup", DocDpdFixtures.Setup, 520, 700,
            WindowFrame.Titled("Edit Analysis"),
            "A DPD analysis on the DPD_NR20 bench, Setup tab: the envelope analysis it runs, the output probe, the drive and the CFR."),

        new("dpd-editor-bands", DocDpdFixtures.Bands, 520, 700,
            WindowFrame.Titled("Edit Analysis"),
            "The Bands tab on the DPD_2C400 bench: two NR 20 MHz carriers 400 MHz apart, one DPD per carrier."),

        new("dpd-editor-advanced", DocDpdFixtures.Advanced, 520, 712,
            WindowFrame.Titled("Edit Analysis"),
            "The Advanced tab: the learning step and stop rules, the solver, how the drive is found, RF points and the model sweep."),

        // The panel form of the same view the Setup Analyses dialog hosts, carrying one row of every
        // type. Sized to the dock column an Analyses panel actually gets, not to a dialog.
        new("analyses-all-types", DocSchematicFixtures.AllAnalysisTypes, 430, 330, null,
            "The Analyses panel with one of every analysis type on the shipped loadpull bench: a DC "
          + "operating point, an S-parameter sweep, a harmonic-balance run, the Pin sweep that wraps "
          + "it, a loadpull over a termination grid, and a loadpull pursuit."),

        // ── The figures a reader is meant to REBUILD ──────────────────────────────
        // Square, and all the same square, so a schematic and the plot it produces read as one
        // instruction when they are shown side by side.

        // Smaller than the worked-example square on purpose: the same slide box then scales it up,
        // which is the only lever a figure has on how big its content lands in a deck.
        new("inline-value-editor", DocExampleFixtures.InlineValueEditor, 460, 460,
            WindowFrame.Titled("circuitRF - Schematic"),
            "Double-clicking a value label edits it in place: a 50 ohm resistor with the inline "
          + "editor open on R."),

        new("example-dc-schematic", DocExampleFixtures.DcExampleSchematic,
            DocExampleFixtures.Square, DocExampleFixtures.Square,
            WindowFrame.Titled("circuitRF - Example_DC_Ohms_Law"),
            "The New User's Guide's first worked example: 10 V across 100 ohms, with a DC analysis."),

        new("example-sparam-schematic", DocExampleFixtures.SParamExampleSchematic,
            DocExampleFixtures.Square, DocExampleFixtures.Square,
            WindowFrame.Titled("circuitRF - Example_SParam_LC"),
            "The second worked example: a series 2 nH and a shunt 0.8 pF between two 50 ohm Terms."),

        new("example-sparam-plot", DocExampleFixtures.SParamExamplePlot,
            DocExampleFixtures.Square, DocExampleFixtures.Square,
            WindowFrame.Titled("circuitRF - Data Display"),
            "What that schematic produces: S(2,1) in dB against frequency, 1-5 GHz."),

        // Port is deliberately absent: it has no symbol. It is the abstract idea a Pin realises
        // inside a cell and a Term realises on a test bench, and the prose beside this says so.
        new("pin-and-term", DocExampleFixtures.PinAndTerm, 700, 300, null,
            "The two symbols that realise a port: Pin, a cell's connectivity-only interface "
          + "terminal, and Term, a numbered S-parameter port termination."),

        // ── Checking ──────────────────────────────────────────────────────────────

        new("drc-violations", DocVerifyFixtures.DrcViolations, 1100, 620, null,
            "A design-rule check on the MMIC starter process: a 2 um neck breaking minimum width and "
          + "a 2 um gap breaking minimum spacing, listed in the DRC panel and marked on the artwork."),

        new("export-compile-netlist", DocExportFixtures.ExportCompileNetlist, 940, 1310,
            WindowFrame.Titled("Export to Library"),
            "Export to Library with Compile netlist ticked: the cell's R, C, sub-cell inductor and ComposedFET are compiled "
          + "into one module, its S-parameter file stays outside in the wrapper, and the proof's default bias points are "
          + "listed under the bias field."),

        new("manage-pdks", DocVerifyFixtures.ManagePdks, 720, 440,
            WindowFrame.Titled("Manage Libraries"),
            "Manage Libraries: the workspace's kit and vendor-library references, what each one resolved to, how many parts "
          + "it loaded, and the Add / Remove / Reveal / Validate actions."),

        new("pdk-import-report", DocVerifyFixtures.PdkImportReport, 660, 460,
            WindowFrame.Titled("Import PDK - AcmeRF GaAs-150"),
            "The report an import writes: what was read, what it holds, and the notes that go with "
          + "it. The kit is invented - real kits are licensed and none is in this repository - but "
          + "the report and the dialog rendering it are the application's own."),

        new("gdsfactory-trust", DocGdsfactoryFixtures.TrustPrompt, 470, 285,
            WindowFrame.Titled("Generated Artwork"),
            "The consent prompt for a gdsfactory kit: the package, its version, where it is installed and the "
          + "interpreter that would run it. Nothing of the kit runs until it is allowed. The kit is invented."),

        new("gdsfactory-import-report", DocGdsfactoryFixtures.ImportReport, 600, 640,
            WindowFrame.Titled("Import PDK - acmerf-gf 0.4.1"),
            "The report a gdsfactory kit's import ends with: the cells it offers, those it does not and why, "
          + "and the offer to build the kit's technology. The kit is invented; the report is the application's own."),

        new("symbol-editor", DocFixtures.SymbolEditor, 1100, 700,
            WindowFrame.Titled("circuitRF — Symbol editor"),
            "The symbol editor, showing the SDD's variadic body and its pins."),

        new("layout-editor", DocLayoutFixtures.LayoutEditorWithArtwork, 1100, 700,
            WindowFrame.Titled("circuitRF - Layout editor"),
            "The layout editor: a microstrip run with a mitred bend, a crossing stub and a ground via."),

        new("flip-chip-side-view", DocLayoutFixtures.FlipChipSideView, 1100, 760,
            WindowFrame.Titled("circuitRF - Layout editor"),
            "The Flip Chip example's flipped die, from above and in the Side View: the die on its copper pillars, "
          + "their lands on the board, and the board's metal under them. The dashed line is the cut."),

        new("flip-chip-stack-side-view", DocLayoutFixtures.StackSideView, 1100, 760,
            WindowFrame.Titled("circuitRF - Layout editor"),
            "The same example's Stack: a die face down on a silicon interposer and another beside it, in a package on "
          + "solder balls, on a board."),

        // The Technology Editor's Stackup tab, on the shipped four-layer board technology.
        //
        // TALL ON PURPOSE, and the height is MEASURED, not chosen. A .ctech's stackup is a scrolling
        // list of cards under a drawing, and a capture at the height of a real docked window shows a
        // few of the nine entries with a scrollbar past them - which is the one thing a figure cannot
        // convey, because a reader cannot scroll a picture. So the height is the height at which the
        // whole tab fits with nothing clipped.
        //
        // 2224 = the title bar (34) + the boundary/Add/summary header (57) + the cross-section, which
        // is StackupScene's own intrinsic height at this pane's width (338) + the splitter (6) + the
        // filter row + all nine cards, ending at 2214 measured off the capture itself. It is NOT the
        // old 2080 nudged: the drawing is new above the cards and each conductor card lost the
        // ~52 px R-stk2-9 took out of its drawing-layer picker, and the two changes do not cancel.
        //
        // DocTechEditorFixtures sets the SPLIT through FigureScene.AfterLayout for the same reason -
        // at this height the interactive default would give the drawing ~1,800 px and leave eight
        // cards below the fold. See TechEditorView.ApplyStackupSplitForCapture.
        new("tech-editor-stackup", DocTechEditorFixtures.StackupTab, 980, 2224,
            WindowFrame.Titled("circuitRF - PCB 4-Layer FR-4 (62mil, 1/0.5oz)"),
            "The Technology Editor's Stackup tab on the shipped four-layer FR-4 technology. The "
          + "cross-section at the top is the primary surface: click a band to select it and land on "
          + "its fields below, double-click a value to edit it in place, drag to reorder a layer or "
          + "to move a via's span, right-click for the choices that are not typed numbers. The card "
          + "list under the splitter edits the same nine entries - four coppers, three dielectrics "
          + "and two vias that span different pairs of conductors - and the two always agree, "
          + "because they are two views of one stackup rather than two copies of it. The boundary "
          + "conditions and the three Add buttons are on the top row; the summary beneath them is "
          + "the stack height and what the stack is made of."),

        // The stackup in cross-section, drawn from the shipped MMIC technology rather than from a
        // hand-written list of bands — so the picture cannot outlive the thing it is a picture of.
        //
        // SIZE, R-stk8-7. Both numbers are the SCENE's, not a frame chosen here. 960 is the width at
        // which no label group wraps (DocStackupFixtures.Width - the MMIC process needs 949.7 and is
        // the widest of the three); 396 is StackupScene.Height at that width, 388.7, rounded up.
        // Neither may be nudged: the fixture reports its own intrinsic height and a frame smaller
        // than it clips the bottom band silently.
        new("stackup-mmic", DocStackupFixtures.MmicCrossSection, 960, 396, null,
            "An MMIC stackup in cross-section: two signal metals over a GaAs substrate, a backside "
          + "ground plane, the thin-film capacitor module between the metals, and the three vias "
          + "that connect them. The heavy edge marks the ground-designated conductor - the negative "
          + "terminal of every port in an EM run; the capacitor dielectric is marked with the plate "
          + "it is patterned with, which is what keeps it out of runs that have no capacitor in "
          + "them. Every thickness is printed. Heights are relative WITHIN a kind and never across "
          + "kinds - a conductor against a conductor, a dielectric against a dielectric - and this "
          + "process's dielectrics span 0.2 um to 100 um, which is too wide to draw even on its "
          + "own, so they are compressed while staying in order."),

        // TFR-V — a film level between two metals. 460 is StackupScene.Height at 960 for its ten bands and three vias, rounded up.
        new("stackup-si-tfr", DocStackupFixtures.SiTfrCrossSection, 960, 460, null,
            "A silicon back-end in cross-section: three aluminium metals in oxide over a silicon "
          + "substrate, and a film level between Metal1 and Metal2 holding two resistive films. The "
          + "film fills its band, which has no metal. The contact via lands on it from Metal2, and "
          + "Via12 passes its height without touching it."),

        // MIM-7 — the capacitor module on its own, for the chapter's MIM section. A WINDOW on the
        // figure above, from the same real Technology object, because seven bands at reading size
        // make the 0.2 um film and its tie the two least legible things in the picture.
        // 288 is the scene's own height at 960 (about 256) plus the footer line under it - see
        // stackup-mmic above for why neither number is a frame chosen here.
        new("stackup-mim", DocStackupFixtures.MimModuleCrossSection, 960, 288, null,
            "The thin-film capacitor module in cross-section: the plate metal, the capacitor "
          + "dielectric under it - marked with the plate it is patterned with, which is what keeps "
          + "it out of runs that analyse no plate - and the plate via up to the routing metal. It "
          + "is a WINDOW on the figure above, so it states no boundary conditions: a slice of a "
          + "sandwich has none of its own. Every thickness is printed; heights are relative within "
          + "a kind and never across kinds."),

        // The two port types, drawn by the real renderer on real MKLOPF artwork. Landscape and the
        // same size as each other on purpose: they are read as a PAIR — the whole point is that the
        // two marks are not each other, and a reader can only see that if nothing else differs.
        new("ports-edge", DocLayoutFixtures.EdgePortsOnATaper, 562, 422, null,
            "Edge ports at both ends of a Klopfenstein taper: the bar across each end face is where "
          + "current crosses into the structure, and the arrow is which way it flows in."),

        new("ports-internal-gap", DocLayoutFixtures.InternalGapPortOnATaper, 882, 302, null,
            "A 50 ohm line with edge ports at both ends and an internal delta-gap port in the "
          + "middle - where a series component would go. The gap's mark is two bracketed bars facing "
          + "each other across a break in the metal, with the arrow running through the break: a cut "
          + "in the conductor, not a boundary of it."),

        // How an EM result with an internal gap port is actually used. Photographed rather than
        // described because the connection LOOKS like a shunt element and is not one.
        new("em-series-gap-cosim", DocExampleFixtures.EmSeriesGapCoSimulation, 720, 480,
            WindowFrame.Titled("circuitRF - Example_EM_SeriesGap"),
            "The EM result used in a schematic: the .s3p's ports 1 and 2 are the line's ends, and "
          + "the series capacitor sits on port 3 - the gap - where it acts in series in the metal."),

        new("ports-internal", DocLayoutFixtures.InternalPortOnALine, 882, 302, null,
            "The same 50 ohm line with an internal port at its centre - where a component that "
          + "returns to ground would attach. Its mark is a ring round the point with a ground "
          + "symbol on it: the port's other terminal is the ground plane, so its current leaves the "
          + "metal downward rather than crossing a plane in the layout, and the mark claims no "
          + "direction in the plane. A via is drawn here too, which the port then drives; without "
          + "one the solver builds that path itself."),

        new("ports-gap-mesh-width", DocLayoutFixtures.InternalGapPortAtMeshWidth, 882, 302, null,
            "The same gap once the mesh has been computed: the break is drawn at the width the solve "
          + "will actually use - the two mesh cells either side of the cut - so it can be read "
          + "against the gridlines under it. Without a mesh it reverts to a fixed legible width."),

        // ── Application note AN-01 ────────────────────────────────────────────────────────────
        //
        // The pair the note is about, drawn as it is SIMULATED. It was once drawn twice - once with
        // all four ports and once with two - because the note argued from the difference between
        // them; the rewrite of 2026-09-13 dropped that argument, and a figure of a coupled pair with
        // ports on only one of its lines is a trap for a designer scrolling past a page titled "put
        // a port on every end" (owner). Deleted rather than left unreferenced: an Id in this catalog
        // IS the placeholder key a page cites, and a row nothing cites rots quietly.
        // brief-sdl-4: Update Layout from Schematic on a layout arranged by hand (scenario E1).
        new("update-layout-keeps-arrangement", DocLayoutFixtures.UpdateLayoutKeepsHandArrangement, 882, 422, null,
            "Left: three lines placed by Update Layout, the second and third turned by hand into a U. Right: the same "
          + "layout after the second line is made 1 mm longer in the schematic and Update Layout is run again - the U "
          + "keeps its shape, and the third line moves 1 mm along the second line's axis so the copper stays joined."),

        new("an01-coupled-pair-4port", DocLayoutFixtures.CoupledPairFourPorts, 882, 192, null,
            "Two parallel microstrips with an edge port on each end of each line - 254 um wide, "
          + "3.83 mm long, 246 um apart. All four ports are present, so both lines are driven and "
          + "both are terminated in 50 ohms."),

        new("an01-coupled-pair-isolated-feeds", DocLayoutFixtures.CoupledPairIsolatedFeeds, 882, 468, null,
            "The same coupled section with 4 mm of line at each port and the other conductor held "
          + "6 mm away there - 6.38 substrate heights, against the 5 a neighbour carrying a port of "
          + "its own needs. Where the two ports of a plane cannot be calibrated together, this is "
          + "what gives each of them the isolated uniform feed the standard assumes."),

        new("an01-coupled-pair-coarse-mesh", DocLayoutFixtures.CoupledPairCoarseMesh, 882, 192, null,
            "The same pair meshed at cells per wavelength 5 with cells across 2, well below the 20 "
          + "and 4 the mesh opens at. The longest cell is 40 % of the line."),

        // AN-01's RESULT figures. Static, because a full-wave sweep is not free and the answer does
        // not change between regenerations - see DocCoupledLineFixtures for the arrangement, which
        // is the antenna patterns' one.
        new("an01-coupled-pair-return-loss", DocCoupledLineFixtures.ReturnLoss, 820, 520,
            WindowFrame.Titled("circuitRF - Data Display"),
            "Return loss at both ends of the driven line, 1-7 GHz. S(1,1) and S(2,2) are the two "
          + "ends of one uniform 254 um conductor, so they lie on top of each other; a run in which "
          + "they separate has an asymmetry the geometry does not.",
            Static: true),

        new("an01-coupled-pair-through-coupled", DocCoupledLineFixtures.ThroughAndCoupled, 820, 520,
            WindowFrame.Titled("circuitRF - Data Display"),
            "Through and coupled on the same axes. S(2,1) is the far end of the driven line; S(3,1) "
          + "is the near end of its neighbour - the backward-coupled port, and the number a "
          + "coupled-line design is usually about.",
            Static: true),

        // ── The MoM chapter's conformal-boundary-cell section ────────────────────────────────────
        //
        // ONE row, not two, because the figure IS the comparison: two canvases in one picture, so a
        // reader cannot be looking at one of them under a caption about the other. The size is two
        // 430x330 panels plus the gap, their headings, and a little slack.
        new("mom-conformal-vs-staircase", DocConformalMeshFixtures.StaircaseVersusConformal,
            900, 372, null,
            "The same Klopfenstein taper meshed twice, differing in one setting. Left, staircase: a "
          + "cell is either in the metal or out of it, so the curved flank is approximated by whole "
          + "cells and the meshed outline is not the drawn one. Right, conformal: the boundary cells "
          + "are cut to follow the metal, and the meshed shape IS the drawn shape. The mesh is "
          + "coarser than the shipping default and edge refinement is off, so that the boundary "
          + "treatment is the only thing there is to see."),

        // ── The MoM chapter's worked example: a 50 ohm line with a right-angle bend ──────────────
        //
        // Five pictures of the DESIGN, in the order the page's own steps build it, and three of the
        // RESULT. The artwork is built by DocMomBendFixtures rather than read out of testdata/ -
        // that file's own note says why this page is the exception to the rule the antenna page
        // states. The frame is 560x620 on square artwork so the fit stays WIDTH-bound, which is the
        // regime DocLayoutFixtures.Framed is reliable in.

        new("mom-bend-layout", DocMomBendFixtures.Layout, 560, 620, null,
            "Step 1: two rectangles on Top Copper, 400 mil by 114 mil and 114 mil by 400 mil, "
          + "overlapping in the corner square that makes them one conductor. The square is left "
          + "unmitred deliberately - the bend is what the exercise measures."),

        // 264 is the scene's own height at 960 (259.8) - see stackup-mmic for why.
        new("mom-bend-stackup", DocStackupFixtures.PcbCrossSection, 960, 264, null,
            "Step 2: the stackup the PCB starter technology hands you, drawn in cross-section - the "
          + "same drawing the Technology Editor's Stackup tab puts above its cards. The FR-4 core "
          + "between the two coppers, the bottom one designated the ground reference (the heavy "
          + "blue edge), and the plated through-hole spanning them - drawn with its bore, because "
          + "it is a barrel and not a rod. Thicknesses are in the technology's OWN display unit, "
          + "which on this board is mil: 62.99 mil is the 1.6 mm the walkthrough quotes and 1.378 "
          + "mil is 1 oz copper. Heights are relative within a kind and never across kinds."),

        new("mom-bend-ports", DocMomBendFixtures.Ports, 560, 620, null,
            "Step 3: an edge port at the centre of each end face, with the bar marking where "
          + "current crosses into the structure and the arrow saying which way it flows in. A label "
          + "at a corner is equally close to two edges and is refused by name rather than guessed."),

        new("mom-bend-mesh-settings", DocMomBendFixtures.MeshSettings, 600, 560, null,
            "Step 4: the mesh settings, on their defaults, cropped out of the EM Setup panel. Under "
          + "them is the engine's own report - the unknown count, the cell count, the largest cell "
          + "and what set it, what the ports return through, and what the edge mesh cost - which is "
          + "what the Mesh button produces without solving anything."),

        new("mom-bend-mesh", DocMomBendFixtures.Mesh, 560, 620, null,
            "The same defaults, drawn: the tensor grid over the metal, with the edge mesh's graded "
          + "cells along every conductor edge and the wavelength pitch in the interior. Current "
          + "density has a 1/sqrt(d) singularity at an edge, and this is what resolving it costs."),

        // The three RESULT figures. Static, because a de-embedded full-wave sweep is not free and
        // the answer does not change between regenerations - the arrangement AN-01's own plots and
        // the antenna patterns use.
        new("mom-bend-smith", DocMomBendFixtures.SmithS11, 760, 620,
            WindowFrame.Titled("circuitRF - Data Display"),
            "Step 6: S(1,1) of the solved bend on its own Smith chart, 1-10 GHz. The locus leaves "
          + "the centre and runs clockwise below the real axis, which is what an unmitred corner's "
          + "excess shunt capacitance looks like when it is not yet a number.",
            Static: true),

        new("mom-bend-mag-phase", DocMomBendFixtures.MagnitudeAndPhase, 880, 560,
            WindowFrame.Titled("circuitRF - Data Display"),
            "The same run against frequency: |S(1,1)| and |S(2,1)| in dB on the left axis, and "
          + "their phases in degrees - dashed - on the right. Two quantities whose ranges have "
          + "nothing to do with each other share a plot only because the trace card can move one of "
          + "them to the right-hand axis.",
            Static: true),

        new("mom-bend-em-vs-circuit", DocMomBendFixtures.EmVersusCircuit, 880, 560,
            WindowFrame.Titled("circuitRF - Data Display"),
            "Step 7: the same S(1,1), solved and modelled. The solid traces are the EM run; the "
          + "dashed ones are MLIN-MBEND-MLIN with the same width, the same 286 mil arms and the "
          + "same substrate, picked per trace through the trace card's own Source combo. Magnitude "
          + "on the left, phase on the right.",
            Static: true),

        new("layout-rulers", DocLayoutFixtures.LayoutRulers, 1100, 700,
            WindowFrame.Titled("circuitRF - Layout editor"),
            "Three ruler annotations on the same artwork: a trace width, a free-angle clearance "
          + "carrying a caption and its dx/dy components, and a Scaled-text ruler across the whole "
          + "run. A ruler is not geometry and never reaches a manufacturing file."),

        new("snap-glyphs", DocLayoutFixtures.SnapGlyphs, 1010, 190, null,
            "The six geometry-snap glyphs, each drawn by the editor's own renderer from a real query."),

        // 1000x586 is LayerMappingDialog's declared 1000x620 less the synthetic title bar, as
        // analyses-setup derives its size. A six-copper set in a workspace whose default technology
        // is six-layer, so the Technology row opens on that technology (D3).
        new("gerber-import-technology", DocGerberFixtures.GerberImportTechnology, 1000, 586,
            WindowFrame.Titled("Import Gerber — Layer Mapping"),
            "Import Gerber's Layer Mapping dialog for a six-copper set. The Technology row opens on the "
          + "workspace's six-layer technology, and every file is matched to one of its layers by name. "
          + "The layout will use that technology, and no technology is written."),

        new("gerber-import-technology-choices", DocGerberFixtures.GerberImportTechnologyChoices, 1000, 586,
            WindowFrame.Titled("Import Gerber — Layer Mapping"),
            "The Technology choices: a new technology from the files, every technology in the workspace, "
          + "and the built-in ones, which are copied into tech/ when chosen. A technology whose copper "
          + "count differs from the set's is listed but cannot be chosen.",
            MustContainPopup: true),

        // ── AN-02: a Gerber set imported, and turned into a schematic ───────────────────────────────
        // On a copy of the shipped Artwork to Schematic example, run for real (DocAppNoteGerberFixtures). The scope
        // and drill prompts size to their content, so their heights are MEASURED off a tall capture (the last row of
        // ink plus the dialog's 16 px bottom margin), as the Tuning panel's is; the mapping dialog is its declared
        // 1000x620 less the title bar, as gerber-import-technology is; a window figure is 1100x700.

        new("an02-scope-prompt", DocAppNoteGerberFixtures.ScopePrompt, 540, 162,
            WindowFrame.Titled("Import Gerber — One File, or the Folder?"),
            "Board.GTL picked on its own. The question says what the folder holds besides it, counted by "
          + "content, and Whole Folder is the default."),

        new("an02-layer-mapping", DocAppNoteGerberFixtures.LayerMapping, 1000, 586,
            WindowFrame.Titled("Import Gerber — Layer Mapping"),
            "The Layer Mapping dialog for the example's set. The workspace technology has two conductors, as "
          + "the set has two copper files, so the Technology row opens on it, and every file is matched to "
          + "one of its layers by name."),

        new("an02-layer-mapping-unidentified", DocAppNoteGerberFixtures.UnidentifiedLayerChoices, 1000, 586,
            WindowFrame.Titled("Import Gerber — Layer Mapping"),
            "A made-up set with one file nothing identifies. Its row asks where it goes in the stackup: "
          + "artwork, or copper at a position in the copper order.",
            MustContainPopup: true),

        new("an02-drill-format", DocAppNoteGerberFixtures.DrillFormat, 520, 470,
            WindowFrame.Titled("Import Gerber — Drill Format"),
            "The drill-format prompt on a made-up drill file that states neither its units nor its zero "
          + "suppression: the inference, the evidence for it, and where the hits land against the artwork."),

        new("an02-import-summary", DocAppNoteGerberFixtures.ImportSummary, 1100, 650, null,
            "The Messages panel after the example's set is imported with New technology from the files: the "
          + "result on the first row, and the import's summary under it."),

        new("an02-imported-layout", DocAppNoteGerberFixtures.ImportedLayout, 1100, 700,
            WindowFrame.Titled("circuitRF - Board_2"),
            "The imported board in the layout editor, every layer shown: the bottom ground plane, the top "
          + "copper, the solder mask openings and the via."),

        new("an02-imported-copper", DocAppNoteGerberFixtures.ImportedCopper, 1100, 700,
            WindowFrame.Titled("circuitRF - Board_2"),
            "The same board with only the top copper shown, zoomed on the bend, the tee and its open stub. The "
          + "line arrives as one polygon per stretch of copper, overlapping where the stretches meet."),

        new("an02-stackup-guessed", DocAppNoteGerberFixtures.StackupGuessed, 980, 1200,
            WindowFrame.Titled("circuitRF - Board_2"),
            "The Stackup tab of the technology the import wrote. The two conductors and their order come "
          + "from the files; the copper thickness, the 1.778 mm FR-4 core, its permittivity and its loss "
          + "tangent are the import's guess."),

        new("an02-stackup-corrected", DocAppNoteGerberFixtures.StackupCorrected, 960, 264, null,
            "The example's Board.ctech in cross-section: the same import, with the fabricator's 254 um core "
          + "and its permittivity of 3.66 typed in."),

        new("an02-parts-row-selected", DocAppNoteGerberFixtures.PartsRowSelected, 1100, 700,
            WindowFrame.Titled("circuitRF - Board"),
            "L1's row selected in Create Schematic from Artwork's parts table: its pads are marked on the "
          + "layout, between the line and the via to ground."),

        new("an02-recognised-schematic", DocAppNoteGerberFixtures.RecognisedSchematic, 1100, 700,
            WindowFrame.Titled("circuitRF - Board_model"),
            "Board_model as Create writes it: the lines, the bend and the tee read off the copper, the three "
          + "parts, the via to ground, and a port where the line leaves each edge of the board."),

        new("an02-show-in-artwork", DocAppNoteGerberFixtures.ShowInArtwork, 1100, 700,
            WindowFrame.Titled("circuitRF - Board"),
            "Show in Artwork on the open stub's line in Board_model: the copper it was read from is marked on "
          + "the layout."),

        new("an02-tuning-l1", DocAppNoteGerberFixtures.TuningL1, 430, 88, null,
            "The Tuning panel on Board_model with L1_L's minimum lowered to 1 nH and the value at 8.2 nH."),

        new("an02-s11", DocAppNoteGerberFixtures.S11, 820, 520,
            WindowFrame.Titled("circuitRF - Data Display"),
            "S11 of Board_model with L1 at its 1 uH starting value, of Board_model with L1 tuned to 8.2 nH, "
          + "and of Board design (dashed), the schematic the board was drawn from."),

        // ── The land patterns the case table generates ────────────────────────────
        // Both are one layout view rather than a row of canvases, so the four sizes share a scale —
        // see DocFootprintFixtures for why that is the whole point of the first one.

        new("footprint-case-sizes", DocFootprintFixtures.CaseSizes, 704, 146, null,
            "Four generated land patterns at the nominal density, all at one scale: 0402, 0805, "
          + "1206 and the 3216-18 moulded tantalum. Copper lands, their soldermask openings, the "
          + "two silkscreen lines and the courtyard rectangle, on the shipped 2-layer PCB "
          + "technology."),

        new("footprint-densities", DocFootprintFixtures.Densities, 482, 132, null,
            "One case, 0805, at the three IPC-7351B density levels. The part is the same in all "
          + "three; what the level sets is how far the land reaches past it — 0.55 mm of toe at M, "
          + "0.35 mm at N and 0.15 mm at L."),

        new("data-display", DocFixtures.DataDisplay, 820, 600,
            WindowFrame.Titled("circuitRF — Data Display"),
            "The Data Display document."),

        new("em-setup-editor", DocFixtures.EmSetup, 640, 790,
            WindowFrame.Titled("EM Setup"),
            "The EM Setup editor: stackup, ports and the frequency sweep."),

        // brief-em3d-136 — a CROP to the Solver options group of a Palace setup (see FigureCrop): the Device row is
        // at the bottom of a panel far taller than any window. No chrome — it is the inside of a panel.
        new("em-setup-palace-device", DocFixtures.EmSetupPalaceDevice, 560, 190, null,
            "The Solver options group of a Palace setup: Cores, and under it Device, set to GPU. Both are settings "
          + "of this machine, not saved in the .cem."),

        // The same editor in a narrower, shorter window, for a slide.
        //
        // The width is NOT what was making it small: on a half-slide the fit is bound by HEIGHT on
        // every sensible width up to ~700, so trimming 640 to 520 bought nothing in scale and cost
        // enough room that the panel's own toolbar row began to overlap itself. The 790 -> 620 trim is
        // the part that pays — 1.26x the on-slide scale — and 560 is as narrow as the toolbar lays out
        // cleanly. Analysis, conductors, the frequency sweep and the ports are above the fold; the
        // mesh section is below it, which is what a short window of this panel genuinely looks like.
        new("em-setup-compact", DocFixtures.EmSetup, 560, 620,
            WindowFrame.Titled("EM Setup"),
            "The EM Setup editor at the width of a docked panel: analysis, conductors, the frequency "
          + "sweep and the ports, with the mesh section below the fold."),

        // ── ANT-12's example antenna, read out of testdata/antenna/ rather than rebuilt here ──────
        //
        // Three figures because the page asks three different things of the artwork: what the whole
        // board is, what the feed a reader has to copy looks like up close, and what the port setup is
        // in the panel that owns it. The sizes are the artwork's own aspect — the patch is 16.94 x
        // 13.30 mm inside a 40 x 40 mm pour, so a square-ish frame is what fits it without slack.
        new("antenna-patch-layout", DocAntennaFixtures.PatchLayout, 760, 660, null,
            "The shipped 5.8 GHz example: a 16.94 x 13.30 mm inset-fed patch on top copper, the "
          + "40 x 40 mm ground pour under it, and one edge port on the feed's end face. The pour is "
          + "drawn so the run can report how large the real plane is; the ANALYSIS still terminates on "
          + "a laterally infinite one."),

        new("antenna-patch-feed", DocAntennaFixtures.PatchFeed, 560, 380, null,
            "The port, close up: the bar across the 1.68 mm feed's end face is where current crosses "
          + "into the structure, and the arrow is which way it flows in. Everything outside that plane "
          + "is the port discontinuity, and the two-line calibration removes it."),

        new("antenna-patch-em-setup", DocAntennaFixtures.PatchEmSetup, 560, 1560,
            WindowFrame.Titled("EM Setup - patch-5p8GHz"),
            "The example's EM Setup, from the top down to the mesh: the kernel the registry chose and "
          + "why, the conductor level, the sweep with adaptive sampling and the resonance search on, "
          + "and the resolved port with its side, its reference plane and its impedance."),

        // A CROP of the same panel, for the reason FigureCrop exists: the control this page is about
        // is one checkbox near the bottom of a panel 2,000 px tall, and in the figure above it is
        // below the fold. No chrome - it is the inside of a panel, not a window.
        new("antenna-radiation-pattern", DocAntennaFixtures.RadiationPatternControl, 520, 150, null,
            "The one control that turns an ordinary planar run into an antenna run. Off by default, "
          + "because it is only meaningful on a radiator; it changes no s-parameter and no mesh cell, "
          + "and it disables itself with a reason when the pattern could not be computed."),

        // ── The example antenna, SOLVED ──────────────────────────────────────────
        // The only figures in this catalog that need a full-wave sweep behind them. They are all
        // three of ONE run of the shipped testdata/antenna/ example — see DocAntennaFixtures.ExampleResult,
        // which also records what that run costs and why the generator is built Release.

        new("antenna-pattern-cuts", DocAntennaFixtures.PatternCuts, 620, 640,
            WindowFrame.Titled("circuitRF - Data Display"),
            "The two principal-plane cuts of the 5.8 GHz example patch at 5.85 GHz, normalised so "
          + "the outer ring is this pattern's own peak and each ring is 10 dB down. The broader "
          + "trace is the E-plane (phi = 90/270 deg, the plane containing the current); the narrower "
          + "one is the H-plane (phi = 0/180 deg). Each is ONE whole-plane trace, which is why the "
          + "curve crosses broadside instead of stopping at it, and the bearings round the rim are "
          + "the Angles switch beside the dB-radial one.",
            Static: true),

        new("antenna-pattern-3d", DocAntennaFixtures.Pattern3D, 740, 500,
            WindowFrame.Titled("circuitRF - Data Display"),
            "The same pattern as a 3D surface, at the same frequency: radius and colour are both the "
          + "radiation intensity, here over a 20 dB range. The hemisphere is the whole of it - with a "
          + "laterally infinite ground plane the field below the plane is identically zero, so there "
          + "is no lower half to draw - and the shape is one broad lobe with no sidelobe and no null "
          + "anywhere but exact grazing. Drag to rotate; the named views put either principal plane "
          + "in the screen.",
            Static: true),

        new("antenna-efficiency-sweep", DocAntennaFixtures.EfficiencySweep, 800, 480,
            WindowFrame.Titled("circuitRF - Data Display"),
            "Radiation efficiency in decibels across the example's 5.3-6.3 GHz sweep: 55.0 % at the "
          + "bottom of the band, 69.1 % at its best, and 68.4 % at the 5.85 GHz the worked example "
          + "quotes. The two points off the 50 MHz grid are the resonances the resonance search "
          + "added, and the peak is at the upper one of them - the parallel resonance, not the "
          + "series resonance the feed is matched at.",
            Static: true),

        new("em-setup-loaded", DocLayoutFixtures.EmSetupWithLayout, 520, 1430,
            WindowFrame.Titled("EM Setup - bend"),
            "The same panel with a layout resolved: the kernel the registry chose and why, the "
          + "resolved ports, the mesh report and the technology's stackup."),

        // ── Settings, one figure per topic ────────────────────────────────────────
        // DocSettingsFixtures.Width x Height is the dialog's OWN declared size less the synthetic title
        // bar, so a reader is looking at the window their own build opens rather than a re-proportioned
        // one. The topic list is in every figure, with that figure's topic selected.

        new("settings-general", DocSettingsFixtures.General,
            DocSettingsFixtures.Width, DocSettingsFixtures.Height,
            WindowFrame.Titled("circuitRF Settings"),
            "Settings, General: what circuitRF does on launch, light or dark, how the Messages panel "
          + "stamps its lines, the units new things use, and how the 3D views open and steer. The topics "
          + "are listed on the left, under the search box. The ? beside Revert opens "
          + "this chapter."),

        new("settings-copy-export", DocSettingsFixtures.CopyExport,
            DocSettingsFixtures.Width, DocSettingsFixtures.Height,
            WindowFrame.Titled("circuitRF Settings"),
            "Settings, Copy / Image Export: the colours and background of a copied picture, what Copy Window "
          + "copies, and how a 3D view is drawn as a vector picture."),

        new("settings-layout", DocSettingsFixtures.Layout,
            DocSettingsFixtures.Width, DocSettingsFixtures.Height,
            WindowFrame.Titled("circuitRF Settings"),
            "Settings, Layout: how Update Layout from Schematic places parts, the size mode a new ruler "
          + "starts in, how a Gerber import turns painted fill and arcs into shapes, and the checks run before "
          + "artwork is exported."),

        new("settings-technology", DocSettingsFixtures.Technology,
            DocSettingsFixtures.Width, DocSettingsFixtures.Height,
            WindowFrame.Titled("circuitRF Settings"),
            "Settings, Technology: every technology File > New Workspace offers, what the selected "
          + "one is made of, and which one new workspaces open on. Your own .ctech files are added "
          + "here and are offered from then on; the ones circuitRF ships cannot be removed."),

        new("settings-vendor-libraries", DocSettingsFixtures.VendorLibraries,
            DocSettingsFixtures.Width, DocSettingsFixtures.Height,
            WindowFrame.Titled("circuitRF Settings"),
            "Settings, Vendor Libraries: the vendor part libraries you keep, and which of them File > New Workspace "
          + "references from the start. Empty until a library is added here or to a workspace."),

        new("settings-security", DocSettingsFixtures.Security,
            DocSettingsFixtures.Width, DocSettingsFixtures.Height,
            WindowFrame.Titled("circuitRF Settings"),
            "Settings, Security and Permissions: everything that decides what circuitRF is allowed "
          + "to run or to fetch - a kit's artwork scripts, a kit's device worker, automatic updates, "
          + "and the Verilog-A compiler. Each control carries its explanation as a tooltip."),

        new("settings-revision-control", DocSettingsFixtures.RevisionControl,
            DocSettingsFixtures.Width, DocSettingsFixtures.Height,
            WindowFrame.Titled("circuitRF Settings"),
            "Settings, Revision Control: which git circuitRF runs, who changes are attributed to, "
          + "whether a history is kept for your workspaces and for this one, how long restore points "
          + "are kept, and the two disk-space actions. Every control that reduces what is kept carries "
          + "its consequence in a sentence beside it."),

        new("settings-plugins", DocSettingsFixtures.Plugins,
            DocSettingsFixtures.Width, DocSettingsFixtures.Height,
            WindowFrame.Titled("circuitRF Settings"),
            "Settings, Plugins: the switch that allows plugins to run, a box to paste a GitHub or GitLab link, the three "
          + "ways to install, the installed plugins with their permission and update, and the vetted list."),

        new("settings-color-theme", DocSettingsFixtures.ColorTheme,
            DocSettingsFixtures.Width, DocSettingsFixtures.Height,
            WindowFrame.Titled("circuitRF Settings"),
            "Settings, Color Theme: every colour role the application paints with, edited one at a "
          + "time in RGBA or hex, separately for the light and the dark variant."),

        new("settings-wirebonds", DocSettingsFixtures.Wirebonds,
            DocSettingsFixtures.Width, DocSettingsFixtures.Height,
            WindowFrame.Titled("circuitRF Settings"),
            "Settings, Wirebond Defaults: the defaults a newly drawn wire is created with, and the built-in "
          + "assembly rule for how close two wires may pass."),

        new("settings-3d-em", DocSettingsFixtures.Em3dSolvers,
            DocSettingsFixtures.Width, DocSettingsFixtures.Height,
            WindowFrame.Titled("circuitRF Settings"),
            "Settings, Solvers: one row per program a 3D EM run can need - Palace, Gmsh and openEMS - "
          + "with a path to name it and a line saying what circuitRF found. Blank means search."),

        new("settings-remote", DocSettingsFixtures.Remote,
            DocSettingsFixtures.Width, 760,
            WindowFrame.Titled("circuitRF Settings"),
            "Settings, Remote: a remote host with its cores, memory, circuitRF and solvers, where each kind of work runs, the host's queue, and its configuration, "
          + "one of them set by its administrator."),

        // ── The 3D EM guide: one section through each cell of examples/3D EM/ ─────────────
        // Drawn by Em3dSectionRenderer from the example's own .cem, exactly as `render --section
        // xz@y=0um` draws it. The 3D VIEW's pictures are not here: they need a GPU and a window, so
        // the page names placeholders for them instead (brief-em3d-30 R-em3d30-2b).

        new("em3d-bond-wire-section", DocEm3dFixtures.BondWireSide, 960, 540, null,
            "The bond-wire cell cut along the wire: two gold pads on 100 um of alumina, the 1 mil "
          + "wire's loop between them, and a port sheet from each pad's outer edge down to the "
          + "ground. The box around it is the closed metal box the setup states."),

        new("em3d-via-section", DocEm3dFixtures.ViaSide, 960, 540, null,
            "The via cell cut along the lines: a microstrip on top, the via through a clearance in "
          + "the ground plane, and an inverted microstrip underneath leaving the other way. The "
          + "plane is the return for both lines, which is what the planar solver cannot state."),

        new("em3d-package-section", DocEm3dFixtures.PackageSide, 960, 540, null,
            "The package cell cut along its leads: a lead on each side, a bond wire from each lead "
          + "to a die pad, the alumina base, and the lid - the top face of the closed box - above "
          + "them."),

        // ── The 3D Editor chapter: the 3D Package example's drawn package (brief-em3d-52) ─────
        // Drawn by Em3dSectionRenderer from the example's own .c3d through its Driven setup, as
        // `render --iso` / `--section` draw it. The editor's own pane needs a GPU and is not here.

        new("em3d-package-3d-closed", DocEm3dFixtures.PackageClosed, 960, 600, null,
            "The 3D Package example's package, closed: a gold floor, four gold walls and a lid of a "
          + "lid alloy, 400 x 320 x 40 mil inside, drawn in the 3D editor. Through it, the leads and "
          + "the die."),

        new("em3d-package-3d-open", DocEm3dFixtures.PackageOpen, 960, 600, null,
            "The same package with the lid and two walls lifted off: the alumina base, the die-attach "
          + "pad on four vias, the MMIC die placed from its layout, a bond wire from each die pad to a "
          + "lead, and the two leads running out to the walls."),

        new("em3d-package-3d-section", DocEm3dFixtures.PackageThreeDSide, 960, 540, null,
            "The package cut along its leads: floor, alumina base, the die on its attach pad, the two "
          + "wires down to the leads, the walls and the lid. The cavity is ten times wider than it is "
          + "tall."),

        // ── The 3D Editor chapter: the 3D Connector example (brief-em3d-70) ─────────────────────
        // The launch through its Palace setup, as `render --iso` / `--section` draw it; and the
        // Setups panel with each setup's fidelity rows, openEMS's warning about the pin's fillet.

        new("em3d-connector-3d", DocEm3dFixtures.ConnectorIso, 960, 600, null,
            "The 3D Connector example's launch: a connector housing united with its flange, the flange "
          + "imported from a STEP file, against the edge of a board with a 50 ohm line; the centre pin "
          + "reaches out over the line."),

        new("em3d-connector-section", DocEm3dFixtures.ConnectorSection, 960, 540, null,
            "The launch cut along the coax's axis: the housing, the bore it keeps as a PTFE fill, the "
          + "centre pin with its rounded tip resting on the line, and the board's laminate and ground."),

        new("em3d-connector-setups", DocEm3dFixtures.ConnectorSetups, 460, 420, null,
            "The launch's two setups in the Setups panel. Under openEMS, a warning: it will not represent "
          + "the pin's 100 um fillet, because the grid cell there is wider than the radius."),

        // ── The Materials chapter: one new material entered into a .cmat, card by card, and a technology's Materials tab ──

        new("materials-new", DocMaterialsFixtures.NewMaterial, 1000, 560, null,
            "A new material, My laminate, in a .cmat library: added with + New, named, and given its relative permittivity "
          + "and loss tangent on the Dielectric card. The list on the left shows every material in the file."),

        new("materials-anisotropic", DocMaterialsFixtures.AnisotropicPermittivity, 1000, 560, null,
            "The same laminate with Anisotropic εr ticked: 3.66 along x and y, in the plane of the board, and 3.5 along z, "
          + "through it. A 3D solver reads the three values; a planar solver still reads εr."),

        new("materials-thermal", DocMaterialsFixtures.Thermal, 1000, 620, null,
            "The laminate's Thermal card: thermal conductivity, density and specific heat; an anisotropic k, higher in the "
          + "plane than through it; and a k(T) table of two points, opened."),

        new("materials-appearance", DocMaterialsFixtures.Appearance, 1000, 560, null,
            "The laminate's Appearance card: a body colour and a roughness are stated; the greyed fields show the values it "
          + "takes from its role. The sphere is the material under the default studio."),

        new("materials-delete-menu", DocMaterialsFixtures.DeleteMenu, 1000, 560, null,
            "Right-click a material in a .cmat's list for Delete Material. If anything in the workspace uses it, the uses "
          + "are listed and the delete waits for Delete Anyway.",
            MustContainPopup: true),

        new("materials-technology-tab", DocMaterialsFixtures.TechnologyTab, 1000, 640, null,
            "A technology's Materials tab. At the top, the .cmat library it names, relative to the .ctech. Below, the "
          + "technology's own materials, then the library's, which are edited in the library itself."),

        // ── The realistic view's Look panel (brief-em3d-108): the panel out of its flyout, on a design that states no Look ──

        new("em3d-look-panel", DocEm3dFixtures.LookPanel, 368, 616, null,
            "The Look panel, as it first opens: the studio environment and its rotation, intensity and exposure; the "
          + "background; shadows, contact shading and the ground; the field plots' style and opacity; and one Show box "
          + "for each kind of CAD chrome the realistic view hides."),

        // ── Is this solved? (brief-em3d-98) — the glyphs a .c3d's tab and tree row carry, drawn by the control itself ──

        new("em3d-solve-badges", DocSolvedFixtures.Legend, 580, 176, null,
            "The solved marks. A diamond is a Palace (FEM) result, a triangle an openEMS (FDTD) result, a circle a thermal "
          + "result. Filled and solid: the active setup's result matches the model. Hollow: the active setup's result is out "
          + "of date. Faded: another setup's result matches the model. A star after a mark: that result is partial "
          + "(cancelled, interrupted or not converged)."),

        new("cv-editor", DocCvFixtures.Editor, 620, 500,
            WindowFrame.Titled("C-V Editor - C1"),
            "The C-V Editor: a measured C(V) table, the fit order, and the polynomial it fits."),

        // ── RF Chain Budget ───────────────────────────────────────────────────────

        new("chain-budget", DocChainFixtures.Array, 1300, 960,
            WindowFrame.Titled("RF Chain Budget — Array.cchain"),
            "The RF Chain Budget on the example's four-element array: the chain as idealised blocks, the element's "
          + "branch once and marked × 4 into one combiner block, each stage's own and cascaded numbers under it, the "
          + "combiner selected here and in the stage list (the Schematic tab draws the same chain as it transfers); "
          + "each stage's parameters; and the cascade as a Data Display table, one row per stage."),

        new("chain-budget-link", DocChainFixtures.Link, 1300, 960,
            WindowFrame.Titled("RF Chain Budget — 26 GHz Link.cchain"),
            "The example's 26 GHz link: a 16-element transmitter, 200 m and an 8-element receiver whose stages scale with "
          + "the frequency, on its Frequency sweep tab — the levels at each receive element, the SNR and margin, the rate "
          + "over two streams and the DC power from 20 to 40 GHz, every point the whole chain budgeted again there."),

        // ── Signal Designer (MOD_Source) ──────────────────────────────────────────

        new("signal-designer", DocSignalFixtures.DesignerNr20, 1199, 800,
            WindowFrame.Titled("Signal Designer — SRC1"),
            "The Signal Designer on a MOD_Source playing one NR 20 MHz carrier: the carrier cards, the "
          + "presets, and the preview — the spectrum against offset from Fc and the CCDF against the "
          + "Gaussian-noise reference, with PAPR and the source's own ACLR."),

        new("signal-designer-2c", DocSignalFixtures.DesignerTwoCarrier, 1199, 800,
            WindowFrame.Titled("Signal Designer — SRC1"),
            "Two NR 20 MHz carriers 400 MHz apart: the spectrum is framed on both channels, and the "
          + "simulation gives each its own envelope fundamental."),

        new("signal-designer-evm", DocSignalFixtures.DesignerEvm, 1199, 800,
            WindowFrame.Titled("Signal Designer — SRC1"),
            "The EVM tab on an unclipped NR 20 MHz carrier: the clean source's EVM, the constellation "
          + "over the ideal 64QAM points, and a few envelope swings of power around the peak with the "
          + "average and peak lines."),

        new("signal-designer-gnss", DocSignalFixtures.DesignerGnss, 1199, 1300,
            WindowFrame.Titled("Signal Designer — SRC1"),
            "A GNSS card: two GPS L1 C/A satellites at C/N0 45 dB-Hz, its fields as the netlist writes them, the spectrum "
          + "against the signal's expected PSD, and under the plots each PRN's code phase and C/N0 read as a receiver's "
          + "acquisition reads them."),

        new("signal-designer-custom", DocSignalFixtures.DesignerCustom, 1199, 800,
            WindowFrame.Titled("Signal Designer — SRC1"),
            "A custom I/Q file as the whole signal: the file stored relative to the workspace, the file sample "
          + "rate entered for a file with no header, clipping still available, and the presets, carriers, record and "
          + "shaping greyed because they are the file's."),

        // ── Match ─────────────────────────────────────────────────────────────────

        new("match-designer", DocMatchFixtures.Designer, 1280, 860,
            WindowFrame.Titled("Match - MN1"),
            "The Match Designer on the design a freshly placed Match carries: the specification "
          + "pane, the solutions list under it, the synthesised ladder with its value grid, and the "
          + "transform rack."),

        new("match-interstage", DocMatchFixtures.Interstage2Stage, 1280, 860,
            WindowFrame.Titled("Match - MN1"),
            "The two-stage interstage example, solved: 200 ohm || 0.125 pF into 1.25 ohm + 10 pF over "
          + "3.3-5.0 GHz, with the solution applied and the element values it produces."),

        new("match-solutions", DocMatchFixtures.Solutions, 1280, 860,
            WindowFrame.Titled("Match - MN1"),
            "The solutions list, slid out: every valid transform set, simplest first."),

        new("match-dualband", DocMatchFixtures.DualBandDesigner, 1280, 860,
            WindowFrame.Titled("Match - MN1"),
            "The dual-band worked example: 200 ohm || 0.125 pF into 1.25 ohm + 10 pF, matched over "
          + "1.75-1.9 GHz and 2.1-2.2 GHz together at three match points per band. The band-2 edge "
          + "has been widened to mirror band 1, the solutions list is out with the applied card "
          + "checked, and the ladder carries both terminations as absorbed elements."),

        // 1120x700 rather than the Designer's own pane: this is the ONE figure on the Match page a
        // reader is expected to read numbers off (two passbands, a gap, and where |S11| crosses), and
        // the pane's golden-ratio plot inside a scroll view is roughly a third of this area.
        new("match-dualband-response", DocMatchFixtures.DualBandResponse, 1120, 700, null,
            "The dual-band example's response, plotted at +/-20% of the band: |S11| against the left "
          + "axis, |S21| against the right. Both passbands are matched; the region between them is "
          + "not, and that is the design working rather than failing."),

        // ── railRF ──────────────────────────────────────────────────────────────
        // 1600x780 rather than the window's own 1199x741. The three panes are 300 / star / 340 with
        // a canvas between them, so the width has to leave the middle one enough to be a board.
        // (The map legend used to need this width too -- it is a box in DBU with screen-sized text
        // in it, so below about 1500 its three labels ran into each other. R-rail18-4 scales the
        // text to the plate, so that is no longer what sets the width.)

        new("railrf-window", DocRailFixtures.Window, 1600, 780,
            WindowFrame.Titled("railRF - Sensor board"),
            "The railRF window on the shipped Power Rail example, run: the rail, its reference and "
          + "its ports down the left, the board in the middle showing the drop map, and the DC "
          + "answer with its ranked breakdown on the right."),

        // R-rail18-3: the reference is drawn FIRST now, so the rail's own trace sections survive the
        // opaque paint. Until then this figure was one flat rectangle -- the reference's region was
        // classified last and painted over everything -- on every board with a plane, which is every
        // board this feature is for.
        new("railrf-classification", DocRailFixtures.Classification, 1600, 780,
            WindowFrame.Titled("railRF - Sensor board"),
            "The class tab, which draws what the fast model decided about each piece of copper. "
          + "The reference plane is spreading copper and was meshed; the rail's own sections are "
          + "drawn over it, each in the colour of the class it was priced as."),

        new("railrf-impedance", DocRailFixtures.Impedance, 1600, 780,
            WindowFrame.Titled("railRF - Sensor board"),
            "The frequency half of the results column: the impedance at the observation port "
          + "against its target, the anti-resonances the run named, and what removing each "
          + "capacitor would cost."),

        // ── Linked plots and controls (brief-ddl-8) ───────────────────────────────
        // The shipped Loadpull example's own Linked Plots.cdd, opened over a fresh run of its two benches.
        new("linked-plots-load", DocDataDisplayFixtures.LinkedLoad, 1000, 560,
            WindowFrame.Titled("circuitRF - Data Display"),
            "The Loadpull example's Load tab. m1 sits between the measured loads (the dots), so the plot beside it shows Gt "
          + "and PAE at m1 interpolated from the loads around it, dashed; the At marker table reads the same point."),

        new("linked-plots-interpolated", DocDataDisplayFixtures.LinkedInterpolated, 600, 336, null,
            "Pout and Gt against drive at two loads: m3, free between the measured loads, interpolated and dashed; and m4, "
          + "on a measured load, solid. The interpolated curve covers the drives near compression the fit is built from."),

        new("linked-plots-panel", DocDataDisplayFixtures.LinkedPanel, 1260, 690,
            WindowFrame.Titled("circuitRF - Data Display"),
            "The Panel tab: a knob bound to frequency, a button that shows the measured curves, a slider bound to the drive, "
          + "and a readout of each, all locked in place. The contours, the loads and every curve follow them."),

        // ── Transient (brief TRN-9) ──────────────────────────────────────────────
        // Each is a run of a shipped transient example's bench, drawn by the Transient preset.
        new("transient-filter-step", DocDataDisplayFixtures.TransientFilterStep, 850, 640,
            WindowFrame.Titled("circuitRF - Data Display"),
            "The Transient preset on the Pulse Response example's Filter_Native: the 1 GHz Butterworth filter's input and output "
          + "against time, and the bench's measures: a 409 ps rise and 12.7 % overshoot. A step has no period, so there is no spectrum."),

        new("transient-line-reflection", DocDataDisplayFixtures.TransientLineReflection, 850, 540,
            WindowFrame.Titled("circuitRF - Data Display"),
            "Line_Native: the source steps at 0.5 ns, the 0.5 V wave reaches the 100 ohm load 1 ns later, and its reflection "
          + "lifts the input to 0.667 V at 2.5 ns."),

        new("transient-buck-startup", DocDataDisplayFixtures.TransientBuckStartup, 1240, 540,
            WindowFrame.Titled("circuitRF - Data Display"),
            "The Buck Converter example's Startup from rest: the output overshoots by 34 % and settles to 5.52 V, and the "
          + "inductor current through IL settles to its switching ripple about 1.1 A."),

        new("transient-preset-classe", DocDataDisplayFixtures.TransientPresetClassE, 1100, 640,
            WindowFrame.Titled("circuitRF - Data Display"),
            "The Transient preset on the Class-E example's transient bench: the drain swings to 19 V while the switch is open and "
          + "returns to zero before it closes; the power through IOUT at each harmonic over the last period; and the measures, "
          + "31.42 dBm at 87.9 % drain efficiency."),

        new("transient-analysis-card", DocTransientFixtures.AnalysisCard, 520, 560, null,
            "The transient analysis card with ngspice chosen and More open: the run's settings, then the keys only ngspice reads."),

        // ── VACASK and snp2le (brief VCK-8) ──────────────────────────────────────
        new("vacask-hb-card", DocVacaskFixtures.HbCard, 520, 250, null,
            "The harmonic balance card with VACASK chosen: Solver, Method and, for shooting, TStab."),

        new("vacask-ac-card", DocVacaskFixtures.AcCard, 520, 330, null,
            "The AC card with VACASK chosen and More open on Touchstone."),

        new("snp2le-panel", DocSnp2leFixtures.Panel, 1280, 760, WindowFrame.Titled("snp2le"),
            "The snp2le panel on a spiral inductor's file: the options, the fit's figures, the element values and the schematic the cell will have.",
            Static: true),

        // ── The yield display (brief-yield-16 follow-up) ─────────────────────────
        // Each is one plot of the one-click yield display over the shipped Yield example's bandpass,
        // 500 trials at its own seed — the run the Yield page's example table quotes.
        new("yield-family", DocDataDisplayFixtures.YieldFamily, 850, 540,
            WindowFrame.Titled("circuitRF - Data Display"),
            "The passband spec's 500 trials coloured by pass, zoomed to the passband: passes grey, the 68 failures red "
          + "and drawn on top, the nominal in the trace's own colour and the -1 dB limit dashed across the band."),

        new("yield-envelope", DocDataDisplayFixtures.YieldEnvelope, 850, 540,
            WindowFrame.Titled("circuitRF - Data Display"),
            "The same trials as a P1-P99 envelope around their median, with the curves turned off: the band that "
          + "98 % of built filters fall inside."),

        new("yield-trace-card", DocDataDisplayFixtures.YieldTraceCard, 440, 420, null,
            "The trace card of a trace over a Monte Carlo result. The bar-chart button under the remove button "
          + "is Statistics: histogram, CDF, normal quantile, yield sensitivity, colour by, envelope and scatter."),

        new("yield-histograms", DocDataDisplayFixtures.YieldHistograms, 1340, 500,
            WindowFrame.Titled("circuitRF - Data Display"),
            "Each spec's worst value as a histogram, with its limit. The passband spec straddles its limit, "
          + "which is where its yield is lost; the high stop band sits 9 dB clear of its own."),

        new("yield-sensitivity", DocDataDisplayFixtures.YieldSensitivity, 850, 540,
            WindowFrame.Titled("circuitRF - Data Display"),
            "Yield sensitivity: the yield in each bin of C1.C's drawn value (bars, left axis) and the trials in "
          + "each bin (right axis)."),

        new("yield-statistics-table", DocDataDisplayFixtures.YieldStatisticsTable, 1100, 400,
            WindowFrame.Titled("circuitRF - Data Display"),
            "The statistics table: one row per spec's worst value, one column per statistic. Split in two here to "
          + "fit the page; in the display it is one table."),

        // ── Create Schematic from Artwork ──────────────────────────────────────
        // 1060x726 is the dialog's own declared 1060x760 less the synthetic title bar.
        new("artwork-to-schematic-dialog", DocRecognitionFixtures.CreateSchematicFromArtwork, 1060, 726,
            WindowFrame.Titled("Create Schematic from Artwork — Board"),
            "Design > Create Schematic from Artwork on the shipped Artwork to Schematic example, with its "
          + "placement file and bill of materials given: the options across the top, the parts table "
          + "with every part the recognition read, and the report strip under it."),

        // ── Create Schematic / Layout from Image ────────────────────────────────
        // 1320x846 is the picture dialog's own declared 1320x880 less the synthetic title bar.
        new("image-dialog-empty", DocImageRecognitionFixtures.Empty, 1320, 846,
            WindowFrame.Titled("Create Schematic from Image"),
            "Create Schematic from Image, opened with no picture: the dialog is one drop zone."),

        new("image-dialog-layout-picture", DocImageRecognitionFixtures.LayoutPicture, 1320, 846,
            WindowFrame.Titled("Create Schematic from Image — board.png"),
            "A picture of a board's top copper made into a schematic: what was read is drawn over the picture, "
          + "the colours are mapped to layers on the right, and the parts table lists what was recognised. "
          + "The selected row's part is boxed on the picture."),

        new("image-dialog-needs-scale", DocImageRecognitionFixtures.NeedsScale, 1320, 846,
            WindowFrame.Titled("Create Layout from Image — board.png"),
            "The same picture with no scale stated and none found in it: the scale row is highlighted, the "
          + "picture asks for two points, and Create waits. Advanced is open on the right."),

        new("image-dialog-schematic-picture", DocImageRecognitionFixtures.SchematicPicture, 1320, 846,
            WindowFrame.Titled("Create Schematic from Image — matching-network.png"),
            "The Schematic from Image example's schematic picture, read: wires, symbols and words drawn over it, "
          + "the parts table filled, and the inductor whose value the picture leaves off selected — a variable to tune."),

        new("image-dialog-board-corners", DocImageRecognitionFixtures.BoardCorners, 1320, 846,
            WindowFrame.Titled("Create Layout from Image — bench-photo.jpg"),
            "A phone photo of a board with Board corners… chosen: the four handles dragged onto the board's corners, "
          + "clockwise from its top-left, and its size typed beside the last one."),

        new("image-dialog-board-photo", DocImageRecognitionFixtures.BoardPhotoRead, 1320, 846,
            WindowFrame.Titled("Create Layout from Image — bench-photo.jpg"),
            "The same photo read square on its corners: the rectified picture with its copper traced over it — the line "
          + "under the mask and its exposed pads both on the top copper — and the photo's classes mapped on the right."),

        new("image-dialog-no-drawing", DocImageRecognitionFixtures.NoDrawing, 1320, 846,
            WindowFrame.Titled("Create Schematic from Image — photo.png"),
            "A picture with no drawing in it: shown dimmed, with the one sentence that says why and the two "
          + "links that read it anyway."),

        // ── The Smith Chart document ────────────────────────────────────────────
        // 1400x920 rather than the shell's 1200x800. The chart pane takes 65% of the height by the
        // document's own splitter, so the generator column beside it gets that same 65% to fit six
        // cards into: at 860 the Swept band card's last row was cut off by the panel's own scroll
        // view, which in a figure reads as a broken panel rather than as one you can scroll. No
        // WindowFrame on any of these — a docked document is the INSIDE of a window, and the tab
        // strip above it belongs to the shell.

        new("smith-window", DocSmithFixtures.Window, 1400, 920, null,
            "The Smith Chart document on the shipped Smith Chart example: the generator table over "
          + "three frequencies, the two trajectories of an L match with a gripper at each joint, the "
          + "three load points with their conjugate targets, the swept band through them, and the "
          + "network the walk is a picture of."),

        new("smith-trajectories", DocSmithFixtures.Trajectories, 1400, 920, null,
            "Three elements and therefore three curves: a series inductor walking a "
          + "constant-resistance circle, a shunt capacitor walking a constant-conductance circle, "
          + "and a 75 ohm quarter-wave line taking 50 ohms to 112.5 - a half turn about the LINE's "
          + "own impedance, not about the chart's centre. The arrowhead on each says which way the "
          + "walk runs; the ring at each joint is the gripper that drags the element it belongs to."),

        new("smith-constant-q", DocSmithFixtures.ConstantQ, 1400, 920, null,
            "The same walk with the constant-Q pair switched on at Q = 1.75. Every point on the two "
          + "arcs has |x|/r = Q, so a joint inside them is a wider-band network and a joint outside "
          + "them is a narrower one."),

        new("smith-callouts", DocSmithFixtures.Callouts, 1400, 920, null,
            "The same walk with the node callouts on: at each node a box with the impedance and the "
          + "admittance there, normalised to the chart's 50 ohms, tied to its node by a leader in "
          + "the colour of the element that ends there."),

        new("smith-network-strip", DocSmithFixtures.NetworkStrip, 820, 260, null,
            "The network strip as the example draws it: the generator on the left, the cascade "
          + "growing rightward, one ground under each shunt column, and the load at the far end."),

        new("smith-network-mirrored", DocSmithFixtures.NetworkStripMirrored, 820, 260, null,
            "The same network after the mirror button. The drawing and the symbols are reflected; "
          + "the element order, the circuit and the chart are not."),

        new("smith-copied-schematic", DocSmithFixtures.CopiedSchematic, 1100, 700,
            WindowFrame.Titled("circuitRF - Matched input"),
            "What Copy on the network strip puts into a schematic: the same parts at the same "
          + "coordinates, with the generator end terminated as port 1 carrying the generator "
          + "impedance at the design frequency and the load end as port 2 carrying the chart's Z0."),

        // ── The Phased Array tool and example (brief-paa-10) ────────────────────
        // All of the shipped Phased Array example. The tool at its own default size; it is a window of its own, but drawn without a
        // frame, as the railRF figures are: the content is the subject.

        new("phased-array-tool-beam", DocPhasedArrayFixtures.ToolBeam, 1320, 900, null,
            "The Phased Array tool on the example's 16 × 16 Transmit array, steered to 30°: the aperture coloured by amplitude (the "
          + "−25 dB Taylor taper), the beam in direction cosines with the visible circle, the scan-limit circle and the grating-lobe "
          + "positions, the two principal cuts with the isolated array factor dimmed beneath, and the readouts."),

        new("phased-array-tool-gamma", DocPhasedArrayFixtures.ToolGamma, 1320, 900, null,
            "The same array coloured by each element's active reflection |Γ_act|: the edges and corners differ from the interior, "
          + "because their neighbours do."),

        new("phased-array-tool-scan", DocPhasedArrayFixtures.ToolScan, 1320, 900, null,
            "The Scan maps tab: realized gain and the worst element's |Γ_act| over every scan direction to the scan limit, computed "
          + "in the background one steering at a time."),

        new("phased-array-tool-tapers", DocPhasedArrayFixtures.ToolTapers, 1320, 900, null,
            "The Tapers and bits tab: the taper family and level, the phase-shifter bits and attenuator step, applied to the "
          + "schematic with Apply."),

        new("phased-array-tool-frequency", DocPhasedArrayFixtures.ToolFrequency, 1320, 900, null,
            "The Frequency tab: where the beam points across ±20 % of the frequency, steered by phase shifters (it squints) and "
          + "by true time delays (it does not)."),

        new("phased-array-transmit-display", DocPhasedArrayFixtures.TransmitDisplay, 1180, 700, null,
            "The Transmit bench's display after Simulate: the cut in the steering plane at each theta0, the realized gain at the "
          + "beam's peak against theta0, every element's |Γ_act| at 0, 30 and 60°, and the measures at theta0 = 30°."),

        new("phased-array-bruteforce-display", DocPhasedArrayFixtures.BruteForceDisplay, 1500, 880, null,
            "The brute-force bench: four amplifiers on a 1 × 4 array in one harmonic-balance run. Each element's Γ_act against "
          + "theta0, the same loci over the amplifier's Pout and PAE contours, the cut at each theta0, the peak realized gain, and "
          + "each amplifier's output power and PAE against theta0."),

        // ── Tuning and Optimization ─────────────────────────────────────────────
        // Both panels on the Optimization example's amplifier, at the width of the dock column the
        // Analyses panel they are tabbed behind gets (analyses-all-types).

        new("tuning-panel", DocTuningFixtures.TuningPanel, 430, 420, null,
            "The Tuning panel on the Optimization example's amplifier: the two stabilizing resistors "
          + "and the magnitude and phase of the complex source impedance, each slider at the "
          + "schematic's value with its range under it."),

        new("optimizer-panel", DocTuningFixtures.OptimizerPanel, 430, 640, null,
            "The Optimizer panel after the amplifier's run. Rstab ended at the top of a range drawn "
          + "too narrow and is marked railed, with Widen beside it; neither goal is met at the best "
          + "point the run could reach inside that range."),

        // ── Model Composer ──────────────────────────────────────────────────────
        // Every one on the shipped synthetic-gan example, opened from a copy (DocModelComposerFixtures). The window at its
        // own declared size; each panel at the width its column gets in that window, except Values, which is wider than
        // its column's default so the whole table shows rather than the start of a sideways scroll.

        new("model-composer-window", DocModelComposerFixtures.Window, 1199, 741,
            WindowFrame.Titled("Model Composer · gan_4x125.cmc"),
            "The Model Composer on the shipped synthetic GaN example: the step rail and the Data step's data sets on the "
          + "left, the measured output family in the centre, the extrinsic network and its values on the right, and "
          + "the status strip saying what the opened document holds."),

        new("model-composer-steps", DocModelComposerFixtures.StepsPanel, 290, 560, null,
            "The Steps panel on the Current step. Every finished step is ticked; under the rail, the method picker "
          + "for each current and the step's own settings."),

        new("model-composer-bias-plane-lasso", DocModelComposerFixtures.BiasPlaneLasso, 760, 560, null,
            "Removing points from the bias plane. The lasso lamp is lit and Breakdown is chosen as the reason; the "
          + "dashed loop is being drawn round the pinched-off points at the highest drain voltages, and releasing it "
          + "excludes every point inside. The three points marked × were excluded the same way a moment earlier, for "
          + "Compliance."),

        new("model-composer-values", DocModelComposerFixtures.ValuesPanel, 620, 440, null,
            "The Values panel after the network fit: each value with its lock, its bounds, its tie, its scaling rule "
          + "and its standard error."),

        new("model-report-dialog", DocModelComposerFixtures.ReportDialog, 680, 1130,
            WindowFrame.Titled("Model Validation Report"),
            "The Model Validation Report dialog on the example: which sections to write; the S biases as a grid laid "
          + "out like the bias plane, three of them ticked along Vds = 10 V; the C–V voltages, two ticked and none "
          + "for Vgs; the PA classes with their frequency, bias and terminations, each empty field showing the value "
          + "it will take; and the load disc, the drive ladder and the compression."),

        new("model-compare-dialog", DocModelComposerFixtures.CompareDialog, 600, 800,
            WindowFrame.Titled("Model Comparison"),
            "The Model Comparison dialog on the Process Kit example's fit: model B chosen from the kit's own models, the "
          + "conditions taken from the large-signal measurement with each greyed field showing its measured value, the "
          + "load and source left to their defaults, and the sections and PA classes to compare."),

        new("match-form-glyphs", DocMatchFixtures.FormGlyphs, 780, 150, null,
            "The five Match glyphs. A slash across a wave means that part of the spectrum is blocked; "
          + "two or three smaller bandpass groups mean two or three bands."),

        new("lc-filter-designer-toolbar", DocMatchFixtures.LcFilterDesignerToolbar, 250, 36, null,
            "The LC Filter Designer's toolbar, opened on a placed Filter: Design; Apply to Filter, Place "
          + "filter, Place component and Replace this Filter."),

        new("line-calculator", DocFilterFixtures.LineCalculator, 1260, 740, WindowFrame.Titled("Line Calculator"),
            "The Line Calculator on a pair of coupled microstrip lines, after Synthesize for 50 ohm and 10 dB: the "
          + "width, gap and length it found, and what those dimensions give."),

        new("line-calculator-fields", DocFilterFixtures.LineCalculatorFields, 1000, 330, null,
            "The electric field, left, and the magnetic field, right, of that pair in its odd mode, from 0 to -40 dB."),

        // ── The Filter Designer: one filter, designed, placed and laid out ────────
        new("filter-designer", DocFilterFixtures.Designer, 1240, 860,
            WindowFrame.Titled("Filter Designer"),
            "A three-pole 0.1 dB Chebyshev bandpass from 2.3 to 2.5 GHz on the shipped board. The tapped "
          + "hairpin (MCRC) is selected and polished; its realised response is overlaid on the ideal one, "
          + "with the metrics read from it below."),

        new("filter-placed-schematic", DocFilterFixtures.PlacedSchematic, 900, 460, null,
            "The same filter after Place: one MCRC, its widths, gaps and lengths filled in."),

        new("filter-placed-layout", DocFilterFixtures.PlacedLayout, 900, 620, null,
            "Its copper after Update Layout from Schematic: three hairpins, fed by taps on the outer two."),

        // ── The PCell Designer, on the shipped example's cells ───────────────────
        new("pcell-designer", DocPCellDesignerFixtures.PadTee, 1200, 800,
            WindowFrame.Titled("PCell Designer — PadTee"),
            "The PadTee cell of the PCell Designer example: a 50 Ω line with a bend and a tee, the tee's "
          + "stub ending in a drawn pad whose length is the parameter Lpad."),

        new("pcell-designer-dimensions", DocPCellDesignerFixtures.PadTeeDimensions, 1200, 800,
            WindowFrame.Titled("PCell Designer — PadTee"),
            "The PadTee cell with Dimensions on: each parameter drawn where it acts on the copper."),

        new("pcell-designer-subtract", DocPCellDesignerFixtures.PadTeeSubtract, 1200, 800,
            WindowFrame.Titled("PCell Designer — PadTee"),
            "A Subtract in the history: a square tool cut out of TL3."),

        new("pcell-designer-wilkinson3", DocPCellDesignerFixtures.Wilkinson3, 1200, 800,
            WindowFrame.Titled("PCell Designer — Wilkinson3"),
            "Wilkinson3 in the designer. The first ring W1 divides one third to two thirds, the second W2 "
          + "halves the two thirds, and D1-D3 carry port 2 past it. The response shows the three outputs "
          + "near −5 dB and the input match at 2.45 GHz."),

        new("pcell-designer-wilkinson3-sym", DocPCellDesignerFixtures.Wilkinson3Sym, 1200, 800,
            WindowFrame.Titled("PCell Designer — Wilkinson3Sym"),
            "Wilkinson3Sym in the designer. R23 and R34 join neighbouring outputs at the arm ends; R24 "
          + "joins ports 2 and 4 across the middle line O3. Lm, the serpentine's leg, trims the middle "
          + "arm."),

        new("pcell-designer-spurline", DocPCellDesignerFixtures.Spurline, 1200, 800,
            WindowFrame.Titled("PCell Designer — Spurline"),
            "Spurline: one drawn polygon between two feed lines. The slit's far end is tied to Ls."),

        new("pcell-designer-dual-mode-patch", DocPCellDesignerFixtures.DualModePatch, 1200, 800,
            WindowFrame.Titled("PCell Designer — DualModePatch"),
            "DualModePatch. The patch and the second feed are placed by offset, the gap s from the feeds."),

        new("pcell-designer-slotline", DocPCellDesignerFixtures.Slotline, 1200, 800,
            WindowFrame.Titled("PCell Designer — Slotline"),
            "Slotline. The slot runs across the drawn ground SH1; each microstrip runs on past it to an "
          + "open end."),

        new("pcell-designer-bench", DocPCellDesignerFixtures.BenchLayout, 900, 620, null,
            "The example's Bench after Update Layout from Schematic: X1 with Lpad = 200 um and X2 with "
          + "Lpad = 400 um, each its own copper."),

        // ── The Smith chart overlays, on two examples' amplifiers ────────────────
        new("smith-stability-shade", DocSmithOverlayFixtures.StabilityShade, 620, 660, null,
            "The load stability circles of a potentially unstable amplifier at 1, 2, 3 and 4 GHz, with Shade "
          + "unstable side on. The centre of the chart is on the clear, stable side of every circle; a load in the "
          + "shade makes the amplifier unstable at one or more of the four."),

        new("smith-gain-map", DocSmithOverlayFixtures.GainMap, 620, 660, null,
            "Ga over Γs of a low-noise amplifier at 2.5 GHz: a heat map of the available gain, with a labelled "
          + "line every dB, closing around the source reflection that gives the most gain."),

        new("filter-form-glyphs", DocMatchFixtures.FilterFormGlyphs, 625, 150, null,
            "The four Filter glyphs, one per Form. A slash across a wave means that part of the "
          + "spectrum is blocked: the top two for a lowpass, the bottom two for a highpass, the outer "
          + "two for a bandpass and the middle one for a bandstop."),

        // ── wBond: the views a WORKSPACE produces ─────────────────────────────────
        // In a workspace a wBond is the wire layer of a layout cell, not a separate application
        // window (owner, 2026-08-20). All three of these are built on ONE four-array design.

        new("wbond-layout", DocWBondFixtures.LayoutWires, 1100, 700,
            WindowFrame.Titled("circuitRF - Layout editor"),
            "Four bond arrays - G1, G2, D1, D2 - and their ten wires, drawn over their pads in the "
          + "layout editor."),

        new("wbond-profile", DocWBondFixtures.Profile, 900, 380, null,
            "The Wire Profile panel: the same wires from the side, where loop height and span are "
          + "the two things you can see."),

        new("wbond-inductance", DocWBondFixtures.InductancePanel, 320, 360, null,
            "The Array Inductance panel, computed from those ten wires."),

        new("wbond-symbol-arrays", DocWBondFixtures.Symbol, 620, 460,
            WindowFrame.Titled("circuitRF - Schematic"),
            "The schematic symbol the same design generates: one pin pair per array, named after it."),

        new("wbond-sparameters", DocWBondFixtures.SParameters, 850, 540,
            WindowFrame.Titled("circuitRF - Data Display"),
            "The array network exported to Touchstone and plotted: 0.1-20 GHz, terminal basis."),

        new("wbond-editor", DocFixtures.WBondEditor, 1100, 700,
            WindowFrame.Titled("wBond"),
            "The standalone wBond application, carrying the shipped default wirebond design."),

        // ── harmonicaRF: the instrument, solved ───────────────────────────────────

        new("harmonica-instrument", DocHarmonicaFixtures.Instrument, 1500, 950,
            WindowFrame.Titled("harmonicaRF"),
            "harmonicaRF on its default document: power and efficiency contours on the load plane, "
          + "the loadline, the power sweep, and the readout strip."),

        new("harmonica-readout-strip", DocHarmonicaFixtures.ReadoutStrip, 970, 300, null,
            "The readout strip: settings on the left, then the source and load markers, then the "
          + "grid's best-power and best-efficiency summaries."),

        // ── Data Display: plots that contain data, and trace cards pointed at it ──
        // Every one of these runs a shipped test bench for real (DocRunData) rather than drawing an
        // empty axis frame. See DocDataDisplayFixtures.

        new("plot-rectangular-data", DocDataDisplayFixtures.RectangularWithData, 850, 540,
            WindowFrame.Titled("circuitRF - Data Display"),
            "A rectangular plot of the shipped FET test bench's S-parameters, 1-10 GHz."),

        new("plot-smith-data", DocDataDisplayFixtures.SmithWithData, 560, 620,
            WindowFrame.Titled("circuitRF - Data Display"),
            "A Smith chart carrying the FET test bench's own S(1,1), swept 1-10 GHz."),

        new("plot-polar-data", DocDataDisplayFixtures.PolarWithData, 560, 620,
            WindowFrame.Titled("circuitRF - Data Display"),
            "The same run on a polar plot: magnitude and angle, without the impedance grid."),

        new("plot-table-data", DocDataDisplayFixtures.TableWithData, 700, 480,
            WindowFrame.Titled("circuitRF - Data Display"),
            "A table of the same run, a complex column beside a scalar one."),

        new("plot-loadpull-contours", DocDataDisplayFixtures.LoadpullContours, 700, 620,
            WindowFrame.Titled("circuitRF - Data Display"),
            "Load-pull contours on the Gamma plane, interpolated from a 61-point termination grid."),

        new("plot-inspector-trace-card", DocDataDisplayFixtures.InspectorTraceCard, 440, 376,
            null,
            "The Plot Inspector: a trace card reading S(2,1) from a swept S-parameter run."),

        new("plot-inspector-passive", DocDataDisplayFixtures.InspectorPassiveReadout, 440, 376,
            null,
            "A trace card reading ESR from a two-port part file, with the Fixture control that "
          + "decides how the two-terminal impedance is recovered."),

        new("plot-inspector-smith", DocDataDisplayFixtures.InspectorSmith, 440, 376,
            null,
            "The trace card behind the Smith figure: the same run, the same S(1,1), on a Smith chart."),

        new("plot-inspector-hb", DocDataDisplayFixtures.InspectorHb, 440, 350,
            null,
            "A trace card configured against a harmonic-balance drive sweep."),

        new("plot-inspector-loadpull", DocDataDisplayFixtures.InspectorLoadpull, 440, 320,
            null,
            "A contour trace card: the metric, the constraint, the levels and the interpolation."),

        new("plot-inspector-wsprobe", DocDataDisplayFixtures.InspectorWsProbe, 440, 420,
            null,
            "The trace card's WSProbe section: which probe the quantity is taken at, which of the "
          + "reference document's quantities it is, and the Kurokawa reading beside it."),

        // ── The WSProbe chapter's own figures (brief-wsprobe-7 §4) ────────────
        //
        // Each is a real run of a committed testdata/ netlist — see DocWsProbeFixtures, whose
        // catalogue names the page section and the brief gate every design serves.

        // A plot each, not two traces on one: 1/H0 is an admittance and 1/Y0 an impedance, so on a
        // shared radius one of them is a dot on the origin (see DocWsProbeFixtures.ResonatorPolar).
        new("wsprobe-resonator-polar", DocWsProbeFixtures.ResonatorPolar, 1060, 600,
            WindowFrame.Titled("circuitRF - Data Display"),
            "The two driving-point loci of an unstable series resonator, a polar plot each. 1/Y0 "
          + "crosses the negative real axis clockwise at the resonance; 1/H0 never does. Both must "
          + "be checked, because a zero can mask the pole in one of them but never in both."),

        new("wsprobe-margin-resonator", DocWsProbeFixtures.MarginResonator, 850, 560,
            WindowFrame.Titled("circuitRF - Data Display"),
            "Both stability margins of a series resonator with the reactance split across the "
          + "probe: SM_Y0 notches at the resonance and SM_H0's minimum is somewhere else entirely "
          + "- pole masking, in margin form. The analysis' threshold and the -12 dB floor are drawn "
          + "beneath them."),

        new("wsprobe-envelope-card", DocWsProbeFixtures.EnvelopeCard, 440, 520,
            null,
            "The trace card's Envelope sub-card: the probe each side is pulled at, a ladder of "
          + "|Gamma| per side, the angular step, and the number of terminations it is about to "
          + "compute."),

        new("wsprobe-margin-envelope-ohtomo", DocWsProbeFixtures.MarginEnvelopeOhtomo, 850, 560,
            WindowFrame.Titled("circuitRF - Data Display"),
            "The margin envelope and the NDF's encirclement count over the same terminations, on "
          + "one pair of axes. The NDF answers yes or no; the margin says how close."),

        new("wsprobe-hb-fan", DocWsProbeFixtures.HbFan, 850, 560,
            WindowFrame.Titled("circuitRF - Data Display"),
            "The stability margin of a pumped varactor against the small-signal probe frequency, "
          + "one curve per pump level. The collapse at half the fundamental is a parametric "
          + "instability, which is the case no linear analysis can see."),

        new("wsprobe-ndf-k", DocWsProbeFixtures.NdfK, 850, 560,
            WindowFrame.Titled("circuitRF - Data Display"),
            "Rollett's K of a two-port whose terminal S-parameters are those of a 6 dB pad, above "
          + "1 across the band, beside the NDF's encirclement count of the loop those terminal "
          + "S-parameters cannot see."),
    ];
}
