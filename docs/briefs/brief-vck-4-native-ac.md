# Brief VCK-4 — A native AC analysis

**Series:** VCK-0 … VCK-8 · **Tag:** `R-vck4-<n>` · **Depends on:** VCK-3 (for the external routes only) · **Design
note:** `vacask-and-snp2le.md` V-2, §3
**Area:** `src/Core` (the directive, source parameters), `src/Engine` (beside the S-parameter engine), the Add Analysis
dialog and a new `AcBodyViewModel`, `src/Cli` (a new `ac` verb), the MCP `run` tool, VCK-2's writers (`.ac` / `ac`),
the Data Display presets, `docs/design/cli.md`.

## The gap

circuitRF has no small-signal response to a source: a filter's or an amplifier's transfer from a voltage at one node to
another, around the DC operating point, can only be read through ports and S-parameters.

## Requirements

**R-vck4-1 — The directive.** `analysis AC1 type=ac Start=… Stop=… Points=… Log=yes|no` (and `Step` for a linear sweep,
as the S-parameter directive takes its frequency keys, with the same units handling). Every parameter an expression.

**R-vck4-2 — The stimulus.** `AcMag` (default 0) and `AcPhase` (degrees, default 0) on every voltage and current source
type. A source with `AcMag=0` is not a stimulus. They change no other analysis.

**R-vck4-3 — The engine.** The DC operating point, then the linear solve the S-parameter engine performs, with the
sources' AC values as the excitation instead of the ports. Ports are their terminations. Cubes: `V[net, freq]` and
`I[probe, freq]` (complex, every labelled net and every `IProbe`), and `OP.V[net]`. A bench with no stimulus is refused,
naming `AcMag`.

**R-vck4-4 — The card.** In the Add Analysis dialog as **AC**; Start, Stop, Points, Log on the card. The Solver row per
VCK-3's rule, offering ngspice (`.ac`) and VACASK (`ac`) when found. A preset plot: dB and phase of the first labelled
net.

**R-vck4-5 — The external routes.** VCK-2's writers gain the analysis and the sources' AC keys; VCK-3's runner reads the
complex vectors into the same cubes.

**R-vck4-6 — CLI.** `circuitrf ac <bench>`, following the run verbs' anatomy (`cli.md`): `--set`, directive overrides,
`-o` export.

## Gates

1. **Closed form.** An RLC low-pass and an RC high-pass against their transfer functions, to 1e-9.
2. **Nonlinear OP.** A BJT common-emitter stage's gain against the same stage's S21 from the native S-parameter run with
   the equivalent terminations.
3. **External** (skip with a reason when not discovered): the RLC against ngspice and VACASK, the same tolerance they
   meet.
4. **The card**, UiSnapshot PNG, looked at.

## Not here

AC noise (a later brief, if asked for); a transfer-function analysis.
