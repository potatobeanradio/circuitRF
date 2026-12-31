# Flip Chip

One GaAs die mounted twice on a laminate: wire-bonded face up, and turned over on copper pillars. A circuit run gives S21
of both in a second, and a **3D EM** setup solves the same board in **EMerge**. A second bench, **Stack**, mounts dies
face down at two levels: on a silicon interposer, in a package, on a board.

![Compare in 3D: the die wire-bonded at the back, and the same die turned over on its pillars in front.](pictures/compare-3d.png)

## Run it

1. Open **Compare** and press Simulate. `Compare.cdd` opens with both circuit curves.
2. Open Compare's 3D view and run its setup **EMerge**, 1 to 40 GHz. It took 1.6 minutes and 6.7 GB on a 10-core laptop
   with 16 GB. The setup uses the *Standard* mesh. *Draft* reads the flipped die's reflection
   about 1 dB higher at 10 GHz.
3. Open `Compare EM.cdd`: 3D as lines, the circuit dashed.

No results ship. EMerge is installed from **Settings ▸ Solvers**.

![S21 of the wire-bonded die and of the flipped one, from 3D EM and from the circuit, 0.5 to 40 GHz.](pictures/results.png)

| S21 | Wire-bonded, 3D | Wire-bonded, circuit | Flipped, 3D | Flipped, circuit |
|---|---|---|---|---|
| 10 GHz | −0.31 dB | −0.78 dB | −0.29 dB | −0.12 dB |
| 20 GHz | −2.1 dB | −2.0 dB | −0.49 dB | −0.20 dB |
| 30 GHz | −8.5 dB | −10.2 dB | −0.44 dB | −0.26 dB |
| 40 GHz | −8.6 dB | −13.1 dB | −0.47 dB | −0.33 dB |

Both say the same thing about the choice: the wires fail above about 16 GHz, and the pillars go on past 40. The bond wire
is long because the tool that places it needs room. It rises 300 µm over the die and lands 300 µm outside the die's edge,
so that the tool's tip clears the edge on its way down.

Each wire array says what its ends stand on: **Start landing** *Line or lead*, **End landing** *Die or chip*. With that the
circuit puts the start of the wires' failure where 3D has it.

## Why the 3D run matters

The die was designed face up, with a 50 Ω line over the ground on its back. Turned over, that line faces the board, and
**the board's metal acts as a second ground plane, or shield, over it**. Its impedance drops. The circuit model of the
line knows only the die, so it cannot see this. The 3D solve does:

![Reflection of the flipped die: about −13 dB in 3D at 20 GHz, where the circuit says −30 dB.](pictures/reflection.png)

- The plane is 140 µm from the die's line. The Line Calculator puts the 76 µm line at 48.7 Ω in the open and at 45.0 Ω
  with a shield at that height. Copper on the board's top metal, 60 µm away, would make it 39.2 Ω.
- The pads, the pillars and the lands add capacitance of their own, which 3D also has.

**Try it.** Cut the plane out under the die: in Compare's layout, take an 800 × 600 µm window out of *Metal 2* under the
flipped die, inside its ground pads, and run the setup again.

| Flipped die, 3D | Plane under the die | Plane cut out |
|---|---|---|
| Reflection at 10 GHz | −14.8 dB | −17.0 dB |
| Reflection at 20 GHz | −12.8 dB | −16.7 dB |
| Reflection at 30 GHz | −16.4 dB | −27.5 dB |
| S21 at 20 GHz | −0.48 dB | −0.33 dB |

The other way is to design the die's line for the ground it will have.

The circuit is for a first look and for choosing between mounts. Trust the 3D solve for the numbers of a mounted die.

## Mount a die yourself

1. In a new layout, place **Line Die** and set **Mount** to *Face down* in Properties.
2. Press **Add Bumps…** and press OK. Choose *This layout, under the part* in **Draw in** to leave the die's cell as it is.
3. Open the 3D view, or run LVS.

The lands on the board are made for you.

## The cells

| Cell | Views | What it is |
|---|---|---|
| **Line Die** | schematic, symbol, layout | 1.2 × 0.7 mm of GaAs with a 1 mm line, ground pads at both ends and vias to the back |
| **Bumped Die** | schematic, symbol, layout | The same die with a 75 µm copper pillar on every pad |
| **Compare** | schematic, layout, 3D | The bench: Line Die on bond wires, Bumped Die on its pillars. The 3D view has the EMerge setup and four lumped ports |
| **Interposer** | schematic, symbol, layout | Silicon with a Bumped Die face down on it, and 100 µm solder bumps on its own back |
| **Package** | schematic, symbol, layout | A laminate with the Interposer, a second Bumped Die face down beside it, and 300 µm balls underneath |
| **Stack** | schematic, layout, 3D | The bench: the Package on a four-layer board |

`Compare.cdd` plots the circuit run and `Compare EM.cdd` both. Four technologies are in `tech/`, each with its own bump type on its **Bumps** tab, except the
board's: a bump belongs to the part that carries it.

## The bumps in Compare

The schematic has a **BUMPS** part under the flipped die, with every pillar's position in its `Map`. It gives the coupled
inductance and the capacitance of the whole joint. Ground is wired on both sides of it, since the ground pillars are the
return path.

## Stack

![Stack in 3D: a die face down on a silicon interposer and a second die face down beside it, in one package on a board.](pictures/stack-3d.png)

The signal enters the package through a ball, crosses the interposer and its die, then the second die, and leaves through
another ball. No bump is drawn in these schematics, so each joins the two pads it touches, and LVS says how large it is.
Every part's height comes from the bumps under it.

Run LVS on each cell: a part is compared by its pins, and its inside when you run its own cell. Move any bump on to
another net and the cell it is placed in stops matching.

## Messages you will see

`circuitrf check` gives one warning for each of Line Die, Bumped Die, Interposer and Package: they declare no analysis.
They are parts; the analyses are on the two benches.
