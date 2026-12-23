# Fixed pictures

The pictures in this folder are **fixed**: DocGen links to them and never draws, writes or deletes them, and they do not
change when the example workspaces change. Every other figure under `assets/` is generated. It is also the only folder that
may hold raster images (`DocsFactoryTests.NoDocumentationImageIsABitmap` exempts it alone); today every picture in it is SVG.

Each in the table below is a field plot drawn as the 3D view's *Copy as Vector* draws it, in **32 color bands**: 0.4–1.3 MB each, against 2–3 MB at
64 and no smoother to the eye. DocGen does not run them, because each needs a thermal solve first (Gmsh). To re-make one:

1. Copy the example somewhere writable and run its setup: `circuitrf em <view>.c3d --setup <setup>`.
2. In the copy's `.c3d`, set `Hidden` on every field plot but the wanted one: the snapshot draws those that show.
3. From the example's folder, with `tools/UiSnapshot`:
   `UiSnapshot --c3d <view>.c3d -o gpu.png --vector <file>.svg --bands 32 --fit --ortho --size 1600x1000` and the options below.

| File | What it is | Example, setup and field plot | Options |
|---|---|---|---|
| `eight-fingers-temperature-top.svg` | *Eight Fingers* from above, a cut 1 µm under the surface, the eight fingers in the middle | `Thermal Channel vs Surface`, `Eight Fingers/3d/Eight Fingers.c3d`, `Array`: "Top — 1 µm under the surface" | `--yaw -90 --pitch 90 --target 0,-0.25,0 --distance 0.56 --hide substrate+carrier --dark` |
| `eight-fingers-temperature-section.svg` | the same run cut across the fingers at y = 1 µm | "Across the fingers — y = 1 µm" | `--yaw -90 --pitch 0 --target 0,0,0.265 --distance 0.45 --dark` |
| `output-wires-dc-along-wire.svg` | *Thermal Output Wires* at 14 A DC, a cut along wire 4 | `Thermal Output Wires`, `Output/3d/Output.c3d`, `DcSweep`: "DC 14 A — along wire 4" | `--yaw -90 --pitch 0 --target 0.0865,0,0.235 --distance 0.863 --only wire/Out/4` |
| `output-wires-dc-across.svg` | the same run, the six wires end-on over a cut across them | "DC 14 A — across the six wires" | `--yaw 0 --pitch 0 --target 0,0,0.235 --distance 0.80 --only wire/Out` |
| `output-wires-rf-across.svg` | the same view at 8 A peak, 2 GHz: the edge wires hottest | `RfHarmonics`: "RF 8 A peak — across the six wires" | as above |
| `output-wires-rf-plan.svg` | the same run from above, the wires at full length | `RfHarmonics`: "RF 8 A peak — plan through the loops", with its `Offset` set to 160000 and its `Name` to "RF 8 A peak — plan above the pads" | `--yaw -90 --pitch 90 --target 0.0865,0,0 --distance 1.29 --only wire/Out` |

The plan is cut lower than the example's own plot, which crosses the loops and so shows only the top of each wire.

## AN-06's pictures

The `an06-*.svg` pictures belong to [AN-06](../../app-notes/an06-em-of-spirals-and-mim-capacitors.html): a generic spiral and capacitor
drawn on the shipped `mmic-GaAs_2LM_100um` technology. Only `an06-edge-cells-q.svg` has solves behind it: the square spiral of
`an06-edge-cells-mesh.svg`, four ways, 1 to 13 GHz. The two layouts are `circuitrf render <cell>.clay -o
x.svg --outline-text` with callouts added; the 3D ones are the 3D view's vector picture of the same cells, every layer shown, the dielectrics
translucent; `an06-port-types.svg` is drawn by hand. The `an06-mesh*.svg` pairs are real meshes of
the same two cells, made by **Mesh** with the settings in each caption. The solid ground plane, its label and the corner labels are added.

## The de-embedding arrow

`em-setup-deembed-arrow.svg` is two vector pictures from the `Port Types` example side by side: `Waveguide/3d/Waveguide.c3d`, and
`Microstrip/3d/Microstrip.c3d` with both ports' `Kind` set to `Wall`. Each has `"DeembedUm": 5000` on port 1 and is drawn by
`UiSnapshot --c3d <view>.c3d -o gpu.png --vector <file>.svg --fills --fit --size 700x520 --select port/1`.
