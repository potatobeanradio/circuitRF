// What a vector picture's data block says about a drawing (docs/briefs/brief-vector-picture-data.md).
//
// These records are the LIST OF WHAT MAY LEAVE in a picture. They are filled in field by field from the drawing, never by
// serializing a LayoutShape or a clipboard fragment: a field added to those later must not reach a picture because nobody
// thought of it. So there is no net name, schematic id, layer name, technology name or path here, on purpose.

using CircuitRF.Design.Schematic;
using CircuitRF.Design.Symbol;

namespace CircuitRF.Design.PictureData;

/// <summary>One shape. <see cref="Type"/> says which of the other fields are written; the rest are null and left out.</summary>
public sealed class PictureShape
{
    /// <summary>rect, rrect, circle, poly, curve, path, via or label.</summary>
    public string Type { get; set; } = "";

    /// <summary>The GDS layer and datatype numbers a GDSII export writes for the shape.</summary>
    public int Layer { get; set; }
    public int Datatype { get; set; }

    // rect, rrect
    public long? X1 { get; set; }
    public long? Y1 { get; set; }
    public long? X2 { get; set; }
    public long? Y2 { get; set; }

    /// <summary>A circle's radius, or a rounded rectangle's corner radius.</summary>
    public long? Radius { get; set; }

    /// <summary>A circle's centre, a via's centre or a label's anchor.</summary>
    public long? X { get; set; }
    public long? Y { get; set; }

    /// <summary>Vertices as x0,y0,x1,y1,… A poly or curve is closed.</summary>
    public long[]? Xy { get; set; }
    public List<long[]>? Holes { get; set; }

    /// <summary>One per edge leaving vertex i; null when every edge is straight.</summary>
    public List<PictureEdge>? Edges { get; set; }

    // path
    public long? Width { get; set; }
    public string? End { get; set; }

    // via
    public long? Pad { get; set; }
    public long? Drill { get; set; }
    public int? LandingLayer { get; set; }
    public int? LandingDatatype { get; set; }

    // label
    public string? Text { get; set; }
    public long? Height { get; set; }
    public double? Rotation { get; set; }
    public string? HAlign { get; set; }
    public string? VAlign { get; set; }
    public string? Style { get; set; }
    public string? Font { get; set; }
    public long? StrokeWidth { get; set; }
    /// <summary>True for a label that is a port.</summary>
    public bool? Port { get; set; }
    /// <summary>The way a port's arrow points, in degrees counterclockwise from +x; null when it follows the artwork.</summary>
    public double? PortDirection { get; set; }
}

/// <summary>An edge of a curve or path: line, arc (<see cref="Bulge"/>) or cubic (the two control points).</summary>
public sealed class PictureEdge
{
    public string Kind { get; set; } = "line";
    public double? Bulge { get; set; }
    public long? C1X { get; set; }
    public long? C1Y { get; set; }
    public long? C2X { get; set; }
    public long? C2Y { get; set; }
}

/// <summary>One placement, or a rows by cols array of them, of the cell named <see cref="Cell"/>.</summary>
public sealed class PictureInstance
{
    public string Cell { get; set; } = "";
    public long X { get; set; }
    public long Y { get; set; }
    public double Rotation { get; set; }
    public bool MirrorX { get; set; }
    public double Mag { get; set; } = 1;
    public int Rows { get; set; } = 1;
    public int Cols { get; set; } = 1;
    public long PitchX { get; set; }
    public long PitchY { get; set; }
    /// <summary>Its cell is a die of its own, not artwork of the one that places it.</summary>
    public bool? StackedDie { get; set; }
    /// <summary>Its top metal is towards the drawing that places it.</summary>
    public bool? FaceDown { get; set; }
    /// <summary>The material under it, by name.</summary>
    public string? GapFill { get; set; }
    /// <summary>The drawing has its lands among its own shapes, so none are generated for it.</summary>
    public bool? NoLands { get; set; }
}

public sealed class PictureRuler
{
    public long X1 { get; set; }
    public long Y1 { get; set; }
    public long X2 { get; set; }
    public long Y2 { get; set; }
    public string? Caption { get; set; }
}

/// <summary>
/// An array of bond wires. Lengths are nanometres, whatever the drawing's own unit is: that is what a wire is stored in, and
/// nothing is rounded on the way.
/// </summary>
public sealed class PictureWireArray
{
    public string Name { get; set; } = "";
    /// <summary>The height of the ground plane under the array; null for z = 0.</summary>
    public long? PlaneZNm { get; set; }
    public long? FootLengthNm { get; set; }
    /// <summary>What the start feet stand on, <c>DieOrChip</c> or <c>LineOrLead</c>; null when not stated.</summary>
    public string? StartLanding { get; set; }
    /// <summary>The same for the end feet.</summary>
    public string? EndLanding { get; set; }
    /// <summary>Thickness below the start pads for <c>DieOrChip</c>; null is their height over the plane.</summary>
    public long? StartLandingNm { get; set; }
    public long? EndLandingNm { get; set; }
    public List<PictureBondWire> Wires { get; set; } = [];
}

/// <summary>One bond wire in three dimensions: the page shows it from above, so its heights are only here.</summary>
public sealed class PictureBondWire
{
    /// <summary>The wire's axis from its input foot to its output foot, x0,y0,z0,x1,y1,z1,… z is up from the ground plane.</summary>
    public long[] XyzNm { get; set; } = [];
    public long DiameterNm { get; set; }
    /// <summary>The metal's name, such as Gold.</summary>
    public string Material { get; set; } = "";
    /// <summary>round or hexagon; null when the wire states none.</summary>
    public string? CrossSection { get; set; }
    /// <summary>ball or wedge; null when the end states none.</summary>
    public string? StartBond { get; set; }
    public string? EndBond { get; set; }
    public long? FootLengthNm { get; set; }
}

/// <summary>One stackup entry, bottom to top as the technology lists them. Written only when asked for.</summary>
public sealed class PictureStackupLayer
{
    public string Kind { get; set; } = "";
    public string Name { get; set; } = "";
    public long Thickness { get; set; }
    public string? Material { get; set; }
    public double Epsr { get; set; }
    public double TanD { get; set; }
    public double Mur { get; set; }
    public double SigmaSm { get; set; }
    /// <summary>The GDS layer and datatype pairs drawn on this entry, as l0,d0,l1,d1,…</summary>
    public int[]? Layers { get; set; }
}

/// <summary>A schematic component as it is drawn.</summary>
public sealed class PictureComponent
{
    public string Name { get; set; } = "";
    /// <summary>circuitRF's name for the part (Resistor, Term, …), or Cell for a placed cell.</summary>
    public string Type { get; set; } = "";
    /// <summary>The cell's name, an entry of the block's cells.</summary>
    public string? Cell { get; set; }
    public double X { get; set; }
    public double Y { get; set; }
    public int Rotation { get; set; }
    public bool MirrorX { get; set; }
    /// <summary>open or short; null when it is in the circuit.</summary>
    public string? Disabled { get; set; }
    /// <summary>False when the drawing leaves out the type or the instance name.</summary>
    public bool? ShowType { get; set; }
    public bool? ShowName { get; set; }
    /// <summary>How far each line of text beside the part was moved from its usual place, dx0,dy0,dx1,dy1,… in the order they are drawn; null when none was.</summary>
    public double[]? LabelOffsets { get; set; }
    /// <summary>The footprint's label, when the drawing shows it.</summary>
    public string? Footprint { get; set; }
    public List<PictureParameter> Parameters { get; set; } = [];
    /// <summary>How many parameters that differ from the default were left out because the schematic does not show them.</summary>
    public int? HiddenParameters { get; set; }
    public List<PicturePin> Pins { get; set; } = [];
}

public sealed class PictureParameter
{
    public string Name { get; set; } = "";
    public string Value { get; set; } = "";
    public string? Unit { get; set; }
    /// <summary>False for one the schematic does not show, written because hidden parameters were asked for.</summary>
    public bool? Shown { get; set; }
}

public sealed class PicturePin
{
    public string Name { get; set; } = "";
    public double X { get; set; }
    public double Y { get; set; }
    /// <summary>True for a pin that is not connected although a wire touches it.</summary>
    public bool? Detached { get; set; }
}

public sealed class PictureWire
{
    /// <summary>The centreline, x0,y0,x1,y1,…</summary>
    public double[] Xy { get; set; } = [];
}

public sealed class PictureNetLabel
{
    public string Name { get; set; } = "";
    public double X { get; set; }
    public double Y { get; set; }
    /// <summary>The wire it names, as an index into wires, and the point on it. Null for a label that stands on a pin.</summary>
    public int? Wire { get; set; }
    public double? AtX { get; set; }
    public double? AtY { get; set; }
}

/// <summary>A text, line, rectangle or circle drawn beside the circuit. Colours are #aarrggbb; null is the theme's.</summary>
public sealed class PictureGraphic
{
    public SymbolPrimitive Shape { get; set; } = null!;
    public string? Argb { get; set; }
    public string? FillArgb { get; set; }
    public float? LineWidth { get; set; }
    public bool? Dashed { get; set; }
    public ArrowheadStyle? Arrowheads { get; set; }
}

/// <summary>A placed cell's symbol, about its own origin.</summary>
public sealed class PictureSymbol
{
    public string Name { get; set; } = "";
    public List<PicturePin> Pins { get; set; } = [];
    public List<SymbolPrimitive>? Symbol { get; set; }
}

// ── a 3D view: lengths in micrometres, points as x0,y0,z0,x1,… ────────────────

/// <summary>One view on the page. <see cref="Eye"/> and <see cref="Focal"/>: it is in perspective.</summary>
public sealed class PictureView
{
    public string Name { get; set; } = "";
    public double[] Toward { get; set; } = [];
    public double[] Right { get; set; } = [];
    public double[] Up { get; set; } = [];
    public double[] PageToPlane { get; set; } = [];
    public double[]? Eye { get; set; }
    public double? Focal { get; set; }
    public PictureClip? Clip { get; set; }
}

public sealed class PictureClip
{
    public double[] Normal { get; set; } = [];
    public double D { get; set; }
    public bool Section { get; set; }
}

/// <summary>A solid or a sheet. <see cref="Type"/> says which of the other fields are written.</summary>
public sealed class PictureObject
{
    /// <summary>box, prism, cylinder, sphere, ellipsoid, wire, polyhedron, mesh or sheet.</summary>
    public string Type { get; set; } = "";
    public string Name { get; set; } = "";
    public string Material { get; set; } = "";
    /// <summary>conductor, dielectric or air. Null for a sheet.</summary>
    public string? Role { get; set; }

    // box
    public double[]? Min { get; set; }
    public double[]? Max { get; set; }

    // cylinder
    public double[]? From { get; set; }
    public double[]? To { get; set; }

    // sphere, ellipsoid
    public double[]? Center { get; set; }
    public double[]? SemiAxes { get; set; }
    public double[]? U { get; set; }
    public double[]? V { get; set; }

    public double? Radius { get; set; }
    /// <summary>A prism's bottom and top, or where a sphere is cut flat.</summary>
    public double? Z0 { get; set; }
    public double? Z1 { get; set; }

    /// <summary>A prism's outline.</summary>
    public double[]? Xy { get; set; }
    /// <summary>A wire's axis, a sheet's outline, or a polyhedron's or mesh's vertices.</summary>
    public double[]? Xyz { get; set; }
    /// <summary>As the outline: x and y for a prism, x, y and z for a sheet.</summary>
    public List<double[]>? Holes { get; set; }
    /// <summary>Each face's outline and then its holes, as indices into <see cref="Xyz"/>'s points.</summary>
    public List<int[][]>? Faces { get; set; }
    public int[]? Triangles { get; set; }

    // wire, sheet
    /// <summary>The section's corners at each point of a wire's axis, mitred at its bends.</summary>
    public List<double[]>? Rings { get; set; }
    public double? Diameter { get; set; }
    public string? CrossSection { get; set; }
    public double? Thickness { get; set; }
}

/// <summary>A material's electrical values, for a technology that has none of its name.</summary>
public sealed class PictureMaterial
{
    public string Name { get; set; } = "";
    public double Epsr { get; set; } = 1;
    public double[]? EpsrTensor { get; set; }
    public double TanD { get; set; }
    public double Mur { get; set; } = 1;
    public double SigmaSm { get; set; }
}

// ── reading one back ─────────────────────────────────────────────────────────

/// <summary>A whole block, as <see cref="PictureDataReader"/> reads it: of a layout, a schematic or a 3D view. The fields of the other two are empty.</summary>
public sealed class PictureDrawing
{
    public string Format { get; set; } = "";
    public int Version { get; set; }
    public string Kind { get; set; } = "";
    public string? Omitted { get; set; }
    public bool IsLayout => Kind == "layout";
    public bool IsThreeD => Kind == "3d";

    public int ImagesLeftOut { get; set; }
    public List<PictureCell> Cells { get; set; } = [];

    // layout
    public int DbuPerMicron { get; set; }
    public string? DisplayUnit { get; set; }
    public List<PictureShape> Shapes { get; set; } = [];
    public List<PictureInstance> Instances { get; set; } = [];
    public List<PictureRuler> Rulers { get; set; } = [];
    public List<PictureWireArray> BondWires { get; set; } = [];
    public List<PictureStackupLayer>? Stackup { get; set; }

    // schematic
    public double GridSize { get; set; }
    public List<PictureComponent> Components { get; set; } = [];
    public List<PictureWire> Wires { get; set; } = [];
    public List<PictureNetLabel> NetLabels { get; set; } = [];
    public List<double[]> Junctions { get; set; } = [];
    public List<PictureGraphic> Graphics { get; set; } = [];

    // 3D view; DbuPerMicron and DisplayUnit are the layout's
    public List<PictureView> Views { get; set; } = [];
    /// <summary>The picture was made without its objects, which is the default.</summary>
    public bool ObjectsLeftOut { get; set; }
    public List<PictureObject> Objects { get; set; } = [];
    public List<PictureMaterial> Materials { get; set; } = [];
    public int CurvedSheetsLeftOut { get; set; }
    public int PortsLeftOut { get; set; }
}

/// <summary>A cell of a block: a layout's has shapes and placements, a schematic's has pins and a symbol.</summary>
public sealed class PictureCell
{
    public string Name { get; set; } = "";

    /// <summary>Null when it is the drawing's.</summary>
    public int? DbuPerMicron { get; set; }
    /// <summary>Set for a part whose layers, and those of the cells inside it, are numbered in a technology of its own
    /// (<see cref="CircuitRF.Design.Layout.Footprints.ChipCells"/>): 1, 2…, one for each such technology. Never its name.</summary>
    public int? Technology { get; set; }
    /// <summary>Its own bond wires, in its own frame.</summary>
    public List<PictureWireArray> BondWires { get; set; } = [];
    public int ImagesLeftOut { get; set; }
    public List<PictureShape> Shapes { get; set; } = [];
    public List<PictureInstance> Instances { get; set; } = [];

    public List<PicturePin> Pins { get; set; } = [];
    public List<SymbolPrimitive>? Symbol { get; set; }
}
