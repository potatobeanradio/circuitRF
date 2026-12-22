namespace CircuitRF.Design.Interchange.Abl;

/// <summary>An instance pin: its terminal's name and number, the pin figure's name, and the net it is on ("" for none).</summary>
public sealed record AblPin(string TermName, int Number, string PinName, string Net);

public sealed record AblParameter(string Name, string Value, bool Visible);

/// <summary>One placed instance. Positions are in inches with y up; a point of its symbol is scaled, turned by
/// <paramref name="Angle"/> counter-clockwise, mirrored, then moved.</summary>
public sealed record AblInstance(
    string Library, string Cell, string View, string Name, IReadOnlyList<AblParameter> Parameters, IReadOnlyList<AblPin> Pins,
    double X, double Y, double Angle = 0, double XScale = 1, double YScale = 1, bool MirrorX = false, bool MirrorY = false)
{
    public bool Deactivated { get; init; }
    public bool DeactivatedShort { get; init; }
    public bool IsGround { get; init; }
    public bool IsVariables { get; init; }

    /// <summary>Its pins by terminal number, which is their identity: a file lists them in no particular order.</summary>
    public IReadOnlyList<AblPin> PinsInOrder => [.. Pins.OrderBy(p => p.Number)];
}

/// <summary>A drawn wire: one net's corner points, in inches with y up.</summary>
public sealed record AblWire(string Net, IReadOnlyList<(double X, double Y)> Points);

public sealed record AblSchematicView(string Name, IReadOnlyList<AblWire> Wires, IReadOnlyList<AblInstance> Instances);

/// <summary>A cell and its schematic, if it has one. <paramref name="OtherViews"/> names the view kinds that are not read yet.</summary>
public sealed record AblCell(string Name, AblSchematicView? Schematic, IReadOnlyList<string> OtherViews);

/// <summary>An ABL file as read. <paramref name="Notes"/> says what was in it and not read, once per kind (R-abl-10, D6).</summary>
public sealed record AblLibrary(string Name, string Version, IReadOnlyList<AblCell> Cells, IReadOnlyList<string> Notes)
{
    /// <summary>The program that wrote the file, as it names itself.</summary>
    public string Source { get; init; } = "";

    /// <summary>Whether circuitRF wrote it, so an expression in it is circuitRF's own.</summary>
    internal bool IsOurs => Source == AblParts.Library;
}

/// <summary>A read: the library, or why there is none.</summary>
public sealed record AblRead(AblLibrary? Library, string? Refusal);
