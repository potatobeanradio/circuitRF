# circuitRF — plugins: tools other people write, that circuitRF draws

**Status:** current — built by PLG-1…7 · **Date:** 2026-11-10 · **Briefs:** `docs/briefs/brief-plg-0-overview.md` and PLG-1…7 ·
**Reads with:** `automation-architecture.md` (capabilities → adapters → clients), `pcell-wire-schema.md` (frames,
DBU on the wire, editor hints, host services), `pcell-parameter-handles.md`, `pdk-external-devices.md` §4 (the device
worker's frames), `data-display.md` (the `.cdd` model), `cli.md`, `auto-update.md` (signed downloads, install layouts)

---

## 0. What this is

A **plugin** is a tool somebody else writes and maintains, in its own repository, that a circuitRF user can install
and remove without rebuilding circuitRF. A filter synthesiser is the first one anyone has asked for (GitHub
discussion #51). It is not the only shape: an impedance calculator, a coupler or balun generator, a spiral inductor
generator, a datasheet-to-model fitter, a lab-instrument importer, or a report writer are all the same kind of
thing.

What they share decides the design. Each one:
- takes **inputs** — numbers with units, choices, a substrate, a cell, a result file;
- shows the user **something to judge** — a response plot, a Smith chart, a layout drawing, a schematic, a table;
- reacts when the user **changes an input or drags something** in those views;
- and in the end **writes circuitRF documents** — a `.clay`, a `.csch`/`.cnl`, a `.cem`, an `.sNp`.

**What a plugin is NOT.** It is not code loaded into circuitRF. It is not a way to change how circuitRF's own
editors, engines or file formats behave. It does not draw: it describes, and circuitRF draws.

---

## 1. The decisions everything else follows from

**P-1. A plugin is a separate program, never loaded into circuitRF's process.**
- **Crash isolation.** A stack overflow or a native-code crash in a loaded assembly ends the whole application,
  and no .NET load context can contain either. A separate process that dies is a message in a panel.
- **No version coupling.** A plugin compiled against circuitRF's internal classes, or against Avalonia, breaks on
  most releases. A plugin that speaks a versioned message format does not.
- **No UI framework across the boundary.** circuitRF can be re-skinned by replacing `src/Ui`
  (`ui-architecture.md`). A plugin that shipped XAML or a control would tie every plugin to this skin.
- **Licensing stays clean.** circuitRF is MIT. A plugin under any licence, GPL included, talks to it over a pipe
  and is never linked into it.
- **Any language.** A Python script, a self-contained .NET program, Rust, C. Nothing has to be compiled against
  circuitRF.

**P-2. circuitRF draws every view, from the documents and data a plugin returns.** A plot is the Data Display's
`.cdd` model plus data. A layout is shapes in the PCell wire's vocabulary, drawn by `LayoutRenderer`. A schematic is
a `.cnl`, drawn the way `netlist --toSchematic` draws one. The plugin author writes no drawing code and no mouse
code; the user gets zoom, markers, dark mode and export that work as they do everywhere else.

**P-3. The panel is declared, not programmed.** The manifest holds a layout tree of a small, fixed widget
vocabulary (§4). There is no scripting language and no arbitrary canvas. A tool that does not fit the vocabulary
uses its own window (§8) or belongs in circuitRF itself.

**P-4. A plugin is a function of its parameters.** The same parameters give the same reply. That is the PCell
contract's determinism rule (`pcell-contract.md` R5) for the same reasons: circuitRF may cache, a test can call
the plugin with no display, and the CLI and MCP get the same answer the window shows.

**P-5. circuitRF writes the workspace; a plugin never does.** A plugin writes into a **staging folder** circuitRF
gives it for the session. On **Place in workspace**, circuitRF validates what is there (`CellViewFileValidator`,
`check`'s validators), takes a history checkpoint (`GitCheckpoint`) and moves it in through the same functions New
Cell and Import use (`CellCreate`, `ComponentImport`). So a plugin cannot leave a half-written cell, cannot
overwrite a cell without the Replace / New name question, and every placement can be undone from History.

**P-6. Permission is per user and never travels.** As with kit scripts (`PCellTrustStore`), whether a plugin may run
is recorded in this installation's preferences, keyed by the plugin's installed directory, and never in a `.cws`. An
installed plugin is asked about once, before it first runs. Nothing about a plugin runs before that: listing reads
the manifest only.

**P-7. Every plugin with a declared panel is also a headless capability.** `circuitRF plugin run <id> --set
f0="2.4 GHz" … -o <dir>` and the MCP `plugin` tool call the same host code the window calls
(`automation-architecture.md` R-aut-2). A panel-only feature is a defect.

**P-8. The vocabulary is a public contract, so it starts small.** Every widget, view kind, event and host service
is something circuitRF supports from then on. Each one is added because a real plugin needs it, and the manifest's
`apiVersion` says which set a plugin was written against.

---

## 2. Where it lives

| Part | Project | Why |
|---|---|---|
| Manifest model + reader, discovery, process host, frames, messages, staging, placement, trust store model, index reader, installer | `src/Design/Plugins/` | Below the firewall: the CLI and MCP need all of it |
| The panel: widgets, views, the plugin window, Tools ▸ Plugins, the trust prompt, Settings ▸ Plugins | `src/Ui/Plugins/` | Draws |
| `plugin` verb | `src/Cli/Plugin.cs` | Argument parsing and reporting only, on `Authoring.cs`' terms |
| `plugin` MCP tool | `src/Cli/Serve/` | Adapter only |
| Python helper package | `tools/plugin-python/circuitrf_plugin/` | Like `tools/pcell-python`; references nothing in the repo. Copied into a plugin, so its frame code is a copy of `circuitrf_pcell/wire.py`, not an import |
| Example plugins used by the tests | `tools/plugin-examples/` | Independent implementations of the contract |
| A compiled `window` plugin with a headless form | `tools/plugin-examples/csharp-window/` | C#, NativeAOT, its own Avalonia window; not in the solution, empty `Directory.Build.*` so nothing of the repository's leaks in. Its `golden/` frames are decoded by circuitRF's readers and the Python helper's in the routine tests (`PluginFrameGoldenTests`) |
| The user doc and the author's guide | `docs/user/src/reference/plugins.md`, `writing-plugins.md` | The guide is the contract an author (or an assistant) writes a plugin from |
| The vetted list | `plugins/index.json` at the repo root | Data, reviewed by PR |
| The snp2le plugin | Its own repository, `circuitrf-snp2le` | Its releases are its own. Its tests are here (`Snp2lePluginTests`) and run where it is cloned beside this repository |

`.cws`, `.clay`, `.csch` and every other document format are unchanged by this design.

---

## 3. The manifest — `plugin.json`

A plugin is a folder holding `plugin.json` and whatever the program needs.

```json
{
  "apiVersion": 1,
  "id": "example.coupled-line-filter",
  "name": "Coupled-Line Filter",
  "version": "0.3.0",
  "summary": "Edge-coupled bandpass filters on a microstrip substrate.",
  "author": "Example Author",
  "license": "MIT",
  "homepage": "https://github.com/example/crf-coupled-line-filter",
  "minCircuitRF": "1.8.0",

  "run": {
    "python": { "entry": "filter_plugin.py", "requiresPython": ">=3.10" },
    "win-x64":   { "exe": "bin/win-x64/filter.exe" },
    "osx-arm64": { "exe": "bin/osx-arm64/filter" }
  },

  "kind": "panel",
  "menu": "Filters",
  "params": [ … ],
  "ui": { … }
}
```

- **`id`** is reverse-DNS-like and unique. It is the key everywhere: trust, the index, the CLI, results.
- **`run`** names one way to start the program per platform (`win-x64`, `win-arm64`, `win-x86`, `osx-x64`,
  `osx-arm64`, `linux-x64`, `linux-arm64`), or `python`, which runs on every platform through the interpreter
  `PythonInterpreterDiscovery` finds (§9.3). A platform with no entry lists the plugin dimmed, with the reason.
- **`kind`** is `panel` (circuitRF draws the panel from `ui`), `action` (a parameter dialog, then one run — no
  panel), or `window` (the plugin opens its own window, §8).
- **`menu`** groups plugins under Tools ▸ Plugins. `contexts` (optional) also offers the plugin from a right-click:
  `["cell", "layout", "result", "technology"]`. **An instance context** (S2L-1, `apiVersion` 3) is an object beside those
  strings, `{"instance": "SnP", "label": "Convert to Lumped Element…"}`: the plugin is offered on the right-click of a
  schematic instance of that component type, by `label`. A manifest with only strings reads as it always did; an object
  with `apiVersion` below 3, or without both fields, is refused by name.
- **`document`** (optional, `panel` only, `apiVersion` 2) gives the plugin a document type of its own:
  `{"extension": ".ccascade", "name": "Line cascade"}` — §3.2.

### 3.2 Plugin documents (DOH-3)

A `panel` plugin that declares `document` keeps what the user does as a file of its own type. circuitRF owns the file:
New, Open…, Save, Save As…, Undo and Redo sit on the panel's own bar (and on ⌘/Ctrl N, O, S, ⇧S, Z, ⇧Z, Y), the title
carries the file name and a dot while it is unsaved, closing an unsaved one asks, and a file of that extension opens
from the Project Tree in its plugin's panel. The plugin never reads or writes the file.

```json
{ "format": "circuitRF plugin document", "version": 1,
  "plugin": "example.line-cascade", "pluginVersion": "1.0.0",
  "params": { "f0": "2 GHz", "sections": [["T1", "70.7 Ohm", "90", "true"]], "base": "" },
  "state": { "kept": [] } }
```

- **`params`** are the texts the user typed, in the manifest's order (a table's rows as arrays) — the same texts the
  panel restores, never resolved values, so a document survives a change of workspace variables.
- **`state`** is the plugin's own: any JSON a reply returns as `state` (§6.2) is kept, saved, sent back with every
  request, and undone with the parameters. circuitRF never looks inside it.
- **The file names its plugin**, so it opens in that plugin even if two plugins chose one extension; a parameter the
  plugin no longer declares is reported and dropped, a new one takes its default. An extension circuitRF already uses
  for its own documents is refused in the manifest.
- **Undo** steps are whole snapshots (values and state). Changes to one parameter within a second are one step; a
  reply's change of state joins the step that caused it, so an Undo never lands between a change and its answer. A
  reply that only fills state in a just-opened document does not make it unsaved.
- **Revision control** keeps a plugin document like any other file of the workspace (`history checkpoint`/`commit`
  take every file; nothing filters by extension).

### 3.3 Documentation

`docs/` beside `plugin.json`, holding an `index.md` or an `index.html`. It is found, not declared (`PluginDocs.FolderOf`); a `docs/` with
neither is the author's own business. Help opens it through the server the user documentation is opened with, at `plugin/<id>/<page>`.

- **Markdown is converted when it is asked for** and drawn in `DocShell`, the page `tools/DocGen` writes circuitRF's own documentation with, and the
  installed style sheet. So the default look is circuitRF's, and follows it. A page's address is its `.md` file, so no link is rewritten.
  Heading names are GitHub's. The line above the heading names the plugin, its version and its author.
- **A picture may have a dark one beside it**: `name-dark.svg` for `name.svg`, any picture format. The page then holds both as a `<picture>`, and the browser chooses.
- **`index.html` is the author's own format**, sent as it is.
- **Reading Markdown runs nothing the author wrote**, so it is shown before the plugin is allowed: HTML is shown as text, links other than `http`, `https`
  and `mailto` are dropped, attributes other than a name, a class, a size and a title are dropped, and the page carries a content policy with no
  scripts and nothing from the web. An HTML page is sent only while the plugin is allowed, which is read at each request.
- **Help** is on a panel's toolbar and an action's dialog when there is documentation, unless the plugin puts a `help` button there itself, and in
  Settings ▸ Plugins. `{"button": …, "page": "file.md#heading"}` opens one page. A `window` plugin sends the `help` host call (§7).
  Without documentation, Help is the `homepage`.
- **`circuitRF check`** reports a link, heading or picture that is not there, as warnings (`PluginDocs.Check`).

### 3.1 Parameters

Parameters are declared once, separately from where they appear, because the CLI and MCP need them with no panel.

```json
"params": [
  { "name": "type",    "kind": "choice",   "options": ["Chebyshev", "Butterworth"], "default": "Chebyshev" },
  { "name": "order",   "kind": "int",      "min": 1, "max": 9, "default": 5 },
  { "name": "f0",      "kind": "quantity", "unit": "Hz", "default": "2.4 GHz", "min": "1 MHz" },
  { "name": "bw",      "kind": "quantity", "unit": "Hz", "default": "200 MHz" },
  { "name": "ripple",  "kind": "quantity", "unit": "dB", "default": "0.1 dB" },
  { "name": "substrate","kind": "substrate" },
  { "name": "lengths", "kind": "readout" }
]
```

| `kind` | What the user gives | What the plugin receives |
|---|---|---|
| `quantity` | A value with an SI prefix, or an expression in the workspace's variables (`2*fc`) | `{"value": 2.4e9, "unit": "Hz", "text": "2.4 GHz"}` — base SI, evaluated by circuitRF's one expression engine |
| `int`, `real`, `bool`, `string`, `choice` | The obvious control | The value |
| `file` | A picker (`…`), with `extensions`. At `apiVersion` 3, `"optional": true` lets the box be empty | An absolute path, or null when optional and empty |
| `substrate` | A picker over the workspace technology's dielectric/conductor stackups | The resolved stackup: layer names, thicknesses, εr, tan δ, conductivity, roughness — as `SubstrateResolver` resolves it |
| `technology` | A picker over the workspace's technologies | The technology id, its `dbuPerMicron`, its `displayUnit` (`mil`, `um`, `mm`, `inch`, `nm`), its layers and stackup |
| `cell` | A picker over the workspace's cells | The cell folder path and its views |
| `result` | A picker over results (`.sNp`, run `.npy`) | The path, and for a Touchstone file its port count and band |
| `table` | Rows of typed cells, with Add, Remove, ↑, ↓ and Copy (§3.3) | A list of row objects keyed by column name, each cell as its kind would be sent |
| `document` | A path to another document of this plugin's type (`…` picks one) | `{"path", "name", "params", "state"}` — that document's resolved parameters and its state, or `null` (§3.2) |
| `device` | A picker over the workspace's composed models (`.cmodel`), device cells and the devices of the process kits it references; `…` picks a model anywhere; `none` | `{"source", "name", "path", "model", "token", "terminals", "intrinsic", "size", …}`, or `null` for none (below) |
| `readout` | Nothing — the plugin fills it | Not sent |

Names are identifiers. Units are circuitRF's unit names. A `quantity` with a `min`/`max` is refused by circuitRF
before the plugin is asked.

**A picker starts on a choice** (brief-plg-3). A `choice`, `substrate`, `technology`, `cell` or `result` whose default
(or last used value) is not one of its choices starts on its first choice — the one the picker shows — so a panel never
shows a value it is not sending. Each `stackup` entry of a `technology` or `substrate` value carries `layers`: the names
of the drawing layers it is drawn on, which is what a layout view's shapes name (a conductor called "Top Copper (1 oz)"
is usually drawn on a layer called "Top Copper").

**`chars`** (optional, on a `quantity`, `int`, `real`, `string` or `file`) is the author's size hint: about how many
characters the box should hold — `4` for an order, `12` for a frequency, `40` for a path. circuitRF turns it into a width
from the current theme's font and clamps it to 2–80, so a hint can never be a pixel size that breaks a theme or a
re-skin; the unit or the file picker sits right beside the box. Without it the box takes the row's width and widens
with the window. A picker ignores it: its choices are never cut short. The user can always widen the dialog or panel
itself, and circuitRF remembers that width per plugin.

**A slider** (DOH-1, settled in DOH-3). At `apiVersion` 2 a `quantity` or `real` with a `min` and a `max` may take
`"control": "slider"`, and optionally `"step"` in base SI. It is drawn as a slider with its value beside it, and its value
is sent while it moves, with only the newest value waiting behind the request in flight, and the
last value of a drag always sent. At `apiVersion` 1 it still needs `"experimental": ["slider"]`.

The request in flight is left alone unless it has run 250 ms with a newer value waiting: it is then sent `cancel`, and the newest
value goes when it answers (an empty reply will do). So a fast plugin draws every step of a drag and a slow one drops the values passed.

**A table** (`apiVersion` 2) declares `columns`, each a parameter of kind `quantity`, `int`, `real`, `bool`, `string` or
`choice` (with its own `unit`, `min`, `max`, `options`, `default`, `chars`), and optionally `minRows`/`maxRows`. Its
`default` is a list of rows, each a list in column order. Each cell is checked as its column's kind would be; a cell
circuitRF refuses is marked and its row says why, and nothing is sent until it is fixed. A reply's message with
`"param"` and `"row"` (1-based; `"column"` optional) is shown beside that row as well as in the messages list.

**A document reference** (`apiVersion` 2) names another document of the same plugin's type, relative to the
document being edited (or to the workspace while it is unsaved). circuitRF reads it and sends its content, so a plugin
can build on another design without reading files. A chain that comes back to a document already in it is refused,
naming every document in it (`a.ccascade → b.ccascade → a.ccascade is a loop`). While a panel is open circuitRF
watches every document referred to, and when one's content changes it sends `event` `{"kind": "reference",
"path"}` once (an unchanged rewrite sends nothing) — the event's own parameters already carry the new content.

**A device** (`apiVersion` 2, X8, DOH-6b) is a transistor a tool designs with, in one shape whichever way it was
picked. Its text is a `.cmodel` (relative to the workspace, or absolute), a device cell's folder — a cell whose primary
schematic places a `ComposedFET` — or a kit device written `"FET-A : ExampleGaAs"`, the device first as a substrate is
"conductor : technology". The plugin receives `source` (`model`, `cell` or `kit`), `name`, `path` (the model file or
the cell folder), `model` (the `.cmodel` it places), `token` (`ComposedFET`), `terminals` (the model's, the cell's pins
in number order, or the kit's), `intrinsic` (the nets at the current generator inside the placed model — `gi di si`,
and `t` for a self-heating one — so `V(X1.gi)` probes it), `size` (each size parameter: `name`, the model parameter it
sets as `instance`, `unit`, `default`, and `min`/`max`/`step` where the kit states them; for a bare model `N` and `W`
from its base periphery), and `base` (`fingers`, `unitWidth` in metres). A kit device adds `kit`, `kind` and
`validated` (the sizes its process validated). Kit devices are read from the technology of each process kit the
`.cws` references, as `ProcessKits.ReferencedBy` finds them; nothing else is searched. A value that is not one of the
choices (a model outside the workspace) is kept, never moved onto a choice. `resolve` with `what: device` returns the
same object.

**Plot data from the payload** (DOH-1). Any number list in a `plot` or `smith` view's data may instead be
`{"at": i, "count": n}`: n float64 values, each stored as its bit pattern, at int64 slot i of the reply frame's payload.

**Lengths are physical here, and geometry is not.** A plugin computes physics, so a design length arrives and is
returned in metres. The **shapes** a plugin returns for a layout view (§5.3) are int64 DBU, with `dbuPerMicron`
from the technology parameter — the PCell wire's version-2 rule unchanged: the plugin scales its own numbers, and a
fractional coordinate cannot be expressed.

---

## 4. The panel — a layout tree

`ui.layout` is a tree. Containers hold children; leaves place a parameter, a readout, a button or a view.

```json
"ui": {
  "title": "Coupled-Line Filter",
  "size": [1200, 780],
  "layout": { "split": "horizontal", "sizes": [1, 3], "children": [
    { "column": [
      { "group": "Specification", "children": [
        { "param": "type" }, { "param": "order" }, { "param": "f0" }, { "param": "bw" }, { "param": "ripple" }
      ]},
      { "group": "Substrate", "children": [ { "param": "substrate" } ] },
      { "readout": "lengths", "as": "table" },
      { "messages": true },
      { "button": "Place in workspace", "action": "commit" }
    ]},
    { "tabs": [
      { "title": "Response",  "view": "response",  "kind": "plot" },
      { "title": "Smith",     "view": "match",     "kind": "smith" },
      { "title": "Layout",    "view": "artwork",   "kind": "layout" },
      { "title": "Schematic", "view": "circuit",   "kind": "schematic" }
    ]}
  ]}
}
```

### 4.1 Containers

| Node | Meaning |
|---|---|
| `{"row": [...]}` / `{"column": [...]}` | Children side by side / stacked |
| `{"group": "Title", "children": [...]}` | A titled box, like the analysis editor's groups |
| `{"tabs": [{"title", …leaf or container}]}` | Tabs |
| `{"split": "horizontal"\|"vertical", "sizes": [..], "children": [..]}` | A resizable split; sizes are proportions |
| `{"steps": [{"id", "title", …leaf or container}]}` | A step list (`apiVersion` 2): the titles down the left, each with its state, the selected step's content beside them. A reply's `steps` object sets each state by id — `notStarted`, `inProgress`, `done` or `attention` — and a step it leaves out is `notStarted`, so a reply always says the whole list. The selected step is remembered per plugin |

At `apiVersion` 3 (S2L-4): a `row` with **`"labels": "above"`** is a strip of controls, each parameter's label over its control, that
wraps when the window narrows; and a `column` whose last child is a split, tabs, steps or a view gives it the height that is left, so controls can
run across the top of the panel with the views below.

**`ui.toolbar`** (`apiVersion` 3) is a list of buttons beside `layout`. The window has one toolbar along its top: a document's commands, the
plugin's buttons, **Stop** and the busy bar. It is drawn in `ToolbarScaleBox`, so it takes the toolbar height the person set for circuitRF, and
dragging its bottom edge sets it.

### 4.2 Leaves

| Node | Draws |
|---|---|
| `{"param": "f0"}` | The parameter's label and control, from its declaration. `"label"` overrides the label, `"chars"` the size hint (§3.1) |
| `{"readout": "lengths", "as": "value"\|"table"\|"text"}` | A value the plugin fills in each reply |
| `{"button": "Label", "action": "name", "icon": "run"}` | Sends `action`; `"commit"` is the reserved placement action (§6). With `icon` (`apiVersion` 3) it is a square toolbar button and the label is its tooltip: `run`, `place`, `external`, `update`, `help`, `copy`, `save`, `export`, `import`, `reset`, `settings` or `plot`. The name says what the button does; the glyph is circuitRF's. A `help` button stands at the toolbar's far right and needs no `action` when the plugin has documentation (§3.3) or a `homepage`: circuitRF opens it in the browser. `page` names a page of the documentation, on any button |
| `{"messages": true}` | The plugin's errors, warnings and notes for the current parameters |
| `{"view": "name", "kind": "plot"\|"smith"\|"layout"\|"schematic"\|"image"\|"table"}` | A view the plugin fills (§5) |
| `{"note": "text"}` | Fixed text, one or two lines |

**Rules circuitRF holds, so a plugin cannot break them:**
- Controls never shift. A widget that the plugin disables (`"enabled": false` in a reply) is greyed, never hidden,
  and a view with nothing to show draws an empty frame with the reason.
- A parameter whose valid values can be listed is a picker, never a text box.
- Colours, fonts and spacing are circuitRF's theme. A plugin names no colour except a trace's (§5.1), and that
  is optional.
- The panel is a top-level tool window, as Match Designer and railRF are, and remembers its size and split
  positions per plugin.

A manifest with no `ui` and `kind: panel` gets a default panel: the parameters in one column, then one tab per
view the plugin's first reply contains.

### 4.3 At `apiVersion` 4: the toolbar, windows, sliders

- **`{"tabs": […], "as": "toolbar"}`** puts the tabs on the window's toolbar as glyph buttons, the title as the tooltip and **`"icon"`** as the
  glyph; one per panel. A tab whose view the last reply left blank (null) is greyed. **Open in Data Display** is one button beside them.
- **`ui.glyphs`** is `{"name": "path data"}`: the plugin's own glyphs, SVG path data in a 24 × 24 box, drawn in the theme's colour.
- **`ui.toolbar`** also takes `{"param": "name"}`, for a parameter every tab shares (a slider, usually).
- **`ui.windows`** is `[{"id", "title", "size", "layout"}]`, and a button's `"window": "id"` opens one in place of an `action`. Its
  parameters and views are the panel's own, so nothing is sent to open it. Closing hides it; its size is remembered.
- **`sliders`** in a reply is `{param: {"min", "max", "notches": […]}}` in base SI, each optional: the part of the parameter's range to show, and
  values marked on the track. A drag within 6 px of a notch lands on it. A typed value is kept exactly, and one outside the part shown widens it.
- **States that judge.** A step's state may be `good`, `fair`, `poor` or `bad` (a green, yellow, orange or red glyph), and a table cell may be
  `{"text", "state"}` with the same four.
- **`hello.frequencyUnit`** is the user's preferred frequency unit, for text the plugin writes itself; circuitRF already shows every `Hz`
  quantity in it.
- **`tip`** on any parameter is one line (100 characters at most), the tooltip of its label and control. **`tips`** on a `readout` is
  `{"text": "tip"}`: the tooltip of each column heading or first-column cell that reads that text.
- **`optionsFrom`** on a `choice` names a list circuitRF keeps, added after its own `options`. `packages` is the one there is: the device
  package types.
- **`titleSize`** on a plot view is its title's size, % of the ordinary one; 60 when absent.
- **`"was": {"old text": "new text"}`** on a choice renames it: a document that holds the old text opens on the new.

**What circuitRF does at any version**, so no plugin has to: a reply is applied off the UI thread as far as it can be, and only the views
and readouts that are showing and that changed are drawn; the busy bar and Stop wait 500 ms, counted over a whole drag; a table's buttons
stand on its label's row; a `row` of groups is equal columns that stack when narrow; every pane is a bordered card and none scrolls sideways (a table that does not fit
wraps, then becomes a list; a parameter table's row becomes its labelled cells); a quantity's unit is outside its box; a slider's value is
edited in place on a double-click (Enter or a click elsewhere takes it, Escape does not); a blank messages box at the foot of a column is hidden; a
plot and its legend stand on a card, and the legend starts where it covers least and can be dragged; a parameter beside a button in a `row` takes
its label's own width, and a picker there is as wide as its widest choice; a panel opens inside the workspace window that opened it and is in that window's
Window menu (a `window` plugin draws its own window and is not). The **Tools Menu** column of Settings ▸ Plugins moves a plugin's item from Tools ▸ Plugins to
Tools; it is the user's choice, so the manifest has no say.

### 4.4 At `apiVersion` 5: pickers, and technologies from anywhere

- **`"control": "picker"`** on an `int` is a combo box whose lines the plugin sends: `"pickers": {"pick": ["1  Wider node", …]}` in a reply.
  The value is the line's number, from 1. For a `choice` the same reply entry narrows its options: a text ending in `*` matches by its start, and the option
  chosen always stays (`PluginParams.Offered`).
- **`set` applies headless too**: `plugin run` puts a reply's `set` into the values before it commits or saves, as the panel does.
- **The `package` call's reply carries `inside.attachShape`** where the exposed pad is not a rectangle: its outline's corners.
- **`"anywhere": true`** on a `technology`: the picker lists the workspace's technologies, then circuitRF's own, and `…` picks a `.ctech` file.
  With `"optional": true` it may be empty, and `"none"` is what the empty choice is called. The resolved object adds `ref` (what to put in a placed cell's
  `technology`), `outline` (the layers a die or board edge is drawn on) and, on a stackup dielectric, `material` and `openWith` (the layer that opens it).
- **`"bands": [[low, high], …]`** in a slider's object marks each band's middle with a shorter tick. A drag lands on it as on a notch, and a
  double-click on the thumb goes to the middle of the band the value is in, or of the nearest.
- **`placed.folder`** puts every cell in one folder of the workspace, displays beside them, so a placement is one thing in the tree. The folder is
  asked about once: replace all, or another name. **`placed.nameParam`** is the string parameter that named it; another name is set there and
  `commit` sent again, because the cells name each other. Without it only the folder takes the new name. `plugin run --new-name` does the same.
  A `cell` call names such a cell by its path, `Folder/Cell`.
- **A `simulate` or `report` with `progress: [from, to]` moves the busy bar over that part of it** (0 to 1) as its points or pictures are done, with `progressText` and the count beside it. Without it a call that takes a minute leaves the bar where the plugin last put it.
- **`progress` counts during `commit` too**, and a plugin's own text stays while a `simulate` it asked for runs.

### 4.5 At `apiVersion` 6: document types

- **`"documentType": true`** on one `choice` says what kind of thing the document describes. Only the user, a document or a command changes it: a reply's
  `set` for it is ignored.
- **`"for": {"<that choice>": ["<value>", …]}`** on a parameter says which types it belongs to. For another type it is not in the panel, not sent, not in the
  saved document, and `plugin run --set` refuses it by name.
- The same on a step, a tab, a group, a row, a column or any leaf but `messages` shows that element for those types only. What holds nothing but
  elements that do not belong goes with them. A split's panes stay; `for` goes on what they hold. A parameter may be placed once for each type.
- **Changing the type** keeps every parameter both types have, starts the rest from their defaults, and is one step of Undo. Because nothing else changes what is
  shown, controls still never move while someone works.

---

## 5. Views — what the plugin returns, and what circuitRF draws

Each reply carries a `views` object, keyed by view name. A view absent from a reply keeps what it showed; a view
set to `null` is cleared.

### 5.1 `plot` and `smith` — the Data Display, given data

```json
"response": {
  "data": {
    "axes": { "freq": { "unit": "Hz", "values": [2.0e9, 2.01e9, …] } },
    "cubes": {
      "S21": { "axes": ["freq"], "kind": "complex", "re": […], "im": […] },
      "S11": { "axes": ["freq"], "kind": "complex", "re": […], "im": […] }
    }
  },
  "plot": {
    "y": { "label": "dB", "min": -60, "max": 0 },
    "traces": [ { "cube": "S21", "y": "db20" }, { "cube": "S11", "y": "db20" } ],
    "markers": [
      { "trace": "S21", "bind": "f0", "draggable": true },
      { "trace": "S21", "x": 2.3e9 }
    ],
    "lines": [ { "y": -20, "side": "above", "xStart": 2.3e9, "xEnd": 2.5e9 } ]
  }
}
```

- **The data is a `DataSet`**, in the shape `ResultDocument` already reads: named axes, named single-kind cubes.
  A large result is a file instead — `"data": {"file": "response.s2p"}` or `.npy`, a path inside the staging
  folder.
- **The `plot` object is the `.cdd` model's own fields** (`DataDisplayConfig`: axes, traces, markers, limit
  lines), with `cube=`/`y=` meaning what they mean in `circuitRF plot --trace`. Anything the Data Display reads is
  available; nothing new is invented for plugins.
- **The user can do everything the Data Display allows** — zoom, add markers, read values, export the picture or
  the data, open it as a real Data Display. Those are circuitRF's, not the plugin's, and the plugin is not told.
- **The user's changes stay across replies.** A legend starts inside a `plot`'s box, or in the top right corner beside a
  `smith` disc, and can be dragged anywhere on the plot; Plot Properties sets the
  legend, labels, colours and card. Each reply redraws the plugin's plot with those changes on it (`PlotEdits`), and the
  user's markers with it. The arrow keys step a selected marker (a bound one sets its parameter), Escape lets it go and
  Delete removes it. A plot starts on a card as a Data Display's does (Settings ▸ Appearance).
- **A bound marker** (`"bind": "f0"`) sits at the parameter's value. Dragging it sends an `event` (§6) and changes
  the parameter, exactly as typing a new value would. A marker can be bound only to a `quantity` parameter whose
  unit is the plot's x unit. **While it is dragged** (DOH-3) each new sample it passes is sent as the parameter's value,
  under the slider's rule (only the newest value waits), and the drop sends
  the `event`. The dragged plot keeps its picture until the drop, so the marker stays under the pointer; every other
  view redraws as replies arrive.
- **Cursors** (DOH-3, `"cursors": [{"bind": "f", "label": "f"}]`) are vertical lines at a `quantity` or `real`
  parameter's value, drawn on every plot that lists them — so one parameter can be a cursor shared by several plots.
  Dragging one changes the parameter as a slider does (within its `min`/`max`, on its `step`). A cursor's parameter
  has the plot's x unit, as a bound marker's does. Not on `smith`.
- `smith` is the same object on a Smith chart; its cubes are reflection coefficients or impedances, as the Smith
  plot type already accepts. A bound marker on a Smith chart is bound to a frequency parameter.
- `"chart": "smith"` or `"plot"` beside `data` and `plot` says which of the two a view is in this reply, whatever its
  tile declares (apiVersion 6): the Load-pull step's charts are the user's choice.

**As built (brief-plg-3).** The `plot` object is spelled as `circuitRF plot`'s own flags and composed by that verb's
code (`PluginPlots` → `PlotVerb.ComposeArguments`), then loaded by `PlotConfigLoader` as a `.cdd` is — there is no
second trace parser. So:
- A trace is an object of `--trace` fields (`cube`, `y`, `i`, `j`, `label`, `axis`, …) and is refused with the verb's
  own sentence. **`"y": "db"` is refused**, as on the command line: it would be 10·log10 here and 20·log10 in a
  measure line; say `db20` or `db10`.
- The plot's fields are `title`, `x`, `y`, `y2` (each `{label, min, max}`), `freqUnit`, `legend`, `traces`, `markers`,
  `lines` and `cursors`; any other is refused by name. An `x` range is base SI, as every value a plugin sends; `y` is in the
  plot's own units (dB here).
- A marker sits on a SAMPLE of its trace, as every Data Display marker on a cube does, and a dropped bound marker
  reports that sample's value exactly as the axis holds it. A plugin whose markers should land on round values puts
  round values on its axis (the `stub` example sweeps on a 1-2-5 step). `"x": "f0"` names the parameter a marker sits
  at without making it draggable; `bind` makes it draggable.
- A line is the Data Display's limit area: `y`, `side` (`above` hatches above the line — the curve must stay below it;
  `below` the reverse), and optionally `xStart`/`xEnd` in base SI. A `label` is accepted and not drawn: limit areas
  carry none.
- **Open in Data Display** writes the data (`<view>.npy`, or the staged file itself) and `<view>.cdd` into the
  staging folder and opens it as an ordinary document.

### 5.2 `table`

```json
"lengths": { "columns": ["Section", "W", "S", "L"], "units": ["", "m", "m", "m"], "rows": [["1", 6.1e-4, 2.0e-4, 1.87e-2], …] }
```

circuitRF formats each column in the workspace's display units, so the plugin never formats a number for display.
A `readout` with `"as": "table"` takes the same object.

### 5.3 `layout` — shapes in the PCell vocabulary

```json
"artwork": {
  "technology": "self",
  "shapes": [
    { "kind": "rect", "layer": "Top Copper", "xy": { "at": 0, "count": 4 } },
    { "kind": "path", "layer": "Top Copper", "xy": { "at": 4, "count": 6 }, "width": 1200000, "end": "flush" }
  ],
  "handles": [
    { "parameter": "L3", "kind": "linear", "span": { "at": 10, "count": 4 }, "axisDeg": 90, "label": "Stub length" }
  ],
  "ports": [ { "name": "1", "x": 0, "y": 0, "layer": "Top Copper", "width": 1200000, "outwardDeg": 180 } ]
}
```

`shapes`, `handles` and `ports` are the generate reply's `shapes`, `handles` and `pins`, word for word, with their
spans indexing the reply frame's int64 payload; they are decoded by `PCellWireCodec.DecodeGenerateReply` itself. The
one addition is that a `layer` may be a technology layer's **name** as well as `{layer, datatype}` — a plugin knows
names (§3.1's `layers`), not GDS numbers. `"technology": "self"` is the technology the plugin's own `technology` or
`substrate` parameter names; any other string is a `.ctech` path relative to the workspace.

- **Shapes are the PCell wire's reply** (`pcell-wire-schema.md` §4.3–4.4): rectangles, polygons, paths and
  labels on technology layers by name, coordinates as int64 DBU in the frame's binary payload. circuitRF
  draws them with `LayoutRenderer` in the technology's colours, with rulers, pan, zoom and the layer panel's
  visibility. A layer the technology does not have is drawn on the fallback palette and named in the messages.
- **Handles are the PCell wire's editor hints** (§4.5, version 7): `linear` and `angular` handles bound to a
  parameter. Dragging one sends an `event` with the new parameter value, computed by circuitRF's existing handle
  solver, so the plugin never maps a mouse position to a length.
- **Ports** are drawn as layout port labels and become real ports on placement (§6).
- The preview is **read-only artwork**, like a PCell instance. Editing it by hand is what placement is for. Hover
  shows the pointer's position; shift-drag measures.
- **A handle is solved without asking the plugin** (brief-plg-3): while it is dragged only its own ghost moves, and on
  release `PCellHandleSolver` — the solver a placed PCell's grips use — solves the parameter value against a grip that
  moves one for one with it (a length in **metres** along its axis, an angle in **degrees** about its anchor). A
  handle on any other kind of parameter is drawn and not draggable, and the messages say so.
- **Placement takes the preview itself.** A cell in `placed` may name the view, `"layout": "artwork"`, instead of
  staging a `.clay`: circuitRF writes that view's shapes and port labels (SDL-5's form) as the cell's
  `layout/<view>.clay`, so what is placed is what the preview drew, and a plugin never writes `.clay` JSON. A staged
  `.cem` names it as `<view>.clay` beside itself and is re-pointed at the placed one; validation reads such a `.cem` and
  takes that reference as the view's, since the file exists only once placement writes it (brief-plg-7).

**A layout of the workspace** is `{"file": "<path relative to the workspace>.clay"}`: read from disk as it is, its instances resolved from its own
folder, in the technology it names. A path outside the workspace is refused, and `commit` refuses to place it. The control redraws it only when the file
was written since. Layout and image views have Copy and Export… on a right-click (`PluginPicture`), through the same `PictureCopy` as the side view.

**`"shows"`** on a step names a toolbar tab by its title; picking the step brings that tab forward. It acts on the user's pick only, never on a reply. Where two tabs have that title, each `for` another choice, the one that is there is taken.

### 5.4 `schematic` — a `.cnl`

```json
"circuit": { "cnl": "circuit.cnl" }
```

The plugin writes a `.cnl` into the staging folder; circuitRF draws it as `netlist --to-schematic` draws one — both call
`NetlistSchematic.FromFile` in `src/Design` — read-only, with pan, zoom and a double-click to fit. A `.cnl` holding one `define` and nothing
else is drawn as placing that cell would (`PlacedNetlist.DrawBlock`), a line of `"note"` text above it. At `apiVersion` 3 `{"csch": "cell.csch"}`
shows a staged schematic as it is.

### 5.5 `image` — the escape hatch

```json
"chart": { "file": "groupdelay.svg", "clickable": true }
```

A PNG or SVG the plugin drew itself, for a picture circuitRF has no view kind for. With `clickable`, a click sends
`event {view, kind: "click", x, y}` in the image's own pixel coordinates (an SVG's user units); a click in the
letterbox margin is not on the picture and sends nothing. This is the only way a plugin draws, and
it is deliberately limited: no hover, no drag, no zoom beyond the picture's.

---

## 6. The conversation

### 6.1 Frames

The frame is the PCell wire's (`pcell-wire-schema.md` §2), so `tools/pcell-python` and `tools/plugin-python` share
a codec and the int64 geometry payload comes for free:

```
[ uint32 jsonLen ][ uint32 binLen ][ jsonLen bytes UTF-8 ][ binLen bytes of int64 ]
```

On stdin and stdout. **stderr is the plugin's log**: circuitRF keeps the last 200 lines, shows them under the
panel's messages when the plugin fails, and writes them to the run log. A plugin that prints to stdout outside a
frame is a protocol error (the Python helper redirects `print` for exactly this reason).

### 6.2 Messages

Every request has an `id`. Every reply names the `id` it answers.

**The envelope** (brief-plg-1). Every message is one JSON object with a `"type"` naming it — `hello`, `update`,
`reply`, `placed` and the rest below, spelled as the tables spell them — and its fields beside it, not under a
`body`. An `id` is an integer circuitRF counts up from 1 per session; a plugin copies it into its answer. `hello` carries
an `id` too, but the plugin's `hello` answer may omit it (there is only ever one). `hello` also carries `mode`:
`interactive` from a window, `headless` from `circuitRF plugin run`. A message is one of `messages: [{severity, text}]`
with `severity` one of `error`, `warning`, `info`. In `placed`, each cell's `files` are paths relative to the staging
folder (or absolute inside it). A message of a type circuitRF does not know is a protocol error, not ignored: the version
was agreed in `hello`, so an unknown type means the two sides disagree about the contract.

| circuitRF → plugin | When | Plugin replies |
|---|---|---|
| `hello {apiVersion, circuitRF, platform, staging, workspace, context}` | Once, after start | `hello {apiVersion}` — the version it will speak |
| `update {id, params}` | The panel opens, and after any parameter change (debounced 150 ms) | `reply {id, readouts, views, messages, enabled}` |
| `action {id, name, params}` | A button | `reply` |
| `event {id, view, kind, …, params}` | A bound marker or handle is dragged, an image is clicked | `reply`, optionally with `set: {param: value}` |

The three events (brief-plg-3): `kind: "marker"` with `marker` (its index in the plot's `markers`) and `x` (base SI);
`kind: "handle"` with `param` and `value` (base SI, solved by circuitRF); `kind: "click"` with `x` and `y`. A marker or a
handle changes its parameter: `params` already carries the new value, the parameter's control shows it, and the
ordinary `update` follows the event's reply — exactly one of each. A plugin with nothing particular to do for an event
may answer it as it answers `update`.
| `commit {id, params}` | **Place in workspace** | `placed {id, cells: [{name, files}]}` — the documents in the staging folder |
| `cancel {id}` | A newer request supersedes `id`, or the user pressed Stop | Nothing required |
| `bye` | The panel closes | The process exits within 2 s, or is killed |

| plugin → circuitRF, before its reply | Meaning |
|---|---|
| `progress {id, fraction, text}` | Shown on the panel's busy bar |
| `host {id, call, …}` | A host service (§7); circuitRF answers `hostReply {id, …}` or `hostReply {id, error}` |
| `open {id, path, reload?, focus?}` (DOH-13) | A staged or workspace document opened in circuitRF, as a window plugin's (§8); `id` is the plugin's own; answered `openReply {id}` (`reloaded: true` when read again) or `openReply {id, error}`, an error where nothing can be opened (`plugin run`) |

| `window` plugin → circuitRF, whenever it chooses (§8; `id` is the plugin's own) | circuitRF answers |
|---|---|
| `placed {id, cells: [{name, files}]}` | `placedReply {id, cells: [names placed]}` or `placedReply {id, error}` |
| `open {id, path, reload?, focus?}` — a document in its staging folder or the workspace | `openReply {id}`, `openReply {id, reloaded: true}` or `openReply {id, error}` |
| `host {id, call, …}` | `hostReply`, as for any plugin |

- **Stale replies are dropped.** circuitRF sends `cancel` for a superseded request and ignores its reply, so a slow
  plugin never draws an old answer over a new one.
- **A plugin may ignore `cancel`** and still be correct; honouring it only saves time. An empty `reply` to a cancelled request is ignored.
- **Deadlines.** An `update` gets 30 s, an `action` or `commit` 10 min (`"timeouts"` in the manifest overrides).
  Past it the panel says the plugin is not responding and offers Stop. The window never blocks on a plugin.
- **One process per open panel.** It lives until the panel closes. If it exits unexpectedly the panel says so,
  keeps the last views, and restarts it on the next change.
- **What a reply's fields mean to a panel** (brief-plg-2). `readouts` is keyed by `readout` parameter: a number is in
  base SI and shown with an SI prefix in the parameter's `unit`, `{value, unit}` names its own unit, a string is shown
  as written, and a `table` readout takes §5.2's object. `enabled` names parameters and buttons (by `action`, or label)
  and is complete each time: a name absent from a reply is enabled. `set` changes those parameters' values as typing
  them would, except that no further `update` is sent for them. **Stop** sends `cancel`; a plugin that has answered
  nothing it was told to cancel within 2 s is restarted (`hello` only — the next change asks again).
- **`context`** in `hello` says where the plugin was opened from: the workspace, and the selected cell, layout
  selection or result when it came from a right-click.
  **From a schematic instance** (S2L-1) it carries `path` (the schematic) and `instance`:
  `{schematic, path, name, type, parameters, resolved}` — the instance's path in the design and its name, its component
  type, its parameters as written (`"File": "part.s2p"`, a value and its unit as one text) and as resolved (numbers, and
  `{re, im}` for a complex value) — and, for an S-parameter instance, `snp: {file, ports, z0, referenceNet}`: the
  resolved file (absolute), its port count, each port's reference impedance as `{re, im}`, and the net on the reference pin
  (`null` is global ground). It is built in one place (`PluginInstanceTarget`), so a right-click and
  `circuitRF plugin run --instance` are told the same.
- **circuitRF refuses an instance before the plugin starts** (S2L-1), for every plugin that claims its type: a
  de-embedding block; an instance that states S-parameter entry offsets (`SdB_i_j`, `Sdeg_i_j`, which are also where a
  statistical offset enters); a file that cannot be read; and an active file, with its measured σ_max
  (`SnpModel.ActivityFor`). On the menu the row is disabled with the reason as its tooltip; headless it is a refusal. A file whose
  noise rows say it is not thermal is allowed; the plugin's panel says so.
- **Documents, tables and steps** (DOH-3, `apiVersion` 2). A plugin with a document type is sent `state` beside
  `params` in every `update`, `action`, `event` and `commit` — the document's state, or `null`. A reply's `state`
  (any JSON, `null` included) replaces it; a reply without the field leaves it. A reply's `steps` object sets the step
  list's states (§4.1). A message may carry `param`, `row` (1-based) and `column`, which place it beside a table's row.
  `event` `{"kind": "reference", "path"}` says a referred-to document's content changed (§3.1); it carries no `view`.

### 6.3 Placement

`commit` asks the plugin for its documents. circuitRF then:
1. validates every file with the validator its kind already has, and refuses with the plugin's messages and its
   own if any fails;
2. asks for a cell name, with Replace / New name when it exists (the Create now dialog's question);
3. takes a history checkpoint with the plugin's name and version as its intent;
4. moves the files in through `CellCreate` / `ComponentImport`, and refreshes the Project Tree.

**A cell may replace an instance** (S2L-2). `placed.cells[i].replaces: {schematic, instance}` (and `plugin run --place … --replace-instance
<schematic>#<instance>`, which wins) makes the placement, inside the one restore point it already takes:
1. give the cell a symbol **derived from the instance's own** (`InstanceSwap.DeriveSymbol`): the same outline, the pins at the same places in the
   same order, each named as the cell's port it is. The cell stages no `.csym`; its ports come from its netlist block's `define`;
2. put an instance of the cell at the instance's position, rotation and mirror, with its name;
3. remove the old instance. A connection in a schematic is geometry, so pin k is on the net pin k was on.
A cell with a different number of ports than the instance has pins is refused before anything is written. An instance with a reference pin
gets a cell with one in the same place: the plugin writes the reference as the last port, and the cell's ground is that pin (circuitRF renames no
net). The swap is `InstanceSwap`, in `src/Design/Schematic`, called by the window and the command alike.

**The cell remembers its source** (S2L-2). A placement that replaces an instance, or that carries `derivedFrom: {kind, file, toolVersion, options,
fit}`, has circuitRF write the `.ccell`'s `derivedFrom`: `{kind, file (relative to the workspace), sha256, plugin, pluginVersion, toolVersion,
options, fit}` — `kind` and `file` default to the replaced instance's, `toolVersion`, `options` and `fit` are the plugin's, the rest circuitRF's —
and the replaced part's type and parameters, so it can be put back. The plugin cannot write the `.ccell`. `check` warns `derived.stale` when
the file's SHA-256 is no longer the recorded one, or the file is missing. A plugin that places over a cell with a `derivedFrom` keeps the cell's
symbol (its instances are wired to its pins) and is refused when its port count differs.

**Convert Again and Revert to S-Parameters** (S2L-2) are on the menu of an instance of such a cell. Convert Again opens the plugin that made it, its
`hello.context` the instance as a cell instance (`instance.type` is `cell`, `instance.cell` the cell, `instance.derivedFrom` the recorded source with its
file absolute, `instance.snp` the file's ports and reference impedances and whether the part had a reference pin, and `convertAgain.cell`), and what it
places goes over the same cell. Revert puts an S-parameter instance on the recorded file back by the same swap run the other way, under its own restore
point, and leaves the cell in the workspace. Both rewrite the schematic, so both need it saved; the window reads it again afterwards.

A `.clay` from a plugin may carry its layout `ports` as layout port labels, and a `.cem` may reference them, so
a placed filter opens ready to simulate.

**A netlist is drawn** (DOH-12). A cell staged with a `.cnl` and no `.csch` gets its schematic drawn from the netlist by
`NetlistSchematic.Build` — the drawing `netlist --to-schematic` and the `schematic` view make — before anything is
written; one the drawing refuses is placed as the netlist alone, as before (`PlacedNetlist` in `src/Design/Plugins`):
- **A block**: nothing at the top level and one `define` named as the cell. Its body is drawn with a `Pin` per port (in the
  define's order, each labelled with its net), it gets a box symbol with as many pins, and its `parameters` go into the
  `.ccell`. Variables inside the define are the schematic's VAR rows — the names `cell` (§7) changes.
- **A circuit**: the top level, each instance of a cell the file defines drawn as that cell's instance in the workspace.

The block's Pins are named `PIN1`, `PIN2`, … and its box symbol's pins carry the port names, so Update Layout gives the
layout a pin and label per port that `check` matches to the symbol. A `wBond` line carrying its design inline
(`Design=<base64 .wBond>`, as `netlist` writes it) is drawn as that bond-wire instance, its pins from the design's own
symbol (DOH-12b).

So a hierarchy is placed as cells leaves first, each file stating the definitions it uses; `placed` lists them in that
order. The `.cnl` is kept beside the drawing, as before.

**A cell may carry `note`** (S2L-4): a line of text put above the drawing made from its netlist. A staged `.csch` with Pins and no symbol, in a cell
that has none, gets the box symbol a drawn netlist gets; one that replaces an instance takes its port names from its Pins. Replacing a cell's
schematic removes the file of the other kind (`.cnl` or `.csch`) the cell had, which would otherwise describe the earlier circuit.

**`placed` may carry `exports` and `report`** (S2L-4): staged files made for something other than this workspace (`["filter.inc"]`), and an object
of figures about them. `plugin run --export <file | folder/>` sends `commit` alone, copies the exports there and prints the report; nothing is
placed. In code it is `PluginHeadlessRequest.ExportTo`, and the answer is `PluginHeadlessRun.Exported` and `.Placed.Report`.

**`placed` may carry `state`** (DOH-12), as a reply does: what the plugin wrote, so it can update the cells later
(the `cell` call). The panel takes it into the document and sends one `update`, so the page shows the state after placing; `plugin run --place` writes it to the document.

**A cell may carry `derive`** (DOH-12b): `{place: ["U1=x,y,rot", …], wiresIn: "<package instance>", view3d: true}`. After
the cell is written, circuitRF derives the rest from its schematic with the functions its own commands use: the layout by
Update Layout from Schematic (`place` positions instances as `new layout --from-schematic --place` does), the bond wires
moved into the layout's frame from the named package's frame and seated on its pads, the schematic's wire instance updated
from the layout, and the 3D view made from the layout. What could not be done is a warning on the placement
(`PlacedDerivation` in `src/Design/Plugins`); the written cell stays. At `apiVersion` 5, **`ports3d`: `"wave"` or `"wall"`** gives the 3D view
its board ports: each board line runs to the edge as wide as the lead's land, the port stands on that edge, and its reference plane is moved in to the edge of the board's
cutout. A lumped port stands on each bond pad of the dies and capacitors, from the flange's top. The board stands on a carrier with a pocket for the package (`PackageView3d`).
**`ports3d`: `"sheet"`** is the same view with a lumped sheet under each line's end instead, for lines too near each other for wave ports (their fields overlap and the result is not passive).
**`ports3d`: `"none"`** leaves the view with no port and no setup, for a cell that is drawn whole here and solved as another cell.
**`ports3d`: `"pads"`** is for a board holding a cell with a package in it: a lumped port stands on each bond pad of the parts in that package, named by the
path (`XP/XM1.D`). With `frame: "layout"` a die that stands on the board itself has them too (`X1.RF`).
**`faceDown`: `{"X1": "<bump type>"}`**, with `frame: "layout"`, mounts a die face down: `FaceDown` and `MirrorX` on its placement, and what Add Bumps… with *This layout, under the part*
draws. The bumps are in the mount and not in the die, so one die cell serves both ways of mounting it.
**`objects3d`: `[…]` and `variables3d`: `[…]`** are bodies and variables in a `.c3d`'s own form, put into the 3D view that was made, for what no layout holds: a
cover over a board, whose height is a variable its walls are expressions of. A name the view has already is kept, and said.
**`em`: `{…}`** holds a setup's own fields (`em-setup`'s `Frequency`, `MeshFrequencyGHz`, `AirBox`, `ComponentPorts`, `BondWires`, …), joined into every setup of the
3D view that was made, one level deep, so a face of the air box can be stated without the others. A field no setup has is a warning, and the view stays.
**`turn`: `{"<instance>": degrees}`** turns a part from how the schematic draws it, counter-clockwise, and what is connected to it is laid out from there.
**`frame`: `"layout"`** says `place` and the wires are in the layout's own frame, for parts on a board or laminate with no package between; a `.clay` staged with the
cell is then the artwork they are put on.
**`keep`: `"changes"`, `"drawn"` or `"nothing"`** is for a cell placed again over a layout edited by hand. Place records in the `.ccell` (`PlacedLayout`) where each part and
pin stood and a digest of what was drawn, by `Generated` tag; the next Place writes the layout new and puts back what differs from that record (`PlacedDerivation.Merge`). A layout with
no record was made by hand, and is updated from the schematic and not written new.
**`artwork`: `true`** keeps a staged `.clay` under the parts of a cell with a package and `at` too: vias under an exposed pad, copper of the board's own.

**A cell may carry `arrange`** (`apiVersion` 5): `{"rows": [["IN", "X1"], …], "pins": {"left": […], "right": […], "top": […], "bottom": […]}, "labels": ["VDD"]}`.
Rows are instance and port names left to right, the first row on top; `pins` are the sides of the box symbol; `labels` are nets joined by a label at each pin instead
of a wire. Parts not named are placed around them.

**A cell may carry `technology`** (`apiVersion` 5): the technology its layout uses, a `ref` of §4.4. One the workspace lacks is copied into its `tech` folder, with the
materials it uses. `simulate` takes the same `technology`.

**A cell may stage a `.cdd`** (`apiVersion` 5): the data display its runs open, written in the workspace folder. One already there is kept.

---

## 7. Host services — work a plugin asks circuitRF to do

A plugin is allowed to ask; it is never handed circuitRF's internals. It sends `host {id, call, …}` before its reply to
request `id` (several may precede one reply, answered one at a time), and circuitRF answers `hostReply {id, …}` — or
`hostReply {id, error}` with a sentence, after which the session carries on. Results land in the staging folder,
never the workspace. Each call is a thin wrapper over a capability circuitRF already has
(`src/Design/Plugins/PluginHostServices.cs`, held by a source scan); the CLI's verbs it uses run **in circuitRF's own
process** through `src/Cli/PluginVerbs.cs`, with the isolation `serve` gives a tool call (brief-plg-4).

| `call` | Arguments | Is | Returns |
|---|---|---|---|
| `simulate` | `cnl`: a staged `.cnl`; `analysis`: its analysis's name (optional when the file has one) | `circuitRF sparam`, `dc`, `hb` or `tran` on that file, picked by the analysis's kind; a named inner analysis runs its sweep. A transient that stops before its `Stop` is an error with the reason. **From a button only** (X5, DOH-12: inside an `action`, or `plugin host`, which a person runs): also `lp`/`lpp` on a loadpull, `env` on an envelope (DOH-12b), `dpd` on a DPD analysis (DOH-15: both states, no DPD and DPD, in the one result), and `em` on a staged `.cem`/`.c3d` (`setup`: an embedded setup; `dryRun: true`: the cost and the refusals, nothing solved; `otherwise`: the button of what the plugin can do in place of a run past the computer's memory); from an update or a commit all four are refused, since neither should start a long run. `loadpullFile` (version 6): an `lp` run's result also written as an `.spl` under that staged name, by the writer `-o x.spl` uses; the reply repeats its path, and a placed cell may hold it beside its netlist. The action's progress and Stop are the run's progress and cancel | `{result: <staged .npy>, touchstone: <staged .sNp, for a plain sparam>, cubes: [names], messages}`; for `em`, `{report: <the verb's --json document>, messages}`. One estimated past the memory (or the user's own limit) is asked about first, as Simulate asks, with *Run Anyway*; not started, its error has `reason: "memory"`, and `otherwise: true` when the plugin's button was the answer. `plugin run` starts it only with `--force`, against `--memory-limit <GB>` where given |
| `resolve` | `what`: `technology`, `substrate`, `cell`, `device` or `reference`; `name` (a technology path, `"conductor : technology"` or the substrate a parameter delivered, a cell folder); for a reference `ref` and `from` (default the workspace) | A technology, substrate or cell is the object a parameter of that kind delivers (§3.1), so a plugin gets one shape either way; a technology with no `name` is the workspace's default. A reference is `explain <from> --ref <ref>` | `{resolved}` — for a reference, `explain --json`'s report, walks and all |
| `evaluate` | `expr`; `unit` (a base unit, optional); `path` (optional) | With `path`, `explain <path> --expr` — that document's resolved scope. Without, as a quantity parameter's text is evaluated: a workspace has no variables of its own | `{value, unit}` (with `path`, also `kind` and `text`) |
| `lineModel` | `line` (`microstrip`, `stripline`, `cpwg`), `substrate`, `width` (m), `gap` (m, CPWG), `freq` (Hz, a number or an array) | The elaborated MLIN, SLIN or CPWG on the substrate the line calculator gives its model column (`LineCalculator.ModelSweep`) | `{z0: [...], eeff: [...], alphaDbPerM: [...], messages}` |
| `temperature` | `wires`: `[{name, diameter, length, count, material, startC, endC, dc, rf: [{freq, peak}]}]`; `traces`: `[{name, width, h, t, er, tanD, sigma, roughness` (or a `substrate` object, as a substrate parameter delivers it)`, k, baseC, dc, rf: [{freq, peak, voltage}]}]`; base SI, a wire's currents per array, a trace's at its hottest place | X9 (brief DOH-9): a wire array is the wBond's own solve (`WireConductiveBalance.Advance`), its RF current shared equally; a trace is the solve every microstrip line part reports `TraceTemp` from (`TraceTemperature.AtPlace`); with no `voltage`, a matched line's | `{wires: [{name, tempC, state}], traces: [{name, tempC, riseK, heatWPerM, state}]}`; `tempC` is null past runaway |
| `deviceCurrent` | `model`: a `.cmodel`; `params`: its `N`, `W` and switches, as on the instance; `tempC`; `vgs`, `vds`: one period of the intrinsic voltages, evenly spaced; `grid` (optional): `{vgs, vds}` | What the channel conducts along that period (`ChannelCurrent`): conduction only, no charge current, so with `vds` it is the loadline at the intrinsic drain. The traps are held at the value that period settles them to, and the grid's IV curves are at the same value. For a harmonic-balance result, the voltages are the `V` cube's `gi`, `di` and `si` nets | `{current, held: {state: V}, periphery, grid: [[A]]}`: a row of `grid` to a `vgs` With `network: true` the reply also has the device from its terminals to its channel at that size: `network`, netlist lines on the nets in `pins` (gate, drain, source) and `gi`, `di`, `si`, and `capacitance: {cgs, cgd, cds}` (F), what the fundamental meets at that swing. |
| `read` | `path`: a load-pull file (`.spl`, `.lpcwave`, `.satwave`, `.sat`, `.cst`), relative to the workspace | DOH-6b: read by the reader the Data Display opens it with (`LoadpullFiles.Read`) and staged as the `.npy` a run writes, so a plugin reads it with the same code as a result | `{result, cubes, plane?}`: the staged `.npy`, its cube names, and the reference plane the file states |
| `package` | `name`: a package type (`circuitrf reference packages` lists them); `parts` (optional): `[{name, x, y, width, height}]` in metres, the package frame with its origin at the body's centre; `clearance` (m, optional, 0.1 mm by default) | DOH-10b: the Package component's leads (`PackageTypes`, with `PackageCorrections`' 3D factors where a solve exists) and its inside (`PackageInside`); with `parts`, `PackageInside.Room`; `biasLeads` (`bent` or `straight`) sets how extra bias leads leave, for `lands` | `{name, lands: [{name, width}], leads: [{name, side, inductance, capacitance, solved}], couplings: [{a, b, mutual, capacitance, solved}], pad, basis, maxFreq?, inside?: {outline, attach, attachArea, innerEnds, leadTop}, flange? (a package soldered to a heat sink): {width, height, thickness (m), conductivity (W/(m·K)), material}, room?: {fits, attachArea, used, free, misfits: [{part, why}]}}`; `solved` false is the estimate alone |
| `cell` | `cell`: a placed cell's name; `action`: `read` (with `names`, optional) or `update` with `changes: [{name, expected, value, force?}]` | X7 (DOH-12): the cell's named values are its schematic's VAR rows (`PlacedCellValues`). `update` changes a value only where the schematic still holds `expected`; any other value is a **conflict**, returned and kept (`force` overwrites it: the designer's "use the tool's"). The changes are one write after one restore point, so one restore undoes them; nothing else in the drawing moves | `read`: `{values: {name: text}}`; `update`: `{applied: [names], conflicts: [{name, expected, found, value}], checkpoint?}` (`found` null: no such row) |
| `report` | `deck`: the slides (`cli.md` §51), its paths relative to the staging folder; `name`: the file's name, without an extension | `ReportVerb`'s own drawing, so a report from a button and one from the command line are the same file. **From a button only.** A file of that name is replaced | `{report, messages}`: the PDF's path, in the workspace, or in the staging folder where there is none |
| `solvers` | none | The 3D EM solvers (`Em3dSolvers`): which are installed, which find resonances, and the one preferred in Settings ▸ Solvers. It starts each program to ask its version, so ask once, not at every update | `{solvers: [{name, key, installed, eigenmode}], preferred}`: `key` and `preferred` as a setup's `Solver3D` spells them |
| `picture` | `path`: a document of the workspace or the staging folder; `options`: the `render` verb's own, without `-o`; `name`: a file name ending in .png or .svg | `render` on it, into the staging folder: an `image` view (§5.5) of a 3D field, say | `{picture, messages}`: the name |
| `unsaved` | `ask` (optional): the files and folders a run is about to read | The files open with changes not yet saved, in the window that started the plugin (`WorkspaceViewModel.UnsavedFiles`): what a plugin reads from disk is the file as last saved. A cell edited inside its parent's tab is listed under its own file; a document never saved has none. Asked at any time, so a long run can ask again at its end; a window plugin may ask too | `{known, files: [absolute paths]}`, and with `ask` also `go`: of those files, the ones not saved are asked about in one question (Save, Use Saved, Cancel), and `go` is false for Cancel or where nobody can be asked. `files` is read again after a save; `known` is false where there is no window (`plugin run`, `plugin host`), and `files` is then empty |
| `schematic` | `path` (optional): a `.csch` or a cell folder, relative to the workspace; without it, the schematic in front | A read-only copy of a schematic's connections. From a window it is the extraction Simulate runs (`WorkspaceViewModel.OpenSchematicForPlugin`), so edits not yet saved are in it, those of the cells under it too; nothing is saved. With no window it is `circuitRF netlist` on the file, and `path` is required | `{live, path, cnl, base, pins: [{instance, type, pin, net, pinType}], messages}`. `live`: taken from the window. `path`: null for one never saved. `cnl`: the staged netlist, sub-cells as its `define`s; its relative file names are relative to `base`. `pins`: the top level's, `pin` from 1; `type` is the part's netlist name or the cell's name, null for a drawing symbol; `pinType` is `SymbolPin.PinType`, null for none |
| `help` | `page` (optional) | Opens the plugin's documentation (§3.3) at that page. From an `action`, or from a `window` plugin outside any request; refused from an update, and where there is no window | `{opened: true}` |
| `requirements` | `action`: `check` or `upgrade`; `package`: one its own `requirements.txt` names. From `plugin host`, also `plugin`: the plugin's id | S2L-4: `check` compares the version in the plugin's Python with the newest on its index (`pip index versions`, with the options its requirements give). `upgrade` installs the newest into the shared environment or the plugin's own, after a dry run with every sharing plugin's requirements: a conflict is refused and changes nothing. **From a button only**, and it asks the person first, since both reach the network; `plugin host` in a terminal is the asking, and MCP may only `check`. The upgraded pin is kept beside `requirements.txt` as `requirements.upgraded.txt` and used by every later install | `{installed, newest, newer}`; `{declined: true}` when the person said no |

- **Every host call can be made from the command line** with `circuitRF plugin host <call.json | -> [--workspace <dir>]` (or
  `--call '<json>'`), and from MCP as the `plugin` tool's `host` action: the same JSON in, the same answer out.
- **`line`, not `type`**: every message's `type` names the message, so a host message cannot carry a second one
  (`package` names its type as `name` for the same reason).
- **A number is any JSON number**: an in-process call holding an integer (`count: 12`) reads as 12, never as absent.
- **`cpwg` has a ground plane below and `cpw` has none**: the CPWG and CPW components.
- **`simulate` on a `.cem` or a `.c3d` runs EM, from a button only.** The file is staged, or is one in the workspace, such as a 3D view the plugin placed;
  its results are then where the application writes them. The reply has `report`, `touchstone`: the result's path, and `result`: its `.npy`, which is all that a run for resonances has. From an update it is refused, as is `model=em`
  anywhere in the chain, with "EM runs are placed and run by the user", **and loadpull and pursuit** for the same reason: a plugin update must not start a run measured in minutes.
  `sparam` and `dc` take no analysis name, so the analysis must be the file's first of its kind; stage another in a file
  of its own.
- **Deadlines and cancel.** A `simulate` is given nine tenths of its request's manifest deadline (an `update`'s 30 s, an
  `action`'s 10 min); past it the run is stopped at its next work boundary and the reply says so, leaving the plugin the
  last tenth to report it — a slow sweep belongs behind an `action`. `cancel {id}` stops the run its request started,
  through the run's own cancellation token.
- **The busy bar** says "circuitRF is simulating…" while a `simulate` runs.
- `simulate` is what lets a synthesis plugin show the response of the circuit it designed with circuitRF's own engine
  and models, rather than a second, private approximation that disagrees with what the user will get after placement.
  `lineModel` is the same reason applied to a single line.

---

## 8. `window` plugins — the plugin draws its own window

`kind: window` is for a tool that needs more than the vocabulary: a live tuner, a drawing editor, an instrument
front panel. circuitRF starts the program with the same `hello` (workspace, context, staging folder) and then
draws nothing and only listens, until the process exits:
- `placed {id, cells}` places, exactly as §6.3, and is answered `placedReply`;
- `host` calls are answered as §7 (with no request deadline);
- `open {id, path, reload?, focus?}` opens a staged or workspace document in circuitRF, answered `openReply`.
  A document already open is brought forward and not read again, unless `reload` is true: then it is read again
  through `ReloadDocumentsAt`, as a restore reads it, keeping its place in the main tab strip, and answered
  `reloaded: true`. A tab in a floating window or a side pane comes back in the main strip (`ReloadDocumentsAt`'s own
  behaviour). One with unsaved changes (`WorkspaceViewModel.UnsavedFiles`) is left alone and answered with an error:
  work is never dropped. So is one whose tab is still the same object after the reload: a kind `ReloadDocumentsAt` does
  not reopen (`DocumentPathAndKind` has no kind for it: a Smith chart, harmonicaRF, wBond) or a close that failed.
  `open`s run one at a time, and a `.clay` not open yet is answered once its tab exists, so a plugin's next `open`
  finds it.
  `focus: false` brings no window forward, so the keyboard stays in the plugin's: an open tab is selected in its strip,
  and a reloaded one keeps whether it was selected. A live preview sends both on every edit (`WorkspaceViewModel.OpenForPluginAsync`).

`id` on these is the plugin's own; circuitRF answers with the same one. It is listed under Tools ▸ Plugins with
"Opens its own window." in its tooltip. **One instance per plugin**: choosing it again while it runs brings nothing
forward — circuitRF cannot raise another process's window — and says it is already running. When circuitRF exits it
sends `bye` to each, waits 2 s, then kills (`PluginWindows.CloseAll`). A window plugin that exits by itself has been
closed by its user, and Messages says so in one line. One that exits with a code other than 0, breaks the protocol or
misses the `hello` deadline gets its last five stderr lines in Messages as well, and the line opens its log: every
session's stderr is written to `logs/plugin-<id>.log` in the per-user state directory.

While it starts, Messages shows "Starting *name*" (a `DeferredProgressRow` that appears after 350 ms, as a slow layout
open's does). Its Cancel ends the process, and it settles at `hello`. A plugin that sends `progress` before `hello`
keeps the row up past `hello`, showing its text and fraction, until a `progress` with `fraction` 1, its first `placed`
or `open`, or the end of the session (`WorkspaceViewModel.WindowPluginStart`). Once the row has settled, a window
plugin's `progress` is dropped, and so is circuitRF's own "Simulating" for a `simulate` it asks for; a clear (neither
text nor fraction) is not counted, so it neither keeps the row up nor settles it. No new `apiVersion`: an older circuitRF accepts a window plugin's `progress`
and drops it (§12).

It has no headless form unless it also declares `params` and answers `commit` without a window when `hello`'s `mode`
is `headless` (`PluginManifest.HasHeadlessForm`); `circuitRF plugin run` refuses one without, saying it "has no
headless form".

**A display's variables are the seam a display-bound plugin would use** (brief-ddl-7, not yet scheduled). A Data
Display's markers, input controls and trial selection are listed, read, set and subscribed to through
`DisplayVariables` in `src/Render/DataDisplay/Links/` — below the firewall, and never through a view model.
`circuitrf render --marker/--control` sets through it, and the window holds one over its live tabs whose sets are
made as the canvas makes them (an undo step, a dirty mark, a live follow). A display-bound plugin session would be
handed that object; the protocol for it (a `display` kind, `event {kind: "variable"}`, `set` in a reply, declared
control panels, live data sources) is sketched in the brief and is not built.

---

## 9. Installing

### 9.1 Where plugins live

Per user, beside the preferences: `<app data>/circuitRF/plugins/<id>/<version>/`. One version of a plugin is active
at a time; the previous one is kept until the next update succeeds, so an update that fails to start can be rolled
back from the Plugins tab.

### 9.2 Three ways in

| From | How | Trusted by |
|---|---|---|
| **The vetted list** | Settings ▸ Plugins lists `plugins/index.json` (§10); Install downloads the release asset named there and checks its SHA-256 | The review that put that version on the list, and the user's one-time permission |
| **A GitHub or GitLab link** | Paste it on the Plugins tab, or Install from address…: the repository's page, a clone address or a release link, and a version picked from its releases (or tags); circuitRF downloads that tag's release asset for this platform, or the source archive | The user alone; the dialog says the plugin is not on the list |
| **A folder** | Install from folder… copies it (a folder holding exactly one plugin is taken for that plugin; one whose program is not built is refused, saying so); Link folder… runs it in place, for a plugin under development, and re-reads the manifest on every start | The user alone |

No address is fetched without the user asking. circuitRF holds no credential: a private repository is out of
scope for the first version.

A downloaded executable is written by circuitRF itself, so macOS quarantine and Windows' mark of the web are not
set; this is the same reason the updater's payload is not blocked (`auto-update.md` §4.1). That makes circuitRF's
own permission prompt the only gate, which is why it exists.

### 9.3 Python plugins

**There is one Python.** Plugins run on the interpreter `PythonInterpreterDiscovery` finds — the one Settings already lets
the user choose for kits — and circuitRF never installs another. A plugin declares `requiresPython` and may ship
`requirements.txt`:

- **No requirements** — it runs on that Python as it is. Nothing is made and nothing reaches the network.
- **Requirements** — they go into ONE shared plugin environment, `<plugins>/.python`, so two plugins that need the same
  package share one copy. The new plugin's requirements are resolved together with every sharing plugin's by
  `pip install --dry-run` first, so the shared environment is never changed unless all of them fit; then installed
  together and confirmed with `pip check`.
- **Conflicting requirements** — only then does the plugin get an environment of its own under its version folder, and
  the install log says which requirement could not share.

- **A linked folder** has its requirements in a `.venv` inside it, made on Allow and brought up to date at the next open after
  `requirements.txt` changes; never in the shared environment, which a plugin being written must not constrain. A stamp in
  the `.venv` holds the requirements it was made from, and one without a stamp is the author's own and is left alone.

PDK kits keep their own environments: a plugin's install must never be able to change a kit's packages. Installing
requirements is the one step that reaches the network for a Python plugin, and the install dialog says so.

### 9.4 Permission

Before a plugin first runs, circuitRF shows the prompt kit scripts get (`PCellTrustDialog`'s shape): name, version,
author, where it came from, whether it is on the vetted list, what it will run (the executable or the interpreter
and entry), its `homepage` as text to select with a Copy button (never a link; Settings ▸ Plugins has the same under each plugin), and its license, with the text of the folder's `LICENSE` file: allowing the plugin accepts it, so a plugin that installs
someone else's program ships that program's license there. **A plugin runs with the user's own permissions**: the prompt says that, and so does the user doc.
Nothing about a separate process is a sandbox. An update to a new version asks again unless the new version is on
the vetted list and the old one was.

**Permission is granted only in the window** — this prompt, or Settings ▸ Plugins — and never by the command line or
an MCP tool call, on purpose: anything that can type a command can be an agent, and running someone else's program with
the user's permissions is the person's decision. The command line and MCP can take permission away, never give it.

`CRF_NO_PLUGINS=1` and a `no-plugins` file beside the install turn plugins off entirely, with the same precedence
`ExternalWorkerPolicy` gives device workers, so a managed installation can forbid them.

---

## 10. The vetted list

`plugins/index.json` in this repository:

```json
{
  "schema": 1,
  "plugins": [
    {
      "id": "example.coupled-line-filter",
      "name": "Coupled-Line Filter",
      "summary": "Edge-coupled bandpass filters on a microstrip substrate.",
      "repo": "https://github.com/example/crf-coupled-line-filter",
      "versions": [
        { "version": "0.3.0", "tag": "v0.3.0", "minCircuitRF": "1.8.0", "apiVersion": 1,
          "assets": { "any": { "url": "https://github.com/…/plugin-0.3.0.zip", "sha256": "…" } },
          "reviewed": "2026-11-20" }
      ]
    }
  ]
}
```

- **An entry may declare `contexts`** beside `summary`, in the manifest's object form (S2L-1): an instance type that no
  installed plugin claims but a vetted entry does shows the offer disabled — "Install the snp2le plugin to convert to lumped
  elements", the label lower-cased and without its ellipsis — and a last row that opens Settings ▸ Plugins at that entry.
- **A version is vetted, not a plugin.** A new release goes on the list by a PR that adds its entry, and is
  reviewed like any other change.
- **What a review checks** is in `docs/user/src/reference/plugins.md`'s "Getting a plugin on the list" section: the
  source matches the tag; it writes only into its staging folder; it reaches the network only when a parameter or
  button says so; it starts no background process; it names no commercial EDA tool or PDK; its licence is stated.
- circuitRF reads the list from the release it was built from, and refreshes it from the repository's `main` when
  the user presses Refresh on the Plugins tab, under the same "nothing reaches a network without being asked"
  rule as updates. The list read from `main` must be signed by the key the updater already verifies
  (`tools/ReleaseSigner`), so a compromised mirror cannot add an entry.

---

## 11. The CLI and MCP

```
circuitRF plugin list [--json]
circuitRF plugin describe <id> [--json]                     # parameters, views, version, where it came from
circuitRF plugin run <id> --set name=value … -o <dir>        # one update, writes views + readouts as files
circuitRF plugin run <id> --set … --place <workspace> [--cell name] [--replace | --new-name name]
circuitRF plugin run <id> --instance <schematic>#<instance> [--set …]    # opened on a schematic instance (S2L-1)
circuitRF plugin run <id> --set … --export <file | dir/>      # the file it makes for another program (S2L-4)
circuitRF plugin run <file.ccascade> --set 'sections[2].z0=60 Ohm' [--save-as <file>]   # a plugin document (DOH-3)
circuitRF plugin run <file.cpa> --set model=… --action extract                    # a button, headless (DOH-6)
circuitRF plugin run <file> … --action <name> [--force | --memory-limit <GB>]    # a 3D EM run larger than the memory: run anyway, or refuse sooner
circuitRF plugin deny <id>                                    # there is no allow: §9.4
circuitRF plugin install <folder|link|id> [--tag t] [--link] / uninstall <id> / update <id> / rollback <id>
```

- `run` sends `hello`, one `update` (or, with `--action <name>`, that button's `action`; its host calls are answered and the
  state it returns is written to the document) and, with `--place`, one `commit`. Views are written as files into `-o`: a
  plot as its data plus a `.cdd`, a layout as a `.clay`, a schematic as its `.cnl`, a table as `.csv`, readouts as
  `readouts.json`.
- **A plugin document** (DOH-3) is opened by naming it (or `--document <file>`): its plugin is the one it names, its
  values and state are the starting ones, `--set` changes them, and after the run the document is written back —
  values and the state the plugin returned — by the writer the panel's Save uses, or to `--save-as`. `--save-as` with
  no document makes a new one. A table cell is `--set name[row].column=value` (rows 1-based; one past the last adds
  a row), a whole table `--set 'name=[["a","50 Ohm"],…]'`. A reference loop is refused naming its documents.
- A plugin not yet permitted is refused with `plugin.permission.needs-user`, which says only the person can allow it,
  in circuitRF (§9.4). `CRF_NO_PLUGINS` beats any permission.
- The MCP `plugin` tool has `list`, `describe` and `run` (with `document` and `saveAs`), with the same refusals, and `install`/`uninstall` from
  brief-plg-6 §5. It never grants permission.
- `cli.md` §42 is the verb's full description.

---

## 12. Versioning

- `apiVersion` is an integer. circuitRF supports a range; the `hello` exchange picks the plugin's. **This circuitRF
  speaks 1 to 6.** Version 2 (DOH-3) adds the `document` type, the `table` and `document` parameter kinds, the
  `steps` container, `state`/`steps` in replies, a message's `param`/`row`/`column`, the `reference` event, plot
  `cursors`, the slider without the experimental flag, and (DOH-6b) the `device` parameter kind. A version 1 manifest that uses any of them is refused by
  name; a version 1 plugin is spoken to exactly as before. Version 3 (S2L-1) adds the instance context in `contexts` and
  the instance in `hello.context`; a version 2 manifest that uses it is refused by name. Version 4 adds §4.3 and what goes with it in
  a reply (`sliders`, the judged step states and table cells), `frequencyUnit` in `hello`, and a parameter's `was`, `tip`, `tips` and `optionsFrom`.
  Version 5 adds `"control": "picker"` with a reply's `pickers`, a `technology` from `anywhere`, and on a placed cell `arrange`, `technology`, a staged
  `.cdd` and `derive.ports3d` (§4.4, §6.3). Version 6 adds the document's type and `for` (§4.5).
- `open`'s `reload` and `focus` (§8) came with no new version: an older circuitRF ignores both, opens or raises the
  document as before and answers without `reloaded`, so the plugin can tell what happened. New
  host calls (`unsaved`, `help`) were added the same way.
- A plugin built for a newer `apiVersion` than this circuitRF supports is listed dimmed with "needs circuitRF
  x.y".
- A new widget, view kind, message field or host call is a new `apiVersion` when an older circuitRF would
  misread it, and only then. An unknown optional field is ignored, never refused.
- The frame and every message format carry the PCell wire's rule: nothing is renamed, only added.

---

## 13. What is deliberately absent

- **Loading a plugin's code into circuitRF.** P-1.
- **Plugin-supplied controls, XAML, styles or colours.** P-2, P-3.
- **A drawing API.** The `image` view is the whole of it.
- **Plugins that change circuitRF's own behaviour** — a new component model, a new analysis, a new file format, a
  menu in another editor. A component model already has its route (`pdk-external-devices.md`, Verilog-A); a
  layout generator already has its route (PCells, `pcell-contract.md`). A plugin may *produce* a cell that uses
  either.
- **Plugins writing into a workspace.** P-5. The `cell` call (§7) is circuitRF changing values a plugin placed, where they
  are still what it wrote, after a restore point.
- **Permission stored in a workspace.** P-6.
- **Private repositories, credentials, and a hosted plugin store.** The list is a file in this repository.

---

## 14. Plugin, PCell, or pull request?

| If the tool… | It is a… |
|---|---|
| is one parameterised layout cell that should stay live in a layout | **PCell** (`pcell-contract.md`) |
| is a device model | **external device / Verilog-A** (`pdk-external-devices.md`) |
| synthesises, calculates, imports or reports, and its author wants to own it | **plugin** |
| is broadly useful, maintained, and fits circuitRF's standards | **pull request**, often after it proved itself as a plugin |
