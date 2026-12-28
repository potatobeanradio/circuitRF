## Visible-range marker functions

Minimum and maximum markers resolve from the plotted samples and the current axis window without
changing their saved position on pan or data refresh. A marker on a cube stores its sample position
in `PositionStatic`, while a network marker stores its frequency in `Freq`. Vertical markers read
other frequency traces from their own displayed samples and interpolate between adjacent points;
they do not share the owner's sample index or extrapolate beyond a trace.

# src/Render/DataDisplay — resolved briefs (detail, off the CLAUDE.md growth path)

## 2026-12-28 — a Smith chart cut off points outside its circle

Autoscale widened the window past the unit circle only when the data was wider than the circle. An active load's few points
at |Γ| = 1.6 span almost nothing, so they were cut off with nothing said. How far the data reaches from the centre decides now.

## 2026-11-23 — one annotation renderer for screen and page output

Arrow shafts stop at each arrowhead's base rather than extending to its tip. Expanded shaft
outlines and arrowheads are unioned and painted once, so translucent arrows do not darken where
the shapes meet. Two-headed short lines limit head lengths to avoid crossing. Pixel regression
tests cover taper clearance and uniform alpha for solid, dashed and two-headed arrows.

AnnotationRenderer draws and measures all page annotations without Avalonia. PlotComposer includes
their full bounds in its page fit, including rotated/wrapped text and arrowheads, and draws them
over plots. The canvas delegates its committed and preview drawing to the same renderer; selection
handles remain UI-only. The CLI accepts annotation-only tabs and forwards annotations per PDF page.

Dashed strokes are expanded with Skia's GetFillPath before drawing, so SVG does not silently drop
the stroke path effect. Text uses the existing embedded font and fallback helper on every path.

## A pinned X window did not follow the frequency unit, 2026-09-14

Owner-reported against a real extraction, and reported as missing per-point marker glyphs: the dots
were gone and the only data on the picture sat at the bottom three frequencies of an 11-point
1 MHz…2 GHz sweep.

**Two separate things, and neither was the marker renderer.**

### 1. The points were off the picture — `Plot.FreqUnits` left a pinned window behind

The display's frequency unit had been changed from MHz to kHz with **Autoscale X off**. The setter
rebuilds every trace's path in the new unit, so every X moved by 1000×; the WINDOW did not. A plot
framed 1…10000 MHz became 1…10000 kHz — the same numbers, a thousandth of the span — and seven of
the eleven points went off the right edge with nothing said anywhere.

Measured on the reporter's own `.cdd`, by counting the `<ellipse>` elements the `render` verb emits:
**2 on each rect plot** (one point drawn, ×2 for fill and stroke) against **17 on the Smith plot
beside it**, whose X is Re(Γ) and does not move with the unit. That asymmetry is what identified the
cause — the two plots share the trace, the data and the mask, and differ only in whether their axis
tracks the unit.

**A pinned window is a range of FREQUENCIES, not a range of numbers.** `Plot.FreqUnits` now rescales
it by the unit ratio, primary and secondary (which shares X on a Rect plot), and only when
`Plot.XAxisTracksFreqUnit` — an autoscaled axis is reframed by the `Autoscale()` the setter already
runs and must not be moved twice, a cube swept in Vgs or Pin does not move at all, and a Smith or
Polar X is not a frequency.

Two traps in the fix itself:

- **`Trace.XIsFrequency` is written as `BuildPath`'s own dispatch, in its order.** Anything else and
  the predicate can say a window should move while the path builder leaves the points where they
  were. Note it is NOT simply "is the X unit a frequency": the HB harmonic axis is scaled too, by
  `_f0ByX × freqUnit.Scale()`, and `IsCubeBound` reads `CubeName`/`Expression` rather than the
  presence of cube X data.
- **The ratio of two `ScaleMap` entries is not a power of ten.** `1e-3 / 1e-6` is
  `1000.0000000000001`, and a window rescaled by that puts its own left-hand sample a hair outside
  itself — the first point vanished again, which the gate caught. `FreqUnitExtensions.ConversionFactor`
  takes it from decade EXPONENTS instead, so it is one power of ten rather than the quotient of two.
  `DecadeMap` and `ScaleMap` are one fact written twice and must stay in step.

**A document already saved in this state does not repair itself** — the file says 1…10000 and the
reader has no way to know it meant MHz. Turning Autoscale X on once, or re-entering the limits,
re-frames it; from then on the unit change carries the window.

Gate: `tests/Ui.Tests/FreqUnitPinnedWindowTests.cs`.

### 2. The three points with no dot — the plot does not draw the solved/modelled distinction at all

At 1, 2.14 and 4.57 MHz there was no glyph. The run's own `PointSolved` cube reads
`0,0,0,1,1,1,1,1,1,1,1`, `CalibrationUsable` is `NaN` for exactly those three, and their S entries
are byte-identical in the `.s2p` (`0.0002251029443`, three times) — one extrapolated value published
three times by the low-frequency peel. The mask was right about the data.

**It was still the wrong thing to draw, and the owner reversed it twice on 2026-09-14.** Withholding
the glyph: a modelled point is IN the published result — the Table view lists it, the line runs
through it, and the `.sNp` beside it would carry it into a circuit simulation, so the plot does not
get to decide not to draw it. Drawing it OPEN instead (the glyph with the plot background in the
middle), which was the first attempt at keeping both facts: also wrong — it is a sample of that trace
and it belongs in that trace's colour.

**Every published point now carries the same glyph.** `Trace.PointIsSolved` still reports the run's
own mask and the tests still hold it through the file, the re-run and the reload — the PLOT simply
does not draw the distinction. The renderer gate is now the strongest form of that: the same trace
rendered with and without a mask must come out **pixel for pixel identical**.

The lesson, and the reason the 2026-09-11 answer looked reasonable at the time: a picture is a poor
place to qualify a number. The original complaint — an adaptively sampled run publishing a hundred
points and marking all hundred — is real, and the answer to it is words (a note, a report, the
Table's own column), not a mark that is either missing or in the wrong colour.

The upstream defect is unchanged and is `brief-deembed-peel-low-frequency.md`'s subject: those three
points should not have been extrapolated in the first place.

Gate: `tests/Ui.Tests/DataDisplay/SolvedPointMarkerTests.cs`.

## §LOGX — a logarithmic frequency axis, 2026-09-14

`brief-dd-log-frequency-axis.md`. circuitRF's EM kernel writes log-spaced sweeps by default (a
`.cem` whose `Frequency.Kind` is `Log`) and the Data Display could not draw one: the rect plot's only
map was affine. On the brief's measured extraction — 11 log-spaced points, 1 MHz to 2 GHz, autoscaled
to −1e-6 … 2.19990 GHz — **five of the eleven points, the whole bottom two decades, fell inside the
first seven pixels** of a ~700 px plot area. The line was drawn correctly and was unreadable.
Reproduced here before anything was changed, and measured again after: closest adjacent pair 0.29 px
linear, 52.3 px log.

### The survey held: one transform, and the byte gate proved it

`PlotRenderer.BuildTransforms` has 22 call sites across 7 files and everything downstream — grid,
ticks, traces, marker glyphs, marker hit-test, marker drag, VSWR locus, contour renderer, the
`render` verb's composer — obtains its mapping from it. Making `TransformSet` log-aware carried all
of them. **M1's byte-identical gate held on the first run**, over seven plot shapes rendered to SVG
before and after (rect linear, rect with log-spaced data, secondary axis, a zero-left-edge window,
Smith, Polar, a marker), which is what said the survey had not missed a consumer.

The linear arm of the map is written as the same expression it always was, so the bit pattern cannot
move: `MapX` is `XLog ? Math.Log10(wx) * scale + offset : wx * scale + offset`.

### What DID need its own change, and was not in the survey

1. **`Axes.TickLengthX` is a distance ALONG X, and four call sites add it to a window edge**
   (`AxesRenderer`'s Y-tick nubs). On a log axis `Left + 0.015 · Width` is not 1.5 % of the axis, it
   is most of it. Replaced by `Axes.XPlusTickLength(x, factor)`, which is a ratio in log mode and, in
   linear mode, is bit-identical to the four expressions it replaced — multiplying by `1.0` and
   `0.5` and adding a negated value are all exact in binary floating point, which is why the byte
   gate still held afterwards.
2. **`Trace.FindNearestTraceData`'s X-only metric.** It minimises `|Δx|` in WORLD space, which picks
   the wrong sample over most of a decade axis — not imprecisely, WRONG: a click at 400 MHz between
   marks at 100 MHz and 1 GHz is 0.60 decades from the first and 0.40 from the second, so the
   pointer is plainly nearer 1 GHz, while the differences are 300 MHz and 600 MHz and choose
   100 MHz. It now takes a `logX` flag and compares `|Δlog₁₀x|`. The 2-D complex metric is untouched
   (Smith and Polar never carry a log axis).
3. **`Axes.Translate` and `PlotControl.ZoomedWindow` are the two pieces of axis arithmetic the
   transform does not own.** Both are differences and a log axis moves in the ratio. The pan needed
   no plumbing at all, which is worth knowing: `TranslateFromPointer` divides a pixel delta by the
   axis's own `XScale`, and in log mode that scale is px per DECADE, so the quotient arrives in the
   right units already and only `Translate` itself had to learn the mode.
4. **`Plot.AutoscaleCore` cannot use `PathBoundingRect`** on a log axis — see the DC decision below.
5. **There is no box-zoom in `PlotControl`.** The brief lists one among the three routes through
   `ZoomedWindow`; there are two (wheel and drag-pan), and nothing else calls it.

### The zero/DC decision, and why there are two different answers

**`Axes.Window`'s zero-nudge** — a left edge of exactly 0 rewritten to −1e-6 "so that the zero grid
line renders correctly" — is a cosmetic nudge on a linear axis and **the log map's undefined point,
arriving by default**: an autoscaled frequency window literally begins at −1e-6. The setter learns
the mode. The linear arm is untouched, including the identical second copy on `WindowSecondary`.

`XScale`'s own setter re-runs both windows through their setters, and **three places had to set the
mode BEFORE the window** or a log document would have had its left edge nudged on the way in: the
`Axes` deep-copy constructor, `PlotConfigLoader.LoadPlot`, and `Plot.SetXScale`.

**A DC point in the data is a different problem and gets a different answer.** 0 Hz is a legal
circuitRF frequency and is in the `.sNp` by construction — `PlanarSolve`'s LF1 splices it back on
*first*, because that is where a Touchstone wants it. So:

- The **autoscale** frames enclosing decades from `Trace.PositiveXExtent()`, not from
  `PathBoundingRect`, whose left edge on an ordinary extraction is exactly zero.
- The **point is dropped and the polyline BREAKS** rather than being bridged — `TransformSet.XIsPlottable`
  guards the five drawing loops and the two marker draws — **and the count is drawn on the picture**:
  `Plot.LogXHiddenPointNote`, rendered on the same row as the X-axis label. Its own row was measured
  and does not fit: at the default 792×612 page the bottom margin is 43 pt and the label's baseline
  already sits 27 pt into it, so a second row lands off the page. The same line is also the right
  PLACE for it — the note is about the axis the label names.

### The SI-prefix decision: one prefix per axis, unchanged

`AxesRenderer` picks one SI prefix per axis from its window, deliberately ("never per tick: picking
per value puts 900p and 1n on adjacent gridlines and reads as a jump in the data"). A log axis can
justify breaking that — its ticks ARE the decades, so a per-decade prefix would change exactly where
the prefix changes and never mid-run. **It was rejected anyway, for two reasons the per-decade case
does not answer**: the tick numbers are read against ONE stated unit in the X label (`freq (GHz)`),
and the Axes Limits flyout's Min and Max are TYPED in that same unit, so a per-tick prefix makes the
axis carry several units while the label and the entry boxes carry one — and M4 requires
`XUnitLabel` to still be true. A decade-spanning frequency axis therefore reads
`0.001 / 0.01 / 0.1 / 1 / 10` under `(GHz)`, which is exact: a decade tick is a power of ten and the
plain `G{digits}` form prints it with no rounding artefact. **There is no second spelling of this
anywhere** — the prefix code is unchanged.

One consequence worth knowing: `G5` switches to exponential below 1e-5, so a window reaching five
decades below 1 GHz prints `1E-05` at its left end. That is the existing formatter's behaviour and is
identical to what a linear axis of the same window prints; the remedy is the plot's own frequency
unit, which the user already controls.

The one formatting branch that WAS added: **`EngineeringFormat.SnapNearZero` is skipped on a log
axis.** It exists to stop accumulated tick arithmetic printing `-3.5E-17` where zero belongs, and it
is measured against the LINEAR tick step — meaningless here, and actively harmful: on a window
reaching down to 1e-8 its epsilon swallows real decade ticks and prints them as `0`. A log axis has
no zero tick and its values are `m·10ⁿ` computed from integers, so there is nothing to snap.

### Ticks: the brief's rule, plus two tiers it does not cover

Majors are the decades and minors the 2…9 within each — right for the span this feature exists for,
and it produces **no tick at all** on a window of 1…2 GHz, which someone reaches by zooming once.
An unlabelled axis is a worse defect than the one being fixed, so `Axes.LogLattice` has three tiers:
two decades or more in view → `10ⁿ` and `{2…9}·10ⁿ`; less → `{1,2,5}·10ⁿ` and the rest; fewer than
three majors from that → the linear lattice over the same window, by the same `CalcInterval`/`Lattice`
pair the linear axis uses. **The mapping stays logarithmic in every tier; only the choice of where to
put the marks changes.** Three rather than two is deliberate: two majors on a narrow window are the
window's own two edges and leave the interior unlabelled.

### The flyout

The selector is Rect-only (a Smith or Polar X carries Re(Γ), which is signed) and lives on its own
row in the X Axis block; the Y and Y2 blocks are untouched, and there is no log Y in this change.
`TryApplyX` gained a positive-minimum guard, and **the reason is not the obvious one**: the fields
apply on EVERY KEYSTROKE — no OK button, no commit-on-blur — so a user typing `0.001` into Min passes
through `""`, `"0"`, `"0."`, `"0.0"`, and `"0"` PARSES. **Rejected, never coerced**: pushing a
rewritten value back into `XMinText` is a coercing control writing over the user's own edit, which is
the defect the Match Designer's slider already cost this repo once. The gate drives the view model
through the PREFIXES of the typed value rather than setting the final string, because only that
sequence reproduces the transient.

**A pinned window whose left edge is zero cannot round-trip**, and that is stated rather than hidden:
the log axis cannot draw it, so it is repaired to a positive edge on the way out and switching back to
Linear keeps the repaired window. With Autoscale X on — the normal case — the round trip re-frames
and reproduces the picture exactly, which is what the byte gate asserts.

### Persistence

`AxesConfig.XScale`, defaulting to `Linear` — the enum's own default and what every `.cdd` written
before the field existed meant — written as a NAME, never an ordinal. The two halves of this format
are hand-maintained and in different projects (`DataDisplayViewModel.BuildPlotContainerConfig` writes,
`PlotConfigLoader.LoadPlot` reads); `AxisSliceConfig`'s own header records what happened the last time
two such lists drifted. The gate saves and reopens through the application's own view models and
checks the file text as well as the reloaded mode.

`render <path.cdd>` therefore draws a log axis with no flag of its own, because it reads the document.
`plot` and `render --window` are unchanged: `--window` names world coordinates, which do not change,
and `plot` has no axis-mode option (out of scope here).

### Adjacent defect, fixed and reported separately

`Trace.GetMarkerDataLocation` and `Trace.SetMarkerFreq` resolved a marker to its data point with
`Array.FindIndex(Data.Frequencies, f => f >= m.Freq - 1e-6)` — an **absolute** tolerance of 1e-6 Hz,
a relative 5e-13 at 2 MHz and roughly two ULPs at 2 GHz. Measured in the brief: a marker asked for
2138469.2 Hz against a stored 2138469.1999823763 Hz — the same number to ten significant figures, and
the number the run's own `.s2p` wrote — **missed its point and silently snapped to the next one**,
4.573 MHz, landing on top of another marker. Nothing reported it. In-app placement was safe because
`AddMarkerAtFreqIndex` copies `Data.Frequencies[fi]` verbatim, so this bites only a frequency that has
been round-tripped, typed or unit-converted — exactly what a marker editor and a re-imported
Touchstone do. Both now call `NearestFrequencyIndex`, **which already existed for this and needs no
tolerance at all**; the old rule also always rounded UP, so a marker asked for a frequency a hair
below a sample landed one point past it. Gated by `tests/Ui.Tests/MarkerFrequencyToleranceTests.cs`.

Found and NOT touched, for the next person: four sibling lookups compare frequencies with `==`
(`Trace.cs` lines ~2579, ~3380, ~3663, ~3768). They are exact-match lookups on in-app values and were
outside this brief; they carry the same round-trip exposure and are worth a look.

### Gates

`tests/Ui.Tests/Render/LogFrequencyAxisTests.cs` (14) and
`tests/Ui.Tests/MarkerFrequencyToleranceTests.cs` (3). The byte gate is written as a ROUND TRIP
rather than against a committed baseline: a stored `.svg` answers "is it what it was when someone
last regenerated the file", while the round trip answers "is the linear arithmetic still the linear
arithmetic", and it cannot be repaired by re-blessing an expected file. The one normalisation is
`StripSkiaIds` — Skia's SVG element ids come from a PROCESS-level counter, so two renders of one
composition differ in `cl_3` versus `cl_6` and in nothing else; the same exclusion, for the same
reason, as `RenderDataDisplayCliTests`. No new `Category=Benchmark` test.

---


## Antenna display feedback, 2026-09-11 — six reports, and three of them were the same bug

User feedback on the antenna work, relayed by the owner. Written up together because the causes
overlap: two of the six reports are one gate, and two more are the same missing information in two
places.

---

### 1. "I didn't get a U output from the simulation, only Etheta and Ephi"

**`U` was there the whole time.** `PlanarKernel.AddFarField` publishes `Etheta`, `Ephi` and `U`
together, unconditionally — verified directly against the reporter's own `.npy`, which carries all
three at `[51, 91, 360, 1]`.

What they saw was the **trace-card picker**, on a polar plot, with `U` greyed out and the two complex
cubes enabled. `TraceRowViewModel.RebuildSignalsCore`:

```csharp
bool isComplexPlot = _parent.PlotType is PlotType.Smith or PlotType.Polar;
bool isEnabled     = !isComplexPlot || cube.DataKind == DataKind.Complex;
```

Right for a Smith chart and for a LINEAR polar plot, both of which draw a locus in a complex plane.
Wrong for the polar plot's **dB radial mode**, which draws a PATTERN: the angle is the trace's own
swept axis and the radius is its value in dB, so a real cube is not merely allowed there, it is every
quantity an antenna pattern is actually plotted from — `U`, `GainDbi`, the Ludwig-3 pair. The gate is
now `… && !_parent.IsPolarDbPlot`, and the picker rebuilds when that mode flips (the six radial
properties all end in `ApplyRadialChange`, which re-frames; only this one changes what may be
OFFERED, so only this one rebuilds).

**A greyed row with no reason is what turned a gate into a wrong conclusion.** The reader had no way
to tell "this cube is missing" from "this cube cannot be drawn HERE". Every cube item now carries a
`DisabledReason` naming the plot kinds that CAN draw it.

### 2. The dB-radial switch was unreachable, which is why the picker gate mattered at all

Found while fixing §1, and it is the more serious half. The inspector row holding **dB radial** was
gated on `HasPatternScale`, which is `IsPolarDbPlot || IsSurfacePlot` — so on a LINEAR polar plot, the
state every polar plot is created in, the row was hidden **including the switch that leaves that
state**. A polar plot could not be turned into a pattern plot from the GUI at all. Every `.cdd` in
the wild carrying a pattern plot had been authored by the CLI.

**A control that ENTERS a mode cannot be gated on already being in it.** The row is now gated on
`HasPatternControls` (`IsPolarPlot || IsSurfacePlot`); the dB sub-controls inside it keep their own
tighter `HasPatternScale`.

### 3. "The 3D pattern icon is only visible after you add a polar plot"

Exactly right, and the cause is that the plot-type row carrying that icon lives on the **inspector**,
which needs a plot selected before it shows anything. Every other plot kind the inspector can switch
to has a matching **Add** button on the Data Display toolbar; the 3D pattern did not, so the only
route to one was "add a polar plot, then convert it" — which is not a route anybody finds.

One more toolbar button (`AddSurfacePlotCommand`, the same `AddPlot`), plus the sizing rule the
converted case already had: a surface takes the RECTANGULAR aspect, not the square one, because the
scene is square but the colour bar beside it and the caption under it are not. Added in
`DataDisplayViewModel.AddPlot` as well as in `PlotContainerViewModel.CoerceAspectForPlotType` so an
ADDED 3D pattern opens at the size a CONVERTED one lands at.

### 4. "Why do we force the user to have two traces?"

ANT-7's own note said a cut is two traces and that it was "forced": the two halves are different
SLICES of the cube (φ and φ + 180°), so there is no one slice a single trace could carry, and
synthesising a signed-θ axis would mean a derived cube and a second resolve path.

**That reasoning is still correct and the conclusion did not follow.** What was actually needed is
for ONE trace to hold TWO gathers of the same cube — an ordinary second rank-1 read with one index
moved, taken beside the first, in the same resolve. No derived cube, no second path.

`Trace.PatternWholePlane` (off by default, persisted, in the copy constructor). When set on a polar
pattern plot, `TraceResolve.TryWholePlaneCompanion` finds the pinned azimuth **by name** and its
companion **by value** — nearest to φ + 180° modulo 360, refused when the nearest is more than half a
grid step away, because a silently-wrong companion draws a smooth, plausible, wrong pattern. The path
build walks the back branch OUTWARDS-IN at negative angles and then the front branch outwards, so the
single point list runs −θ_max → 0 → +θ_max in drawing order; any other order joins the halves with a
chord that is not in the data. `PatternDbValues` yields the back branch too, or a whole-plane cut
whose peak is behind broadside would be normalised against its front half alone.

Gated as EXACT equality against the two-trace pair's own points (`AntennaFeedbackTests`), so the
simple spelling can never quietly become a different curve from the one every older `.cdd` carries.
**Both ship**: the two-trace form is still the one for halves that want telling apart.

CLI: `--whole-plane` on `plot`, which turns the back-branch trace it already synthesised into a flag
on the front one.

### 5. "The y-axis label freq= does not respect the plot's frequency units"

`TraceResolve.ApplyPinnedAxisDisplay` formatted every pinned axis from the cube's own raw values and
had never needed to know what the plot displayed frequencies in, so a GHz cut plot labelled its
traces `freq=1.74e+09 Hz`. It now takes the plot's `FreqUnit` — and, per the owner, an axis actually
named `freq` drops the prefix entirely, because "1.74 GHz" already says it is a frequency. A SECOND
Hz-unit axis (an LO beside an RF) keeps its name, since there the name is the only thing separating
two tokens that would otherwise read identically.

Formatted `0.######`, not `G6`: G6 turns 5e9 Hz into `5E+09 Hz`, which is the same unreadable thing
one unit further along.

**Found while verifying it: the headless strips were showing something else entirely.** The window's
label strip reads its `AutoLabel` (`TraceLabeler.ComputeMinimalLabels`); `PlotComposer` read
`Trace.Description`, which for a cube trace is `Expression ?? CubeName` and nothing else. Two cuts of
one pattern, differing only in pinned φ, therefore printed the SAME strip — "farfield.U" twice — in
every exported and CLI-drawn picture, while the window told them apart correctly. RND-4's rule is
that a headless render produces what the window produces. `PlacedLabelStrip` now carries the
`AutoLabel`, computed in `PlotLabelStrips.For` — the same call, from the same place the strip SET is
decided, so the two can no longer answer differently.

### 6. "Add the angle around the circle's edge"

`Plot.ShowPolarAngleLabels`, off by default. Spokes every 30° inside the disc (skipping 0/90/180/270,
which the two diameters already draw at axis weight) and the bearing printed outside it.

**Two things worth keeping.** The label ring follows the plot's OWN angular convention rather than
imposing one — a PATTERN reads 0° at the top increasing clockwise, a LOCUS reads 0° at the right
increasing counter-clockwise, because there the angle is the phase of a complex number, and printing
one convention's numbers around the other's plot would be worse than printing none. And turning it on
**shrinks the disc** rather than overprinting it: the room comes out of `PlotRenderer.ComputeViewport`
(`ComplexAngleLabelMargin`), which is the one place that makes the clip, the transform, the ring
lattice and the boundary ring all agree about where the edge is. On a normalised pattern the outer
ring is exactly where the peak sits, so an overprinted bearing lands on the one sample the reader came
for.

CLI: `--angle-labels`. **Not a dB option** — a locus has a bearing too — so it is refused on its own
terms rather than with `DbOptions`.


## ANT-7, 2026-09-10 — the dB polar mode, and the cuts

`brief-antenna-7-pattern-plots.md`. Presentation of ANT-4's patterns and ANT-5's metrics in the Data
Display. The brief's own summary was right: most of it already worked, one thing did not, and the one
that did not is the one an antenna engineer looks for first.

---

### 1. §1's three claims, measured. One of them was half true, and it changed the work

The brief asked for each to be confirmed on a real `"farfield"` cube before building on it. The
fixture is a real solve — `tests/Ui.Tests/DataDisplay/PatternFixture.cs`, the coarse FR-4 line every
port test in `Engine.Tests` is built on, with a 30°×45° pattern grid — because the axis names, the
units, the θ range and each cube's `DataKind` are all decisions `PlanarKernel.AddFarField` made, and a
hand-built fixture restating them would only agree with itself. **It costs 296 ms**, which is why it is
in the routine gate rather than tagged.

| claim | verdict |
|---|---|
| Rectangular cuts work today with no changes at all | **True.** θ on x in degrees, dB on y, four samples. |
| Pinning the extra axes is already expressible | **True**, all three halves of it: an int pins, a Range keeps and narrows, a missing entry defaults to pin-index-0. |
| The polar radial axis is already general | **True of the AXIS. Not true of the gloss beside it.** |

**The third is the one that mattered.** `AxesRenderer.PolarRings` is genuinely scale-free — it returns
the same five-ring lattice at 1, at 12.5 and at 0.004, and nothing in it is locked to |Γ| ≤ 1. But the
brief's gloss, "a linear-magnitude pattern renders on it today", is false of a pattern cube:
`Trace.BuildCubePath`'s complex-plot branch required a COMPLEX cube and returned no points for a real
one — and **every pattern quantity worth plotting is real** (`U`, the dBi metrics, ANT-6's Ludwig-3
pair). What did render on it was a complex cube's Re/Im locus, which is not a pattern at all and is
exactly the "derived complex expression" §2 refuses.

So the mode had to ADD the real-cube path, not re-label an existing one. Measured and asserted in
`PatternPlotTests.ThePolarRadialAxisIsGeneral_ButARealPatternCubeDrewNothingOnIt`.

---

### 2. The shape of the mode: the trace maps, the plot resolves, the grid labels

Three pieces, and the split between them is the design.

**`PolarPatternScale` (`PolarPattern.cs`) is the resolved scale**, an immutable record: the reference
at the outer ring, the floor at the centre, the ring step, whether it is normalised, and the unit.
`Radius(db)` returns 0…1.

**`Plot` resolves it and pushes it onto every trace** (`Plot.RefreshPolarPattern`). This is the part
that could not live on a `Trace`, and the reason is ordering: a trace builds its own path the moment
its data is set (`Trace.SetCubeData` calls `BuildCubePath` itself), which is before the plot knows
what else is on it — and **a normalised reference is a property of the whole plot**. An E-plane cut
and an H-plane cut each normalised to its OWN peak is a lie about their relative levels: both would
touch the outer ring whatever the antenna does. So the scale is resolved at the two points every
caller already passes through after resolving traces — `Autoscale` and `RestoreAxesFromConfig` — and
`RefreshPolarPattern` is the FIRST statement of `Autoscale`, before the Table return and before the
per-axis flags, because a pinned window is the common case on a pattern plot and the POINTS still
have to be rebuilt.

**The trace maps to Cartesian, and everything downstream is untouched.** `BuildCubePath` and
`BuildFamilyPath` gain one branch each that writes `Points` as (r·cos, r·sin) on the unit disc, in the
same world coordinates a Γ locus uses. Autoscale, the viewport clip, marker hit-testing, the composer
and all three export backends therefore needed no pattern-specific code at all. The alternative
considered — a non-linear pre-transform inside `TransformSet` — would have touched every renderer in
the file and needed an inverse for panning and hit-tests.

`AxesRenderer.DrawPolarGrid` takes an optional `PolarPatternScale`. Null is every polar plot that
existed before, unchanged; non-null swaps the 1/2/5 lattice for a decibel one and the SI-prefixed tick
text for the scale's own labels. **The boundary ring moves from `pxMax` to world radius 1**, which is
what makes a panned or zoomed pattern plot keep its outer ring on its own reference.

---

### 3. The floor is the point, and it is a clamp rather than a skip

§2's rule — *values below the floor drawn AT the floor, not omitted* — is enforced by having no "skip
this point" branch at all: `PolarPatternScale.Radius` clamps to 0 and the only thing that still skips
a sample is a non-finite VALUE, exactly as on a rectangular plot. A gap in a pattern trace reads as a
null in the antenna, and a real null and a clipped value must not look the same.

The null case is the gate that distinguishes the two, and it is the one that would have passed
silently otherwise: a pattern with an exact zero at θ = 45° still produces one point per sample, with
the null AT the centre and the shoulders either side near the rim.

`DbFloor`'s own −250 dB clamp is what stops an exact zero (−∞ dB) from becoming the reference. It was
already there for the matched-line S(1,1) case and it does this job for free.

**The other end of the disc is symmetrical and was not in the brief.** An ABSOLUTE reference below the
data flattens samples onto the outer ring; the scale counts them and the caption says so
(`AboveReferenceCount`), rather than letting a clipped peak read as a measured one. Normalised, the
count is zero by construction.

---

### 4. What the plot states, and what it deliberately does not restate

§4 lists five things. **Three of them were already on the plot** and adding them again would have been
a second copy of one fact: the cut's φ, the driven port and the frequency are the trace's own PINNED
AXES, and `TraceLabeler.ComputeMinimalLabels` already writes every one of them into the label strip —
`U(freq=5e+09 Hz,phi=90 deg,port=2) dB`. Confirmed rather than assumed
(`TheCutThePortAndTheFrequency_AreAlreadyInTheTraceLabel`).

**ANT-5 attaches no NAME to a cut.** A derived plane lands on the beamwidth cube's own `cut` axis as a
φ in degrees, and the "derived" flag lives in the run's notes; no cube in the `"farfield"` group names
a plane in words. So the φ IS the cut's name here, and §4's "its name if ANT-5 derived one" has no
other answer to give.

What `PatternCaption.Lines` adds is the two nothing else says:

1. **normalised or absolute, with the reference value** — and the compass orientation beside it;
2. **the θ span and what it means**, from `PolarPatternAngle.HemisphereNote`, which reads the trace's
   own axis ends. `θ 0…90°` says the lower hemisphere is not modelled; an axis reaching 180° says both
   are. Asserted by handing the renderer a cube whose θ reaches 180° and checking the sentence changes
   — which is what ANT-11 will do for real, with no edit here.

These REPLACE the per-trace row `DrawComplexXLabels` used to draw, and that is a fix rather than a
trade: for a cube-bound trace `Trace.MinFreq`/`MaxFreq` are simply the first and last value of its X
axis, so on a pattern the row read **"freq (0 to 90 GHz)"**. (That wrongness applies to any cube-bound
trace on a Smith or Polar plot and is not repaired here.)

**`PlotCanvasGeometry.BottomLabelExtraLogical` had to learn the same row count.** It mirrors
`DrawComplexXLabels`' arithmetic term for term — that mirroring is what the file exists for — and a
row the canvas is not made tall enough for is a clipped sentence. At a bare square canvas the caption
falls off the bottom entirely, which is what the test's `Svg` helper demonstrates by asking for the
composed height.

---

### 5. 0° at the top, clockwise — and why it is not a setting

The polar plot's own convention is the complex plane's: 0° at the right, counter-clockwise, because
the point IS the complex number. A pattern is not a complex number, and that convention puts an
antenna's zenith at three o'clock.

`PolarPatternAngle.Point` fixes the mapping at **0° at the top, increasing clockwise** — the compass
convention, which is what both an elevation cut (θ from zenith) and an azimuth cut (φ from a bearing)
are read on. It is deliberately not a flag: a plot whose orientation has to be read off a control
before the picture means anything is worse than one convention stated on the plot, and the caption
states it.

**A trace whose X axis is not an ANGLE is refused, not drawn.** `TryDegreesPerUnit` accepts a `deg` or
`rad` unit, and an unstated unit only on an axis NAMED `theta`, `phi`, `cut`, `az` or `el`. Anything
else sets `PatternAxisInvalid` and the label says `<invalid: a dB polar plot sweeps an ANGLE>`, in the
shape `RectValueInvalid` already had. Guessing on an unnamed, unitless axis is how a Pin sweep ends up
drawn as a bearing.

---

### 6. A `port` axis integer is a PORT NUMBER — and it could not be `i`/`j`'s subtraction

§3's trap. `SliceTokenParser` already read `i`, `j`, `row` and `col` as 1-based and resolved them as
`index = n − 1`, which is exact because an S matrix's ports are 1…N by construction.

**A `port` axis is not.** It carries the numbers of the ports that were actually DRIVEN
(`PlanarFarFieldSet.PortNumbers`), which need not start at 1 and need not be contiguous. So the number
is looked up in the axis's own VALUES — `SliceTokenParser.Parse` gained a `double[]? axisValues`
overload, filled by both of its callers — and a port the run does not have is refused BY NAME, listing
the ports it does, instead of resolving to a neighbour.

**This is also what makes the change safe for harmonicaRF**, whose `port` axis holds 0, 1, 2 … rather
than port numbers (`HarmonicaDataSet`, the intrinsic-plane cubes). A subtraction of one would have
shifted every existing `V_intr[1,:]`; a lookup of the value 1 in `[0, 1, 2]` is the index 1, which is
exactly what it always meant. Asserted both ways, and the whole Harmonica suite is green.

It DOES change kernel B's own `[freq, port]` diagnostics cubes (`planar.Gamma`, `planar.Zc`, …), where
`[:, 1]` now means port 1 rather than index 1. That is the fix, not a side effect: those axes carry
port numbers too, and the two spellings disagreeing was the defect.

---

### 7. The CLI gained the same thing, because it writes the same document

`plot` gains `--radial`, `--db-floor`, `--db-ring`, `--db-ref` and `--db-unit`, all of which are five
fields on the plot container and none of which draws anything — `src/Cli/PlotVerb.cs` stays argument
parsing, refusals and reporting. The gate is the contract that verb already had: byte identity between
the picture `plot` draws and the picture `render` draws from the document `plot` itself wrote.

Byte identity alone would be satisfied by two empty pictures, so
`TheDataDisplay_ResolvesTheDocumentTheVerbWrote` loads the written `.cdd` through `PlotConfigLoader` —
the loader the WINDOW uses — and checks each point against the cube read directly, compass mapping and
all.

The two trace spellings are shorthand over the general slice mechanism and produce ordinary bracket
text before anything else sees them: `cut=<deg>` pins `phi` and sweeps `theta`, `cut=all` keeps every
`phi` as a family. **`cut=` and `freq=` resolve by VALUE and the verb PRINTS what it landed on** — a
cut silently moved to a neighbouring sample is a plot of a different plane, and a mark read without its
scale is the defect `sweep-unit-scale-and-mark` already records elsewhere.

Every dB flag is refused when `--radial db` was not given, rather than doing nothing — `render`'s own
rule, that a flag which did nothing leaves a caller with a picture it cannot tell from the one it asked
for. A positive `--db-floor` is refused naming the sign convention rather than being flipped: the floor
is measured RELATIVE to the outer ring, and a caller who typed 40 may have meant a 40 dB disc or may
have meant something else entirely.

---

### 8. Found and NOT fixed: ANT-4's and ANT-5's cubes carry no `Unit`

`PlanarKernel.AddFarField` and `AddMetrics` set no `DataCube.Unit`, so `farfield.U` (W/sr),
`farfield.GainDbi` and `farfield.DirectivityDbi` all come back with an empty one. **ANT-6's four cubes
DO carry theirs** (`"dB"`, `"1"`).

The consequence here is small and visible: with nothing to read, a pattern plot's radial numbers fall
back to a bare `dB`, and `dBi` has to be said with `--db-unit` or the inspector's unit box. That is
honest — a bare `dB` where `dBi` would be a claim — but it is a gap in ANT-4/ANT-5 rather than a
property of the display, and setting those units is a one-line change per cube in the engine that this
brief is not the place to make. `Trace.CubeValueUnit` is stamped by `TraceResolve` from the cube and
will pick them up the day they are set, with `PatternDbUnit` turning a linear unit into `dB(W/sr)`
when a dB transform is applied to it.

---

### 9. Gate summary

`tests/Ui.Tests/DataDisplay/PatternPlotTests.cs` (15) and
`tests/Ui.Tests/Cli/PatternPlotCliTests.cs` (10), about 1.4 s together, none tagged.

- §1's three claims, on the real `"farfield"` cube, each reported.
- The ring lattice, floor and label text on a high-directivity pattern (cos⁴⁰ θ), a near-isotropic one
  (1 dB of variation — which is why the floor is a control: a 40 dB disc spans 0.025 of the radius
  there and a 3 dB disc spans 0.333), and one with a deep null.
- Normalised and absolute both render and both say which; an absolute reference below the data reports
  the count it flattened.
- Two cuts share one reference (port 2 of the fixture is 20 dB down and stays 20 dB down).
- A cut trace and a full-pattern trace resolve from the Data Display AND from `Cli plot`, and the
  CLI's picture is byte-identical to rendering its own document — both spellings.
- The port axis takes a 1-based port number, refuses one the run lacks by name, and leaves a 0-based
  `port` axis meaning what it always meant.
- The hemisphere note changes when the axis does.
- Both themes draw, with all four rings, every ring's dB number, and the reference sentence in the SVG.

---

## A polar cut drew a QUARTER of the disc — the back branch (2026-09-10)

Found running the imported 1.74 GHz patch board end to end (owner request; `src/Engine/Mom/RESOLVED.md`
carries that run's engine half). Owner instruction to fix, after it was reported as a design question.

### What was wrong

`cut=<deg>` pins one φ and sweeps θ 0…90°, so on the compass mapping the curve occupies **one
quadrant** — top to right — and nothing occupies the other three.

**`PlanarBeamwidth` has defined a cut as BOTH azimuths since ANT-5**, in its own words: *"a cut runs
from −θ_max through broadside to +θ_max, and the negative half is the φ + 180° branch — so BOTH have
to be sampled"*, and it refuses when the grid carries only one of them. So the number and the picture
were about different things: **a beamwidth read off the plot was half the one the metric published.**

ANT-7 §4 had already anticipated the right shape — it asks for the hemisphere note because *"a polar
plot occupying a half-disc will otherwise be read as a rendering bug"* — but §3 spelled a cut as "pin
freq and φ, sweep θ", and §8's write-up never returned to the second branch. Nothing was measured
wrong; one half of the plane was simply never drawn.

### The shape of the fix, and the two things that are forced

`Trace.MirrorPatternAngle` — one bool, read at exactly one place (`PatternPoint` negates the angle
before `PolarPatternAngle.Point`), persisted as `TraceConfig.MirrorPatternAngle`, **absent and
therefore false in every `.cdd` written before it**, which is the picture those files already drew.

- **TWO TRACES, not one trace with a signed axis.** The halves are different SLICES of the cube — φ
  and φ + 180° — so no single slice could carry both. Synthesising a signed-θ axis needs a derived
  cube and a second resolve path, which is what ANT-7 §3's "there is ONE plotting path" exists to
  prevent. The back branch is therefore an ordinary cube trace through the ordinary mechanism; it
  takes the front branch's COLOUR, because the two halves are one curve, and keeps its OWN label,
  because `phi=180 deg` is what tells the reader where the negative half came from.
- **The ANGLE is mirrored and the VALUE never is.** The radius stays the branch's own dB against the
  plot's shared reference, so an asymmetric pattern reads as asymmetric. Gated by resolving the same
  slice twice, mirrored and not, and asserting one is the other reflected in x.

`Cli plot` adds the back branch **only on a dB-radial polar plot**, and that is not caution: on a
LINEAR polar plot nothing reads the flag, so the second trace would draw a duplicate curve on top of
the first; on a RECT plot the negative half is a question about the x axis rather than about an angle.
`cut=all` is excluded because a family already carries every azimuth, the back branch among them.

### The caption had to learn it, and the hemisphere statement did NOT change

`PolarPatternAngle.HemisphereNote` gains `bothBranches`. The hemisphere half is untouched — both
branches are θ from the zenith and both are above the plane — but the SPAN is now −90…90°, and
"θ 0…90°" printed under a half-disc invites the reading that the other half is a different quantity.
It is the same θ at the opposite azimuth, and the sentence now says so. **The flag is asked of the
PLOT, not of the trace**, so either authoring order gives one sentence and the existing dedupe still
collapses the pair to one line.

### A second defect, caught while building the first

**`DataDisplayViewModel.BuildTraceConfig` did not write the field back.** The renderer reads it, so a
`.cdd` from `Cli plot` draws the whole plane in the window — and the first SAVE returned it to a
quarter-disc with nothing said. **A field the window can DRAW but not SAVE is worse than one it
cannot draw**, because nothing about the moment it is lost is visible. Gated through
`BuildTraceConfig` and the loader's own JSON rather than a hand-copied pair of fields, which would
agree with itself and prove nothing.

### Two presentation defects the first half-disc exposed

Both were pre-existing shapes that only a two-trace cut could reach.

- **The caption CLIPPED rather than shrank.** `AxesRenderer` shrinks a caption line to fit and floors
  that at 0.5× — so a sentence long enough to need more than half was cut mid-word at both ends, which
  is what a folded-in "the negative half is the φ + 180° branch…" produced at 792 points. The
  statement is its OWN LINE now, and it is also a different statement: the θ AXIS still runs 0…90°,
  which the hemisphere line reports, and what spans −90…90° is the COMPASS.
  *Not changed, and visible in the picture:* each caption line shrinks INDEPENDENTLY, so a short line
  between two long ones renders larger than both. One size for the whole block would read better and
  would move the bytes of every shipped pattern figure; left alone deliberately.
- **The Y-axis label strip printed the quantity twice.** `PlotLabelStrips` emits one strip per trace,
  and the back branch is a second trace carrying the same quantity on the same axis — one curve in two
  traces, not two quantities. Excluded like a contour trace is, **unless it is the only thing on that
  side**, where the reader must still get an axis name.

The trace card gains the checkbox to match (`ShowPatternMirror`, live only on a dB-radial polar plot
on a cube-bound trace — the same gate `PlotVerb` applies, for the same reason), so the window can
author a plane and not only render one.

---

## The 3D surface, as first used in anger — four reports (2026-09-11)

All four came from the owner driving ANT-10's surface on the imported patch board, and the first is
the one that matters.

### 1. `Etheta` drew a uniform pink hemisphere, and a hemisphere is not an error shape

`Etheta`/`Ephi` are COMPLEX cubes. With no transform `Trace.RectY` returns the LINEAR magnitude —
volts, peaking near 0.01 on a real patch — and the surface reads its values as **dB** against a peak
reference with a −25 dB floor. A span of 0…0.01 "dB" puts every direction on the outer radius in the
top colour: **a perfect hemisphere, which is what an isotropic radiator over a ground plane looks
like.** Nothing in the picture could have said otherwise, which is the whole reason it had to be a
refusal rather than a nicety.

`Trace.PatternValuesCanBeDb` decides it, and **the test is exact rather than a guess about
magnitudes**, which matters because the obvious heuristic ("these numbers are too small to be dB")
would have been a rule of thumb wearing a measurement's clothes:

- a dB transform, or one baked into an expression → dB, drawn;
- `Mag`/`Real`/`Imag`/`Phase`, **and `None` on a COMPLEX cube** (which `RectY` resolves to the
  magnitude) → provably not dB, **refused by name** with the flag that answers it;
- `None` on a REAL cube → left alone, because that is how an already-dB cube (`GainDbi`,
  `CoPolLudwig3Db`) is legitimately plotted.

**So a linear REAL cube — `U` with no transform — is still drawable and still wrong.** Named here
rather than guessed at: the fix for that case is a unit on the cube, which §8 above already records
as missing. The surface records `Trace.SurfaceComplexSource` before flattening its values to
`double`, because after that line the trace cannot tell the two kinds apart.

Applied to the polar cut as well, where the same category error draws a CIRCLE.

### 2. The refusal was drawn over the scene furniture

The ground disc, the axes and their letters were drawn whatever the trace resolved, so the sentence
landed on top of them, struck through by an axis arm. They are the SURFACE's frame of reference; with
no surface they are furniture around an empty scene, and they are now skipped.

### 3. A 3D plot could not be SELECTED

`PlotControl.OnPointerPressed`'s surface branch takes the left press for its rotate drag and marks it
handled, so it never reached `PlotContainerView` and the container's click-to-select never armed. The
note beside `_surfaceRotating` had reasoned that there is "no axis window here for the move/select
conflict of `Axes.LockedPanning` to be about" — **true about the axis window and wrong about the
container**, whose SELECT gesture is on that same press.

**Selection is not a drag**: it is decided by a press that does not move, so the two can share the
gesture. The press now selects through the container's own `RequestSelectOnly`/`RequestToggleSelect`
— the same commands the container calls, not a second selection path, which is what keeps Ctrl/Cmd
toggling identical to every other plot type — and then takes the rotate. Gated by a source scan in
`PlotPanLockDefaultTests`, that file's own house pattern for control wiring it cannot instantiate.

### 4. The colour ramp was clipped at the inspector's right edge

Eight controls in one row were wider than the inspector. Split on the owner's own suggestion, and the
two rows divide cleanly: the first answers *which way am I looking*, the second *what is in the
scene*.

### Reported and NOT reproduced: "cannot rotate in realtime due to poor FPS"

**Measured in a scratch harness** (Release, `SurfaceRenderer.Draw` on the default 1°×1° hemisphere,
91 × 360, 20 frames each, camera rotated between frames):

| detail | stride | facets | ms/frame | fps |
|---|---|---|---|---|
| `Quick` (pointer down) | 4 | 3,822 | 5.50 | 182 |
| `Full` (on release) | 1 | 61,920 | 54.84 | 18 |

and `Quick` is **not fill-rate bound** — at 1520 × 1120 it is 6.87 ms (146 fps) and at 2400 × 1800
it is 8.09 ms (124 fps), so a Retina canvas at any plausible container size stays well inside a
frame. Those are ANT-10 §6's own claimed numbers, reproduced. **The drag path is therefore not slow
in the renderer**, and the cause is somewhere this harness does not reach — `PlotDetail.Quick` not
arriving, or the compositor being starved by something else on the tab (this repository has a
recorded finding that one slow frame starves the whole window). Left open and reported rather than
guessed at.

---

## Antenna display feedback, round 2 (owner, 2026-09-11)

Six reports against the pattern display, and four of them landed below the firewall. Detail on the
two that are pure view-model/XAML is in `src/Ui/RESOLVED.md`; the efficiency cube's own change is in
`src/Engine/Mom/RESOLVED.md`.

### 1. A 3D pattern plot could not be picked up and moved

A 3D pattern plot could not be dragged anywhere: every press rotated it.

`PlotControl.OnPointerPressed` took **every** left press on a `Surface3D` plot as the start of a
rotate and set `e.Handled`. A handled press never reaches `PlotContainerView`, which is what moves a
plot — so there was no press anywhere on the plot that could move it, and no combination of
modifiers either. The rotate gesture was added in ANT-10 and the collision was never noticed because
nothing else on that plot type wants a press.

The fix is a hit test, `SurfaceRenderer.HitsPattern`, and the interesting part is that it had to be
**the renderer's own arithmetic** rather than a plausible rectangle: the scene square is what is left
of the canvas after the title, the caption block and the colour bar are taken out, and the caption
block's height depends on the trace LABEL (which depends on the alias resolver and on the
show-source preference). So `Draw`'s layout was extracted into `LayoutOf` and both callers read it;
a second copy would be a pointer that rotates a pattern it is not over, which is invisible until
somebody drags.

**The square, not the lobe silhouette.** The ground disc and the scene axes are the surface's frame
of reference and turning the object by them is what a reader expects, and a pattern with a deep null
has canvas inside its own outline that belongs to it.

**A plot that resolved no surface never rotates** — the owner's own second sentence, and it falls out
of `FirstSurface(plot) is null` rather than being a special case.

### 2. The Y-axis label toggled when the back-half checkbox moved

Ticking the back-half checkbox made the Y-axis label appear and disappear with it, and the report
asked whether that was intended.

No. `PlotLabelStrips.Labelled` filtered on `Trace.MirrorPatternAngle` directly — "a back branch is
one curve with its front half, so it does not name the axis twice" — so ticking the box DELETED that
trace's strip whatever the trace was. The intent was right and the test was wrong: the ordinary way
to build a cut is two traces pinned at φ and φ + 180°, whose labels DIFFER, and those are two
genuinely different slices the reader needs both of.

It now drops a back branch only when its label is **already on that axis**, which is the
one-curve-in-two-traces case the rule was written for and is the only case where anything is being
said twice. Stable under the checkbox in both directions.

**Deduping on the label alone was tried and reverted before it shipped** — `Add Trace` clones the
selected trace, so two ordinary traces of one quantity are extremely common, and giving them one
strip between them is a worse bug in a much commoner place. `DataDisplayMultiFileUiTests
.SwitchingTraceSource_RefreshesLabelStripsImmediately_AliasQualified` is what caught it.

### 3. The three sentences under every pattern plot are gone

All the text under a far-field plot — on both the polar cut and the 3D pattern — was reported as
distracting and asked to go, with the polar plot to carry its angle axis instead: θ or φ, whichever
it is swept in.

ANT-7 §4 put five statements there: normalised or absolute, the reference value, 0° at the top, that
a cut is a plane, and what the θ range means. **What it cost is worth recording rather than hiding**,
because §4 was not arbitrary: the reference sentence is the one thing on a normalised pattern that
says a 0 dB peak is 0 dB relative to itself. It is not lost —
`PolarPatternScale.ReferenceCaption()` still composes it, the rings still carry their own numbers,
and the unit is on the outer one, which is where a reader looks for a level anyway. The rest was
restating the label strip beside the plot (the cut, the port, the frequency) or the picture itself.

What replaces it is the one thing the picture could NOT say: **which angle the compass is**. A θ cut
and a φ cut are the same disc with the same rings and different meanings. A 3D surface gets nothing
at all — its angles are the scene's own drawn axes — but it keeps the trace IDENTITY line, which is
the label a surface has no strip for rather than a caption.

### 4. θ and φ, from one mapping

`AxisSymbols.Display` is the whole of it, and it lives here because BOTH halves read it: the trace
card's axis rows (`src/Ui`) and the pinned-axis tokens the Y-axis label and the marker readouts are
built from. Two copies would drift, and the entire point of a symbol is that the card and the axis
agree. **Display only** — a spec, a slice, a `.cdd` and a refusal all keep the ASCII name, which is
what a user types.

`cut` is deliberately NOT mapped to φ: it is a beamwidth cut's plane and putting two different axes
under one symbol on one card would be worse than the ASCII name.

### 5. "port=1" on a one-port antenna

Dropped when the axis has ONE value — the test is the axis LENGTH, not the value, because "port=2"
on a two-port run is the whole point of the token. Confined to `port`: a single-frequency sweep still
names its frequency, since WHICH frequency a pattern was taken at is the first thing a reader needs.

**Two traps, both hit while building it.** The suppression is an EMPTY token in the pinned-axis map
rather than a missing entry — `TraceLabeler` reads a missing entry as "the owner resolved nothing"
and falls back to the raw INDEX, so the first attempt printed `port=0`. And the skip has to happen
**before** the bracket is opened: `first` is what decides whether a closing paren is written, so a
`continue` after `sb.Append(first ? '(' : ',')` produced `farfield.GainDbi(` with nothing in it.

### 6. A percentage says so on the axis

`RadiationEfficiency` is published in percent now (see `src/Engine/Mom/RESOLVED.md`), and
`TraceLabeler.BuildCubeQuantity` appends ` (%)` to a cube whose unit is `%` and which is drawn
untransformed. It is in the LABELLER rather than in `RectYLabel` because that one label reaches the
rectangular Y axis, the polar label strip and the marker readouts, and a unit on one of the three and
not the others is the drift the labeller exists to prevent. A transform replaces the scale and
therefore the unit, so `dB10 (%)` is never written — which is also why the decibel form is its own
published cube rather than a transform of this one.

### 7. The angle label printed over the 180° bearing

With "Angles" on, the θ (deg) label under the plot was drawn on top of the 180° bearing.

Two things are drawn under a pattern plot and neither knew about the other. The bearings live in the
margin the **viewport** reserves for them (`PlotRenderer.ComplexAngleLabelMargin` shrinks the disc,
so "180" sits *below* `vpBottom`); the caption is placed from `vpBottom` too, with only its own line
height for an offset. Measured at the 420-point default box: the bearing baseline is 406.7 and the
caption was at 404.9 — the same place.

`AxesRenderer.PolarBearingDropPx` is the fix and it is `DrawPolarBearings`' own arithmetic for the
one bearing that matters, so the two cannot drift: `gap + 2·halfH` plus the glyph's descent. The
caption now starts below that. With "Angles" off it returns zero and nothing moves.

**The height reservation is the other half, and forgetting it would have traded an overprint for a
line off the bottom of the canvas.** `PlotCanvasGeometry.BottomLabelExtraLogical` mirrors the
renderer's layout and now mirrors this too — and while there, it gained the bearings' own margin in
its `natural` term, which it had never accounted for: with "Angles" on the disc is *smaller*, so
there is more room under it than the no-bearings formula assumed.

Gated by `AntennaFeedbackRound2Tests.TheAngleLabel_ClearsTheBearingRing_WhenAnglesAreOn`, which reads
the two baselines out of the real SVG the application's own writer produces — and which was verified
to fail (413.0 against 406.7) with the offset removed, rather than assumed to catch it. The
conditionality is asserted on `PolarBearingDropPx` directly and NOT by comparing the two pictures'
y values: with the bearings off the disc keeps the margin they would have taken, so the label sits
*lower* in absolute terms (436.1 against 431.1) while nothing at all has been added to it.

---

## A farfield.U plot could not be built from the Plot Inspector (2026-09-11)

One report, one root cause, and three things around it that made it hard to see.

### THE BUG: the spec box printed text the spec box refused

Two 3D plots in the reporter's own `.cdd`, the same expression on both, one `<invalid>`. The working
one was authored through the PICKER and carries a `CubeSlice`; the broken one carries only the
expression, copied from the other's spec box — and that text does not parse:

```
dB10(farfield.U[42, :, ~, 0])   →   "Port 0 is not a port of axis 'port' (it has 1)."
```

`SliceTokenParser` reads an integer on a `port` axis by matching the axis's own **values** — a port
NUMBER, never an index — and `Trace.BuildPickerExpression` was writing the **index**. So the card
displayed a spec that its own parser rejected. **On a one-port antenna that is every trace**, which
is why it took a second plot to surface: the picker path never reads the text it shows.

The `i`/`j` axes beside it were already right (`s.Index + 1`), which is what made this look
consistent at a glance. They can do the arithmetic because they are 1-based by construction and the
parser reverses it; a `port` axis carries whatever port numbers the run drove, so the VALUE is
resolved from the cube — `Trace.PinnedAxisSpecToken`, stamped by `TraceResolve` in the same walk that
stamps the display tokens, with `index + 1` as the fallback when nothing was resolved.

**The gate is the round trip, not the spelling**: `BuildPickerExpression` → `TryParse` → the same
slice back, which is the invariant that was silently false.

### Should farfield.U always be plotted as dB10?

**Not always dB10 — always dB, and which dB depends on the quantity.** That is exactly why a picker
is needed rather than a constant: `U` is a radiation intensity and its dB is 10·log₁₀,
`Etheta`/`Ephi` are FIELDS and theirs is 20·log₁₀, and `CoPolLudwig3Db`/`AxialRatioDb` are already in
dB and take none. One rule for the three is wrong twice, by a factor of two in dB, silently.

`TraceRowViewModel.DefaultPatternTransform` decides in that order: already-dB (by unit, or by this
repository's own `…Db`/`…Dbi` cube-naming, which is what carries the answer for a file written before
ANT-7 §8 published units), then field-vs-power by unit, then by `DataKind` — complex is a field, real
is an intensity. Exact for every cube that matters.

It applies on **every plot type**, not only a pattern plot — a follow-up asked for the dB default to
apply the first time `farfield.U` is picked on a trace card, wherever that card is. The **group**
decides, not the bare name: a cube called `U` outside `farfield` is not necessarily a radiation
intensity.

### The transform picker was missing on a pattern plot

There was no transform picker for `farfield.U` anywhere. The combo was `IsRectOrTablePlot`-gated, so
on the one plot type whose radius **must** be decibels
the only way to set a transform was to type it into the spec box — the box that was printing an
unparseable spec. It is shown on a pattern plot now, offering the three dB entries, plus `None` for
REAL data (which is how an already-dB cube is legitimately drawn) and nothing else: a magnitude or a
phase cannot be a radius on a dB scale.

### The legend stopped rendering when the Data Display zoomed out

Reported 2026-09-11. `barW` was gated on `baseSize >= 4f` — a rule about when TEXT is worth the ink,
applied to the whole colour bar — so a zoomed-out plot silently lost the one thing that says whether
a colour is the peak or the floor. The bar is drawn at every canvas size now and its numbers stop shrinking at
`MinLegendTextPx` rather than vanishing: small is legible once the user zooms back in, absent is a
picture whose meaning changed.

`Plot.SurfaceShowLegend` (default true, persisted, "Legend" on the Plot Inspector's 3D row) is a
setting because the bar is the one piece of chrome that costs the scene its width.

### The identity line moved from under the scene to the title

Asked for on 2026-09-11: remove the bottom caption, make its text the plot's DEFAULT title, and let
the user's own axes title override it. `SurfaceRenderer.TitleOf` — the user's title when
`CustomTitleOn`, the
trace's identity otherwise. Keyed on the FLAG rather than on the text being blank, so an empty custom
title is how the line is turned off; a blank falling back to the default would make that unreachable.

Nothing is drawn under a 3D pattern now, and `capH` is zero rather than a bare `2·lw` when the
caption block is empty, so the scene gets that space back.

---

## Antenna display feedback, round 3 (owner, 2026-09-11) — all four are the 3D plot

Two inert controls, one text box that should have been a list, and an empty plot that drew nothing
while three of its own checkboxes said it would. Gate: `tests/Ui.Tests/DataDisplay/AntennaFeedbackRound3Tests.cs`.

### 1. The line and marker properties were on a 3D trace card and did nothing

`SurfaceRenderer` reads no `LineWidth`, no `LineColor`, no `MarkerSize`, no marker shape and neither
colour from a trace — a surface is filled facets on the PLOT's colour ramp, which is the reason
ANT-10 gave the ramp a control of its own. So all six controls on the card were inert.

Inert is worse than absent: a user who sets the line colour and sees nothing change has been told the
plot ignores the choice only by the plot's silence. Both rows are now gated on
`TraceRowViewModel.ShowLineAndSymbol` (`!IsTablePlot && !IsSurfacePlot`) rather than on the
Table-only `IsNotTablePlot` they used to share. A source scan holds the premise — the renderer must
keep reading none of the six — because the gate would otherwise become wrong silently the day a
surface learns to draw an outline.

### 2. "Does phi/theta X / Fam / Fix make sense on a 3D plot?" — no, and it was measurable

It was not a matter of taste. `SurfaceResolve` opens BOTH angle axes whole whatever the slice
records, and pins every other axis at that axis's own slice index. So on a `Surface3D` plot:

- X / Fam / Fix on **θ or φ** changed the stored slice and redrew an identical surface. The test
  asserts this directly: `farfield.U[0, 2, :, 1]` and `farfield.U[0, :, :, 1]` produce grids equal
  sample for sample.
- X / Fam on **any other axis** were equally inert, since the surface pins it regardless.
- The **Fix picker** on a non-angle axis is the one control that does change the picture — it
  chooses the frequency, the port, the sweep point the pattern is drawn at.

So on a surface the three buttons are hidden and every other row keeps its picker. **The picker is
shown there whatever role the slice carries** — a trace carried over from a rect plot has its freq axis marked `KeepAsX`, and the
ordinary rule hides a picker on the X axis; that would have left a multi-frequency pattern with no
way to choose the frequency. `OnPinIndexChanged`'s `_isX || _isFamily` early return had to learn the
same exception, or the picker would have moved and flushed nothing.

**The two angle ROWS are off the card entirely** (owner, follow-up). With the buttons gone and no
picker, an angle row said only "this axis exists", which is height spent on nothing — a first pass
wrote "drawn whole" in the picker's place and that was one more thing to read, not one less. The rows
are still BUILT and kept in `AxisRoles`, hidden by `IsRowVisible`, for the same reason the one-value
`port` rule keeps its row: the slice write-back is assembled from these rows, and a row dropped from
the list is a dimension dropped from the slice the next time any other row moves.

The card asks `SurfaceResolve.TryFindAngleAxes` — the resolve's OWN finder — which axes the two are,
so the card cannot mark a different pair from the one the picture is drawn on.

A polar CUT keeps all three buttons and both rows: it draws one angle against a value, so which axis
is X and which is a family is exactly what they are for.

**And the default TITLE stopped naming them, in the same breath.** A surface authored from the picker
carries θ and φ pins from the cut it started as, and `TraceLabeler` reported every pinned axis — so a
pattern drawn across every direction was titled `farfield.U(5 GHz, θ=0 deg, φ=0 deg, port=1) dB10`.
That is not noise; it is a claim the picture contradicts. `BuildCubeQuantity` now skips a pin whose
axis is one of the two this trace's OWN `SurfaceGrid` opened whole — gated on the grid, so the same
slice on a polar cut beside it still names its plane. It is skipped BEFORE the bracket is opened, so
a label left with nothing else pinned carries no empty `()`: `farfield.U dB10`. Three slices that
draw one surface now produce one title, which is the check the test makes.

### 3. The radial unit: a combo box, and a row that wraps

The unit was a free `TextBox`, and a unit is not free text — it is printed around the plot as a claim
about what the numbers mean, so `dbi` or `dB/sr` typed in a hurry states something false rather than
failing. It is a `ComboBox` now over `PolarDbUnitOptions`: a first row meaning *the cube's own*
(stored as the empty string the plot already used), then `dB`, `dBi`, `dBd`, `dBsm`, `dB(W/sr)`,
`dB(V/m)`.

**The list is open at the bottom.** A `.cdd` and the CLI's own db-unit flag both carry a free string,
so a unit that is not one of the standard rows is appended rather than dropped — a closed list would
open blank on such a plot and rewrite the unit on the first click.

**The clipping was the PANEL, not the control.** The row was a horizontal `StackPanel`, which lays
its children out past its own edge without complaint, so the last control was simply cut in half at
whatever width the user had dragged the inspector to. It is a `WrapPanel`, and each label travels
with the control it names inside a small `StackPanel` so a group that drops to the next line drops
whole. The outer-ring spinner gained a `Ref` label for the same reason: an unlabelled spinner that
has wrapped onto its own line names nothing.

### 4. An empty 3D plot drew nothing, with Axes / Ground / Legend all on

`SurfaceRenderer.Draw` gated the ground disc and the scene axes on `grid is not null`, so a plot
placed on the Data Display with no trace yet was a blank rectangle — and there was nothing to say
which way the camera was pointing before any data arrived. (The colour bar was already unconditional,
from the round-2 legend fix.)

The gate is now `grid is not null || !refused`. The one case the furniture still stands down for is a
trace that REFUSED: its sentence is drawn in the middle of the scene, and an axis arm through the
middle of a sentence that must be read is how the round-2 report described it. Empty is the scene;
refused is text in the scene's place.

`HitsPattern` deliberately did NOT change — it still returns false with no grid, so an empty plot
drags from anywhere. That was an explicit round-2 request, and a plot a user has just placed is a
plot they are about to move.

**A trap the §4 gate walked into first.** It measured "was the scene drawn" by counting non-background
PIXELS, and on a refused plot most of those pixels are the refusal SENTENCE.
`SkiaFonts.TestOverrideTypeface` is a process-wide static that several tests in `Ui.Tests` set and
clear, so under a parallel full-suite run two renders inside one test can legitimately use two
different typefaces — and the pixel counts then differ for a reason that has nothing to do with the
scene. It passed filtered and failed in the full run. The gate counts `<path>` elements in the vector
form of the same picture instead: the disc and each axis arm are paths, every sentence and legend
number is a `<text>`, and the count is immune to which font is installed.

---

## Antenna display feedback, round 4 (owner, 2026-09-11) — the 3D plot's picker, and the widths

### The unit row is a dash, and the four controls shrank

`"from the data"` was the first row of the unit combo, and a combo is sized by its **widest** row —
so the longest sentence in the list set the width of a control that normally shows `dBi`. It is `—`
now, the conventional "nothing here" mark, with the sentence in the tooltip where it costs nothing.

Ref, Floor and Rings went from 72/68/58 px to 42, and the unit combo from a `MinWidth` of 86 to a
fixed 86. 42 rather than the literal three characters asked for: Ref and Floor both reach **-200**,
four characters, and a control that clips a value its own spinner produces is a worse trade than the
few pixels. The unit combo is FIXED rather than a minimum because the list is open at the bottom — a
longer unit arriving from a file would otherwise widen the whole row.

### A 3D plot offered quantities it could not draw

A far-field run publishes 22 quantities and **7 of them are functions of direction** — the two field
components, the radiation intensity, the Ludwig-3 co/cross pair, the polarization pair. The other 15
are per-frequency and per-port: TRP, peak EIRP, the efficiencies, the beamwidths, the directivities.
All 22 were offered on a 3D plot, and picking one of the 15 produced a refusal after the fact.

They are **greyed with a reason** now, never dropped — the standing rule here, and the one the
round-1 report proved the value of: a row that vanishes cannot be told apart from a quantity the run
never published, and that is exactly the conclusion a reader drew last time.

`SurfaceResolve.DisabledReasonOn(plotType, cube)` is the one rule, and it is the RESOLVE's own
`TryFindAngleAxes` underneath — not a second opinion beside it, and not a hand-maintained list of
names, which would have missed the Ludwig-3 pair (they are drawable, and a surface of them is exactly
what this plot is for). Three callers:

- the cube items in `TraceRowViewModel.RebuildSignals`, and the N² network-parameter port-pair rows
  beside them (an S/Z/Y element is a function of frequency, never of direction);
- `TraceDataItem`'s derived-metric constructor — asked FIRST there, because it is the one answer that
  does not depend on which kind of derived metric it is;
- `WspMetrics.DisabledReasonOn`, for the same reason: not one probe quantity is a function of
  direction.

Passing a null cube means "there is no cube to test, and the answer is no", which is what the second
and third callers do.

### "+ Trace" on an empty 3D plot seeded something that could not be drawn

Clicking it produced no picture: a far-field `.npy` carries an **S network** alongside its pattern
cubes, so `AddTrace` took the S branch and seeded `S(1,1)` — a function of frequency, with no surface
in it. The user pressed a button and the plot stayed empty but for a refusal.

The 3D branch is asked **before** the S-network one now, and the cube it takes is the first that
passes `SurfaceResolve.TryFindAngleAxes` — the same test the resolve and the picker's greying use.
Declaration order rather than a name: for a far-field run that is `Etheta`, which is what was asked
for, and hard-coding it would have been a fourth opinion about which quantities are directional and
would seed nothing for a run publishing a pattern under any other name.

The seed slice is the surface's own (`BuildSurfaceSeedSlice`): both angle axes open, everything else
pinned. The resolve opens them regardless — this is about what the trace SAYS, since the ordinary
seed would have written `farfield.Etheta[:, 0, 0, 1]` into the spec box of a plot drawn across every
direction. It comes out as `dB20(farfield.Etheta[0, ~, :, 1])`, which round-trips through the spec
parser (`~` is the family token).

A source with no directional cube falls back to the ordinary seed, so it still gets a trace whose
refusal says why — a button that does nothing is the defect being fixed, and an inert one would be
the same defect wearing a different hat.

### The 3D title said nothing about which frequency it was taken at

Reported straight after the θ/φ fix above, and it is the SAME rule seen from the other side. The
picker's own default slice makes `freq` the **X axis**; a surface ignores that and pins it. So the
label, which reported every axis the slice called `PinToIndex`, had nothing to report — and which
frequency a pattern was taken at is the first thing a reader of a swept run needs.

Both directions of the difference now come from one predicate, `SurfaceResolve.PinsAxis(trace,
slice)`: **what the PICTURE pins**, which on a trace that resolved a surface is every axis that is
not one of its two angles, whatever role the slice recorded, and off a surface is the role unchanged.
`TraceLabeler.BuildCubeQuantity` and `TraceResolve.ApplyPinnedAxisDisplay` both ask it, so the
token's existence and the token's text cannot disagree.

The test pins the invariant rather than the wording: one picture, one title — setting `freq` to
`KeepAsX`, `PinToIndex` and `FamilyIterate` in turn must produce the same three labels, because the
surface drawn is the same in all three. A polar CUT is the other side: there the role IS what is
drawn, so a `freq` axis kept as X is the sweep and correctly names no single frequency.

## Antenna display feedback, round 5 (owner, 2026-09-11) — the marker on the right half of a polar cut read NaN

**The report.** On a whole-plane pattern cut, marker m3's info box read `NaN` whenever the marker
was on the RIGHT of the disc; on the left it read a number.

**A point's position in `Points` is not its position in the cube, and on a whole-plane cut it is off
by a whole branch.** `BuildCubePath` draws the φ + 180° half FIRST — outwards-in, at negative angles
— and then the trace's own, so a cut of *n* samples produces 2*n* points running −θmax → 0 → +θmax.
`CubeMarkerIndex` answers with a position in that list, and every readout then used it as an index
into `_cubeXValues` / `_cubeComplexValues` / `_cubeRealValues`, which are *n* long. Past broadside
the index was off the end: `FormatCubeCellForMarker` returned `"NaN"` and the angle row clamped to
the last sample, which is why the readout said `theta=90 deg` wherever the marker actually was.

**The half that "worked" was wrong too, and silently.** Angles are 0° at the top increasing
clockwise (`PolarPatternAngle.Point`), so the back branch is the LEFT half and its points are at
list positions 0…n−1 — indices that exist. A marker there read the FRONT branch's value at a
POSITIVE angle while standing on the back one. On the reported file's own data that is a 3.5 dB
error at θ = 8° reported under the wrong bearing. **On a symmetric pattern it is exactly zero
error**, which is why it survived: `PatternFixture`'s straight line reads the same number either
way, so the gate test builds a deliberately lopsided `farfield.U` instead — what is being asserted
is *which array a readout reaches into*, and a symmetric antenna cannot show that.

**The fix is a map, not arithmetic.** `Trace._pointSample` records, per entry of `Points`, which
cube sample drew it, with a back-branch sample stored as its bitwise complement. Arithmetic would
not have done: `PatternPoint` returns null for a non-finite value and the rectangular path skips one
too, so a dropped sample shifts every later point by one — a second, rarer version of the same bug
that was already latent on ordinary Rect cube traces. `CubeMarkerSample` is what every readout now
asks; it falls back to the raw index when no map was built, which is every non-cube path.

Then the value comes from the branch the marker is on (`BranchValues`, threaded through
`FormatCubeCell`, `FormatCubeCellForMarker` and `CubeScalarAt`, so the multi-marker and delta rows
read the same side of broadside), and the angle row is **signed**: a back-branch sample reads
`theta=-8 deg`. Broadside is spelled `0`, never `-0` — both halves draw a point there and they are
the same direction, so negating it would make which of the two the marker landed on visible.

Verified against the reporter's own run rather than only against a fixture: at θ = 8° the info box
now says `-45.12` and `numpy` says `10·log10(U[42, 8, 0, 0]) = -45.117`; the back branch says
`-41.6` against `U[42, 8, 180, 0] = -41.596`; broadside agrees to the last digit on both halves.
The `8.56 GHz` in that readout is also right — the trace pins freq index 42 — and the plot's
"1.74 GHz" is a custom title the author typed and then switched off.

## Monte Carlo statistics in the Data Display (brief-yield-8), 2026-10-08

Bars/step draw style, the trace card's Statistics menu, spec lines, the normal fit, the statistics table and
`plot` parity. Design: `docs/design/yield.md` §12. Findings worth keeping:

- **A `.yield.npy` did not say what its goals' limits were**, only each trial's pass, margin and worst value — so a
  headless `plot` could not have drawn a spec line at all. Each scored goal's own `goal …` line is now the label of
  `yield.goal:<g>:spec` (`TuningDirectiveText.GoalLine`/`ReadGoalLine`), and `SpecLineResolve` reads the goals from
  the RESULT, which is what makes the window's picture and the CLI's the same picture.
- **The trace↔goal link is the "Add as goal…" translation read in reverse**, not a second matcher:
  `TraceGoalReader.GoalExpressionOf` translates the trace, `TraceToGoal.SameQuantity` compares after `Canonical`.
  The canonical form has to drop the KEPT axes of a slice — a trial family reads `dB(SP1.S[:, :, 2, 1])` where the
  goal reads `dB(SP1.S(2,1))`, and the extra leading `:` is the trial axis, not a different quantity.
- **Φ⁻¹ moved DOWN into `src/Core`** (`NormalDistribution`) because `normq` lives in the expression engine, which may
  not reference `src/Engine`; `Engine.Statistics.SpecialFunctions` forwards to it rather than keeping a second copy.
- **A yield sensitivity's trials-per-bin series is `histogram(stat + 0*pass, n)`, not `histogram(stat, n)`.**
  `yield_sens` bins only the trials whose pass is present, so its bin edges come from THAT extent; `+ 0*pass` turns a
  trial with no pass into a NaN the histogram skips identically, and the two series share their bins exactly
  (`YieldSensitivityTests` asserts the widths match).
- **`TracePropertiesConfig` has no opacity field**, so the companion series' lighter look cannot be a property: it is
  DERIVED from the series' persisted origin (an empty `StatisticsOrigin` = a series the menu added), and therefore
  survives a save, a paste and a CLI-written `.cdd` alike.
- **Dashes are segments again** (`StatisticsRenderer.Dashed`), for `DrawWspMarginReferenceLines`' reason: Skia's SVG
  device drops `SKPathEffect.CreateDash` on a stroke, and the spec lines are in the SVG byte-identity gate.
- **Found while gating, not caused here:** `CliStructuredOutputTests.DiagnosticIds_AreTheCommittedSet…` was already
  red at HEAD — YA-6 added `cli.yield.corner-flag`, `cli.yield.generate-names-taken` and
  `cli.yield.generate-write-needs-schematic` without registering them. Registered alongside this phase's `plot.*` ids.

## Monte Carlo trials in the Data Display (brief-yield-9), 2026-10-08

Pass/fail families, the nominal, envelopes, scatters, the contribution Pareto and linked trial selection. Design:
`docs/design/yield.md` §13. Findings worth keeping:

- **A min–max envelope is `pctl_over(op, 0)`/`pctl_over(op, 100)`, never `min_over`/`max_over`.** Those two propagate
  a NaN on purpose (a bad grid point in a band must not be hidden), and a trial that did not evaluate is a NaN at
  EVERY X — one such trial blanked the whole band. The percentiles skip it, as every statistic over trials does.
- **A did-not-evaluate trial is read from `trials.status`, not from `pass`.** Under `nonconverged=fail` its pass is 0,
  so colouring by pass alone drew a curve that was never computed, in the fail colour. Status ≠ 0 wins.
- **`Trace.MaxFamilyCurves` (101) silently hid most trials.** A 500-trial family drew trials 1–101 while its legend
  (counted over the whole axis) said 29 fails — the fails past 101 were simply never drawn. A family over `trial`
  now takes `MaxTrialFamilyCurves` (2,000); every other family keeps 101.
- **A versus trace forgets its own sample axis.** `SetCubeData` is handed the X spec as the X axis, so after resolve a
  scatter no longer knew its points were trials. `Trace.SampleAxis` records the Y side's axis before the swap
  (expression and single-cube paths both), and the point→trial map reads it through `SampleIndexOf`.
- **YA-8's `HistogramPlotParityTests` was order-dependent.** It compared raw SVG bytes, but Skia's SVG device numbers
  `clipPath` ids from a counter in the PROCESS (the trap `RailZMapTests.WithoutSkiaIds` already records), so it passed
  alone and failed whenever another SVG render ran first in the same test process — which `TrialPlotParityTests` now
  does. Both mask `cl_<hex>` and compare everything else verbatim.
- **Each Data Display has a library of its own**, so the trial selection — a SOURCE's, shown in every display —
  lives above them in `TrialSelection.Shared` (src/Ui), held with weak listeners: an inspector has no dispose path,
  and a process-wide strong list would keep every closed display alive.
- **Contributions from a file go through the run's own ranking.** `ResultContributions.Of` rebuilds `TrialRecord`s
  from the result's `z:` cubes, worst values, measures and status and calls `StatisticalContributions.Of`, rather
  than re-implementing the regression grouping (mismatch streams per instance) a second time.

## Unwrapped phase: the "Unwrap°" transform and unwrap() (GitHub discussion 27, 2026-10-30)

A wrapped phase hides the slope a delay or an electrical length is read from. Two halves, ONE implementation
(`RfCore.Data.PhaseUnwrap`), so a goal written as `unwrap(…)` and the curve on the card cannot disagree:

- **`unwrap(x [, "axis"])`** in the expression engine, an axis function (`Evaluator.AxisFunctions`) so a trace
  expression evaluates it once over whole cubes. A complex operand gives its phase in degrees; a real one is read as
  degrees already, as `phase()` returns them. The axis defaults to `freq`, then a rank-1 cube's only axis — never to
  `trial`, which is not a sequence a phase runs along. Every other axis is kept and unwrapped line by line. A NaN is
  stepped over (the next present sample compares with the last present one); a step of exactly half a turn is left
  as it is. **`MidpointRounding.ToZero` is NOT "ties toward zero" — it truncates every value**, which unwrapped
  nothing at all; the rule is written out as `sign·ceil(|t| − 0.5)`.
- **`CubeTransform.PhaseUnwrapped`**, shown as **Unwrap°** (a longer label clips in the fixed-width combo) and spelled
  `unwrap(…)` in the spec box, so the text is the expression language's own. Appended LAST to the enum — `.cdd`
  spells members by name and the menu order is `Trace.TransformMenuOrder`, which puts it beside Phase°.

**Where it is applied, and why there.** Every downstream site — the curve, a marker, a table cell, a family curve —
reads one sample at a time, and unwrapping needs the whole curve. So `TraceResolve.Unwrap` turns the values into a
real series in degrees at the four places cube data enters a trace (single slice, family, versus, and a complex
expression result), and every per-sample switch passes an unknown transform's real value through unchanged. Two
consequences that had to be carried explicitly:

- **The trace still has to know the data was complex.** `CubeDataIsComplex` drives the transform list's enabled
  entries and the plot-type remap (Rect → Smith must return to None); `SetCubeData`/`SetFamilyData` take
  `unwrappedFromComplex` and the trace keeps it beside the data it describes.
- **A complex expression result is passed NOT baked** when unwrapped, or `TransformIsInert` would grey the combo and
  `SyncTransformItem` would pin it to None — taking away the control that chose it.

**Touchstone (network) traces key it out.** Their markers read `DataPoint` one frequency at a time, so the curve
would be unwrapped while the marker read-out stayed wrapped. Supporting them means unwrapping in the network path's
own point builder and its `DataPoint`/table readers together.

**Two places assumed a transform's name is its enum name lower-cased**, which `PhaseUnwrapped` is not:
`CubeTraceSpecParser`'s bare-name path rebuilt `phaseunwrapped(…)` and failed to parse (it now uses
`Trace.TransformFunctionName`), and `circuitrf plot`'s axis-function check routed `unwrap(S[:, 2, 1])` to the
expression path before the card's own parser could read it as a transform (it now asks `CubeTraceSpecParser` first).
"Add as goal…" maps it to `unwrap(…)` with an equality goal, as Phase° maps to `phase(…)`.

Gates: `Core.Tests` `UnwrapTests`, `Ui.Tests` `PhaseUnwrappedTransformTests` and the `TraceToGoalTests` row.

## A trial family's members drawn from one picture while the page pans (2026-11-02)

A yield display with two trial plots (500 trials × 151 points each) panned at a low frame rate, and the same display
with only its histograms on screen did not. Panning the page redraws every plot on it each frame, unchanged, and the
members are ~1,000 translucent anti-aliased strokes. Measured in a scratch harness on a CPU raster surface at retina
size: **59 ms per plot to stroke the members, 0.16 ms to blit them as an image.**

`TrialLayerCache` (one per `PlotControl`, passed through `PlotRenderer.Draw`'s `trialCache`) keeps the members as an
image in DEVICE pixels, keyed by everything their pixels depend on relative to the image's origin (the curves by
reference, the member order and colours, width, transform, the canvas's scale and sub-pixel offset) and NOT the
whole-pixel translation a pan changes. **First sight draws directly**: a pan of the plot's own axes changes the members
every frame, and building a picture it never reuses would cost 59 ms a frame on top. The picture is made when the same
members are asked for again. Only the members are cached; band, nominal and selection still draw over them in plan
order. Opt-in per call because the same renderer writes SVG and PDF, and raster images only, whose memory may be freed
on any thread. Gate: `TrialLayerCacheTests`.

## A Smith-chart topography fill ended on a staircase of grid cells (2026-11-24)

On a measured `.cst` (loads out to |Γ| ≈ 0.78) the P-3dB Pout topography had a jagged rim. The fill grid
(`LoadpullSurface.Resample` over [−1, 1]², 80 points) masks everything beyond the outermost load's |Γ| × 1.02 to NaN, and
`ContourRenderer.BuildGeqRegionPath` skips any cell with a NaN corner — so the fill stopped on whole 0.025-wide cells.
The renderer's circular clip was the UNIT disk, which only trims a footprint that reaches |Γ| = 1. Now the fill grid is
resampled with `toFootprintEdge`: values run one cell diagonal past the footprint, the grid carries that footprint as
`SurfaceGrid.ClipRadius`, and `DrawTopoMapFill` clips to it (antialiased), so the colour goes right up to a smooth edge.
The iso-line grid keeps the old mask, so no line is drawn in the extra ring. Gate:
`LpwWaveLoadpullTests.AFillGrid_IsWholeUnderItsFootprintCircle_SoTheFillReachesTheClippedEdge`.

## Loadpull at a marker anywhere on the Γ plane (brief-ddl-3, 2026-11-24)

**Cost of a synthesised drive-up, measured once (scratch harness, Release, analytic loadpull, 36 drive steps, 3 dB
compression).** The first `GetPowerSweep` at a frequency builds three RBF stacks (the sweep key, X and Y, 32 back-off
slices each); every later read at a new Γ only evaluates them:

| loads | first read (builds the stacks) | each later read |
|---|---|---|
| 7×7 (49) | 7.3 ms | 0.043 ms |
| 15×15 (225) | 63.6 ms | 0.132 ms |

So a consumer follows a drag frame by frame once its stacks exist, and the only frame worth deferring is the first.
That is why the rule is "updates on release until the stacks for this consumer are cached"
(`LoadpullSurface.HasPowerSweepStacks`) rather than a timer, and why the surface is cached per (DataSet, group)
(`LoadpullLinks.Surface`, a weak table on the DataSet so a re-run's new DataSet gets a new surface). No timing test.

**`GetPowerSweep`'s low-power clamp was only meaningful for one X.** It compared the first synthesised X with the
sweep key's floor — an available-input-power level in dBm — and replaced it when higher. With X = PavlDbm that guards
against extrapolation noise; with X = Pout (about the gain above the drive) it always fired and pulled the first
point down to the drive floor, a spike back at the low-power end of every Pout-axis curve. It now applies only when
X is the sweep key. Gate: `tests/RfCore.Tests/LoadpullOffGridTests.cs`.

## More link sources and consumers (brief-ddl-4, 2026-11-24)

**HB drive sweep: the measurements and the voltages share one axis.** The shipped `Harmonic Balance/PowerAmplifier`
example's `hb` run (its `HB1_sweep_Pin` sweep, 31 points) writes `V[Pin, node, harmonic]`, `I[Pin, branch,
harmonic]` and every measurement (`Pout_dBm[Pin]`, `PAE[Pin]`, …) on an axis named `Pin` with the same 31 values
(0…30) and the same empty unit. So a marker on Pout against Pin drives `V[@m1, node, :]` by index — rule 1 — and no
writer change was needed. The unit is empty because the swept variable carries none, so a value match (rule 2)
would refuse a different file whose axis is not also named `Pin`; within one run it never comes to that. Gate:
`LinkedSourcesTests.Gate5_…`, which runs the example through the CLI and asserts the axis identity first.

**A versus marker was keyed by X alone.** `MarkersResolve2D` was true only on Smith/Polar and point clouds, so a Rect
versus trace stored a marker as (X, 0) and read it back as the first sample at that X. On a bias plane drawn as
`Idp[point]` against `vds[point]`, every point at one Vds shares an X, and the marker could only ever sit on the
first. Versus markers now resolve in two dimensions; a file saved before keeps its reading through
`Trace.AdoptLegacyVersusMarkers`, which applies the old X-only rule once on load.

**A hand-written `.cdd` drops an unbound link name.** `AxisSliceConfig.ToSlice` keeps `LinkName` only beside a
`Link` id, so a file with `"LinkName": "selected"` and no `Link` loads unlinked. A saved `@selected` pin carries
`"Link": "selected"` (bound by `LinkCommit`), which is what to write by hand.


## A marker's Δ to a reference marker is held by NAME (discussion #52, 2026-12-05)

**By name, not by id, because the name is what the user picked and what the readout prints.** `Marker.DeltaTo`
names another marker on the same plot; `Plot.ResolveMarker` finds it on every readout and hands it over as the
transient `Marker.DeltaReference`, so the info box, the marker table and every other reader of a resolved marker
get the same rows from `Trace.AddReferenceDeltaLines`. The cost of a name is that it can stop naming anything:
deleting the reference leaves `DeltaTo` as it was and the rows simply stop, which is what makes undoing the delete
bring them back with nothing to repair. A marker later given that name becomes the reference again.

**A rename follows, a letter at a time, without passing to another marker.** The name box applies per
keystroke, so typing `m2` → `m22` over a plot that has an `m2` passes through a name another marker owns. The
editor therefore takes the markers reading their Δ from this one ONCE, when it opens, and renames their
reference with every keystroke — a set fixed at open cannot pick up a marker that only shared the name for a
moment. A paste renames a clashing reference with the marker it names (`PasteFromConfigAsync`). The reference
is resolved with its own `DeltaTo` cleared, so two markers naming each other read one Δ each and never recurse.
Gate: `DataDisplayExtrasTests.RenamingTheReference_TakesTheDeltaAlong_DeletingIt_TurnsTheDeltaOff`.

**The plot type travels with the reference.** A network trace never records the plot it is drawn on (only the cube
and family paths set `_lastPlotType`), so on a Smith chart it still says Rect, and the Δ read the plotted scalar of a
complex trace: NaN. `Marker.DeltaReference` carries the plot's own `PlotType` from `Plot.ResolveDeltaReference`
instead. Gate: `DataDisplayExtrasTests.DeltaToReference_OnSmith_ReadsTheComplexDifference_AndTheMagnitudeAndAngleDifferences`.

## A reduction typed as a Table trace was refused as "one number, not a curve" (discussion #52, 2026-12-05)

`max_over(dB(SP1.S(2,1)))`, `value_at(…)` and every other axis function that reduces all the axes it reads go
through `TraceExpression.TryEvaluateWhole`, which refused any non-cube result on every plot type — a Table
included, though one number is exactly a Table cell and a rank-0 cube already showed as one. On a Table the one
number now comes back with no X, and `TraceResolve` hands it to `Trace.SetScalarCubeData`, the scalar-cube path,
so it is the same one-column cell with the same `vs` refusal. Rect, Smith and Polar keep the refusal.
Gate: `DataDisplayExtrasTests.Reductions_AsTableTraces_OnATouchstoneFile_EqualTheFile`.

## A typed `@m1` on a simulated load-pull's load axis was refused (2026-12-08)

`SliceTokenParser.IsLinkableAxis` treats an axis whose every entry carries a label as a CATEGORY axis (nodes,
branches) and refuses a link on it. The loadpull engine labels `gridPoint` with each load's impedance and
`pinStep` with each drive's power, so on a real run `Gt_dB[@m1, :]` was refused with "names its entries", the
link toggle on the gridPoint row was hidden, and Link plots ▸ skipped the trace. The off-grid gates never saw it:
their fixture built `gridPoint` with no labels. Those labels describe a point, as `freq`'s do, so `gridPoint` and
`pinStep` join the spectral axes as linkable, and the fixture now labels both axes the way the engine does.
Gate: `LoadpullOffGridLinkTests.TypedLink_OnLabelledLoadAxis_IsAccepted` plus every off-grid gate on labelled axes.

A trace whose commit had failed under this refusal was saved with no `CubeName`; `LoadpullLinks.SameLoadpull`
needs it, so such a file resolves the link only after the spec is committed again.

**On a rectangular impedance contour the marker's Z row no longer names the reference.** The coordinate there is
the impedance, so "(50 Ω)" added nothing. Only the default Port reference is dropped (`ImpedanceRow`'s
`coordinateIsImpedance`); a Chart, Value or other-port reference is still named, and a Γ-plane contour keeps it.

## A marker on an impedance plot was read back as a Γ (2026-12-08)

`LinkPosition` carried only Γ, so every place that echoed a followed marker — the trace card's link reading, a
synthesised drive-up's label (`interpolated, Γ 0.39∠44°`, which is also the Y-axis title and every downstream marker
box's row) and a display variable — printed Γ even for a marker on a RECTANGULAR contour, where the user placed it
by impedance. `LinkPosition.ImpedancePlane` (set from `!cd.GammaPlane` in `LoadpullLinks.PositionOf`) now records
the plane and `LinkPosition.Describe()` is the one spelling: `Z 71.95+j45.03 Ω` there, `Γ …` on a Smith/Polar.

**A contour marker did not count as fitting a load axis.** `LinkCatalog.For` judged a source by
`LinkMatch.Match`, a match by value along the axis, and a loadpull's `gridPoint` holds impedance labels, so a
marker that `LoadpullLinks.Read` resolves without trouble was listed as a misfit. `LoadpullLinks.Fits` (same
loadpull, `gridPoint`) is now part of the test, which is what lets the card's link toggle pick it on one click.

**Marker pickers no longer name a plot by its generated "Rect 1".** No plot shows that name. `LinkCatalog.MarkerWhere`
is the trace the marker is on, after the plot's title only when the user set one; the trace card's picker and a
table's marker picker share it. The marker's own *Link plots ▸* menu still lists TARGET plots by `PlotName`.
