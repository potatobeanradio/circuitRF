---
title: Filter Designer
slug: reference/filter-designer.html
doc-kind: Reference Guide
breadcrumb: Docs > Reference > Filter Designer
lede: A filter from its specification - the realisers that can build it, the ideal response beside the realised one, its prototype read back from the circuit or a Planar EM run, and the part placed with a part on each of its sites.
keywords: filter, filter synthesis, Filter Designer, Tools menu, lowpass, highpass, bandpass, bandstop, Butterworth, Chebyshev, ripple, realiser, MLAD, MCRC, MCLA, sites, Synthesise, filter verb, coupling matrix, extraction, external Q, Planar EM, polish, calibrate
---

<nav class="toc">
<h2>On this page</h2>
<ol>
<li><a href="#what">What it is</a></li>
<li><a href="#open">Opening it</a></li>
<li><a href="#spec">The specification</a></li>
<li><a href="#realisers">The realisers</a></li>
<li><a href="#response">The response</a></li>
<li><a href="#metrics">The metrics, Planar EM and Polish</a></li>
<li><a href="#place">Place</a></li>
<li><a href="#headless">Running it headless</a></li>
</ol>
</nav>

## What it is {#what}

The Filter Designer turns a **filter specification** into a **placed part**. You state the response, the band, the order,
the edges, the ripple and the terminations. Every **realiser** says whether it can build that filter, and if not, why. A
realiser is one way to build a filter: a family and a form, such as a lumped ladder on the ladder part
([MLAD](components.html#mlad)), coupled resonators ([MCRC](components.html#mcrc)) or a coupled array ([MCLA](components.html#mcla)).

The result is an ordinary part with its parameters filled in, plus an ordinary R, L, C or via on each of its
[sites](components.html#sites). You can still edit it by hand, tune it, optimise it, lay it out and check it with LVS, like any
part you placed yourself.

<figure class="figure">
<img src="../../images/filter-synthesis/designer.png" alt="The Filter Designer with a five-pole 0.1 dB Chebyshev bandpass at 2.4 GHz, 10 % wide, on a 20 mil RO4350B board: the specification on the left, the realisers below it with whether each can build the filter, the tapped hairpin selected, and on the right the ideal and the realised insertion and return loss overlaid." style="width:100%;height:auto">
<figcaption>A five-pole 0.1 dB Chebyshev bandpass at 2.4 GHz, 10 % wide, on the board stack. The tapped hairpin
(MCRC) is selected; its realised response is overlaid on the ideal one.</figcaption>
</figure>

## Opening it {#open}

There are three ways in:
- **Tools ▸ Filter Designer…** opens it on its default specification, a three-pole 0.1 dB Chebyshev bandpass from 2.35 to
  2.45 GHz, with every family listed. It selects the realiser that best builds it ([The realisers](#realisers)), and when
  that one misses a check it polishes it once, as **Polish** does ([Metrics](#metrics)), showing – for each check until
  the polish is done. It opens on a filter that passes every check: on the shipped 20 mil RO4350B board the hairpin with
  a tapped feed (the coupled feed's gap would be under the board's 6 mil spacing), and with no technology the hairpin
  with a coupled feed. **Place** puts the filter into
  the schematic that was active when you opened it. Opened with no schematic, **Place** puts it into the schematic active when
  you press it, and with none open into a new cell, `Filter1`, which it creates in the workspace and opens.
- **Filter Designer…** on a schematic's right-click menu, on an empty spot of the canvas, does the same for that schematic.
- Select an MLAD, MCRC or MCLA in a schematic and press **Synthesise…** in its Properties. The Designer opens with that
  part's family preselected, and **Place** puts the filter into that schematic.

## The specification {#spec}

| Field | Meaning |
|---|---|
| Response | Butterworth or Chebyshev. Other responses appear as realisers add them. |
| Band | Lowpass, highpass, bandpass or bandstop. |
| Order | The number of resonators, or of ladder elements. |
| F1 | The cutoff of a lowpass or highpass, or the lower edge of a band, with its unit (`2.2 GHz`). |
| F2 | The upper edge of a band. |
| Ripple, dB | The passband ripple of a Chebyshev response. |
| Stopband, dB | The stopband floor of a response that has one. |
| Z0, Ω | The source and load. |
| Family | Show only the realisers of one family, or of any. |

The substrate comes from the schematic's technology: its default signal layer over its ground. Opened from Tools with no
schematic, it comes from the workspace's default technology. The line under the form says which one it is. With no
technology, it designs on the board a microstrip part simulates on in a schematic without one (1.6 mm, εr 4.4), so the
part you place behaves as it did here. A technology whose stack gives no substrate makes a realiser that needs one refuse,
and say so.

A choice from a list takes effect at once. The ideal response follows every keystroke. The realisers wait until you pause
typing for a quarter of a second, so they do not run on every keystroke, and a newer specification stops the designs
still running for an older one.

## The realisers {#realisers}

The list shows every realiser of the chosen family. Under each one, it first says **can build it; checking…**, or why it
cannot: the band is not one it builds, the order is too high, and so on. That first answer is the realiser's quick check.
Each realiser that passes it is then designed in the background, one after another, and its line changes to **builds it**
or to **refuses:** and the reason. A realiser can pass the check and still refuse once it designs the filter, for example
when a feed gap would be narrower than the board allows.

The Designer selects a realiser itself, the one that best builds a bandpass on a board: the hairpin with a coupled feed,
then the stepped-impedance hairpin, the tapped hairpin and the open loops, then the edge-coupled and zig-zag lines, then
the rest in list order. It selects the first of those that can build the filter, and if that one refuses once designed,
the next. Select another one to compare.

Each realiser suits its own kind of filter: a hairpin a few percent wide, a shorted-stub or lumped ladder a third of an
octave or more. So while the specification is still the Designer's own, selecting a realiser loads its **example**, a
specification that realiser builds well, and polishes it: the first of its examples that the board can make, since a
1.6 mm FR-4 board and a 20 mil laminate reach different couplings. The fields change to it. Once you change
any field the specification is yours, and selecting a realiser only realises it. A realiser that cannot make any of its
examples on the board, such as the end-coupled line, whose gaps a 6 mil process cannot etch narrow enough, says why.

Every realiser is held to the board's process: a strip narrower than its minimum width, or a gap narrower than its
minimum spacing, is a refusal that names the dimension. The minimums are the technology's design rules on its signal
layer, or 6 mil (0.152 mm) where it states none, as with no technology. A ladder line wider than ten substrate heights is
refused too: past that, no microstrip model holds. A design is kept for as long as the application runs, so selecting a realiser again, or going back
to an earlier specification, shows its response at once.

**What Place writes** lists the parameters the part will store and the value each site wants, plus any notes from the
realiser.

## The response {#response}

The plot shows |S21| and |S11| in dB:
- **ideal**: the lowpass prototype's own ladder, transformed to the band and run by the engine. For an even-order
  Chebyshev, port 2 is the prototype's own load, so the ripple you see is the response's and not a mismatch;
- **ideal S21 at Qu**, for a bandpass on a substrate: the same prototype with every resonator at the board's unloaded Q.
  That Q is a resonator line's conductor and dielectric loss at the centre frequency: a Z0 line of the substrate, as the
  line models compute its loss. Radiation is left out, so a real resonator does a little worse. Untick **Ideal at Qu** to
  hide this curve;
- **realised**: the selected realisation's test bench, run by the engine. That is the part with each site filled, on the
  substrate, between two ports of Z0. The bench has the board's loss.

Markers work as on any [Data Display](data-display.html) plot (add one from the plot's menu, drag it or step it with
the arrow keys, read it in its box), and each one stays on its trace, at its own frequency, when an edit recomputes
the response.

Above the plot, a line reads the loss out. It gives the unloaded Q, the loss the ideal at that Q has at the centre
frequency, and the realised part's own loss there, with how much of it is dissipated rather than reflected. For example,
the five-pole hairpin's 3 dB or so at 2.4 GHz is nearly all dissipation, close to what the ideal at Qu loses, and not a
design error.

The sweep runs from near DC to three times the cutoff for a lowpass, from a third of the cutoff to three times it for a
highpass, and over two bandwidths either side of a band.

The ideal curves appear at once, and the status line says the selected realiser is **realising…**. The realised pair
joins them when that realiser has been designed. That takes under a tenth of a second for the closed-form designs. The
hairpins and open loops take a few seconds, because their couplings are solved on the part's circuit model, and a coupled
array up to about ten, because its cross-section is fitted with a field solver. A bar beside **Realisers** shows while the
window waits. The window stays responsive throughout, and closing it stops the work.

## The metrics, Planar EM and Polish {#metrics}

Under the plot, **Metrics** reads the selected realisation's response back to the filter it describes, for a bandpass:
- on the left, the band's **centre** and **bandwidth**, the **ripple** and the worst **return loss** across the band, each
  against the specification with **pass** or **fail**, then the **insertion loss** at the centre and the **unloaded Q**
  beside the board's;
- on the right, the filter's coupling matrix in band-pass terms: each end's **external Q** (`Qe(S)`, `Qe(L)`), each
  **coupling** `k(i,j)` and each resonator's own frequency `f(i)`, against the synthesised values.

The centre, bandwidth, ripple and return loss are read with the board's loss taken out, so they say how well the filter is
tuned: a filter that matches its synthesis passes them on a lossy board too. The loss is the **insertion loss** and the
**unloaded Q**, which have no pass or fail. The centre passes within 2 % of half the band, the bandwidth when it is at least 98 % of the one asked, the return loss
when it is at most 2 % under the prototype's, and the ripple when it is no more than that return loss allows (0.108 dB for
a 0.1 dB ripple). A matrix entry
passes within 0.02 in the normalised matrix: about 1 % of the band in a resonator's frequency and 4 % in an end's external
Q. The line above the tables says whose response
they read and how many checks fail. The metrics come with the realised response, so they never hold the window up. A
lowpass, highpass or bandstop has no coupling matrix, and the line says so.

**Run Planar EM** solves the realisation's layout, as Place would draw it, on Planar MoM: a coarse mesh, 31 frequencies
across the band and about one bandwidth either side. A bar shows how far it is, and **Cancel** stops it. When it finishes, the EM |S21| and |S11| join
the plot and the metrics read from the EM response. Untick **From Planar EM** to read the circuit bench's again. A run is
kept for as long as the application runs, so going back to the realisation shows it at once. The button is greyed for a
realisation the solver cannot take, such as a site with no value to close its port with, and its tooltip says why.

**Polish** tunes the realisation on the bench until it extracts to the synthesised coupling matrix. A hairpin or
open-loop filter first takes up to three passes that re-solve its gaps, tap and lengths for what the last one missed;
then, for every realiser, the gaps, tap, lengths, widths and any loading capacitors are adjusted together against the
matrix. A mirror-image filter keeps its symmetry while it can. Each dimension stays within a band around its synthesised
value (lengths ±10 %, gaps and taps a factor of two, widths and part values a third), and never under the board's
minimums. It takes from a second to twenty. A lowpass, highpass or bandstop filter has no coupling matrix to tune to, so
Polish is greyed for one and the plot is the judge. The polished part
replaces the realisation, so the plot, the metrics, **What Place writes** and **Place** all use it, and the status line
gives the worst return loss before and after. **Calibrate from EM**, once the realisation has an EM run, does one such pass
against the EM response instead of the bench's, then solves the corrected part on EM. Each click is one more pass.

## Place {#place}

**Place** puts the part to the right of everything already in the schematic. It then puts a part on each of its sites, the
way [Place Site Parts](components.html#sites) does: an R, L or C of the site's value with the part's `Footprint` (or the board's
default land), and a via on each grounded end. It is one step: one **Undo** takes it all off again. Place writes the
schematic only: **Update Layout from Schematic** then draws the filter's layout.

<figure class="figure">
<img src="../../images/filter-synthesis/placed-schematic.png" alt="The schematic after Place: the five-resonator hairpin MCRC between two 50 ohm ports, with its synthesised widths and gaps on the symbol." style="width:100%;height:auto">
<img src="../../images/filter-synthesis/placed-layout.png" alt="The same filter after Update Layout from Schematic: five hairpin resonators, tapped at the outer ones, on the board's top copper." style="width:100%;height:auto">
<figcaption>The same filter placed and wired between the bench's ports, and its copper from <b>Update Layout from
Schematic</b>: five hairpins, fed by taps on the outer two.</figcaption>
</figure>

## Make PCell {#make-pcell}

**Make PCell…** turns the selected realisation into a [designed cell](pcell-designer.html): a cell of the open workspace,
named `FilterPCell1` (`FilterPCell2`, … when taken; rename it in the project tree), which then opens in the PCell Designer.
The cell holds the realised part (`F1`), a part on each of its sites, and two Ports, as the bench has them. The board is
the workspace technology's, so the part states no substrate of its own.

Each synthesis dimension becomes one of the cell's parameters, named as the part's row: the strip width `W`, the resonator
lengths `L1`, `L2`, …, the gaps `S2`, `S3`, …, the tap `Tap`, the arm spacing `Sa` (and `Gap`, `Wc`, or an MCLA's `W1`,
`S1`, …, whatever the realiser sets). The part's row holds the parameter's name, so the parameter drives the copper. Each
default is the synthesised value; each range is ±20 % of it, the band the optimizer hand-off tunes over. Counts, names,
a ladder's `Sections` text and the site parts' values stay as written.

The cell keeps the filter's specification, so its metrics can be read back from its own circuit response or from an EM
result, against the same checks as above. Every edit, Run EM and Optimise then work on it as on any designed cell, and
**Export…** writes it as a PCell package. A hairpin or open-loop cell can also be polished on its parameters: the polished
lengths, gaps and tap become its new defaults.

From the command line, `--pcell <name>` does the same (see below).

## Running it headless {#headless}

`circuitrf filter` does the same thing with no window. Without `--realiser`, it lists the realisers and whether each can
build the filter. With one, it writes the test bench as a `.cnl` (see the [command line](cli.html#filter)):

<pre><code class="cmd"><span class="prompt">$ </span>circuitrf filter --band bandpass --order 3 --f1 2.2GHz --f2 2.6GHz --tech pcb-2layer_RO4350B_20mil_1oz
<span class="prompt">$ </span>circuitrf filter --band bandpass --order 3 --f1 2.2GHz --f2 2.6GHz --tech pcb-2layer_RO4350B_20mil_1oz --realiser MCRC -o bpf.cnl --to-schematic
<span class="prompt">$ </span>circuitrf sparam bpf.cnl
<span class="prompt">$ </span>circuitrf --workspace myws filter --band bandpass --order 3 --f1 2.2GHz --f2 2.6GHz --realiser "tapped feed" --pcell HairpinBpf</code></pre>

`--pcell` makes the realisation a designed cell, as [Make PCell](#make-pcell) does: a bare name goes into the
`--workspace` root (else the current folder), a path into its own folder, which must be in a workspace. It prints the cell
and its parameters, forwards the design check's findings, and exits 1 on a check error. With no `--tech`, the realiser
designs on that workspace's board.

Over MCP it is the `create` tool's `filter` mode, with the same arguments.
