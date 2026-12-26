# DataDisplay — resolved briefs (detail, off the CLAUDE.md growth path)

## 2026-12-26 — Y3, Y4 and X2: more axes on a rectangular plot (discussion #144)

A trace carries an `AxisSlot` (Y, Y2, Y3 or Y4, and whether it is on X2). **An axis has no existence of its
own**: `Plot.SyncAxesInUse` shows it while a trace is on it, so there is no list of axes to manage and the only control on
the card is the axis button, whose popup is laid out as the plot is (`TraceAxisPicker`). The Labels and Axes sections have
one row per axis in use. `UseSecondaryAxis` is Y2 and reads and writes the slot.

- The extra axes are linear, except that X2 maps as X does. They draw a line, ticks and numbers, and no grid.
- `AxesRenderer.LayoutYAxes` is the one arrangement of the Y axes: drawing, label hit tests, the card's width and the
  strip a drag or the wheel moves by itself (`HitTestExtraAxis`) all read it.
- A `.cdd` says `OuterAxis`, `OnX2`, `Y3`, `Y4`, `X2` only when used; a display without them saves the same bytes.
- Whatever compares or converts X must ask per X axis: the frequency-unit rescale of a pinned range, the clamp at 0 of a
  frequency axis, and the "dimension mismatch" label all took the bottom axis for both at first. Only a plot of a
  frequency sweep beside a power sweep shows it.

- **What is not a range is behind the axis's name** (`AxisLookButton`, `AxisLookViewModel`): colour, minor ticks and X2's
  place. The six rows of limits gained no column, and both the Axes section and the compact dialog use the one control.
  `Axes.Look(AxisId)` holds it, `AxesConfig.Looks` saves it, only for an axis that sets something. Colours are drawn
  through `RenderTheme.ToSKColor`, as a trace's are, so a dark one stays visible on a dark plot. `Plot.AxisColor` is the one
  rule for which it is: a picked colour, the plot's, or the first trace's; unset, an extra axis with one trace takes the trace's.
- **A count of minor ticks never moves the numbers**: `SetTicks` divides the major spacing it had already chosen.
- **X2 at the bottom takes its own band** (`Plot.BottomAxisBand`) between X's label and a Below legend, so X's label is
  centred above `AxesRenderer.XLabelFloor`, not above the legend. With nothing on X there is no label to stand under, and
  X2 is the box's bottom edge. The vertical grid is then X2's, since X's numbers are not drawn.
- **X2 in part of the width** (`Axes.X2Width`, `X2Offset`): `X2.Min`/`Max` stay the typed, visible range, which is what
  ticks, fits, marker searches and goals read (`WindowFor`). Only the transform uses `X2BoxRange`, the range X2 would have
  over the whole box, so a pan or a zoom needs no special case. `TransformSet.ClipFor(slot)` is where a trace is drawn, and
  `Draws` says whether a point of it is, so a hover or a double-click cannot find a curve that is clipped away. Ctrl/Cmd
  shows grips on X2's line (`AxesRenderer.X2Grips`, `Axes.DragX2`). The display's gesture checkpoint records the drag as one
  undo step, so it has no command of its own; Ctrl/Cmd-drag over X2's numbers, off the grips, still pans X2.
- The compact dialog closes when the colour picker takes the focus, so it is shown again from `Closed` while picking.

**Y2's Step did nothing.** `SecondaryShareGrid` is on and nothing turns it off, so Y2's numbers always stood on the left
axis's grid lines. A typed step now gives Y2 its own (`Axes.Y2OwnTicks`), without a second grid. The tick loop skipped a row
whose LEFT value was padding, which would have dropped the right axis's extra ticks.

**With no trace on the left axis, X was wrong before this**: the bottom axis kept the window it had, padded 10 % again at
every autoscale, while the traces were drawn against the right axis's X. It now frames whatever is on the bottom axis.

**What a review of it found, all fixed** (`ExtraAxesTests`):

- **"The first trace" is not the first trace on X.** Three more places asked it what X is: the clamp at 0, the unit beside
  the X limits, and a log X's decades, which also took in the data on X2. `Plot.XLeadTrace` is the one answer now. The names
  of X's categories come from the traces on X too.
- **A log X2 starts above 0 however its range arrives** (a file, `--axis`, a zoom, an undo): `ExtraAxis.SetRange` repairs it
  as `Window`'s setter does X's. It was repaired only when the scale changed. The CLI refuses such a range, and a step or a
  count of minor ticks on X2, when X is log.
- **`WindowSecondary` sets the ticks**, as `Window` does. Y2's own spacing was left from the range before, so a fine Y2
  step read from a file drew almost no numbers.
- **X's count of minor ticks moved a log axis's numbers** in a window narrow enough to be numbered linearly, Y's included:
  that numbering read `MajorX`. It reads the automatic one (`_autoMajorX`).
- **An axis the file does not mention goes back to its defaults** in `RestoreAxes`: an undo restores into the live plot, which
  kept the range and step set since.
- A vertical marker's line, a stem marker's drag and the stability margin lines were placed on X, not on their trace's axis.
- A limit area on a plot whose traces are all on a bottom X2 brings X's label back, and the margins are now laid out for it.
- **`PlotControl` never let go of its window.** A control has no top level by the time `OnDetachedFromVisualTree` runs, so
  the unsubscribe there did nothing: a closed plot stayed alive and heard every resize and key. It keeps the window it
  subscribed to. The resize handler had leaked before the X2 grips added the two key handlers.

## 2026-12-16 — a marker on a loadpull gave no load when the result came from a CLI run

`lp -o` writes one analysis's cubes ungrouped, and `DataSet` lets `LP1.GammaLoad` read `GammaLoad` there.
`LoadpullLinks` compared the name's own prefix with the file's groups instead, so the marker supplied no position: an At
marker table read NaN, and a curve linked to the marker stayed at its stored load with nothing said. Both sides now ask
`DataSet.GroupOf`, the same rule the cube lookup follows.

`render` resolves links only for a display that holds any, and did not count an At marker table or a contour whose
frequency follows a source (`RenderDataDisplay.HoldsLinks`).

## 2026-12-15 — a table exported as .txt held one row of NaN (issue #126)

`PlotExporter.WriteTabText` walked `Trace.Data.Frequencies`. A trace of a run keeps its values in a cube, and its
`Data` is a one-frequency placeholder, so the file held a header and a single `1.000 NaN NaN` row. It now writes
`TableRenderer.BuildCopyGrid`, as Copy Table Data does: the drawn columns, every row. `BuildCopyGrid` no longer takes a
canvas size and no longer builds a layout, which wrote back the table's scroll position. `ColumnHeader` is the one
place a header takes its source prefix, for the drawing and the export.

Two Touchstone traces on different frequency grids now export a frequency column each, as the table draws them. They
used to share one merged column with NaN in the gaps.

## 2026-11-25 — marker table Lock Position and Card Background; Background cards on by default

The marker table's right-click menu has **Lock Position** (`Plot.MarkerTablePositionLocked`) and **Card Background**
(`Plot.MarkerTableCard`, null follows the plot's card, as a new marker box's card does). A locked box is held by
`CanvasBoxViewModel.IsPositionLocked`: the display never starts its drag and never carries it with its plot, so it stays
selectable. The plot menus (graph and Table) gained **Card Background** beside Lock Position.

A plot-menu card toggle goes through `PlotContainerViewModel.SetCard`, which rebuilds the inspector's label editor.
`AxesLabelsViewModel` copies `Plot.Card` once and writes it back on every label edit, so a card changed behind it
would be reverted by the next title keystroke.

Settings ▸ Appearance ▸ **Background cards** (was Plots as cards) is now on when the preference is unset. A new
display's first plot takes it, so a test that measures the first SVG path of a fresh display now meets the card's
hairline, which sits half a device pixel inside its edge at any page size and so does not scale with the page.
`DoublingThePage_ScalesTheCompositionUniformly` turns the cards off for that reason.

**Copying a marker table selected without its plot copied nothing.** Copy collected selected plots, annotations and
controls only, found none, and returned before touching the clipboard, so the receiving application pasted whatever was
already there. The same held for a marker info box or floating legend. Each one selected alone now goes to the copy
(`DataDisplayViewModel.SelectedPartsWithoutTheirPlot`), and `PlacedPlot.PartsOnly` makes the composer measure and draw
those parts without the plot. The clipboard JSON leaves them out, since none of them can be pasted without its plot.
A marker box hidden under its plot's table is not offered.

**A copy is cropped to what was copied.** Copy used to compose onto the letter page Export writes, so a wide plot or
a short table pasted into a slide inside a box of empty space. `PlotComposer.CroppedPage` keeps the scale the letter page
would give and shrinks the page to the content plus `PlotExporter.ClipboardMargin` (8 pt); the PDF, SVG and bitmap all
use it, and Windows is told the same page size. `BuildSvgStringForContainers`/`BuildPdfBytesForContainers` stay on
the letter page: the render tests compare them against the CLI's `render`, which is what Export writes.

## 2026-11-25 — plot marker table

A marker table is a floating canvas box owned by one plot, not another sweep table or a second set of markers.
Each row reads its own marker and trace through the marker readout builder; multi-marker lines name their source
when a plot mixes files. The plot saves the table's position, visibility and box preference. Hiding individual
boxes while the table is shown leaves each marker's own visibility setting untouched. Row selection uses the
existing marker selection and arrow-key path, including for a marker whose individual box was already hidden.
The shared plot composer draws the table for GUI and headless exports.

The table's grid uses device-pixel hairlines, with the outer border inset and the final row boundary drawn only
once; scaled logical-width strokes otherwise disappear or become uneven at fractional zoom. Marker formatting
identifies coordinate lines at their source, so X and Y remain separate even for swept axes, harmonic and contour
markers. Each trace now has its own column in plot order, shared across marker rows; the Marker and X columns
stay fixed while overflowing trace columns scroll horizontally. Ordinary markers leave unrelated cells empty.
Exports measure and draw the complete table, including columns outside the on-screen viewport.
Rows are sorted by numeric marker index across traces. Adding a marker also reveals its row and owning trace
column, including on redo, because either can otherwise be outside the scrollable viewport.

The table context menu copies either one marker row or the complete table as quoted TSV. Trace isolation adds
a transient `HiddenByMarkerTable` overlay rather than writing `HiddenByControl`: a control-linked trace's live
visibility survives isolation, switching the isolated trace, and restoring or closing the table. The renderer,
axes and legend consume the combined hidden state.

The plot hover preview waits 120 ms after pointer movement, then picks the nearest visible trace sample in screen
space and draws its existing marker readout beside the pointer. The sample is held only in the draw operation; it is
not appended to a trace, selected as a marker, or saved. The idle delay keeps the point scan off the per-motion path.

## 2026-11-23 — Escape never reached the display; crosshair over plots; toolbar wraps

**Escape.** The workspace window binds Escape at Window level (`DisarmPlacement`), and a Window KeyBinding claims the
key before it is routed. #84 moved the display's Escape from a XAML KeyBinding (which runs before the window's) into
`OnKeyDown`, which returns on `e.Handled` — so in the application Escape disarmed nothing and deselected nothing, and the
canvas's own Escape branches were dead too. Headless hosts have no such window binding, so it passed there; UiSnapshot's
display host now binds Escape the same way. `DataDisplayView.OnEscapeTunnel` (tunnel, `handledEventsToo`) un-handles
Escape when focus is inside the view, so it routes as if the window had not claimed it: the focused control first, then
the view. The first press disarms every armed tool (`DisarmAllTools`: marker, drawing, magnifier); a press with none
armed drops the selection.

**Crosshair.** `PlotControl` sets `Cursor="Arrow"` locally, which beat the canvas's crosshair for an armed tool the
moment the pointer crossed onto a plot. `PlotContainerView` follows the display and sets `PlotControl.ToolArmed`; the
Table resize-cursor hover stands down while it is set.

**HB preset button.** The toolbar's Harmonic Balance button (and Open Harmonic Balance Plots on a result file) added the
labelled nets' voltages over one period through `waveform()` beside the spectrum and measures. Reported as plots nobody
wants. `HbPreset.Build` now makes the output spectrum and the measures table only; the button is "HB Spectrum" with the
Equalizer glyph (ChartBar is already the trace card's Statistics button). `waveform()` itself is unchanged.

**Toolbar.** #83 put the toolbar in a horizontal ScrollViewer, so a narrow window showed a scroll bar. It is a WrapPanel
now, as the layout editor's is; `WrapPanel.Toolbar` gets the same softened icon colour as `StackPanel.Toolbar`.

## 2026-11-23 — marker frequency editing shortcuts

Data Display key bindings for deletion, selection, clipboard and undo could run while a marker's
frequency text box had focus, deleting or cutting the selected marker instead of editing text.
Those commands now use the same text-focus guard as the canvas shortcuts. The frequency unit is
shown as non-editable right-hand content in the text box, and the marker tool glyphs inherit their
button or menu foreground rather than using fixed colours.

## 2026-11-23 — shape appearance and document export

Box and oval fills store ARGB colors, including opacity; stroke width and independent line
arrowheads are saved with each annotation. Oval picking follows the ellipse rather than its
bounding box; resize handles use the same corner gesture as rectangles.

Ctrl constrains both oval placement and corner resizing to equal width and height after grid
snapping. Resizing anchors the opposite corner, including for reverse-drawn ovals. Preview and
release read the modifier independently; a completed resize is one undo step. Moving an oval by
its body never changes its aspect ratio. DataDisplayGridSnapTests covers placement directions
and every resize corner in both stored coordinate directions.

Export Document is separate from numerical Export Data. PDF writes every tab as a page; PNG/SVG
write the active tab. Rich copy carries annotations in PDF, SVG, bitmap and JSON, including
annotation-only selections. Select All includes annotations; paste groups plots and annotations
in one undo step. Single-plot export intentionally stays plot-only.

## 2026-11-20 — canvas annotation selection

Data Display text and lines are tab-owned, not plot overlays. The canvas tunnels pointer presses
so an annotation over a plot can be selected before the plot starts a gesture. A line is picked
by distance from its segment, not its bounding rectangle. Dragging previews a replacement without
changing the saved document; release adds one undo command. The shared Properties dock edits the
same annotation records, and new lines start solid with dashed available in the inspector.

## 2026-11-11 — constant graph area, axis Step, Use display source, `.cddt` templates

**A rectangular plot's extra Y-label columns grow the CANVAS, not the margin.** `Plot.LabelColumnsOutside`
(transient, set by `PlotContainerViewModel` and by the headless `.cdd` render in `RenderDataDisplay`/`Snp`)
makes `SetAxesViewport` keep the plot box a one-left-column, no-right-axis plot has and express the margins
as fractions of a canvas `(1 + kL + kR)` times the plot's `Width`. `kL`/`kR` are stored on the plot
(`Left/RightLabelExtraFraction`) so the container and `PlotPlacement` read the SAME numbers the viewport was
built from. The container's `Left`/`Width` stay the plot box — what grid snap, move and resize act on — and
`ViewLeft`/`ViewWidth` are now the canvas (`CanvasLeftLogical = Left - LeftLabelExtraLogical`). Traps:
anything that treated `container.Left` as the canvas origin (default info-box and floating-legend placement,
`CanvasToLogical`) must use `CanvasLeftLogical`; the resize grip sits at the canvas's right edge, so the drag
divides by `1 + kL + kR`. Fonts scale with `min(canvas W, H)`, so widening is free for a wide plot; the
plot-versus X-label rows were NOT moved outside (growing height would scale every font up with it). Hosts
that do not widen their canvas (railRF, Model Composer, harmonicaRF, plugin plots) leave the flag off and
are byte-unchanged.

**Axis Step** is `Axes.XStep/YStep/Y2Step` (0 = automatic), applied at the end of `SetTicks` as the MAJOR
spacing (`XTick = step / MajorX`), linear axes only, ignored past `Axes.MaxUserSteps` lines over the window.
Persisted in `AxesConfig`, not written when zero.

**Use display source** (Plot inspector) rewrites the plot's saved form with every non-empty trace source set
to the `Selected` sentinel and puts it back through `RestorePlot`, the undo path — so it is one undo step
and reloads exactly the traces whose saved form moved. The "plot versus" X source is left alone.

**`.cddt`** is the `.cdd` format with sources detached (`DataDisplayTemplate.MakeTemplate`: every trace
source → `Selected`, X source → same as Y, aliases, selection and window geometry dropped). Opening one
selects the most recent run FIRST, then `DisplayWindowViewModel.LoadTemplateAsync` loads the tabs without
touching the selection, leaves `CurrentConfigPath` null and does not capture a baseline — so the new
display is unsaved and dirty. Shipped templates are `src/Ui/resources/cdd-templates/*.cddt` (network
S-parameter traces, so they read a Touchstone file and a simulated run alike); user templates live in the
`.canl` templates folders (`TemplateManager`). `.cddt` is a registered document type on all three platforms
(`Info.plist`, `circuitRF.wxs`, the Linux mime file and both `MimeType=` lines) and a tree kind of its own
(`NodeKind.DataDisplayTemplateFile`): every route — the OS, the tree, `OpenDocumentByPath` — makes a new
unsaved display, and the row has no Save or dirty mark because the file is never the open document.

## Owner report, 2026-09-11 — the polar plot offered far-field metrics it cannot draw

A trace card on a polar plot listed the whole of a far-field run's `farfield` group — 22 rows on the
`PatternFixture` solve — of which **7** can actually be drawn there. The other 15 are per-frequency,
per-port quantities: the directivity, the gains, the efficiencies, TRP, peak EIRP, the power budget,
the beamwidth. Picking one gave a trace labelled `<invalid>` and an empty disc.

**It is the same defect ANT-10's own round fixed on the 3D surface, one plot kind over, and it is
fixed with the same mechanism rather than a second one.** A pattern plot's compass is the trace's
own swept axis — `Trace.BuildCubePath` refuses with `PatternAxisInvalid` when
`PolarPatternAngle.TryDegreesPerUnit` says the X axis is not an angle — so the question the picker
has to ask is whether the cube has an angle axis at all. `SurfaceResolve.DisabledReasonOn` already
asked exactly that for the surface and was the only shape gate the picker had; the polar half was
missing, so `_parent.PlotType is Polar` fell through to the KIND gate alone (`isComplexPlot`), which
in dB radial mode is off — and everything was offered.

**One axis, not two, and that is the whole difference from the surface.** A cut is a single plane: a
cube carrying only θ has a cut in it and has no surface. `PolarPatternAngle.TryFindAngleAxis` is the
one-axis sibling of `SurfaceResolve.TryFindAngleAxes`, over the same
`TryDegreesPerUnit` test the trace itself applies, so the picker and the picture cannot disagree
about what an angle is. `TraceRowViewModel.ShapeReasonOn` picks between the two by plot kind and is
now what both cube paths call — the ordinary cube loop and `AddNetworkParamElementItems`, whose N²
S(i,j) rows are functions of frequency and are greyed on a pattern plot for the same reason.

**The gate is asked only in the dB RADIAL MODE.** A linear polar plot is a locus in the complex
plane — its angle is the value's own argument, not an axis — so an angle axis means nothing there
and `RealOnComplexPlotReason` stays its gate, unchanged. `PolarRadialIsDb` already rebuilt every
row's picker when the mode moved, which is why nothing new had to be wired for the switch.

**`BeamwidthDeg` is the one cube that lands on the length rule, and it is a real case rather than a
hypothetical.** ANT-5 publishes it per CUT, so a run with a single cut plane gives it a `cut` axis
of length 1 — an angle axis by name and unit, with one sample on it. The renderer happily puts one
dot on the disc; the picker greys it, on the same `Length < 2` rule the surface finder applies,
because a dot at one bearing is not a pattern. That is the only place picker and renderer
deliberately part company, so the refusal is worded **"this one is not swept over an angle"** rather
than "has no angle axis", which would be untrue of exactly that cube, and
`EveryGreyedCubeIsOneNoChoiceOfAxisCanDraw` asserts the case **by name** rather than leaving it as an
unexplained gap in a count.

**What is NOT part of this.** The default slice still puts `freq` on X for every cube, so picking
`farfield.U` on a pattern plot still opens `<invalid>` until θ is promoted to X in the axis-role
editor. That is a separate defect — a default, not an offering — and greying rows does not touch it.
The derived network metrics keep their own gate too: a stability circle is still offered on a
dB-radial polar plot, where its Γ-plane disc is not the disc being drawn. Both are worth a look and
neither was reported.

Gate: `tests/Ui.Tests/DataDisplay/AntennaFeedbackRound4Tests.cs` — the rule over a real solve's own
group, the real trace card against a real loaded file in all three modes (dB polar / linear polar /
rect), the radial-mode switch, and the measured agreement: every cube resolved on every one of its
axes as X, against a real dB-radial plot, with "draws a curve under some choice" required to match
"is offered" exactly.

## Owner report, 2026-09-11 — a marker read its impedance in decibels

A marker on S(1,1) in a Rect plot printed "impedance=… dB ∠…° Ω" — a decibel impedance, which is not
a quantity, with the Ω right there saying so. The flyout offered no way to correct it either.

**One line, and the cause is a shared formatter reading the wrong setting.** `Trace.FormatImpedance`
spelled the value with `Marker.FormatComplex` — the marker's Γ/S format, which a marker takes from
the TRACE's y-axis, and a Rect S-parameter trace is plotted in dB. `Marker.FormatImpedanceComplex`
already existed for exactly this and was already used by the contour path's "Z=" row; the network and
cube-bound readouts now call it too, which is the one place they share.

**The Rect plot that shows the row is the CUBE-BOUND one**, which is to say a run's own S cube —
`MarkerShowsImpedance` asks a cube-bound trace only whether it is a reflection element
(`IsCubeReflectionElement`) and never looks at the y-axis, while for a plain network trace it also
requires `YAxisIsComplexValue`. So the reported case is the ordinary one: simulate, plot S(1,1) in
dB, drop a marker.

**Why a second format property rather than one.** An impedance is not the quantity the trace plots,
so it does not follow the trace's spelling: on a Smith chart the value is read in magnitude/angle and
the termination still wants R+jX, which is the number that goes into a matching network.
`MatrixFormatImpedance` defaults to RI and was carried, copied and persisted-in-name-only until this
readout actually read it.

**The Rect plot is precisely the case that had no control.** `ShowFormatSelector` hides the Γ/S combo
on a Rect plot, correctly — the plotted value there is scalar. So the impedance selector is a second
gate (`ShowImpedanceFormatSelector`), shown wherever an impedance row is actually PRINTED: a contour
marker, or any reflection marker on any plot type. Sharing the first gate would have left the
reported case exactly as it was.

`MatrixFormatImpedance` now round-trips through `MarkerConfig`; its default there is RI, so a `.cdd`
written before the field existed loads as what the marker itself defaults to. Gate:
`tests/Ui.Tests/MarkerImpedanceFormatTests.cs`. The five pre-existing Z0 tests that asserted the
readout string spelled their expectation with `FormatComplex`; they spell it with
`FormatImpedanceComplex` now and still pin the VALUE, never the formatting.

### The three controls share one row, and two Fluent ComboBox traps came with it

Format, Impedance format and Norm Z were three full-width rows on a 250 px flyout; they are one row
now, with the combo boxes narrowed from 72 px to 34 px — as wide as "mA" / "RI" / "dB" needs, the
chevron already being templated away. A horizontal `StackPanel` rather than a `Grid`: each of the
three has its own visibility gate and they are independent (a Rect plot hides the Γ selector and
keeps the other two), and a StackPanel drops the spacing of a collapsed child where an `Auto` column
would leave its gap behind.

**Both traps were read off the live template tree, printed from a headless render of the real view** —
`Border 'Background' minW=64 bounds=-15,0,64,22` inside a 34 px combo said everything at once.

* **A style cannot lower `ComboBoxThemeMinWidth`.** The theme puts `MinWidth="{DynamicResource
  ComboBoxThemeMinWidth}"` (64) as a LOCAL value on the template's `Border#Background`, and a local
  value beats every style setter — so `ComboBox /template/ Border#Background` is inert. Below 64 px
  that border measured 64 and, Stretch-aligned in a smaller slot, was arranged **centred**: x = -15,
  width 64, both side strokes outside the control. Hence a box with a top and a bottom and no sides.
  The `DynamicResource` is the seam that does work — the key is redefined in the flyout's own
  `Resources`, which reaches the binding through ordinary lookup and touches no other ComboBox.
* **Hiding the chevron does not reclaim its column.** The template grid is `1*,32`, so at 34 px the
  selected item was allotted 0 px and the box read empty. Spanning the content across both columns
  fixes it — but the grid's own child is the `ContentControl` named **`ContentPresenter`**, and the
  `PART_ContentPresenter` name belongs to a presenter INSIDE it. The pre-existing
  `Grid.ColumnSpan` setter aimed at the `PART_` name had therefore been setting it on nothing; at
  72 px there was enough left-over width for nobody to notice. **`PlotInspectorView.axaml` carries
  the same inert selector** and is left alone — its combos are wide enough that the only cost is 32
  px of unused content width.

Neither failure is loud — the symptom is a picture — so
`tests/Ui.Tests/MarkerEditorFlyoutLayoutTests.cs` holds the row and both overrides.


## Owner report, 2026-09-09 — every plot honoured the dataset aliases except the Smith chart

A `.cdd` with two aliased sources ("Edge Port", "Internal Port") rendered those aliases in every Rect
plot's Y-axis label and the raw file stem in the Smith chart's.

**The alias resolution was never the problem — the ORDER was.** The two label paths are not the same
mechanism and only one of them is recomputed per frame:

* A Rect plot's Y label is drawn INSIDE the Skia canvas. `PlotControl.Render` builds its own
  `aliasFor` delegate from the live library on every frame, so the label picks an alias up whenever
  one exists, however late it arrives.
* Smith and Polar labels are EXTERNAL strips. `PlotContainerViewModel.UpdateLabelStrips` computes
  them once and caches the result on `LabelStripViewModel.AutoLabel`; `AxisLabelControl` renders that
  string and falls back to `Trace.Description` — the file stem — when it is null.

The container's constructor calls `UpdateLabelStrips()`, and at that moment `Library` is still null:
it is set by the OBJECT INITIALIZER, which runs after the constructor body (the existing comment on
`OnLibraryChanged` says exactly this, about the subscriptions). So `aliasFor` returned null and the
strips were built from file stems. Nothing rebuilt them afterwards — the two subscriptions wired in
`OnLibraryChanged` fire on a LATER library mutation, and reopening a `.cdd` performs none.

Reopening a `.cdd` is precisely this shape: `LoadPlotContainerConfigAsync` loads every source, stamps
every alias, and builds the whole `Plot` — traces and all — BEFORE constructing the container. The
plot therefore had its final trace list at the one moment the labels were computed without a library.

`OnLibraryChanged` now rebuilds the strips against the library that has just arrived. Gate:
`tests/Ui.Tests/SmithLabelStripAliasTests.cs`, which builds the container in that same order and
covers Polar as well — it goes through the identical path and was wrong for the identical reason.

## Owner report, 2026-09-08 — the WSProbe metric picker read as an ellipsis

`TraceDataItem`'s WSProbe constructor built one string and used it for both jobs:
`Label = "{Name} — {Description}"`, with `TooltipText` falling back to it. `Description` is the
document's full wording INCLUDING its citation, so the picker offered
`LG_MGR — general feedback theorem, reverse (Eq. 104)` in a combo box a few inches wide sharing its
row with four other controls. What arrives is `LG_MGR — general feedback t…`: the half that is
trimmed is the half that distinguishes it from `LG_MGF`, and the citation that survives in a wider
card is a pointer into a document nobody is holding while choosing from a list.

**`WspMetricInfo` carries a `Short` beside its `Description` now**, and `TraceDataItem` exposes
`PickerText` — `"{Name} — {Short}"` for a probe metric, and `Label` for every other kind of item, so
one property serves the two combo-box item templates that draw a `TraceDataItem` (the Y picker and
the X picker of a "plot versus" row).

**`Label` is deliberately unchanged, and that is what keeps the tooltip complete.** It is the item's
IDENTITY as well as its text: `TooltipText` falls back to it, and the documentation fixtures
(`DocWsProbeFixtures.PickWsp`, `DocDataDisplayFixtures.WspMetricLabel`) choose a metric by matching
it. Shortening `Label` would have shortened the tooltip with it — and the tooltip is the one place
the full wording and its citation still have to appear. The picker is where a line that long stops
being readable, not where the information stops being wanted.


## The instrumented report arrived, and it excluded the read it was built to catch (2026-09-02)

Third round of the field `IndexOutOfRangeException` (Windows, da-DK, 1.0.0-beta.8 — the release
carrying the previous round's containment). Three crash trails, same shape every time:

```
trace resolve FAILED: plot=Smith cube='SP1.S' expr='SP1.S[:, 1, 1]'
shape=[freq[601] x i[1] x j[1]] kind=Complex
slice=[freq:KeepAsX:0, i:PinToIndex:0, j:PinToIndex:0]
— IndexOutOfRangeException: Index was outside the bounds of the array.
```

**The note did its job and eliminated its own prime suspect.** The cube is well formed and the
slice is in range on its face — and `DataCube.Slice`'s `RequireShapeConsistent`, which shipped in
this very build, did **not** fire. A malformed cube would have thrown `InvalidOperationException`
naming the shape; an out-of-range slice argument throws `ArgumentOutOfRangeException`. So the throw
is somewhere in `SetCubeDataFromCore` OTHER than the read that three rounds of analysis assumed,
and the note recorded every field except the one that would say where.

**Excluded this round, by measurement rather than by argument:**

- **Trace state.** ~5,000 resolves over the reported shape: 2 port counts × {S, Z, Y} × 4 plot
  types × 9 transforms × Z0-override on/off × two Z0 values × all 27 role combinations of the three
  axes, plus a 1- and 2-port placeholder SNP. No `IndexOutOfRangeException`.
- **The gesture.** Eight plots driven end to end through the real `DataSourceLibraryViewModel` and
  `PlotInspectorViewModel.AddTrace` against a 601-point 1-port `.npy`, three traces each, every one
  cycled S→Z→Y→S through `TraceRowViewModel.MatrixType`, with every plot re-resolved after each
  step (what a re-run does). Clean.
- **A torn X/value pair.** A probe throwing on `xValues.Length != values.Length` inside
  `Trace.SetCubeData`, run across the whole UI suite (10,904 tests): never fires. Nothing in the
  repository builds one.
- **A threading race.** Every `DataSet` the Data Display loads is built inside `Task.Run` and
  assigned after the `await`, on the UI thread; nothing mutates a live `DataSet` off-thread. The
  lazy `Z`/`Y` materialisation in `DataSourceEntryViewModel.Data` does mutate a group dictionary,
  but only from the UI thread.

**"The other three plots still work" is not evidence that they were healthy.** The reporter observed
that after the 4th plot went `<invalid>`, plots 1–3 still toggled between graph types. A plot-type
toggle rebuilds geometry from the trace's CACHED `_cubeXValues`/`_cubeComplexValues` and never
re-touches the `DataSet` (`Plot.SetPlotType` → `BuildPath`). The first thing that re-resolves them
all is the next run — and the trail shows exactly that: one failure before the re-simulate, nine
immediately after it. Every trace was already broken; only one of them had been asked.

**So the stack is now recorded**, along with the branch-selecting state the first note omitted:
the slice's narrowed-range and label fields (a narrowing lives beside the pin index, not in it, so
it was previously invisible), `Transform`, `Z0` and the override flag, the versus spec, the family
and marker counts, the source file name, and the whole group's cube inventory with shapes and
kinds. Held by `TraceResolveContainmentTests`.

**Two genuine defects found while looking, neither able to explain the report on its own:**

- **Four cube reads in `Trace` bounds-checked the index against `_cubeXValues.Length` and then
  indexed `_cubeComplexValues`/`_cubeRealValues`** — different arrays (`BuildCubePath`,
  `CubeScalarAt`, `FormatCubeCell`, `FormatCubeCellForMarker`). A pair that ever disagreed would
  throw a bare `IndexOutOfRangeException` from a guard that reads as correct. They now share
  `CubeSampleCount`, the shorter of the two, so a torn pair draws the samples it has.
- **`Trace.DerivedGammaReferenceZ0` indexed `[0]` of an empty array** when `Data.Ports == 0` — the
  `Math.Clamp` above it cannot express "there is no port", so it clamps to 0 and reads off the end.

The reporter's own hypothesis — a race in the custom S/Z/Y control — is aimed at the right kind of
thing: that control is `IconSelectButton`, which has already had one re-entrancy defect of exactly
this family (see the Match round-7 note), and it still publishes its choice through
`Dispatcher.UIThread.Post`, i.e. onto a later turn, when the row it belonged to may have been
rebuilt. But a deferred `MatrixType` write can only rewrite `CubeName` between `S`/`Z`/`Y`, and
every trail shows the cube it was actually asked for. It is not ruled out as a *trigger*; it cannot
be the *throw*.

## A narrowed X range survives being written down (2026-09-01)

`AxisSlice` carries six fields. `AxisSliceConfig` carried three, written and read by two
hand-maintained field lists a couple of hundred lines apart in `DataDisplayViewModel` — so
`RangeStart`, `RangeEndExclusive` and `Label` were dropped on every `.cdd` save/load. A trace typed
as `SP1.S[10..50, 1, 1]` came back as the whole axis.

**It was invisible rather than merely wrong.** A trace with both `CubeName` and `Slice` set resolves
through the SLICE, never through `Expression` (`SetCubeDataFrom`'s `singleCube` branch) — so the
card went on displaying the typed `[10..50, …]` while the plot drew all 101 points. Nothing
disagreed out loud.

**There were two halves, and fixing only the persistence would have looked like a fix.**
`Trace.BuildPickerExpression` rendered every `KeepAsX` axis as a bare `":"`, so anything that
regenerates the spec text from the slice — an S/Z/Y toggle, a signal reselection — threw the
narrowing away mid-session with no edit by the user. It now emits `a..b`, the same end-exclusive
spelling `SliceTokenParser` reads back. (The "a single whole-axis X reads bare" shortcut just above
already excluded `IsNarrowedRange`, so half of this was anticipated; the `parts` mapping below it was
not.)

**The mapping now lives in one place**, `AxisSliceConfig.From`/`ToSlice`, next to the DTO — two
hand-written field lists that must agree is what produced the bug.

**`RangeEndExclusive` defaults to −1 and must.** −1 means the whole axis, which is `AxisSlice`'s own
default and therefore what every `.cdd` written before the field existed has to read back as. Letting
it default to 0 would be far worse than the bug: 0 is a legal EMPTY range, so every restored narrowed
trace would load with no points at all. Held by
`NarrowedSliceRoundTripTests.ACddWrittenBeforeTheseFieldsExisted_StillMeansTheWholeAxis`.

Also restored: a pinned axis's net-name `Label`, so a reloaded spec reads `V[:, "X1.drain"]` again
instead of falling back to a bare index. Same defect, same three-of-six DTO.

## A trace that cannot be resolved says so; it does not end the session (2026-09-01)

Reported twice from the field (Windows, 1.0.0-beta.6 then -beta.7, not reproducible on macOS or on
Windows under emulation): adding a trace to a second Smith plot after a 1-port S-parameter run
terminated the application with a bare `IndexOutOfRangeException` out of `DataCube`'s gather, on the
stack `AddTrace` → `TrySetCubeData` → `SetCubeDataFrom` → `DataCube.get_Item`.

**Why the root cause is still open, and why containment is the right move anyway.** The cube and the
slice arguments are both excluded, provably and on the shipped binary — the analysis is in
`src/RfCore/RESOLVED.md`. What is NOT in doubt is the consequence: the user loses an unsaved
workspace over a curve. And that is out of proportion, because **every foreseen way this resolve can
fail already has a defined non-fatal outcome** — a missing source, a missing cube, a wrong rank, an
unparseable spec and a mismatched versus-X all end as `<invalid>` on the trace card, which is the
whole shape of `SetCubeDataFrom`. An unforeseen failure had no reason to be the one exception.

`SetCubeDataFrom` is now a wrapper over `SetCubeDataFromCore`. On any exception it marks the trace
invalid exactly as the foreseen failures do, and writes ONE crash-trail line naming what the next
report needs and this one lacked entirely:

```
trace resolve FAILED: plot=Smith cube='SP1.S' expr='SP1.S[:, 1, 1]' shape=[freq[101] x i[1] x j[1]]
kind=Complex slice=[freq:KeepAsX:0, i:PinToIndex:0, j:PinToIndex:0] — <Type>: <message>
```

Two deliberate choices in that line. It is written **only on failure** — a note on every resolve
would flood the ring-buffered trail on every redraw and destroy the thing that makes it useful. And
every step of building it is individually guarded (`DescribeCubeResolve`), because it runs when
something is already wrong and a diagnostic that throws is worse than none.

This is containment plus instrumentation, **not a fix** — it converts an unexplained fatal crash into
a named, non-fatal, self-describing one. Held by `TraceResolveContainmentTests`.


`CLAUDE.md` in this directory was getting bloated from per-brief write-ups. Going forward, a
completed brief's detail lands here instead; `CLAUDE.md` stays for durable, still-true
conventions only. See the root `CLAUDE.md`'s own note about `src/Ui/HISTORY.md` for the same
pattern applied at the `src/Ui` level.

## A complex-reference Smith marker that read as wrong, and one that was (2026-12-03)

**Reported (issue #100):** an L-C-L match with Term1 at `Z = 57+j19 Ω` and Term2 at 50 Ω, compared
against another simulator. The marker at the match read `S(1,1) = -34.55 dB`, `impedance=58.9-j20.05 Ω`
where the other tool read `|S11| = 0.005`, `impedance = 49.6+j0.3`.

**The S-parameters were right.** The engine's wave path is Kurokawa power-wave (`S11 = (Zin - Z0*)/(Zin + Z0)`).
The two Smith screenshots, overlaid on each other and on an ideal-L/C `circuitrf sparam` run of the same circuit, lie on
one curve, and the ideal run's 1 GHz S11 (0.292+j0.360) is the power-wave value to every digit.

**The two "impedance" rows are different quantities.** circuitRF's is Zin looking into port 1 with port 2 terminated in
its own reference: `Z = (Z0* + Z0·S11)/(1 - S11)` inverts S11 against the same Z0 that formed it, so the answer does
not depend on port 1's reference at all. On the ideal circuit at 2.44 GHz it reads 72.72-j23.17 Ω with Term1 at
57+j19 Ω and at 50 Ω alike. The other tool reads the chart point against 50 Ω, `50·(1 + S11)/(1 - S11)`, which is Zin
only when port 1's reference is 50 Ω: 63.79-j3.66 Ω at 57+j19, 72.72-j23.17 Ω at 50. Its own S11 (0.005∠140.5° at
57+j19) inverted circuitRF's way is 56.56-j18.64 Ω, against circuitRF's 58.9-j20.05 Ω: a VSWR of 1.05. That residue
is the markers' frequencies (2.440 against 2.442 GHz; 2 MHz moves S11 about 0.002 near the null, a tenth of the gap)
and the two tools' part models. Port 2's reference does not enter the readout; inverting against it would have read
51.7-j0.9 Ω.

**A stray `1` after the angle (`-34.55 dB ∠-28.35° 1`).** `Trace.ValueUnit` uses `"1"` as its own mark
for a ratio. The cube-name path passes it through `WithTransform`, which turns it into `dB` or nothing,
but the expression path (`SP1.S[:, 0, 0]`, a Smith trace with no transform) returned it unconverted. The
getter now maps `"1"` to no unit, whatever the path.

**And one that WAS wrong, found by the headless reproduction.** `circuitrf sparam -o` writes S and Z0
in the DEFAULT group, yet a trace naming `SP1.S` still resolves and plots against that file (`circuitrf
plot --trace cube=SP1.S`, or a display re-pointed at a CLI result). It matched no picker item, so
`TraceRowViewModel.RebuildSignals` took its final branch and cleared `SourceZ0PerPort`. The plot was right
and the marker read 64-j3.7 Ω, the 50 Ω reading, for a port that looks into 72.7-j23.2 Ω. This is the
2026-08-31 symptom by a third route. When nothing matched, the card now stamps from the trace's own
source through `TraceResolve.StampSourceZ0FromCube` before clearing.

Gate: `Z0ComplexPortMarkerTests.GroupQualifiedCubeName_OverADefaultGroupFile_KeepsThePortReference` (fails
with the new branch disabled). Also `RunDisplayHbPresetTests.ValueUnit_IsSaidOnlyWhenKnown` gains `SP1.S[:, 0, 0]` → no unit.

## A reflection marker read 50 Ω against a COMPLEX port reference (2026-08-31)

**Reported:** a Term at `Z = 5+j100` driving a 1-port `Z = 5-j100` is a perfect power-wave match, so
`S(1,1)` plotted at the Smith centre — correct. The marker's info box, however, said
`impedance=50+j0 Ω` instead of the `5-j100` the port actually looks into. The owner's first read was
that the Kurokawa mapping was being applied wrongly for a complex reference.

**It was not the arithmetic.** `Trace.FormatImpedance` computes `Z = (Z0* + Γ·Z0)/(1-Γ)`, the exact
inverse of `Γ = (Z - Z0*)/(Z + Z0)`, and for `Γ = 0` that is `conj(Z0)` — the right answer for any
reference, real or complex. It was simply handed 50 Ω: the trace's `SourceZ0PerPort` array had been
cleared, and `Trace.MarkerReferenceZ0` then falls through to the trace's own `Z0`, whose default is
50 Ω.

**An ORDERING bug between the two view models.** `PlotInspectorViewModel.TrySetCubeData` stamps the
per-port references (via `ResolveNetworkParamCube`); `TraceRowViewModel.RebuildSignals` then cleared
them for **every** cube-bound trace. `RebuildSignals` runs *after* the stamp on both paths that
matter:

- the row VM's own **constructor** — so every `.cdd` load, plot-type switch, undo/redo and paste;
- `OnLibraryChanged`, which stamps every trace and then calls `RefreshDataSources()` on every row —
  so every post-run refresh.

Hence a correct plot with a wrong readout, and hence a symptom that "healed" the moment the user
touched the picker (the signal-change path ends in a `RebuildAndNotify`, which re-stamps).

### Why the plot could not reveal it

The circuit is a zero-length thru: `S11 = (Z2 - Z1*)/(Z1 + Z2)`, which is 0 both at the ports' own
conjugate references AND at any uniform reference. So the dot sits at the centre either way, and the
marker readout was the only observable that differed. Any investigation that trusts the chart to
disambiguate the reference will chase the wrong half.

### The fix

`PlotInspectorViewModel.StampSourceZ0FromCube(ds, trace, cubeSpec)` is now the single stamping site
(`ResolveNetworkParamCube` calls it), and `RebuildSignals` **re-stamps** a cube-bound
network-param trace from its own group's `Z0` cube instead of nulling it. Only a genuinely
non-network-param cube (or no matching item at all) still clears.

Second half, same site: with Override off, `Trace.Z0` is documented as a read-only MIRROR of the
source's port-1 reference, but nothing on the load path re-seeded it — a `.cdd` persists whatever
the box last held. A display authored before the port became complex reloaded showing 50 Ω, and
ticking Override would then have renormalized to a value the user never typed. `RebuildSignals` now
calls `SeedZ0FromSource()` after a successful stamp when Override is off.

Gate: `tests/Ui.Tests/Z0ComplexPortMarkerTests.cs` (7 tests; 4 fail without the fix). The oracle is
hand-computed and reference-independent — `Γ = 0` at reference `Z0` is `conj(Z0)`, full stop.

### Two unrelated defects found while reproducing this, NOT fixed here

- **`RfCore/TouchstoneIO.cs:322-328`** emits `! NOTE: Original data had complex Z0.` on *every*
  non-strict export regardless of the actual Z0, and prints `snp.Z0` — one uniform value — once per
  port, so a genuinely per-port run is misreported (port 2's `5-j100` printed as `5+j100`). `SNP`
  carries a single reference by design, so the per-port note cannot be made truthful without the
  caller's array. The option line also keeps only the real part (`# GHz S RI R 5`), so a Touchstone
  round-trip of a complex-referenced run silently loses the reactance.
  **Both halves fixed 2026-09-07 (AUT-9 R-aut9-2).** `SNP` gained `Z0PerPort`, which is what "the
  caller's array" turned out to mean; the note is conditional and says which of the two things is
  true; and a complex reference now travels in a note of its own and is read back, so the reactance
  survives the round trip. Nothing is renormalized — `src/RfCore/RESOLVED.md` records why the
  obvious fix was the wrong one.
- **`Trace.FormatImpedance` formats with `Marker.FormatComplex`, not `FormatImpedanceComplex`** — so
  the S-parameter impedance readout ignores `MatrixFormatImpedance` and can print an impedance as
  `40.01 dB ∠-87.14°`. The contour path (`Trace.cs`, `ContourImpedance`) uses the right one.

## Every derived trace vanished when the analysis was re-run (2026-08-29)

**Reported:** after re-running the S-parameter analysis, the Max Gain trace disappeared from the
Data Display — then the same for the stability circles. The owner's own read was right: it was
because they are derived-parameter traces.

**It hit derived traces on a SIMULATED source only, and every one of them** — stability circles,
MaxGain, µ, µ′, K, |Δ|, passivity, group delay. Ordinary S(i,j) traces on the same source
survived, which is what made the symptom look metric-specific.

`PlotInspectorViewModel.OnLibraryChanged` sweeps out traces whose source has left the library, and
built its "still here" set from `entry.Snp` alone. **A simulated run has no `Snp` by design** — its
S cube goes through the cube path, which can carry a swept axis an SNP structurally cannot — so its
derived traces bind to the entry's narrow `NetworkView` instead. Reading `Snp` alone made every
such trace look orphaned, and the first `LibraryChanged` after a run deleted it outright. An
ordinary S(i,j) trace on the same source is cube-bound and takes the path-keyed branch, so it was
never in scope.

`LibraryChanged` fires on every re-run: `WorkspaceViewModel.RefreshOpenDataDisplaysAsync` →
`ReloadChangedAsync` → `ReloadAsync` → `RefreshNpy` → the event. So the deletion was reliable, not
intermittent.

### Two halves — fixing only the first would have hidden a second bug behind it

1. **`OnLibraryChanged` now reads `Snp` AND `NetworkView`.** That is the deletion itself.
2. **`RefreshNpy` refreshes the `NetworkView` in place** rather than discarding the instance, via
   the new `RefreshNetworkViewPreservingIdentity`. It used to do `_networkView = null;
   _networkViewBuilt = false;`, so the next access handed out a **new** SNP — and a live trace still
   holds the old one. With only fix 1, the trace would have stopped disappearing and started
   quietly drawing the PREVIOUS run's data, which is worse than a visible deletion. This is exactly
   the guarantee `RefreshTouchstone` already makes for `Snp` ("the SNP instance identity is
   preserved so existing trace bindings survive"), applied to the other view of the same idea; both
   the stale-sweep and the picker's `alreadyApplied` test are reference comparisons.

   A rebuild that comes back null means the reloaded source genuinely stopped being network-shaped
   (S cube gone, or a sweep axis made it rank 4). The view then stays null and the bound traces are
   correctly stale — the sweep should remove them.

### Gates

`SimulatedSourceNetworkMetricsTests` gained a 5-case theory covering the derived kinds across both
plot geometries — rect metrics assert on `Points`, circles on `StabilityCircleCentres`, since a
circle trace draws into neither of the other's storage — plus
`ReloadingASimulatedSource_KeepsTheNetworkViewInstance`, which re-runs onto a **different frequency
grid** so "same instance" cannot be confused with "nothing was refreshed". All five fail on the old
code by deleting the trace; the identity test fails by handing back a new SNP.

### The site that actually caused the reported symptom — `OnSelectedDataSourceChanged`

The three fixes above were all real, and none of them was the one the owner was hitting. It took
driving the owner's own `.cdd` through the real load path to find it, and it lives in
`DataDisplayViewModel.OnSelectedDataSourceChanged`:

```csharp
if (!t.IsCubeBound)
    t.Data = _library.SelectedEntry?.Snp ?? SNP.CreateBroken(t.SourcePath ?? "");
```

Every trace whose `SourceRef` is the "Selected" sentinel is re-pointed here. For a simulated source
`SelectedEntry.Snp` is null, so each derived trace was handed **`SNP.CreateBroken` — a zero-port
SNP**. `BuildDerivedPath` clears its geometry and returns immediately below two ports, so the trace
went blank; and because that placeholder belongs to no library entry, the next `LibraryChanged`
swept it out of the plot for good.

**This fires on every re-run**, because `WorkspaceViewModel.RefreshOpenDataDisplaysAsync` finishes
by re-selecting the datasource it just reloaded. Reproducing it needed that third step: a test that
called `ReloadChangedAsync` alone passed while the product was still broken.

**`DataSourceRef.Selected` is the literal string `"run.npy"`.** Reading the owner's `.cdd`, the
traces' `"SourcePath": "run.npy"` looks like a stale file name beside a `SelectedDataSource` of
`"S-Param.npy"` — it is not, it is the sentinel, and every trace in that file carries it. Naming a
test fixture `run.npy` also silently makes it the sentinel, which cost a debugging round.

### A third site, same shape — and leaving it was the wrong call

`TraceRowViewModel.RebuildSignals` re-finds a trace's entry with the same `e.Snp == _trace.Data`
test, which never matches for a simulated source. This was initially recorded as cosmetic on the
argument that `_suppressDataCallback` is set around the assignment, so the trace could not be
rebound. **That was wrong, and the owner found it immediately:** with the deletion fixed, Max Gain
stopped disappearing and instead turned into S(1,1) on pressing Run — the fallback
`SelectedSignal = match ?? AvailableSignals.FirstOrDefault()` re-pointed the card at the first
signal in the group, and the trace followed. The lesson is the plain one: reasoning about a
suppression flag is not evidence about what a rebuild does. The gate now asserts on
`row.SelectedSignal?.Derived`, not just on the trace surviving.

The lookup now asks about `NetworkView` as well, mirroring the `Entry.NetworkView ?? Entry.Snp`
order the bind in `OnSelectedSignalChanged` uses, so it resolves the very object the trace holds.
The `matchEntry.Snp!` dereferences below it become one `matchView` local; for a Touchstone entry
`NetworkView` **is** `Snp` — including a broken one — so the missing-file (`IsEmpty`) branch is
reached exactly as before. `CubeBoundTraceOnSimulatedSource_KeepsItsCardSelection_AcrossARerun`
guards the path that was already correct.

### Four sites, one mistake

`Snp` read as if it were the only view of a source, in four places that each had to ask
"which SNP does this trace hold?":

| Site | Effect when wrong |
|---|---|
| `PlotInspectorViewModel.OnLibraryChanged` | derived trace swept as stale, deleted |
| `DataSourceEntryViewModel.RefreshNpy` | new NetworkView instance each reload → same sweep |
| `TraceRowViewModel.RebuildSignals` | card falls back to S(1,1), trace follows |
| `DataDisplayViewModel.OnSelectedDataSourceChanged` | trace's Data replaced by a 0-port broken SNP |

Plus the `.cdd` loader (`snp = libEntry?.Snp`), which dropped derived traces on open — the fifth.
All five now use the same `NetworkView ?? Snp` order the picker's bind established. Each was
verified load-bearing by reverting it alone against the `.cdd` gate.

**The lesson for the next one of these:** the first three were found by reading code and confirmed
with synthetic fixtures built through the picker, and each looked like the whole answer. The one
that mattered turned up only when the owner's real artifact went through the real open-and-re-run
sequence. `DerivedTraceRerunFromCddTests` exists to be that path, and it mirrors
`RefreshOpenDataDisplaysAsync` step for step, re-selection included, precisely because leaving that
last step out is what made an earlier version of it pass over a broken product.


## MAG/MSG was 2× too large in dB, and the transform combo is a mislabel (2026-08-29)

**Reported:** a modelled BJT's Max Gain trace read about twice the datasheet's Gms, and the trace
card's transform combo — which auto-selects dB20 for a Max Gain trace — produced a *different*
number when switched to None.

Two separate things, one a real numeric bug and one a naming/plumbing defect.

### 1. `RFNetwork.MaxGain` returned 20·log10 of a POWER ratio

MAG = |S21/S12|·(K−√(K²−1)) and MSG = |S21/S12| are **power** gains, so dB is 10·log10. The
function used 20·log10, so every MAG/MSG the Data Display drew — plot, marker readout and Table
cell alike, since all three share `NetworkMetrics` — was exactly twice its true dB value. A vendor
data set for a small-signal RF bipolar transistor at 3.5 V / 5 mA reads 22.55 dB at 1.8 GHz where
its own data sheet says 11.27 dB.

**Nothing caught it because every existing assertion compared MaxGain to MaxGain** — the SNP path
against the matrix path, the renormalized reference against the raw one. A factor wrong in both
halves cancels identically. The new gates use an oracle that never touches the formula:

- **The unilateral limit is exact.** With S11 = S22 = 0 and S12 → 0, K → ∞ and the whole expression
  collapses to |S21|² — which is the transducer power gain of that matched two-port, a quantity
  defined without reference to K or to |S21/S12|. So MAG in dB must come out at 10·log10(|S21|²),
  i.e. the familiar 20·log10(|S21|). That is `MaxGain_UnilateralMatchedTwoPort_…`.
- Its tolerance is set by how far S12 is from zero and by the cancellation in K−√(K²−1) at
  K ≈ 1.7e4, not by the code under test; 4 decimal places is three orders inside the 2× error.
- A second gate pins the scale on a realistic conditionally-stable amplifier so the guard is not
  anchored only at a degenerate corner.

### 2. The trace card's transform combo does not transform a derived trace

For a network-metric trace the combo is not applied to anything. `Trace.BuildDerivedPath` plots the
`NetworkMetrics` value directly and never consults `YAxis`; `DataPointScalar` explicitly returns the
derived value untransformed (its comment says so). The dB20 entry that appears for Max Gain is set
by the `Derived` setter as `YAxis = Db` and only ever reaches two places: the trace label, which
becomes `dB(Max Gain)`, and a new marker's default `MatrixFormat`. It is a **unit annotation wearing
a transform's clothes** — the value was already dB before the fix and still is after it.

That makes changing it actively harmful rather than merely inert. `CubeTransformToYAxis` maps
None/dB10/dB/Conj → `DependentVarFormat.Complex`, and `GetMarkerValString` branches on
`YAxis == Complex` into `Marker.FormatComplex(Complex(v, 0))`. A marker created while the trace was
in dB carries `MatrixFormat.DB`, whose formatter is `20·log10(|c|)` — so selecting None makes the
readout print 20·log10 of a dB number. That is the second, unrelated "different number", and it has
nothing to do with the factor of 2 above.

**Not changed here** — it is a UI-semantics decision with two defensible answers (disable the combo
for derived traces, or give it a real linear/dB meaning) and the reported numeric bug is §1.


## Max Gain now says which form it is plotting (2026-08-30)

**Reported:** the Max Gain trace's Y-axis label reads "MaxGain dB20", which is misleading; the trace
card offers transforms that make no sense for the metric (dB20 rather than dB10, Real and Imag at
all); and since MAG/MSG has both a linear and a log10 spelling, the UI has to say which one is on
the plot — defaulting to log10 when the metric is picked.

This is the follow-up to §"MAG/MSG was 2× too large in dB" above, which fixed the arithmetic and
deliberately left the display question open ("a UI-semantics decision with two defensible answers").
The answer taken is the second one: **give the combo a real linear/dB meaning.**

### The label said dB20 because, for every other network trace, `YAxis == Db` IS dB20

`TraceLabeler` had its own private `FromDependentVarFormat`, whose documented reasoning was that
"every network path in `Trace` computes 20·log10(|z|)" for `Db`. That stopped being true for MaxGain
on 2026-08-29 — its value arrives from `RFNetwork.MaxGain` already at 10·log10 and the YAxis switch
is bypassed — so the one quantity in the application whose dB is 10·log10 was the one being labelled
dB20. The mapping now lives on the trace as `Trace.DisplayTransform`, which the labeler, the marker
readouts (via `ReadoutDescription` → `QuantityFor`) and the trace card's combo all read. One
mapping, so the label and the selected combo entry cannot disagree about what is plotted.

### The form is stored in `YAxis`, not in `Transform`

`Trace.Transform` looks like the natural home, and `ApplySelectedTransform` was already writing it
for network traces — but nothing reads it back for them, and **`DataDisplayViewModel` does not
restore it for a network/derived trace** (only `YAxis` and `Derived`). Storing the choice there would
have silently reloaded every existing `.cdd`'s Max Gain trace as linear. `YAxis` round-trips, so the
three states map onto it: `Db` → dB10 (the default, and what every old file already carries),
`Mag` → the linear ratio, `Complex` → the same ratio, unlabelled.

**`Complex` for a real scalar is the trap that mapping creates**, and it is why `Trace.YAxisIsComplexValue`
now exists. Four paths used `YAxis == DependentVarFormat.Complex` as "is this a complex trace":
the marker readout, the multi-marker line, the 2-D nearest-point hit test and `MarkerShowsImpedance`.
Left alone, a linear Max Gain trace would have read out as "16 + j0" and been offered an impedance
it has no reflection coefficient for. A stability circle is a genuine Γ-plane locus and is
deliberately still complex under the new predicate.

### The linear form is a primitive, not the dB form undone

`RFNetwork.MaxGainLinear` is the MAG/MSG formula; `RFNetwork.MaxGain` is 10·log10 of it, and
`NetworkMetric.MaxGainLinear` is appended so the cube adapter reaches it the same way. Taking
10^(dB/10) in the UI would have been a second definition of the metric living outside RfCore, which
is exactly what R-stb-1 exists to prevent. `Trace`'s derived-metric memo is keyed on the form too —
without that, switching the combo returns the previously cached array and the curve does not move.

### What the combo offers

`None`, `dB10`, `Mag` — enabled. `dB20`, `dB`, `Phase`, `Real`, `Imag`, `Conj` — keyed out and
disabled (shown, not hidden, which is the existing `ItemContainerTheme` mechanism the picker already
uses everywhere else). `SetDisplayTransform` refuses a transform outside that set and writes
nothing, so the gate does not depend on the view alone. `Trace.MaxGainTransforms` is the one list.

**Scoped to MaxGain on purpose.** The other derived scalars (µ, µ′, K, |Δ|, passivity, group delay)
still have an inert combo showing "Mag" — that is the pre-existing state described in the §2 note
above, it was not part of the report, and unlike MaxGain none of them has a second form to choose
between. Their transform lists are byte-identical to before, which
`NonMaxGainNetworkTrace_KeepsItsExistingTransformList` pins.

Gates: `tests/Ui.Tests/MaxGainDisplayFormTests.cs` (13) and four new methods in
`tests/RfCore.Tests/StabilityAndPassivityTests.cs`. The numeric oracle is the same unilateral limit
that fixed the 2× bug — MAG → |S21|² for a matched unilateral two-port — read at both spellings.


## Contour markers read out the whole plot, not just their own trace (GitHub #2, 2026-08-29)

**Reported:** a user asked for a loadpull marker to show complex impedance, P3dB and efficiency
together, so that picking Zmod/Zopt off the plot is one reading rather than three markers.

A marker on a contour now builds its info box (and the editor popup's readout block) from **every
contour trace in the plot**, in placement order, then the impedance, then Γ. Only contour markers
change; every other marker's box is byte-identical.

- **The plot context had to reach the builder.** `BuildMarkerBoxLines`'s last parameter was
  `otherTraces`, supplied only when `Marker.IsMulti` — four call sites each repeated that gate. It is
  now `plotTraces`: **every** trace in the plot, in order, including the marker's own, supplied by the
  one new `MarkerInfoBoxViewModel.PlotTraces`. Placement order is not recoverable from an
  "everything except me" list, and the requested row order is the plot's order, not owner-first. The
  multi-marker paths skip `this` themselves, so their output is unchanged.
- **The Γ→Z conversion is the loadpull surface's, NOT `FormatImpedance`'s.** `Trace.ContourImpedance`
  uses `Z = Z0·(1+Γ)/(1−Γ)` — what `LoadpullSurface.RenormGamma` and `RebuildContour` fit in, via the
  trace's own `Z0`. `FormatImpedance`, which every S-parameter readout uses, is the power-wave form
  `z0·(z̄0/z0 + s)/(1 − s)`; the two agree only for a real reference. Reporting a termination the
  fitted surface itself does not agree with would be worse than reporting none, so this is a second
  formula on purpose, not a missed reuse. The marker editor's Impedance field now calls the same
  method, so the field and the "Z=" row cannot drift.
- **`ContourData.GammaPlane` is not a safe sole plane oracle.** `ClearContourGrid` sets it to *false*
  when a fit fails, which on a Smith plot would read a Γ out as if it were ohms. `ContourImpedance`
  therefore takes an optional `gammaPlane` override, and the editor — which knows the real
  `PlotType` — passes it. The info box keeps `GammaPlane`, which is what it already used to pick its
  Γ-vs-Z label.
- **`Marker.MatrixFormatImpedance` was dead** — declared, copy-constructed, never read. It is now the
  impedance row's format (default `RI`), because the marker's own `MatrixFormat` is `MA` or `DB` on
  these plots and "133.3∠26.6°" is not the number that goes into a matching network. Γ still uses
  `MatrixFormat`, so one marker shows polar Γ beside rectangular ohms, which is the conventional pair.
- Non-contour traces sharing the plot contribute no rows: nothing else in a plot is sliceable by
  termination.

Tests: `ContourMarkerReadoutTests.cs` (10) — placement order, the five-row order, the Z0 arithmetic
at two references, rectangular-vs-polar spelling, the Rect/Z-plane no-Γ case, non-contour traces
ignored, the null-plot-context fallback, an ordinary marker unchanged, and the VM-supplies-the-plot
wiring end to end (a correct builder fed a null plot list would still have shipped the old one-row
box).

**Also removed:** three `System.Console.WriteLine` debug lines left in
`MarkerEditorViewModel.CommitImpedance` by an earlier round, which fired on every impedance commit in
the shipped GUI.


## A damaged `.cdd` opened blank, silently, and then overwrote itself (2026-08-26)

**Reported:** *"somehow i managed to get the data display to get corrupted .. i had to make a new
workspace to make a fresh one working again. (simple display of a s1p s parameter file, modifying the
frequency range for one of the 2 plots, saving and closing the file then trying to reopen the data
display)"*

The two `.cdd` files sent with the report are both **healthy** — they parse, they load, both plots
and their 601-point traces come back, and each round-trips through load→save byte-for-byte. So the
report is not about a file circuitRF cannot read; it is about what circuitRF DOES with one it cannot,
and about how such a file gets made in the first place. Two defects, one on each side of that:

- **The `.cdd` was the only document type written non-atomically.** `.csch`, `.csym`, `.ccell`,
  `.clay`, `.ctech`, `.cem`, `.wasm` and `.cws` all go through `AtomicFile.WriteAllText`
  (serialize to a sibling temp, rename over the target); `DisplayWindowViewModel.SaveAllAsync` alone
  called `File.WriteAllTextAsync`, which **truncates the target first**. Anything that interrupts the
  write — a crash, a kill, a removable/network volume going away mid-save, two saves racing — leaves
  a half-written file where a display that was fine a moment earlier used to be. Now atomic, like
  everything else.

- **A `.cdd` that would not parse was swallowed.** `LoadAllAsync` had `catch { return; }` around the
  deserialize. The document then materialized at that path as a perfectly ordinary, **clean**,
  one-empty-plot display — no message, no dirty mark, nothing distinguishing it from a display the
  user simply had not authored yet. **The next save wrote that blank over the file**, so a damaged
  copy that still held most of the user's plots became an empty one that held none. Measured, not
  inferred: truncating a good `.cdd` to half its length gave `tabs=1 plots=1 dirty=False`, and the
  save that followed produced a 1,577-byte file with no trace of the display in it. It now throws
  `InvalidDataException` naming the file — the same treatment the `format_version` mismatch has always
  had, and both callers already report it (`WorkspaceViewModel.OpenOrActivateDataDisplay` →
  `Messages.Error`, `DataDisplayView.DoOpenDisplayAsync` → "Cannot open display: …").

- **And a failed open left the wreckage docked.** `OpenOrActivateDataDisplayCoreAsync` registers the
  document in `_openDocsByPath` and opens the tab BEFORE loading, so a throwing load left a blank
  document sitting at that path, materialized, contradicting the error message the caller had just
  posted — and a Ctrl+S or a close-prompt "Save" on it destroyed the file the load had refused to
  read. This was already reachable before this brief via the `format_version` guard. The load is now
  wrapped: on failure the registration is removed and the tab force-closed, so the workspace is
  exactly where it was and the file on disk is still recoverable.

**Not the cause, checked and cleared:** the axis-limits edit the report describes round-trips
correctly for every range tried (inside the data, entirely outside it, reversed, and the exact
0–3 GHz of the reported sweep) — `AutoscaleX` goes false, the window persists, and the reload matches.
The saved files' `NaN`/`Infinity` risk is not real either; no edit path produced one.

**Gates** (`tests/Ui.Tests/DataDisplayFileIntegrityTests.cs`, 3 tests, all verified red against the
pre-fix code): a truncated `.cdd` throws and the file is byte-identical afterwards; a save whose temp
write is blocked leaves the previous file intact (forced deterministically by putting a *directory*
where the sibling temp has to go — the old code had no temp to collide with and would have
"succeeded" straight over the target); and a healthy `.cdd` still round-trips byte-for-byte with no
temp left behind.

**What is still unexplained.** Nothing here says what damaged the user's file, and the copies he sent
are not damaged, so the mechanism above is the one that fits the symptom, not one caught in the act.
The `.cws` (a dotfile — literally named `.cws`, hence invisible in Explorer, which is likely why it
was not sent) would say whether the workspace also lost track of the display.

## The live VSWR drag readout was hardcoded black (2026-08-23)

**Reported:** the VSWR text drawn beside the pointer while a locus is dragged is unreadable in dark
mode.

It painted `SKColors.Black` outright. It now uses `theme.TextColor` — the same colour
`MarkerInfoBox` draws its own lines in, which is what was asked for and what every other readout in
this renderer already did. harmonicaRF's equivalent (`DrawVswrReadout`) was already theme-aware;
only the Data Display copy was not.

Worth keeping for the oracle rather than the fix: the gate is a **differential render** — the plot is
drawn twice into a dark-theme surface, with and without the readout, and every differing pixel
belongs to the readout by construction. "Is there light ink somewhere" cannot gate this, because the
axis chrome is already drawn in that same colour. The readout's own colour is then the BRIGHTEST of
the differing pixels, not the darkest: antialiased edges blend toward the background, and in a dark
theme that direction is darker.

## The interpolated loadpull marker's name overflowed its own ring (2026-08-23)

**Reported:** the name inside a Mode-1 (interpolated, not snapped) contour marker renders slightly
too large for a two-character name — it wants a small margin to the circle's stroke. The circle
itself is the right size.

The name's size is the MXP/MXE letter size, and so is the disc's radius — a deliberate earlier
choice, so the three glyphs read as one family at every zoom. But **that size is sized for ONE
letter**, which is all an MXP/MXE glyph ever draws. In line-width units the disc radius is 3.5, the
ring stroke 0.75 (straddling the circle, so the clear interior radius is 3.125) and the letter size
4.5. IBM Plex Bold's `m1` has an ink half-diagonal of 0.784 em → **3.53 at that letter size, past the
3.125 clear radius**: the name's corners land *in* the ring stroke rather than beside it. Nothing
about the canvas is involved — radius, ring and letter size are all the same multiple of the line
width, so the overflow is identical at every zoom level and is purely a property of the string.

**Fitted, not shrunk by a constant.** The name is scaled down only as far as it needs to clear the
ring, leaving 6 % of the clear radius as margin: `m1` renders at 0.833 × the letter size, and a
ONE-character name is not touched at all — so where the family property was actually true, it stays
true. The disc, the ring and their sizes are untouched.

### Two traps, both measured

- **Text metrics are not linear in font size at these sizes.** The first version measured the ink box
  at the size about to be drawn. The per-em half-diagonal that comes back differs by more than a
  third between a 4.5 px and a 22.5 px draw size (the rasterizer rounds), so the fitted marker
  overshot at one canvas size, undershot at another, and stopped scaling with the canvas — exactly
  the proportionality defect an earlier round removed from this same glyph. The measurement is now
  taken once at a fixed reference size and applied as a ratio.
- **Whether a name overflows is a property of the TYPEFACE, and the headless test run does not have
  the shipped one.** `SkiaFonts.PlexBold` cannot load without a live Avalonia asset system, so tests
  substitute `SKTypeface.Default` — whose `m1` measures 0.680 em and *fits*, where Plex Bold's 0.784
  does not. A test written through the substitute would have gated nothing while looking green. The
  fit therefore takes the measurement as a parameter, and the gate loads the shipped `.ttf` straight
  off disk to supply it — without touching the shared font seam, which other test classes read
  concurrently.

## Table box sizing + keyboard scrolling (2026-08-21)

Follow-ups to the 1x1 table work below.

### One width floor caused BOTH resize symptoms

*"the 1x1 Table width can't be resized using gripper to be the width of the 1 column header width.
Also, double clicking on gripper doesn't resize the 1x1 to the right width."* Two gestures, one
cause: `PlotContainerViewModel.ResizeTo` floored width at a flat **200** logical px for every plot
type. The double-click path was never wrong — `PlotContainerView.OnResizeHandleDoubleTapped` already
computed `min(TotalColumnWidth, viewable width)` = 115 and handed it over; `ResizeTo` clamped it
straight back to 200. The drag path hit the same wall.

A Table's width is set by its COLUMNS, so it now has its own floor (`MinLogicalWidth`):
`max(MinColumnWidth, min(200, TotalColumnWidth))`. Two guards keep the change from reaching anything
else: a table WIDER than 200 keeps the 200 floor (so a multi-column table can still be dragged
narrower and clip, as before), and an **empty** table keeps it too — without that guard a
trace-less table would have taken `natural = 0` and collapsed to the 40 px per-column minimum.

### Page Up / Page Down / Home / End — the implementations already existed and nothing called them

Both `DataDisplayViewModel.ScrollSelectedTable` and `PlotControl.ScrollTableRows` were written,
documented ("Called from DisplayWindow for Page Up / Page Down key handling") and **dead**: no key
binding, no command, no caller anywhere. `TableRenderer.RowPaddingFraction` was even made `public`
"for PageUp/Down visible-row calc". The feature was wiring, not algorithm.

Wired as document-level `KeyBindings` in `DataDisplayView.axaml` → `[RelayCommand]`s on
`DisplayWindowViewModel` → the selection, the same route `Delete` already takes. Scoped to SELECTED
Table plots (all of them, not the old "exactly one" rule, which silently did nothing with two
tables selected).

**Both dead copies re-derived the row geometry from `FontSize` themselves, and both were wrong the
same way**: neither subtracted a summary table's reserved TITLE BAND, which `Draw` translates the
grid down by. They now share `TableRenderer.ScrollMetrics(plot, canvasSize, zoom)`, which runs the
real `BuildLayout` and returns `(PageRows, MaxScroll)`. `PageRows` counts WHOLE visible rows (a
half-clipped last row does not count, so a page step never skips a row the user only partly saw)
while `MaxScroll` uses the ceiling-based visible count `BuildLayout` clamps with — so **End lands
exactly where a run of Page Downs stops**, which is a gate test.

End is the last PAGE, not the last ROW: scrolling until the final row sits alone at the top of a
blank table is not what "bottom" means.

All four commands carry `CanExecute = HasSelectedTable`. Avalonia's `KeyBinding` asks `CanExecute`
at press time and only then marks the event handled, so an ungated command would SWALLOW Page
Up/Down and Home/End from everything else in the display whenever no table was selected.

## A 1x1 cube on a Table drew as 2x2 — two independent causes (2026-08-21)

*"if a Data Display plot is of type Table and it has a trace with 1x1 DataCube, the rendering shows
the first column as empty (also with no header name)"* — then, after the first fix, *"I see an extra
blank column to the right"*. Two separate defects, both visible only on a narrow table, which is why
the report changed shape rather than going away.

### 1. A rank-0 trace emitted a blank X column that existed only to carry a row

`BuildColumns` gave every scalar trace an `XAxis` column with an empty header, a blank cell, and a
synthetic `[0.0]` X — its only job was to give the table one row to draw. That column IS the empty,
unnamed first column in the report. A scalar now contributes exactly one `TraceValue` column; the
single-row anchor rides on the value column itself, since `Trace.SetScalarCubeData` already stores
`CubeXValues = [0.0]` and `FormatCubeCellAt` matches on it. `TableColumn.IsScalar` and its blank-cell
special case in `FormatColumnCell` are gone with it.

**The load-bearing consequence: row count could no longer be measured from `XAxis` columns alone.**
Three sites did exactly that (`BuildLayout`, `RequiredCanvasHeight`, `PlotContainerViewModel.
RowCountLogical`), and a table of only scalars would have reported **zero** rows and drawn nothing.
They now share `TableRenderer.RowCount(columns)`, which is the longest column of any kind.

Mixed tables were the risk the change had to survive — a scalar losing its X column must not disturb
a swept trace beside it. The dedup state is reset across a scalar (`prevAxisName`/`currentXArray`
nulled) so the next trace still gets its own X column, and the scalar's value sits on row 0 with
blanks — not `NaN` — below it.

### 2. The grid painted past the last column, so the empty plot box read as another column

The reason the fix looked like it had only moved the blank from left to right: **the table grid was
drawn to the CANVAS width, not to the column extent.** Odd-row shading (`DrawRowBackgrounds`) and
every horizontal row rule (`DrawCellBorders`) ran to `canvasSize.W`. The header band already stopped
at the last column, so the mismatch was invisible on any table whose columns fill the box — and on
the reported file it was not: `DCTest.cdd` has a plot 200 px wide holding one 115-px column, leaving
85 px of horizontal rules with no cell under them. That reads as exactly one blank, header-less
column. Both now stop at `GridRight(layout, canvasW)` = the last column's right edge, clamped to the
canvas.

Gated by a pixel probe (`ScalarCubeTests.Scalar_GridStopsAtLastColumn`) rather than a column-plan
assertion, because the column plan was already correct — the defect was purely in what got painted.
Verified to catch it: restoring either `canvasSize.W` turns the test red at x = 120.

## Who owns a left-drag inside a plot, and the Autoscale command (2026-08-21)

Follow-ups to the panning work above, once panning actually worked.

### The drag is ONE gesture and only one thing can have it

*"when a plot is added to a Data Display, the Lock Axes Panning is turned off by default, but user
cannot pan due to Data Display drag moving of the plot itself."*

`PlotContainerView.axaml` set `EnablePanning="False"` on its `PlotControl` outright, and the
container took every left-drag to move the plot. So **Lock Axes Panning was inert in the Data
Display** — the menu item toggled a flag nothing consulted. It worked in Match Designer for a reason
worth knowing: **Match Designer hosts `PlotControl` directly** (`MatchDesignerWindow.axaml`), with no
container and no drag-move, which is why every panning report so far came from there.

A drag inside a plot is either an axis pan or the container's move/select gesture. `Axes.LockedPanning`
now decides which, and the two halves are:

- **Locked** — `PlotControl` leaves the press unhandled, `PlotContainerView` moves and selects
  exactly as before.
- **Unlocked** — `PlotControl` takes the drag AND marks the event handled. The handled flag is the
  load-bearing part: without it the container also starts a move and drags the plot out from under
  the pan. It also means the container never sees the press, which is why click-selection had to be
  reproduced (below) rather than left to it.

**Every new plot starts LOCKED** (owner: *"So we get the same behavior as before despite these new
changes"*). The default lives in `Plot(PlotType, FreqUnit)` — the "new plot" constructor — and
deliberately NOT on `Axes`, because `LockedPanning` means nothing outside this control (harmonicaRF's
panels never read it) and a model-wide default of "locked" would assert something untrue about axes
in general. `AxesConfig` does not persist the flag, so a `.cdd` load goes through the same
constructor and lands locked too.

**Trap that would have silently undone it:** `Plot.SetPlotType` swaps the whole `Axes` object (one
per plot type, kept in `_axesStorage`) and **constructs a fresh one for a type visited for the first
time** — which would have reverted the lock to the `Axes` default and left a locked plot suddenly
undraggable after a type change. The lock is carried across explicitly.

### Selection works in both states; only the drag differs

*"Allow a plot to be selected even if Locked Axes Panning is turned on."*

Read as: selection must not depend on the lock state at all. Locked was already fine (the container
handles it). Unlocked was not — this control swallows the press to keep the pan and the pointer
capture with it, so `PlotContainerView`'s release-time click-selection never ran. Handing the press
back is not an option: the container would take the capture and the pan with it. So `PlotControl`
reproduces the click half itself on release, when the pointer travelled less than
`ClickSelectThreshold`. That constant is 4.0 and **must equal `PlotContainerView.DragThreshold`** —
they decide the same question about the same gesture, and a plot needing a different amount of
stillness than the one beside it just feels broken. A test holds them together.

The right-button (secondary-axis) drag deliberately does not select, matching the container, which
ignores anything but the left button.

### Plain scroll zooms an unlocked plot's axes

*"if Lock Axes Panning is turned off the scroll wheel will zoom in/out when the mouse cursor is over
the plot. (When mouse is outside the plot, the scroll wheel zooms the data display instead)"*

`PlotControl.OnPointerWheel` zoomed the axes on Ctrl+scroll only; it now also does so on a plain
scroll while the plot is unlocked. **"Over the plot" needs no hit test** — the event only reaches
this handler when the pointer is over the control. And "outside the plot zooms the display" needs no
new code either: returning unhandled is what gives the canvas the wheel, since
`PlotCanvasView.OnContentGridWheel` bails on an already-handled event. Ctrl+scroll still zooms the
axes in both lock states, unchanged.

### Autoscale from the context menu — two silent defects in one four-line handler

*"The plot doesn't render as autoscaled after I issue the command. (I need to start a pan to see it
render properly)"*

1. **It never repainted.** `Plot.Autoscale()` mutates the axes model, which raises no notification,
   so the new window was computed correctly and simply never drawn — until some later gesture
   happened to invalidate the visual, which is exactly what starting a pan does. Every other
   window-changing handler in the file already called `InvalidateVisual()` + `PlotChanged`; this one
   did not.
2. **It could do nothing at all.** `Plot.Autoscale()` is gated on the per-axis autoscale flags, and
   the Axes Limits panel clears them the moment a user types a limit — so the command was a silent
   no-op for precisely the user who would reach for it. It now passes `force: true`, which bypasses
   the gate for that one call **without rewriting the flags**, so the user's standing preference for
   later automatic autoscales survives.

### A pan is an EDIT: dirty the document, and make it undoable

*"changing the axes panning does not dirty the .cdd document; also an axis panning change needs to
be undoable."*

The axis windows are saved state (`AxesConfig.Window*`), so moving them is an edit like any other.
But the only signal `PlotControl` raised was `PlotChanged`, and that path
(`PlotContainerViewModel.OnPlotChanged`) refreshes bindings and rebuilds marker info boxes **without
ever reaching `ContentChanged`**. So a pan changed what would be written to the file and the document
still looked saved — closing without saving lost it silently.

**The two halves are one fix.** `DataDisplayViewModel` wires `UndoRedo.StateChanged` to
`RaiseContentChanged`, so recording the pan as an undo entry dirties the document by construction.
The new `AxesWindowCommand` records BOTH windows: a Rect plot's right-hand axis has its own, and
undoing a pan that moved only one of them still has to put both back, or the secondary silently
ratchets. Restoring also resets `WindowState`/`WindowSecondaryState`, since those are what the NEXT
pan translates from — without it the first pan after an undo jumps back to where the window used to
be.

**Wheel zoom and Autoscale move the same state and get the same treatment.** Not scope creep: they
had the identical non-dirtying defect, and leaving them would mean a display that loses a zoom on
close but not a pan.

**Coalescing, and the trap in it.** A pan ends at pointer-release, so one drag is one entry. The
wheel has no end, and one entry per notch would bury the rest of the history — so a zoom EXTENDS the
entry already on top. The obvious condition ("same plot, top of stack is an axes entry") is wrong,
and a test caught it: a zoom straight after a pan found the pan's entry and extended it, so one undo
jumped back past both and the pan vanished as a separate step. An entry is only extendable if a
repeated gesture created it — `AxesWindowCommand.Coalescable`, set only on the wheel path.

**Not changed, deliberately: the Lock Axes Panning toggle still does not dirty the document.**
`AxesConfig` does not persist `LockedPanning`, so marking the document dirty for it would claim an
unsaved change that saving cannot capture. Persisting it is a separate decision, not this fix.

Gate tests: `tests/Ui.Tests/AxesWindowUndoTests.cs` (10),
`tests/Ui.Tests/PlotPanLockDefaultTests.cs` (14) and
`tests/Ui.Tests/PlotAutoscaleCommandTests.cs` (4), each verified to fail against the unfixed code.
`PlotControl`/`PlotContainerView` are Avalonia controls this suite does not instantiate, so their
wiring is gated against the source with comments stripped — everything expressible on the model is
gated on the model. `dotnet test tests/Ui.Tests` 8,547 passed; `tests/Firewall.Tests` 6 passed.

## Panning with a right-hand axis, marker glyph clipping, and the marker's own label (2026-08-21)

Three owner reports against Match Designer's response plots, all reproducible in the Data Display —
the plots are the same `PlotControl`/`PlotRenderer` in both.

### 1 — the right-Y traces "glitch out" while panning

*"If Lock Axes panning is turned off, and I drag within the plot, the right-y axis trace rendering
glitches out as I pan the plot's axis."*

`PlotControl.OnPointerMoved` converted the pointer delta to world units **once**, with the PRIMARY
axis's scale, then handed that same world number to `Axes.TranslateSecondary`. The two axes do not
share a scale: the right-hand window is a different world range over the same pixels. So the right
axis panned by `Δpx / primaryScale` world units when it should have panned `Δpx / secondaryScale` —
wrong by the RATIO OF THE TWO Y RANGES.

That ratio is not small in the plots this was reported against. Match Designer's magnitude plot is
|S11| against |S21|; its phase plot is degrees (360 units) against group delay. A 40 dB left axis
under a 360° right axis is a factor of **nine** — the right-hand traces slide nine times too slowly
under the cursor while the grid they are drawn against moves at full speed, which is what reads as
"glitching" rather than as a plain offset.

**Both conversions now live in one place** — `Axes.TranslateFromPointer(dxPx, dyPx, primaryX,
primaryY, secondaryX, secondaryY)` — precisely so a caller cannot hand one axis's scale to the
other again. `PlotControl` passes `tf.Primary.*` and `tf.Secondary.*` from the transform set it
already built. The X delta is converted the same way, for the same reason; it is identical while
the two windows share an X range (they normally do), and correct if they ever do not.

Not a bug in `LockedPanning` itself — that flag was doing exactly what it says. It is only how the
report is phrased, because with panning locked the wrong arithmetic never runs.

### 1b — the tick numbers "wiggle/glitch slightly" on the axis you are NOT panning

*"as I pan left or right in an axis, the y-axis and right y-axis numbers and the ticks wiggle/glitch
slightly … (same with x-axis when I pan up or down in the axis)."*

A separate defect from §1, found while gating it. **The tick geometry was innocent:** a
provably PURE horizontal pan leaves every Y tick's canvas position bit-identical (measured, not
argued — the left- and right-margin pixels are unchanged frame to frame), and the mirror holds for a
pure vertical pan. So the model was never the problem.

**Nobody drags along an exact axis.** A "horizontal" drag carries a few tenths of a pixel of Y, and
the pointer delta is a fractional number of pixels to begin with. Unrounded, those tenths went
straight into the world window, and the whole Y tick column was re-rasterized at a NEW SUB-PIXEL
PHASE on every pointer event. Measured with a realistic jitter track (|dy| < 0.5 px): **~700 changed
pixels in the left Y numbers and ~900 in the right ones, every frame.** That is the shimmer.

The right axis is the worse of the two, which is why the report names it separately. With
`SecondaryShareGrid` (the default) its tick VALUES are derived from
`(y − Window.Top) / Window.Height` — so a sub-pixel change in `Window.Top` does not merely re-place
the right-hand numbers, it **re-numbers** them.

**Fix: `Axes.TranslateFromPointer` quantizes the delta to whole canvas pixels** (and
`TranslateSecondaryFromPointer` does the same for the right-button drag). One rounding fixes both
halves:

- the orthogonal axis does not move at all until the pointer crosses a whole pixel, so an
  axis-aligned drag leaves it **pixel-identical**; and
- the axis being panned translates by an EXACT integer. A tick's canvas position is
  `world·scale + offset`, and the offset term absorbs the pan exactly — `after = before + Δpx` — so
  with an integer Δ every glyph keeps its sub-pixel phase and simply slides, rather than being
  re-rasterized.

Round the **accumulated drag-start delta**, never a per-event increment: `dxPx`/`dyPx` are measured
from `_dragStartScreen`, so the result is a clean staircase with no accumulated drift. Whole-DIP
granularity is the right quantum here because a Rect plot's canvas size IS the control's `Bounds` —
the container sizes plots by `ZoomLevel` rather than applying a render transform, and `PlotRenderer`
forwards `zoomLevel` only to `TableRenderer`.

### 1c — the root cause: the draw operation was reading the LIVE plot

The one that actually mattered, and the one the earlier fixes only masked. Reported as *"still
glitchy … I even see some ticks leave the world space and render outside the rect plot's box"*,
with the decisive clue arriving a message later: **"I don't see it much if I pan slowly with mouse.
But if I pan fast with the mouse, it becomes way more obvious."**

Speed-dependence rules out geometry — every candidate above is speed-invariant. It points at the
frame being composed from state that is *moving underneath it*.

`PlotControl.Render` only RECORDS an `ICustomDrawOperation`; the compositor executes it afterwards.
`PlotDrawOperation` captured the **live `Plot`**, so the drawing code read `Axes.Window` at
execution time — by which point further pointer events had already moved it. Worse, the draw path
reads the window MANY times per frame: once for the world→canvas transform, again inside
`Axes.Ticks()`, again for every tick-mark and gridline endpoint. A pan landing between two of those
reads yields a frame whose tick VALUES came from one window and whose TRANSFORM came from another —
and ticks then land wherever the mismatch puts them, **including outside the axes**. That is the
reported symptom, precisely, and its magnitude is how far the window moved between two reads: a slow
drag hides it, a fast one does not.

It is also why quantizing the pan (§1b) helped without curing it — quantization shrinks the
per-event delta at LOW speed, which is exactly where the artefact was already hard to see.

**Fix: `Plot.RenderSnapshot()`**, taken in `PlotControl.Render` and handed to the draw operation in
place of the live plot. `MemberwiseClone` plus a fresh `new Axes(Axes)` — deliberately not a
hand-written field list, because the renderers read a long tail of plot state (title, custom axis
labels, table layout, format strings) and a copy that forgets one renders the frame WRONG rather
than failing. The traces are shared on purpose: their geometry is rebuilt only on a structural
change, never during a pan. So is the trace collection — whose `CollectionChanged` subscription
still belongs to the live plot, so the snapshot adds no handler and can trigger no autoscale.

**The general rule this is an instance of:** anything handed to an `ICustomDrawOperation` must be a
value the frame owns. The file already said as much about its `aliasFor` delegate ("so
PlotDrawOperation stays a snapshot of what THIS frame needs, matching every other captured field on
it") — every field was a snapshot except the one that mattered.

### 1d — gridline shade flicker, from an exact-equality dedup

Found while gating §1b. `Axes.Ticks` walked each axis by repeated addition (`v += step`) and then
separated minor ticks from major ones by putting the major VALUES in a `HashSet<double>` and
dropping exact matches. With a spacing of 0.2 — which `CalcInterval` returns constantly, and which
has no exact binary form — five accumulated 0.2s are not bit-equal to one accumulated 1.0, so the
dedup silently failed and the minor gridline was painted over the major one in the lighter minor
paint: **three of every four major gridlines rendered in the wrong shade.** Which ones failed
changed as the window moved (measured over a 400 px pan: `.XXX` → `..XX` → `X.XX` → `.X.X` →
`XXXX`), so the gridlines visibly changed shade while dragging.

The Y axis never showed it, which is why it went unnoticed for so long: its spacings came out 2 and
4, and doubling a power of two IS exact.

Now `Axes.Lattice(from, to, step, skipEvery)` generates a tick as `n · step` and identifies a major
as `n % majorMultiplier == 0` — an integer fact that cannot round off. Multiplying by the index also
means a given gridline's value is identical at every pan offset, which repeated addition could not
promise: the value depended on how many additions it took to reach it, and that count changes as the
window moves.

### 1e — the Rect grid was the only grid drawn unclipped

`DrawPolarGrid` and `DrawSmithGrid` have always clipped to the plot box; `DrawRectGrid` did not. The
tick lattice is absolute, so a pan repeatedly brings the window boundary onto it, and a gridline
sitting exactly ON an edge has half its 1.25 px stroke outside the axes — a full-height line one
pixel beyond the axis, appearing and disappearing as the window moves. The tick NUMBERS stay
unclipped (they live in the margin by design), and so does `DrawBorder`, whose frame is meant to
straddle the edge at full thickness.

**Worth recording because it cost time: a single-frame "is there ink outside the box" check cannot
gate this**, and two attempts at one passed against the unfixed code. The escaped gridline hides
inside the border's own stroke, and the tick numbers out there swamp any clipped-vs-unclipped diff.
Comparing FRAMES is what works — the border and the numbers are static and cancel, leaving only what
the pan is wrongly moving. `Pan_HorizontalDragWithJitter_LeavesBothYNumberColumnsPixelIdentical`
gates §1b and §1e together, and was verified to fail for each on its own.

### 2 — marker glyphs pan outside the axes

*"as I pan, the glyph for any markers attached to any trace will pan out of the plotting area — it
should be clipped to be within the axis limits. (Exception to Smith and Polar where it is allowed to
pan into the corners of the circle if necessary.)"*

`PlotRenderer.Draw` clips traces, contour fills and multi-marker lines to the viewport, then calls
`canvas.Restore()` — and only afterwards draws marker SYMBOLS. So a marker whose data point had been
panned out of view kept drawing its triangle and its name over the tick labels and past the axes.
The VSWR locus in the very same loop was already re-clipping itself; the symbol never was.

`MarkerRenderer.DrawSymbol` is now wrapped in the same `viewportClip` that loop already computes.
**The owner's Smith/Polar exception falls out of this rather than needing a branch:** a complex
plot's viewport is the SQUARE that bounds the chart circle (`ComputeViewport`), so clipping to the
viewport rect still permits a marker in the corners outside the circle. One clip, both behaviours.

**Trap in gating this.** The obvious fixture — pan the marker off the bottom of the plot box — puts
the glyph at canvas y ≈ 751 on a 500 px bitmap, i.e. off the IMAGE, where an unclipped renderer also
writes no pixels and the test passes for the wrong reason. `MarkerGlyph_PannedOutOfThePlotBox_…`
therefore pans horizontally into the left margin (glyph at x ≈ 68 px, plot box starts at 120 px) and
asserts the fixture's own geometry before it asserts the pixels. It was checked to fail with the
clip removed; the paired `…_InsideThePlotBox_StillDraws` exists so deleting the marker renderer
outright could not satisfy the first one.

### 3 — the marker readout and the Y-axis label spelled one quantity two ways

*"I plot an S(1,1) trace and the y label renders as 'S(1,1) dB20' on a rect plot. However, the
marker is rendering it as 'dB(S(1,1))'. I don't want these two text renderings to drift, 'S(1,1)
dB20' is the correct."*

Round 7 (2026-08-20) moved the AXIS label onto `TraceLabeler`'s display language for both trace
kinds. It did not move the MARKER readouts, which still read `Trace.Description` /
`ShortDescription` — the function-call form. So one plot showed one trace named two ways, in the
axis and in the box beside it.

The per-trace half of the labeller is now public as **`TraceLabeler.QuantityFor(trace)`** (the same
`BuildNetworkQuantity`/`BuildCubeQuantity` pair `ComputeMinimalLabels` uses, minus the source
component), and `Trace.ReadoutDescription(showFilePrefix)` wraps it with the file-stem prefix.
Six call sites moved onto it: `GetMarkerValString`, `GetStemValString`, `GetEditorDataLine`,
`BuildCubeMarkerBoxLines`, both multi-marker row builders, and the info box's own
"Change to Trace…" submenu.

**`Description`/`ShortDescription` are deliberately unchanged.** They are the trace's own
description, and `BuildPickerYExpression` reads `ShortDescription` as an EXPRESSION fallback — a
trailing `" dB20"` suffix would not parse there. Changing them to fix a label would have broken spec
round-tripping instead, which is why the round-7 note already refused it and why the fix belongs at
the readout call sites. `ShortDescription_StaysTheExpressionForm` gates that refusal.

Gate tests: `tests/Ui.Tests/PanAndMarkerLabelTests.cs` (32). `dotnet test tests/Ui.Tests` 8,519
passed; `tests/Firewall.Tests` 6 passed.

## Plot versus (`Gain vs Pout`): the X side is a FIELD, not expression text (2026-08-19)

Owner's ask: plot one cube slice against another in a Rect plot (and a Table), with families
(Gain-vs-Pout, one curve per RFfreq), an X label that matches what is plotted, and a marker readout
that names the X quantity. Syntax approved before any code: `Y vs X`. Spec: `docs/design/plot-versus.md`.

**The design decision everything else follows from: `XSpec` is its own field on `Trace`, not part of
`Expression`.** The obvious implementation — let `Gain vs Pout` be an ordinary multi-cube expression —
fails for a structural reason that is easy to miss until the card is in front of you:
`SetCubeDataFrom` routes an `Expression` with no `CubeName`/`Slice` to `TraceExpression`, and
`CommitSpec` deliberately NULLS `CubeName`/`Slice` for a multi-cube expression so the axis-role editor
shows nothing stale. So every versus trace would have lost its axis rows, its family toggles, and its
pinned-axis labels — i.e. the feature would have been unusable from the card it was asked to be usable
from. Held as a separate field, the Y side keeps its identity and NOTHING on the card changes.

**Three bugs the tests caught, each from a different direction:**

1. **The compounding `vs`.** `BuildPickerExpression` = Y-half + `" vs " + XSpec`, and the Y half falls
   back to `ShortDescription` when `Slice` is null — which reads `Expression`, which already ends in
   `vs Pout`. One more edit and the spec reads `Gain vs Pout vs Gain`. The fallback now takes only the
   Y half of its own description. A fallback that reads a field the caller is about to rewrite is a
   loop waiting for a second edit.
2. **The card's error message never survived its own edit.** Every `CommitSpec` ends in
   `RebuildAndNotify`, which re-resolves the trace and OVERWRITES `ExpressionError`. So "No loaded data
   source named 'measured'" and "Only one 'vs' is allowed" were both set correctly and both gone by the
   time the UI read them. Fixed by moving BOTH messages into the resolve path: the card parks the raw
   `alias::Cube` text on the trace and `VersusResolver` reports the unmatched alias; `SetCubeDataFrom`
   re-checks the separator itself. **One error path, evaluated where the display reads it.**
3. **A Table's X column is sorted and de-duplicated** — correct for a sweep axis, wrong for a versus X,
   which is the VALUES of another quantity: Pout folds back past compression and can repeat, so sorting
   reorders the pairing and a repeat collapses two sweep points into one row. `TableColumn.PairByIndex`
   keeps sweep order and reads cell i from sample i.

**A family's shared X is the one structural assumption that had to change.** `SetFamilyData` took ONE
X array for all curves; a versus family cannot (Pout at 2.0 GHz is not Pout at 2.4 GHz).
`FamilyCurve.RawX` is per-curve, `BuildFamilyPath` uses `fc.RawX ?? _cubeXValues`, so every ordinary
family is untouched. The marker readout reads the MARKED curve's X — the trace-level array is curve 0's
and would misreport every other curve.

**There is no unit for a versus X, and there cannot be one from the data.** `DataCube` carries units on
**axes only**; cube VALUES have no unit anywhere in the model. So the X label reads `Pout`, exactly as
every Y label already reads `Gain`. Found while checking this: `AxesLimitsViewModel.XUnitLabel`
hardcoded `({FreqUnits})` for every Rect plot, so a Pin sweep's X limits ALREADY said "(GHz)" before
this feature existed — re-pointed at the new `Plot.XAxisUnitLabel`.

**Per-trace X label rows.** Rect drew ONE X label (from `Traces[0]`) while Y labels have always been one
per trace, in the trace's colour. `Plot.XLabelsDiffer` now drives one X row per trace when the X
quantities disagree, the Rect viewport shrinks to make room, and the Y labels' `" dimension mismatch"`
suffix is suppressed on exactly those plots — the rows say it better, and on a `Gain vs Pout` beside
`Gain vs Pin` plot the difference is deliberate rather than a mistake.

Tests: `PlotVersusTests.cs` (28 — grammar, resolution, families, cross-source, labels, Table, markers,
persistence) and `PlotVersusCardTests.cs` (9 — the card flow, typed specs, alias binding). Full
`tests/Ui.Tests` green (8,083).

### Round 2 — three things the card got wrong, all reported from one real trace (2026-08-19)

Owner's trace: `mag(Gp_dB[~, :]) vs HB1.V[~, :, "Vout", 2]`. Three separate defects fall out of it.

1. **"There doesn't seem to be a family button when the vs X checkbox is on."** The X rows only ever
   showed *Fix*, on the reasoning that X and family are inherited and therefore not the X side's to
   choose. That reasoning is right and the UI built from it is still wrong: the family marker was
   simply ABSENT from the half of the card the user was looking at, which reads as a missing control,
   not as an inherited one. **Every X-cube axis now gets a row with the same X/Fam/Fix control,
   DISABLED for the inherited ones**, with a tooltip saying it follows the Y side. Only a foreign
   axis's Fix value is editable. *An inherited state has to be shown, not omitted.*
2. **"Selecting a transform in the vs X space changes the y transform."** There was only one transform
   combo, and it is the Y side's — while the X axis must be REAL and `HB1.V` is complex. So the one
   control the user could reach moved the wrong half of the trace and the X side stayed unplottable.
   The vs row now has **its own transform**, written into the X spec as a function call
   (`mag(HB1.V[…])`) rather than a new field — that is the form `CubeTraceSpecParser` already reads,
   so a typed spec and a picked one are the same object. Picking a complex X **defaults to Mag**
   instead of parking the trace on an error, and None/Conj are not offered for a complex X.
   The X transform is read back from the SPEC first (combo second), or typing a spec without one
   would silently re-acquire the last picked transform on the next edit.
3. **"The expression did not result in an invalid y-label rendering."** The complex-X refusal reached
   `ExpressionError` and the card's spec box — and nowhere else, so the curve vanished with a label
   that still looked correct. The reason is structural and worth remembering: **the Y label is built
   from the trace's AUTHORING state** (`TraceLabeler.BuildCubeQuantity`: cube + pins + transform),
   which is perfectly well-formed when the RESOLVE failed. `RectValueInvalid`/`ScalarOnNonTableInvalid`
   are the only two failures it ever knew about, and both are *rendering* failures. It now appends
   `<invalid>` for any unresolved binding (`InvalidSpecText`/`ExpressionError`) — which also covers a
   cube missing after a re-run and a bad typed spec, neither of which said anything on the plot before.

Tests: `PlotVersusCardTests` grew `ComplexX_GetsItsOwnTransform_AndTheYTransformIsUntouched`,
`XAxisRows_ShowTheInheritedFamily_AndOnlyForeignAxesAreEditable`, and
`AFailedVersusBinding_MarksTheTraceInvalidOnThePlot` (the owner's exact expression, before and after
`mag()` on the X side). **The card tests also had to stop constructing a cube-bound trace with a NULL
`Slice`** — the picker cannot produce that state, and it was quietly sending the Y side down the
multi-cube expression path.

### Round 3 — the card's own churn, and a role that only looked shared (2026-08-19)

1. **"Selecting Measurements in the vs-X group combo blanks the source combo."** `RebuildXPicker` ran on
   every card refresh — i.e. after every edit anywhere on the card — and unconditionally cleared and
   rebuilt `XSourceEntries` from new item objects. Clearing an ItemsSource a ComboBox is bound to drops
   that ComboBox's selection, so the source combo went blank until the next refresh re-selected it.
   This is the `src/Ui/CLAUDE.md` ComboBox note from the other direction: **a stable item list is part of
   the contract, not an optimisation.** Every collection on the vs row now rebuilds ONLY when its content
   actually differs, and re-points its selection either way.
2. **"The X transform is set to mag when I switch X from a complex to a scalar value."** Right — the
   transform was carried across the signal change and only *upgraded* to Mag for a complex cube, never
   cleared for a real one. It is now re-derived from the NEW quantity alone (real → None, complex → Mag),
   which is the convention the Y side's own signal switch already followed.
3. **"X / Fam / Fix are just text — I can't click them."** They were disabled Borders, on the reasoning
   that the roles are inherited. But **inherited is not read-only** — the role is ONE state shared by
   both halves, so the buttons are now live and apply to the Y side's row, reusing its cascade. A
   FOREIGN axis (one the Y side lacks) genuinely can only be pinned, so it now shows no role buttons at
   all rather than two dead ones.

**The bug the third fix's test found, which nobody had reported yet:** an explicit X spec kept the roles
it was composed with. Press Fam on RFfreq and the Y half became `Gain[:, ~]` while the X half still said
`…[:, 0, …]`, which the resolver correctly refused — so the family silently produced nothing. The Y-side
flush (`FlushSliceAndRebuild`, which every Y role edit goes through) now regenerates the X spec from the
new slice before composing the expression text. **Editing one half of a mirrored pair has to rewrite the
other half, not just re-render it.**

### Round 4 — the shared axes needed a sentence, not a control (2026-08-19)

Three revisions of one row, all from owner reports, and the third made it worse:

1. shared axes omitted → *"there doesn't seem to be a family button when the vs X checkbox is on"*
2. shown, disabled    → *"they're just text, I can't click on them"*
3. shown, live        → *"does it make sense to have Pin as X, Fam and Fix as well? I am confused with
   the vs X area"* — because the vs row was now a literal duplicate of the trace's own axis rows a few
   centimetres above, editing the same state.

**The requirement was never a control.** What a user needs about a shared axis is to KNOW that the
family and the swept axis apply to the X half too — one sentence — while the editing stays where it
already was. Final shape: `Shares the axes above: Pin = X, RFfreq = fixed at 2.40 GHz` (the pinned VALUE,
not an index, since that is the frequency the X data is read at), and rows ONLY for axes the X quantity
has and the Y side does not.

**Diagnostic worth keeping: "two controls for one piece of state" is the smell.** Each fix was locally
reasonable and the set of them oscillated, because the question being answered ("how should this control
look?") had the wrong subject. When a second control appears for state something else already owns, the
answer is usually to delete it and say the thing in words.

En route, one genuine gap from the same report: **a shared axis's pinned VALUE was read-only in the vs
area** while its role was editable — the user set RFfreq to Fix and then could not say which frequency.
That inconsistency is gone with the rows themselves; the value lives on the axis row above, which has
always had a picker.

### Round 5 — two blank-card bugs with the same shape, and neither was in the data (2026-08-19)

Both reported as data problems, both actually the CARD failing to reflect a trace that was fine.

**1. "When I check the vs X checkbox, the data source combobox blanks (no options)."** Round 3 added a
CACHE (`_allXSignals` + `_xSignalEntry`) so the vs collections only rebuild when their content changes —
which fixed the churn that was dropping the source combo's selection. But the *teardown* path, which
clears the visible collections when a trace stops being versus, did not know about the cache: it emptied
`XGroups`/`XSignals` and left `_allXSignals` populated. So the next rebuild compared the stale cache
against an identical wanted list, concluded "nothing changed", and refilled nothing — untick, re-tick,
empty combos. **A cache and the thing it describes have to be torn down together**, which is why there is
now one `ClearXPicker()` instead of a clear at each call site. Reproduced against the owner's own
`results/Test.npy` before fixing, and the regression test was checked RED against the pre-fix code.

**2. "Copy and paste a plot with a plot-vs-X trace → the pasted trace has its vs X disabled."** The paste
is fine: `TraceConfig.XSpec` round-trips, the pasted trace keeps its X binding, and it goes on plotting
against Pout. What is wrong is that the **card's** vs state is synced by `RefreshDescription`, which
`TraceRowViewModel`'s constructor never calls — the identical hole `TraceCardConstructionInitTests`
documents for the network-metric row, rediscovered on a new row. A card built over an already-versus
trace (pasted, undone/redone, or restored from a `.cdd`) therefore came up unticked with an empty picker.
The constructor now calls `SyncVersusFromTrace()` beside the existing `RefreshNetworkMetricCard()`.
**Any new card state that RefreshDescription owns needs the same constructor call** — that is now twice.

Also here, from the same report's evidence: the default X quantity used to be "the first cube in the file
that isn't Y", which on a real run is a raw complex HB voltage — so the feature opened on an X that could
not be plotted without a transform. It now prefers a REAL sibling in the Y quantity's own group
(`Gain` → `Pout_dBm`), which is the PA case the feature exists for.

### Adjacent, and NOT part of this feature: a swept HB tone that never moves (2026-08-19)

Testing the family case was blocked by a run-time error that looked like a sweep bug and was not:

```
analysis HB1 type=hb Tone="2" ToneUnit=GHz ...
P1Tone:P1 ... Freq=RFfreq GHz
analysis HB1_sweep_RFfreq type=parametric_sweep Var=RFfreq Start=2 Stop=4 Step=1
→ Commensurability check failed: source 'P1' Freq=3E+09 Hz is not on the HB tone grid {f0=2E+09 Hz…}
```

The source's frequency follows the swept variable; the **analysis's own Tone is a literal**, so the HB
grid stays at 2 GHz and every point past the first is off-grid. **This is not a hand-authoring slip —
the shipped template `src/Ui/resources/schematic-templates/FET_Harmonic_Balance_Sweep.csch` carried it**:
its P1Tone is `Freq = RFfreq GHz` and its global is `RFfreq = 2`, but its HB card's `ToneExpr` was the
literal `"2"`, so the template's own frequency sweep could never run past its first point. Fixed in the
template (`ToneExpr: "RFfreq"`, `ToneUnit: GHz` — which starts at the same 2 GHz and now follows the
sweep). `Tone` has always accepted an
expression (`HbEngine.Resolve` → `FreqUnit.ResolveHz`), so `Tone="RFfreq"` is the whole fix — verified
end to end through `Cli hb` on the owner's own netlist (3 × 2 points, clean Pout/Gain family).
The message named the source, which is the half that is RIGHT, and sent the reader to the wrong place.
`HbEngine.SweptToneHint` now names the variable the source is following and the fix, gated on that
variable's current value actually matching the off-grid tone (accepting the unit-less spelling too,
since `Freq=RFfreq GHz` applies the unit at the use site). Test:
`P1ToneTests.T7b_OffGridSourceFollowingASweptVariable_NamesTheVariableAndTheFix`.

## A curve tracer auto-opens as a curve tracer: the probe current, as a family (2026-08-18)

Owner: *"User runs DC analysis and sweeps VGS + VDS for a Curve Tracer. There is a probe usually called
IDS or IP1. Can a new data display automatically populate with the family? Expression is
`DC1.I[~, :, "IDS"]`."* Same session as the measurement-preference entry below, and the same argument
one step further: seed the thing the designer asked to observe, plotted the way the run was set up.

**Two independent things were wrong, and the axis order is the key to both.** Verified by running the
shipped `FET_Curve_Tracer` nesting (DC1 ← sweep VDS ← sweep VGS) through `ParametricSweepEngine` and
exporting it — not read off the code:

```
[] V              rank=3  VGS:5 x VDS:6 x node:3(n_g,n_dd,n_d)
[] I              rank=3  VGS:5 x VDS:6 x branch:1(IDS)
[] __ProbeBranches rank=1 probe:1(IDS)
```

**Each `parametric_sweep` nesting level PREPENDS its axis**, so the OUTERMOST sweep is axis 0 and the
innermost is last. That is the fact the whole slice rule turns on.

1. **The wrong axes.** `BuildDefaultSlice` takes the first non-structural axis as X — VGS — and pins the
   rest, giving drain current against the GATE voltage at VDS = 0: a flat line. `BuildSeedSlice` now takes
   the INNERMOST swept axis as X and promotes the outermost to `AxisRole.FamilyIterate`. Structural axes
   stay pinned at index 0 *carrying their label*, which is what puts `"IDS"` in the expression instead of
   a bare index.
2. **The wrong cube.** With no measurements in the run, the seed took the first plottable cube — `V`, i.e.
   a node voltage (and the first node is the gate supply, so the plot was literally the sweep against
   itself). A placed `IProbe` is the same kind of signal as a measurement expression: something the
   designer explicitly put there to be seen. So a probe-current cube now outranks raw outputs, below
   measurements.

**`__ProbeBranches` is what makes rule 2 exact.** A DC run's `branch` axis IS the probe list, but an HB
run's is not — it enumerates every DEVICE branch (`M1:g`, `M1:d`, …), so "prefer a labelled branch axis"
would have re-pointed every bare HB run to an arbitrary device current for no reason. Both engines write
`__ProbeBranches` with the placed probes, so `IsProbeCurrent` requires the branch labels to MATCH that
list. DC matches; HB does not.

**Two deliberate limits.**

- **A cube with a `freq` axis is left alone.** Frequency is always the natural X, so the default slice was
  already right and an S-parameter run already opened on a readable plot. Promoting its sweep to a family
  broke `SparamRunAddTraceTests.SweptS_Family`, which documents the seeded-then-manually-promoted
  contract — the test was right and the rule was overreaching.
- **The family is capped at `Trace.MaxFamilyCurves`** (101), the renderer's own guardrail rather than a
  second number. The renderer clamps a long family and says so; a SEEDED trace showing the first 101 of a
  500-point sweep would be claiming to be the whole picture, so past the cap the axis is PINNED instead —
  keeping the corrected X, since current against VDS at one gate voltage is still the right pair of axes.

Result, from the real run: `I[~, :, "IDS"]` — five curves (one per gate step), six points each (the VDS
sweep), family axis VGS. *Note for anyone testing this:* a family trace's data lives in
`Trace.FamilyCurves`, and `Trace.Points` stays EMPTY — asserting on `Points` reads as "the seed renders
nothing" when it is working.

## The auto-seeded trace prefers a MEASUREMENT, and the group is what says so (2026-08-18)

Owner: *"if an HB analysis is performed with many high level measurement expressions in the schematic …
it is unlikely that the user will want to plot voltage at a specific node. Instead, let's plot a
measurement expression … I just want to setup the user with something that makes it easy for them to
customize the data display."*

A run that auto-creates a `.cdd` seeds one trace through `AddTrace` →
`PlotInspectorViewModel.FirstPlottableCubeName`, which returned the literal first plottable cube. For a
swept HB that is `V`, of rank 3: **`[Pin × node × harmonic]`**. The default slice pins all but axis 0, so
the display opened on the voltage at one arbitrary node at one arbitrary harmonic — for a schematic whose
entire content is measurement expressions.

**Measurement cubes are filed in their own DataSet group, and it survives the `.npy`.**
`SchematicRunService` writes them to `DataSet.MeasurementsGroup` (`"measurements"`), which is
bare-resolvable like the default group, and `NpyWriter` records the group list. So the preference needs no
heuristic at all — no guessing from cube names, no inferring "already reduced to the sweep" from the
absence of a `node`/`harmonic` axis. **Established by exporting a real run and reading it back**, not from
the code: `Cli hb` over a `parametric_sweep` of six Pin values wrote

```
[]             V              rank=3 Complex  Pin:6 x node:6 x harmonic:5
[]             Converged      rank=1 Real     Pin:6
[measurements] Pin_avail_dBm  rank=1 Real     Pin:6
```

and the seeded trace is now `Pin_avail_dBm` with six points running −10 → 0 dBm.

**Emitted BARE, no `measurements.` prefix** (owner, on seeing it): a measurements-group cube
bare-resolves (`DataSet.Resolve` tries the default group then the measurements group), and both the trace
picker (`TraceRowViewModel.RebuildSignals`) and the expression parser (`TraceExpression`) already emit
these bare for exactly that reason — so `FirstPlottableCubeName` qualifying them was the one place out of
step, and it put a prefix in the expression box that the user never needs to type. Only ANALYSIS-group
cubes stay qualified, because a bare `V` would resolve to the wrong group.

**Which measurement: the first REAL one in enumeration order.** That order is the order the designer
declared them in — the only opinion the dataset carries about which one matters — and for the shipped
`FET_Harmonic_Balance_Sweep` template it is `Pin_avail_dBm`, the owner's own pick, for the reason they
gave: a plain 1:1 line against the swept drive is immediately readable. Real before complex because a
complex cube needs a transform chosen before it renders as anything.

Everything else is unchanged: the loadpull path still takes its two contour plots ahead of this, and a run
with **no** measurements (DC, a bare HB, an imported Touchstone) seeds exactly the cube it always did. The
change is one extra preference inside one method, so the manual **Add Trace** button gets the better
default for free.

*Test trap worth knowing:* a seed that names the right cube but resolves to nothing renders an empty plot,
which is worse than the old behaviour and invisible to a name-only assertion. `AutoSeedTracePrefersMeasurementTests`
asserts the resolved point count and the X range as well as the cube name.

## A cube marker's frequency lives in its POSITION (2026-08-13)

Switching a trace from S(1,1) to a stability circle sent its marker to 0 Hz, where every lookup read
NaN. Two independent faults, both on the S-param → circle direction:

1. **`PlotControl.SnapMarkerToTrace` deliberately never assigns `Marker.Freq` for a cube trace** —
   `CubeMarkerIndex` re-derives the sample from the position on every read — and markers are
   constructed with `freq: 0.0`. So a marker that has only ever lived on a cube trace has
   `Freq == 0`. Harmless there, fatal the moment the trace becomes network/derived, where `Freq` IS
   the identity. New `Trace.CaptureMarkerFrequencies()` reads it out of the position (nearest cube X
   sample, frequency axis only — a Pin sweep has no frequency to carry and must not invent one), and
   `OnSelectedSignalChanged`'s network branch calls it **before** clearing the cube binding, while
   the cube X values are still there to read.
2. **The `Derived` setter's own snap loop matched with `f == m.Freq - 1e-6`** — an exact float
   comparison against a *shifted* value, so it never matched and every marker fell through to
   `Data.Frequencies.Length - 1`. The marker was snapped to the LAST frequency's circle while its box
   still reported the original frequency. It also zeroed `PositionStatic` first, so "nearest point on
   the circle" was measured from the origin and the marker teleported. Now: `NearestFrequencyIndex`
   (nearest, never equality — a frequency arriving from another mode is not bit-identical to a
   sample), position kept, shortest move onto that frequency's circle.
   `FindNearestPointOnStabilityCircle` also gained a `freqIndex < 0` guard and now returns the
   `+real` perimeter point when queried exactly at the centre, instead of null (which left the marker
   off the locus).

Tests: `StabilityCircleMarkerTransitionTests` (5), verified to fail without the fix (4 of 5 red).

**Verified on the owner's own file** (`results/dataset.cdd` + `dataset.npy`, the non-uniform 4-port):
marker 0 Hz → 1.19 GHz, landing 1.9e-8 from that frequency's circle perimeter, angle preserved.

**Not a bug, checked in full:** the same file's marker reported `Γ=1.023∠−15.14°` alongside
`impedance=374.8∠−95.07° Ω`. Those are consistent — 50·(1+Γ)/(1−Γ) = 374.9∠−94.99°, i.e.
−33.1 − j373.3 Ω — and the marker sits 0.000000 from the 1.19 GHz source-stability circle. |Γ| > 1
on a stability circle is ordinary (µ′ = 1.015, unconditionally stable, so the whole circle lies just
outside the unit disc and every point on it is a small negative resistance). The confusion was the
**MA display format**: `FormatImpedance` renders through `Marker.FormatComplex`, which honours the
marker's `MatrixFormat`, so an impedance can appear as magnitude∠angle — or, in DB mode, as
`20·log10(|Z|) dB`. Left as-is, but that is where to look first if this is reported again.

## A cube binding and a derived metric are mutually exclusive — cube wins (2026-08-13)

Picking "Load Stability Circles" on a simulated 4-port run and then picking `S(1,1)` again left the
trace in **both** states: `OnSelectedSignalChanged`'s cube branch never reset `Trace.Derived` (only
the network branch did). One cause, two symptoms that looked unrelated:

- **S(1,1) never appeared.** `Trace.BuildPath` tests `IsCubeBound` **before** `IsDerived`, so it
  built a cube path and filled `Points` — but `TraceRenderer.BuildPath` branches on
  `IsStabilityCircle`, which was still true, so it drew the **stale circle geometry** and ignored
  `Points` entirely. Nothing in the cube path clears `StabilityCircleCentres`/`Radii`/`StableInside`
  — only `BuildDerivedPath`/`BuildMatrixPath` do, and neither runs for a cube trace.
- **The In/Out port selectors stayed on the card.** `TraceRowViewModel.ShowPortSelectors` reads
  `Trace.Derived`. The property *was* re-raised by `RefreshDescription` → `RefreshNetworkMetricCard`
  — it just still answered "yes". A property-change notification proves nothing when the underlying
  state is the thing that is stale.

**Fixed on the two setters that make a trace cube-bound** — `Trace.CubeName` and `Trace.Expression`
are now real properties that call `DropDerivedForCubeBinding()` on a **non-null** assignment (the
null guard matters: the network branch sets both to null *before* assigning `Derived`, and a drop
there would fight it). One rule covers the picker, a typed spec, and a `.cdd` load. `Trace.Derived`'s
setter now also clears the circle geometry when set to `None`, so the geometry cannot outlive the
mode that owns it whoever does the reset.

`.cdd` files saved in the broken state load correctly without extra work: `DataDisplayViewModel`
restores `Derived` only on its non-cube-bound branch.

Tests: `StabilityCircleSignalSwitchTests` (6) — the round trip both ways, the geometry/`Points`/card
state after the switch, the two setters at model level, and the null-assignment guard. Verified to
fail without the fix (3 of 6 red).

## Stability-circle marker impedance (2026-08-13)

A marker on a load/source stability circle sits on a Γ-plane **locus**, not on an S-matrix element,
so its impedance must come from the marker **position** at the reference the locus lives in. Two
defects, both in `Trace.GetMarkerImpedanceString`:

1. **The per-port ("unusual source") branch ran before any derived check** and read `S[Row, Col]` —
   which for a derived trace is **S11**, since `Derived`'s setter forces `Row = Col = 0`. The readout
   was a constant that did not move when the marker did. Only reachable on a non-uniform source,
   which is where it surfaced. The derived case is now handled **first**, ahead of both branches.
2. **The reference was `Trace.Z0`/port 1's**, but `BuildDerivedPath` hands the circle routines the
   2-port from `NetworkMetrics.TwoPortUniformReal`, which renormalizes **both** ports to
   `Re(z0[InputPort−1])`. New `Trace.DerivedGammaReferenceZ0` mirrors that target exactly — so it is
   the input port's reference, not port 1's, and its **real part only**. Change one without the other
   and the drawn circle silently disagrees with every readout taken on it.

`MarkerReferenceZ0` returns it for any derived trace, which also fixes the info box's `Z0=` line and
the VSWR locus reference. It deliberately **ignores `Z0OverrideEnabled`/`Trace.Z0`**: the Z0 control
is not shown for a derived trace and `BuildDerivedPath` never consults it, so honouring it would
report an impedance the drawn circle does not have.

Also extracted `Trace.SourceZ0PerPortResolved(nPorts)` — the "true per-port references" expression
was copied verbatim in three places (`BuildDerivedPath`, `GetDerivedMetricArray`, `MuString`), and
all derived paths must agree on it or the curve and its readouts diverge.

Tests: `StabilityCircleMarkerImpedanceTests` (7), verified to fail without the fix (5 of 7 red).

## Z0 override is the gate, not a label (brief-dd-z0-nonuniform-override, 2026-08-13)

**Corrects the brief below.** Z1/Z2 made the renormalization to `Trace.Z0` *unconditional* — the
Override checkbox only controlled whether the Z0 *box* was editable, and `Trace.Z0` was seeded from
the source's **port-1** reference. For a uniform source that is invisible (port-1's value IS every
port's value). For a run with per-port `Term` impedances it is destructive: every port was silently
re-referenced to port 1's value, so a design genuinely matched into a 12 Ω port-2 read its match
against 50 Ω instead. Owner's report: a −20 dB return loss displayed as −4 to −6 dB.

**The rule now, and it is one sentence per state:**
- **Override OFF ⇒ absolutely no renormalization**, whatever the source's per-port references are.
  The trace shows the source's own data; `Trace.Z0` is a read-only mirror of port 1 and is not used
  to transform anything.
- **Override ON ⇒ every port renormalized to the user's uniform `Trace.Z0`**, starting from the
  source's true per-port `SourceZ0PerPort` (so a non-uniform source is accounted for, not ignored).

**`Trace.Z0OverrideEnabled` is the single gate**, and it lives on the MODEL, not just the row VM —
every renormalization site consults it: `PlotInspectorViewModel.ResolveNetworkParamCube` (the cube
path's one interception point), and, on the network/SNP path, `Trace.BuildMatrixPath` /`DataPoint`
/`GetMarkerDataPoint`/`GetMarkerImpedanceString`, in both their per-port and uniform branches.
`TraceRowViewModel` mirrors the checkbox into it (including from the ctor, so a `.cdd`-restored or
copied trace keeps its state) and it persists as `TraceConfig.Z0Override`.

**What is deliberately NOT gated:** derived quantities (µ, µ′, |Δ|, MaxGain, stability circles) and
Z/Y conversion still renormalize internally and unconditionally. Those are only *defined* at a
uniform real reference — that renormalization is mathematics, not a display choice.

**Marker readouts follow the same reference, per PORT.** New `Trace.MarkerZ0` — the port's own
reference with Override off, the uniform override Z0 with it on — replaces bare `Trace.Z0` in the
impedance readout, the info box / marker editor `Z0=` line, and the VSWR locus reference
(`PlotRenderer`, `PlotControl.ResolveVswrPlaneAndZ0`). Without it an S(2,2) trace on a 12 Ω port
reported its impedance against the port-1 50 Ω. The cube path gets its port index from the pinned
`"i"` slice (`CubeReflectionPortIndex`); the network path uses `Row`. **The impedance is
reference-independent and the tests pin exactly that**: port 2 of the 50↔12 Ω transformer reads
12 Ω *both* with Override off (S22 = 0 against 12 Ω) and with Override on at 50 Ω (S22 = −0.6129
against 50 Ω) — two different Γ values, one physical impedance. That round trip is the strongest
available check that both branches are right.

**Two consequences worth knowing.** The `" @ Z0=…"` Y-label token is now gated on Override too — with
Override off nothing was re-referenced, so the token would misstate the reference (this includes the
old "an unusual source is always re-referenced" arm, which no longer holds). And
`OnZ0OverrideEnabledChanged` now rebuilds in BOTH directions: turning Override *on* changes the
rendered data for a non-uniform source before the box is ever edited, which the old
off-branch-only rebuild never redrew.

**Test oracle worth reusing:** an ideal 50 Ω ↔ 12 Ω transformer, `S = [[0,1],[1,0]]` at its own port
references — a perfect match. Renormalized to a uniform 50 Ω it reads |S11| = (50−12)/(50+12) =
0.6129 → −4.25 dB, *exactly* the reported symptom. The two behaviors are separated by the largest
possible margin and the expected value is hand-checkable. `Z0NonUniformOverrideTests` (10 tests);
`PerPortZ0ComputeTests.NonUniformSource_S_RenormalizesOnlyUnderOverride` replaces the old
`NonUniformSource_S_Renormalizes`, which asserted the unconditional behavior.

## Z0 renormalization — S-param and loadpull traces (brief-dd-z0-renormalization, 2026-08-13)

Five slices, Z1–Z5. One Z0 field per trace (`Trace.Z0`, already `Complex`, default 50+j0) — no
`stos()` expression function (§0's decision). Builds on brief-dd-network-params-and-stability
(`NetworkMetrics.IsNetworkParamCubeSpec`/`ConvertSCube`) and brief-dd-plot-type-integrity, both
above.

- **Z1 — cube-bound S/Z/Y traces render at `Trace.Z0`.** New `RfCore.Data.NetworkMetrics.
  RenormalizeSCube(sCube, z0Src, z0New)` mirrors `ConvertSCube`'s per-leading-axis-block loop but
  calls `RFNetwork.SToS` instead of `SToZ`/`SToY` — a whole-matrix operation, never an element-wise
  shortcut. `PlotInspectorViewModel.ResolveNetworkParamCube` is the single interception point: called
  from `SetCubeDataFrom` right after `var cube = ds[t.CubeName]`, before ANY slicing — so it's the
  one place that feeds Rect/Smith/Polar/Table AND every marker/table readout downstream (via
  `_cubeComplexValues`). Identity fast path (every port's source Z0 already equals `t.Z0`) returns
  the cube unchanged — a default-50Ω trace on a default-50Ω source is byte-identical to before this
  brief. Also stamps `Trace.SourceZ0PerPort`/`SourceZ0IsUnusual` for cube traces — **reusing the same
  two fields the network/SNP path already used** (no parallel fields), classified via
  `DataSetBuilder.ClassifyZ0` (not UniformReal ⇒ unusual). `TraceRowViewModel.IsCubeNetworkParamTrace`
  mirrors `ShowMatrixTypeCombo`'s existing cube-branch pattern; `ShowZ0Control`/`ShowZ0Row` now cover
  both a scattering network trace and a cube-bound network-param trace. A freshly-picked network-param
  cube signal (`OnSelectedSignalChanged`) seeds `Trace.Z0`/`Z0String` from the group's own port-1
  reference — otherwise a stale default 50Ω would silently renormalize a non-50Ω-native source the
  first time it's plotted, before the user ever touches Override.

- **Z2 — complex Z0 + reconsidering "unusual → disabled."** `RenormalizeSCube` rejects any
  `Re(Z0) ≤ 0` target with `ArgumentException` (the power-wave form divides by `√Re(Z0)`);
  `TraceRowViewModel.OnZ0StringChanged` catches parse failure AND `Re(Z0) ≤ 0` at entry, surfacing a
  new `Z0ErrorText`/`HasZ0Error` (wired as a tooltip + inline text on the Z0 box in
  `PlotInspectorView.axaml`) instead of silently no-op'ing or throwing three layers down. **The old
  "non-uniform source → Z0 box replaced by a static 'Multiple Port Normalization' label, no renorm"
  rule is gone** — `IsMultiPortNormalization` no longer gates `ShowZ0Control` at all; it's purely the
  "badge" signal now (`ShowZ0Badge`/`Z0BadgeTooltip`, extended to cover a cube network-param trace the
  same way `ShowZ0Control` was). No concrete correctness reason was found to keep the block —
  `RFNetwork.SToS` already renormalizes a per-port/complex source to a uniform target natively. The
  network path's three "renorm disabled" per-port branches (`Trace.BuildMatrixPath`, `Trace.
  DataPoint`, `Trace.GetMarkerDataPoint`) now renormalize the FULL matrix (`SToS(mat, sourceZ0,
  Z0Array(Z0, nPorts))`) before extracting `[Row,Col]`, same "matrix op first, then slice" discipline
  as Z1 — for `MatrixType.S` only; Z/Y stay computed straight from the raw per-port source (already
  correct, reference-independent — same invariant Z1 exploits, not a coincidence). The Smith/Polar
  chart grid itself is unaffected by a complex reference — only data-point positions move, confirmed,
  no rendering-math change.

  **Discovered while pinning §1's "order commutes" gate as a test (the brief explicitly asked for
  this instead of assuming it):** `RFNetwork.SToS` is the power-wave (Kurokawa) bilinear form —
  its own doc comment: uses `Conjugate(z0)` in its P/Q coefficients. `RFNetwork.SToZ`/`SToY` are the
  ORDINARY (non-power-wave) `√Z0` form — no conjugate anywhere. The two conventions coincide when Z0
  is real (conjugate is a no-op) but genuinely diverge for a COMPLEX reference. This is not
  introduced by this brief — `NetworkMetrics.TwoPortUniformReal`/`FullUniformReal` (R-stb-1..6)
  already restrict their own renormalization target to REAL for exactly this reason ("The uniform
  real target is the real part of the input port's reference impedance"). Practical consequence: a
  Z/Y cube trace's displayed value is invariant to `Trace.Z0` for a REAL override (pinned by
  `RenormalizeSCube_ThenConvert_CommutesWithDirectConversion_RealTarget`) but drifts slightly for a
  COMPLEX one (pinned, not swept under the rug, by `..._DivergesFromDirect_ComplexTarget`). Fixing
  the underlying gap (making `SToZ`/`SToY` power-wave-aware, or `SToS` ordinary-aware) would touch
  every S/Z/Y conversion call site in the engine and UI — out of scope here; documented at the call
  site (`PlotInspectorViewModel.ResolveNetworkParamCube`'s doc comment) so it isn't silently
  rediscovered later.

- **Z3 — Y-axis label token.** `Trace.RectYLabel` appends `" @ Z0=" + ComplexStringHelper.
  Format(Z0) + "Ω"` when `Trace.IsZ0ReReferenced` (new private property): for a network trace,
  non-derived `MatrixType.S` only (matches `ShowZ0Control`'s original network gating — a Z/Y network
  trace or a derived metric never exposes the Z0 field, so its `Trace.Z0` is an inert default that
  must never spuriously trigger a token) and `Z0 != Data.Z0`; for a cube trace, any network-param
  element (`SourceZ0PerPort` populated) and `Z0` differs from the source's per-port value. A
  genuinely non-uniform/complex ("unusual") source has no single native reference to be "unchanged"
  from, so the token always shows once `SourceZ0IsUnusual` — read as the resolution of the brief's
  "compare against the source, not literal 50" rule for that case. Byte-identical when unchanged
  (hard gate, pinned). Contour traces: `RectYLabel` already returns `""` immediately — untouched, no
  token path reachable.

- **Z4 — marker/table readouts.** `Trace.GetMarkerImpedanceString`'s `if (IsCubeBound) return ""`
  is now a real branch: new private `Trace.IsCubeReflectionElement` (bare cube name "S", pinned
  i == pinned j, read off `Slice`) gates it; because Z1 already renormalized `_cubeComplexValues` to
  `Trace.Z0` upstream, the formula is the SAME shape as the network path's uniform branch, just fed
  a cube-sourced sample — factored into one shared `Trace.FormatImpedance(s, z0, m)` used by both
  paths (no second formatter, per the brief). Off-diagonal or non-S cube-bound traces: `""`, no
  impedance meaning. `MarkerShowsImpedance` gained the matching cube branch. Wired into
  `BuildCubeMarkerBoxLines` the same way the network path wires it into `BuildMarkerBoxLines`. The
  network path's own per-port impedance branch (`GetMarkerImpedanceString`'s `SourceZ0IsUnusual`
  case) also switched from reading `sourceZ0[Row]` straight off the stored S to renormalizing the
  full matrix to `Trace.Z0` first (§2's alignment). Table cells need no separate change — they
  already read `_cubeComplexValues` via `FormatCubeCell`, fixed by Z1.

- **Z5 — loadpull Γ-grid renormalization (`RfCore`).** `LoadpullSurface.RenormGamma` generalized to
  `RenormGamma(Complex gammaSrc, Complex z0Src, Complex z0New)`: `Z2G(G2Z(gammaSrc)*z0Src / z0New)`
  — an exact generalization of the old real-only `z2g(50*g2z(X)/Z0)` (the algebra holds for a
  complex `z0New` too: `Z2G(z) = (z-1)/(z+1)` on a normalized `z = Z/Z0` reduces to `(Z-Z0)/(Z+Z0)`
  by pure cross-multiplication, no conjugation involved — unlike the SToS/SToZ gap above, THIS
  formula genuinely does commute for any complex reference). Short-circuits on `z0Src == z0New` so
  the default-50Ω case stays bit-exact. **`z0Src` default, stated plainly, not buried:** this
  codebase carries NO per-run "loadpull reference Z0" in the DataSet today —
  `LoadpullExportModel.cs` and the pre-brief `RenormGamma` both hardcoded 50 Ω for the stored Γ grid;
  `LoadpullSurface.AssumedSourceZ0 = 50.0` (new named constant, with the same comment) is where a
  future per-run reference would plug in if the loadpull format ever grows one.
  `double? z0` → `Complex? z0` widened on `Reduce`, `Fit`, `MaxPower`, `MaxEfficiency`,
  `MetricAtCoord`, `GetMxx` (private), `VswrCirclePoints`/`VswrBoundingBox` (private — already
  delegated to the public `Complex`-typed `VswrLocus`), and the `FitKey`/`LoadpullFit` records' `Z0`
  field (already part of `FitKey`'s record equality, so cache correctness — a different reference
  must not share a cached fit — falls out for free; pinned anyway since the brief calls it the
  highest-risk regression). **Deliberate non-goal:** `GetPowerSweep`/`BuildStackAtCompression`/
  `StackKey` were NOT widened — confirmed nothing in the UI calls `GetPowerSweep` yet (only
  `LoadpullPowerSweepTests` exercises it directly), so it's unreachable from the trace-Z0 wiring;
  leaving its `double? z0` as `double?` is intentional, not an oversight, so nobody "fixes" the
  inconsistency later without knowing why. Γ-plane only: `Reduce`'s renorm branch stays gated
  `plane == SurfacePlane.Gamma`, unchanged.

  `TraceRowViewModel.RebuildContour` computes `Complex? z0 = plane == Gamma ? Trace.Z0 : null` and
  threads it into every `surface.Fit`/`surface.Reduce` call and the `cd.EvaluateMetric` closure
  (`RecommendedMxx`/`RecommendedBox` already read `fit.Z0` internally once `fit` carries it — no
  separate param needed there). New `ShowContourZ0Control => IsContourTrace && PlotType is Smith or
  Polar` gates a NEW Z0 row inside the contour trace body in `PlotInspectorView.axaml` (the existing
  S-param Z0 row lives inside the `IsStandardTrace`-gated section, which a contour trace never
  enters — a contour and a network/cube trace never coexist on one `Trace`, so this reuses the exact
  same `Z0String`/`Z0OverrideEnabled`/`Z0ErrorText`/`IsZ0Editable` machinery, not a parallel one).
  `SeedZ0FromSource` gained a contour branch (seeds 50+j0, matching `AssumedSourceZ0`, since a
  contour has no "source port-1" concept). A contour's `RebuildAndNotify`/`BuildPath` sweep never
  reaches `RebuildContour` (`Trace.BuildPath` falls through to the network path for a contour trace
  — contour rendering is deliberately driven only by explicit `RebuildContour` calls, same as every
  `OnContourXxxChanged` handler already in this file), so the Z0 box's change handlers route through
  a new small `RebuildAfterZ0Change()` that calls `RebuildContour()` directly for a contour trace
  instead of `_parent.RebuildAndNotify()`. On the Z plane, `z0` is `null` regardless of what
  `Trace.Z0` holds, so a stale override from a prior Smith/Polar view cannot leak into a Z-plane fit
  — verified directly (editing Z0 via the normal VM path on a Rect-plot contour changes `Trace.Z0`
  but leaves `cd.Grid` byte-identical).

**Test-harness trap hit while writing the Ui-side gate tests (recorded so it isn't rediscovered):**
a `Trace` built directly with `CubeName` set but `Slice = null` and then handed to
`TraceRowViewModel`/`PlotInspectorViewModel` never resolves — `RebuildSignals`' own auto-select runs
with `_suppressDataCallback = true` (by design, to avoid the picker "revert bug"), so it sets the VM's
`SelectedSignal` display property WITHOUT ever calling `OnSelectedSignalChanged` and therefore without
ever writing `Trace.Slice` back. A test that then does `row.SelectedSignal = row.AvailableSignals.
First(x => x.Label == "S(1,1)")` picking the SAME item the auto-select already landed on is a
REFERENCE-EQUAL no-op under CommunityToolkit's generated setter — `OnSelectedSignalChanged` never
fires, `Trace.Slice` stays null forever, and every downstream `Points`/`_cubeComplexValues` read is
silently empty. `VirtualZYCubeTests`' existing tests all sidestep this by picking a port pair (or
`MatrixType`) genuinely different from the default before picking the real target; the new
`Z0RenormalizationTests.SelectSignal` test helper does the same by construction (bounces through a
different item first when the target is already selected) rather than relying on every test author to
remember it by hand.

**Tests:** `tests/RfCore.Tests/Z0RenormalizationTests.cs` (8) — `RenormalizeSCube` round-trip
identity, "order commutes" for a real target / diverges for a complex one (Re(Z0)≤0 throws), Γ-grid
`Reduce` identity at the default 50Ω / renormalizes to 25Ω matching a hand computation, fit-cache
distinguishes-then-reuses-identical, Z-plane fit unaffected by z0. `tests/Ui.Tests/
Z0RenormalizationTests.cs` (12) — cube S(1,1) at an overridden Z0 matches `RFNetwork.SToS` to 1e-6
(float `Points`, not 1e-12 — `Vector2` is `float`), two traces of one cube at different Z0 render
distinct loci, complex Z0 renormalizes and renders, `Re(Z0)≤0` refused with `Trace.Z0` left
untouched, a non-uniform per-port source renormalizes to uniform AND the badge still shows unusual,
the Y-label token (byte-identical / shown / 75Ω-source-at-75Ω-shows-none / contour-never-shows-one),
cube-bound reflection-element marker impedance matches the shared formatter exactly (off-diagonal has
none), contour Z0 control gated to Γ plane, and `RebuildContour` Z0 threading moves the Γ grid per a
hand computation while leaving a Z-plane grid provably untouched. Two PRE-EXISTING tests updated to
match the new (intended) behavior: `Z0OverrideTests.NonUniform_ShowsControlBoxWithBadge` (was
`..._ShowsLabelNoBox` — the box is shown now, not hidden) and `PerPortZ0ComputeTests.
NonUniformSource_S_Renormalizes` (was `..._NoRenorm` — an unusual-source S trace at the default Z0
now renormalizes against the true per-port source rather than returning the stored value verbatim).

`dotnet test tests/RfCore.Tests` — 298 passed. `dotnet test tests/Ui.Tests` — 6526 passed.
`dotnet test tests/Firewall.Tests` — 6 passed (separate invocations per the root `CLAUDE.md`).

## Loadpull contour UX round 8 (brief-dd-loadpull-contour-ux-round8, 2026-08-13)

Four slices, C1–C4. `src/Ui/Harmonica` untouched (verified via `git status`).

- **§1 — contour Mode-1 marker glyph.** Scope is narrowly the **ringed circle** glyph
  (`MarkerRenderer.DrawSymbol`, `marker.MarkerKind == Contour && !marker.ContourSnapped`) — the
  triangle (every other marker kind, AND a Mode-2/`ContourSnapped` contour marker) is untouched,
  per the brief's "keep the ContourSnapped/mode-2 distinction."
  - **Size:** `ContourMarkerRadius = max(6f, min(canvasW,canvasH)*0.020)`, replacing the old
    `ts*0.5f` — matches harmonicaRF's termination-marker rule
    (`HarmonicaPanelRenderer.DrawMarkers`) exactly, canvas-proportional (never × zoomLevel, per
    round-7 §2). Name font size for this glyph is now `r*1.15f` (was `SymbolTextSize(...)`).
  - **Name placement:** `marker.Name.Length <= 2` → centred INSIDE the disc, harmonicaRF's
    metrics (`PlexBold` at `r*1.15f`, baseline `centre.Y + ts*0.36f`, always black — the disc
    fill is deliberately light enough for this). `> 2` chars → unchanged: centred above at
    `dataPx.Y - ts - 4f`, in `theme.TextColor`.
  - **Fill colour:** `MarkerRenderer.ResolveContourMarkerFill()` (internal, unit-tested directly)
    — Bone colormap sampled at **t=0.5**, lightened toward white until luminance clears a
    **0.70 floor**. Both numbers picked by eye against a Bone-filled contour (no owner
    round-trip on the exact values yet — flag if they read too light/dark against a real render).
    Mirrors round-7 §3's `ResolveBaseLineColor` luminance-*ceiling* helper, inverted for a
    light-background need.
  - **`SymbolHitRadius`** updated in step: `1.5×` the new Mode-1 disc radius when applicable,
    else unchanged (`1.5×` `SymbolTextSize`).
  - Tests: `MarkerGlyphContourTests.cs` (6) — pixel-probe via `SKSurface`/`SKBitmap.GetPixel`
    (name-inside vs name-above ink presence), hit-radius formula at two canvas sizes, Mode-2
    untouched, fill luminance clears the floor. `SkiaFonts.TestOverrideTypeface =
    SKTypeface.Default` is required (`PlexBold` cannot load headlessly).

- **§2 — Rect contour trace defaults to `LabelSpacing = 150`.** Set in
  `PlotInspectorViewModel.AddContourTrace` alongside the other plane-dependent defaults
  (`plane == SurfacePlane.Z ? 150.0 : 30.0`) — `ContourData.LabelSpacing`'s own default (30) is
  untouched, so Smith/Polar and an already-saved `.cdd` are unaffected. Tests in
  `ContourTraceCardTests.cs` (`AddContourTrace_RectPlot_LabelSpacing150` /
  `..._SmithPlot_LabelSpacing30`) run against the real `Ideal_GaN_FET_1p6_mm_1p8_GHz.spl` fixture.

- **§3 — Heatmap withdrawn from the picker, code intact.**
  `TraceRowViewModel.ContourFillOptions` now returns `[None, Topography]` as a literal array
  instead of `Enum.GetValues<ContourFillSelection>()`. `ContourFillSelection.Heatmap`,
  `ContourFillKind.HeatMap`, `ContourFillType.HeatMap`, `ContourData.Scatter`, the renderer's
  heatmap branch, and even the (already-orphaned, never XAML-wired) `SetHeatMapFillCommand` are
  all untouched — restoring one list re-enables the experiment.
  **Verified, not assumed:** the `IconSelectButton`'s current-selection glyph binds its
  `ContentControl.Content` directly to `SelectedItem` (`PlotInspectorView.axaml`'s
  `ControlTheme` for `IconSelectButton`), NOT looked up against `ItemsSource` — so a `.cdd`
  saved with Heatmap selected shows "Heatmap" on the button (via `SelectedContourFill`'s getter,
  which reads `ContourShowFill`/`ContourSelectedFillKind` directly) rather than blanking. No
  fallback-to-Topography code was needed. Grepped the whole `DataDisplay` tree for
  `Heatmap`/`HeatMap`/`IsHeatMapFill` — no other UI surface exposes it.

- **§4a — Γ-grid vs impedance-grid detector.** `LoadpullRecognition.DetectGridPlane(ds, view)` +
  `GammaGridVswrThreshold = 15.0`, added next to `LoadpullRecognition`'s existing shape
  recognition in the same file. Reads `GammaLoad`'s geometry (max VSWR, clamping `|Γ|` at
  `0.999999` to dodge the `|Γ|→1` singularity, skipping non-finite points) since `GammaLoad` AND
  `ZLoad` are BOTH always emitted — cube presence cannot tell the two apart.
  **Real-fixture measurement (owner-verify recommended — see caveat below):**
  | fixture | kind | max VSWR |
  |---|---|---|
  | `Ideal_GaN_FET_1p6_mm_1p8_GHz.spl` (measured tuner) | Γ-grid | **19.0** |
  | `GaN_FET_1p6_mm_3_Freq.spl` (measured tuner) | Γ-grid | **19.0** |
  | `TestOut.spl` (measured tuner) | Γ-grid | **30.4** |
  | `ConvertedFile.spl` (measured tuner) | Γ-grid | **12.3** ⚠ under 15 |
  | `Hero3/hero3_at_compression.cnl` + `hero3_load.gam` (engine run, its OWN grid explicitly
    header-tagged `# gamma`) | Γ-grid | **9.0** ⚠ under 15 |
  | `Hero3/RLSweep.cnl` + `RLSweep.gam` (engine run, `# z`) | impedance-grid | **2.6** |
  Clean separation for the pair the brief asked to check (a representative measured-tuner Γ-grid
  vs. `RLSweep`'s impedance-grid): 19.0 vs 2.6. **But two other real, legitimately-Γ fixtures sit
  UNDER the 15.0 threshold** (`ConvertedFile.spl` at 12.3, and Hero3's own deliberately-modest
  21-point test grid at 9.0) — both would misclassify as impedance-grid under this rule. This is
  exactly the "heuristic, not a hard fact of the data" caveat the brief itself flagged; recorded
  here rather than silently tuning the threshold to paper over it. Not fixed — left as the
  documented limitation of a geometry-only signal.
  Tests: `LoadpullGridPlaneDetectorTests.cs` (6) — synthetic low/high-VSWR grids, the exact-`|Γ|=1`
  clamp case, a NaN-point skip case, missing-cube default, and one real-fixture check against
  `Ideal_GaN_FET_1p6_mm_1p8_GHz.spl`.

- **§4 — auto-created two-plot loadpull display.**
  `WorkspaceViewModel.PopulateLoadpullContourPlots(newVm, ds)` — **`internal static`** (not
  `private`) purely so `CircuitRF.Ui.Tests` can call the real production method directly via
  `InternalsVisibleTo` (`WorkspaceViewModel` can't be constructed headlessly, but this method
  needs no instance state). Wired into `AutoOpenOrCreateDataDisplayAsync`: when
  `LoadpullRecognition.IsLoadpull(ds)`, this replaces the old single-arbitrary-cube-trace path
  entirely; non-loadpull runs are byte-identical to before.
  - Reuses the tab's already-seeded plot as the LEFT plot; adds exactly one more via
    `DataDisplayViewModel.AddPlot` with explicit `left`/`top`/`width`/`height` — never
    `ComputeNewPlotPosition`'s inferred grid. Left at `(30,30)`; right at
    `(30 + width + 40, 30)` — a flat 40px gap, both plots the same size (square 420×420 for
    Smith, or `520 × 520/RectAspectRatio` for Rect, matching `AddPlot`'s and brief DD-P §2's
    own sizing rule). Not clamped against the ACTUAL canvas viewport size — at document-creation
    time `CanvasSizeProvider` isn't wired to a real view yet (same situation the pre-existing
    single-plot seed was already in, which places at a bare `(30,30)` with no viewport check
    either), so "fully inside the initial viewport" is asserted by convention/modest sizing, not
    measured against a live canvas rect.
  - Metric cube presence checked directly (`ds.Contains(group.Pout_dBm)` etc.) — a metric whose
    cube is absent is skipped, so a loadpull with only one of {Pout_dBm, Efficiency} yields ONE
    plot, not two-with-an-empty-one. If NEITHER exists (a loadpull recognized only via a
    different FOM like bare `Gt_dB`), this degrades to the existing "no default plot" warning —
    an edge case the brief didn't ask for and real loadpull output shouldn't hit (both are
    core headline FOMs the post-processor always adds when Pout/DE are present).
  - `ConstraintKind.Compression` / `ConstraintValue = 3.0` set explicitly via the VM setters —
    already `ContourData`'s own defaults, but pinned so a later default change can't silently
    retarget this auto-created display. Because CommunityToolkit's generated setters no-op when
    the new value equals the current one, this costs nothing extra in practice; only the
    `ContourMetricName` change (Pout_dBm is already the ctor's own default pick, so only the
    RIGHT plot's Efficiency assignment actually fires a rebuild) does real work.
  - **RBF-fit timing measured, not assumed:** `PopulateLoadpullContourPlots` (both plots' fits
    together) on the two largest real `.spl` fixtures — 145 grid points: **121 ms**; 435 grid
    points: **95 ms**. Not material; no spinner added, per the brief's own instruction.
  - Tests: `AutoCreateLoadpullContoursTests.cs` (6) — Γ-grid → 2 Smith plots (metrics, constraint,
    non-overlap), impedance-grid → 2 Rect plots, a grouped (`LPP1`) Loadpull-Pursuit-shaped run →
    same 2-plot result, missing-Efficiency-cube → 1 plot, non-loadpull recognition unaffected,
    and a full `.cdd` save/reload round-trip preserving both plots' type/metric.

### Test inventory added this brief
`MarkerGlyphContourTests.cs`, `LoadpullGridPlaneDetectorTests.cs`,
`AutoCreateLoadpullContoursTests.cs` (new), plus additions to `ContourTraceCardTests.cs`
(§2/§3 gates). `dotnet test tests/Ui.Tests` then `dotnet test tests/Firewall.Tests` — see the
in-repo `CLAUDE.md` §"`dotnet test` is fast by default" for why these are two separate
invocations.


## Round 5 of the trace-resolve `IndexOutOfRangeException`: what the note could not say, and two defects found beside it (2026-09-02)

The 1.0.0-beta.9 trail carries the stack, and it names `DataCube.GatherComplex` — see
`src/RfCore/RESOLVED.md` for why that state provably cannot overflow and what changed there. This
file records the Data Display half.

### The note described the DataSet, not the read

Every field it printed was either authored trace state (`slice=`, `transform=`, `override=`) or a
re-read of the source in the CATCH handler (`shape=`, `group[...]=`). Neither can say what the
indexer actually received. A `ResolveProbe` now captures the cube and the positional arguments BY
REFERENCE at each of the four indexer call sites — the rank-0 scalar, the all-pinned scalar, the
main read, and each family curve — and the note prints:

    read=[freq[101] x i[2] x j[2]] buf=404 expect=404 same=yes args=[All, 0, 0]

`buf` vs `expect` is the pair that matters: `Slice` validates the buffer against the axes product
before gathering, so a report where those two disagree is one where the validation and the gather
are looking at different state. `same` says whether the cube the read saw is still the object the
note's own `shape=` field goes on to describe. Nothing is formatted on the success path — a resolve
that works costs two field writes and no allocation. `DescribeException` now prints the INNERMOST
exception's stack, since a wrapper that adds context carries the stack of the rethrow site.

### A read that could still end the session

`TrySetCubeData` evaluated `entry?.Data` in the ARGUMENT LIST of `SetCubeDataFrom` — outside that
method's own containment. The first read of `Data` materializes the group's virtual Z and Y cubes,
which is N matrix inversions: real work, and work that can fail. So a failure there was fatal while
the identical failure one line later was contained. It goes through a guarded `DataOf` now, and a
source that cannot be built makes its traces unresolvable exactly like a source that is missing.

### The lazy materialization raised its flag before doing the work

`EnsureNetworkParamCubesMaterialized` set `_networkParamCubesMaterialized = true` and THEN inserted
the cubes. That makes a second caller worse off than no flag at all: it is told the cubes are there
and goes on to read a `DataSet` still being written, and `DataSet`'s group maps are ordinary
`Dictionary`s. Driving that shape directly — several threads racing the insertion against readers
resolving `SP1.S` out of the same `DataSet` — gives sporadic `KeyNotFoundException` for a key that is
certainly present, 6 of 300 trials. That is the mild end of a torn `Dictionary`; the same corruption
also surfaces as `IndexOutOfRangeException`, or as a read that never returns.

**This is hardening, not a diagnosis.** Nothing in the Data Display is known to touch `Data` off the
UI thread, and the field stack names the gather rather than a dictionary lookup. It is the removal of
a hazard that would be indistinguishable from the reported one, on the exact object that report is
about. Now under a lock, with the flag raised last.

## Round 6: the probe answers, and the stale-`.npy` lead is dead (2026-09-03)

Two trails from the round-5 instrumented build. The Data Display half is short, because the fields
added in round 5 did their job and the answer is negative.

- **`same=yes buf=601 expect=601`.** The cube the indexer received IS `ds["SP1.S"]`, and its backing
  buffer is exactly the axes product. Everything after the probe — `ResolveNetworkParamCube` (inert
  at `override=off`), the arg build, the clamp — is therefore excluded, not merely unsuspected.
- **A run happened in-session, 76 ms before the failure.** `begin 'SP1'` / `end 'SP1'` at
  07.34.56.101–.170, first `trace resolve FAILED` at .246, on the `.npy` that run had just written;
  the same session also failed at 07.34.38.891, *before* the run, on the pre-existing file. Round 5's
  leading theory — a corrupt `.npy` left by an earlier session, inferred from that report's empty
  trail — is refuted. The fault is deterministic for this data and survives a rewrite by the current
  binary.

Where it goes next is in `src/RfCore/RESOLVED.md` (round 6): the gather is no longer recursive, and
the note now reports the faulting index pair and whether the identical read fails twice. Nothing
further is needed from this file's instrumentation — it has said everything a caller-side field can
say about this read.

### Widening the net: four diagnostics for paths this hunt had never instrumented (2026-09-03)

Round 6 ended with "nothing in `DataCube` explains this and no further printing of its state can",
which is a reason to instrument ELSEWHERE, not a reason to stop. Four additions, all invisible to the
user and all free on the success path.

**1. The probe now says WHICH read, and how many.** A resolve is not one slice: on a spectral source
`ResolveFundamentalByX` slices `ToneFreqs` once per X point (601 times, for the reported run's axis
length), and a family trace slices once per curve. **None of those recorded anything**, so a throw in
any of them was reported under the main read's cube and arguments — a misattribution indistinguishable
from the real thing. Every indexer call site now goes through `ResolveProbe.Reading(site, cube, args)`
and the note carries `site=main slices=1`, or `site=tonefreqs[417] slices=418`.

*This does not change the reading of the 2026-09-03 trails*, and checking that was the point: those
are S-parameter sources, whose group holds no `ToneFreqs` cube, so `ResolveFundamentalByX` returns
before slicing anything and the main read is the only one. The attribution there was sound. It was
sound by luck of the source type, which is not a property worth relying on twice.

**2. Object identity, on both sides of the boundary.** A run's group holds `S`, `Z` and `Y` at the
same shape and the same strides, so every message either side has printed so far was equally
consistent with all three. `DataCube`'s own gather message now carries `id=0x…` and the note carries
the identity of the cube IT handed over, so "which cube threw" is answered rather than inferred. The
gather message also names the buffer's real element type (`buffer Complex[601]`), which is the one
cheap check for a type-punned array reference — a mechanism that does turn an in-range index into a
fault, and one nothing had ruled out.

**3. Every source is inventoried as it LOADS.** Four rounds asked the reporter for their `.npy`
because nothing recorded what a source file contained — only what a trace happened to touch, after
something had already gone wrong. All five `_data` assignments in `DataSourceEntryViewModel` now route
through one `SetData`, which writes a single line: cube count, and each cube's declared shape against
its real buffer length. `source npy load: 4 cube(s), every one shape-consistent` is as useful as the
malformed answer — it is what lets the next report rule the file out with no file. Held by
`TraceResolveContainmentTests.ALoadedSource_InventoriesItsCubes_WhetherOrNotAnythingIsWrong`.

**4. Every trail note carries its thread.** `[07:34:56.246 t1]`, and `t7!ui` when the note did not
come from the UI thread. A burst of identical failures is a different event depending on whether one
thread produced it or several did, and no trail could say which. It also makes round 5's
`EnsureNetworkParamCubesMaterialized` hardening *checkable*: nothing is known to touch `Data` off the
UI thread, and a torn `Dictionary` read there is indistinguishable from an impossible index — so if it
ever happens, the trail now says so instead of leaving it a hypothesis.

**One trap worth recording.** The obvious implementation, `Dispatcher.UIThread.CheckAccess()`, is
**not side-effect free**: the first read of that property CREATES the dispatcher, bound to whichever
thread asked. A diagnostic that consulted it could bind the UI thread to a worker merely by noting
something early in startup. `CrashReporter.MarkUiThread()` captures the id once from
`OnFrameworkInitializationCompleted` — which runs there by definition — and `Note` compares integers.
That also keeps `CrashReporter` free of any Avalonia reference.

### Gesture breadcrumbs: the trail now records the click, not only the failure (2026-09-03)

By round 6 a failing resolve records the cube, its buffer, the slice, the branch-selecting trace
state, the group inventory, the stack, the faulting index pair and a replay. What no trail has ever
carried is **what the user did**. One reported trail shows three identical failures five seconds
apart — someone retrying something, with nothing anywhere to say what.

`src/Ui/DataDisplay/Gesture.cs` writes one `dd: …` line per Data Display gesture:

```
[08:06:53.420 t10] source npy load: 2 cube(s), every one shape-consistent
[08:06:53.421 t10] run: begin 'SP1' (601 work unit(s))
[08:06:53.421 t10] run: end 'SP1'
[08:06:53.423 t10] dd: addPlot — Smith (now 1)
[08:06:53.456 t10] dd: row.matrix — SP1.S -> Z
[08:06:53.458 t10] dd: row.matrix — SP1.Z -> S
```

**The important design point: buttons are not where the resolve's inputs live.** Instrumenting
`RelayCommand`s alone would have missed the S → Z → S toggle that the FIRST report of this crash
described (1.0.0-beta.6), because a trace card's matrix type, signal, group, source and transform are
**combo-box property changes**, not commands. Those go through their `On…Changed` partials, which is
also the only place they fire on an actual change rather than on every notification. The instrumented
surface is exactly what a resolve reads:

| where | gestures |
|---|---|
| `PlotInspectorViewModel` | `addTrace`/`addContourTrace`/`addSummaryTrace`/`autoFillSummary` (each naming the plot type, existing trace count and selected source — the add path branches on the first two), `plotType=…`, `closeInspector` |
| `TraceRowViewModel` | `row.matrix`, `row.signal`, `row.group`, `row.source`, `row.transform`, `row.z0Override`, `row.remove` |
| `AxisRoleRowViewModel` | `axis.role` → X / pinned[n] / family — these rewrite the `slice=` field every failure note prints |
| `DataDisplayViewModel` | `addPlot`, `removePlot` |
| `DataSourceLibraryViewModel` | `library.reloadChanged` (the post-run auto-refresh), `library.remove` |
| `DataSourceEntryViewModel` | `source.reload`, `source.remove` |

**What is deliberately NOT recorded**, and why: continuous gestures — marker drags, pan, wheel zoom —
fire per frame, would drown the trail, and cannot change what a trace READS. Pure view toggles
(contour fill/labels/colours, autoscale, export) are excluded for the same second reason.

**No coalescing and no ring buffer**, both considered. A ring buffer flushed on failure would keep the
trail clean but loses everything in exactly the deaths the session file exists for — a native fault or
the OOM killer, where nothing gets to flush. Rate limiting would give the diagnostic state of its own
that can be wrong. Every gesture here is a discrete click with no auto-repeat, so the simple thing is
also the correct one.

**Namespace trap, cost one build.** `Gesture` lives in `CircuitRF.Ui.DataDisplay`, NOT in a
`CircuitRF.Ui.DataDisplay.Diagnostics` namespace however natural that reads. Every file under
`CircuitRF.Ui.DataDisplay.ViewModels` refers to the reporter as `Diagnostics.CrashReporter`, and a
nested `Diagnostics` under `DataDisplay` wins that lookup over `CircuitRF.Ui.Diagnostics` — so creating
one breaks five unrelated files with a "CrashReporter does not exist in the namespace" that names the
wrong namespace.

Held by `GestureBreadcrumbTests` (3): the ordered plot sequence, the matrix toggle specifically
(the not-a-command case), and the shape of every line — prefix, timestamp and thread tag.


## Round 7: the first trail with no failure in it, and what the breadcrumbs let it prove (2026-09-04)

One trail from 1.0.0-beta.10 — the first build carrying the gesture breadcrumbs, the source
inventory, the thread tags and the execution-environment header all at once. **It contains no
failure.** The `DataCube` half of this round is in `src/RfCore/RESOLVED.md`; this file records what
the Data Display instrumentation was able to say, because that is the part that is new.

### Absence of the line is now a real measurement, not a gap

`SetCubeDataFrom` wraps `SetCubeDataFromCore`, and every unforeseen exception writes exactly one
`trace resolve FAILED:` note before marking the trace `<invalid>`. So in this build there is no such
thing as a silent `<invalid>` from this defect: **a trail with no `trace resolve FAILED:` line in it
is a session in which no trace resolve threw.** That was not true before beta.7, and it is what turns
"the user did not report a problem" into a recorded negative.

The three markers that would have to be present are all absent — no `=== FATAL ===` block, no
`trace resolve FAILED:`, no gather message — over 57 breadcrumbs.

### And the session exercised the recipe rather than avoiding it

This is what the breadcrumbs bought, and it is the whole reason they exist. Every earlier round had
to take the reporter's word for what had been done, or infer it from a failure. Here the trail says
it directly, and every item below is a line in the file:

- **A real analysis in-session.** `run: 'Sparam1.csch' planned — 1 analysis, 601 work unit(s)`,
  `S-param 'SP1': 601 pts, 0,1–3 GHz`, `begin`/`end 'SP1'` at `08.31.20.884`–`.986`. Round 6
  established the fault is deterministic for freshly written data, so a run had to happen for the
  session to count.
- **The 13–20 s post-run window** that round 4 pinned as when the first failure lands. The run left
  the engine at `08.31.20.987`; gestures run from `08.31.30.522` through `08.31.44.353`, straight
  across it.
- **The original beta.6 gesture, eight times.** `row.matrix — SP1.S -> Z`, `-> Y`, and back —
  including the `SP1.Z` and `SP1.Y` resolves that round 4 found fail alongside `SP1.S`. This is
  precisely the combo-box property change that instrumenting `RelayCommand`s alone would have missed,
  which is why `TraceRowViewModel`'s `On…Changed` partials are on the instrumented surface.
- **The multi-plot condition.** `addPlot — Smith (now 5)` through `(now 8)`, then four full
  `row.remove — SP1.S` → `addTrace — plot=Smith traces=0` → `closeInspector` cycles against them.
  The first field report was specifically about adding a trace to a *second* Smith plot.
- **The source ruled out with no source file.** `source npy load: 2 cube(s), every one
  shape-consistent` on the initial load, and `source npy reload: 2 cube(s), every one
  shape-consistent` on the post-run auto-refresh (`library.reloadChanged — 1 path(s)`). Four rounds
  asked the reporter for the `.npy` because nothing recorded what a source contained; this is the
  answer arriving without it.
- **One thread throughout.** Every Data Display note is `t2`; only the engine's own `begin`/`end`
  lines are `t15!ui`. Round 5's `EnsureNetworkParamCubesMaterialized` hardening was explicitly
  hardening-not-diagnosis on the grounds that nothing is known to touch `Data` off the UI thread —
  this is the first trail that checks that claim instead of asserting it.

### What this does and does not settle

It does not close the report. The failure was never on-demand, and one clean session against a bug
that has appeared in five separate trails is a strong negative, not a proof. The status is
**unreproduced in 1.0.0-beta.10**, not fixed.

What it does settle is that the instrumentation is finished. Six rounds were spent adding fields
because each report could not say something; this one answers the source, the gesture, the thread,
the timing and the environment without a single follow-up question to the reporter. There is nothing
further worth adding to this file's diagnostics, and — per the owner, 2026-09-04 — **none of it comes
out**. It costs nothing on the success path (`ResolveProbe` records two field references and formats
only when something throws; a gesture note is one line per human click, and there is no auto-repeat),
and it already earns its keep on questions other than this one: the source inventory and the foreign-
module line both answered here what earlier rounds had to go back to the reporter for.

The candidate mechanism for the failure having genuinely gone, and the one new environmental fact the
beta.10 header exposes, are both in `src/RfCore/RESOLVED.md` under round 7.

---

## The trace card's group combo wrote back into the rebuild (2026-09-06)

A user report — a live session trail, no crash, nothing thrown — carried a burst of four
`dd: row.group — DC1.V -> ''` breadcrumbs after every post-run `library.reloadChanged`, on two
different designs, on every reload in the session.

**Those notes are the finding, not the noise.** `Gesture.Note("row.group", …)` sits in
`TraceRowViewModel.OnSelectedGroupChanged` *after* its `if (_suppressDataCallback) return;`, and the
restore at the end of `RebuildSignals` has always run under that guard — so it prints nothing. A
`row.group` note during a rebuild can therefore only be an **unsuppressed external write**, and
`'' ` is what `$"{value}"` renders for **null**, not for an ungrouped signal. Something was pushing
null into `SelectedGroup` in the middle of the rebuild.

That something is the bound ComboBox. `AvailableGroups` is its `ItemsSource`
(`PlotInspectorView.axaml`) and `SelectedGroup` is bound `Mode=TwoWay`, and `RebuildSignals` opened
with three `Clear()` calls *before* raising the guard. A `SelectingItemsControl` whose items vanish
drops its selection and pushes it back through the binding.

### Which half of the write-back does the damage is not the obvious half

Measured, not reasoned about — a probe standing in for the control and printing the sequence:

- **The null on `Clear()` is inert.** `FilterSignalsToGroup` empties `AvailableSignals` *before* its
  null check, so the follow-on `SelectedSignal = AvailableSignals.FirstOrDefault()` is null and
  `OnSelectedSignalChanged`'s own `value == null` guard absorbs it. The trace is untouched. This is
  the push the trail actually shows, and on its own it costs only a misleading breadcrumb.
- **The re-select on REFILL is the one that corrupts.** When the list fills again under a null
  selection the control re-selects row 0 — and by then `_allSignals` is rebuilt, so the same
  assignment resolves to the **first** item and re-points the trace. The restore that follows still
  puts the **card** back on the user's pick. End state: `SelectedSignal = DC1.I` while
  `Trace.CubeName = DC1.V`. The card and the plot disagree, and nothing on screen says so — which is
  worse than either being wrong alone.

### The fix

`RebuildSignals` is now a save/restore guard around `RebuildSignalsCore` — the same shape
`RebuildAxisRoles`/`RebuildAxisRolesCore` already used two hundred lines away. The guard covers the
whole rebuild, which is the **window in which the control can push**, rather than only the restore
that was already safe. The inner `_suppressDataCallback = true/false` pair around the restore is
gone; setting it back to `false` there would have re-opened the tail of the method. The hard
`= false` in `OnSelectedGroupChanged` became a save/restore for the same reason — it is unreachable
under a guard today and would silently disarm one tomorrow.

**A coercing control's write-back is not an edit.** Same family as the Match designer's slider
write-back and round 6's blank Group combo; the difference here is that a *collection* mutation, not
a value assignment, is what provoked it.

### Gate

`tests/Ui.Tests/TraceRowSelectionSurvivesReloadTests.cs` — four tests standing in for the ComboBox in
both directions and doing nothing else (no Avalonia). Three fail on the pre-fix arrangement and pass
after; the fourth asserts a genuine user pick still reaches the trace, and must pass either way, so
the guard cannot be "fixed" by suppressing everything.

### Two smaller things found in the same trail

- **`addPlot … (now 2)` twice, six seconds apart, same count before both, and no `removePlot`
  between** — which reads as an add that silently failed. It is almost certainly an untraced Ctrl+Z:
  `UndoRedoManager` rewrites the state every other breadcrumb describes and left none of its own.
  `Undo`/`Redo` now note the command type and both stack depths, because the ambiguity they settle is
  a **count**. Ctrl+Z is a discrete keypress with no auto-repeat, so this meets the same bar as every
  other note in `Gesture`.
- **`DataDisplayViewModel`'s constructor deselect was not braced.** It sat at the indentation of the
  `addEmptyPlot` branch and ran either way; harmless only because there is nothing to deselect when
  no plot was seeded. Braced, and all four combinations pinned in
  `tests/Ui.Tests/RunTrailAndSeedPlotTests.cs`.

### Read as bugs and were not

- `addPlot — Smith (now 1)` followed 36 ms later by `addTrace — plot=Rect` is the auto-create path
  reusing the constructor's seeded container and converting it (`WorkspaceViewModel`
  `AutoOpenOrCreateDataDisplayAsync`), not a trace landing on the wrong plot.
- `3 cube(s)` on first load and `5` on the next reload is a current probe being added between runs:
  `DcResultPacker` writes V/Converged/Residual, and I/`__ProbeBranches` only when probes exist.
  Exactly 3 → 5.
- `run: at 0 / 1` printing after `run: end` is `Progress<T>` posting to the UI thread. Cosmetic.
- The source-entry combo takes the same `Clear()` write-back and is **not** vulnerable:
  `OnSelectedSourceItemChanged` early-returns on a null value, and the refill is assigned explicitly
  under `_suppressSourceCallback` immediately afterward.

## The decibel floor (2026-09-06)

Reported as a plot that "looks jarring": S(1,1) of an ideal matched line rendered on a dB20 rect plot
swung from −324 dB to −6000 dB over frequency.

### Both halves of it were the epsilon, and neither was noise in the circuit

The trace was two different artefacts wearing one costume. Measured on the reporter's own file
(`TLIN`, 50 Ω quarter-wave into two 50 Ω terms, 1–10 GHz, 101 points), where S(1,1) is analytically
**exactly zero** so every plotted number is roundoff:

- **8 of 101 points computed to exactly `0+0j`.** The old code floored the LINEAR magnitude at
  `1e-300`, and `20·log10(1e-300)` is −6000 exactly. That is the whole of the −6000.
- **The other 93 spanned −344.3 dB to −285.1 dB** — a 59 dB band of pure double-precision roundoff.
  So removing the −6000 cliff alone would have fixed nothing visible; the jitter was the larger half.

Autoscale then sized the axis to a 5,700 dB range, which is why a plot sharing the frame with a real
trace lost all its scale.

### Clamping in linear gave dB10 and dB20 different bottoms

`1e-300` as a linear floor puts `20·log10` on a cliff at −6000 dB and `10·log10` on a different one at
−3000 dB — one dataset, two floors, differing only by the factor in front of the log. `DbFloor` clamps
**after** the log, so every transform shares one bottom.

### −300 dB was measured and rejected; so was −200

The value is not a round number picked for looks. It has to sit in the band between the smallest
result that can mean anything and the largest number roundoff can produce, and that band is narrow:

| floor | roundoff points still above it (of 101) | visible jitter left |
|---|---|---|
| −300 dB | 4 | 14.9 dB |
| −250 dB | 0 | flat |
| −200 dB | 0 | flat |

−300 dB fails on the reporting file itself. −200 dB works but clips physics: a `dB10` of an absolute
power in WATTS reaches it legitimately — kTB at 1 Hz is −204 dB(W), and this application's own
"PIM off" default of −200 dBm is −230 dB(W). −250 dB clears the roundoff band by ~35 dB and sits
~46 dB below thermal noise in watts.

**The −200 that was already in the tree is unrelated.** It is the `PIM` parameter default on the
system components (`ComponentTypeRegistry`, `ComponentModelFactory`) and means "PIM off" — not a
display floor. Anyone reaching for it as precedent here is matching a number, not a meaning.

### Display only, deliberately

Nothing was applied to `DataCube.DB10/DB20/Log10`, `RFNetwork` or `LoadpullDerivedFields`. Those
numbers are exported (`.npy`/`.mat`/Touchstone) and read back by measurement expressions, so clamping
them would make a value depend on whether it happened to pass through a plot. The visible consequence
is intended and is documented in the user manual: `dB(S(1,1))` as a MEASUREMENT can report below
−250 dB while the plot of the same quantity shows the floor.

### A floored readout says so

A marker or table cell renders `≤ -250`, not `-250.00`, via `DbFloor.Format`. A column of identical
`-250.00` reads as a suspiciously repeatable measurement; the mark is the only thing that tells the
reader it is a floor. `Marker.cs` was additionally on a different path from the trace it marks — it
used an ADDITIVE `+ 1e-300` where the trace used `Math.Max` — and now shares one.

**The mark REPLACES the equals sign; it does not follow it.** The info box composes its rows as
`"{desc}={value}"`, so the first cut rendered `dB(S(1,1))=≤ -250.00` — which reads as a typo, not as an
inequality. `≤` is itself the relation, so `DbFloor.Label` joins on the value's own operator and the row
reads `dB(S(1,1)) ≤ -250.00`. Sixteen `$"{name}={value}"` sites in `Trace.cs` route through it; a value
that carries no operator still gets the `=`, so every non-floored row is unchanged.

Gate: `tests/Ui.Tests/DbFloorTests.cs`, whose fixture is the reporter's own |S11| samples verbatim.


## RND-4 — half of this folder moved below the UI firewall (2026-09-07)

`docs/sonnet-briefs/brief-render-4-data-display.md`. The **measurement, the extraction rationale and
every trap** are in `src/Render/RESOLVED.md`'s RND-4 entry — this is the note for someone working in
`src/Ui/DataDisplay` who needs to know where a type went and what is still theirs.

### Where things are now

**`CircuitRF.Render.DataDisplay` (`src/Render/DataDisplay/`)** — reached through the `global using` in
`src/Ui/GlobalUsings.cs`, so no `using` line changed anywhere:

- `Models/` — `Plot`, `Trace`, `Axes`, `Marker`, `Misc`/`TraceProperties`, `ContourData`,
  `DataDisplayConfig`, `EngineeringFormat`, `LoadpullRecognition`, `SummaryColumn*`, `TraceLabeler`,
  `AppSettings`, and the new `PlotGeometry` (`PlotRect`/`PlotPoint`).
- `Renderers/` — all eight, `AxesRenderer` through `TraceRenderer_MarkerRenderer`.
- The spec grammar — `CubeTraceSpecParser`, `SliceTokenParser`, `TraceExpression`, `VersusResolver`,
  `VersusSpec`, `DbFloor`, `DataSourceRef`, `ComplexStringHelper`.
- The four extractions — `TraceResolve`, `ContourResolve`, `SummaryResolve`, `PlotConfigLoader` — plus
  `DataSourceView`, `PlotComposer`, `PlotDocumentWriter`, `PlotCanvasGeometry`, `PlotLabelStrips`,
  `DataDisplayJson`, `IPlotDataSources`, `DataDisplayDiagnostics`.

**Still here, and still the only half that may name Avalonia:** every view model, `Controls/`,
`Converters/`, `Models/UndoRedo.cs`, `DataDisplayDocument`, `Gesture`, `NpyFileDragPayload`,
`PlotExporter`'s dialog and clipboard plumbing, and two new files —
`PlotAccentColor` (was `RenderTheme.GetTransparentAccent`) and `LibraryDataSources`
(`IPlotDataSources` over the live library).

### What this means when you change something here

- **A resolver is not yours to change alone.** `TrySetCubeData`, `RebuildContour` and `RebuildSummary`
  are now thin: they find the source and refresh the pickers, then call the shared function.
  `circuitrf render` calls the same one, and its gate compares bytes — so a rule added on this side
  only will fail `tests/Ui.Tests/Render/RenderDataDisplayCliTests.cs` rather than drift silently,
  which is the point.
- **`PlotExporter` no longer composes.** `Place(container)` turns a `PlotContainerViewModel` into the
  six numbers `PlotComposer` lays out; everything else is `CircuitRF.Render.DataDisplay`'s. Adding
  something to an export means adding it to `PlacedPlot`, not to a second copy of the fit.
- **`PlotContainerViewModel`'s three canvas-extent properties forward** to `PlotCanvasGeometry`. They
  mirror formulas inside `AxesRenderer.DrawComplexXLabels` and `PlotRenderer.ComputeViewport` term for
  term — that mirroring is exactly why there must be one copy.
- **Which traces get a label strip is `PlotLabelStrips.For`.** This view model still builds the
  `LabelStripViewModel`s (they carry the strip width, the live theme and the on-screen `AutoLabel` the
  export does not use), but the SELECTION rule is shared, because R-rnd4-7 makes the strips content.
- **`AppSettingsViewModel` wraps `AppSettings.Current`**, not a private `Load()`. A setting changed in
  the dialog is the setting a renderer reads.
- **`TraceProperties`' colours are `SKColor`.** `ColorItem` converts once, at the binding boundary, for
  the swatch. The palette is explicit ARGB and must stay so — `src/Render/RESOLVED.md` says why.
- **A failed trace resolve still reaches the crash trail**, through
  `DataDisplayDiagnostics.NoteSink`, installed by `DataDisplayDiagnosticsInstaller` (a module
  initializer, because this assembly has three entry points). Unset — in the CLI, or a unit test —
  the failure still ends as `<invalid>` on the trace, which is what the user sees either way.

## The trace card's line-width and marker-size sliders never grew (owner, 2026-09-11)

**The report.** The two sliders on a trace card are too narrow, and do not extend to occupy the
space available.

**155 px of a trace-card row was spoken for before the slider was offered any of it.** The line and
symbol rows were `34 | * (min 75) | 1000* (min 50, max 95) | 26`. A `1000*` column capped at 95 is a
FLAT 95 px at every width the panel ever has — Avalonia's star distribution honours the cap and
hands the remainder to the other star column, which was verified directly rather than assumed — and
the fourth column was 26 px of nothing, kept so the colour swatch lined up with the identity row's
`→R` button, a control only a Rect plot shows at all.

**Measured, by laying the real `PlotInspectorView` out headlessly against the reported `.cdd`** (a
throwaway Avalonia-headless harness over `CddSources` + `PlotConfigLoader` + the real view model —
far cheaper than reading the layout code, and it answers in actual pixels):

| inspector width | line row | columns | slider |
|---|---|---|---|
| 234 (docked Properties panel, from the reporter's own `.cwsuser`) | 174 px | 34, 75, 50, 26 = **185 — it overflowed** | 38 px |
| 260 | 200 | 34, 75, 65, 26 | 38 |
| 292 | 232 | 34, 77, 95, 26 | 38 |
| 430 (the Data Display window's own inspector) | 368 | 34, 213, 95, 26 | 178 |

So below ~292 px of panel the slider sat on its floor whatever the panel did, and at the reporter's
own dock width the row was 11 px wider than the space it had.

**Now `34 | 3* (min 60) | * (min 40, max 95)`**: the slider column gets the growth, the swatch keeps
its size, and the spacer is gone rather than shrunk. Same widths, after: **63 / 87 / 111 / 215 px**,
and the columns sum to the row at every one of them.

**There is no per-trace-type difference, measured.** The report suspected one (an `S(1,1)` card
narrower than a farfield card); every card in that document lays out identically at a given panel
width, because all of them are stretched to the same width by the items panel and the line row's
columns do not depend on anything the trace is. **Two hosts of one view is the likelier explanation
and worth knowing about:** `DataDisplayView.axaml` gives `PlotInspectorView` a fixed `Width="430"`
inside the document, and `PropertiesView.axaml` gives it whatever the docked Properties panel is —
so the same trace card is genuinely two different widths depending on which one you are looking at.

---

## A re-run kept the PREVIOUS run's solved-point mask, so a complete 101-point sweep drew 3 markers

**Reported 2026-09-11.** A full-wave EM sweep of 101 points finished, S11 was plotted with point
markers on, and three markers appeared. Closing and reopening the `.cdd` showed all 101.

**Nothing was wrong with the run or the file.** The Messages rows said `101 point(s) solved` (the
stop arrived later, during the far field at 71/101), and the written
`results/<key>_em.npy` carries `PointSolved` = 101 ones — I rendered both of the reporter's own
saved displays headlessly through `CircuitRF.Render`, the renderer the window paints with, and both
drew 101 distinct marker positions. So the file and the renderer agreed; the open display did not.

**The stale value was on the SNP INSTANCE, and staleness there is by design.** After a run,
`WorkspaceViewModel.RefreshOpenDataDisplaysAsync` → `DataSourceLibraryViewModel.ReloadChangedAsync`
→ `DataSourceEntryViewModel.RefreshNpy` reloads the file and calls `SNP.RefreshFrom(newSnp)` rather
than replacing the object — deliberately, so that every open trace bound to that SNP keeps its
binding across a re-run (the same guarantee `RefreshNetworkViewPreservingIdentity` makes one level
up). `RefreshFrom` copies field by field, and it was written before `SolvedMask` existed. So the
mask was never copied: a display whose FIRST load had been a sweep somebody stopped early kept that
run's three-solved-point mask over every later run, for as long as the document stayed open. A
reopen builds a fresh SNP, which is why it looked like a rendering bug that "fixed itself".

**The general rule, now stated on the method: every field describing the data has to be listed in
`RefreshFrom`.** An omission there does not reset to the new file's value — it keeps the old file's,
silently, and only in a session that has already loaded something else. `Z0PerPort` was the same
defect one field along and had not been reported yet; both are now copied from the source, including
when the source's value is null, so a reload onto a file that says nothing CLEARS what the previous
one said.

This is also the worst-shaped kind of stale state to find by eye: everything visible updates except
the one thing nobody is watching. The gate is two tests in
`tests/Ui.Tests/DataDisplay/SolvedPointMarkerTests.cs` that drive the real post-run path —
export → `LoadFileAsync` → bind a trace to the library's live SNP → overwrite the same path →
`ReloadChangedAsync` — in both directions (a re-run that solves MORE points, and one that solves
fewer). Both fail without the two added lines.

## Owner request, 2026-09-16 — fourteen marker shapes instead of two

A trace could draw its samples as a circle or a square. It can now draw them as a circle, square,
diamond, triangle (up/down/left/right), plus, cross, star, pentagon, hexagon, bowtie or hourglass —
persisted in the `.cdd`, and offered in the trace card's symbol picker.

**The geometry has ONE home and both consumers read it.** `MarkerGlyph`
(`src/Render/DataDisplay/Models/MarkerGlyph.cs`) holds a vertex table in units of the marker radius;
`TraceRenderer` builds an `SKPath` from it, and the trace card's picker parses the same outline —
emitted as SVG path data by `MarkerGlyph.SvgPath` — into an Avalonia `Geometry`. The picker used to
pair each `MarkerType` with a hand-picked `MaterialIconKind`. At two shapes that is a look-alike
nobody notices; at fourteen it is fourteen chances for the popup and the plot to disagree, and the
icon set has no bowtie or hourglass to pick in the first place.

**Every glyph is ONE closed path, and that constraint is what made the change small.** The existing
treatment — fill in the marker colour, then a dark outline stroke — applies unchanged to a single
path, while a glyph assembled from several overlapping pieces would draw its own internal seams
where they meet. It is also why there is no asterisk: three crossing bars are three pieces, and a
star already reads as the same thing. Bowtie and Hourglass are deliberately SELF-INTERSECTING
quads; under the non-zero winding rule each lobe still fills, and the stroke draws the crossing
that makes them readable at 3 px.

**Circle and Square keep their own draw calls.** They are the two shapes every `.cdd` in existence
names, so `TraceRenderer` still reaches `DrawOval`/`DrawRect` for them rather than routing them
through the path — and `MarkerGlyphTests.TheTwoOriginalShapesRenderExactlyAsBefore` compares the
result against the pre-change arithmetic, written out as its own reference, pixel for pixel. The
other twelve carry a per-shape WEIGHT (1.0–1.3) because a square of half-width r covers 4r² against
a diamond's 2r²: drawn at one radius the set reads as different SIZES rather than different shapes.
Circle and Square are pinned at 1.0 for the compatibility reason above.

**The file format needed nothing.** `TracePropertiesConfig.MarkerType` carries a
`JsonStringEnumConverter`, so the member NAME is what a `.cdd` stores — adding members loads every
older file unchanged. The corollary is that RENAMING one would silently reset every trace using it
to `Circle`, which is why the enum's doc comment says so.

Three Avalonia traps, all of which fail quietly:

- **`Geometry.Parse` needs `IPlatformRenderInterface`.** Parsing the outlines eagerly in the
  picker's static option lists gave `PlotInspectorViewModel`'s static constructor a dependency on
  Avalonia being up — and a static initializer that throws takes the whole inspector with it, not
  one icon. It surfaced as a `TypeInitializationException` the moment a test touched the list with
  no display. Both `MarkerTypeItem` and `SymbolModeItem` now hold the path DATA and parse on first
  bind; the gate asserts the string, which is also why it needs no display of its own.
- **A `Shape` with `Stretch="None"` measures only its POSITIVE quadrant.** The outlines are centred
  on the origin, so `Path` sized its desired area from `(Right, Bottom)` alone and the top-left half
  of every symbol would have been cut off with nothing reporting it. `Stretch="Uniform"` with an
  explicit width and height translates and scales it into the box.
- **A `WrapPanel` inside a `ListBox` never wraps** if the list's own scroll viewer measures it at
  infinite width. `IconSelectButton.PopupColumns` (new; 1 is the original vertical list and changes
  nothing) therefore sets `HorizontalScrollBarVisibility="Disabled"` along with the panel and the
  width. Without it the grid comes out as one long row — the exact layout the property exists to
  avoid. The popup's cells are square and pinned by the `grid-pick` style in `SegmentedSelect.axaml`,
  whose width MUST track `IconSelectButton.GridCellPx`; a wrap panel otherwise sizes each cell to
  its own glyph and the columns come out ragged.

## brief-tuneopt-3 — published in-memory sources, frame coalescing, snapshot ghosts (2026-10-07)

- **The results path is flat.** The brief says `results/<key>/run.npy`; the real path has been
  `results/<key>.npy` since R-res-11. `DisplayTuneSink.ResultsPath` resolves it through
  `RunResultsWriter.ResolveFileName`, the same as Simulate, so the bench's results-file override is honoured.
- **A publication goes through `RefreshNpy`**, the in-place refresh a re-run takes, so SNP, network-view and
  placeholder identity survive exactly as they do on a re-run. The entry keeps the file's DataSet and
  `RestoreFile` returns to it with no disk read. `ReloadAsync` forgets a publication only AFTER a
  successful read, so a failed reload never leaves published data with nothing to return to.
- **A broken entry (file not written yet) is never published over.** It has no version to return to on
  Revert, and refilling the placeholder in place cannot be undone without throwing away the SNP that
  bound traces hold. The session's Stop writes the file instead.
- **The library publishes a SHALLOW COPY.** Reading `entry.Data` adds virtual Z/Y cubes to the DataSet
  in place, and the session's own DataSet is the one Stop writes. Without the copy, the written file would
  have gained Z/Y cubes a normal run never writes.
- **Stop keeps the publication as the file's version** (`KeepPublishedAsFile`) rather than unpublishing
  and reloading. Unpublishing first briefly restored the OLD run before the async reload landed.
- **`Plot.GhostTraces` is replaced whole, never edited in place.** `Plot.RenderSnapshot` is a memberwise
  clone, so a list refilled in place would be read mid-refill by a frame (the same hazard the trace list
  copy there already guards against). Copy and export from the GUI draw ghosts because they draw the live
  `Plot`. `circuitrf render` builds its plots in `PlotConfigLoader` and never has any. A Table builds none.
- **Frame end in the app** is a `Dispatcher.UIThread.Post` at `Background` priority, behind the render
  pass. With no `Application` (tests, headless) a frame ends at once, so `FrameScheduler` is set only when
  `Application.Current` exists.
- **A publish can resize a Rect plot** (aspect coercion on `PlotStructureChanged`), which changes the `.cdd`
  geometry for a reason that has nothing to do with ghosts. `SnapshotGhostTests` takes its baseline save
  after the publish for that reason.
- **For TO-4:** `TuneSession.ForCircuit` takes a `PreparedCircuit`, which is read once. After Push writes
  values into the schematic, the session's prepared circuit still holds the pre-push text, so Push should
  re-prepare (or carry the pushed values as the new baseline).

## Auto-created display for an unswept DC run opened as Rect with an `<invalid>` trace (2026-10-09)

Simulate on any bench whose only analysis is an unswept DC (the Yield example's DividerCentering is
one) auto-created a Rect plot whose seeded `DC1.V` trace read `<invalid>`. The Rect/Table choice
(`HasPlottableData(entry, allowScalars: false)`) treated only a rank-0 cube as a scalar, but
`V[node]` is rank 1 over a LABEL axis, which `TraceRowViewModel.DefaultXAxis` never makes an X — so the
trace resolved to a scalar and `ScalarOnNonTableInvalid` fired. `FirstPlottableCubeName` now skips a
cube with `DefaultXAxis < 0` alongside rank 0 when scalars are not allowed, using the same rule the
slice builder uses so the two cannot disagree. Gate:
`AutoCreateDataDisplaySinglePlotTests.DcOperatingPointRun_AutoCreate_IsTable_AndTraceIsValid`.

## A label-pinned trace kept reading a renamed probe's slot (2026-10-10)

Reported: a Table trace on `DC1.I["IP1"]` kept showing a current after the IProbe was renamed to
IDC and the design re-run; only deleting and re-adding the trace showed it invalid. The parser
turns `"IP1"` into an INDEX once and stores the label beside it (`AxisSlice.Label`), and every
later resolve read the index alone. A rename keeps the cube's shape, so
`ReseedSliceIfCubeShapeChanged` (correctly) left the slice alone and index 0 read IDC under the
old name. A reorder of probes had the same defect, quietly showing the wrong probe.
**Fix:** `TraceResolve.TryRebindLabelledPins`, run on every resolve before any read: a pinned entry
with a label is re-pointed at that label's index on the current cube, and a label the cube no
longer has ends as the parser's own `No label 'IP1' in axis 'branch'.` with `<invalid>`. Integer
pins (`I[0]`) carry no label and still mean a position. Being in `src/Render`, it covers
`render --data` too. Test `LabelledPinRerunTests`.

## The Smith Chart's source combo redrew the network's own curves (2026-10-18)

Reported: picking an S-parameter file in the Smith Chart tool's top-left source combo turned the
chart's curves into something unrecognisable. The combo exists only to choose what Plot Properties ▸
Add seeds from, but every trace `SmithPlotBuilder` derives (trajectories, load and generator points,
band, constant-Q arcs) has no `SourceRef` — which on a Data Display means "follow the selected
source". So `DataDisplayViewModel.OnSelectedDataSourceChanged` re-pointed them all at the file, each
resolved its own name ("L1", "band") against that DataSet, and `PlotInspectorViewModel.OnLibraryChanged`
then swept most of them out as stale. Measured on a two-port: the network's points collapsed to a
single `(0,0)`. **Fix:** `Trace.IsOwnerData`, set by `SmithPlotBuilder.CubeTrace` — such a trace is
skipped by the sentinel re-point, is never stale, and `TraceResolve.ResolveCubeTrace` rebuilds its path
from the values it holds instead of looking it up (the treatment `IsAnnotation` traces already got,
without also removing them from markers). Test
`SmithOverlayTests.SelectingADataSource_DoesNotRedrawTheNetworksOwnCurves`.

## A cube-bound S trace on the default group read S(1,1) in its picker (2026-10-25)

The default group's `S` is offered only as the network items (`RebuildSignals` skips it as a cube item, and
`AddNetworkParamElementItems` serves named groups only), so a cube-bound trace on it matched no cube candidate and
fell through to `AvailableSignals.FirstOrDefault()`: every such card read **S(1,1)** whatever it drew. Such traces
come from `circuitrf plot` over a `circuitrf sparam -o` result, and from typing `dB20(S[:, 2, 1])` on a simulated
source. The rebuild guard kept the trace's data intact, so only the picker was wrong, but a later pick from it would
have used that wrong element. Fix: with no cube match, `DefaultGroupPortPosition` turns the trace's `i`/`j` pins
(number − 1, DFR27-2) into positions on the cube's own axes, and the network item at that Row/Col is the match. Gate:
`NetworkParamElementPickerTests.DefaultGroupSCubeTrace_SelectsItsOwnPortPair`.

## Floating legends share the info box's machinery (2026-10-25)

A dragged legend is a canvas box like a marker info box, so the info box's position, size, zoom, drag and selection
moved into `CanvasBoxViewModel`, which both `MarkerInfoBoxViewModel` and `LegendBoxViewModel` derive from.
`DataDisplayViewModel.Boxes` is both lists, and every selection, rectangle-select, group-drag and move-undo path
iterates it. Do not add a third box kind with its own copies of those loops.

- A DOCKED legend (Inside/Below) has no box: its selection is `PlotContainerViewModel.IsLegendSelected`, outlined by
  `PlotControl`'s draw op from `LegendRenderer.DockedBounds`. Every path that clears selection clears it too.
- The lift is one undo step: `LiftLegend` records the placement it came from, and `EndInfoBoxGroupDrag` pushes one
  `SetLegendCommand` (docked → Floating at the drop point) instead of a move. Delete pushes a `SetLegendCommand` to
  Off. Both go through `Inspector.Legend`, so the plot, its strips and its box rebuild as the legend buttons rebuild
  them.
- **The second legend button is "Legend On", lit for Inside AND Floating.** Lit for Inside alone, it went dark when
  the legend was dragged, leaving no button lit; owner decision: keep three buttons, no fourth for Floating.
  `IsLegendOn` is raised by the same `Legend` setter the lift and the undo commands go through, so it follows a drag.
  Pressing On while the legend is on (in the corner or moved) changes nothing; from Off or Below it puts it Inside.
- `Back` is bound beside `Delete`, because the Mac delete key sends `Back`. A focused text box handles `Back` itself,
  so editing in the inspector deletes characters, not the selected plot (checked headlessly with `tools/UiSnapshot`).
- Deleting a box that holds keyboard focus leaves focus outside `DataDisplayView`, so its `Meta+Z` binding does not
  fire. This was already true of a deleted info box; the shell's undo serves Cmd+Z there.

## Data Display ideas round (GitHub discussion 52) — undo everywhere, paste keeps its data, Smith label

- **Every edit is undoable, and undoing every edit leaves the `.cdd` clean.** Only canvas gestures had
  commands; a trace card, a label, a limit or a plot-type change had no undo at all, so a replaced
  expression was gone for good. `DataDisplayViewModel.EditHistory.cs` keeps each plot's saved form
  (`BuildPlotContainerConfig(c, "", Library)` — the dirty check's own serialization) and turns any content
  change no command made into one `PlotEditCommand` of before/after configs. Undo restores IN PLACE:
  same container, same `Plot`, `PlotConfigLoader.ApplySettings` + `Plot.RestoreTypeAndUnit`, and a
  trace whose saved form already matches is kept, so marker commands stay attached to a live trace.
  Rules that make it hold: a command's push/undo/redo REBASES (`UndoRedo.StateChanged`, and the
  wheel-zoom coalescing path, which extends an entry without pushing — missing that one broke
  `ConsecutiveZoomSteps_CoalesceIntoOneUndoEntry`); nothing is recorded while a pointer is held on the
  canvas (the drag's own command is pushed on release); new data is not an edit (`DataRefreshEventArgs`,
  `WithoutEditRecording` around the datasource re-point). Typing a title or dragging a slider joins one
  step when the same fields change within 1.5 s. `SetTraceLabelCommand` was retired: it held a
  `TraceRowViewModel`, which a restore recreates, and recorded the label twice. The toolbar's datasource
  is saved too, so changing it pushes `SelectDataSourceCommand`.
- **Pasted plots came up empty when the pasting display had another source selected.** A trace that
  follows the selection saves the sentinel `run.npy`, and one under `results/` a relative name; both
  meant something else in the display pasted into. The clipboard JSON now carries resolved file paths
  (`PlotExporter.BuildContainersJson`) and the paste turns each back into the reference that display
  would save (`PastedSourceRef`) — the sentinel when it is that display's selected file. Works across
  windows and workspaces (system clipboard).
- **Ctrl/Cmd+V still did nothing in any display but the one that copied** (fixed in the NZ-series review). Paste's
  enabled state was worked out at `OnAttachedToVisualTree`, which runs before `OnLoaded` wires the clipboard
  reader, so it was always false, and only `PerformCopy` in the same window recomputed it. A new, unsaved display
  opened after the copy never enabled it; one already open beside the copier kept its stale state. The key
  binding is the only thing that reads it (the workspace Edit ▸ Paste calls `InvokePasteAsync` directly, and the
  macOS Edit menu's Paste has no key equivalent), so Paste is now enabled whenever a reader is wired and reads the
  clipboard when it runs; a clipboard with no plots pastes nothing. `CheckPasteStateAsync` is gone, and with it the
  clipboard re-read straight after every Copy. Gate: `DataDisplayPasteSourceTests.CopyInOneDisplay_PastesInAnother_ThroughTheClipboard`.
- **A Smith/Polar Y-label strip spanned the canvas less its label rows, not the disc.** On a box taller
  than wide (the shipped Receiver Noise examples were 520×640 and 560×680) or with a Below legend the
  label sat well below the disc's centre. `LabelStripMargin` now takes the disc's rectangle
  (`PlotCanvasGeometry.ChartRect`), as `PlotComposer` always did, and the examples' Smith boxes are square.
  Note any structural change squares a Smith box (`CoerceAspectForPlotType`), which is why the label
  moved when a trace card was edited.
- Freeze history lives on the window's library (`DataSourceLibraryViewModel.Freeze.cs`), captured in
  `ReloadAsync` before the entry's data is replaced; ghosts reuse `SnapshotGhost` at 0.45·0.65^age.
  Limit areas are stored in the plot's DISPLAYED X units, like `Axes.Window`, and rescale with
  `FreqUnits` whether or not X is autoscaled.
- **The Plot Inspector flyout narrowed on its Labels and Axes sections**, which are narrower than Traces, and the ✕
  landed on the plot-type row's Help button. As a flyout the rows keep at least the Traces section's width and never
  shrink while it is open (`PlotInspectorView.UpdateCloseRoom`/`OnRowsSizeChanged`); a new view is made per open, so the
  latch resets. Checked with UiSnapshot on all three sections.

## Display controls on the canvas (brief-ddl-5, 2026-11-24)

- **Take the gesture before letting go of the pointer.** `ControlContainerView` captures on press and releases on
  release; releasing capture raises `PointerCaptureLost` at once, and that handler ends a cut-short gesture and resets it
  to none. Releasing first made a plain click on the frame select nothing (a drag still worked, because CaptureLost ends
  a drag too). The release handler now copies the gesture, clears it, then lets go.
- **A control's Panel cannot draw.** Avalonia 12 seals `Panel.Render`, so a view that both draws itself and hosts a child
  (the in-place end editor) draws through a child `Surface` that fills it, with a `Canvas` over it for the editor.
  Events from the editor bubble to the control, so the pointer and key handlers ignore anything that started in it — or
  typing an arrow into the box would step the slider.
- **A followed trace's marker box was sized for its old label.** A link makes a trace's label longer
  ("Pout @ slider1 (gridPoint 4)"), and the box measured when the display opened cut the new text off. A follow now
  re-measures the boxes of every plot it touched, in place (`MarkerInfoBoxViewModel.RefreshAfterMove`).
- **Controls stack by selection, as plots do**: each has a `ZIndex` the selection bumps, so a selected control overlapping
  another comes to the front. Checked in UiSnapshot with scripted thumb, frame, gripper and lock gestures.

## The knob, the button and the readout (brief-ddl-6, 2026-11-24)

- **Skia's SVG writer has no radial gradient.** A shader from `SKShader.CreateRadialGradient` comes out of `SKSvgCanvas`
  as an empty `<defs/>` and a circle with no `fill`, which every SVG viewer paints solid black — a lit button exported as
  three black discs, with nothing reported. Linear gradients are written properly. The glow and the bloom are therefore
  concentric filled circles whose alphas compose exactly to the falloff (`ControlRenderer.GradedDisc`, 28 rings): plain
  vector in SVG and PDF, the same on the canvas. Checked by rasterising the `render` SVG with Svg.Skia, not only by
  grepping it; the gate asserts every circle carries its own fill.
- **`if()` takes only a Bool.** The expression language refuses a Real condition ("Condition must be Bool, got Real"), so
  a button's 0/1 injected as a number could not drive `if(@button1, …)`. A button enters an expression as a Bool
  (`LinkOperandValue.IsBool`); every other source as a Real in base SI. The language itself is unchanged.
- **Changing the knob's rate mid-drag must not jump it.** The turn is measured from where the drag began; re-basing on
  the NEW pointer height when Ctrl changes dropped the movement since the last pointer event. It re-bases on the last
  height seen, at the value that height gave.
- **A visibility change resolves no data**, so `LinkResolve` hands back the traces whose shown state moved alongside the
  ones it re-resolved; otherwise the window, which redraws only what a follow returns, would leave a switched trace drawn.
  Readouts are redrawn after every follow, whether or not a trace moved: a marker stepped with nothing linked to it still
  changes what a readout of it says.
- **Gate 1's "10 px with Ctrl moves a twentieth"** does not follow from the rate the brief sets (one sweep per 200 px, a
  tenth of that with Ctrl): 100 px with Ctrl is a twentieth. The rate is what is implemented and tested.
- **A control cannot close a cycle with a trace.** A control's bound domain reads an axis of a source FILE, never a trace,
  so "a knob bound to the trace that reads `@k1`" has no edge back to the trace. What the link graph must refuse is a
  scalar operand whose source sits on the consumer — `Pout[2, :] - @m1` with m1 on that trace — and it does, because
  `LinkGraph.OperandNames` already counted every `@name` in an expression, in a slice or not.

## Display variables, the plugin seam (brief-ddl-7, 2026-11-24)

- **The brief is "not scheduled"; only its seam is built.** `DisplayVariables` lists, reads, sets and publishes a
  display's variables below the firewall; `render --marker/--control` and the window both set through it. The plugin
  protocol (a `display` kind, variable events, declared panels, live data) is not built.
- **A window set is made by the canvas's own commands, not by a new one.** A control: snapshot, apply, then
  `ControlContainerViewModel.Record` (the `EditControlCommand` a thumb drag ends in). A marker: `CheckpointEdits` first so
  an earlier edit stays its own step, apply, then the info box and `RequestPlotRedraw` — the plot edit recorder takes the
  redraw as the one undo step, exactly as after an arrow step — and a follow.
- **A hand-written `.cdd` opens dirty once a bound slider fills in its stops**, and a second `ResolveLinks` after open
  autoscales a followed plot and moves its saved window, so a test that asserts "clean before, dirty after" opens a file
  the application has saved once, and does not resolve again.

## The user page and the example (brief-ddl-8, 2026-11-24)

- **The example display is authored through the application's own load and save.** Hand-written JSON opens dirty the
  moment a bound control fills in its stops, and differs from what the application writes in a dozen defaults; the
  shipped `Linked Plots.cdd` was opened by a `DisplayWindowViewModel` over real runs of the two benches, positioned
  through `DisplayVariables.Set`, and saved by `SaveAllAsync`. Its sources are relative (`Loadpull.npy`), as a run writes
  them, and it holds no path from the machine it was made on.
- **A synthesised drive-up was flagged "dimension mismatch" beside a measured read of the same loadpull.** Its X is named
  "available input power" and the measured trace's `pinStep`, though both are the drive. A synthesised curve whose X is
  the sweep key now records the axis it stands for (`Trace.SynthesisXAxisOf`) and the Y label compares
  `ComparableXAxisName`.
- **A `harmonic` X was labelled "freq (GHz)" with no fundamental to make it one.** A loadpull's `V[…, harmonic]` has no
  tone cube, so the X is the order 0…5; `Plot.XLabelFor` names it a frequency only when the trace places orders at their
  frequencies (`Trace.HarmonicXIsFrequency`).
- **A contour label box exported to SVG as an opaque black slab.** The default box is black at 55 %, and Skia's SVG writer
  drops the paint of pure black and its opacity with it; only the docs factory guarded against that. The box is painted
  `#010101` at the same alpha (`SvgSafeFill`), which looks identical and is written with its fill.
- **The axis label strip now marks a hidden trace "(hidden)"**, as its legend row does (DDL-6 left it to the legend).
- **Two control-chrome defects.** The lock badge is centred on the frame's corner and the compositor clipped the custom
  draw to the frame, cutting it in half: the draw reports bounds grown by `ControlRenderer.ChromeOverhang`. And a frame
  change from the inspector (Horizontal to Vertical, a preset) requested its redraw before layout gave the surface its new
  size, so the last drawing — badge at the old corner — stayed: the surface redraws on every size change.
- **Settings ▸ Appearance ▸ Plots as cards** (`PlotCardPreference`, `AppPreferences.DataDisplayPlotsAsCards`, off by
  default) is passed to `AddPlot` by the display's own entry points only — the toolbar's Add Plot commands and the empty
  plot a new display starts with. `AddPlot` is also how embedded tools (the S-parameter viewer, the Smith tool, the
  filter designers) build their panels and how a `.cdd` is restored, and neither should be carded by a preference; a
  restored plot's saved `Card` is applied after creation either way. It is a parameter, not a later edit, so the card is
  part of the plot as added and never a second undo step.
- **A label-less slider sat high in its card.** Centring the rows RESERVED under the track counted the empty bottom of
  the end-label row as content. With nothing above the track it is now centred on what is drawn (thumb top to the
  labels' ink), moved 35 % of the way toward the card's middle because the light labels weigh less than the track.
- **A button resizes far below the Small preset** (`DisplayControl.MinimumSize`, 24 x 24 for a button, later 12 x 12;
  a slider and a knob later went to half their Small preset each way), and a caption that would be drawn under 7 px is left off, its strip given to the lamp.
- **The frame shows the arrow cursor**, not the four-way move cursor, which read as crosshairs over every control.
- **A knob turns with a sideways drag too.** Right turns it up (clockwise across the dial's top), left down, added to the
  vertical turn. At first sideways shared the vertical 200 px per sweep, which is wider than the dial, so a drag across
  the knob reached only its middle; sideways is now one sweep per dial width (its outer diameter), at any size. Its
  hover cursor is the hand, as a slider's track is — an up-down cursor no longer says what the drag does, and a four-way
  one read as crosshairs.
- **Every Data Display inline editor opens its text where the text was drawn.** All four now use the application's one
  inline editor (`SchematicInlineEditBox`: IBM Plex at the drawn size, its text on the drawn Skia baseline), measured
  to within a pixel of the label in UiSnapshot (`--dclick` added for it):
  - a slider's end: the stop of a horizontal slider is drawn flush right, so its editor is right-aligned on that edge
    (`SchematicInlineEditBox.RightInset`, measured as the left padding's mirror) and grows leftward as it is typed;
  - a marker box's frequency: the number opens after "freq=" where it was drawn (it used to start where "freq=" did);
    the unit is plain text past the box, not in it and not in the editable value, backed in the box's own colour and
    wide enough with the box to cover the old value so none of it shows through;
  - the canvas text tool: typed on the baseline, in the face and size, the annotation will be drawn with;
  - a tab's name: the label's size (12) and inset (border 1 + padding 3 = the label's 4).
  The shared box is opaque by default now (`SystemControlBackgroundAltHighBrush`, which the schematic already set on its
  own): a see-through box shows the old text under the new.

## Cards, panels, stacking and the switch (2026-11-25)

- **A panel is a layer, not a z-index.** `PanelControl` lives in `Controls` (saved, selected, undone like any
  control) but the canvas binds two filtered lists, `PanelControls` under the plot layer and `ForegroundControls`
  over it (`SyncControlLayers`). The plot layer (`PlotCanvas`) therefore has NO background — a press between plots
  must reach a panel — and the canvas colour and the empty-canvas press handler moved to a `CanvasGround` border
  under every layer. Export draws panels before plots in `PlotComposer` for the same order.
- **Stacking is saved, and (since a later change the same day) an edit.** `ZIndex` is written by `BuildTabConfig`
  (save) only, never by `BuildPlotContainerConfig`, so the plot edit recorder does not see it. Bringing an item
  forward is `BringToFront` → a `RestackCommand` of its own, and only when it was not already in front of its layer
  (plots; controls; panels), so clicking the front item again records nothing. A marquee and Select All select
  without restacking. The dirty comparison ranks the indices within each layer and compares the ORDER, since a
  restack always hands out a fresh index and undo must still come back clean.
- **Controls were missing from the dirty comparison** (`DisplayWindowViewModel.BuildComparisonJson` copied only plots
  and annotations), so an edit to a control alone (its colour, its lock) never marked the document unsaved. They
  are compared now.
- **The first step of a drag on another plot stalled (136-200 ms headless, more with more traces)**: starting a
  drag on an unselected plot selected it, and the Properties panel built that plot's whole inspector (a card per
  trace) before the drag could go on. It looked tied to stacking because it happens exactly when the selection
  changes. A drag now selects through `SelectHeld` (`BeginMoveFromPlot`, `BeginMoveFromControl`): the canvas shows
  the selection at once, `RefreshSelection` is deferred, and `EndMoveOperation` publishes it — 0-7 ms per step.
  The card and the dirty check measured at ~0.01 and ~0.04 ms and were not the cause.
- **Show Info Box is saved in the plot's form, but its three toggles** (the marker flyout, the box's menu, the
  plot's marker menu) **reported no content change**, so it was neither undoable nor dirtying. Each now calls
  `RequestPlotRedraw`, which the edit recorder turns into one undo step.
- **A plot's card spans what it draws.** `PlotCanvasGeometry.CardSpan` is the one rectangle for the card and the
  selection outline: a Rect plot's is fitted to its Y-label columns, tick numbers and title
  (`AxesRenderer.RectContentSpan`) instead of the canvas, whose margin is a fixed fraction; a Smith or Polar plot's
  takes in its label strips, which sit OUTSIDE the clipped `PlotControl`. So in the window the container draws the
  card and outline (`PlotContainerView.CardLayer`, `PlotControl.DrawsCard = false`), and `PlotComposer` draws it
  before the strips with `drawCard: false`.
- **The plot takes the pointer over that same span.** `PlotControl`'s draw operation is what Avalonia hit-tests, and
  it answered for the whole canvas, so a press beside a Rect plot's labels (outside its card) still picked the plot.
  `PlotControl.HitArea` narrows it to the card, and the resize grip sits at the card's corner, not the canvas's.
- **Several selected: the shared section** (`SelectionInspectorViewModel`, shown at two or more of plots, controls,
  marker and legend boxes and drawings). Lock Position covers plots, controls and text (not lines, boxes or ovals,
  which have none); Card covers plots, controls (not panels) and marker boxes; size, label and accent show only when
  nothing but controls is selected. One `CompositeCommand` per change: a plot's part is a `PlotEditCommand` built from
  its saved form before and after (applied through `RestorePlot` so the canvas follows), between `CheckpointEdits`
  and `RebaseEditHistory`. `SelectedControl` now means one control and nothing else, so a control among other items
  is not edited by the single-control inspector.
- **The marquee lagged** because every pointer move republished the selection: each time the sweep covered exactly
  one plot or one control the Properties panel built that item's inspector, then tore it down. A marquee now
  measures every item once (`BeginDragSelect`), keeps the pre-drag selection when additive (it used to keep anything
  it had swept over, even after the box shrank back), and publishes once on release (`EndDragSelect`, or on lost
  capture). Plots are hit by their card (`CardSpan`), the same rectangle a click uses.
- **Trap: a visual invalidated inside a render pass throws** ("Visual was invalidated during the render pass"). The
  card layer follows the plot through `PlotControl.Rendered`, which posts its invalidation to the dispatcher.
- **Smith and Polar grid numbers had a 250-px canvas cutoff**, so a display zoomed far out lost them. Their face
  already scales with the canvas (`lw`), so the cutoff is gone and they stay in proportion at any size.
- **The switch toggles on release; the lamp on press.** The button's animation lives in `ControlContainerView`
  only (`ControlMotion`, passed to `ControlRenderer.Draw`): it follows the model's `On` from wherever the drawing
  is, so an undo or a link animates too, and every export draws the button at rest.
- **A marker's box card** (`Marker.InfoBoxCard`) is null in files from before and keeps the Marker Box setting;
  a marker added in the Data Display takes its plot's `Card`.

## A thermal run's Data Display opened on Notes.Notes (2026-11-30)

Every successful EM run, thermal included, opens a Data Display seeded on the "best" cube. A run's notes are written as a cube
over a `note` axis: the sentences as labels, placeholder values (thermal, static, eigenmode, a solver comparison, intrinsic
extraction). `SeedSlice.DefaultXAxis` treated `node`, `branch` and `opvar` as label axes but not `note`, so a thermal result
with no probe and no sweep, whose other cubes are scalars, opened a Rect plot of Notes.Notes: a flat line at zero. `note` is
now a label axis, and `FirstPlottableCubeName` never seeds a cube on one (the trace picker still lists it). Such a run now
opens a Table. Gate: `AutoCreateDataDisplaySinglePlotTests.ThermalRunWithNoProbe_AutoCreate_IsTable_AndNeverSeedsTheNotes`.

## The Smith chart's look moved to the Axes section; its combos keep their sides (2026-12-05)

The grid, density, outer |Γ|, rim rings and rulers sat above the Traces · Labels · Axes strip, on every section. They
are the chart's axes, so they are the first rows of the Axes section now. Grid and Outer |Γ| (58 px) drew a top and a
bottom and no sides: the trap recorded above, the theme's 64 px `ComboBoxThemeMinWidth` centring the template's border
in a narrower box. Lowered the same way, on the block's own `Resources`. UiSnapshot `--section axes` opens the
inspector on a section.


## Shift and Alt on a canvas drag, as in the schematic; a pasted marker continues its number (2026-12-06)

Shift keeps a drag of plots, controls, annotations, marker boxes or a floating legend to one axis; Alt leaves the plots
and controls where they are and drops a copy (an annotation drag the same, one annotation). Both are read on every
move, as `SchematicViewModel` reads them.

- **`MoveSelected` now moves the selection to a TARGET taken from the whole travel**, not by each step's delta. Shift,
  the grid and a duplicate's return all need the offset from the start; `_moveAppliedDx/Dy` holds what has been
  applied. Outside a drag (no `BeginMoveOperation`), it is still a plain step. Side effect: an anchor plot with Lock
  Position on no longer makes the rest of a grid-snapped selection run away, which the per-step snap did.
- **A duplicate is Copy then Paste with no clipboard**: `PlotExporter.BuildContainersJson`, deserialised, then
  `PasteWithUndoAsync`. That method moved from `DisplayWindowViewModel` to the tab's view model so Paste, a template's
  tab and a duplicate share it. Control-name uniqueness comes from `DocumentDisplaysProvider`, every tab, as before.
- **Alt on a control changed meaning.** It used to move the control from anywhere, the face included. It still
  reaches the frame from the face, but the drag now copies.
- **The ghost needs a POSTED invalidate.** `DuplicateDragArmed` changes inside the drag's pointer handler. An
  `InvalidateVisual` on the annotation layer made there did not repaint it: headlessly the layer rendered once, before the
  drag, and never again. Posting the invalidate to the dispatcher repaints it.
- **The copy cursor is decided by the CANVAS, as `SchematicCanvas` decides its own** (`PlotCanvasView.UpdateCanvasCursor`):
  the copy cursor while a duplicate is armed, and on a bare Alt with something selected, read from key events and from every
  pointer move; the arrow, or the cross for an armed tool, otherwise. It uses the schematic's two-instance re-assert.
  `PlotControl` (`Cursor="Arrow"` in XAML and in code) and a control's frame (`Cursor.Default`) no longer set their own
  cursors, which won over everything above them, and inherit the canvas's instead.
- **During a drag no element's cursor reached the screen at all** — Avalonia 12.0.3, `PointerOverPreProcessor`: while a
  pointer is captured, the pointer-over element is the element under the pointer only if that IS the captured element.
  Otherwise it is null, and `PresentationSource.SetCursor(null)` gives the platform the system arrow. A dragged plot holds
  the pointer while its `PlotControl`, another plot or the empty canvas lies under it, so the copy cursor showed on a bare
  Alt and vanished the moment the drag began. The schematic canvas never meets this, being one control. Fix: once a drag
  is under way it is handed to a transparent surface over the whole canvas (`PlotCanvasView.DragSurface.cs`), hit-testable
  only while it holds a drag. The surface is then both captured and under the pointer, and the view that started the drag
  does the work through callbacks. Plot moves, control moves and annotation drags all go through it. A view handing over
  sees its own capture lost and must not end its drag on that (`_handingOff`). Checked headlessly by reading
  `IInputRoot.PointerOverElement` through reflection: the surface, with the copy cursor, throughout an Alt drag.
- **Ctrl/Cmd-drag inside a plot pans its axes, even while panning is locked** (`PlotControl.OnPointerPressed`,
  `ctrlPan`). A plain drag moves the plot and Alt copies it, so Ctrl was the free modifier; it matches Ctrl+scroll, which
  already zooms a locked plot's axes. A Ctrl/Cmd-click still toggles the plot in the selection, because the pan's
  release reproduces click-selection. Limited to a plot with a container, i.e. on a Data Display: the Match, LC Filter,
  Signal and RailRF designers host `PlotControl` directly and lock panning on purpose.
  **The lock is enforced twice**: `PlotControl` decides whether a drag is a pan, and `Axes.Translate`/`TranslateSecondary`
  return at once while `LockedPanning` is set. Opening only the first started a pan that moved nothing, which a headless
  snapshot did not show, since starting a pan re-fixes the window and shifts the ticks anyway. `evenIfLocked` carries
  the Ctrl pan through. Compare against a 1 px Ctrl-drag, not against an untouched plot.
- **A marker name ending in digits continues its sequence on paste** (`NextFreeMarkerName`): m1 and m2 taken, a pasted
  m1 is m3, not m1_2. It counts past the highest number in use with the same stem and keeps the digits' width. Any
  other name still takes `_2`, `_3`, and so on.

Gate: `tests/Ui.Tests/DataDisplay/DragModifierTests.cs`. UiSnapshot `--drag-hold` now takes a leading modifier, as
`--drag` does, so the ghost can be captured.

## A hover over a Touchstone trace on a Smith or Polar chart read the lowest frequency (2026-12-06)

`PlotControl.BuildHoverPreview` found the nearest point correctly, then looked its frequency up by matching the
point's X against the frequency axis whenever `Trace.XIsFrequency` was true. `XIsFrequency` describes the TRACE (a
network trace is versus frequency by construction), not the plot: on a Smith or Polar chart a point's X is Re(Γ), so
the nearest "frequency" was the lowest one wherever the pointer was. The X match now runs on a Rect plot only.
Elsewhere the frequency is the sample the point was drawn from, `Trace.SampleOfPoint`, not the point index: the path
skips samples it cannot draw, so after the first one skipped the two indices part company. A stability circle's hit is
already a frequency index and is used as it is. Checked headlessly with `--hover x,y --wait 400` at three places along
a Smith trace.

**And it went dead after any click on the plot** — reported after a Freq units change, which needs the plot selected
first. `_hoverPointerPressed` was set on every press and cleared only by this control's own release, but a click that
selects a plot with panning locked is captured by `PlotContainerView`, so the release never arrived here and the hover
stayed off until the display was reopened. A move with no button held now clears it. Checked headlessly with
`--click` on the plot, then `--hover` on the trace.

## The plot gripper jumped narrower on the first move of a drag (2026-12-08)

Since the grip moved to the card's lower-right corner (`PlaceResizeHandle`, 1.9.7), it sits inside the canvas's
right edge on a Rect plot, but `OnResizeMoved` still read the pointer's position as the canvas width, so a drag
shrank the plot by the card inset at once. The size now follows the pointer's movement since the press
(`_resizeStartPt`), scaled the same way, so the grip stays under the pointer whatever the inset.

The trace card's axis rows use the identity row's columns (two equal halves, then a 26 px button column), so a
pin's index or link picker lines up with the quantity combo and the link toggle with the axis button above it.

**Which cubes a picker hides is one rule, `TraceRowViewModel.IsBookkeepingCube`** — the quantity list, the vs X list,
the seeded trace and a slider's bound quantity each kept their own copy, so hiding `IsTickle` from the quantity list
left it in the vs X list. Gate: `PlotVersusCardTests.BookkeepingCubes_AreInNeitherPicker`.

## Following a marker without knowing the `@m1` syntax (2026-12-08)

The link toggle only appeared on a PINNED row, and a picked trace's load axis is its X — so nobody could link a
trace to a marker without first pressing Fix or typing `@m1`. `AxisRoleRowViewModel.ShowLinkToggle` shows it on
every linkable row; on an X or family row it pins the axis first (`TraceRowViewModel.PinForLink` hands X to the
next eligible axis through that axis's own X button — a bare flush would give X straight back to the first
eligible axis, which may be this one), then picks the first source that fits. The reading under the picker was
dropped (clutter); it is the picker's tooltip now.

## The flyout inspector opened on the far side of the canvas (2026-12-08)

It was anchored to the whole canvas (`ContentGrid`) with the plot's right edge as an OFFSET, placed
`RightEdgeAlignedTop`. A plot panned partly off the right put that offset past the screen edge, and Avalonia's
default constraint adjustment FLIPS the popup — mirroring the offset about the canvas, so the panel landed far away
on the other side. `PlotControl.InspectorTopLeft` now chooses the corner from the plot's VISIBLE part (right of it,
else left, else the roomier canvas edge) and the flyout uses `AnchorAndGravity` with Slide/Resize only, no flip.

## Picking m2 on a trace card's link picker snapped back to m1 (2026-12-08)

The pick runs synchronously through `FlushSliceAndRebuild` → link re-resolution → `TraceRowViewModel.RefreshLinkRow`
→ `AxisRoleRowViewModel.ShowLink`, all INSIDE the ComboBox's selection change, and `ShowLink` assigned a freshly
built item list every time. Replacing `ItemsSource` mid-update resets the ComboBox's selection model, which writes
null and then the previous item back through the TwoWay `SelectedItem` binding — the view model saw m2, then m1.
Invisible to a view-model test (traced with UiSnapshot clicks). `ShowLink` now keeps the existing list when the
new one is equal (`LinkSourceItem` is a record), which is the stable-reference rule `src/Ui/CLAUDE.md` gives for
a ComboBox selection pushed from a view model.
