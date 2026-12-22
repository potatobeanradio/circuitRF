---
title: Convert to Lumped Element
slug: reference/snp2le.html
doc-kind: Reference Guide
breadcrumb: Docs > Reference > Convert to Lumped Element
lede: An S-parameter block turned into a cell of resistors, capacitors, inductors and controlled sources with the snp2le plugin - one that simulates in every analysis and exports to every netlist.
keywords: snp2le, Touchstone to SPICE, lumped element, equivalent circuit, macromodel, vector fitting, inductor model, spiral, balun, coupler, Wilkinson, passivity, thermal noise, s2p, Convert to Lumped Element, Convert Again, Revert to S-Parameters
---

<nav class="toc">
<h2>On this page</h2>
<ol>
<li><a href="#install">Installing the plugin</a></li>
<li><a href="#convert">Converting a block</a></li>
<li><a href="#modes">Universal or structure-specific</a></li>
<li><a href="#after">Convert Again, and Revert</a></li>
<li><a href="#updates">Updates, and snp2le's own window</a></li>
<li><a href="#cli">From a terminal</a></li>
</ol>
</nav>

A Touchstone file has data at its own frequencies only. As lumped elements it also works at DC, in a transient, and in another simulator. The fitting is done by
[snp2le](https://github.com/iic-jku/snp2le), a separate open-source tool, through the [circuitRF plugin for it](https://github.com/potatobeanradio/circuitrf-snp2le).

To run a schematic on VACASK or ngspice you need not convert anything by hand: [Touchstone](vacask.html#touchstone) does it for the run, and ngspice reads the file itself except in a transient.

## Installing the plugin {#install}

**Settings ▸ Plugins ▸ Available ▸ snp2le ▸ Install.** It needs Python 3.10 or newer; snp2le itself is downloaded for it. circuitRF asks once before the plugin
first runs. See [Using Plugins](plugins.html).

## Converting a block {#convert}

Save the schematic, right-click the SnP block and choose **Convert to Lumped Element…**.

{{ui: snp2le-panel}}

1. Set the options. The fit is redone as you change them; for a large file press **Fit**.
2. Compare the model with the file on **Plot** and **Smith**, and read **RMS error** and **Passivity**.
3. Press **Place Result as Cell** and name the cell.

The cell takes the block's place, with the same pins and wires. It is an ordinary cell: open it, tune its values, use it elsewhere.

An active file is refused: snp2le models passive parts. So is a block that is de-embedded.

## Universal or structure-specific {#modes}

| Mode | Use it for | The cell |
|---|---|---|
| **Universal** | Any passive N-port | A macromodel. It matches the ports; its elements have no physical meaning |
| **Structure-specific** | An inductor, MIM capacitor, line, Wilkinson divider, balun or branch-line coupler | A drawn equivalent circuit with real element values as its variables |

| Option | |
|---|---|
| **Max order** | More poles follow the file more closely, in a larger cell |
| **Enforce passivity**, **Passivity ceiling** | Keeps the model from making energy. Leave it on for a transient |
| **Thermal noise** | Universal only: adds the file's thermal noise. Without it the cell is noiseless. A structure's resistors always make noise |
| **DC pin** | Makes the model follow the file down to DC |
| **Fit from / to** | The band to fit, filled in from the file |
| **Extract at** | Structure-specific: the frequency the element values are taken at |

## Convert Again, and Revert {#after}

Right-click the converted cell:

- **Convert Again** opens the panel on the same file with the same options, and places over the same cell.
- **Revert to S-Parameters** puts the SnP block back. The cell stays in the workspace.

If the file changes after the conversion, `circuitrf check` says that the cell is out of date.

## Updates, and snp2le's own window {#updates}

**Check for Updates** looks for a newer snp2le and asks before installing it. **Open in snp2le** opens the file in snp2le's own window.

## From a terminal {#cli}

```
circuitrf plugin run circuitrf.snp2le --set file=filter.s2p --set format=vacask --export filter.inc
```

`format` is `cnl`, `vacask` or `ngspice`.
