# snp2le structure templates

One schematic per snp2le structure. When a structure model is placed as a cell, the plugin starts from the matching
template, so a coil reads as a coil, and sets its values. Design note: `docs/design/vacask-and-snp2le.md` §4.6.

## The contract

- **Elements are named as snp2le names them** (`Ls`, `Rs`, `Cox1`, `Rskin2`, …), with the same nodes.
- **Each element's value is a variable with the element's own name**, in the sheet's VAR block (`L:Ls … L=Ls`). The
  plugin sets these variables, so a template can be redrawn freely as long as every element keeps its name and its two
  nets.
- **Mutual coupling** is `Mutual:K_<La>_<Lb>` with `M=k_<La>_<Lb>*sqrt(<La>*<Lb>)`; the plugin sets `k_<La>_<Lb>` to
  snp2le's k.
- **Ports are Pins** `PIN1…PINn` in the file's port order, each labelled with its net (`p1`, `p2`, …).
  `inductor-ct` names its ports by role (`end1`, `end2`, `tap`), because the centre tap can be any of the file's
  three ports; the plugin numbers the Pins in the order the fit reports.
- **`0` is the cell's reference**, not global ground, once placed (note §4.5).

## One template per structure, drawn with every optional element

Each template holds every element the structure can have. When a fit does not have one, the plugin removes it:

- a **series** element (in the signal path) is replaced by a wire between its two pins;
- a **shunt or bridging** element is deleted, leaving its two nets apart.

| Structure | File | Optional elements, and what their absence does |
|---|---|---|
| `inductor-pi` | `inductor-pi.csch` | none |
| `inductor-wideband` | `inductor-wideband.csch` | `Rskin2`‖`Lskin2` (series: one wire across the pair); `Rsub12`, `Csub12` (bridging: deleted) |
| `inductor-ct` | `inductor-ct.csch` | `Rskin2_h1`‖`Lskin2_h1`, `Rskin2_h2`‖`Lskin2_h2` (series: one wire across each pair) |
| `mim-cap` | `mim-cap.csch` | none |
| `tline-rlgc` | `tline-rlgc.csch` | two stages; a one-stage fit wires `Ls2`, `Rs2` and deletes `Csh2`, `Rsh2` |
| `wilkinson-inphase` | `wilkinson-inphase.csch` | `Riso` (bridging: deleted) |
| `wilkinson` | `wilkinson.csch` | none |
| `balun` | `balun.csch` | none |
| `branchline` | `branchline.csch` | `R0`…`R3` (series: wired); a lossless fit's `Rloop` takes `R0`'s place |

**A variant file wins when it exists.** `branchline_lossless.csch` is used for a lossless branch-line fit, and
`branchline.csch` for every other. Any structure may gain such a file (`<key>_<variant>.csch`) if a variant reads better
drawn on its own; none is needed.

**Fits a template does not cover** are drawn from the netlist instead, and the placement says so: a wideband or
centre-tapped inductor of more than one segment, a line of more than two stages.

## Where they came from

`../tools/make_template_netlists.py` writes each topology as a `.cnl` block; each was drawn by circuitRF's own netlist
drawing and checked to extract back to the same elements, nets and variables. The drawings are a starting point for
redrawing by hand. **Do not regenerate over a redrawn template**: the script writes netlists, not drawings, and exists to
check a template or add one.
