# MC-SIZE — the extrinsic network takes its size as cell parameters

**Tag:** `R-mcsize-<n>`. One brief, five phases; no series overview. **Depends on:** PK-6 (unit width, the named rules,
`model scale`), MC-FAM (the joint family fit), MC-11 (export), MC-28 (Verilog-A export).

**Status (2026-12-16): all five phases done.** Gate 4 holds at 5 % with three sizes of one unit width, 2, 4 and 8 fingers. It did not with
2 × 50, 4 × 50 and 8 × 100 µm under chosen rules: one pad capacitance took the wrong rule and the split came back off by 6 %; with the
rules stated those sizes are within 0.2 %.

Read:
- `src/Core/Devices/Composed/ComposedNetworkTemplate.cs` (`Build`, `Synthesize`): how a `.cmodel`'s network becomes numbers at
  one size;
- `src/Design/Modeling/PinNetwork.cs` (`Read`, `Describe`, `Elaborate`, `DefineBlock`) and `SixPinNetwork.cs`;
- `src/Core/Devices/Composed/PeripheryScaling.cs` and `docs/design/model-composer.md` §4.3: the named rules;
- `src/Design/Modeling/DeviceSizes.cs` (`Scaled`) and its three callers: `IntrinsicExtraction`, `ChargeSFit`, `NetworkFamilyFit`
  through `NetworkFitProblem`;
- `src/Design/Modeling/VerilogA/VaNetwork.cs` (`ScalingStatements`) and `VaEquation.Text`.

## Why

A device model is placed at any finger count and unit gate width, and each value of its extrinsic network has to follow. Today
each value takes one of nine named rules, kept in a table beside the network. That has two limits:

- **It is out of sight.** The schematic shows `Ld = 52 pH`. Nothing on it says the value is divided by the finger count when the
  device is placed at 100 fingers, or that it is not.
- **It is one factor per value.** A lead that is partly a fixed feed and partly wires added with the fingers,
  `Ld = Lfix + Lf·N0/N`, needs two inductors in series and two rules. Other laws cannot be written at all.

circuitRF already has a way to size a cell: declare the size as **cell parameters** in its `.ccell`, write the values as expressions
of them, and pass them in from the instance. An extrinsic network is a cell. It should be sized the same way.

## What happens today when a network does this

Measured on a copy of the Model Composer example, with `N` (default 4) declared in the network cell's `.ccell` and `Cpda = 7*N/4 fF`:

| Step | Result |
|---|---|
| Reading the network | Works. `N` is read from the `.ccell`, and the expression evaluates |
| A new document's fit settings | **Wrong.** `N` is listed as a network value, free, with a maximum of 400, so a fit may change it |
| De-embedding at the base size | Works |
| A family's other sizes | **Wrong, from the code.** `DeviceSizes.Scaled` multiplies each number by its rule. `N` stays 4 at every size |
| Export | **Loses the law without a word.** The `.cmodel` holds `N=4  Cpda=7E-15 F`, numbers only |
| A `.cmodel` whose network names `N` without declaring it | Refused: `N` does not resolve |

So the reading half exists, and the rest has to learn what a size parameter is. Until then the second and fifth rows are traps.

The netlist side needs nothing new. A `define` block with `parameters N=4 W=125 um` and `Ld=Lfix+Lf*4/N` already gives 52 pH at 4
fingers and 11.68 pH at 100.

## The design

### Size parameters

**R-mcsize-1.** Four names are **size parameters** when the network cell's `.ccell` declares them:

| Name | Meaning |
|---|---|
| `N` | finger count of the placed device |
| `W` | unit gate width of the placed device, a length |
| `N0` | finger count of the device the model was built from |
| `W0` | its unit gate width |

`N` and `W` are the names a placed `ComposedFET` already uses. A cell declares the ones it needs. **Declaring them in the `.ccell` is the
switch**: a variable called `N` drawn in the schematic itself stays an ordinary network value, so no existing network
changes meaning.

**R-mcsize-2.** The size parameters are **never** network values. They are not listed in the values table, not fitted, not locked, not tied, and take no
rule. The Composer supplies them: the document's base periphery for `N0` and `W0`, and the size of the point at hand for `N` and `W`.
Their `.ccell` defaults serve only when the cell is simulated or placed on its own. If a default disagrees with the document's
base periphery, the Network step says so and offers to correct the `.ccell`; it does not refuse.

### Laws

**R-mcsize-3.** A network variable whose expression depends on `N` or `W`, directly or through another variable, is a **law**. `N0` and `W0` alone do not
make one: they are constants of the model. A law is computed, so it cannot be fitted, locked, tied or given a rule. The values table shows its
expression and its value at the base size, read-only, with a button that opens the schematic.

**R-mcsize-4.** The ordinary variables a law uses (`Lfix`, `Lf`) are **coefficients**. They are fitted, locked, bounded and tied as any
network value is. Their scaling is the law itself, so a coefficient's rule is `fixed` and cannot be changed. A document that states another rule
for one is refused, naming the variable and the law: otherwise the size would be applied twice, and quietly.

A coefficient takes the kind (inductance, capacitance, resistance) of its own unit, or else that of the law it feeds, so default bounds and
units in the table still work.

**R-mcsize-5.** The named rules stay, for every value that is not a law or a coefficient. They are quick to pick, and they are what the family fit and `model
scale` choose between. One document may mix the two.

**R-mcsize-6. Write rules as laws.** One action on the Network step, and `model laws <doc.cmc>` on the command line, rewrites the named rules into the
schematic. Each value with a rule other than `fixed` becomes a coefficient and a law:

| Rule | `Ld` becomes |
|---|---|
| `perFinger` | `Ld = Ld0*N/N0` |
| `perFingerInverse` | `Ld = Ld0*N0/N` |
| `perPeriphery` | `Ld = Ld0*N*W/(N0*W0)` |
| `perPeripheryInverse` | `Ld = Ld0*N0*W0/(N*W)` |
| `perWidth` | `Ld = Ld0*W/W0` |
| `perWidthPerFingerInverse` | `Ld = Ld0*W*N0/(W0*N)` |
| the two effective-periphery rules | not converted: they read the model's width offset, which belongs to the core. They stay as rules |

The action declares the size parameters the laws need in the `.ccell`, moves each value's bounds, lock, tie and fitted value to its coefficient, and is one undo step.
It picks another name when `Ld0` is taken, and refuses when a tie would cross between a law and a ruled value. It needs a cell to declare them in, so for a loose
`.csch` it offers to make the cell first (R-mcsize-13). It tells the designer when another document uses the same network cell, since that
one changes too.

### The `.cmodel`

**R-mcsize-7.** `DefineBlock` writes the network **as drawn**: the size parameters and the fitted numbers on the `parameters` line, then each law as a variable line with
its expression.

```
define extrinsic (P1 P2 P3 P4 P5 P6)
  parameters N=4  N0=4  Lfix=1E-11 H  Lf=4.2E-11 H  rg=5.2 Ohm
  Ld=Lfix+Lf*N0/N
  …
end extrinsic
```

`model.json` states which parameters are sizes, `"Network": { "SizeParameters": ["N", "N0"], … }`. It must be stated: a version-1 network may have an ordinary
value called `N` on that same line.

**R-mcsize-8.** A model with size parameters is `FormatVersion` 2. A model without them is still written as version 1, byte for byte as today. The
version matters because unknown fields are ignored on reading: an older circuitRF would otherwise accept the file and use the base
size's values at every size. It refuses a newer version by name already.

**R-mcsize-9.** `ComposedNetworkTemplate.Synthesize` evaluates in order: fitted numbers with their named rules, then `N W N0 W0`, then the laws from their
expressions. The multiplier `m` applies after that, as now. It refuses, naming the variable, the size and the value, when a law is not finite, and warns when a law
changes sign between the base size and the placed one.

### Fitting

**R-mcsize-10. One size.** The fit works on coefficients, and the laws follow. If every point is at one size, two coefficients that only appear together in one law cannot be told apart
(`Lfix` and `Lf·N0/N` are both constants). The step finds this before it runs, from the laws, and says which values to lock or which data would
separate them. It does not return an arbitrary split.

**R-mcsize-11. A family.** Each size's network is the one drawn, at that size's `N` and `W`. `DeviceSizes.Scaled` is replaced in its callers by one function that
returns the network at a size, rules and laws together, so there is one place that knows how. The fit still chooses rules for the
ruled values. It chooses none for laws or coefficients, and its report gives a law as `Ld = Lfix + Lf*N0/N (as drawn)` with the coefficients' values and errors.
The check of R-mcsize-10 uses the sizes present: sizes that all have the same `N` cannot separate those two either.

The per-size fits a family starts from cannot determine a two-part law, by R-mcsize-10. They hold its coefficients in the proportion of their
starting values, and only the joint fit separates them.

`model scale` fits sizes separately, so it skips laws and coefficients and says so.

**R-mcsize-12.** The intrinsic cache and the stale-step check must see an edited law. Today they key on values and rules; add the laws'
expressions. An edit to a drawn law that changes nothing at the base size still changes a family's other sizes.

### The stock networks

**R-mcsize-13.** Choosing a stock network creates a **cell** (`.ccell` and schematic, through `CellCreate`) beside the `.cmc`, instead of a loose `.csch`, with the four size
parameters declared and their defaults set to the base periphery. Its values start with the named rules, as now. A loose `.csch` is still accepted,
and then only named rules are available.

The network is then an ordinary sized cell. It can be placed in a schematic as `N=8` and simulated, which is what a de-embedding bench needs: the TRL example's
`GaN Extrinsic` cell is today a hand-typed copy of the network at 8 fingers, and becomes the network itself.

### Everything else that reads a network

**R-mcsize-14.** Verilog-A export writes each law as a statement through `VaEquation.Text`, after the rules' statements and in dependency order, with `N0` and `W0` as constants.
A law using a function that has no Verilog-A form is refused on that export by name; the `.cmodel` export is unaffected.

**R-mcsize-15.** harmonicaRF, the validation report, model comparison and model-library export go through `Synthesize` or `Build`. Check each one at a size other than the base: that
is where a missed caller shows. `model explain`, the report and the MCP `model` tool print each value's scaling as a formula, whether it came from a
rule or a law.

## Phases

1. **Core:** R-mcsize-7 to 9. Read, synthesize and write version 2.
2. **Composer, one size:** R-mcsize-1 to 5, 10 and 12, and the export. The two traps above are closed at the end of this phase.
3. **Family:** R-mcsize-11.
4. **Verilog-A and the other readers:** R-mcsize-14 and 15.
5. **Stock cells, the rewrite action, examples and docs:** R-mcsize-6 and 13; the user pages `model-composer.md`, `cmodel.md`, `file-formats.md`, `process-kits.md` and `cli.md`.

Phase 2 must not ship without phase 1. Between phases 2 and 3 a family document with laws is refused with a sentence.

## Gates

One test each, none of them timed:

1. **A law equals its rule.** One model written both ways, through the rewrite action, gives the same element values to 1e-12 relative at three sizes
   that differ in `N`, in `W` and in both.
2. **An existing model is untouched.** A model without size parameters re-exports as version 1 with the same bytes, and a network with an ordinary drawn variable called `N` behaves as
   before.
3. **The law survives export.** `Ld = Lfix + Lf*N0/N` exported, placed at 4 and 100 fingers, gives both inductances.
4. **A family recovers a two-part law.** On the synthetic switch family with such a feed, both coefficients return within 5 %, and the held-out size
   validates. With the best single named rule the same data fits measurably worse: that is the reason for the feature. (`Benchmark`.)
5. **The refusals.** One size with a two-part law; a rule stated on a coefficient; a law that is not finite at the placed size.
6. **Verilog-A** gives the same network values as the `.cmodel` at a second size.

## Risks

- **Two-part laws need spread in size.** Noise in the data turns directly into error in the split when the sizes are close. The report must give each coefficient's
  standard error, and the fit's identifiability check must treat coefficients as it treats any value. If gate 4 cannot reach 5 % with three sizes, report
  what spread it needs rather than widening the tolerance.
- **A shared network cell.** One network cell can serve several documents. Rewriting its rules as laws changes all of them, hence the notice in R-mcsize-6.

## Not in scope

- Size parameters for pad networks: pads are removed at each size's own measurement, and are not part of the model.
- Laws for the core's currents and charges, which scale with total periphery by construction, or for the thermal network.
- A fit that proposes the form of a law.
- Other names for the size parameters. A kit that calls them something else maps them on the instance, as it does now.
