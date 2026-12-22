# Brief S2L-2 — Placement that replaces an instance

**Series:** S2L-1 … S2L-6 · **Tag:** `R-s2l2-<n>` · **Depends on:** S2L-1 · **Design note:** `vacask-and-snp2le.md` S-4,
S-7, §4.4, §4.7; `plugins.md` P-5, §6.3
**Area:** `src/Design/Plugins/PluginPlacement.cs`, `PlacedNetlist.cs`, `src/Design/Cells` (the `.ccell`'s provenance),
`src/Design/Schematic` (the instance swap), `src/Cli/Plugin.cs` (`--replace-instance`), `check`, the schematic's context
menu, `src/Design/RESOLVED.md`.

## The gap

A plugin's placement makes a new cell and stops. Putting it where the S-parameter block was, rewiring it, and getting
back to the block if the result is wrong are all left to the user, by hand.

## Requirements

**R-s2l2-1 — `placed.replaces`.** `placed` (and `plugin run --place`) may carry `replaces: {schematic, instance}`. The
placement then, inside the one restore point it already takes:
1. gives the new cell a **symbol derived from the replaced instance's own symbol**: the same outline and pin positions in
   the same order, the pins named as the cell's ports, its label the cell's name;
2. puts an instance of the cell at the replaced instance's position, rotation and mirror, keeping its instance name;
3. binds pin k to the net pin k had, and removes the old instance.
The swap is a function in `src/Design/Schematic`, called by the GUI and the CLI alike. A port-count mismatch is refused
before anything is written.

**R-s2l2-2 — The reference pin.** When the S-parameter instance has a reference pin, the cell gets one in the same place,
and the cell's netlist's ground is that pin (the plugin writes it as the last port; circuitRF does not rename nets).

**R-s2l2-3 — Provenance.** The cell's `.ccell` records `derivedFrom`: `{kind, file (relative to the workspace), sha256,
plugin, pluginVersion, toolVersion, options, fit}` with `fit` as the plugin reports it. Written by circuitRF from the
`placed` message; the plugin cannot write the `.ccell`.

**R-s2l2-4 — Stale.** `check` warns (`derived.stale`) when the recorded file's SHA-256 no longer matches, and when the file
is missing.

**R-s2l2-5 — Convert Again and Revert to S-Parameters.** On an instance of a cell with `derivedFrom`, the context menu
offers **Convert Again** (the plugin opened on the recorded file and options, placing over the same cell) and **Revert to
S-Parameters** (an S-parameter instance on the recorded file put back in its place by the same swap run the other way,
under its own restore point). Revert leaves the cell in the workspace.

**R-s2l2-6 — CLI.** `circuitrf plugin run <id> … --place <ws> --replace-instance <schematic>#<instance>`; `circuitrf history`
restores it like any placement.

## Gates

1. **Nets unchanged.** A schematic with a 2-port and a 3-port S-parameter instance (one with a floating reference),
   replaced: every pin on the same net before and after, by extraction.
2. **Undo.** One restore returns the schematic byte for byte.
3. **Revert** puts back an S-parameter instance whose extraction equals the original's.
4. **Stale.** Changing the file makes `check` warn; restoring it clears the warning.
5. **Refused**: a mismatched port count writes nothing.
6. UiSnapshot of the swapped schematic, looked at: the symbol sits where the old one did and no wire moved.

## Not here

The plugin (S2L-4); the conversion options (S2L-4).
