# `src/Design/Layout/Lvs/` — findings

---

## A line lying on another net's copper compared clean (2026-12-30)

A placed bend lay over the grounded land of a capacitor. LVS reported 0 errors; the 3D solve of the same layout showed the short.

- **Cause.** A line's, bend's, tee's or spiral's metal leaves the partition (`LayoutReadBodies`), since one piece of metal would short the part's own ends. The part is read at its pins, and nothing asked what
  the metal between them lies on. The pads under it kept their nets, so nothing disagreed with the schematic. The documentation named the limit and said an open would be reported; none was.
- **`PartCopper.Report`** asks after the nets are known: each piece of such a part's metal, against the partition's copper on its level and against every other such part's. Shared area thicker than the partition's
  hairline, and no pin on that metal on the other's net, is `lvs.part.copper-short`. The nets are those of the pins on that piece, not of the part: a coupled line's strips are two pieces.
- **A land laid on its own line part-way along is an open already**, since the schematic joins it at the line's end. `PartCopper.Meant` drops the finding where an open names both nets. Twenty
  shipped example cells are of this kind, parts drawn before their generator changed its lengths; each had its opens before.
- **Not reported**: a touch at an edge, copper that no terminal is on, a ground via on ground. A part that stands in a package is above the board and is not asked.
- The check at placement (`PlacementOverlaps`) had found it, as a warning among others. A plugin's Place now reports such an overlap as an error and `plugin run --place` ends with 1; the cells are placed either way.

## Plain MMIC artwork could not pass LVS: the GaAs deck, copper bodies, and naming (AA-2, 2026-10-06)

An agent's filter, drawn as plain shapes on the shipped GaAs technology, reported "0 devices" and an
error per schematic part: the technology had no recognition deck. Writing the deck was not enough on
its own, for three reasons.

- **A line, a spiral and a via barrel are copper, so recognising them was not enough.** The
  resistor and capacitor rules work because their bodies (a resistive film, a dielectric) join
  nothing. A line read as a recognised device still shorted its ends through its own metal, and a
  backside via still put its pad on ground — the placed-line problem `LayoutReadBodies` solved,
  arriving again for recognition. `DeviceRule.CopperBody` takes the body out of the partition:
  `DeviceRecognition.Cut` computes it BEFORE `CopperPieces.Build`, and every body found is cut,
  accepted or not, because which candidates are accepted depends on terminals read on the cut
  partition. Terminals are evaluated on the cut copper too (`DeviceCandidates.Find`'s `cut`):
  otherwise a MIM bottom plate continuous with a marked line found its interior point inside the
  removed line and landed on no piece. `CopperCut` is opaque so nothing under `Lvs/` touches Clipper.
- **The via's far end and a stub's far end are undrawn.** `DeviceRule.GroundTerminal` adds ground
  as the last terminal, exactly as a placed `VIAGND` gets it. A copper-body LINE with one drawn end
  is an open stub and gets an open net — a resistor with one pad is still a rejection.
- **A line has no layer signature.** Metal1 under nothing distinguishes a line from a pad. The deck
  adds two drawn-only marker layers (Line Marker 20/0, Inductor Marker 21/0). The line rules are per
  metal level, because a rule cuts every layer its body names: `and(or(1/0, 2/0), 20/0)` would have
  cut an airbridge crossing the line.

**Recognised values compared "exact", and a correct capacitor failed.** An area measured off a
polygon and a typed capacitance agree to 15 digits, not the last bit, and a recognised parameter
carried `UnitDimension.None`. It now carries the dimension its rule's name implies (`R`, `C`, `L`,
and a line's `W`/`L`), used only when the schematic parameter states none.

**A line's substrate parameters warned on every recognised line** — the 2026-09-24 problem again,
since a recognised device has no `Generator`. `LvsDevice.Recognized` routes them to one
`lvs.recognize.not-stated` info line per rule.

**Unnamed, one mis-wire is twelve findings.** Recognised devices carry no designator, so matching is
structural, and colour refinement on a small, connected die sends one moved capacitor everywhere: every
device came back unmatched. A recognised body now takes its designator from the `Component` field of
its shapes (two different names: `lvs.recognize.component-ambiguous`, and neither is taken). With
names, the same fault is one `lvs.terminal.wrong-net` line naming both nets. Net labels on the copper
did not help here: they anchor nets, and the devices still diverged.

`examples/LVS/tech/mmic-GaAs_2LM_100um.ctech` must stay byte-identical to the shipped file
(`ProvingDesignTests`), so it carries the deck too. `examples/PDK PCells/tech`'s copy had already
diverged and was left alone, as was the in-code `StarterTechnologies.MmicGaAs` in `src/Ui`.

Gate: `tests/Ui.Tests/Lvs/MmicRecognitionDeckTests.cs`.

---

## A microstrip board: 14 errors and 20 warnings, 4 of them real (field report, 2026-09-24)

A five-line filter (three series `MLIN`s, four shunt parts, four open stubs) reported 14 errors and
20 warnings. The designer could not read the first one. Three separate causes:

- **A line shorted its own terminals.** The §13.7 spiral limit, at board scale: a placed part that
  IS copper put both of its terminals on one piece, so every series line shorted its neighbours and
  every stub shorted its open end. Ten of the fourteen errors came from this. Fixed in
  `LayoutReadBodies` (its header gives the rule), which also closes `Bias tee`'s one short.
  - **Coincident pins are joined only between bodies.** Every other part's pin sits on its own pad
    copper, so the ordinary lookup already finds it.
  - **A comparable cell is never a body.** The first cut let a `--flat` run read a die (a cell with
    its own schematic) as a body, and `AssemblyTests`' flat control caught it. Flat means one graph
    of all the die's metal.
  - **Not handled:** a pin landing part-way along another line, with no pin there, reads as an
    open. A finding id for it was considered and left out. The comparison already reports the open,
    and a new id needs a catalogue entry, a docs row and a producing fixture.
- **Five substrate parameters warned on every line.** `Er`, `H`, `T`, `Sigma` and `TanD` are the
  circuit's, and the `MLIN` generator never takes them. R-lvs10-2d read "the artwork states values
  and not this one" as "a different generator". That is wrong when the artwork was drawn by the
  component's own generator. `LvsDevice.Generator` now carries the built-in kind on both sides, and
  such a parameter is one `lvs.property.not-drawn` info line per generator.
- **The sentences named internal indices.** "Schematic net '6' is 2 separate pieces of copper:
  net 2 (L1.2, ML7.1, ML7.2); net 3 (…)" listed every pin on every island, and "net 2" is a number
  nobody drew. Open, short and wrong-net now name the net's own pins first, then what else that copper
  reaches. A layout net is named by the parts on it. **The `net`/`nets` argument VALUES are
  unchanged** because `LvsWaiverKey` builds waiver identity from them. The new wording rides on new
  arguments (`subject`, `members`, `pair`, `carries`, `reaches`).

What is left on that board is real. `ML5`, `ML6` and `ML7` are identical stubs placed in each
other's positions, and that produces two opens, a short and a wrong-net line. No check says
"these designators look swapped" in so many words. That would be the next improvement.

## An LVS waiver key must NOT reuse `LvsFinding.Key` (brief-lvs-12-gui.md R-lvs12-4b)

`LvsFinding.Key` is `DrcEngine.KeyFor`'s form: id, objects, **and the marker's exact box**. Its own
doc comment said "brief 12 consumes it"; brief 12 says the opposite, and the difference is the whole
point of R-lvs-53.

- A **DRC** waiver names a *place*. Moving the shape stops it applying, correctly — the place no
  longer exists.
- An **LVS** waiver names a *relationship*: "R7's pin 2 is deliberately not connected". That
  survives moving R7 across the board, and it stops being true the moment the **schematic** changes.

Keying an LVS waiver on a box would be wrong in both directions at once: silently un-waived on every
re-route, and kept alive across the schematic edit that invalidated it. So `LvsWaiverKey.For` is a
second, independent key — `(id, the schematic-side identity, the terminal)` — read off the
diagnostic's **typed arguments**, because the id is the contract and the sentence is not (R-lvs8-2a).
`LvsFinding.Key` is kept and still used, for what it is actually good at: identifying which row's
marker is selected.

**It is an argument PREFERENCE ORDER, not a per-id table.** `LvsReport` already holds the table
saying which argument of which id names an object; a second copy here would be the same fault twice,
drifting silently because nothing compares them. The order is
`schematicPath, path, nets, net, designator`, then the finding's own `Objects`, then the id alone
for a run-level line — the designer's own name for the object, on the schematic side wherever there
is one, and never a coordinate.

## The waiver is applied in `LvsRun`, not in either surface

Both the CLI and the panel honour waivers because `LvsRun.Run` applies `layout.LvsWaivers` to the
findings before returning — the same argument that put the whole comparison behind one entry point.
A sub-cell's findings arrive already marked against **its own** `.clay`, which is right: a waiver is
a statement about the drawing it is stored on.

**The run still writes nothing** (R-lvs12-4g, and `check`'s R-aut4-6). It reads the list and hands
back marked findings; the list on the document is untouched, which is what keeps a comparison usable
on a read-only tree and on a workspace another process has open. There is deliberately no `--waive`:
a waiver is a deliberate, reasoned act performed beside the thing being waived.

---

## An empty wBond array is NOT "an ordinary mid-design state" (brief-lvs-13-assemblies.md R-lvs13-4d)

The brief asks for an array with no wires to read as two opens and to be no error, on the grounds
that it is a normal state of a design being drawn. **The extraction half of that is done and gated.
The premise behind it is false**, and it has been false since WB-B:

- `WBondDesign.Validate` **refuses** an empty array — it makes the mapping matrix rank-deficient and
  the array-basis inductance singular, and the refusal is deliberately there rather than in the
  linear algebra so the failure names its cause.
- The schematic's own array editor **cannot create one**: a new array arrives carrying a default
  wire, for exactly that reason (`ParameterEditorViewModel.WBond`'s own header says so).

So the state is reachable only by hand-editing a document, and a design in it does not elaborate.
LVS reports the elaborator's own sentence, unmodified, and the layout side still reads the array as
two opens and invents nothing. `AssemblyTests.AnArrayWithNoWiresIsTwoOpensAndNotAWBondFinding`
asserts BOTH halves — the reading and the refusal — so that nobody later reads the passing test as
evidence the state is supported.

## A cross-technology layer REMAP silently unmakes a sub-cell's boundary pads

Found building brief 13's fixture, and it is the reason `LvsRun` now supplies `resolveTechAt`.

`LayoutReadHierarchy.CopperFor` keeps a module's shape in the parent's partition when that shape
covers one of the placement's declared pins **on that pin's own layer** (`shape.Layer == layer`).
The pin layers come from `PlacedPins`, which projects them in the SUB-CELL's own numbering. The
shapes, by then, have been through `LayoutDesignFlatten`'s cross-technology reconciliation and may
carry the PARENT's numbering instead.

When the two differ — a die whose metal is layer 7 named `Top`, reconciled by name onto a board's
layer 1 — every boundary pad fails the test, leaves the partition with the rest of the module's
internals, and the die reads as a part whose every pin is on no copper. The symptom is
`lvs.pin.no-copper` on a correctly-abutted die, plus every bond wire landing on nothing, and it
appears only when two technologies are in play.

**Not fixed here, and the brief's own fixture is why it did not have to be:** R-lvs13-2a is about a
layer-number COINCIDENCE, so the assembly fixture puts the die's metal on the same key the board
uses (layer 1, named the same in both technologies), which reconciles to the identity and exercises
the case the brief is actually about. The remap case is a real gap in the hierarchical reading, it
is recorded here, and it wants either `PlacedPins` to reconcile alongside the shapes or `CopperFor`
to compare on the reconciled key.

## `LayoutRead.NetTable` is internal, deliberately

A bond wire's foot is located by the same point-in-piece lookup a pad is, so it has to arrive at the
SAME net table — `AssemblyRead.Emit` takes it rather than building one. A second table would give
one design two numbering schemes and two answers to "is this wire on the input net", and nothing
would compare them. The `out LvsGeometry` overload of `LayoutRead.Read` went internal with it, which
cost nothing: `LvsRun` was its only caller.

## Recognition reads a resistive film that is NOT a stackup conductor — and it must (brief 14)

The deck's first rule is a NiCr resistor: `Body` is the resistive-film layer, `Terminals` are
Metal1. Two things about that layer pull in opposite directions and both are load-bearing.

**The body must be VISIBLE to the region evaluator.** `LayerRegions.Build` drops a declared drawing
layer no `Conductor` or `Via` stackup entry claims, so a soldermask opening cannot join the copper
under it. A nitride window is dropped by the same clause, and `MIM Metal AND Nitride` — the deck's
own second example — would then evaluate to nothing and recognise nothing, **silently**. So
`DeviceCandidates` passes `electricalOnly: false`, which is the reading `DrcEngine` already performs
for its own regions: a DRC rule measures a mask clearance too. The drop is a question about
CONNECTIVITY and it still applies to the partition, which is where terminals get their nets.

**And the body must NOT be a stackup conductor**, or every resistor it recognises is shorted. A
recognised resistor's two terminals are two nets only because nothing joins the two Metal1 pads at
DC; declare the film a plain `Conductor` and the partition unions the body with both pads, the
device comes back with its terminals on one net, and the comparison reports an open circuit's worth
of findings about a correct design. That is the technology author's decision, not the recognition
pass's, and there is nothing here that can detect it — the geometry of a correct resistor and the
geometry of a shorted one are identical.

## The ambiguous-axis rule is judged per FORMULA, not per candidate

R-lvs14-3c says a body within a few percent of square "does not guess", because a resistor read the
wrong way round is off by (L/W)². Applied per CANDIDATE it would fire on the deck's own MIM
capacitor, which is square by construction and whose `C = CapDensity * Area` has no opinion about
which way is along. So the withholding is decided by whether the formula actually references
`Length` or `Width`, and a rule that reads neither is unaffected.

The device is still EMITTED in either case, with its terminals, claiming nothing about the
parameters that were withheld. That is R-lvs3-5a's rule applied one level down: a device the
comparison cannot fully handle must still appear in the count, or the two sides disagree about how
many parts there are for a reason the report never gave. Brief 10's compare-only-where-both-claim
then does the right thing with a device that claims nothing.

## `Length`/`Width` are the MINIMUM-AREA rectangle, not the bounding box

An axis-aligned bounding box was the one-line candidate and it is wrong for exactly the artwork this
feature is for. A NiCr body drawn at 30° measures longer and much wider than it is, and
`R = SheetRho * Length / Width` comes out low by a factor of several with nothing saying so — the
same silent class of error the ambiguity rule exists to prevent, arriving by a different door. So
`DeviceCandidates.MinimumAreaRectangle` runs rotating calipers over the convex hull, which is exact
for a rectangle at any angle (including one the flatten turned into a polygon) and yields the
principal axis as a direction rather than as a guess about which way is up.

## `Kind` is a STRING in the `.ctech`, and that is not laziness

`System.Text.Json` throws on an enum member it does not know. A deck carrying one typo in `Kind`
would make the whole TECHNOLOGY unloadable — the layer table, the stackup and every DRC rule with
it. R-lvs14-2d requires an unknown kind to be a `check` error listing the real ones, which it cannot
be if the file never opens. The same argument keeps `Body` and `Terminals` as text: a malformed
expression is one unusable RULE, reported by name, and the rest of the deck still runs.

`Terminals` reads a bare string OR an array (`StringOrStringsConverter`) and always writes the
array, so a hand-edited one-layer rule reads naturally and a round trip is still stable.

## The deck's problems land under `TechProblemArea.Drc`, not an area of their own

`TechProblemArea` names the EDITOR TAB whose fields would fix a problem, and R-lvs14-4d ships no
rule-authoring UI. A `Devices` member with no tab behind it would count on no tab header and would
be invisible in the Technology editor — reported by `circuitrf check` and nowhere else, which is the
half-visible state the enum exists to prevent. The deck is hand-edited beside `DrcRules`, in the same
file and the same layer grammar, so the DRC Rules tab is where someone editing one is already
looking.

## A fresh `Evaluator` per candidate, or every device after the first is wrong

`Evaluator` memoizes by `scope::name`. One shared across candidates answers the second body's
`Length` with the first body's — every device after the first silently carrying the wrong geometry,
with every value plausible and nothing to compare it against. The scope chain is
`device -> technology`, so the constants resolve once per candidate and their own cycle detection is
the engine's.

---

# The LVS series' own traps (brief-lvs-15-docs-and-example.md §3b)

Six things whose failure mode is **silence** — a clean report over a broken design, or a broken
report nobody can act on. They are collected here because each is the kind of defect no test catches
by accident: the output looks right.

## 1. The precedence inversion — recorded next door, and it is the big one

`src/Design/Layout/Extraction/RESOLVED.md` holds it in full, because that is where `PinNaming`
lives. The short form, because it is the single most important fact about this subsystem:

railRF's rule is *net(pad) = the schematic's own binding, else the net stated on the copper*. Read
that way, **LVS asks the artwork what the artwork says, gets the SCHEMATIC's answer back, and every
net on every design matches** — no exception, no warning, no finding. A tool that passes everything,
and nothing about the output looks wrong.

`PinNaming` is an **enum**, it is **required**, and nullable delegates were rejected precisely
because null-means-artwork-only is a shape a later caller re-enters by accident. Making the caller
write the word is the whole mechanism.

## 2. The undrawn ground reference, and why the reminder is unconditional

`LayoutRead` infers net 0 for a via terminating on a ground-reference conductor **that draws no
layer**. The shipped MMIC technology's `Backside Metal` is exactly that: a die's backside metal
exists in the stackup and nowhere in the artwork, so read naively every grounded device on that
process is **open**.

**What it costs read the other way round is worse, and it is why the rule is narrowed.** The note's
R-lvs-15 says *every piece on a ground-reference conductor's drawing layers, if it has any, is net
`"0"`*. Three of the four shipped PCB technologies flag their **bottom copper** as the ground
reference (and the four-layer one flags it *beside* its real inner plane). Applied literally, every
bottom-side trace on a two-layer board becomes ground, they all merge, and the board **passes LVS
while being one short** — the exact failure this series exists to prevent. No rule keyed on the flag
alone can separate the four-layer technology's real plane from its routing layer, because both carry
it. So a reference conductor **with** drawing layers is ordinary copper and is read from the artwork
like everything else. `ADrawnGroundReferenceIsOrdinaryCopperAndNotOneNet` is the gate.

**`lvs.ground.reference-undrawn` is INFO, unconditional, and fires on a clean run.** It is not a
warning because nothing is wrong, and it is not suppressible because **this is the one inference in
the whole extraction the user cannot check by looking at their own screen**. It names the stackup
entry and the number of vias that reached ground through it, so the reader can count them against
what they drew. A reminder that only appears when something else is also wrong is a reminder nobody
sees on the run that mattered.

## 3. The terminal map's four derivations, and the one that must not be a fallback

`TerminalMap.Resolve` answers *which layout pin is which schematic port*, and **returns which rule
produced the answer** — the whole point, because the four are not equally trustworthy and the
consumer has to be able to say so.

| | |
|---|---|
| **declared** | the `.ccell` states it |
| **imported** | R-lvs1-3a's import table, from the source the part came in from |
| **by name** | every symbol pin is named, and every one of those names is a layout pin name |
| **by order** | **only** when no pin on either side is named at all and the counts match |

**A partial name match must NOT fall through to positional (R-lvs1-3e), and this is the trap.**
Three of five names matching is *evidence the author meant them to match and got two wrong*.
Reading the whole cell positionally there produces a **confident wrong answer over a visible clue** —
and a wrong terminal map is not a finding, it is a comparison against the wrong pads, which
manufactures findings everywhere else and hides the real one. So `ByName` returns **null** rather
than a partial map, and the positional branch is guarded on *every* pin on *both* sides being
unnamed. The partial case is reported, naming both unmatched lists.

`ByOrder` reports `check.terminals.derived-by-order` at **warning** on every run that uses it,
including an otherwise clean one, because it is a guess that is usually right — and "usually right"
is the dangerous kind.

**`None` covers two states and only one is a failure.** See §13.4 of `docs/design/lvs.md`: applied
literally the note's ladder errors on a cell with a symbol and no layout, which is most cells in
every workspace. `Terminals: []` in a `.ccell` **derives** and does not declare, for the same
reason — it is "circuitRF made this cell and it has no terminals yet".

## 4. The terminal index in the colour hash — drop it and a drain matches a source

`LvsCompare`'s refinement colours devices and nets by their neighbours, iterating to a fixed point.
Each recolouring appends, per edge, the pair **(terminal position, the far end's colour)** —
`Recolour` adds `port[e]` *and* `endColour[end[e]]`, and `GroupSort` sorts within an owner by
`(port, far-end colour)` through three stable counting sorts.

**Dropping the port index is the invisible defect.** A resistor is symmetric, so every
two-terminal-passive test still passes. A FET is not: a device whose drain is on net A and source on
net B gets the same signature as one wired the other way round, the refinement calls them
indistinguishable, and the comparison happily pairs a drain to a source. Every other test in the
suite goes on passing — the counts agree, the nets agree, the report is clean.

It is one term in a hash, it costs nothing, and it is the difference between a comparison and a
degree count. The code says so at the line (R-lvs7-3c) so nobody optimises it away.

## 5. The nm↔DBU coincidence at 1000 DBU/µm, in its third recorded form

A wBond `Wire`'s points are `Point3` in **nanometres**; a layout is in **DBU**. At the shipped
default of **1000 DBU/µm the two numbers are numerically identical**, so a wrong conversion — or no
conversion at all — is invisible on every default-configured design and fails only on somebody
else's.

This is the third time it has been recorded (WB-C is the first, and `src/Ui/RESOLVED.md` carries the
second), which is the argument for the two rules `AssemblyRead` follows:

- **`LayoutUnits.NmToDbu` is spelled out at the call site**, not folded into a helper. The
  conversion has to be *visible* in the one place the two unit systems meet, because the reader of
  that line is the only person who can notice it is missing.
- **The fixture uses a non-default resolution and coordinates that are not round micron values.** A
  test written at 1000 DBU/µm on whole microns asserts nothing whatever about the conversion — it
  passes identically with the conversion deleted. This is the part that generalises past wBond: a
  unit-conversion test at the default is not a test.

## 6. What the list above did not predict

### An LVS waiver key must not reuse `LvsFinding.Key`

Recorded in full at the top of this file. In one line: a **DRC** waiver names a *place* and
correctly stops applying when the shape moves; an **LVS** waiver names a *relationship* and must
survive a re-route while dying on the schematic edit that invalidated it. Keying it on a marker box
would be wrong in both directions at once — silently un-waived on every re-route, and kept alive
across the change that made it false.

### The shipped example's own six faults are the oracle, and one of them is not a topology fault

`examples/LVS/` ships a correct board and the **same schematic, byte for byte**, against artwork
with six deliberate faults. Five are topology. The sixth — `R3` re-pointed from a 294 Ω part to a
150 Ω one — is the right kind of part, in the right place, with the right designator, wired
correctly, and it is the wrong resistor. **No topology check of any kind finds it**, which is why
the property comparison is not an optional extra, and why the broken board carries it.

The property **tolerances are measured, not chosen**: `Bias tee`'s four parts quantise onto a
0.25 µm grid with a worst-case spread of 0.2 %, and one E96 step — the smallest wrong part anybody
could fit — is 2.4 %. The default sits between them at 1 %. Every dimension with no measured floor
is compared **exactly**, and the report says no tolerance has been established for it rather than a
plausible number being invented.

### `Bias tee` reports one short, and it is the comparison being right

A spiral inductor is one continuous run of metal, so a galvanic extraction finds its two terminals
on one net. The comparison correctly says two schematic nets are one piece of copper. The missing
rule is that a recognised **device's** internal copper is not interconnect — §4.1 tier 3's — and
this cell is the first fixture in the repository that could show it. It is stated on the user
documentation page as a limit rather than hidden.

### Findings un-reduce, or reduction makes the report unusable

Reduction is on by default because every production LVS reduces and a fingered FET reporting as
seven extra devices is how a tool stops being run. But the reduced objects are **not the objects the
designer drew**, so every finding un-reduces before it is reported: a collapsed four-finger device
names all four. A report naming an object that exists only inside the comparison is a report nobody
can act on, which is the same rule that makes a short carry its neck and a property mismatch carry
its tolerance.

---

# Review of the shipped series (2026-09-21)

Read after the fifteen briefs landed, against the briefs and the note. Three things were wrong and
are fixed here; two are recorded because they are not what they look like.

## A board-level waiver un-waived every finding a CELL had signed off

`LvsWaivers.Apply` clears the waiver on every finding no key matches — deliberately, because that
is what makes un-waiving in the panel work: the row is removed from the document's list and the
result in hand is re-marked. A finding hoisted out of a sub-cell by `LvsHierarchy.Within` carries a
key naming the PLACEMENT (`U1/R3`), which the cell's own `.clay` cannot possibly have recorded — so
the parent's list never matches it and the clearing branch took it.

The effect was conditional on the parent having **any** waiver at all (`Apply` returns early on an
empty list), which is why it was invisible: the same design signed off one way reported six errors
and signed off another way reported seven, and nothing said which was the run's own opinion. The
section above — *"a sub-cell's findings arrive already marked against its own `.clay`, which is
right"* — is the stated intent, and the code did not do it.

`LvsFinding.InheritedWaiver` now carries the cell's own sign-off up with the finding, and `Apply`
falls back to it rather than to "not waived". The board can still waive a hoisted finding by its
prefixed key, and can still un-waive its own. `HierarchyTests` gate 11 is the claim.

## The descent stack's spelling, and the cycle it would have missed

`LvsRun` entered `Descending` with `Path.GetFullPath(cellDir)` and `LayoutReadHierarchy` consulted
it with the resolver's own answer. `GetFullPath` **keeps a trailing separator** and the resolver
never writes one, so `circuitrf lvs "cells/Amp/"` on a cell that places itself would have recursed
until the stack ran out rather than flattening and reporting it. One spelling now —
`LvsHierarchyContext.IdentityOf` — used on both sides of the test.

## `LvsReduceOptions.MeasuredNames` is inert, and R-lvs6-3c is satisfied by the clause below it

Nothing in the run path populates it: `LvsRun` passes `LvsReduceOptions.Default` or `NoReduce` and
there is no flag for it. That is **not** a hole in R-lvs6-3a, because the measure clause in
`NodeIsCollapsible` can only fire when the node carries a label and the very next clause refuses
every labelled node. A net's name here IS its label — `tb.LabeledNets` plus the cell ports on the
schematic side, the copper's own `Net` stamp on the layout side — so a node no measure could name
is a node already excluded. `ReductionTests`' own measure test says the same thing in its closing
comment.

The option is kept rather than deleted because the label clause is the one that would be relaxed if
hierarchy stitching ever carried a name that is not a label, and the measure refusal must outlive
it. **Wiring it today would be dead plumbing**, so it is documented instead of plumbed.

## Two in-process CLI test classes cannot run concurrently, and xUnit ran them that way

`LvsPanelTests` and `LvsCliVerbTests` both drive `CliEntry.Run` in process and capture stdout, and
`Console.Out` is one process-wide writer — as is `JsonRun`'s state. xUnit parallelises distinct test
classes, so both verbs' JSON documents landed in whichever buffer was installed last and the second
parse failed with *"'{' is invalid after a single JSON value"*. Reproducible on the filtered run,
not a load-dependent flake. Both classes are now in one collection
(`tests/Ui.Tests/Lvs/LvsCliConsoleCollection.cs`); every other CLI gate in the repository launches
a real process and was never exposed to it.

## The series' own gate (`R-lvs0-1`, `R-lvs0-2`) had not been written

The overview says a test parses the note's requirement numbers and the traceability table and
compares the sets. It did not exist. `tests/Ui.Tests/Lvs/SeriesTraceabilityTests.cs` is it, and it
passes as written — the table does cover `R-lvs-1 … R-lvs-55` with no hole — so what it buys is the
next requirement somebody adds to the note.

## Where the shipped GaAs deck's two constants come from (AA-2)

`TfrSheetResistance` = 50 Ω/sq is the thin-film resistor value published most often in open GaAs
pHEMT process datasheets: 0.25–0.5 µm power and general-purpose processes state 50 Ω/sq NiCr or
TaN, some offer 20 Ω/sq beside it, and the fine-gate (0.1–0.15 µm) low-noise processes state 30
Ω/sq. A 100 µm, two-metal stack is the first kind, so 50. `MimCapDensity` is not a separate
number: it is ε0·εr/t of the stackup's MIM dielectric (6.8, 0.2 µm → ≈300 pF/mm²), inside the
published 250–630 pF/mm² range, and a test holds it equal to the stackup. Neither is a specific
foundry's figure; a user with a real process edits the `.ctech`.

**Neither is declared in the deck.** AA-1 put the sheet resistance on the Resistor layer
(`LayerDef.SheetResistanceOhmPerSq`) for the TFR model, and MIMCAP reads the film directly, so a
`Constants` entry for either would be a second copy that an edit to the layer or film leaves behind.
`DeviceRecognition.ConstantsOf` binds both from `MmicStackResolver` — the resolver the models use —
in an outer scope; a `Constants` entry of the same name still overrides, for a measured density.

## A library cell drawn by a generator (`LayoutGenerator`)

**How a kit part's extra symbol pin is compared.** A kit part's schematic device has one terminal per symbol pin;
the generated cell's device has one per generated pin, from the generated cell's own terminal map. The comparison
joins the two port by port NUMBER (`LvsCompare.Joined`), so a fourth symbol pin against a three-pin cell is simply
never joined: it is not compared and nothing says so, and the first three are joined by position whatever their
names. A cell that names its generator reads its placement through ITS OWN declared map instead (`LayoutRead`,
handed the schematic's generator-drawn instances by `LvsRun`), so its ports reach the generator's pins by name; a
row with no `LayoutPin` is left out exactly as the kit part's extra pin is, and `lvs.terminal.not-drawn` says so
once per cell and port.

**A count declared Int arrived as a Real.** `ResolveComponentLayout` passed every resolved number as a Real, so an
instance's `turns = 3` reached a kit generator as `3.0` and hashed to a different generated cell from the palette's
`Int 3`. A declared Int or Bool now arrives as one (a non-whole value is rounded and the instance's report says so).

**EM read a schematic-only cell as having no layout.** `EmPartKinds` classifies by the reference, and a cell with
no layout view of its own was `NoLayout`, so `"*"` skipped it and a circuit-model EM run refused it, although
Update Layout places its generator. A generator-drawn cell is a `Part`, as a `pdk://` part is.

## A kit part valued by a corner variable did not elaborate in LVS

A schematic whose kit part's model card names a corner variable (a `.param` only the kit's corner
library defines) simulated, and `lvs` refused it with `lvs.schematic.elaboration-failed` ("expects a
number, but is set to ...") and 0 schematic devices. `SchematicRead` extracted with
`SchematicCircuit.Extract`, which binds no corners; Simulate and `check` extract with
`SchematicCircuit.ExtractInWorkspace`, which binds the workspace's corner axes and the design's
`CornerSelections`. `SchematicRead` now calls that too, and so does `PassiveSites.Read` (Place Site
Parts refused the same schematic with the same sentence). A workspace with no corner axes extracts
exactly as before. Gate: `tests/Ui.Tests/Lvs/WorkspaceCornerTests.cs`.

`PinNetwork.Read` still extracts without corners, deliberately: its VAR block is the network's global
variables, so binding a kit's corner section would turn every corner constant into a fit variable.

## A kit's generated device shorted its own terminals

A kit's generator marks its pins on a conductor's PIN purpose ("Metal1.pin") and draws the copper on its drawing
layer. `LayoutReadBodies` asked "which piece is under this pin" on the pin's own layer, where no copper is ever
drawn, so no pin of a generated transistor or coil found its own metal: `OwnCopperJoinsTerminals` answered false,
the cell was not a body, and its metal (diffusion, contacts, a spiral from end to end) stayed in the partition and
joined every terminal — every net through a transistor reported as a short, and a lone transistor read as one net.
`ResolveTerminal` already fell back to the conductor a pin-purpose layer belongs to (`EmPinConductor`, brief-icp-10);
the body test, the body pins' reading against the parent and the root cell's boundary pins did not. All four now go
through `LayoutRead.IndexAtPin`. Gate: `LayoutNetlistTests.ALineWhosePinsAreOnAPinPurposeLayer_IsStillABody`.

**Then the emitter came out open.** A body's terminal was read at its pin's point and the corners of its end edge — right
for a line, whose pin is its end. A kit states the MIDDLE of a pin box, and the design's trace met the emitter's finger at
its edge, 0.9 µm from the point. An AREA pin (a probe just past its point, the way it faces, is still in its own metal —
`EmCellCutout.AreaFace`'s test) is now met anywhere along its own metal: the parent's pieces that overlap or touch that one
piece of the cell's own copper join the terminal (`CopperPieces.PiecesMeeting`, in Extraction because it is geometry). An
edge pin is read as before. Gate: `LayoutNetlistTests.AnAreaPinIsMetAnywhereAlongItsOwnMetal`.

**And then base and collector were one net.** The partition reads copper on one layer closer than
`LayerRegions.HairlineGapDbu` (1 µm) as one piece — a Gerber's rounding gap. A transistor's base, emitter and
collector Metal1 fingers are 0.2 µm apart, so in the device's own reading they are ONE piece, and reading the base's
pin by its whole piece put the collector's trace on it too. An area pin whose piece holds another terminal's pin is
read at its point. Gate: `LayoutNetlistTests.AreaPinsSharingOnePieceOfMetal_AreReadAtTheirPoints`. The 1 µm close itself
is left as it is; on a sub-micron process it also joins two parent traces drawn closer than 1 µm.

## A cell pin on the end of a line was read as an open (brief-pk-8, 2026-12-05)

A cell whose ports sit on the ends of a microstrip line (an amplifier's RF input and output) failed LVS with both pins
open. A line, tee or spiral is a BODY: `LayoutReadBodies` takes its copper out of the partition and reads its pins at
its ends. `LayoutRead.BoundaryNetsOf` looked a cell pin up only in the partition (`IndexAtPin`), so a pin standing on a
body's end found no copper there and its net was -1. `BoundaryNetsOf` now asks the bodies too
(`LayoutReadBodies.TryResolveAt`: a body pad on the pin's layer at the pin's point) when the partition has nothing.
Gate: `LayoutNetlistTests.ACellPinOnALinesEnd_IsThatEndsNet`. Every other example's LVS result is unchanged.

---

## A die of another technology inside a package could not be read (2026-12-17)

A GaAs die standing on a DFN package's pad, on a PCB layout, reported that the die was drawn on a different
technology whose layer mapping had not been confirmed, and its bond wires found no copper under their feet.
A part held inside a package is not board artwork: the package's mould keeps it off the board, and its own
process is the one its layers mean. `PackageInsides.Read` now flattens such a part through its OWN technology
(`ChipCells.OwnTechnologyOfChip`), takes its box and its boundary copper from that flatten, and reads each wire
foot and pin net against the chip's own pieces, keyed by (chip, partition). `LayoutRead` reports the
cross-technology mapping only for cells that appear outside a package. Gate:
`PackageWireTests.ADieOfAnotherTechnologyIsReadInItsOwn`.

A die whose line was drawn over its own pins shorted A to B in the hierarchical read, because a module keeps
only its boundary pads and the line's body covered both. That is a drawing error, not a reader one: the
example die's line now stops between its pads.

## A two-die package: feet on the back metal, and capacitors of two sizes in parallel (DOH-7, 2026-12-17)

Two defects in a packaged two-die design, both silent until the comparison was read closely:

- **Every foot on a die with back metal was on one net, read flat.** `PackageInsides.TryFoot` took the first piece at the
  foot's point, and a die's back metal, drawn first and lying under the whole die, came first. The gate and drain pads of
  one die were then one net. A foot now lands on the piece of the highest conductor there (`TopPieceAt`). Read
  hierarchically the back metal is not a boundary pad, which is why the example's die never showed it. Gate:
  `PackageWireTests.AFootOnADieIsOnItsTopMetalNotOnItsBack`.
- **A 12 pF 0603 beside a 10 uF 1206 was one capacitor on the schematic and two on the board.** The parallel key held the
  land pattern's folder, so two placements of different land patterns never grouped, and the pair came out as one part
  missing on each side. A land pattern whose counterpart is a capacitor (`LvsDevice.StandsFor`) is now keyed as a capacitor.
  Gate: `ReductionTests.TwoLandPatternsStandingForCapacitorsInParallelBecomeOne`. **Capacitors only**: keyed the same way,
  resistors of different land patterns merged too, and on the proving board a re-pointed link or a spur that puts two
  resistors in parallel then reported a missing part beside the real fault (`ProvingDesignTests`, F1 and F4).

## A die is a leaf in hierarchical LVS (2026-12-17)

A cell with both a schematic and a layout was descended into and compared on its own. A die drawn in its own technology is such a
cell, and its schematic is often a device model while its layout is pads: the two-die package reported every model element of
both dies missing. A chip (`ChipCells.IsChip`) is now a leaf in a hierarchical run as it already was in a flat one: its pins are
compared at the parent, with one note per cell type (`lvs.hierarchy.chip`), and its inside is compared by running LVS on its own
cell.

Reading it as a leaf exposed a defect the flat run already had: a chip inside a package kept all its copper in its own partition,
so a die whose inside joins two pads (the 3D Package example's through line) read its two bond wires as one net, a short.
`LayoutRead.LeavesIn` now cuts every part inside a package back to its pins, as a module's boundary pads are. The example's LVS is
clean in both modes. Gate: `Em3dPackageExampleTests.Gate6_TheDfnBoardIsOneCellFromSchematicTo3D`.
