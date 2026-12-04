# S-Parameter Viewer

A quick look at one Touchstone file: what the file states about itself, its reflections on a Smith
chart, its transmissions on a polar chart, and every chosen term as magnitude in dB and as phase
against frequency. Companion of the user page `docs/user/src/reference/sparameter-viewer.md` and of
`cli.md` §33 (`circuitrf snp`).

## What it is, and what it is not

It answers *is this the file I think it is, and does it look right* — the check made before a file is
trusted as a model, a measurement or a reference. It is a viewer. It edits nothing, it saves no document
of its own, and it measures nothing about the network: passivity, reciprocity and causality stay where
they already live, in `TouchstoneHealth` and `circuitrf check`. The one thing it adds on request is the
file's rational fit — the model a transient run steps in the file's place — and that fit's own
passivity, which is a property of the MODEL, not of the data ("The rational fit", below).

The four pictures are a Smith chart of the reflections, a polar chart of the transmissions, and
magnitude and phase of every chosen term. The polar chart draws Sxy and Syx only. Polar and phase
are off until their toolbar buttons are clicked.

## A window, not a document

The owner asked for the shape the Match Designer and the Signal Designer have: a window of its own,
opened from **Tools**, not a docked document. It needs no workspace. Several may be open; a second
request for a file already on show brings that window forward rather than opening another, because two
viewers of one file would be the same picture twice.

There is no file type. **Save as Data Display** writes an ordinary `.cdd` — the plots as they stand,
editable afterwards in the Data Display — and that is the whole of the persistence. The same bytes are
what `circuitrf snp -o x.cdd` writes, because both call `SParameterViewerPreset.Build`.

## Where it opens from

- **Tools ▸ S-Parameter Viewer**, empty, with a file picker. Both menu surfaces, as every Tools entry is.
- A Touchstone file in the Workspace, bookmarked or loose inside the folder: **Open in S-Parameter
  Viewer** on its menu, and a double-click. The double-click opens on the mouse-up, the rule a `.crail`
  already follows, because a window shown from inside the press comes up behind the workspace.
- A placed **S1P / S2P / S3P / S4P / SnP**. All five are `SymbolKind.Snp`, so the panel's file row
  covers them: **Browse…**, then two square glyph buttons — **Show** (a folder, reveal in the file
  manager) and **Preview** (an eye). Preview enables once
  the `File` parameter resolves — through `SnpPathPolicy` — to a file that is there, and opens this
  viewer. It is a button of its own: Show already had a job, and taking it over removed the reveal.
- A Touchstone row of a Data Display's dataset list, the same **View**.

## The split

The window owns no reading, no rule and no plot, and the verb owns none either. Four pieces, each the
only one of its kind:

| | Lives | Does |
|---|---|---|
| `TouchstoneFacts` | `src/RfCore/Data` | What the file states, and its structural defects as `Diagnostic`s |
| `TouchstoneSource` | `src/Render/DataDisplay` | One file read once, as the `IPlotDataSources` the plots resolve against |
| `SParameterViewerPreset` | `src/Render/DataDisplay` | The four plot configs, and the file pane's wording, the fit's lines included |
| `RationalFileFit` | `src/Engine` | The file's rational fit as numbers, and as a SPICE subcircuit |
| the window | `src/Ui/SParameters`, `src/Ui/Views/SParameters` | Hosts the plots and offers the choices |

`circuitrf check`'s structural findings — a name that contradicts the data, a frequency axis that is
not sorted, a reference no renormalisation can use — are `TouchstoneFacts.Findings`' rules. The
sentences stay `check`'s own diagnostics, so its report is unchanged; the decision of what counts is
shared, which is the point.

## The file's own axis

The frequency axis is pinned to exactly the file's lowest and highest point, in the engineering unit
that span reads in — a file whose option line says Hz over a 1 to 5 GHz sweep still reads in GHz,
because the option line's unit is what the file was *written* in and the axis is what it *spans*. A
log-spaced file gets a log axis. Every trace is a network trace, so it draws the file's own samples
and nothing between them.

The left pane is titled **File information**. It says whether a sample sits at 0 Hz — Yes, or No with
a yellow warning, which the status bar repeats — and, when the file has any, how many comment lines
it carries. The path under the file name opens that file in the system file manager. A Smith hover
names the term at that frequency, then Γ in rectangular form and as a magnitude and angle, then
`Z=…`, ending in Ω.

A grid is called uniform or logarithmic within a part in 10³ of its step, with a floor at the
precision a frequency is printed to. `TouchstoneHealth`'s own tolerance is 10⁻⁶ and answers a
different question — whether the samples ARE equally spaced, which its transform needs. A sweep
written to six digits is still the sweep it was taken as, and calling it irregular would be a wrong
statement about the file.

## What is drawn

The Smith chart carries the reflections. Both rectangular plots carry every ticked term, magnitude in
dB and phase over ±180°. A term's colour is its place in the selection, so it is the same colour on
every plot and the terms on show take the palette's first colours. Past six terms a rectangular plot
draws no legend: sixteen entries cover the curves they name, and the tick boxes carry the colours.

The window opens on the Smith chart and magnitude. Polar and phase are off until clicked. Every
toolbar button can be off, and then the pane is empty. One plot fills the pane. Smith and polar
sit side by side. Magnitude and phase stack, magnitude on top. Two of different shapes stack, the
round chart on top. All four are Smith
and polar across the top, magnitude and phase across the bottom. The polar chart draws transmissions
only.
Strokes, grid lines and axis figures are held at one weight, so a plot that fills the pane is not
drawn with a heavier pen than one sharing it. The window draws no title above a plot and lists the
trace names beside it, up to the same six; the saved `.cdd` and `circuitrf snp` keep the preset's
titles, the rectangular plots' in-plot legend and the round charts' name strips. A Smith chart
in a Data Display is given a canvas taller than the disc, for the title and the rows under it. The
window's row cannot grow, so the hosted chart drops both — a disc pushed down to make room for a
title paints past the row, over the window and over the plots below.

Up to four ports the viewer opens on every term. Above that — an `.s16p` has 256 — it opens on the
reflections and each forward neighbour S(i+1, i) of the first eight ports, and the rest are a tick
away. A file can have hundreds of ports, and 2N − 1 curves of all of them is not a picture. **All**
asks before it draws more than 64 terms (`AllWithoutAskingUpTo`, eight ports' worth): every term of a
200-port file is 40,000 curves on each plot, and the window is held until they are drawn.

**The term list virtualises.** Hundreds of ports are tens of thousands of terms, so the list is cut
into lines of one matrix row each (`TermLines`) and hosted in a `ListBox`, the one control whose own
template puts a `VirtualizingStackPanel` inside its own `ScrollViewer`. An `ItemsControl` given that
panel and a scrolling template still realised every line: a 200-port file built 40,000 tick boxes and
took most of a minute to open. Now it builds what is in view.

## The saved display's page

`SParameterViewerPreset.Compose` lays the `.cdd` out as the window lays out all four plots: Smith and
polar across the top, magnitude and phase across the bottom. A round chart in a Data Display draws past
its own rectangle — the title above it, the frequency rows below and the trace-name strips to the left
of the disc — so the page is placed from those extents, measured by `PlotCanvasGeometry` (the
functions the Data Display and `circuitrf render` place them by), not from the disc. The two charts
share one frequency range, so each says it in one custom X label rather than a row per term. They name
their terms in strips, one per term up to six; past six, one strip lists the first four and the count,
because a strip per term runs off the page. The window turns both custom labels off again: its row
cannot grow, and its names sit beside the plot.

**A Y- or Z-parameter file is converted to S before it is plotted.** A network trace reads its
source's matrices as S whatever the option line said, so handing it the file as read would draw
admittances on a Smith chart and call them reflections. The file pane still says Y or Z, because that
is what the file is.

## The rational fit

**Fit**, on the file pane's Rational fit card, and `circuitrf snp --fit` report the rational model a
transient run steps in place of the file (`transient.md` §5.4): the order chosen, the error, and the
model's passivity before and after enforcement. `-o x.cir` writes the passive model as a SPICE
subcircuit.

**There is no second fitter.** `RationalFileFit.Of` calls `TransientRealization.FitFile`, which is the
call a run makes for an SnP block, over DC to the file's highest frequency, through the same cache: the
same DC extrapolation, the same order search (tolerance 1e-3, order up to 60, a damping floor of 1e-6,
a stop when eight orders have not halved the error), and the same check grid and enforcement
(`RationalPassivity`). The cache entry now keeps the fit before enforcement and the samples it was
fitted to, which a run never read; the run's own numbers are unchanged. A transient run of the file
over the same band therefore reports the same order, error, σmax and change, number for number, and
the gate holds that.

| Line | What it is |
|---|---|
| Fit order | The order chosen, and the band: DC to the file's highest frequency |
| Fit error | RMS of \|S_fit − S\| over the file's points, relative to the RMS of \|S\|: the number the order is chosen on |
| Largest \|ΔS\| | The largest error of any entry at any of the file's points, and where |
| σmax fitted | σmax(S) of the fit as fitted, on the check grid and at s → ∞, and where it peaks |
| σmax passive | σmax after enforcement and where; "passive as fitted" when nothing changed; "not enforced" when the fit missed its tolerance |
| Change | What enforcement did to S, as a relative RMS over the points; only when it did something |

Points extrapolated to DC or held to the top are fitted but not counted in either error.

**The fit's passivity is not the data's.** `TouchstoneHealth` (and `circuitrf check`) measures σmax
of the DATA at its own points. The fit is measured between the points and above the band as well, so a
passive file can fit to a model that is not (an overshoot between two points), and a file that makes
energy fits to one that does, which enforcement then corrects at a reported cost. Neither report
stands in for the other, and the window keeps them on separate cards.

| Code | Severity | When |
|---|---|---|
| `snp.fit.too-few-points` | Error | Fewer points than any order needs, or none above DC |
| `snp.fit.mixed-reference` | Error | Ports referred to different impedances: the model and its subcircuit take one Z0 |
| `snp.fit.failed` | Error | The file cannot be read, or the fitter refuses it (its own sentence) |
| `snp.fit.dc-extrapolated` | Info | The file starts above DC; the DC value is extrapolated, as a run does |
| `snp.fit.tolerance-missed` | Error | No order reached the tolerance. The best fit is reported, not enforced and not exported |
| `snp.fit.not-passive` | Error | Enforcement did not reach σmax ≤ 1. Not exported |
| `snp.fit.passivity-change` | Warning | Enforcement changed S by more than the tolerance |

A fit that misses its tolerance, or that could not be made passive, is never exported: the repository
writes a model exactly or refuses it, and a subcircuit that grows without bound in a transient
simulator is not a model.

### The subcircuit

`SpiceDeckWriter.WriteSubcircuit` writes `.subckt <file name> p1 … pN ref`: one pin per port, and one
reference every port and every internal node is referred to, so the subcircuit floats with its
reference and never touches ground. Only R, C, E and G are used — no current-controlled source, no
behavioural source — so any SPICE reads it, and circuitRF's own import translates it into linear R,
C, VCVS and VCCS.

The realisation is in voltage-scaled waves. With one Z0 for every port, uᵢ = Vᵢ + Z0·Iᵢ and
eᵢ = Vᵢ − Z0·Iᵢ are 2√Z0 times the incident and reflected waves, so e = S·u.

- Port i: a resistor Z0 from pᵢ to wᵢ, and an E holding wᵢ at eᵢ. The current in is (Vᵢ − eᵢ)/Z0,
  which is the definition of eᵢ.
- uⱼ = 2·V(pⱼ) − V(wⱼ), on a 1 Ω node fed by two G's.
- Each pole a of each input port j is a state x = |a|·uⱼ/(s − a): a node with C = 1/|a| and
  R = |a|/(−Re a) to the reference, driven by a G from uⱼ. A conjugate pair is two such nodes coupled by
  G's of ±Im a/|a|, driven by 2·uⱼ, which together carry 2|a|·uⱼ/(s − a) as x_a − j·x_b. Scaling the
  state by |a| keeps every element value near one whatever the frequency.
- eᵢ is a 1 Ω node fed by G's: Dᵢⱼ from uⱼ, and residue/|a| from each state (the real part on x_a,
  the imaginary part on x_b).

That is N·n states for N ports and order n. The header names the file (never its path), the circuitRF
version, the ports, Z0, the order and band, the error and the largest |ΔS|, and the passivity before
and after. The gate reads the file back through `SpiceNetlistReader.ReadDeck` and
`SpiceModelNetlist.DeckBench` — what the SpiceModel component and Copy to Workspace as Cell use —
places it between two terminations and runs an S-parameter analysis, which reproduces the fit.

## Headless

`circuitrf snp` reports the file pane's own lines, draws the four plots through `RenderDataDisplay`
and writes the `.cdd` the window saves. `--fit` adds the fit's lines, and `-o x.cir` writes the
subcircuit. Exit 1 when the file has a defect, after anything asked for was written: a picture of a
broken file is still the picture the window shows. A fit that is refused writes no subcircuit and exits
1. Detail in `cli.md` §33.

## Out of scope, on purpose

A mixed-mode view: a Touchstone 2 `[Mixed-Mode Order]` file is read as its single-ended matrix and
shown as one; the traces address the file's S(i,j), and **Save as Data Display** references the file,
so a mixed-mode toggle would need mixed-mode network traces first. Passivity, reciprocity and
causality of the data, which `circuitrf check` already reports. Plotting the fit over the data, a
choice of order or tolerance, and a fit to a band other than DC to the file's top: the fit is the one a
transient run makes, and a second set of knobs would make it a different fit. A time-domain view: TDR,
impulse, step and gating are expression functions (`measurements.md` §6), so after **Save as Data Display**
a trace such as `tdr(S, 1)` draws them, and `circuitrf plot file.s2p --trace "cube=tdr(S, 1)"` draws one headless.
