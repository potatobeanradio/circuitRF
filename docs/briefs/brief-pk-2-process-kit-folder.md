# Brief PK-2 — creating a process kit, and designing on one

**Series:** PK (`brief-pk-0-overview.md`) · **Tag:** `R-pk2-n` · **Depends on:** PK-1

## Why

After PK-1 a `.ctech` can describe a process completely, but there is no such thing as a *process kit*
to put it in: nothing creates the folder that holds a process's technology together with its device
models and fitting documents, nothing starts a workspace from one, and a `Devices` entry is not
something a schematic can place.

## Scope

### R-pk2-1 — One creation function, called by the GUI and the CLI

`ProcessKitCreate.Create(folder, name, startFrom)` in `src/Design`, following `WorkspaceCreate`'s
pattern (root `CLAUDE.md`: an operation that lives only in a view model is not a capability). It
creates:

```
<folder>/
  <name>.ctech        the process: layers, stackup, rules, Sources, Stated, UncheckedRules, Devices
  models/             the .cmodel files the Devices entries name
  fits/               the Model Composer .cmc documents that produced them, and their caches
```

`startFrom` is a shipped technology id (default: the shipped GaAs MMIC technology, the closest
starting point for a compound-semiconductor process) or `none` (an empty technology). The created
`.ctech` is the chosen entry's own bytes with the name changed, as `WorkspaceCreate` writes its copy.

- **GUI:** File ▸ New ▸ Process Kit…, a dialog with a name field and a **folder picker** (folder
  glyph). A non-empty folder that is not already a process kit is refused, naming what is in it.
- **CLI/MCP:** a noun on `new` — `new process-kit <dir> --name <name> [--from <tech-id>|none]` — and
  the MCP `create` tool's `what=process-kit`. No new verb.

A folder is a process kit when it holds exactly one `.ctech` with a `Devices` list or a `Sources`
map, or one created by this function. State the rule once (`ProcessKits.IsKit`) and use it everywhere.

### R-pk2-2 — A workspace on a process kit: reference or copy (decide first)

Two ways exist, each with precedent. Measure both on the invented process and decide before building:

| | A — reference the kit | B — copy the `.ctech` |
|---|---|---|
| Precedent | a referenced PDK (`.cws` records the kit path; `pdk-import.md` §4) | a shipped technology (`WorkspaceCreate` copies it into `tech/`) |
| A kit fix reaches existing designs | yes, at next open | no, until the user re-copies |
| A design opens without the kit | technology missing (repair flow) | yes; devices unresolved |
| Same-layer-table rule (R47a) | trivially one table | copies of one table are already one technology |

Proposed: **A**, because a device model is refitted after the design starts, and every copy of a
`.ctech` would then carry a `Devices` list pointing at models it no longer describes. Whichever wins,
the `.cws` records the kit path through `WorkspaceRefs`' relative/absolute rule, and a broken kit is
repairable through File ▸ Manage Libraries… as a broken PDK is (`pdk-import.md` §8).

New Workspace gains a "Process kit" choice beside the shipped technologies (a folder picker), and
`new workspace <dir> --process-kit <kit>` its CLI spelling.

### R-pk2-3 — A `Devices` entry is placeable

Each device with a `Model` appears in the Library palette under the kit's name and places a
`ComposedFET` (or the diode's equivalent once PK-6 adds one) with `File=` the kit's `.cmodel` and the
device's parameters as instance parameters, defaults from the entry. Finger count maps to `N`. A
parameter outside its `[Min, Max]` or off `Step` is a `check` error on the schematic, naming the
validated range. A device with no `Model` yet appears greyed with the reason.

### R-pk2-4 — The passives work with nothing more

A workspace on the kit places MIMCAP, TFR, SPIRAL, OCTSPIRAL and AIRBRIDGE, simulates them and EM-solves
them on the kit's stackup, because `MmicStackResolver` reads that stackup. If the kit's technology
cannot resolve a part, `MmicStackResolver.Why`'s sentence is what the user sees. Nothing new is built
for this; the gate proves it.

## Out of scope

Rule kinds (PK-3), measurement readers (PK-4), fitting (PK-5/6), the FET's layout (PK-6).

## Gates

- **R-pk2-5** — `new process-kit` creates the folder; `ProcessKits.IsKit` is true for it and false for a
  workspace and an empty folder.
- **R-pk2-6** — a workspace on the invented kit places the invented FET from the palette (its `.cmodel`
  taken from the Model Composer example), and a DC run converges.
- **R-pk2-7** — on that workspace, a MIMCAP and a SPIRAL simulate, and an EM dry run of a short line
  reports the kit's stackup.
- **R-pk2-8** — moving the kit and re-adding it under the same name repairs the workspace with no
  schematic edit (if A is chosen).
- UI: a UiSnapshot of the New Process Kit dialog and the palette group, inspected (root `CLAUDE.md`).

## When done

`reference process-kits`: the "create the kit" and "start a workspace" steps, with their MCP calls.
`src/Design/RESOLVED.md`: the reference-versus-copy decision and its measured reasons.
