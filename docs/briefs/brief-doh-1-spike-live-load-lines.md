# DOH-1 (spike) — live load lines through the plugin boundary

**Status: written 2026-12-17, not started.** Series overview: `brief-doh-0-overview.md`. Ships no production code beyond what the
plugin system keeps (R-doh1-4).

Read: `docs/design/doherty-designer.md` §4 (the window, the two cursors), §12 (plugin or built-in, X1 to X4);
`docs/design/plugins.md` §3 to §6 (manifest, panel, views, the conversation); `src/Ui/Plugins/PluginHost.cs`, `PluginUi.cs`;
`tools/plugin-examples/` (`calculator`, `window`); the load-line plots in `src/Harmonica`.

## Why

The tool's main way of explaining a Doherty is the drive cursor: drag it and the load lines of both devices move together while
the operating point walks along the efficiency curve (§4). Today a plugin is sent an update 150 ms after a change, and a dragged
marker reports only when dropped. If a drag cannot be made smooth across the plugin boundary, the tool should be built in, and
that must be known before anything else is built (§12).

## What to build

**R-doh1-1. A throwaway plugin.** A two-way Doherty with ideal devices (class-B main, class-C peaking, quarter-wave inverter), from
the closed forms of §6.1. Inputs: OBO, current ratio, frequency. Output: two load-line panels (Id against Vd, one per device) and
efficiency against output power, all at the drive the slider sets.

**R-doh1-2. A slider and live drag, as a prototype of X4.** A slider parameter whose value is sent while it moves, with any request
still queued dropped when a newer one arrives. Plot data as a binary payload, not JSON numbers. Build it where the real X4 would
live, behind a manifest flag, so DOH-3 extends it rather than replaces it.

**R-doh1-3. Measure**, in a scratch harness, not a test:

| Quantity | How |
|---|---|
| Round trip, slider to drawn frame | Timestamps at the slider event, the plugin's receipt, its reply and the frame drawn |
| The same, split | Serialization, process hop, plugin compute, host decode, render |
| Frames per second during a 3 s drag | 3 plots, 50 drive points each, then 21 frequencies × 50 drive points |
| The same through Python and through C# | Both plugin languages |

**R-doh1-4. Keep** only what DOH-3 needs: the slider kind and the drop-stale rule, if they work. Everything else is scratch.

## Gate and decision

- **Pass:** at least 30 frames per second for the three plots over 21 × 50 points, through C#. Then the series goes on as a plugin.
- **Fail:** write down where the time goes. If one stage dominates and can be fixed in the plugin system, propose the fix as part of
  DOH-3. If not, the series is built in from DOH-4 on, and DOH-3 shrinks to X1 and X2 for other plugins.
- Report the numbers in this brief's findings and in §12 of the note.

## Out of scope

Tests of any kind. Documents, tables, step lists (X1 to X3), anything that simulates.
