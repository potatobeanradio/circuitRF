# Brief S2L-6 — snp2le upstream

**Series:** S2L-1 … S2L-6 · **Tag:** `R-s2l6-<n>` · **Depends on:** the snp2le author's answer · **Design note:**
`vacask-and-snp2le.md` §6
**Area:** a fork of snp2le (outside this repository), the plugin's own repository `circuitrf-snp2le` (the switch to the new interfaces).

## The gap

The plugin reaches snp2le through internal Python names that its author should be free to change, cannot follow a long
fit's progress except through those internals, pulls a GUI toolkit into a headless environment, and cannot read back
what snp2le's own window exports. The four requests are snp2le issue #56.

## Requirements

**R-s2l6-1 — Follow the author's answer.** Each item is done only as the author agrees, in the form the author prefers.
None changes snp2le's fitting.

**R-s2l6-2 — The pull requests.** For each agreed item, a fork and a pull request, one item per pull request, each with
its own tests in snp2le's test suite and its documentation in snp2le's README:
1. `--format json`: the circuit description (ports; elements with kind, name, nodes, value, label, noisy; couplings;
   physical), the values table, the structure key and the fit's figures.
2. `--progress json`: one object per line on stderr (stage, fraction, elapsed, message).
3. The GUI as an optional extra, or whichever headless install route the author chooses.
4. A known export folder for the window opened on a file.
Each is written to snp2le's conventions (its licence headers, its style), not circuitRF's.

**R-s2l6-3 — The plugin follows.** When a release with item 1 or 2 is out, the plugin's `requirements.txt` moves to it
and S2L-4's one calling module switches to the JSON interfaces; item 3 changes the requirement to the core install; item 4
enables Open in snp2le's read-back.

## Gates

1. Each pull request passes snp2le's own test suite.
2. After the switch, S2L-4's gates pass unchanged.

## Not here

Anything the author declines.
