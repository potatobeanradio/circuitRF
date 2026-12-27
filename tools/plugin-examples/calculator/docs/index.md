# L-Network Match

Matches one resistance to another with two elements, recalculated as you type.

![A source, a series element, a shunt element and a load](img/l-network.svg)

## Using it

1. Type the design **Frequency** and the two resistances, **Source R** and **Load R**. Prefixes work: `2.4 GHz`, `1.2k`.
2. Choose the **Response**.
3. Read the two elements, and press **Place in workspace** to keep them as a cell.

| Response | Series element | Shunt element | Choose it when |
|---|---|---|---|
| Low-pass | Inductor | Capacitor | Harmonics should be reduced, or DC must pass |
| High-pass | Capacitor | Inductor | DC must be blocked |

> [!TIP]
> The shunt element always goes across the larger resistance.

[How the match works](theory.md) has the formulas and [what limits it](theory.md#limits).
