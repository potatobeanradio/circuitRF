# DOH-3 — plugin extensions X1 to X4

**Status: done 2026-12-18 — X1 to X4, the CLI and MCP, and the docs; every gate met.** Series overview: `brief-doh-0-overview.md`. Needs DOH-1's decision. If DOH-1 decided
"built in", only R-doh3-1 and R-doh3-2 are built, for other plugins.

Read: `docs/design/doherty-designer.md` §12; `docs/design/plugins.md` all of it; `src/Design/Plugins`, `src/Ui/Plugins`;
`tools/plugin-examples`; DOH-1's findings.

## Why

The tool needs a document to save and reopen, rows that come and go, a list of steps, and a drive cursor that can be dragged (§12).
The plugin system has none of these. Each is general: the test for adding one is that other plugins would use it too.

## What to build

**R-doh3-1. X1, a plugin document type.** A plugin declares a document type and extension (`.cdoherty` here). circuitRF owns New,
Open, Save, Save As, undo, redo, the tab and the dirty mark. The content is the parameters plus a state object the plugin owns,
stored as JSON. A document may **refer to another of its type** by relative path: circuitRF resolves it, refuses a loop with the
chain named, and tells the plugin when the other file changes. Revision control (`history`) treats it like any document.

**R-doh3-2. X2, table parameters.** A parameter whose value is rows of typed columns, with add, remove, reorder and copy. Per-row
validation messages. Used for segments, candidates, supplies and bands.

**R-doh3-3. X3, a step list.** A container that shows its children as a list down the left, each with a state (not started, in
progress, done, needs attention) the plugin sets. Selecting a step shows its panel.

**R-doh3-4. X4, sliders and live drag.** From DOH-1: a slider parameter sent while it moves, stale requests dropped, and plot data
as a binary payload. Dragging a marker on a plot sends while dragging, under the same rule. Cursors shared by several plots are a
plot property.

**R-doh3-5. CLI and MCP.** `circuitrf plugin run` opens a plugin document, applies parameter changes, and writes the document and the
views; the MCP tool does the same. A table parameter is set by row and column.

**R-doh3-6. Docs.** `plugins.md` and the user page on plugins, each with one example plugin in `tools/plugin-examples` that uses the
new kinds.

## Gate

Checked once by hand and with the CLI. **One permanent test**: the document round trip of the first bullet.

- A plugin document saved, closed, reopened and undone through every parameter kind, in the GUI and through the CLI, gives the same state.
- A reference loop of two documents is refused with both names; changing the referred-to file notifies the referring plugin once.
- DOH-1's drag measurement, repeated on the production code: no worse than the spike.
- UiSnapshot of a step list with all four states, a table with a validation message, and a slider.

## Findings

Built as plugin contract **version 2** (`PluginApi.Max` = 2): a version 1 manifest that uses any new field is refused by
name, and a version 1 plugin is spoken to exactly as before. `plugins.md` §3.1, §3.2, §4.1, §5.1, §6.2, §11, §12 and
`cli.md` §42 describe it; `tools/plugin-examples/cascade` uses every new kind.

**Gate, checked once.**

| Gate | Value | Result |
|---|---|---|
| Round trip through every kind (quantity, int, real slider, bool, string, choice, table, document, plugin state): saved, closed, reopened, undone | same state | **Met.** `PluginDocumentRoundTripTests` (the one permanent test, 1 s) runs the window's controller, undo history and writer: 9 undo steps back to new, redo, save, reopen equal, change all, undo to the saved state, clean, and the same bytes |
| The same through the CLI | same state | **Met.** `plugin run doc.ccascade` with no change leaves the file byte-identical, state kept; four changes (`f0`, a table cell, `rl`, `base`) saved as another file and changed back give the original bytes |
| A reference loop of two documents | refused with both names | **Met**, in the panel and the CLI: `main.cdrag → other.cdrag → main.cdrag is a loop: the documents refer to each other.` |
| A change to the referred-to file | notifies once | **Met.** A save (temp + move): 1 event. The same bytes rewritten: 0. A slow two-part in-place write: 1 |
| DOH-1's drag on production code | no worse than the spike | **Met.** Scratch harness, Release host, the real `PluginWindow`, three plots of 21 × 50 from the binary payload, 1200 × 780, 3 s as fast as possible after 60 warm-up frames, Python plugin: **91.8 frames per second, 9.1 ms median, 18.5 ms p90**. Spike: Python 88 (10 / 20 ms), C# 94 (9 / 16 ms). The C# plugin was not rebuilt; the plugin's own work is about 1 ms of a frame |
| UiSnapshot: step list with all four states, a table with a validation message, a slider | looked at | **Done.** `--plugin-doc` and `--plugin-step` were added to UiSnapshot for it. Pictures show done / attention / in progress / not started, a refused cell marked red with its reason beside the row, a plugin warning on row 2, and the cursor slider with the cursor drawn on the plot |

**What was built.**
- **X1.** `PluginDocument` (read, check against a manifest, write — one writer for the panel's Save and the CLI),
  `PluginDocumentHistory` (undo/redo/dirty over whole snapshots), the panel's New / Open… / Save / Save As… / Undo / Redo
  bar with their keys, a title with the file name and a dot, a save prompt on close, and opening from the Project Tree
  or `OpenDocumentByPath`. A `document` parameter sends the other document's resolved content; `PluginReferenceWatcher`
  sends `event {kind: "reference"}`. A document in the workspace is in `history` like any file: revision control has no
  extension filter.
- **X2.** `table` parameters: typed columns, min/max rows, Add / Remove / ↑ / ↓ / Copy, per-cell checking by the
  column's kind, and messages placed on a row by `param`/`row`/`column`.
- **X3.** The `steps` container: states set by the reply's `steps`, the selected step remembered per plugin.
- **X4.** The slider is in the contract at version 2. A bound marker sends while dragged; plot `cursors` are vertical
  lines on a parameter, shared by every plot that lists them, and draggable.
- **CLI / MCP.** `plugin run <document>` or `--document`, `--save-as`, `--set name[row].column=value`; `describe` shows
  the document type, table columns and sliders. The MCP `plugin` tool's `run` has `document` and `saveAs`.

**Deviations and choices made without the owner** (each reversible):
- New contract version 2 rather than optional fields at version 1, because an older circuitRF would misread a table or
  a document parameter (§12's rule).
- The reply's `steps` is complete each time: a step it leaves out is `notStarted`, as `enabled` is complete each time.
- Table rows are 1-based on the command line and in messages, as ports are.
- `plugin run <document>` writes the document back in place unless `--save-as` is given; a failed run writes nothing.
- New in a panel opens a second, untitled window rather than replacing the open document.
- The reference notification is an `event` with no `view`, and no ordinary `update` follows it; the event's own
  parameters carry the new content.
- The step state is spelled `attention` in the protocol ("needs attention" on screen is only the amber glyph).

**Not checked by hand.** The Open/Save pickers and opening from the Project Tree were built and compiled but not driven
in a running application (no display here). The plot-marker live drag was not measured separately; it goes through the
same path as the slider.

## For DOH-4

- Declare `"apiVersion": 2` and `"document": {"extension": ".cdoherty", "name": "Doherty design"}`.
- Segments, candidates, supplies and bands are `table` parameters; a column's kind is one of quantity, int, real, bool,
  string, choice. Put a row's problem in a message with `param`, `row` (and `column`) and it shows beside the row.
- The phases are a `steps` container; send every step's state in each reply.
- Drive and frequency cursors: a `quantity` with `min`, `max`, `"control": "slider"` and a `step`, listed in
  `cursors` on each plot that should show it. A cursor's unit must be the plot's x unit.
- Anything the user cannot type (a chosen candidate, kept points) goes in `state`; it is saved and undone with the
  parameters.
- `tools/plugin-examples/cascade` is the worked example of all of it; `circuitrf plugin run x.cdoherty --set …` is
  the headless form.

