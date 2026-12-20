# Brief S2L-1 — A plugin offered from a schematic instance

**Series:** S2L-1 … S2L-6 (overview: `brief-vck-0-overview.md`) · **Tag:** `R-s2l1-<n>` · **Depends on:** — ·
**Design note:** `vacask-and-snp2le.md` S-3, §4.1, §4.4, §4.8; `plugins.md` §3, §6
**Area:** `src/Design/Plugins/PluginManifest.cs` (`contexts`), `PluginIndex.cs` (the vetted list's entries),
`PluginSession.cs` (`hello.context`), the schematic's instance context menu (`src/Ui/Views/Content/SchematicView.axaml.cs`),
`docs/design/plugins.md` §3 and §6.2, `src/Design/RESOLVED.md`.

## The gap

A plugin can be offered from a cell, a layout, a result or a technology, but not from an instance in a schematic, and
circuitRF cannot tell a plugin which instance the user meant. So an S-parameter block cannot be converted from where it
is drawn.

## Requirements

**R-s2l1-1 — An instance context.** `contexts` accepts, beside its strings, objects
`{"instance": "<component type>", "label": "<menu text>"}` (here `{"instance": "SnP", "label": "Convert to Lumped
Element…"}`). Older manifests read unchanged. `apiVersion` rises by one for a manifest that uses it, and `plugins.md` §3
and §12 say so.

**R-s2l1-2 — `hello.context` carries the instance**: the schematic's path, the instance's path and name, its component
type, its parameters as written and as resolved, and, for an S-parameter instance, the resolved file path, its port count,
its reference impedances and the net on its reference pin (null for global ground).

**R-s2l1-3 — The menu.** Right-click on an instance lists, after circuitRF's own items, one item per installed plugin
claiming that instance type, by its `label`. With one plugin claiming it, the item is the label alone; with several, each
item adds the plugin's name.

**R-s2l1-4 — Shown before it is installed.** A vetted-list entry may declare the same `contexts` object. For an instance
type that no installed plugin claims but a vetted entry does, the item is shown **disabled** with the tooltip "Install
the <plugin name> plugin to <label, lower-cased, without the ellipsis>" (for snp2le: "Install the snp2le plugin to
convert to lumped elements"), and the menu's last line for it opens Settings ▸ Plugins at that entry.

**R-s2l1-5 — Refused instances.** Before the plugin starts, circuitRF refuses (item disabled, the reason as its tooltip):
a de-embedding block; an instance with a statistical or perturbation offset; a file it cannot read. An **active** file
(`SnpModel.ActivityFor`) is refused with its measured σ_max. A file whose noise rows say it is not thermal is allowed;
the plugin's panel shows the warning (S2L-4). These checks are circuitRF's, not the plugin's: they hold for every plugin
claiming `SnP`.

**R-s2l1-6 — Headless.** `circuitrf plugin run <id> --instance <schematic>#<instance>` gives the same context, so the
command is a capability (P-7).

## Gates

1. **Manifest.** A manifest with the object form reads; one with only strings reads as before.
2. **The item's states**, UiSnapshot PNGs looked at: no plugin and no vetted entry (no item); vetted entry, not installed
   (disabled, tooltip); installed (enabled); a de-embedding block (disabled, reason).
3. **Context.** A test plugin echoing `hello.context` returns the instance's file, ports and reference net.

## Not here

Replacing the instance (S2L-2); the plugin itself (S2L-4).
