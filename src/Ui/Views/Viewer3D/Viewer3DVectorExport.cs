using System.Text;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using CircuitRF.Design.PictureData;
using CircuitRF.Engine.Em3d;
using CircuitRF.Render;
using CircuitRF.Render.Scene3D;
using CircuitRF.Render.Scene3D.Edit;
using CircuitRF.Render.Scene3D.Fields;
using CircuitRF.Ui.Clipboard;
using CircuitRF.Ui.Messages;
using CircuitRF.Ui.ThreeD;
using CircuitRF.Ui.Viewer3D;
using SkiaSharp;

namespace CircuitRF.Ui.Views.Viewer3D;

/// <summary>
/// 3D vector copy and drawing export (2026-09-27) — the 3D view's picture in VECTOR form, three ways: Copy as Vector (the
/// current view to the clipboard), Export as Vector… (the same picture to an SVG or PDF) and Export Drawing… (several views
/// and sections on a sheet). Shared by the .c3d editor and a setup's read-only 3D view, and by File ▸ Export ▸ Drawing….
///
/// <para><b>What the picture is.</b> Not the GPU's pixels: the problem the pane draws (<see cref="Scene3DModel.Problem"/>)
/// as an OUTLINE along the camera's direction (Em3dSectionScene.Outline), hidden edges removed — what a shaded view shows,
/// in lines. A perspective camera's picture is in perspective, from the camera's own eye, at the scale the view has at its
/// orbit centre; an orthographic camera's is orthographic. What the view hides is left out.</para>
///
/// <para><b>The clipboard is the one every other vector copy here writes</b> (WBondClipboardWriter's recipe): on Windows one
/// P/Invoke session with CF_ENHMETAFILE first, built from the SVG by WindowsClipboard's proven SVG-to-EMF route; elsewhere one
/// DataTransfer carrying the native PDF and SVG types and a PNG. Labels are outlines, so the EMF's and the SVG's text cannot
/// come out in a substitute font.</para>
/// </summary>
public static class Viewer3DVectorExport
{
    public const string CopyHeader = "Copy as Vector";
    public const string ExportHeader = "Export as Vector…";
    public const string DrawingHeader = "Export Drawing…";

    /// <summary>The problem the pane draws, or why there is none.</summary>
    internal static (Em3dProblem? Problem, string? Why) ProblemOf(Viewer3DViewModel vm)
        => vm.Scene.Problem is { } p && p.Solids.Count + p.Sheets.Count > 0
            ? (p, null) : (null, "the 3D view has nothing drawn yet.");

    /// <summary>The names of what the view does not show: hidden objects, and a pushed-in view's context. A name any shown
    /// object also carries is kept.</summary>
    internal static IReadOnlySet<string> HiddenNames(Viewer3DViewModel vm)
    {
        var hidden = new HashSet<string>(StringComparer.Ordinal);
        var shown = new HashSet<string>(StringComparer.Ordinal);
        var visible = vm.View.Visible;
        bool realistic = vm.View.DrawsRealistic;
        foreach (var o in vm.Scene.Objects)
        {
            // the realistic look's Show rows (air box, ports, images, boundaries) hide what the view then does not draw
            bool on = o.Id >= 1 && o.Id <= visible.Length && visible[o.Id - 1]
                      && !(realistic && CircuitRF.Render.Scene3D.Scene3DFramePlan.ChromeOfObject(vm.Scene, o) is { } chrome
                           && !vm.View.Look.Shows(chrome));
            (o.Context || !on ? hidden : shown).Add(o.Name);
        }
        hidden.ExceptWith(shown);
        return hidden;
    }

    /// <summary>What a copy or an export of <paramref name="vm"/> says of itself in its data block. Read on the UI thread.</summary>
    internal static ThreeDPictureScene? DataOf(Viewer3DViewModel vm)
        => ProblemOf(vm).Problem is { } p ? new(p, HiddenNames(vm), vm.MeasureDbuPerMicron, vm.MeasureUnit) : null;

    /// <summary>A picture's data, or null when the setting is off. Copy Window draws the same picture and never asks for it.</summary>
    internal static Func<Em3dVectorPicture, PictureDataBlock>? DataFor(Viewer3DViewModel vm, PictureMetadata? metadata)
    {
        if (metadata is null || DataOf(vm) is not { } scene) return null;
        var clip = Section(vm);
        return picture => ThreeDPictureData.Build(scene, [Em3dPictureData.ViewOf(picture, clip)], metadata.Stackup, metadata.LimitBytes);
    }

    /// <summary><paramref name="bytes"/>, an SVG or PDF, with <paramref name="block"/> in it.</summary>
    private static byte[] With(byte[] bytes, bool pdf, PictureDataBlock? block)
        => block is null ? bytes
           : pdf ? PictureDataCarrier.AddToPdf(bytes, block.Json)
           : Encoding.UTF8.GetBytes(PictureDataCarrier.AddToSvg(Encoding.UTF8.GetString(bytes), block.Json));

    /// <summary>What an export adds to its line when its data was over the limit.</summary>
    private static string LeftOut(PictureDataBlock? block)
        => block is { Omitted: true } ? $" Its metadata is over {PictureDataBlock.FileLimitBytes / 1_000_000} MB and was left out." : "";

    /// <summary>Each object's colour as the view draws it.</summary>
    internal static IReadOnlyDictionary<string, SKColor> Colours(Scene3DModel scene)
    {
        var map = new Dictionary<string, SKColor>(StringComparer.Ordinal);
        foreach (var o in scene.Objects)
            map.TryAdd(o.Name, new SKColor((byte)(o.Rgba & 0xFF), (byte)((o.Rgba >> 8) & 0xFF), (byte)((o.Rgba >> 16) & 0xFF)));
        return map;
    }

    /// <summary>brief-em3d-92 — each object's transparency as the view draws it, for the vector export to paint and to leave
    /// out of the occluders.</summary>
    internal static IReadOnlyDictionary<string, Scene3DTransparency> Transparencies(Scene3DModel scene)
    {
        var map = new Dictionary<string, Scene3DTransparency>(StringComparer.Ordinal);
        foreach (var o in scene.Objects)
            if (o.Transparency is { } t) map.TryAdd(o.Name, t);
        return map;
    }

    /// <summary>The camera as a projection: its direction, and for a perspective camera its eye — so the picture has the
    /// view's own foreshortening, not an orthographic view along the same direction.</summary>
    internal static Em3dProjection CameraProjection(Viewer3DViewModel vm)
    {
        var c = vm.View.Camera;
        var (b, r, u) = (c.Back, c.Right, c.Up);
        var projection = Em3dProjection.FromVectors(new Point3(b.X, b.Y, b.Z), new Point3(r.X, r.Y, r.Z), new Point3(u.X, u.Y, u.Z), "View");
        if (c.Projection != Projection3D.Perspective || !(c.Distance > 0)) return projection;
        var (x, y, z) = vm.Scene.ToWorld(c.Eye);
        return projection.WithEye(new Point3(x, y, z), c.Distance);
    }

    /// <summary>
    /// 3D editor bugs round 6 — what the camera sees, in the picture plane: the window about its target, as tall as the
    /// orthographic projection's (Camera3D.ProjectionMatrix) and as wide as the pane's aspect makes it. For a perspective
    /// camera it is the window at the orbit centre — the plane the scale bar is measured in.
    /// </summary>
    internal static Em3dPictureWindow Window(Viewer3DViewModel vm, double aspect)
    {
        var c = vm.View.Camera;
        var (x, y, z) = vm.Scene.ToWorld(c.Target);
        double half = c.Distance * Math.Tan((c.FovY > 0 && c.FovY < MathF.PI ? c.FovY : Camera3D.DefaultFovY) * 0.5);
        return new Em3dPictureWindow(CameraProjection(vm).Project(new Point3(x, y, z)), half * aspect, half);
    }

    /// <summary>brief-em3d-144 R-em3d144-8 — the plane the view cuts its solids on (View.Clip: the toolbar's, or the mesh plane's while
    /// it shows), in world metres; null when nothing is cut.</summary>
    internal static Em3dSectionPlane? Section(Viewer3DViewModel vm)
    {
        var clip = vm.View.Clip;
        if (!clip.Enabled) return null;
        var e = clip.Equation;
        var (ox, oy, oz) = vm.Scene.Origin;
        return new Em3dSectionPlane(new Point3(e.X, e.Y, e.Z), e.W - (e.X * ox + e.Y * oy + e.Z * oz));
    }

    /// <summary>The page's longer side, in points (≈10 in, the size a pasted picture lands at).</summary>
    private const float MaxSide = 720f;

    /// <summary>How a picture of the view is drawn besides its lines: the objects filled ("Filled lines"), the field plots' number of
    /// colour bands, and the drawing plane's grid (Copy Window only: Copy as Vector and Export as Vector never draw it).
    /// <see cref="Edges"/> is Em3dDrawingStyle.Edges: null each object's edges in its own colour, true in the view's Show Edges ink,
    /// false none.</summary>
    internal readonly record struct VectorLook(bool Fills, int Bands, bool Grid, bool? Edges = null)
    {
        public static VectorLook Plain => new(false, Em3dFieldBands.Count, false);

        /// <summary>The look Settings ▸ General ▸ Copy Window & Copy as Vector gives Copy as Vector and Export as Vector: plain lines when 3D views
        /// are Lines and filled otherwise, with its number of bands, and no grid. They are vector whatever 3D views says: Bitmap is
        /// Copy Window's choice, and gives them the default, Filled Lines.</summary>
        public static VectorLook ForCopy(CircuitRF.Ui.Capture.WindowCaptureSettings s) => Of(s, grid: false);

        /// <summary>Filled unless 3D views are Lines (Bitmap takes the default); Filled Lines follows Show Edges (Settings ▸ General ▸
        /// 3D View): its edges in the view's ink, or none. Lines are the drawing itself and keep each object's own colour.</summary>
        public static VectorLook Of(CircuitRF.Ui.Capture.WindowCaptureSettings s, bool grid)
        {
            bool fills = s.ThreeD != CircuitRF.Ui.Capture.WindowCapture3D.Lines;
            return new(fills, s.FieldBands, grid, fills ? CircuitRF.Ui.Viewer3D.Edges3DPreference.Show : null);
        }
    }

    /// <summary>The current view — what the pane (<paramref name="paneW"/> × <paramref name="paneH"/> DIPs) shows, at its
    /// zoom, with the axis indicator and the scale bar as the toolbar has them — as a vector picture, or null with
    /// <paramref name="why"/>. On the UI thread, start to finish; <see cref="Prepare"/> does the drawing elsewhere.</summary>
    public static Em3dVectorPicture? Picture(Viewer3DViewModel vm, double paneW, double paneH, out string? why)
        => Prepare(vm, paneW, paneH, VectorLook.Plain, out why)?.Invoke(CancellationToken.None);

    /// <summary>
    /// What <see cref="Picture"/> draws, read from the view on the UI thread, and returned as the drawing itself to run on any thread:
    /// hidden lines, fills, field bands and grid are the slow part on a large model, and the window stays live meanwhile. Null with
    /// <paramref name="why"/> when there is nothing to draw. The token stops the drawing (OperationCanceledException).
    /// </summary>
    internal static Func<CancellationToken, Em3dVectorPicture>? Prepare(Viewer3DViewModel vm, double paneW, double paneH, VectorLook look,
                                                                       out string? why)
    {
        var (problem, refusal) = ProblemOf(vm);
        why = refusal;
        if (problem is null) return null;
        var theme = ThemeService.Active;
        paneW = Math.Max(1, paneW); paneH = Math.Max(1, paneH);
        var window = Window(vm, paneW / paneH);
        double metresPerDip = 2 * window.HalfHeight / paneH;
        double bar = Viewer3DOverlay.ScaleBarLength(Viewer3DOverlay.ScaleBarTarget * metresPerDip, vm.MeasureUnit, vm.MeasureDbuPerMicron);
        var chrome = new Em3dPictureChrome
        {
            PagePerDip = MaxSide / Math.Max(paneW, paneH),
            AxisIndicator = vm.ShowAxisIndicator,
            ScaleBar = vm.ShowScaleLegend && bar > 0 ? (bar, vm.FormatLength(bar)) : null,
        };
        // brief-em3d-144 — the surface plots at the phase on screen, and their colour bars when one is drawn
        var fields = vm.VectorFields();
        var projection = CameraProjection(vm);
        var colours = Colours(vm.Scene);
        var hidden = HiddenNames(vm);
        var transparency = Transparencies(vm.Scene);
        var vias = vm.Scene.Objects.Where(o => o.Kind == Scene3DKind.Via).Select(o => o.Name).ToHashSet();
        var images = vm.Scene.PlacedImages;
        var faceImages = vm.Scene.PlacedFaceImages;
        var marks = vm.EditHost?.PictureMarks();
        var deembedArrows = vm.EditHost?.DeembedArrows() ?? [];
        var mesh = vm.ShowMesh && vm.MeshOverlay.Lines.Length + vm.SectionOverlay.Lines.Length > 0
            ? new Em3dPictureMesh(vm.MeshOverlay.Lines, vm.Scene.Origin) { Section = vm.SectionOverlay.Lines }
            : null;
        var section = Section(vm);
        var grid = look.Grid ? GridOf(vm, paneH) : null;
        List<FieldPictureLegend>? legends = vm.FieldLegendVisible
            ? [.. vm.FieldLegendGroups.Select(g => new FieldPictureLegend(g.Lines, g.Map, g.Scale))]
            : null;
        return ct =>
        {
            var picture = Em3dDrawingExport.Picture(problem, projection, colours, theme, hidden, maxSide: MaxSide,
                                                    window: window, chrome: chrome, transparency: transparency, images: images,
                                                    faceImages: faceImages, marks: marks, fields: fields, mesh: mesh, section: section,
                                                    bands: look.Bands, fills: look.Fills, grid: grid, edges: look.Edges, vias: vias,
                                                    deembedArrows: deembedArrows, ct: ct);
            if (picture.Scene.Fields.Count > 0 && legends is not null) picture = picture with { Chrome = chrome with { Legends = legends } };
            return picture;
        };
    }

    /// <summary>
    /// The view's drawing grid in world terms, as its frame draws it (PlaneGrid.Fill): the plane, the spacing chosen for a
    /// <paramref name="paneH"/>-pixel view, the line and axis colours at their alphas. Null when the view shows no grid.
    /// </summary>
    internal static Em3dPictureGrid? GridOf(Viewer3DViewModel vm, double paneH)
    {
        // as the frame draws it: the realistic view's Look can hide a grid the toolbar shows
        if (vm.View.DrawnGrid is not { } g) return null;
        var spacing = PlaneGrid.SpacingFor(vm.Scene, vm.View.Camera, g, (float)Math.Max(1, paneH));
        if (spacing.MinorDbu <= 0) return null;
        var (ua, va) = DrawingPlane.AxesOf(g.Plane.Plane);
        static Point3 P(System.Numerics.Vector3 x) => new(x.X, x.Y, x.Z);
        double mPerDbu = CircuitRF.Design.ThreeD.C3dLowering.Metres(1, g.DbuPerMicron);
        SKColor line = g.Dark ? new SKColor(219, 224, 235) : new SKColor(46, 51, 61);
        SKColor[] axis = [new(220, 60, 60), new(60, 170, 70), new(60, 110, 230)];
        return new Em3dPictureGrid(
            P(DrawingPlane.UnitNormal(ua)), P(DrawingPlane.UnitNormal(va)),
            P(DrawingPlane.UnitNormal(g.Plane.Normal)), g.Plane.OffsetDbu * mPerDbu,
            spacing.MinorDbu * mPerDbu, spacing.MajorEvery, spacing.MinorPixels,
            line, g.Dark ? 0.2f : 0.5f, axis[(int)ua], axis[(int)va], g.Dark ? 0.6f : 0.85f)
        {
            // Window's half height over the pane's: the picture's length per view pixel
            PixelUv = 2 * Window(vm, 1).HalfHeight / Math.Max(1, paneH),
        };
    }

    public static MenuItem CopyItem(Control pane, Func<Viewer3DViewModel?> vm, Action<string> report)
    {
        var item = new MenuItem { Header = CopyHeader };
        ToolTip.SetTip(item, "The view as lines — silhouettes and sharp edges, hidden edges removed — with its field plots as colour bands and the mesh when it shows, cut on the clip plane and framed as the view is, for a document or a slide. On Windows it pastes as a metafile.");
        item.Click += async (_, _) => { if (vm() is { } v) await CopyAsync(pane, v, report); };
        return item;
    }

    /// <summary>Copy as Vector. The picture is drawn off the UI thread; past WindowCapture.ProgressAppearsAfter a progress row in the
    /// Messages panel shows it, and its right-click menu cancels it.</summary>
    public static async Task CopyAsync(Control pane, Viewer3DViewModel vm, Action<string> report)
    {
        Em3dVectorPicture? picture = null;
        string? svg = null; byte[]? pdf = null; Bitmap? bitmap = null; string? why = null;
        var draw = Prepare(vm, pane.Bounds.Width, pane.Bounds.Height, VectorLook.ForCopy(CircuitRF.Ui.Capture.WindowCaptureSettings.Current()), out why);
        var metadata = PictureMetadata.ForCopy();
        var data = DataFor(vm, metadata);
        using var work = new Work(pane, "Copying the view as vector", "copying the view", report);
        try
        {
            if (draw is not null)
            {
                var ct = work.Token;
                (picture, svg, pdf, bitmap) = await Task.Run(() =>
                {
                    var p = draw(ct);
                    string s = p.Svg();
                    ct.ThrowIfCancellationRequested();
                    byte[] d = p.Pdf();
                    if (data is not null) (s, d) = (metadata!.AddTo(s, _ => data(p)), metadata.AddTo(d, _ => data(p)));
                    using var ms = new MemoryStream(p.Png(2f));
                    return (p, s, d, new Bitmap(ms));
                }, ct);
            }
        }
        catch (OperationCanceledException)
        {
            work.Say(MessageLevel.Info, "Copy as Vector was cancelled: nothing was copied.");
            return;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException or OutOfMemoryException)
        {
            why = ex.Message;
        }
        if (picture is null || svg is null)
        {
            work.Say(MessageLevel.Warning, "The view could not be copied as vector: " + why);
            return;
        }

        if (OperatingSystem.IsWindows())
        {
            const float maxSide = 720f;   // ≈10 in at 72 pt/in, the size WBondClipboardWriter pastes at
            float scale = MathF.Min(1f, maxSide / MathF.Max(picture.Width, picture.Height));
            IntPtr hwnd = TopLevel.GetTopLevel(pane)?.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            WindowsClipboard.SetClipboard(hwnd, pdf, svg, null, bitmap, picture.Width * scale, picture.Height * scale);
        }
        else
        {
            if (TopLevel.GetTopLevel(pane)?.Clipboard is not { } clipboard)
            {
                work.Say(MessageLevel.Warning, "The view could not be copied: this window has no clipboard.");
                return;
            }
            var item = new DataTransferItem();
            ClipboardFormats.SetVector(item, pdf, svg);
            if (bitmap is not null) item.Set(DataFormat.Bitmap, bitmap);
            var transfer = new DataTransfer();
            transfer.Add(item);
            await clipboard.SetDataAsync(transfer);
        }
        int plots = picture.Scene.Fields.Count;
        string said = $"Copied the view as vector ({picture.Scene.Lines.Count:N0} lines, " +
                      (picture.Scene.Fills.Count > 0 ? "filled, " : "") +
                      (plots > 0 ? $"{plots} field plot{(plots == 1 ? "" : "s")}, " : "") +
                      (vm.View.Camera.Projection == Projection3D.Perspective ? "perspective" : "orthographic") + ", hidden edges removed)." +
                      (picture.Note is { } note ? " " + note : "");
        work.Say(MessageLevel.Success, said);
    }

    /// <summary>
    /// A vector copy or export at work: its cancellation, and a progress row in the Messages panel of the pane's workspace that appears
    /// only if the work is still running after WindowCapture.ProgressAppearsAfter — most finish well within it — and is cancelled from
    /// its right-click menu. <see cref="Finish"/> settles the row if it appeared; the caller reports the outcome as it always has.
    /// </summary>
    /// <summary>The Messages panel of <paramref name="pane"/>'s workspace, or null.</summary>
    private static IMessageSink? SinkOf(Control pane)
        => TopLevel.GetTopLevel(pane) is { } top ? WorkspaceLocator.For(top)?.Messages : null;

    /// <summary>A line about a vector copy or export: in the Messages panel, not on the view (it is drawn over the model there);
    /// on <paramref name="report"/> only when there is no Messages panel.</summary>
    private static void Say(Control pane, Action<string> report, MessageLevel level, string text)
    {
        if (SinkOf(pane) is { } sink) sink.Post(level, text);
        else report(text);
    }

    private sealed class Work : IDisposable
    {
        private readonly CancellationTokenSource _cts = new();
        private readonly RunCancellation _cancellation;
        private readonly CircuitRF.Ui.Messages.DeferredProgressRow? _row;
        private readonly IMessageSink? _sink;
        private readonly Action<string> _report;

        public Work(Control pane, string title, string what, Action<string> report)
        {
            _cancellation = new RunCancellation(what, _cts.Cancel);
            _sink = SinkOf(pane);
            _report = report;
            _row = _sink is null ? null
                : new CircuitRF.Ui.Messages.DeferredProgressRow(_sink, title, CircuitRF.Ui.Capture.WindowCapture.ProgressAppearsAfter, _cancellation);
            _row?.Report(title, indeterminate: true);
        }

        public CancellationToken Token => _cts.Token;

        /// <summary>The outcome, once, in the Messages panel: the row says it when it appeared, else a line of its own. Only with no
        /// Messages panel does it go to <c>report</c> (the 3D view's status line).</summary>
        public void Say(MessageLevel level, string outcome)
        {
            _cancellation.Finish();
            if (_row?.Finish(level, outcome) == true) return;
            if (_sink is not null) _sink.Post(level, outcome);
            else _report(outcome);
        }

        public void Dispose()
        {
            _cancellation.Finish();
            _row?.Finish(MessageLevel.Info, "Finished.");   // a path that settled nothing; every path here settles it first
            _cts.Dispose();
        }
    }

    public static MenuItem ExportItem(Func<Window?> owner, Control pane, Func<Viewer3DViewModel?> vm, Func<string> documentPath, Action<string> report)
    {
        var item = new MenuItem { Header = ExportHeader };
        ToolTip.SetTip(item, "The view as lines, with its field plots as colour bands and the mesh when it shows, to an SVG or PDF file.");
        item.Click += async (_, _) => { if (owner() is { } w && vm() is { } v) await ExportAsync(w, pane, v, documentPath(), report); };
        return item;
    }

    /// <summary>Export as Vector….</summary>
    public static async Task ExportAsync(Window owner, Control pane, Viewer3DViewModel vm, string documentPath, Action<string> report)
    {
        var draw = Prepare(vm, pane.Bounds.Width, pane.Bounds.Height, VectorLook.ForCopy(CircuitRF.Ui.Capture.WindowCaptureSettings.Current()),
                           out string? why);
        if (draw is null) { Say(pane, report, MessageLevel.Warning, "The view could not be exported: " + why); return; }
        var file = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export as Vector",
            // NO extension on the suggested name: the storage provider appends DefaultExtension itself (SuggestedFileNameGateTests).
            SuggestedFileName = Path.GetFileNameWithoutExtension(documentPath) + "-view",
            DefaultExtension = "svg",
            ShowOverwritePrompt = true,
            FileTypeChoices =
            [
                new FilePickerFileType("SVG") { Patterns = ["*.svg"] },
                new FilePickerFileType("PDF") { Patterns = ["*.pdf"] },
            ],
        });
        if (file?.TryGetLocalPath() is not { } target) return;
        bool pdf = string.Equals(Path.GetExtension(target), ".pdf", StringComparison.OrdinalIgnoreCase);
        var data = DataFor(vm, PictureMetadata.ForFile());
        using var work = new Work(pane, "Exporting the view as vector", "exporting the view", report);
        Em3dVectorPicture picture;
        PictureDataBlock? block;
        byte[] bytes;
        try
        {
            var ct = work.Token;
            (picture, block, bytes) = await Task.Run(() =>
            {
                var p = draw(ct);
                var b = data?.Invoke(p);
                return (p, b, With(pdf ? p.Pdf() : Encoding.UTF8.GetBytes(p.Svg()), pdf, b));
            }, ct);
            await File.WriteAllBytesAsync(target, bytes, ct);
        }
        catch (OperationCanceledException)
        {
            work.Say(MessageLevel.Info, "Export as Vector was cancelled: nothing was written.");
            return;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException or OutOfMemoryException)
        {
            work.Say(MessageLevel.Warning, "The view could not be exported: " + ex.Message);
            return;
        }
        string said = $"Exported the view as {Path.GetFileName(target)}." + (picture.Note is { } note ? " " + note : "") + LeftOut(block);
        work.Say(block is { Omitted: true } ? MessageLevel.Warning : MessageLevel.Success, said);
    }

    public static MenuItem DrawingItem(Func<Window?> owner, Func<Viewer3DViewModel?> vm, Func<string> documentPath, Action<string> report)
    {
        var item = new MenuItem { Header = DrawingHeader };
        ToolTip.SetTip(item, "A drawing sheet: isometric, top, front … views and sections at one scale, as SVG or PDF.");
        item.Click += async (_, _) => { if (owner() is { } w && vm() is { } v) await ExportDrawingAsync(w, v, documentPath(), report); };
        return item;
    }

    /// <summary>Export Drawing…: the dialog, where to write it, then the sheet. <paramref name="report"/> hears what was
    /// written, or why nothing was.</summary>
    public static async Task ExportDrawingAsync(Window owner, Viewer3DViewModel vm, string documentPath, Action<string> report)
    {
        var (problem, why) = ProblemOf(vm);
        if (problem is null) { report("No drawing: " + why); return; }
        // of the ports selected as the export starts
        var deembedArrows = vm.EditHost?.DeembedArrows() ?? [];
        var (min, max) = Em3dSectionScene.Frame(problem, 0);
        var dialogVm = new Drawing3DDialogViewModel(Path.GetFileName(documentPath), min, max, Drawing3DPreference.Preferred)
        {
            HiddenInView = HiddenNames(vm),
        };
        bool ok = await new CircuitRF.Ui.Views.ThreeD.Drawing3DDialog(dialogVm).ShowDialog<bool>(owner);
        if (!ok || dialogVm.Request is not { } request) return;
        Drawing3DPreference.Preferred = dialogVm.Choices(request);

        string ext = request.Format == Em3dDrawingFormat.Svg ? "svg" : "pdf";
        var file = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export Drawing",
            SuggestedFileName = Path.GetFileNameWithoutExtension(documentPath) + "-drawing",
            DefaultExtension = ext,
            ShowOverwritePrompt = true,
            FileTypeChoices = [new FilePickerFileType(ext.ToUpperInvariant()) { Patterns = ["*." + ext] }],
        });
        if (file?.TryGetLocalPath() is not { } target) return;

        var colours = Colours(vm.Scene);
        var theme = ThemeService.Active;
        var metadata = PictureMetadata.ForFile();
        // The sheet hides what its dialog was told to, which need not be what the view does.
        var scene = metadata is null ? null : DataOf(vm) is { } d ? d with { Hidden = request.Omit ?? new HashSet<string>() } : null;
        request = request with { ObjectTransparency = Transparencies(vm.Scene), Images = vm.Scene.PlacedImages, FaceImages = vm.Scene.PlacedFaceImages,
                            DeembedArrows = deembedArrows };
        try
        {
            var (bytes, block, notes, layout) = await Task.Run(() =>
            {
                var b = Em3dDrawingExport.Sheet(problem, colours, theme, request, out var n, out var l, out var v);
                var data = scene is null ? null : ThreeDPictureData.Build(scene, v, metadata!.Stackup, metadata.LimitBytes);
                return (With(b, request.Format == Em3dDrawingFormat.Pdf, data), data, n, l);
            });
            await File.WriteAllBytesAsync(target, bytes);
            int views = request.Views.Count + request.Sections.Count;
            report($"Exported the drawing as {Path.GetFileName(target)}: {views} view{(views == 1 ? "" : "s")} at {layout.ScaleText}." +
                   (notes.Count > 0 ? " " + string.Join(" ", notes) : "") + LeftOut(block));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            report("The drawing could not be written: " + ex.Message);
        }
    }
}
