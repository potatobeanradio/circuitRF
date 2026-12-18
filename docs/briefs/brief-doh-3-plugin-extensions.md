# DOH-3 — plugin extensions X1 to X4

**Status: written 2026-12-17, not started.** Series overview: `brief-doh-0-overview.md`. Needs DOH-1's decision. If DOH-1 decided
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
