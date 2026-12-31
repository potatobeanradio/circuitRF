# circuitRF — PA Designer

**Status:** built · **Reads with:** [`doherty-designer.md`](doherty-designer.md) (the Doherty's theory, devices, networks, package and
linearization, all still in force), [`plugins.md`](plugins.md) (the contract), [`loadpull_pursuit.md`](loadpull_pursuit.md) (the
load-pull step's analysis) · **Brief:** [`../briefs/brief-pa-designer.md`](../briefs/brief-pa-designer.md), whose Findings hold what was measured

One plugin (`src/PaDesignerPlugin`, id `circuitrf.pa-designer`, documents `.cpa`) and one library (`src/PaDesign`) design two kinds of
amplifier: a **single path** (class B to class AB) and a **Doherty**. This note holds what is not in the Doherty note: what the two share,
where they part, and the load-pull step.

## 1. The type is data

`amplifier` is the manifest's `documentType`. A parameter, step, tab, column or readout that belongs to one type says so with
`"for": {"amplifier": ["Single path"]}` and is absent in the other, on the panel, in the document and in a headless reply. A setting of the
other type is refused by name.

- **The paths are a list** (`Paths.cs`). Each has an index, an id and tag used in cell and parameter names, and a letter for ports and
  wire groups. A Doherty has `main` (M) and `peaking` (P), a single path has `final` (F). A step loops over the list; it does not ask the type.
- **There is no zero-width device.** A single path has no splitter, combiner, junction or phasing cell, and none is written and shorted.
- **A step asks the type only where the engineering differs**: the ideal law, the goals of a search, the bias states of a stability
  check, the slides of a report.
- **Changing the type** keeps the parameters both types have and starts the others from the type's defaults: one step of Undo.

## 2. What a single path does differently

| | Doherty | Single path |
|---|---|---|
| Sets the load | OBO, size ratio, combining node | Class, and a point between the loads of most power and most efficiency (`SinglePath.cs`) |
| Size | Peak power at P3dB, split by the ratio | Peak power at the load chosen, then heat at the average power if that asks for more |
| Reads its contours | Its driver's 1 dB below small-signal gain | At a stated compression, 3 dB by default |
| Input goals | Phase between the paths | AM-AM and AM-PM, which nothing else shapes |
| Bias benches | Peaking gate map | Bias sweep: gain and third-order products against quiescent current |
| Stability states | Peaking in class C, class AB and off | As set, raised, pinched off |
| Board trim | Two gates, two drains, splitter and node | One gate, one drain |

The ideal class B law is the reference: 78.5 % at the peak, falling with the square root of the power. An ideal Doherty is drawn beside it
in the *Class* plot, which answers whether the target needs one.

## 3. Load-pull

`PullBench.cs` cuts every bench out of the design's own drive-up netlist, so that a load-pull cannot differ from the amplifier it
belongs to in a device, a wire or a temperature.

1. **What the design presents.** The drive-up runs once with a probe at each plane: the loads at f0, 2f0 and 3f0, at peak and at
   back-off. S-parameters of the circuit round the device give the impedances that the harmonics are held at, looking away from it.
2. **One device alone.** At the *die* its dies stand between two tuners. At the *package* the other device's dies, parts and wire arrays are
   taken out of the product, and its leads stay on the package with nothing on them. At the *connector* the whole amplifier stands
   between the tuners, and the harmonics are 50 Ω.
3. **The search** is circuitRF's pursuit. It starts from the design's own load (`Zstart`): from 50 Ω, far outside a power device's
   contours, it stopped 3 dB short. **The grid** is circuitRF's loadpull with its loads written in the directive, and the two best loads and the
   design's added to it, so that the table's numbers are solved and not read between points.
4. **What is placed** is the bench that ran, digit for digit: impedances are rounded before the run, not after it. The run is kept
   as a load-pull file beside it.

- **Planes are not calculated from each other.** The fundamental can be moved through a two-port and the harmonics cannot. A device alone at
  its pads also lacks the coupling between its gate and drain wires, so 3 dB of compression falls in a slightly different state there.
  Compare two planes at the same supply current.
- **A contour drawn on R and X is cut into pieces** where the loads end: a plot joins across a missing point, a Smith chart does not.

## 4. Rules for a change

- Compute eleven Doherty designs before and after (three form factors, the examples and an MMIC) and compare every placed file. No file
  may differ unless the change is meant for a Doherty.
- Search what a single-path design writes, on the page, in its files and in its report, for *Doherty*, *main*, *peaking*,
  *splitter* and *combiner*. Only the comparison curve may name one.
- Every number in a report comes from a run of a placed schematic.
