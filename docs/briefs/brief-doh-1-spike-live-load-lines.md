# DOH-1 (spike) — live load lines through the plugin boundary

**Status: done 2026-12-17. Gate passed: the series goes on as a plugin.** Series overview: `brief-doh-0-overview.md`. Ships no production code beyond what the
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

## Findings

Measured 2026-12-17 on one Apple-silicon laptop, Release build, in a scratch harness that hosts the real `PluginWindow`
and `PluginPanelController` headlessly over a real plugin process. Nothing here is a test. The spike plugin and the
harness were scratch and are not in the repository.

**What was kept (R-doh1-4).**
- `"control": "slider"` on a `quantity` or `real` with a `min` and a `max`, and an optional `step` in base SI. It is read
  only from a manifest that lists `"slider"` under `experimental`; otherwise it is refused by name.
- The slider sends its value while it moves, with no debounce (`PluginPanelController.SetValueLive`). It never cancels a
  request in flight: that one is answered and drawn. The newest value waits, and a value still waiting is dropped when a
  newer one arrives. The last value of a drag is always sent.
- Plot data may be a binary payload: any number list in a `plot` view's data may be `{"at": i, "count": n}`, n float64
  values at int64 slot i of the reply frame's payload (`PluginViews.InlineData`). JSON lists still work.

**The plots.** Two load-line panels (Id against Vd over one cycle, at the slider's drive) and efficiency against output
power over 50 drive levels. One frequency gives 3 plots of 50 points. 21 frequencies give 3 plots of 21 traces of 50
points. The ideal two-way family reproduces §6.1 at the centre: βB 0.398 and θ 87.6° for 8 dB and α = 1.51 (the
table rounds them to 0.40 and 90°, as its α is rounded), βB 0.317 and θ 50.4° for equal currents, a 64 % dip and
78.5 % at peak. The spread over frequency was made up to give 21 different traces; it is not physics.

**One round trip, slider to drawn frame, median of 40 (ms).**

| Stage | C#, 3 × 50 | C#, 21 × 50 | Python, 3 × 50 | Python, 21 × 50 |
|---|---|---|---|---|
| Slider event to request sent | 0.06 | 0.08 | 0.06 | 0.09 |
| Host writes the request | 0.002 | 0.003 | 0.002 | 0.003 |
| Process hop, both ways | 0.15 | 0.3 to 0.5 | 0.13 to 0.22 | 0.2 to 0.7 |
| Plugin parse + compute + encode | 0.05 | 0.11 | 0.10 | 1.15 |
| Host parses the reply | 0.01 | 0.04 to 0.07 | 0.01 | 0.04 to 0.07 |
| Host reads the views and draws them into the plots | 0.8 | 5.8 to 6.2 | 0.9 | 5.3 to 5.8 |
| Render, 1200 × 780 | 2.0 | 3.3 to 3.9 | 2.0 | 3.3 to 4.0 |
| **Total** | **5.2** | **10.6 to 12.7** | **5.3** | **10.3 to 12.9** |
| Reply size | 3.5 kB | 61 kB | 3.6 kB | 62 kB |

The rest of a total is the wait for the UI thread to take the reply (up to about 1 ms). Of the 5.8 ms for 21 × 50, reading
the three views is under 0.4 ms and composing them through `circuitRF plot`'s code (`PluginPlots.Compose`) is 3.3 to
4.2 ms. The plot control takes the rest.

**A 3 s drag (frames per second).** Slider events at 60 per second, then as fast as the loop can send them.

| Plugin | Points | Plot data | Events 60/s | As fast as possible | Latency, median / p90 |
|---|---|---|---|---|---|
| C# | 3 × 50 | binary | 60.0 | 232 | 4 / 6 ms |
| C# | 21 × 50 | binary | 59.8 | **94** | 9 / 16 ms |
| C# | 21 × 50 | JSON | 59.5 | 77 | 11 / 19 ms |
| Python | 3 × 50 | binary | 60.0 | 180 | 5 / 6 ms |
| Python | 21 × 50 | binary | 59.9 | 88 | 10 / 20 ms |
| Python | 21 × 50 | JSON | 59.4 | 75 | 22 / 45 ms |

With the host built as Debug, C# at 21 × 50 gives 74 frames per second.

**Decision: pass.** 94 frames per second for three plots over 21 × 50 points through C#, against the gate's 30. At 60
slider events per second every event is drawn. The plugin boundary is not where the time goes: the process hop and the
plugin's own work are about 1 ms of 11 ms. The host's plot composition and the render are the rest, and a built-in tool
drawing through the same Data Display would pay those too.

**For DOH-3.**
- The harness renders on the UI thread after each frame, which the application does on its own thread, so these
  figures are on the low side.
- The pipeline is serial: the waiting value is sent only after the previous reply has been drawn. Sending it when the
  reply arrives would overlap the plugin's work with the drawing. It is not needed to pass.
- The first 30 or so frames after the panel opens are slower (up to 40 ms to draw at 21 × 50) until the runtime has
  compiled the plot code fully. A drag in the first second after opening is the slow case.
- The binary payload saves the plugin's encode and the host's parse (0.4 to 1.3 ms with JSON at 21 × 50) and keeps the
  view bodies small, which matters because the controller copies every view body twice per reply.
- A plugin that answers slowly is not cancelled during a drag, so its frames come at its own pace. A `cancel` is still
  sent when a typed value supersedes a request.
