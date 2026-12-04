using CircuitRF.Design.Symbol;

namespace CircuitRF.Design.Schematic;

// ──────────────────────────────────────────────────────────────────────────────
//  Canvas objects (§3.1) — bitmaps, text, shape primitives.
//  All are framework-free POCOs. No Avalonia types.
// ──────────────────────────────────────────────────────────────────────────────

public enum CanvasObjectKind { Bitmap, Text, Rect, Circle, Line }

/// <summary>
/// Base class for all canvas objects (§3.1 shared contract):
/// selectable, drag-move, resize, rotate, transparency, Z-order, lock.
/// </summary>
public abstract class EditableCanvasObject
{
    public string Id        { get; } = Guid.NewGuid().ToString("N")[..12];
    public abstract CanvasObjectKind Kind { get; }

    // Placement: centre position, size, rotation angle (degrees), transparency [0,1]
    public double X           { get; set; }
    public double Y           { get; set; }
    public double Width       { get; set; } = 300.0;
    public double Height      { get; set; } = 200.0;
    public double RotationDeg { get; set; }
    public double Transparency { get; set; }   // 0 = fully opaque, 1 = fully transparent
    public bool   IsLocked    { get; set; }
    public int    ZOrder      { get; set; }    // higher = drawn later (on top)

    public virtual (double MinX, double MinY, double MaxX, double MaxY) GetBoundingBox()
        => (X - Width / 2, Y - Height / 2, X + Width / 2, Y + Height / 2);

    /// <summary>Moves the object so its X/Y is (<paramref name="x"/>, <paramref name="y"/>). Every editor path that moves
    /// a canvas object goes through this: a line is drawn from its end points, which setting X/Y alone leaves behind.</summary>
    public virtual void MoveTo(double x, double y) { X = x; Y = y; }

    public abstract EditableCanvasObject Clone();
}

/// <summary>
/// Bitmap canvas object (§3.1.1).
/// Persists only the file path; pixels are reloaded on open.
/// Resized by the layout bitmap's 8 scale handles (SchematicScaleHandles).
/// </summary>
public sealed class EditableBitmap : EditableCanvasObject
{
    public override CanvasObjectKind Kind => CanvasObjectKind.Bitmap;

    /// <summary>File path (relative preferred, absolute allowed) — never pixels.</summary>
    public string ImagePath { get; set; } = "";

    public override EditableCanvasObject Clone() => new EditableBitmap
    {
        X = X, Y = Y, Width = Width, Height = Height,
        RotationDeg = RotationDeg, Transparency = Transparency,
        IsLocked = IsLocked, ZOrder = ZOrder,
        ImagePath = ImagePath,
    };
}

/// <summary>
/// Free text on the schematic — the symbol editor's <see cref="TextPrimitive"/>, placed in world
/// coordinates. The fields are the primitive's, one for one, so the two editors offer the same text:
/// <see cref="ToPrimitive"/> is what the renderer draws and what the bounding box is measured from,
/// which is the code the symbol editor already draws and hit-tests its own text with.
///
/// <para><b>X/Y is the ANCHOR</b> — the (<see cref="Align"/>, <see cref="VAlign"/>) corner of the text
/// box, exactly as <see cref="TextPrimitive.AnchorX"/> is — not a centre. The rotation is the base
/// class's <see cref="EditableCanvasObject.RotationDeg"/> read in quarter turns, so the schematic's
/// rigid group rotate turns a text with everything else and nothing new is persisted for it.
/// <see cref="EditableCanvasObject.Width"/>/<see cref="EditableCanvasObject.Height"/> mean nothing
/// here: a text's size is its content and font size, as it is in the symbol editor.</para>
/// </summary>
public sealed class EditableText : EditableCanvasObject
{
    public override CanvasObjectKind Kind => CanvasObjectKind.Text;

    /// <summary>The schematic's own lettering height (<see cref="SchematicComponent.LabelWorldHeight"/>),
    /// so a note placed beside a part reads at the size the part's own labels do.</summary>
    public const double DefaultFontSize = SchematicComponent.LabelWorldHeight;

    public string           Text      { get; set; } = "Text";
    public double           FontSize  { get; set; } = DefaultFontSize;
    public SymbolFontStyle  FontStyle { get; set; }
    public SymbolTextAlign  Align     { get; set; } = SymbolTextAlign.Left;
    public SymbolTextVAlign VAlign    { get; set; } = SymbolTextVAlign.Top;
    public SymbolColorRole  ColorRole { get; set; } = SymbolColorRole.SymbolLine;

    /// <summary>The quarter turn <see cref="EditableCanvasObject.RotationDeg"/> names — R90 is the
    /// turn the schematic's R key applies, (x, y) → (−y, x), the same sense as the primitive's.</summary>
    public SymbolRotation Rotation
    {
        get => ((((int)Math.Round(RotationDeg / 90.0)) % 4 + 4) % 4) switch
        {
            1 => SymbolRotation.R90,
            2 => SymbolRotation.R180,
            3 => SymbolRotation.R270,
            _ => SymbolRotation.R0,
        };
        set => RotationDeg = value switch
        {
            SymbolRotation.R90  =>  90.0,
            SymbolRotation.R180 => 180.0,
            SymbolRotation.R270 => 270.0,
            _                   =>   0.0,
        };
    }

    /// <summary>This text as the symbol editor's primitive, anchored at (X, Y) in world units.</summary>
    public TextPrimitive ToPrimitive() => new()
    {
        Content   = Text,
        AnchorX   = X,
        AnchorY   = Y,
        FontSize  = FontSize,
        FontStyle = FontStyle,
        Align     = Align,
        VAlign    = VAlign,
        Rotation  = Rotation,
        ColorRole = ColorRole,
    };

    /// <summary>A symbol's text primitive as schematic text, anchored where the primitive is. Every
    /// field crosses but <see cref="TextPrimitive.ForceReadable"/>, which follows a rotated instance and
    /// so means nothing outside a symbol.</summary>
    public static EditableText FromPrimitive(TextPrimitive t) => new()
    {
        Text      = t.Content,
        X         = t.AnchorX,
        Y         = t.AnchorY,
        FontSize  = t.FontSize,
        FontStyle = t.FontStyle,
        Align     = t.Align,
        VAlign    = t.VAlign,
        Rotation  = t.Rotation,
        ColorRole = t.ColorRole,
    };

    public override (double MinX, double MinY, double MaxX, double MaxY) GetBoundingBox()
        => SymbolGeometry.BboxOf(ToPrimitive());

    public override EditableCanvasObject Clone() => new EditableText
    {
        X = X, Y = Y, Width = Width, Height = Height,
        RotationDeg = RotationDeg, Transparency = Transparency,
        IsLocked = IsLocked, ZOrder = ZOrder,
        Text = Text, FontSize = FontSize, FontStyle = FontStyle,
        Align = Align, VAlign = VAlign, ColorRole = ColorRole,
    };
}

public enum PrimitiveShape { Rect, Circle, Line }
public enum ArrowheadStyle { None, Start, End, Both }

/// <summary>
/// Shape primitive (§3.1.3) — rectangle, circle, or line.
/// A rectangle or circle is placed by its centre (X, Y) and its Width/Height; a line by its two end points.
/// </summary>
public sealed class EditablePrimitive : EditableCanvasObject
{
    /// <summary>The colour every shape was written with before a shape could be given one, and that nothing could
    /// change. Read back it means "the theme's line colour" (<see cref="ColorArgb"/> null), so a shape drawn before
    /// colours were honoured keeps drawing in the theme's colour on a dark canvas and re-saves byte for byte.</summary>
    public const uint ThemeColorArgb = 0xFF202020;

    public override CanvasObjectKind Kind => Shape switch
    {
        PrimitiveShape.Rect   => CanvasObjectKind.Rect,
        PrimitiveShape.Circle => CanvasObjectKind.Circle,
        _                     => CanvasObjectKind.Line,
    };

    public PrimitiveShape Shape      { get; set; }
    /// <summary>Line width in schematic units (a symbol's own lines are 3).</summary>
    public float          LineWidth  { get; set; } = 2f;
    /// <summary>Outline colour, ARGB; null draws in the theme's line colour.</summary>
    public uint?          ColorArgb  { get; set; }
    public bool           Dashed     { get; set; }
    /// <summary>Fill colour of a rectangle or circle, ARGB; null leaves it unfilled.</summary>
    public uint?          FillArgb   { get; set; }

    // Line-only
    public ArrowheadStyle Arrowheads  { get; set; }
    public float          ArrowSize   { get; set; } = 12f;
    // Line endpoint control points (world coords; used instead of X/Y/Width/Height for lines)
    public double P1X { get; set; }
    public double P1Y { get; set; }
    public double P2X { get; set; }
    public double P2Y { get; set; } = 200.0;

    /// <summary>A line carries its end points; a rectangle or circle is drawn from X/Y/W/H alone, so its unused end
    /// points are left where they are and a move then undo writes the file it read.</summary>
    public override void MoveTo(double x, double y)
    {
        if (Shape == PrimitiveShape.Line)
        {
            double dx = x - X, dy = y - Y;
            P1X += dx; P1Y += dy; P2X += dx; P2Y += dy;
        }
        base.MoveTo(x, y);
    }

    /// <summary>The shape's geometry as the symbol editor's primitive, in world units — what its bounding box and
    /// hit test are measured on. A filled shape is hit inside; an unfilled one only near its outline.</summary>
    public SymbolPrimitive ToPrimitive() => Shape switch
    {
        PrimitiveShape.Rect   => new RectPrimitive { Cx = X, Cy = Y, W = Width, H = Height, Filled = FillArgb is not null },
        PrimitiveShape.Circle => new CirclePrimitive { Cx = X, Cy = Y, R = Math.Min(Width, Height) / 2, Filled = FillArgb is not null },
        _                     => new LinePrimitive { X1 = P1X, Y1 = P1Y, X2 = P2X, Y2 = P2Y },
    };

    /// <summary>This shape as the renderer draws it.</summary>
    public SchematicShape ToShape() => new(Id, ToPrimitive())
    {
        ColorArgb = ColorArgb, FillArgb = FillArgb, LineWidth = LineWidth, Dashed = Dashed,
        Arrowheads = Arrowheads, Opacity = 1.0 - Transparency,
    };

    public override (double MinX, double MinY, double MaxX, double MaxY) GetBoundingBox()
        => SymbolGeometry.BboxOf(ToPrimitive());

    public override EditableCanvasObject Clone() => new EditablePrimitive
    {
        X = X, Y = Y, Width = Width, Height = Height,
        RotationDeg = RotationDeg, Transparency = Transparency,
        IsLocked = IsLocked, ZOrder = ZOrder,
        Shape = Shape, LineWidth = LineWidth, ColorArgb = ColorArgb, Dashed = Dashed, FillArgb = FillArgb,
        Arrowheads = Arrowheads, ArrowSize = ArrowSize,
        P1X = P1X, P1Y = P1Y, P2X = P2X, P2Y = P2Y,
    };
}
