---
title: Flip Chip, Bumps and Stacks
slug: reference/flip-chip.html
doc-kind: Reference Guide
breadcrumb: Docs > Reference > Flip Chip, Bumps and Stacks
lede: Turn a die over on to a board in three steps, then the bump sizes, packages with balls, and dies on dies.
keywords: flip chip, flipped die, face down, bump, copper pillar, micro-pillar, solder bump, gold stud, BGA, package ball, C4, underfill, interposer, silicon interposer, through-silicon via, TSV, chiplet, stacked die, die stacking, 2.5D, 3D IC, land, Add Bumps, bump map, BUMP, BUMPS
---

<div class="callout note">
<span class="label">Example</span>
<p><a href="../examples/flip-chip/index.html"><strong>Flip Chip</strong></a> has the same die wire-bonded and face down on a board, a stack in a package on balls,
and a 3D EM setup. Open it with <strong>File ▸ New ▸ Examples ▸ 3D EM ▸ Flip Chip (bumps, interposer, package)</strong>.</p>
</div>

<nav class="toc">
<h2>On this page</h2>
<ol>
<li><a href="#steps">Three steps</a></li>
<li><a href="#pads">What a pad is</a></li>
<li><a href="#ground">The board's ground under the die</a></li>
<li><a href="#sizes">Bump types and sizes</a></li>
<li><a href="#lands">The lands</a></li>
<li><a href="#balls">A package on balls</a></li>
<li><a href="#stacks">Stacks</a></li>
<li><a href="#lvs">What LVS says</a></li>
<li><a href="#simulate">Simulating the bumps</a></li>
<li><a href="#assembly">What the assembly house can do</a></li>
<li><a href="#maps">Bump maps</a></li>
</ol>
</nav>

## Three steps {#steps}

1. Place the die in the board's layout.
2. In Properties, set **Mount** to *Face down*. The die turns over, so its pads face the board.
3. Press **Add Bumps…** and press OK. Every pad gets one bump.

That is a mounted die. The board has its lands, LVS connects each pad through its bump, and the 3D view shows the die at the right
height. The [Flip Chip example](../examples/flip-chip/index.html) has one to open, beside the same die on bond wires.

{{ui: flip-chip-side-view}}

A die drawn in the *same* technology as the layout is read as more of that layout's own artwork. Tick **Stacked die** first.

## What a pad is {#pads}

**Metal with an opening in the passivation over it, or metal with a pin on it.** No layer marks it and nothing has to be set.

| Pad | Found by |
|---|---|
| Any metal under an opening | The passivation's [**Opened by**](stackup.html) layer in the technology |
| A [BONDPAD](components.html#bondpad) | Always, opened or not |
| A pad placed as a cell, yours or an imported one | It is a placed cell with one pin. A cell with two or more is a part, and a ground via is not a pad |
| The die's own pin | The metal it is on |

Where nothing covers the metal there is nothing to open: the pads are the ones with a pin.

**A bump goes through a coat with no opening**, on the die or on the board, and joins the metal under it, in 3D and in a 3D simulation too. Add Bumps… names the
die's covered pads, and LVS, [`check`](cli.html#check) and the 3D view warn about the bumps.

[Pad Impedance](layout-editor.html#pad-impedance) takes more than these for a pad: on a board, any compact copper.

A [bond wire](wbond.html#bond-pads) stays on the same pads when the die moves.

## The board's ground under the die {#ground}

**The board's ground often changes the die's circuits more than the bumps do.** Face up, a line on the die sees the ground on the
die's back. Face down, it also sees the board's copper, a bump's height away, and its impedance drops.

<figure class="figure">
<svg viewBox="0 0 760 236" role="img" aria-label="Two cross-sections of a die face down on a board. Left, the board's ground plane runs on under the die and the field of the die's line reaches it. Right, the plane is cut out under the die and the field stays in the die." style="width:100%;height:auto">
  <g font-family="var(--font-sans)" font-size="13" fill="var(--text)" text-anchor="middle">
    <text x="190" y="20" font-weight="600">Ground under the die</text><text x="570" y="20" font-weight="600">Ground cut out under the die</text>
  </g>
  <g id="fc-left">
    <rect x="80" y="44" width="220" height="50" fill="var(--surface)" stroke="var(--border)" stroke-width="1.4"/>
    <rect x="80" y="38" width="220" height="6" fill="var(--accent)"/>
    <rect x="96" y="94" width="28" height="6" fill="var(--accent)"/><rect x="256" y="94" width="28" height="6" fill="var(--accent)"/><rect x="172" y="94" width="36" height="6" fill="var(--accent)"/>
    <rect x="100" y="100" width="20" height="34" rx="3" fill="var(--muted)"/><rect x="260" y="100" width="20" height="34" rx="3" fill="var(--muted)"/>
    <rect x="30" y="134" width="320" height="60" fill="var(--surface)" stroke="var(--border)" stroke-width="1.4"/>
    <rect x="90" y="134" width="40" height="6" fill="var(--accent)"/><rect x="250" y="134" width="40" height="6" fill="var(--accent)"/>
    <rect x="30" y="160" width="320" height="6" fill="var(--accent)"/>
    <g fill="none" stroke="var(--text)" stroke-width="1.3" stroke-dasharray="4 3"><path d="M178 101 C 168 125 168 140 170 159"/><path d="M190 101 V 159"/><path d="M202 101 C 212 125 212 140 210 159"/></g>
  </g>
  <g transform="translate(380 0)">
    <rect x="80" y="44" width="220" height="50" fill="var(--surface)" stroke="var(--border)" stroke-width="1.4"/>
    <rect x="80" y="38" width="220" height="6" fill="var(--accent)"/>
    <rect x="96" y="94" width="28" height="6" fill="var(--accent)"/><rect x="256" y="94" width="28" height="6" fill="var(--accent)"/><rect x="172" y="94" width="36" height="6" fill="var(--accent)"/>
    <rect x="100" y="100" width="20" height="34" rx="3" fill="var(--muted)"/><rect x="260" y="100" width="20" height="34" rx="3" fill="var(--muted)"/>
    <rect x="30" y="134" width="320" height="60" fill="var(--surface)" stroke="var(--border)" stroke-width="1.4"/>
    <rect x="90" y="134" width="40" height="6" fill="var(--accent)"/><rect x="250" y="134" width="40" height="6" fill="var(--accent)"/>
    <rect x="30" y="160" width="102" height="6" fill="var(--accent)"/><rect x="248" y="160" width="102" height="6" fill="var(--accent)"/>
    <g fill="none" stroke="var(--text)" stroke-width="1.3" stroke-dasharray="4 3"><path d="M178 93 V 45"/><path d="M190 93 V 45"/><path d="M202 93 V 45"/></g>
  </g>
  <g font-family="var(--font-sans)" font-size="12" fill="var(--muted)" text-anchor="middle">
    <text x="190" y="72">die</text><text x="570" y="82" dx="-70">die</text><text x="190" y="186">board</text><text x="570" y="186">board</text>
    <text x="190" y="222">The line's field reaches the board's plane.</text><text x="570" y="222">The field stays in the die.</text>
  </g>
</svg>
<figcaption>A die face down on two bumps, its line in the middle. Copper is the darker line at the top of the die, on its face and in the board.</figcaption>
</figure>

A 70 µm line on 100 µm of GaAs, at 20 GHz, from the [Line Calculator](line-calculator.html)'s field solver:

| Ground above the line | Impedance |
|---|---|
| None | 50.4 Ω |
| 300 µm away | 49.2 Ω |
| 200 µm | 48.2 Ω |
| 140 µm | 46.7 Ω |
| 60 µm, copper right under the die on 60 µm pillars | 40.8 Ω |

- **Cut the ground out under lines, inductors and matching networks**, on the board's top metal first and on the plane below when it is close.
- **Keep it, solid, under the ground bumps** and stitch it there with vias. They carry the return current.
- **Or design the die for it.** Set a **Shield** at the ground's height in the Line Calculator and size the line for the ground it will have.

The circuit model of a line on the die does not see the board. **Run [3D EM](em-3d.html) on the mounted die**; that is where its numbers come
from. In the [Flip Chip example](../examples/flip-chip/index.html) the circuit gives the flipped die a reflection of &minus;37 dB at 30 GHz. 3D gives
&minus;16 dB with the board's plane under the die, and &minus;28 dB with it cut out.

## Bump types and sizes {#sizes}

These types are offered in any technology. Choosing one adds it to the technology's **Bumps** tab, where each size can be changed.

| Type | Diameter | Height | Use |
|---|---|---|---|
| Cu micro-pillar 25 | 25 µm | 30 µm | Die to interposer |
| Cu pillar 75 | 75 µm | 60 µm | Die to package or board |
| Solder bump 100 | 100 µm | 70 µm | Die or interposer to package |
| Gold stud 75 | 75 µm | 40 µm | A few bumps, on ordinary bond pads |
| Package ball 300 | 300 µm | 220 µm | Package to board |

- **Height** is metal to metal after mounting. The part comes down until its first bump touches, and stands there.
- A ball with a **Ball diameter** works its height out from the solder and the two pads.
- A bump is a shape on its type's layer. Draw, move, copy and array it like any other shape; its drawn size is its size.
- **Draw in**, in Add Bumps…, says which cell gets the bumps. In the die, every placement has them. In the layout under it, the die is
  left as it is. **Undo** on the layout takes them out of either.
- A pad too small for the type is named and left alone. Press **Add Bumps…** again and choose a smaller type: only pads without a bump get one.

## The lands {#lands}

**Lands** in Properties is *Automatic*: copper and a solder mask opening under each bump. They move with the part and are in Gerber,
LVS and planar EM. In a package's cavity they are on the cavity's floor, with no mask. **To Shapes** turns them into copper you can edit; *None* leaves the pads to you.

## A package on balls {#balls}

A package made as a cell of its own stands face up, with its balls on its bottom metal.

1. Select the package and press **Add Bumps…**.
2. **On** offers the metals that have pins. For a package that stands face up it opens on the bottom one, with *Package ball 300*.
3. Press OK.

A package on another package, or under the board, works the same way.

## Stacks {#stacks}

Each part keeps its own technology and stands on whatever is under it, so stacks are built one placement at a time:

- **A die on an interposer.** Place the die face down in the interposer's layout. Put bumps on the interposer's own back, and connect its
  top to them with through-silicon vias.
- **An interposer in a package.** Place that cell in the package's layout, then the package on the board.
- **A die on a die.** Place the upper one over the lower one. When either is drawn in the layout's own technology, tick **Stacked die** on
  it. **Bring to Front** and **Send to Back** set which is on top.

Press **V** to see the stack from the side: the [Side View](layout-editor.html#side-view) opens on a cut through the most bumps.

{{ui: flip-chip-stack-side-view}}

Properties shows the height of each part's top and bottom. **Stands on** and **Gap** overrule what was found, and **Fill** is the underfill or
die attach. The [example](../examples/flip-chip/index.html)'s **Stack** has four technologies in one design.

## What LVS says {#lvs}

LVS reads a joint wherever a bump meets metal, whatever the layers are called. Each layout is compared with its own schematic, so run
LVS on each cell of a stack.

| Message | What to do |
|---|---|
| Bumps read as ideal | Nothing: the schematic has no bump. It gives their size |
| A short through a bump | The bump touches two lands, or stands on another net's |
| An open at a pad | The pad has no bump, or its bump has no metal under it |
| Bumps go through the passivation | Draw the opening over the pad, on the passivation's **Opened by** layer. On a BONDPAD, set `Opening = Yes` |
| A bump does not reach its land | The parts are at different heights. The message gives the distance |

## Simulating the bumps {#simulate}

| In the schematic | What it models |
|---|---|
| Nothing | Ideal joints |
| [BUMP](components.html#bump), one for each net | Resistance, and an inductance if you give one |
| [BUMPS](components.html#bumps), one for each die | Every bump under the die: resistance, coupled inductance and capacitance, with the ground bumps as the return |
| A 3D view of the layout, solved with [3D EM](em-3d.html) | Everything, the board's ground included |

For `BUMPS`, wire the ground net on both sides.

A planar EM setup solves the layout's own copper, with the lands but without the parts mounted on it. To simulate a mounted die with its board, use a 3D view.

## What the assembly house can do {#assembly}

Your assembly house states limits of its own. They go in an assembly rule file (`.wasm`), and **Check Design Rules** and [`check`](cli.html#check)
hold the layout to them. Run a check from the **DRC** panel on a layout with bumps: if the workspace has no such file, circuitRF offers to use
one you have or to create one. The values in a created file are placeholders. Replace them with your house's.

| Rule | What it measures |
|---|---|
| `bump_pitch(pillar) >= 60um` | Middle to middle, to the nearest other bump of the same die |
| `underfill_gap(all) >= 40um` | The shortest bump under a part that has a **Fill** |
| `placement_margin(all) >= 15um` | How far the die can be put down from its place before a bump's middle is off its land, or a bump touches another net |

In the brackets, write `all`, `pillar`, `ball`, or a bump type's name in quotes: `bump_pitch("Cu pillar 75") >= 130um`.

A rule is one entry of the file's `Machine`, `Process` or `Material` list:

```json
{ "Name": "Pillar pitch", "Expression": "bump_pitch(pillar) >= 60um", "Severity": "Warning" }
```

## Bump maps {#maps}

[`import bump-map`](cli.html#import-bump-map) draws the bumps of a table on a die: a name, x, y and net for each. `convert` writes the table
from a layout.
