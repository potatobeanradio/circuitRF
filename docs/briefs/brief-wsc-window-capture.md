# WSC — Copy Window: any circuitRF window to the clipboard as SVG or PDF, with one shortcut

**Status (2026-12-13): built, not committed.** `src/Ui/Capture/`: Edit ▸ Copy Window and its shortcut in
every window, the three Settings ▸ General ▸ Window Capture choices, SVG or PDF with text or outlines, a PNG fallback
last, and 3D views as a picture or lines. Gate: `tests/Ui.Tests/Capture/WindowCaptureTests.cs` (16 tests), plus
`tools/UiSnapshot --window-capture` for the live path, which needs a display. Where the build departs from the text
below, and why:

- R-wsc-3: `RenderShownWindow` was not generalised. The capture records the window once into an `SKPicture`
  (`UiArtworkGenerator.Record`) and draws every format from that, so UiSnapshot's own `.svg` path is untouched rather
  than kept byte-identical by a test.
- R-wsc-3: `DocsPaintRemap` is merged for one capture (`DocsPaintRemap.Scope`), not at start-up. A permanent merge would
  pin a black brush that a later colour theme or appearance change re-tints.
- R-wsc-3: `SettleAnimations` is not called. It clears every control's `Transitions` for good, which would break the
  live window.
- R-wsc-5: the 3D picture is drawn at 2 pixels per DIP, not at `CopyScale` (4), which would put tens of megabytes of
  PNG in a clipboard SVG.
- R-wsc-4: a text-mode SVG embeds each face it uses, cut to the glyphs it draws, as an `@font-face` rule. Naming
  the fonts was not enough: a viewer without them installed substitutes a font.
- R-wsc-6: Windows offers EMF as a third format, and it is the default there. The metafile goes on the clipboard only
  when EMF is chosen, and EMF forces outlines (the Text combo is disabled while it is chosen).
- Popups open over the window (Plot Properties, an open list) are drawn into the copy; tooltips are not. On macOS
  every window, dialogs included, has Edit ▸ Copy Window in its menu bar.
- Gates 1, 6 and 7 need a live window, which `Ui.Tests` has no platform for. They are checked with UiSnapshot
  instead, and the test covers the parts that need no display.

Findings: `src/Ui/Diagnostics/RESOLVED.md`, "Copy Window".

Read:
- `src/Ui/Diagnostics/UiArtworkGenerator.cs`: `RenderShownWindow`, which already writes a window on screen as vector
  SVG through the docs figures' SVG device, post-pass and lints. Also `HeadlessCapture`, `SuppressContextualAlternates`,
  `SettleAnimations` and `Record`.
- `src/Ui/Diagnostics/WindowFrame.cs`: the docs figures' neutral title bar (`TitleBarHeight`, `DocsSurface`, `Wrap`).
- `src/Ui/Diagnostics/DocsPaintRemap.cs`: why Skia's SVG device paints a translucent pure-black brush as an opaque slab,
  and the one-bit fix.
- `src/Ui/Diagnostics/SvgPostPass.cs` and `src/Render/Renderers/SvgFontNormalizer.cs`: what is done to Skia's SVG text.
- `src/Ui/Clipboard/SchematicClipboard.cs` (`ClipboardFormats.SetVector`) and `src/Ui/Clipboard/WindowsClipboard.cs`
  (`SetClipboard`, the SVG-to-EMF route): the per-platform vector clipboard every other vector copy uses.
- `src/Ui/Views/Viewer3D/Viewer3DVectorExport.cs` (`Picture`, `CopyAsync`) and `Viewer3DPictureCopy.cs` (`Capture`):
  the 3D view's line picture and its offscreen GPU picture.
- `src/Ui/Viewer3D/Viewer3DPane.cs` (the `WriteableBitmap` the pane draws its frame into) and `Viewer3DOverlay.cs`.
- `src/Render/Renderers/Em3dDrawing.cs` (`Em3dText`): labels drawn as glyph outlines.
- `src/Ui/Theming/AppPreferences.cs` and `src/Ui/Views/Dialogs/SettingsView.axaml` (General tab).
- `tools/UiSnapshot/SnapshotSave.cs`: the only caller of `RenderShownWindow` today.

## Why

The application has no way to take a picture of its own windows for a report, a slide or a bug report other than
the operating system's screenshot, which is a bitmap. A bitmap of a dense panel or a plot blurs as soon as it is
scaled, and none of its text can be searched or edited. The user documentation already produces exactly the
picture wanted: a window drawn as vector geometry inside a neutral frame. That machinery only runs in the docs
factory and in `tools/UiSnapshot`, so the application cannot give users the same result.

Nearly every part exists. `RenderShownWindow` draws a live top-level window through Skia's SVG device without
re-hosting it. `WindowFrame` is the docs outline. The clipboard writes SVG and PDF on all three platforms, plus EMF
on Windows. What is missing is a command in the application, settings for its output, the outline drawn around a
window that cannot be re-hosted, text drawn as outlines, PDF output, and a decision on how a 3D view is drawn.

## What to build

The unit of capture is the **whole top-level window that has focus**: the workspace window, a floating dock window,
a tool window (Signal Designer, harmonicaRF, the PCell Designer and others), or a dialog. Capturing a single docked
panel is out of scope.

### R-wsc-1: the command and the shortcut

- **Copy Window** goes in the Edit menu of the workspace window, in both the native macOS menu and the
  in-window menu. It is also reachable from every other top-level window through the shortcut.
- Shortcut: **Ctrl+Alt+Shift+C**, or **Cmd+Option+Shift+C** on macOS. It does not collide with the operating
  systems' own screenshot keys (Cmd+Shift+3/4/5, Win+Shift+S, PrtSc), and it needs no fn key on a laptop.
- Register it **once, application-wide**, as a tunnelling class handler on `TopLevel` for `InputElement.KeyDownEvent`,
  not as a `KeyBinding` added to each window. A per-window binding misses windows that are created later and modal
  dialogs. The handler marks the event handled. Note that `WBondEditorView.OnKeyDown` treats any Shift+C as its own
  shortcut whatever the other modifiers are, so the capture must win by tunnelling first.
- The capture runs on the UI thread, at once, on the window as it is. Open popups (a combo box's list, a context
  menu, a tooltip) are separate top levels and are not included.
- The result is reported in the window's status line where it has one, otherwise as a transient notification:
  format, size in kB, and the 3D note from R-wsc-5 when it applies.

### R-wsc-2: Settings

A **Window Capture** group on Settings ▸ General, stored in `AppPreferences`:

| Setting | Choices | Default |
|---|---|---|
| Format | SVG · PDF | SVG |
| Text | Text · Outlines | Text |
| 3D views | Picture · Lines | Picture |

The group also shows the shortcut as read-only text, so the setting and the key that uses it can be found in one
place. No dialog opens when the shortcut is pressed.

### R-wsc-3: the drawing and the outline

- Generalise `RenderShownWindow` into a method that draws a shown `TopLevel` into **any** `SKCanvas`, with the
  frame as an option. Then SVG (`SKSvgCanvas`) and PDF (`SKDocument.CreatePdf`) share one drawing path, and the
  existing SVG-file overload becomes a thin caller of it. `UiSnapshot`'s output must stay byte-identical.
- **The outline.** `WindowFrame.Wrap` re-hosts content in a new tree, which a live window cannot be. Add a
  `WindowFrame.Draw(SKCanvas, width, title, variant)` that paints the same bar, title and three dots straight onto
  the canvas, using the same `TitleBarHeight`, `DocsSurface` colours and font. Translate the window's own drawing
  down by `TitleBarHeight`. The title is the window's `Title`. A docs figure framed by `Wrap` and a capture framed by
  `Draw` must look the same. Render one of each with UiSnapshot and compare them by eye.
- The colour variant is the application's current one, not a forced light theme.
- **Painting fixes.** Merge `DocsPaintRemap.Build(app)` into the application's resources at start-up, permanently.
  It moves pure black by one bit in each channel, which cannot be seen. Merging it only for the capture would
  restyle every control twice per capture and flicker. Update its summary, which says it is the docs factory's.
- **Rasterising caches.** `HeadlessCapture` makes a control that caches its drawing as a bitmap (the harmonicaRF
  Smith planes and others) draw geometry instead. It also hides measured times. Add a scoped `using` (for example
  `UiArtworkGenerator.CaptureScope()`) that sets it for one synchronous capture and always restores it. Rewrite the
  property's summary, which says the application must never set it, to state the one exception.
- Keep `SuppressContextualAlternates` and `SettleAnimations` on the capture path. The first prevents hyphens beside
  capitals from being dropped (see its comment). The second, without the docs factory's `AdvanceFrames`, simply
  waits, which is acceptable for one capture. If it adds a visible delay to the shortcut, report the time rather
  than removing the step.
- Keep the SVG post-pass and lints. A lint finding is reported in the status line, not thrown: a live window may
  legitimately show a measured time.

### R-wsc-4: text or outlines, in SVG and PDF

- **Text (default).** SVG keeps `<text>` with the family normalised by `SvgFontNormalizer`, so it is editable and
  searchable. It names the application's own fonts, so a machine without them substitutes a font. Say this in the
  Text setting's tooltip. PDF embeds subsets of the fonts, so it looks identical everywhere and stays searchable.
- **Outlines.** Every glyph becomes a filled path and no font is referenced. Spike this first and report the route
  before building it. The candidate routes:
  - **SVG.** A post-pass that replaces each `<text>` element with one path per glyph. Skia's SVG device writes each
    glyph's x position, so the path comes from `SKFont.GetGlyphPath` with the same typeface (`SkiaFonts`), size and
    weight, at the written positions. `Em3dText` already does the drawing half.
  - **PDF.** Skia's PDF device has no flag for outlines and SkiaSharp cannot intercept `DrawTextBlob`. Two routes:
    draw the outline SVG into the PDF through an SVG reader (a managed dependency, MIT licensed, which is allowed
    without asking), or substitute the glyph-run drawing inside Avalonia's Skia drawing context during the capture.
    **If neither is cheap, stop and report.** PDF + Outlines could then ship later than the other three
    combinations.
- Gate: an SVG captured with Outlines contains no `<text>` and no `font-family`. A PDF captured with Outlines
  contains no font objects. Rasterise each pair (Text and Outlines) of one window and compare them: the difference
  must be invisible at 1:1.

### R-wsc-5: 3D views

A 3D pane draws its frame as a `WriteableBitmap`, so the rest of a `.c3d` window (object tree, properties, toolbar,
and the 3D overlay, which is an ordinary control) is vector whatever the setting. The setting decides only the pane
itself.

- **Picture (default).** This is exactly what is on screen: shading, transparency, clip-plane field plots and mesh.
  Do not embed the screen-resolution frame. During the capture, draw the pane from `Viewer3DPictureCopy.Capture` at
  `Viewer3DViewModel.CopyScale` (offscreen GPU), sized to the pane's bounds, so it stays sharp when the pasted picture
  is enlarged. Embed it as PNG.
- **Lines.** During the capture, the pane draws `Viewer3DVectorExport.Picture(vm, paneW, paneH)` into its own bounds
  in place of the bitmap. That is silhouettes and sharp edges with hidden edges removed, framed as the view is
  framed. Turn the picture's own `AxisIndicator` and `ScaleBar` chrome off, because the overlay already draws both
  and keeping them would draw them twice. Labels follow the Text setting.
- **Lines cannot show a field plot or the mesh** (`Em3dDrawingExport.Picture` has neither). When a pane shows either
  and Lines is chosen, the report line says what was left out and names the setting. It must not be dropped
  silently.
- The same applies to every place a 3D pane appears: the `.c3d` editor and the read-only 3D view of an EM setup.

### R-wsc-6: the clipboard

- **SVG.** On macOS write `public.svg-image`, and on Linux `image/svg+xml`, through `ClipboardFormats.SetVector`. On
  Windows go through `WindowsClipboard.SetClipboard` with the SVG, so the existing SVG-to-EMF route also gives office applications
  a CF_ENHMETAFILE.
- **PDF.** On macOS write `com.adobe.pdf`. On Windows and Linux write the PDF format `SetVector` already writes, and
  on Windows also the EMF, built from an SVG drawn for that purpose. Windows applications rarely read PDF from the
  clipboard, and pasting is what the shortcut is for.
- **A bitmap goes last, as a fallback.** A PNG of the same framed picture (rasterised from the drawing at 2x) is
  written after every vector format, so an application that reads no vector type still pastes something. It is the
  lowest-priority entry in every platform's list: after the EMF, PDF and SVG on Windows, and after the vector types
  in the `DataTransferItem` elsewhere.
- Size the picture at its DIPs as points (1 DIP = 1 pt), the same size the window appears on screen. Unlike the 3D
  copy, do not cap it at 720 pt: a window is captured at its own size, and the destination scales it.

### R-wsc-7: documentation

Add a short section on a user-docs page that fits it (the page that covers copy and the clipboard, or General
Settings): the command, the shortcut, the three settings, and the 3D note. Regenerate only the page that was edited.

## Gates

Write one test per claim and run only those test classes, never the full suite or all of `Ui.Tests`.

1. **The window, framed.** In a headless window, a capture yields an SVG that has drawing elements and a title bar
   carrying the window's title, and whose height is the window's height plus `TitleBarHeight`.
2. **One drawing path.** `UiSnapshot`'s `.svg` output for an existing scene is unchanged, byte for byte.
3. **Format.** The PDF setting yields a valid PDF (`%PDF-` header, one page, page size equal to the framed
   window's size in points).
4. **Outlines.** The gate in R-wsc-4.
5. **Scoped capture flag.** `HeadlessCapture` is false after a capture, including when the capture throws.
6. **3D.** In a `.c3d` window with a field plot shown, the Picture setting yields an embedded image in the pane's
   rectangle, and the Lines setting yields paths in that rectangle, no image, and a report naming the omitted field
   plot.
7. **Shortcut.** The gesture raised on a dialog and on a floating window both reach the capture.

Visual check with UiSnapshot: the workspace window with a schematic open, a dialog, and a `.c3d` window in both 3D
modes, in both colour variants. Look at each picture. Then paste into one drawing application and one office
application on each platform. Windows is the ARM64 VM, x64 build included.

## Out of scope

- Capturing a single docked panel or a screen region.
- A bitmap-only setting. The bitmap is always the fallback and never the chosen format.
- A shortcut the user can change. The gesture is fixed in this brief, and a shortcut-editing feature would cover it
  later.
- Saving to a file. Copy is the whole feature. Export can follow if it is asked for.
