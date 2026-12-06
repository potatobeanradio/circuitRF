---
title: Smith Chart
slug: reference/smith-chart.html
doc-kind: Reference Guide
breadcrumb: Docs > Reference > Smith Chart
lede: Narrowband impedance matching done by hand, with one curve per component and a handle on every joint - drag it and watch the load move.
keywords: Smith chart, matching, impedance match, narrowband, L match, gripper, trajectory, constant Q, VSWR, conjugate match, stub, transmission line, csmith, reflection coefficient, tuner
---

<nav class="toc">
<h2>On this page</h2>
<ol>
<li><a href="#what">What it is, and when to reach for the Match Designer instead</a></li>
<li><a href="#generator">Stating the generator</a></li>
<li><a href="#cascade">Building the cascade</a></li>
<li><a href="#trajectory">What the per-element curve means</a></li>
<li><a href="#drag">Dragging a gripper</a></li>
<li><a href="#loadpoints">The load points, and their targets</a></li>
<li><a href="#q">Constant Q and the swept band</a></li>
<li><a href="#overlays">Overlays and markers</a></li>
<li><a href="#clipboard">Out to a schematic, and back</a></li>
<li><a href="#chart">The chart paper: grid, rings and rulers</a></li>
<li><a href="#headless">Running it headless</a></li>
<li><a href="#limits">What it will not do</a></li>
</ol>
</nav>

## What it is, and when to reach for the Match Designer instead {#what}

The Smith Chart tool is a **scratchpad for narrowband impedance matching, done by hand**. You state
one impedance &mdash; the thing being matched &mdash; and then add two-pin components outward from it,
in series and in shunt, watching where the impedance at the far end lands.

The chart draws **one curve per component**: the path the impedance takes as that component grows from
nothing to the value you set. So a network is not a list of numbers, it is a visible walk across the
chart. Every joint in that walk carries a **gripper**, and dragging one changes the component it
belongs to and moves everything downstream of it live.

That last sentence is the whole tool. The question a matching network actually poses is *"if I make
this one a bit bigger, where does the load end up?"*, and this answers it by letting you drag it and
look.

{{ui: smith-window}}

Open it from **Tools &rsaquo; Smith Chart** for a new scratch document, or by opening a `.csmith` in the
project tree. **Tools &rsaquo; Smith Chart opens it in a window of its own**, the size of the workspace
window and offset a little down and to the right of it &mdash; the tool is three panes and a docked tab
in an ordinary workspace window leaves too little of any of them to work in. If your workspace window is
large enough that a docked tab would still be a full window's worth of space, it opens as a tab instead;
and a `.csmith` opened from the project tree always opens as a tab, because you asked for the file. Drag
the tab wherever you prefer either way.

It is an ordinary circuitRF **document**, not a separate application: it gets a tab, a
`&bull;` dirty mark, Save and Save As &mdash; on the tab's menu, on the shell's File menu and on the
chart's own top strip &mdash; Undo and Redo on the keys you already use, tear-off and
floating, and it is restored when you reopen the workspace. It also needs no workspace at all &mdash; a
scratch chart opens with nothing else loaded, and **Save As** gives it a home later.

### The chart's top strip {#top-strip}

| | |
|---|---|
| **The source combo** (left) | Chooses the **data the next overlay is drawn from**. Overlays put reference data under your matching network &mdash; a transistor's measured S11 or S22, an antenna's measured impedance, a simulated result, a stability circle &mdash; so you can see whether the network actually reaches it. **Choosing an entry draws nothing by itself**: the overlay appears when you right-click the chart &rsaquo; **Plot Properties&hellip;** &rsaquo; **Add**. What the list holds, and how to get a file into it, is in [Overlays and markers](#overlays). |
| **Copy** | Puts the chart on the clipboard as PDF, SVG and a bitmap at once. |
| **Save**, **Save As&hellip;** | Write the `.csmith`. |
| **Node callouts** | Puts a box at each node with the impedance there, or the impedance and the admittance, normalised to Z<sub>0</sub> or in ohms. Its menu chooses which; the button is lit while they are on. See [Node callouts](#callouts). |
| **Constant Q** | Draws the pair of constant-Q arcs; drag either arc to change Q. See [Constant Q and the swept band](#q). |
| **Chart** | How the chart itself is drawn: the grid and its density, scales round the rim, rulers under the chart, a compressed chart, and the &lambda; rays. See [The chart paper](#chart). |

<div class="callout note">
<span class="label">This tool and the Match Designer answer different questions</span>
<p>Reaching for the wrong one wastes an afternoon, so it is worth being blunt about which is which.</p>
<p><b>The Match Designer</b> (<a href="match.html">its chapter</a>) <i>designs and computes</i> a network for you.
It is <b>broadband</b>: you give it two terminations and a band, and it synthesises a bandpass ladder
from a Fano-optimum prototype, absorbs both terminations into it, and hands you a list of solutions to
choose between. Use it when the band is wide enough that the answer is a filter problem.</p>
<p><b>This tool</b> computes nothing. It is <b>narrowband</b>, and <b>you are the algorithm</b>: it
evaluates what you build, instantly, and draws it. Use it when the band is narrow enough that two or
three parts will do, when you want to <i>see</i> why a match is narrow, or when you have a network
already and want to know what one component is doing in it.</p>
<p>There is deliberately no <b>Solve</b> button here, and no optimiser, no goal and no error function.
Adding one would put the Designer's synthesis in two places, and the second copy would be worse.</p>
</div>

## Stating the generator {#generator}

The generator is **an impedance and nothing else** &mdash; no available power, no dBm. Everything in
this tool is a linear immittance.

It is a table: one row per frequency, each carrying a resistance and a reactance.

| | |
|---|---|
| **One row** | The ordinary case &mdash; *"50 &#8486; at 2 GHz"*. That one frequency is then the design frequency, and there is no swept band to draw. |
| **Several rows** | What makes the per-frequency load points interesting. Rows are kept **sorted by frequency**, and two rows at one frequency is a refusal naming the frequency rather than a silent last-wins. |

Every cell is edited the way every other value in circuitRF is: **double-click to open**, type,
**Return** to commit, **Escape** to revert, clicking away commits. Type a unit and it is honoured
&mdash; `2`, `2 GHz` and `1800 MHz` all mean what they look like, and opening the editor pre-selects
only the number so the unit is left alone.

Two square buttons sit at the right of the **Generator** heading.

**Import .s1p&hellip;** reads a one-port Touchstone file and replaces the table with **one row per file
frequency**, converting S<sub>11</sub> to an impedance against the file's own stated reference. Two
things about it are worth knowing:

- **The numbers are copied in; the path is kept only as provenance.** A `.csmith` holds the impedances,
  not a reference to the file, so the document stays portable and a moved or archived workspace cannot
  break it. The path is shown, and **Re-import** repeats the read.
- That is the **opposite** of how overlays work ([below](#overlays)), and deliberately: an overlay is
  reference material you are comparing against, while the generator is part of the design.

**Conjugate** negates every row's reactance, once. It is an ordinary undoable edit and **not a
persistent flag** &mdash; pressing it twice puts the table back. A flag would mean the number in the
table and the number the tool uses disagreed, and there is no way to display that which does not
eventually mislead somebody.

<div class="callout note">
<span class="label">The design frequency is a row of the table &mdash; there is nothing to set</span>
<p>The <b>design frequency</b> is what the trajectories are drawn at, what the reactances are computed
at, and what the status strip reports. It is <b>the generator row nearest the table's median
frequency</b> and there is no field for it. An odd number of rows gives you the middle row; an even
number falls exactly between two of them, and the <b>higher</b> one wins &mdash; so a two-row table at
1.8 and 2.2&nbsp;GHz is drawn at 2.2&nbsp;GHz.</p>
<p>It is always one of the frequencies you typed, which is the point: the design frequency's load point
is one of the labelled ones on the chart, and its generator impedance is a row you can read rather than
a value interpolated between two.</p>
<p>It used to be a field you typed into, which could be put outside the table's span, and that turned
it red and refused the whole document. A row of the table is inside its own span, so the rule, the red
field and the refusal all went with it. To move the design frequency, move the table.</p>
</div>

<div class="callout tip">
<span class="label">Shift-drag a generator glyph to change its impedance</span>
<p>Each generator-table row is drawn on the chart as a faint <b>+</b>. Hold <b>Shift</b> and drag one
and you are editing that row: the two cells in the table follow the pointer live, and so does every
trajectory, every load point and the band &mdash; you are moving the impedance the whole cascade
starts from. The row's <i>frequency</i> is untouched.</p>
<p>The modifier is the point. An unmodified press on a glyph pans the chart exactly as a press on
empty space does, so this is not something you can nudge by accident; and the whole drag is one undo
entry, like every other drag on this chart.</p>
</div>

## Building the cascade {#cascade}

The network is an ordered list. Element 0 is nearest the generator; each element is either **series**
(in the through path) or **shunt** (from the through path to ground). There are no branches, no
nesting and no sub-circuits &mdash; that constraint is what makes a per-element curve *mean* something,
because a walk across a chart has to be a walk.

{{ui: smith-network-strip}}

| | |
|---|---|
| **Add &#9662;** | Appends at the end, nearest the load. |
| **Copy** / **Paste** | Copy puts the cascade on the clipboard as a real schematic selection ([below](#clipboard)); Paste replaces the whole cascade with one. Paste is greyed when the clipboard holds no circuitRF schematic selection, and the state is re-read whenever you come back to the window. |
| **Delete** | Removes the selected element; the chain closes up. The **Delete** key does the same thing when no marker is selected on the chart. |
| **&#8597;** / drag | Reorders. Dragging an element along the strip does the same thing &mdash; and the whole drawing follows the pointer as you go, with the other parts stepping aside and the wires re-drawn, so what you see while dragging is exactly what dropping will leave. |
| **Zoom to Fit** (**F**) | Frames the whole drawing. The strip re-frames itself whenever the drawing changes size &mdash; adding, deleting or mirroring &mdash; and keeps your zoom when it does not. |
| **Zoom Box** (**Z**) | Arms the next left-drag to draw a box, and frames that box. Esc cancels. It is the schematic and layout editors' own zoom box, because this strip is drawn by the schematic renderer. |
| **enabled** | Unticking an element makes it contribute nothing and draw no curve &mdash; **without deleting it**. It keeps its values and its place. That is the difference between trying something and losing it. |

These are the elements, and every one of them is a component circuitRF already has &mdash; which is
what makes the copied network ([below](#clipboard)) a circuit that really simulates.

| Element | Placement | What it is |
|---|---|---|
| **R**, **L**, **C** | series or shunt | The three single-parameter parts. |
| **SRLC** | series or shunt | R, L and C in series in one part &mdash; a real capacitor with its ESR and ESL, rather than three components wired together. |
| **PRLC** | series or shunt | R, L and C in parallel &mdash; a tank. |
| **SRL**, **SRC**, **SLC** | series or shunt | The same series branch with one element left out: a lossy inductor, a lossy capacitor (or an RC damper), and a lossless series trap. Reach for one of these rather than an SRLC whenever the third value is not a number you meant &mdash; it is one fewer slider and one fewer thing to read. |
| **PRL**, **PRC**, **PLC** | series or shunt | Their parallel duals: a damped choke, a leaky capacitor or shunt RC, and a lossless tank. |
| **Z1P** | series or shunt | A complex impedance, **constant over frequency**. The frequency independence is the point of it. |
| **S1P** | series or shunt | A one-port Touchstone file &mdash; a measured part. |
| **S2P** | **series only** | A two-port Touchstone file. A 2-port with its second port grounded is a different component than the one you placed, and a shunt one-port is what S1P and Z1P are for. |
| **TLIN** | series | An ideal transmission line with its own Z<sub>0</sub> and electrical length. |
| **Open stub**, **Shorted stub** | shunt | The same line as a stub, far end open or grounded. |

<div class="callout tip">
<span class="label">Click a component to see which curve is its</span>
<p>Selecting an element in the strip draws <b>its</b> trajectory thicker on the chart and fades the
other trajectories back, so a cascade of five parts stops being five curves of similar colour and
starts being an answer to <i>which one is this</i>. Click the strip's empty background &mdash; or press
<b>Esc</b> &mdash; and everything goes back; that also drops any selected markers, because this window
has two selections and one key.</p>
<p>Only the element curves move. The load points, the swept band, the constant-Q arcs and any overlays
you have added are left exactly as they were: those are what you are matching <i>to</i>.</p>
</div>

Selecting an element shows its **sliders** underneath &mdash; one for an L, three for an SRLC, two for
an SRL or a line, and none at all for S1P or S2P, whose value is a file. A part has a slider for each
value it actually carries and no others. Each row is a label, a slider and a
value you can type. The slider is logarithmic over a decade either side of the current value for R, L,
C and Z<sub>0</sub>, and linear for an electrical length and for the parts of a Z1P; **typing a value
outside the range re-centres the range rather than clamping the value**. Dragging is live: every step
re-evaluates and redraws, and one drag is one undo entry.

The values drawn on the network are editable too: **double-click a label** &mdash; `Z = 50 Ω`,
`E = 90 deg`, `F = 2 GHz`, an element's name &mdash; and type over it, exactly as on a schematic page.
**Return** or clicking away commits, **Esc** reverts. Double-clicking a part's symbol opens its active
value. This is also the only place a line's F<sub>ref</sub> is edited, since it has no slider.

<div class="callout note">
<span class="label">A line's length is quoted at its own reference frequency</span>
<p>A TLIN carries both a characteristic impedance and an electrical length, and the length is stated
<b>in degrees at the element's own F<sub>ref</sub></b>, scaling as &theta;(f) = E&middot;f/F<sub>ref</sub>.
That is what makes a line come apart at the band edges like a real one.</p>
<p><b>F<sub>ref</sub> defaults to the design frequency when the element is placed and then stays put.</b>
It does not follow the design frequency afterwards: a line that silently re-specified itself whenever
you retuned would be a different physical line each time, and the per-frequency load points would stop
meaning anything. Double-click the line's <code>F</code> label on the network to move it deliberately.</p>
</div>

### Discrete component values {#discrete}

The sliders and the grippers are continuous, so a two-element match lands on something like 2.37&nbsp;nH
and 1.64&nbsp;pF &mdash; values nobody can order. The **staircase** button on the strip's toolbar
restricts every inductance and capacitance in the design to a list of values you can actually buy, and
**snaps the ones already there** when you switch it on.

With it on, every edit lands on the list: a slider drag steps from value to value, a gripper on the
chart steps with it, and a number you type is taken to the nearest entry. **Turning it on is one undo
entry** &mdash; the flag and the values it moved come back together &mdash; and the strip says how many
values moved. Turning it off moves nothing: the list values *are* the design now, and the way back is
undo.

**The arrow beside the staircase button chooses the list** (a right-click on the staircase opens the
same menu): your *Preferences ladder* (below), or one of
the IEC&nbsp;60063 series **E6**, **E12**, **E24**, **E48** or **E96** &mdash; the same choices as
*Standard values* on a Tune or Optimize row. An E series runs over the same span as the shipped ladder,
0.1&nbsp;pF to 100&nbsp;nF and 0.1&nbsp;nH to 100&nbsp;&micro;H. Choosing one switches discrete values on
and snaps the design onto it, as one undo entry. The series is saved with the design; the preferences
ladder is yours, not the design's.

**Inductance and capacitance only.** A resistance in this vocabulary is as often a parasitic as a part
&mdash; the **R** of an SRLC, an SRL or a PRC is an ESR or a leakage term, something you measure rather
than order &mdash; so putting it on a preferred-value ladder would state something untrue about the
design. A line's Z<sub>0</sub>, an electrical length and a Z1P's two parts are continuous quantities by
construction and are not on any list.

<div class="callout note">
<span class="label">Nearest is nearest by ratio, not by difference</span>
<p>The gap from 1.0 to 1.2&nbsp;pF is 0.2&nbsp;pF and the gap from 68 to 82&nbsp;pF is 14&nbsp;pF, so a
list like this is a <i>ratio</i> scale &mdash; which is also why a component tolerance is &plusmn;5&nbsp;%
and not &plusmn;5&nbsp;pF. The value halfway between two entries is their geometric mean, so 1.09&nbsp;pF
snaps <i>down</i> to 1.0 and 1.11&nbsp;pF snaps up to 1.2. A value past either end of the list lands on
that end.</p>
</div>

#### Editing the list {#preferred-values}

Click the **arrow beside the staircase button** and choose *Edit preferences ladder…*, whether the toggle
is on or off. A design snapped to an E series is not moved by an edit here.

What ships is **E12**, the IEC&nbsp;60063 preferred numbers &mdash; twelve values per decade, 1.0, 1.2,
1.5, 1.8, 2.2, 2.7, 3.3, 3.9, 4.7, 5.6, 6.8, 8.2 &mdash; running 0.1&nbsp;pF to 100&nbsp;nF for
capacitors and 0.1&nbsp;nH to 100&nbsp;&micro;H for inductors. If the range you buy from is stocked on
something else, replace it.

| | |
|---|---|
| **Capacitors** / **Inductors** | The two lists. Both are committed together by **Apply**. |
| **Text** | The whole list at once. Paste a column out of a spreadsheet, or a comma-separated row, or type it. A `#` starts a comment. |
| **Rows** | One value at a time, with an **&times;** to remove and **+ Add value** to append. A row commits when it loses focus or you press Enter. |
| **Tidy** | Sorts, drops duplicates and re-spells every entry with its unit &mdash; the same tidying **Apply** does, run early so a pasted column can be checked first. |
| **Apply** | Stores both lists. A design with the toggle on is re-snapped onto them, as one undo entry. |
| **Revert to shipped values** | Both lists back to the E12 ladders above, at once. |

A bare number is read as **pF** in the capacitor list and **nH** in the inductor list; anything else
needs its unit, and a unit from the wrong list (`2.2 nH` among the capacitors) is refused rather than
quietly ignored. An empty list is refused too &mdash; it would leave the toggle switched on and doing
nothing, with nothing on screen to say why.

<div class="callout note">
<span class="label">A comma separates values here; it is not a decimal point</span>
<p>circuitRF accepts <code>1,5</code> for one and a half in every field whose grammar leaves the comma
free, and this field's does not: <code>1,2</code> in a list is either two values or one, and nothing in
the text says which. In this box it is two &mdash; 1&nbsp;pF and 2&nbsp;pF. Write the decimal point as a
point.</p>
</div>

The list is **yours, not the document's**. It describes the parts you buy from, so it follows you
between designs rather than travelling inside a `.csmith` &mdash; a file carrying its own copy would
open on somebody else's machine snapping to a parts drawer they never chose. What the `.csmith` stores
is whether the toggle is on.

### Mirroring the drawing {#mirror}

The **&#8646;** button on the strip's toolbar (**M**) flips the drawing so the generator sits on the
right and the cascade grows leftward.

{{ui: smith-network-mirrored}}

**It mirrors the drawing and nothing else.** The element order does not change, the circuit does not
change, and the chart does not mirror &mdash; the &Gamma; plane's orientation is fixed by physics
(inductive above the real axis, capacitive below), and a mirrored Smith chart is simply a wrong one.
The symbols reflect along with their positions, which matters for a part like an S2P whose port 1
marking means something.

It is a view setting: it lives in the document, it marks it dirty, and it is one undo entry.

## What the per-element curve means {#trajectory}

This is the idea the whole tool is built on, so it gets its own section.

**Each enabled element draws one curve, from the impedance at its input to the impedance at its
output, by scaling that element's immittance from zero to its set value.** A series element sweeps
Z<sub>in</sub> + t&middot;Z<sub>e</sub> and a shunt element sweeps Y<sub>in</sub> + t&middot;Y<sub>e</sub>,
for t from 0 to 1; a line sweeps its electrical length from zero to its full value.

{{ui: smith-trajectories}}

For the everyday parts that is exactly the classical construction, and it produces exactly the
classical curves:

| | |
|---|---|
| a **series** reactance | walks a **constant-resistance** circle |
| a **shunt** susceptance | walks a **constant-conductance** circle |
| a **series** resistance | walks the real-part line |
| a **line** | rotates about **its own** Z<sub>0</sub> &mdash; the figure's third curve is a 75 &#8486; quarter wave taking 50 &#8486; to 112.5 &#8486; &mdash; which is why a tool that fixed lines at 50 &#8486; could not draw the most common move there is |

Nothing about the familiar picture changes. What the rule buys you is that the multi-parameter parts
need no special case: an SRLC's Z<sub>in</sub> + t(R + jX) is a straight segment in the Z plane and so
a circular arc on the chart &mdash; one curve, one gripper, no discontinuity.

<div class="callout note">
<span class="label">Why it scales the immittance and not the component value</span>
<p>"From nothing to its value" most naturally suggests sweeping the capacitance or the inductance
itself, and that reading does not survive contact with a capacitor: as C &rarr; 0 the reactance
&minus;1/&omega;C runs to &minus;&infin;, so an SRLC's curve would leave the chart at one end and come
back. That is a true picture of a nonsensical question.</p>
</div>

Three details you will meet:

- **A small arrowhead at the middle of each curve** says which way the walk runs. Two adjacent arcs
  sharing a gripper are otherwise ambiguous about direction.
- **A stub longer than a quarter wave draws a closed circle.** Its susceptance sweeps to +&infin; and
  returns from &minus;&infin;, which on the chart is not a discontinuity at all: it is the whole
  constant-conductance circle, traversed through the short at &Gamma; = &minus;1.
- **An impedance with a negative real part is drawn, not hidden.** An active S2P, or a Z1P with a
  negative R, puts a node outside the unit circle and the chart grows to show it. Clamping it back
  inside would be a lie about a stability result.

### Node callouts {#callouts}

The **Node callouts** button on the top strip labels every node of the walk &mdash; the generator and
each element's output &mdash; with what the network looks like there, at the design frequency:

| Menu | Each box says |
|---|---|
| **Z** | the impedance, `z = r + jx`, normalised to the chart's Z<sub>0</sub> |
| **Z and Y** | the admittance as well, `y = g + jb`, on a second line |
| **In ohms** | `Z = R + jX Ω` and `Y = G + jB mS` instead |

{{ui: smith-callouts}}

Each box sits beside its node, tied to it by a short leader in the node's own colour, and moves out
of the way of the other nodes and boxes. The callouts are drawn with the chart, so a Copy, an export
and `circuitrf smith` carry them too. **They are off by default and saved with the document only when
on**, so a `.csmith` that never used them saves exactly as it did before they existed; each change of
the menu is one undo step.

## Dragging a gripper {#drag}

There is a gripper at **every node of the walk** &mdash; N+1 of them for N elements, drawn as a small
hollow ring in the curve's own colour, brightening under the pointer and filling while you drag.

- **Node 0 is the generator, and it is an anchor rather than a handle.** It is drawn so the walk has a
  visible start, and it does not drag: the generator is edited in its own panel, and a drag there would
  have to guess which row of the table you meant.
- **Node k drags element k&minus;1** &mdash; the element that produced it. Everything downstream
  follows, live. Dragging a mid-cascade part and watching the load point move is what this tool is for.
- **The last node drags the last element.** It does *not* solve the network: there is no load element
  and nothing terminates the cascade, so the far end is simply where you read.

A drag changes **one** parameter &mdash; the element's **active parameter**, which is the one whose
slider you last touched, and which starts at a sensible default per type: **the reactance**, never the
loss &mdash; L for a series part, C for a parallel one, and whichever of the two it has when it carries
only one &mdash; and the electrical length for a line. The active row is marked in the slider panel, so
the connection between *the slider I just used* and *the handle on the chart* is visible rather than remembered. Click
a slider's label to make it the active one without moving anything.

Only the part of your drag the parameter can actually reach is used. That is not an approximation
&mdash; it is what *drag along the arc* means, and it is why the gripper follows the curve rather than
the cursor.

<div class="callout note">
<span class="label">A drag that asks for something unbuildable pins, and says so</span>
<p>Inductances, capacitances and resistances are non-negative; a line's Z<sub>0</sub> is positive; an
electrical length is non-negative. A drag that would demand otherwise <b>pins at the boundary and the
status strip names the parameter and the limit</b>. It does not quietly produce a negative inductance,
and it does not stop following your hand either &mdash; so you can drag back out of the pin.</p>
</div>

**One drag is one undo entry**, pushed when you release, carrying the value from when you pressed. The
same is true of a slider drag, a Q drag, a paste and a mirror toggle.

## The load points, and their targets {#loadpoints}

Every row of the generator table puts a **load point** on the chart, labelled with its frequency. The
design frequency's point is drawn emphasised and the others are secondary. Together they are the
picture of the network coming apart at the band edges &mdash; which, on a narrowband match, is the
thing you are actually deciding about.

The **Load** panel, under the Generator table, is the same information as numbers: one row per
generator frequency, in the same **f / R / X** columns, giving the impedance the cascade lands on
there. The Generator table says where the design starts and this says where it ends, at the same
frequencies, so the two read against each other row for row. It is not editable &mdash; there is no
load component and nothing terminates the cascade, so the load is simply where the walk arrived
&mdash; but the numbers are selectable and can be copied out. A row showing **&mdash;** is a frequency
the cascade could not be evaluated at, which on a network containing a Touchstone element means that
file does not cover it.

Beside each one is a faint **&#8853; generator glyph**, at &Gamma;(Z<sub>gen</sub>) for that
frequency &mdash; where the Generator table says the generator is.

<div class="callout note">
<span class="label">Everything in the strip is against the chart's own Z<sub>0</sub></span>
<p>The status strip states, for the design frequency: the load impedance, &Gamma; in polar and
rectangular, <b>VSWR</b>, and <b>mismatch</b> &mdash; and all four are taken against the chart's own
reference impedance <b>Z<sub>0</sub></b>, which is what "matched to 50 &#8486;" means. Land the load
point on the middle of the chart and &Gamma; goes to zero, VSWR to 1 and mismatch to 0 dB.</p>
<p><b>mismatch is the power that reflection costs</b>, &minus;10&middot;log<sub>10</sub>(1&nbsp;&minus;&nbsp;|&Gamma;|<sup>2</sup>)
&mdash; the same &Gamma; the VSWR beside it is made of, said in decibels. It is not a return loss:
a return loss gets more negative as a match improves, and this goes to zero.</p>
<p>The &#8853; glyphs are a <b>different</b> question and carry no number: they mark the generator
itself, at each frequency in the table. Landing a frequency's load point on the MIRROR of its glyph
about the horizontal axis &mdash; the conjugate &mdash; is the conjugate match to the generator, which
on a network that takes a device to 50 &#8486; is a different point from the middle of the chart.</p>
</div>

**Z<sub>0</sub> is a single, real, document-wide reference impedance**, 50 &#8486; by default and
settable. &Gamma; = (Z &minus; Z<sub>0</sub>)/(Z + Z<sub>0</sub>), the grid is the ordinary fixed Smith
grid, and every overlay is renormalized to it on the way in. A generator-referenced normalization that
moved under your hands whenever you edited the table was considered and rejected on exactly that
ground.

## Constant Q and the swept band {#q}

**Constant Q** draws a pair of arcs on which |x|/r = Q, for the normalized impedance. Both branches are
true circles &mdash; centre (0, &#8723;1/Q), radius &radic;(1 + 1/Q&sup2;) &mdash; and they are drawn
only inside the unit disc, because that is the only part of them that is an impedance.

{{ui: smith-constant-q}}

They are the bandwidth drawn on the same picture as the match. A joint that sits **inside** the arcs is
a lower-Q, wider-band network; a joint **outside** them is narrower. On a two-element L match the
corner between the arcs is the one that sets the bandwidth, and its Q is exactly |X|/R there.

- **Drag either branch to set Q** &mdash; they are one setting, so both move. Q is read straight off
  the drag point as |x<sub>d</sub>|/r<sub>d</sub>.
- **Hold shift while dragging to round to the nearest 0.25.** The rounding is applied to Q before it is
  stored, so a shift-drag lands on an exact quarter and an unshifted drag afterwards starts from that
  exact quarter.
- A drag outside the passive region has no finite Q; it pins at the last valid value and the strip
  says so.

**The swept band** is a thin continuous locus through the load points, and it is **always drawn**.
Its two ends are the generator table's first and last rows &mdash; it is exactly the part of the
picture the generator can be asked about, because Z<sub>gen</sub> is interpolated between rows and
never extrapolated past them. There is nothing to switch on and nothing to set.

It used to be a checkbox with a start, a stop and a point count beside it, which is three numbers to
keep in step with the table and one more thing for a document to be refused over &mdash; and every
honest value of the three was already written in the table one card higher up.

A **single-row** table draws no band: one row is one impedance, flat, so the locus is a single point
and the load point already draws it.

## Overlays and markers {#overlays}

**Overlays** put reference data under the work, and you add one **exactly as you would add a trace to a
Smith chart on a Data Display**:

1. pick the data in the **source combo** at the left of the chart's top strip;
2. right-click the chart &rsaquo; **Plot Properties&hellip;**;
3. press **Add**, and edit the trace card that appears.

The combo only chooses **what the next Add draws**. An overlay already on the chart keeps its own file, so
changing the combo afterwards moves nothing; pick another source and press **Add** again for a second overlay.

**What the combo lists.** It is the same list a Data Display's source combo shows:

| Listed | Comes from |
|---|---|
| **Simulation results** | Every run result (`.npy`) in the workspace's `results` folder, newest first &mdash; an S-parameter, harmonic-balance or EM run, whatever wrote it &mdash; and the Monte Carlo, yield, corner and DOE results beside the schematics. With no workspace open, the results of runs in this session. |
| **Touchstone files** | The `.sNp` files in the workspace's **Known Files** &mdash; drop a file onto the **Project** panel to add one &mdash; and any Touchstone this chart has already loaded. A Touchstone that a run wrote is listed only once it is a Known File; the run's own `.npy` result is listed regardless. |
| **Loadpull files** | The `.spl` and `.lpcwave` files in the workspace's Known Files. |

To use a Touchstone file that is not in the list, without adding it to the workspace, load it from the trace
card instead: press **Add**, then pick **Add from file&hellip;** at the bottom of the **trace card's own source
list**. That works with no workspace open at all, which is what makes a scratch `.csmith` a real document,
and the file joins the combo's list from then on.

Either way, an overlay is one of the two sources circuitRF already has:

- **a Touchstone file**, **referenced, never copied into the `.csmith`**, by a path relative to the document
  &mdash; so the pair survives a moved or archived workspace;
- **a cube in a data set**, referenced the way a Data Display trace card references one.

Because it is the ordinary trace card, everything on it is yours: the matrix element, a virtual Z or Y,
a derived quantity &mdash; of which **SourceStabilityCircle** and **LoadStabilityCircle** are drawn as
circles in the &Gamma; plane &mdash; the colour, the line, the marker glyph, the reference impedance, the
cube slice, and the trace's own markers. Remove one with the card's trash button.

| | |
|---|---|
| **Z&#8320; &rsaquo; Override** | Seeded **on**, at the chart's own Z&#8320;, and on is the right answer: a 75 &#8486; part drawn on a 50 &#8486; chart without it is a curve in the wrong place that looks entirely plausible. Turn it off to see the file's own numbers. |
| **Autoscale** | Seeded **off** for a trace you add here. A stability circle can be enormous, and one unlucky overlay would squash the cascade into a corner. |
| **The chart's own curves** | The trajectories, the load points and the constant-Q arcs are rebuilt from your design on every edit, so their cards offer no trash and no source pickers &mdash; only how they look. |
| **An overlay that does not resolve** | Is reported in the status strip, does not stop the document opening, and is **kept**: a reference whose file is temporarily missing is not deleted from your document. |

**Markers** are the Data Display's own markers, which means placement, drag, the info box, the context
menu and the editor all behave exactly as they do on a plot &mdash; including the constant-VSWR circle
about a marker. A change made in a marker's editor is one undo step (changes in quick succession, such as a
name typed a letter at a time, make one) and is saved with the document. A marker remembers which curve it is a reading *on*, by that curve's label, so deleting an element cannot
silently move a reading onto the next one.

**Markers here are placed freely**, because on a matching chart a marker is usually a *target* you are
aiming the network at rather than a sample of a swept curve. **The glyph says which it is:**

| | |
|---|---|
| **A ring** | The marker is floating &mdash; it is wherever you put it, and it is not sitting on anything. It is drawn the same way a marker on a loadpull contour is, for the same reason: it is a reading at a position. |
| **A triangle** | The marker is **on** a curve. Hold **Shift** while dragging and it snaps onto the nearest curve on the chart &mdash; a trajectory, the band, an overlay, a stability circle &mdash; which is how you put one exactly on a locus rather than very nearly on one. |

Dragging it again without Shift takes it off the curve and it goes back to a ring. So does
**Change to Trace&hellip;**, which re-points it at another curve without moving it &mdash; the new
curve runs somewhere else, so the marker is floating again and says so.

**Change to Trace&hellip; lists only the traces you added.** The tool's own curves are rebuilt from
your design on every keystroke, so re-pointing a reading at one of those would be a reading of
something that is gone by the next edit.

<div class="callout note">
<span class="label">A VSWR circle is not centred on its marker</span>
<p>Except when the marker is at &Gamma; = 0. The constant-VSWR locus about an arbitrary point is a
circle whose centre is somewhere else entirely; circuitRF draws the true one. It is worth stating
because the picture invites the opposite assumption.</p>
</div>

## Out to a schematic, and back {#clipboard}

### Copying the network out

**Copy** on the network toolbar, right-click the strip &rsaquo; **Copy**, or Edit &rsaquo; Copy with the
network focused &mdash; one command behind all three. What goes on the clipboard is, all at once, the
schematic JSON, vector **SVG** and **PDF**, and a **PNG** &mdash; the same clipboard the schematic
editor's own Copy writes, so it pastes as real editable components into a `.csch`, and as a vector into
a presentation.

{{ui: smith-copied-schematic}}

What lands is a **complete, runnable two-port**, not a fragment with dangling ends:

- the generator end becomes a **`TermG` with `Num=1`**, carrying the generator impedance **at the
  design frequency**;
- the load end becomes a **`TermG` with `Num=2`**, carrying the chart's Z<sub>0</sub>;
- **no analysis card is copied.** A pasted selection is a fragment of a circuit, and the test bench it
  lands in owns its analyses &mdash; so add the sweep you want after pasting.

**A `Term` carries one impedance and the generator table may carry many.** When it does, the status
strip says so on copy and names the frequency that was used. It is stated rather than prevented,
because the copy is still the right circuit at the design frequency, which is what you wanted.

The copy follows the mirror. Someone who flipped the network to make a figure would not thank us for
un-flipping it on the way out; the circuit is electrically identical either way.

**Copy** on the chart's own strip, left of Save &mdash; or right-click the chart &rsaquo; **Copy**, or
Edit &rsaquo; Copy with the chart focused &mdash; does the same for the picture &mdash; PDF, SVG, the plot
configuration and a 2&times; bitmap &mdash; with the trajectories, grippers, targets, Q arcs, load
labels and markers all in it.

### Pasting a schematic in

**Paste** on the network toolbar, right-click the strip &rsaquo; **Paste**, or Edit &rsaquo; Paste takes a
selection copied out of a schematic and replaces the whole cascade with it, or refuses with a sentence
naming what stopped it. **One paste is one undo entry**, restoring the entire previous network.

The button is greyed only when the clipboard holds nothing of circuitRF's at all. A selection that *is*
one of ours but is not a cascade this tool can draw leaves it live, so that pressing it tells you which
part was the problem &mdash; which is the whole point of the rules below, and more use than a grey
button.

A refusal matters more here than a success would: a reader that accepted *part* of a paste would
replace your network with something that is not what you copied, and report success.

<div class="callout note">
<span class="label">Which selections are compatible &mdash; the five rules, in order</span>
<ol>
<li>Every component is one of the element types above, a ground, or a <code>Term</code>/<code>Port</code>.</li>
<li>Every non-ground net has exactly two connections, except the two ends.</li>
<li>There are exactly two end nets and the walk between them is unique. <b>Any branch is a refusal
naming the net</b> &mdash; a cascade has no tee in it.</li>
<li>Every part hanging off the through path has its other pin on ground, and nothing else does.</li>
<li>No component carries a parameter this tool cannot represent &mdash; an expression, a swept
variable, a hierarchical reference. That is a refusal <b>naming the instance and the parameter</b>,
because silently dropping an expression would change the circuit.</li>
</ol>
</div>

Three things are translated before the rules apply, and the strip names each one it translated. An
MLIN, CPWG or SLIN is pasted as the TLIN it is, on the technology it was copied with, at the chart's
design frequency. A DC voltage source is pasted as a short &mdash; the supply rail is ground at RF &mdash;
and so is a current probe. A part the short leaves with no signal on it, such as the supply's bypass
capacitor, is left out by name. A bias arm of two parts in series to the shorted supply (a choke and a
line) is refused naming both, because a shunt arm on the chart is a single element.

**Which end is the generator** is decided by a `Term`/`Port` with the lowest `Num` if there is one, and
otherwise by geometry: the leftmost end when the strip is drawn generator-left, the rightmost when it
is mirrored. **The strip says which of the two rules fired**, because they can disagree and you are the
only one who knows which you meant.

The generator table itself is **not** touched by a paste. What is replaced is the cascade; the ports
that told the reader which end was which are then discarded. Overwriting a table you may have imported
from an `.s1p` with a single number, on the strength of a paste you made to change the network, would
be the wrong answer.

### From the Match Designer

The Match Designer's **Open in Smith Chart** button opens a new chart holding the Designer's applied
solution: Term 1 as the generator, at the band centre and the two outer band edges, Term 2's
resistance as the chart's Z<sub>0</sub>, and the ladder's elements in order at their exact values. It
is the cascade the Designer's own Smith panel draws, with the panel's callout choice and chart look, ready to drag.
See [the Match Designer's Smith panel](match.html#smith).

## The chart paper: grid, rings and rulers {#chart}

The chart can be as plain as the default or as full as printed chart paper. The settings are on the
**Chart** button in the top strip, and on **Chart** in the chart's right-click menu &mdash; the same
submenu every Smith chart in a Data Display has, where the Plot Inspector carries them too, at the top of its
**Axes** section.

| | |
|---|---|
| **Grid** | **Impedance (Z)**, **Admittance (Y)** or **Both (ZY)**. ZY is the older **Show Admittance Grid**. Each grid has its own colour, `Smith.ImpedanceGrid` and `Smith.AdmittanceGrid`, in **Settings &rsaquo; Colors**. |
| **Density** | **Normal** is the standard grid and the default. **Coarse** draws three circles and three arcs each way. **Fine** adds lines. **Paper** is chart-paper density: the step changes from region to region &mdash; 0.01 below 0.2, then 0.02, 0.05, 0.1, 0.2, 1, 2 and 10 &mdash; with heavier lines at the region bounds 0.2, 0.5, 1, 2, 5, 10, 20 and 50. **Auto** goes from Coarse to Paper as you zoom in. |
| **Rings** | Scales round the rim. **Wavelengths toward generator** starts at 0 at the short-circuit point on the left, reads 0.25 &lambda; at the open-circuit point on the right, and increases clockwise. **Wavelengths toward load** is the same scale increasing anticlockwise. **Angle of reflection coefficient** is &ang;&Gamma; in degrees. |
| **Rulers** | Scales under the chart: **VSWR**, **Return loss (dB)**, **\|&Gamma;\|** and **Mismatch loss (dB)**. They are drawn at the chart's own radius, from the rim at the left end to the centre at the right end, so a distance taken from the centre with dividers reads straight off them. A cursor crosses all of them at each marker, and in this tool at the end of the network, or at the selected component's own node. |
| **Outer \|&Gamma;\|** | **1** is the ordinary chart. **2** and **3.16** draw a **compressed chart** that reaches past the unit circle into negative resistance; 3.16 is 10 dB of reflection gain at the rim. It sets the fitted view, so zooming does not change it. |
| **&lambda; rays** | This tool only. For each transmission line and stub, rays from the centre through the two ends of its curve, with its electrical length at the design frequency in a box, in wavelengths. A 90&deg; line at its reference frequency reads 0.250 &lambda;. |

The chart shrinks to make room for rings and rulers, so they never cover the legend, the rows under the
chart or a marker box. Each change is one undo step, and a `.csmith` or `.cdd` stores the settings only
when they differ from the default, so a file written before they existed opens as it always did.

**A blank chart is chart paper.** Set Paper, the rings and the rulers on an empty chart and **Copy** it,
or write it with [`circuitrf smith`](#headless) as SVG or PDF: it is drawn as vectors, not pixels.

## Running it headless {#headless}

`circuitrf smith` evaluates a `.csmith` with no display: it prints what the status strip states, and
then the walk **one node at a time** &mdash; which is the part worth having on a build machine, because
it is what you diff between two revisions of a network. It writes the load reflection coefficient as a
`.s1p`, and the chart as SVG, PDF or PNG, drawn by the same code the window draws with.

See {{anchor: cli#smith|`smith` in the CLI chapter}} for the options, the refusals and the exit codes.

## What it will not do {#limits}

Stated plainly, because each of these is a thing somebody reasonably expects.

| | |
|---|---|
| **It will not design a network for you.** | No synthesis, no optimiser, no goal, no error function. A network is judged by looking at it. That is the [Match Designer](match.html)'s job. |
| **It has no power, no dBm and no gain.** | The generator has an impedance and nothing else, and every quantity here is a linear immittance. A gain readout would be inventing a quantity the model does not have. |
| **It has no branches and no hierarchy.** | One cascade, ground on the shunt side. This is not a simplification waiting to be relaxed &mdash; it is what makes a per-element curve mean something. |
| **It has no layout and no physical length.** | A TLIN is an ideal line with an impedance and an electrical length. Microstrip and its family are a schematic's business. |
| **It is not run by the simulation engine.** | A `.csmith` is evaluated in closed form, which is why it keeps up with a drag. It is *checked* against the engine: every element type in both placements is compared against the ordinary S-parameter analysis of the equivalent netlist. |
| **There is no separate application.** | It is a document type. There is no standalone binary and none is planned. |
