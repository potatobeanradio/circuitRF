// A port in the Properties Inspector.
//
// A port DRAWN in the 3D view is the document's: its name, number and Z0, and its place — the plane it lies on, where that plane
// sits, its centre on it and its width and height — each through the editor's own writer (SetPortName, SetPortNumber, SetPortZ0,
// SetPortGeometry), one undo entry each. Changing the plane keeps the port's centre in space and its width and height.
//
// A COMPONENT port is the setup's: built from its part's pads each time, so its place and orientation follow the layout and are
// not edited here. What it states of its own — its Z0 and its width across the gap — is written into the setup's entry for the
// part (SetComponentPortOverride). A part left out of the run has a row and no sheet; its row opens this page all the same, since
// its width is often what was wrong.

using System.Collections.ObjectModel;
using CircuitRF.Design.Layout;
using CircuitRF.Design.ThreeD;
using CircuitRF.Engine.Em3d;
using CircuitRF.Ui.ThreeD.Tools;
using CommunityToolkit.Mvvm.ComponentModel;

namespace CircuitRF.Ui.ThreeD;

public sealed partial class C3dPropertiesViewModel
{
    // ── a drawn port ─────────────────────────────────────────────────────────────────────────

    /// <summary>The planes a port lies on, by the two axes they span.</summary>
    public static IReadOnlyList<string> PortPlanes { get; } = [nameof(C3dPlane.XY), nameof(C3dPlane.XZ), nameof(C3dPlane.YZ)];

    [ObservableProperty] private bool _isPortPage;
    /// <summary>brief-cxp-2 R-cxp2-3 — a coaxial port: its ring's centre and radii are dimension fields (a length or an
    /// expression, as a cylinder's radius is), its plane a read-only row.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(FieldsVisible))] private bool _isRingPort;
    /// <summary>False for a cylinder-patch port, whose place is its cylinder's: its name, number and Z0 only.</summary>
    [ObservableProperty] private bool _portPlaceEditable;
    [ObservableProperty] private string _portName = "";
    [ObservableProperty] private string _portNumber = "";
    [ObservableProperty] private string _portZ0 = "";

    /// <summary>brief-hzn-11 R-hzn11-1 — what a wave port's S is referred to: a stated impedance, or its own mode.</summary>
    public static IReadOnlyList<string> PortReferences { get; } = [ImpedanceReference, ModeReference];
    public const string ImpedanceReference = "Impedance", ModeReference = "Mode";
    [ObservableProperty] private string _portReference = ImpedanceReference;
    /// <summary>True for a wave port of one terminal: the only port the Mode choice is offered for.</summary>
    [ObservableProperty] private bool _portCanBeModeNormalised;
    /// <summary>False while the port is normalised to its mode: the impedance box then has nothing to say.</summary>
    [ObservableProperty] private bool _portZ0Editable = true;
    /// <summary>brief-hzn-20 R-hzn20-4 — how many modes a hollow guide's port carries: a picker of 1 and 2.</summary>
    public static IReadOnlyList<string> PortModeCounts { get; } = ["1", "2"];
    [ObservableProperty] private string _portModes = "1";
    /// <summary>True for a wave port the reader finds a hollow guide in (or one already of several modes): the only port the Modes
    /// picker is offered for. Shown disabled on every other port, so the rows below never move.</summary>
    [ObservableProperty] private bool _portModesEnabled;
    /// <summary>Which modes the port carries, as the reader names them (<c>TE10, TE01</c>); empty when it is not a hollow guide.</summary>
    [ObservableProperty] private string _portModeNames = "";
    /// <summary>brief-hzn-20 R-hzn20-4 — the wave port's reference plane moved into the structure, a length in the document's unit;
    /// blank is on its face.</summary>
    [ObservableProperty] private string _portDeembed = "";
    [ObservableProperty] private bool _portDeembedEnabled;

    /// <summary>The port's arrow in the view follows the box as it is typed.</summary>
    partial void OnPortDeembedChanged(string value)
    {
        if (_loading || !IsPortPage || !PortDeembedEnabled || _shownPort is not { } port) { editor.PreviewDeembed(null, null); return; }
        var doc = editor.Document;
        double? um = string.IsNullOrWhiteSpace(value) ? 0
                   : LayoutUnits.TryParse(value, doc.DisplayUnit, doc.DbuPerMicron, out long dbu) ? (double)dbu / doc.DbuPerMicron : null;
        editor.PreviewDeembed(port, um);
    }
    [ObservableProperty] private string _portPlane = "XY";
    [ObservableProperty] private string _portAt = "";
    [ObservableProperty] private string _portCentreU = "";
    [ObservableProperty] private string _portCentreV = "";
    [ObservableProperty] private string _portWidth = "";
    [ObservableProperty] private string _portHeight = "";
    /// <summary>Degrees the port is turned about its centre in the XY plane; 0 is upright.</summary>
    [ObservableProperty] private string _portAngle = "0";
    /// <summary>The axis each field is along on the port's plane: "Centre x", "Width (x)", "z of the plane".</summary>
    [ObservableProperty] private string _portULabel = "x";
    [ObservableProperty] private string _portVLabel = "y";
    [ObservableProperty] private string _portAtLabel = "z";

    /// <summary>PWL-4 R-pwl4-3 — a port's kind. One stable list (a ComboBox resolves its selection against its items): a port on a
    /// face of the air box is Wave or Wall, and the whole face switches together; any other port shows Lumped, disabled.</summary>
    public static IReadOnlyList<string> PortKinds { get; } = [nameof(Em3dPortKind.Lumped), nameof(Em3dPortKind.Wave), nameof(Em3dPortKind.Wall)];
    [ObservableProperty] private string _portKind = nameof(Em3dPortKind.Lumped);
    [ObservableProperty] private bool _portKindEnabled;
    [ObservableProperty] private string _portKindTip = "";
    /// <summary>R-pwl4-6c — the active setup runs this port as the other kind: said under the combobox (empty otherwise, the line kept).</summary>
    [ObservableProperty] private string _portKindNote = "";

    private C3dPort? _shownPort;

    private void ClearPortPages()
    {
        IsPortPage = false;
        IsRingPort = false;
        IsComponentPortPage = false;
        _shownPort = null;
        _shownComponent = null;
    }

    private string Spell(long dbu) => C3dDimension.Spell(dbu, editor.Document.DisplayUnit, editor.Document.DbuPerMicron);

    /// <summary>A length in metres as a read-only row shows it: the .c3d's display unit, with its suffix.</summary>
    private string Length(double metres)
        => $"{Spell((long)Math.Round(metres * 1e6 * editor.Document.DbuPerMicron))} {LayoutUnits.Suffix(editor.Document.DisplayUnit)}";

    private void LoadPortPage(C3dPort port)
    {
        Heading = $"Port {port.Number} · {C3dPorts.Label(port)}";
        if (editor.IsViewOnly) return;
        _shownPort = port;
        IsPortPage = true;
        PortPlaceEditable = port.Cylinder is null && port.Annulus is null && !C3dPorts.HasTerminals(port);
        PortName = port.Name;
        PortNumber = port.Number.ToString(System.Globalization.CultureInfo.InvariantCulture);
        ShowPortKind(port);
        ShowPortReference(port);
        ShowPortModes(port);
        ShowPortPlace(port);
        if (port.Annulus is not null) LoadRing(port);
        LoadWallRows(port);
    }

    /// <summary>PWL-4 — the Kind combobox, its tip (why the other kind cannot be chosen, where it cannot), and the active setup's
    /// own kind for this port when it differs.</summary>
    private void ShowPortKind(C3dPort port)
    {
        bool was = _loading;
        _loading = true;
        try
        {
            bool face = editor.IsFacePort(port);
            PortKind = port.Kind.ToString();
            PortKindEnabled = face;
            if (!face)
                PortKindTip = port.Kind == Em3dPortKind.Lumped
                    ? "A lumped port bridges two conductors; it cannot be a wave or a wall port, which are drawn on a face of the air box."
                    : "Wave and Wall are a port's two kinds on an x or y face of the air box.";
            else
            {
                var other = port.Kind == Em3dPortKind.Wall ? Em3dPortKind.Wave : Em3dPortKind.Wall;
                PortKindTip = "Every port on this face switches together: one face carries wave ports or wall ports." +
                              (editor.FaceSwitch(port, other).Refusal is { } why ? $" {other}: {why}" : "");
            }
            PortKindNote = editor.ActiveSetup is { } setup && setup.Ports3D.FirstOrDefault(r => r.Port == port.Number && r.Kind is Em3dPortKind.Wave or Em3dPortKind.Wall) is { } row
                           && row.Kind != port.Kind
                ? $"Runs as {row.Kind} in setup '{editor.ActiveSetupName}'."
                : "";
        }
        finally { _loading = was; }
    }

    /// <summary>Another kind: the whole face switches, one undo entry; a refusal is shown and the combobox put back.</summary>
    partial void OnPortKindChanged(string value)
    {
        if (_loading || _shownPort is not { } port || !Enum.TryParse<Em3dPortKind>(value, out var kind) || kind == port.Kind) return;
        Error = kind == Em3dPortKind.Lumped
            ? "A port on a face of the air box is a wave port or a wall port; a lumped port is drawn between two conductors."
            : editor.SetFaceKind(port, kind) ?? "";
        if (Error.Length > 0) ShowPortKind(port);
    }

    /// <summary>PWL-4 R-pwl4-3 — a wall port's calibration group, its gap and its end run, read-only, as the run will use them.</summary>
    private void LoadWallRows(C3dPort port)
    {
        if (editor.PortResults.FirstOrDefault(r => r.Port.Number == port.Number && r.Port.Name == port.Name)?.Resolved is not { Wall: { } w } me) return;
        var groups = CircuitRF.Design.Em3d.Em3dWallCalibration.Groups(editor.PortResults.Select(r => r.Resolved).OfType<Em3dPort>());
        var onFace = groups.Where(g => g[0].Wall!.Face == w.Face).ToList();
        int k = onFace.FindIndex(g => g.Any(q => q.Number == me.Number));
        if (k >= 0)
            Rows.Add(new C3dPropertyRow("Group", $"Wall {w.Face} · group {k + 1} of {onFace.Count}: " +
                                                 string.Join(", ", onFace[k].Select(q => editor.PortLabelOf(q.Number)))));
        Rows.Add(new C3dPropertyRow("Gap", $"{Length(w.GapM)} from the wall to '{w.Conductor}', the port in the solved problem"));
        Rows.Add(new C3dPropertyRow("End run", $"{Length(CircuitRF.Design.Em3d.Em3dWallCalibration.EndRunHeights * w.HeightM)} from the wall, " +
                                               "which the line must run straight and unchanged"));
    }

    /// <summary>brief-cxp-2 R-cxp2-3 — a ring's plane and conductors as rows, its centre and radii as fields, and the ring's own
    /// TEM impedance for the dielectric it lies on, estimated.</summary>
    private void LoadRing(C3dPort port)
    {
        IsRingPort = true;
        string at = port.Plane switch { C3dPlane.YZ => "x", C3dPlane.XZ => "y", _ => "z" };
        Rows.Add(new C3dPropertyRow("Ring", $"coaxial, in the {port.Plane} plane at {at} = {Spell(port.Offset)} {LayoutUnits.Suffix(editor.Document.DisplayUnit)}"));
        var report = editor.PortReport(port);
        if (report?.Resolved is { } r) Rows.Add(new C3dPropertyRow("Between", $"{r.NegativeObject} → {r.PositiveObject}"));
        if (report?.RingImpedance is { } z) Rows.Add(new C3dPropertyRow("Ring Z", $"{z.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)} Ω, estimated"));
        foreach (var f in editor.DimensionFields(port, C3dPorts.Label(port), RingFieldLabel(port), path => C3dEditorViewModel.PlaceFieldGroup(port, RingFieldLabel(port)(path)))
                                .Where(f => f.Path.StartsWith("Annulus.", StringComparison.Ordinal)))
            Fields.Add(f);
        foreach (var row in RowsOf(Fields)) FieldRows.Add(row);
    }

    /// <summary>The Inspector's label of a ring's dimension: <c>Centre y</c>, <c>Inner radius</c>, <c>Outer radius</c>.</summary>
    private static Func<string, string> RingFieldLabel(C3dPort port) => path =>
    {
        var (u, v) = port.Plane switch { C3dPlane.YZ => ("y", "z"), C3dPlane.XZ => ("x", "z"), _ => ("x", "y") };
        return path switch
        {
            "Annulus.Centre[0]" => $"Centre {u}",
            "Annulus.Centre[1]" => $"Centre {v}",
            "Annulus.Inner" => "Inner radius",
            "Annulus.Outer" => "Outer radius",
            _ => path,
        };
    };

    /// <summary>The port's Z0 box and its Reference picker, from what the port states.</summary>
    private void ShowPortReference(C3dPort port)
    {
        bool was = _loading;
        _loading = true;
        try
        {
            bool mode = C3dPorts.IsModeZ0(port.Z0);
            PortCanBeModeNormalised = port.Kind == Em3dPortKind.Wave && !C3dPorts.HasTerminals(port);
            PortReference = mode ? ModeReference : ImpedanceReference;
            PortZ0Editable = !mode;
            PortZ0 = mode ? "" : port.Z0;
        }
        finally { _loading = was; }
    }

    /// <summary>Mode writes Z0 "mode"; Impedance writes the box's impedance, or 50 Ω when it is empty.</summary>
    partial void OnPortReferenceChanged(string value)
    {
        if (_loading || _shownPort is not { } port) return;
        string z0 = value == ModeReference ? C3dPorts.ModeZ0 : PortZ0.Trim() is { Length: > 0 } typed ? typed : "50";
        Error = editor.SetPortZ0(port.Number, z0) ?? "";
        ShowPortReference(port);
    }

    /// <summary>brief-hzn-20 — the Modes picker, the modes it names and the De-embed box, from what the port states and how the
    /// reader resolved it.</summary>
    private void ShowPortModes(C3dPort port)
    {
        bool was = _loading;
        _loading = true;
        try
        {
            var r = editor.PortResults.FirstOrDefault(x => x.Port.Number == port.Number && x.Port.Name == port.Name);
            bool hollow = r?.Resolved is { Hollow: true };
            bool wave = port.Kind == Em3dPortKind.Wave && port.Floquet is null;
            PortModes = Math.Clamp(port.Modes, 1, 2).ToString(System.Globalization.CultureInfo.InvariantCulture);
            PortModesEnabled = wave && !C3dPorts.HasTerminals(port) && (hollow || port.Modes > 1);
            PortModeNames = r?.Terminals is { } ms && ms[0].HollowMode is not null ? string.Join(", ", ms.Select(m => m.HollowMode!.Name))
                          : hollow ? "TE10"
                          : port.Modes > 1 ? "not read: " + (r?.Refusal ?? "the port is not resolved")
                          : "";
            PortDeembedEnabled = wave || port.Kind == Em3dPortKind.Wall;
            editor.PreviewDeembed(null, null);
            PortDeembed = port.DeembedUm == 0 ? "" : Spell((long)Math.Round(port.DeembedUm * editor.Document.DbuPerMicron));
        }
        finally { _loading = was; }
    }

    /// <summary>Another count of modes: written at once, one undo entry (two modes make the port's Z0 "mode" in the same entry).</summary>
    partial void OnPortModesChanged(string value)
    {
        if (_loading || _shownPort is not { } port || !int.TryParse(value, out int n)) return;
        Error = editor.SetPortModes(port, n) ?? "";
        ShowPortReference(port);
        ShowPortModes(port);
    }

    private void ShowPortPlace(C3dPort port)
    {
        bool was = _loading;
        _loading = true;
        try
        {
            PortPlane = port.Plane.ToString();
            (PortULabel, PortVLabel, PortAtLabel) = port.Plane switch { C3dPlane.XZ => ("x", "z", "y"), C3dPlane.YZ => ("y", "z", "x"), _ => ("x", "y", "z") };
            var (cu, cv, at, w, h) = C3dEditorViewModel.PortPlace(port);
            PortCentreU = Spell(cu); PortCentreV = Spell(cv); PortAt = Spell(at); PortWidth = Spell(w); PortHeight = Spell(h);
            PortAngle = C3dTurnedPorts.Degrees(port.Angle);
        }
        finally { _loading = was; }
    }

    /// <summary>Another plane: the port keeps its centre in space and its width and height, now along the new plane's axes.</summary>
    partial void OnPortPlaneChanged(string value)
    {
        if (_loading || _shownPort is not { } port || !Enum.TryParse<C3dPlane>(value, out var plane) || plane == port.Plane) return;
        var (cu, cv, at, w, h) = C3dEditorViewModel.PortPlace(port);
        var (x, y, z) = port.Plane switch { C3dPlane.YZ => (at, cu, cv), C3dPlane.XZ => (cu, at, cv), _ => (cu, cv, at) };
        var (u, v, a) = plane switch { C3dPlane.YZ => (y, z, x), C3dPlane.XZ => (x, z, y), _ => (x, y, z) };
        Error = editor.SetPortGeometry(port, plane, a, u, v, w, h) ?? "";
        if (Error.Length > 0) ShowPortPlace(port);
    }

    /// <summary>Enter or lost focus on any of the port's fields: each one that changed is written; the first refusal is shown.</summary>
    public void CommitPort()
    {
        if (!IsPortPage || _shownPort is not { } port) return;
        var doc = editor.Document;
        string? why = null;
        if (PortName.Trim() != port.Name) why ??= editor.SetPortName(port, PortName);
        if (PortNumber.Trim() != port.Number.ToString(System.Globalization.CultureInfo.InvariantCulture)) why ??= editor.SetPortNumber(port, PortNumber);
        if (PortZ0Editable && PortZ0.Trim() != port.Z0) why ??= editor.SetPortZ0(port.Number, PortZ0);
        // brief-hzn-20 — the de-embedding distance, a length in the document's unit; blank is 0
        if (PortDeembedEnabled)
        {
            if (string.IsNullOrWhiteSpace(PortDeembed)) why ??= editor.SetPortDeembed(port, 0);
            else if (LayoutUnits.TryParse(PortDeembed, doc.DisplayUnit, doc.DbuPerMicron, out long dd))
                why ??= editor.SetPortDeembed(port, (double)dd / doc.DbuPerMicron);
            else why ??= $"A de-embedding distance is a length, in {LayoutUnits.Suffix(doc.DisplayUnit)} unless a unit is written; blank is the port's face.";
        }
        editor.PreviewDeembed(null, null);
        if (PortPlaceEditable)
        {
            long L(string text, long fallback) => LayoutUnits.TryParse(text, doc.DisplayUnit, doc.DbuPerMicron, out long v) ? v : fallback;
            bool ok = LayoutUnits.TryParse(PortAt, doc.DisplayUnit, doc.DbuPerMicron, out _) && LayoutUnits.TryParse(PortCentreU, doc.DisplayUnit, doc.DbuPerMicron, out _)
                      && LayoutUnits.TryParse(PortCentreV, doc.DisplayUnit, doc.DbuPerMicron, out _) && LayoutUnits.TryParse(PortWidth, doc.DisplayUnit, doc.DbuPerMicron, out _)
                      && LayoutUnits.TryParse(PortHeight, doc.DisplayUnit, doc.DbuPerMicron, out _);
            var was = C3dEditorViewModel.PortPlace(port);
            if (!ok) why ??= $"A port's place is lengths, in {LayoutUnits.Suffix(doc.DisplayUnit)} unless a unit is written.";
            else
            {
                var now = (L(PortCentreU, was.CentreU), L(PortCentreV, was.CentreV), L(PortAt, was.At), L(PortWidth, was.Width), L(PortHeight, was.Height));
                if (now != was) why ??= editor.SetPortGeometry(port, port.Plane, now.Item3, now.Item1, now.Item2, now.Item4, now.Item5);
            }
            if (PortAngle.Trim() != C3dTurnedPorts.Degrees(port.Angle))
                why ??= double.TryParse(PortAngle.Trim().TrimEnd('°'), System.Globalization.NumberStyles.Float,
                                        System.Globalization.CultureInfo.InvariantCulture, out double deg)
                    ? editor.SetPortAngle(port, deg)
                    : "A port's angle is a number of degrees.";
        }
        Error = why ?? "";
        if (why is not null) { PortName = port.Name; PortNumber = port.Number.ToString(System.Globalization.CultureInfo.InvariantCulture); ShowPortReference(port); ShowPortModes(port); ShowPortPlace(port); }
    }

    // ── a component port ─────────────────────────────────────────────────────────────────────

    [ObservableProperty] private bool _isComponentPortPage;
    [ObservableProperty] private string _componentZ0 = "";
    [ObservableProperty] private string _componentWidth = "";
    /// <summary>What a blank width means: the width the part's two pads share.</summary>
    [ObservableProperty] private string _componentWidthPlaceholder = "the pads' shared width";

    private string? _shownComponent;

    private void LoadComponentPortPage((C3dComponentPort Part, C3dPortResult? Result) cp)
    {
        var (part, result) = cp;
        Heading = part.Port is { } port ? $"{port.Name} · component port {port.Number}" : $"{part.Refdes} · component port (left out)";
        Rows.Add(new C3dPropertyRow("Part", part.Refdes + (part.Pin is { } pin ? $", pad {pin} to pad {part.ReferencePin}" : "")));
        if (result?.Resolved is { } r) Rows.Add(new C3dPropertyRow("Between", $"{r.NegativeObject} → {r.PositiveObject}"));
        if (part.Port is not null)
        {
            Rows.Add(new C3dPropertyRow("Gap", $"{Length(part.GapM)} along {(part.AlongX ? "x" : "y")}"));
            Rows.Add(new C3dPropertyRow("Width in use", $"{Length(part.WidthM)} across the gap"));
        }
        if ((part.Refusal ?? result?.Refusal) is { } why) Rows.Add(new C3dPropertyRow("Left out", why));
        Rows.Add(new C3dPropertyRow("Place", "From the part's pads on the layout, at mid-copper height: it follows the layout, so it is not set here."));
        if (editor.IsViewOnly) return;
        _shownComponent = part.Refdes;
        IsComponentPortPage = true;
        var entry = editor.ComponentPortEntry(part.Refdes);
        ComponentZ0 = entry?.Z0 ?? "";
        ComponentWidth = entry?.WidthUm is { } w ? Spell((long)Math.Round(w * editor.Document.DbuPerMicron)) : "";
    }

    /// <summary>Enter or lost focus on Z0 or Width: blank is the default (50 Ω; the pads' shared width).</summary>
    public void CommitComponentPort()
    {
        if (!IsComponentPortPage || _shownComponent is not { } refdes) return;
        var doc = editor.Document;
        var entry = editor.ComponentPortEntry(refdes);
        string? z0 = string.IsNullOrWhiteSpace(ComponentZ0) ? null : ComponentZ0.Trim();
        double? widthUm = null;
        if (!string.IsNullOrWhiteSpace(ComponentWidth))
        {
            if (!LayoutUnits.TryParse(ComponentWidth, doc.DisplayUnit, doc.DbuPerMicron, out long dbu))
            {
                Error = $"A port's width is a length, in {LayoutUnits.Suffix(doc.DisplayUnit)} unless a unit is written; blank is the pads' shared width.";
                return;
            }
            widthUm = (double)dbu / doc.DbuPerMicron;
        }
        if (z0 == entry?.Z0 && widthUm == entry?.WidthUm) { Error = ""; return; }
        Error = editor.SetComponentPortOverride(refdes, z0, widthUm) ?? "";
    }
}
