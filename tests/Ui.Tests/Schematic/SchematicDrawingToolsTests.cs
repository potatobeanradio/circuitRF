// The schematic's Rectangle tool and free shapes (discussion #96): a dashed box drawn round a group of parts, with a
// text beside it. The tool's gesture, the .csch record (and a file written before shapes had a style), the netlist the
// box leaves alone, marquee-select-and-move, resize and the Properties rows, and what the renderer draws.

using System.IO;
using System.Linq;
using Avalonia.Input;
using CircuitRF.Render;
using CircuitRF.Ui.Schematic;
using CircuitRF.Ui.ViewModels;
using SkiaSharp;
using Xunit;

namespace CircuitRF.Ui.Tests.Schematic;

public sealed class SchematicDrawingToolsTests
{
    private static void Drag(SchematicViewModel vm, (double X, double Y) from, (double X, double Y) to)
    {
        vm.OnPointerPressed(from.X, from.Y, KeyModifiers.None);
        for (int i = 1; i <= 3; i++)
            vm.OnPointerMoved(from.X + (to.X - from.X) * i / 3, from.Y + (to.Y - from.Y) * i / 3, leftDown: true);
        vm.OnPointerReleased(to.X, to.Y);
    }

    [Fact]
    public void RectangleTool_DragPlacesADashedUnfilledThemeBox_EscapeCancels_AndUndoRemovesIt()
    {
        var model = new SchematicEditModel();
        var vm = new SchematicViewModel(model);
        vm.SetRectangleTool();

        vm.OnPointerPressed(-300, -200, KeyModifiers.None);
        vm.OnPointerMoved(900, 400, leftDown: true);
        Assert.NotNull(vm.Overlay.ShapePreview);                       // drawn as it will be placed
        vm.OnPointerReleased(900, 400);

        var box = Assert.IsType<EditablePrimitive>(Assert.Single(model.CanvasObjects));
        Assert.Equal((CanvasObjectKind.Rect, true, (uint?)null, (uint?)null), (box.Kind, box.Dashed, box.FillArgb, box.ColorArgb));
        Assert.Equal((300.0, 100.0, 1200.0, 600.0), (box.X, box.Y, box.Width, box.Height));
        Assert.Null(vm.Overlay.ShapePreview);
        Assert.Equal(SchematicViewModel.Tool.Rectangle, vm.ActiveTool);   // ready for the next one, as Text is

        vm.OnPointerPressed(0, 0, KeyModifiers.None);                  // a second drag, abandoned with Escape
        vm.OnPointerMoved(500, 500, leftDown: true);
        vm.OnKeyDown(Key.Escape, KeyModifiers.None);
        vm.OnPointerReleased(500, 500);
        Assert.Single(model.CanvasObjects);
        Assert.Null(vm.Overlay.ShapePreview);
        Assert.Equal(SchematicViewModel.Tool.Select, vm.ActiveTool);

        vm.UndoRedo.Undo();
        Assert.Empty(model.CanvasObjects);

        // Kind follows Shape (it used to say Line for all three).
        Assert.Equal(CanvasObjectKind.Circle, new EditablePrimitive { Shape = PrimitiveShape.Circle }.Kind);
        Assert.Equal(CanvasObjectKind.Line, new EditablePrimitive { Shape = PrimitiveShape.Line }.Kind);
    }

    [Fact]
    public void Csch_RoundTripsTheStyle_ADefaultShapeWritesNoNewKey_AndABaseFileReSavesUnchanged()
    {
        var model = new SchematicEditModel();
        model.CanvasObjects.Add(new EditablePrimitive
        {
            Shape = PrimitiveShape.Rect, X = 500, Y = 300, Width = 800, Height = 400,
            Dashed = true, FillArgb = 0x400000FF, ColorArgb = 0xFFC00000, LineWidth = 6,
        });
        model.CanvasObjects.Add(new EditablePrimitive { Shape = PrimitiveShape.Line, P1X = 0, P1Y = 0, P2X = 1000, P2Y = 0 });
        string json = SchematicPersistence.Serialize(model, "Cell");

        var back = SchematicPersistence.Deserialize(json).model.CanvasObjects.Cast<EditablePrimitive>().ToList();
        Assert.Equal((CanvasObjectKind.Rect, true, (uint?)0x400000FF, (uint?)0xFFC00000, 6f),
                     (back[0].Kind, back[0].Dashed, back[0].FillArgb, back[0].ColorArgb, back[0].LineWidth));
        Assert.Equal((false, (uint?)null, (uint?)null), (back[1].Dashed, back[1].FillArgb, back[1].ColorArgb));

        // The default style is the record's old shape: no new key, and the colour every shape always carried.
        var lineRecord = System.Text.Json.Nodes.JsonNode.Parse(json)!["CanvasObjects"]![1]!.AsObject();
        Assert.False(lineRecord.ContainsKey("Dashed") || lineRecord.ContainsKey("FillColor"));
        Assert.Equal(EditablePrimitive.ThemeColorArgb, (uint)lineRecord["PrimColor"]!);

        // Written by upstream main's `circuitrf import schematic` before this change: six lines and a text.
        // It reads back as theme-coloured lines and writes back byte for byte.
        string path = Path.Combine(FixturePaths.Find("testdata/schematic-drawing") ?? throw new InvalidOperationException("fixture missing"),
                                   "imported-lines.csch");
        string text = File.ReadAllText(path).Replace("\r\n", "\n");
        var (loaded, view, cell) = SchematicPersistence.Deserialize(text);
        Assert.Equal(6, loaded.CanvasObjects.OfType<EditablePrimitive>().Count(p => p.Kind == CanvasObjectKind.Line && p.ColorArgb is null));
        Assert.Equal(text, SchematicPersistence.Serialize(loaded, cell, view.PanX, view.PanY, view.Zoom).Replace("\r\n", "\n"));
    }

    [Fact]
    public void TheNetlist_IsTheSameWithAndWithoutABoxAndANote()
    {
        static string Netlist(SchematicEditModel m)
        {
            var x = NetExtractor.Extract(m);
            return CircuitRF.Core.Netlist.CnlWriter.Write(x.TestBench, x.Library, "test");
        }
        var model = new SchematicEditModel();
        model.Components.Add(new EditableComponent { InstanceName = "R1", Symbol = SymbolKind.Resistor, X = 0, Y = 0 });
        model.Components.Add(new EditableComponent { InstanceName = "R2", Symbol = SymbolKind.Resistor, X = 600, Y = 0 });
        model.Components.Add(new EditableComponent { Symbol = SymbolKind.Ground, X = 0, Y = 400 });
        string before = Netlist(model);

        model.CanvasObjects.Add(new EditablePrimitive { Shape = PrimitiveShape.Rect, X = 300, Y = 0, Width = 1200, Height = 800, Dashed = true });
        model.CanvasObjects.Add(new EditableText { Text = "Bias network", X = 1000, Y = -500 });

        Assert.Equal(before, Netlist(model));
    }

    [Fact]
    public void MarqueeSelectingABoxWithItsParts_MovesThemTogether_AndALineMovesByItsEndPoints()
    {
        var model = new SchematicEditModel { GridSize = 100, GridSnap = true };
        var r1 = new EditableComponent { InstanceName = "R1", Symbol = SymbolKind.Resistor, X = 0, Y = 0 };
        var r2 = new EditableComponent { InstanceName = "R2", Symbol = SymbolKind.Resistor, X = 600, Y = 0 };
        var box = new EditablePrimitive { Shape = PrimitiveShape.Rect, X = 300, Y = 0, Width = 1200, Height = 800, Dashed = true };
        var line = new EditablePrimitive { Shape = PrimitiveShape.Line, P1X = 3000, P1Y = 0, P2X = 4000, P2Y = 500, X = 3500, Y = 250 };
        model.Components.AddRange([r1, r2]);
        model.CanvasObjects.AddRange([box, line]);
        var vm = new SchematicViewModel(model);

        // A click inside an unfilled box reaches the empty canvas, so the marquee starts there as anywhere else.
        Drag(vm, (-500, -600), (1500, 600));
        Assert.Equal([r1.Id, r2.Id, box.Id], vm.Selection.Ids.OrderBy(id => id == box.Id).ThenBy(id => id == r2.Id));

        Drag(vm, (0, 0), (200, 100));                                   // grab R1, drag the lot
        Assert.Equal((200.0, 100.0, 800.0, 100.0), (r1.X, r1.Y, r2.X, r2.Y));
        Assert.Equal((500.0, 100.0, 1200.0, 800.0), (box.X, box.Y, box.Width, box.Height));

        // A line is drawn from its end points: a move carries both, and undo brings them back.
        vm.Selection.SetAll([line.Id]);
        vm.OnKeyDown(Key.Right, KeyModifiers.None);
        Assert.Equal((3100.0, 0.0, 4100.0, 500.0), (line.P1X, line.P1Y, line.P2X, line.P2Y));
        Assert.Equal((3100.0, 0.0, 4100.0, 500.0), line.GetBoundingBox());
        vm.UndoRedo.Undo();
        Assert.Equal((3000.0, 4000.0), (line.P1X, line.P2X));
    }

    [Fact]
    public void AMouseDrag_MovesALineAndABoxOnce_AndUndoWritesTheFileItRead()
    {
        var model = new SchematicEditModel { GridSize = 100, GridSnap = true };
        var line = new EditablePrimitive { Shape = PrimitiveShape.Line, P1X = 3000, P1Y = 0, P2X = 4000, P2Y = 0, X = 3500, Y = 0 };
        var box  = new EditablePrimitive { Shape = PrimitiveShape.Rect, X = 500, Y = 300, Width = 400, Height = 200, Dashed = true };
        model.CanvasObjects.AddRange([line, box]);
        string before = SchematicPersistence.Serialize(model, "Cell");
        var vm = new SchematicViewModel(model);

        vm.Selection.SetAll([line.Id]);
        Drag(vm, (3500, 0), (3700, 300));                               // grab the line itself
        Assert.Equal((3200.0, 300.0, 4200.0, 300.0, 3700.0, 300.0), (line.P1X, line.P1Y, line.P2X, line.P2Y, line.X, line.Y));
        vm.UndoRedo.Undo();
        Assert.Equal((3000.0, 0.0, 4000.0, 0.0, 3500.0, 0.0), (line.P1X, line.P1Y, line.P2X, line.P2Y, line.X, line.Y));

        vm.Selection.SetAll([box.Id]);
        Drag(vm, (400, 200), (500, 400));                               // its top edge, clear of the handles
        Assert.Equal((600.0, 500.0, 400.0, 200.0), (box.X, box.Y, box.Width, box.Height));
        vm.UndoRedo.Undo();

        Assert.Equal(before, SchematicPersistence.Serialize(model, "Cell"));
    }

    [Fact]
    public void AMarquee_FollowsAnUnfilledBoxsOutline_InBothModes()
    {
        var model = new SchematicEditModel { GridSize = 100, GridSnap = true };
        var r1  = new EditableComponent { InstanceName = "R1", Symbol = SymbolKind.Resistor, X = 0, Y = 0 };
        var box = new EditablePrimitive { Shape = PrimitiveShape.Rect, X = 300, Y = 0, Width = 1200, Height = 800, Dashed = true };
        model.Components.Add(r1);
        model.CanvasObjects.Add(box);                                   // the box spans (-300, -400) to (900, 400)
        var vm = new SchematicViewModel(model);

        Drag(vm, (-250, -300), (250, 300));                             // Window, round R1, inside the box
        Assert.Equal([r1.Id], vm.Selection.Ids);
        Drag(vm, (250, 300), (-250, -300));                             // Crossing, the same rectangle
        Assert.Equal([r1.Id], vm.Selection.Ids);

        Drag(vm, (1000, 0), (800, -100));                               // Crossing over its right edge
        Assert.Equal([box.Id], vm.Selection.Ids);
        Drag(vm, (800, -100), (1000, 0));                               // Window over the edge: not all of it
        Assert.Empty(vm.Selection.Ids);
        Drag(vm, (-400, -500), (1000, 500));                            // Window round all of it
        Assert.Equal([r1.Id, box.Id], vm.Selection.Ids.OrderBy(id => id == box.Id));
    }

    [Fact]
    public void AClickInsideAFilledBox_ReachesTheWireAndTheTextDrawnOverIt_AndEmptyFillSelectsTheBox()
    {
        var model = new SchematicEditModel { GridSize = 100, GridSnap = true };
        var wire = new EditableWire();
        wire.Points.AddRange([(0, 0), (1000, 0)]);
        model.Wires.Add(wire);
        var note = new EditableText { Text = "Note", X = 200, Y = 300 };
        var box  = new EditablePrimitive { Shape = PrimitiveShape.Rect, X = 500, Y = 0, Width = 1400, Height = 1000, FillArgb = 0x4080A0C0 };
        model.CanvasObjects.AddRange([note, box]);                      // the box placed after the text
        var (render, index) = model.BuildRenderModel();
        SchematicHitTest.HitResult At(double x, double y) => SchematicHitTest.Test(model, render, index, x, y);

        Assert.Equal((SchematicHitTest.HitKind.WireSegment, wire.Id), (At(500, 0).Kind, At(500, 0).Id));
        var t = note.GetBoundingBox();
        Assert.Equal(note.Id, At((t.MinX + t.MaxX) / 2, (t.MinY + t.MaxY) / 2).Id);
        Assert.Equal((SchematicHitTest.HitKind.CanvasObject, box.Id), (At(900, -300).Kind, At(900, -300).Id));
    }

    [Fact]
    public void ARectangle_ResizesOnThePictureHandles_AndEachInspectorRowIsOneUndoableCommand()
    {
        var model = new SchematicEditModel();
        var box = new EditablePrimitive { Shape = PrimitiveShape.Rect, X = 500, Y = 300, Width = 400, Height = 200, Dashed = true };
        model.CanvasObjects.Add(box);
        var vm = new SchematicViewModel(model);
        vm.Selection.SetAll([box.Id]);
        Assert.Equal((300.0, 200.0, 400.0, 200.0), vm.Overlay.CanvasObjectScaleBox);

        Drag(vm, (700, 400), (900, 700));                               // a corner reshapes a box: each axis on its own
        Assert.Equal((600.0, 450.0, 600.0, 500.0), (box.X, box.Y, box.Width, box.Height));   // top-left held
        vm.UndoRedo.Undo();
        Assert.Equal((500.0, 300.0, 400.0, 200.0), (box.X, box.Y, box.Width, box.Height));

        var inspector = new SchematicShapeInspectorViewModel();
        inspector.SetContext(vm);
        Assert.True(inspector.IsActive);
        Assert.True(inspector.CanFill);
        Assert.Equal((true, false, 2m), (inspector.Dashed, inspector.HasFill, inspector.LineWidth));
        var themeLine = SchematicRenderTheme.FromTheme(ThemeService.Active, ThemeService.CurrentVariant).SymbolLine;
        Assert.Equal((uint)themeLine, ((Avalonia.Media.ISolidColorBrush)inspector.ColorSwatch!).Color.ToUInt32());   // what is drawn

        inspector.Dashed = false;
        inspector.HasFill = true;
        inspector.LineWidth = 6;
        inspector.SetColor(0xFF0060C0);
        Assert.Equal((false, (uint?)SchematicShapeInspectorViewModel.DefaultFillArgb, 6f, (uint?)0xFF0060C0),
                     (box.Dashed, box.FillArgb, box.LineWidth, box.ColorArgb));

        vm.UndoRedo.Undo();
        Assert.Null(box.ColorArgb);
        vm.UndoRedo.Undo();
        Assert.Equal(2f, box.LineWidth);
        vm.UndoRedo.Undo();
        Assert.Null(box.FillArgb);
        vm.UndoRedo.Undo();
        Assert.True(box.Dashed);
        Assert.True(inspector.Dashed);                                  // the rows follow the undo

        vm.Selection.SetAll([]);
        Assert.False(inspector.IsActive);
    }

    [Fact]
    public void TheRenderer_DrawsADashedBoxInItsColour_AndAThemeBoxInTheThemesLineColour()
    {
        // A 400×200 box at the origin, at zoom 1 with the world origin at pixel (300, 200): its top edge is pixel row 100.
        static SKBitmap Render(EditablePrimitive box, SchematicRenderTheme theme)
        {
            var model = new SchematicEditModel();
            model.CanvasObjects.Add(box);
            var (render, index) = model.BuildRenderModel();
            var bitmap = new SKBitmap(600, 400);
            using var canvas = new SKCanvas(bitmap);
            SchematicRenderer.Draw(canvas, (600, 400), render, index, -300, -200, 1.0, theme, excludeGrid: true);
            return bitmap;
        }
        static EditablePrimitive Box(bool dashed, uint? color) =>
            new() { Shape = PrimitiveShape.Rect, X = 0, Y = 0, Width = 400, Height = 200, LineWidth = 6, Dashed = dashed, ColorArgb = color };
        static int Hits(SKBitmap b, SKColor c) => Enumerable.Range(120, 360).Count(x => b.GetPixel(x, 100) == c);

        var red = new SKColor(0xFFC00000);
        using var dashed = Render(Box(dashed: true, 0xFFC00000), SchematicRenderTheme.Light);
        using var solid  = Render(Box(dashed: false, 0xFFC00000), SchematicRenderTheme.Light);
        Assert.Equal(360, Hits(solid, red));                            // a solid edge is unbroken
        Assert.InRange(Hits(dashed, red), 120, 300);                    // a dashed one is broken into dashes

        using var themed = Render(Box(dashed: false, null), SchematicRenderTheme.Dark);
        Assert.Equal(360, Hits(themed, SchematicRenderTheme.Dark.SymbolLine));
    }
}
