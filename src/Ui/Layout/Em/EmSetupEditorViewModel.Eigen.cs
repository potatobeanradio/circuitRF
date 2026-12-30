// brief-em3d-23 — the panel's port-kind table, an eigenmode setup's count and target, and the modes a run
// found.
//
// NOTHING THAT AFFECTS THE ANSWER LIVES ONLY HERE (R-em-11): the table writes Ports3D (and each row's
// Z0 writes PortZ0s) and the two boxes write Eigenmode, each through the same undoable CommitEdit every
// other control uses. Both are staged text, written when a box loses focus (or the kind picker
// changes); a row that states nothing but Lumped is written as nothing (EmPort3D.IsDefault).
//
// THE TABLE LISTS EVERY PORT THE LAYOUT HAS (owner report, 2026-09-25: two ports in the layout, one
// row in the table). It was built from Ports3D alone, and a lumped port at its defaults is written as
// nothing — so a port nobody had changed had no row, and nothing said it existed. The rows are now the
// layout's port labels (PortRows, the same extraction the planar list reads) merged with any Ports3D
// entry, and the table is the ONE place a 3D setup's ports are configured: the Ports group is hidden.

using System.Collections.ObjectModel;
using System.Globalization;
using CircuitRF.Engine.Em3d;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RfCore.Data;

namespace CircuitRF.Ui.Layout.Em;

/// <summary>One row of the port-kind table, as typed.</summary>
public sealed partial class Em3dPortRow : ObservableObject
{
    /// <summary>Called when the kind picker changes: a picker has no focus-loss to commit on.</summary>
    internal Action? KindChanged { get; set; }

    [ObservableProperty] private string _port = "";

    /// <summary>True when the layout has a label for this port. A row that is only a leftover
    /// <c>.cem</c> entry — its label since deleted or renumbered — is the only kind that can be removed.</summary>
    public bool InLayout { get; init; }

    /// <summary>Why the layout's label did not resolve to a conductor, or null.</summary>
    public string? Problem { get; init; }

    public bool HasProblem => Problem is not null;

    /// <summary>The port's reference impedance, as typed (<c>EmSetup.PortZ0s</c>).</summary>
    [ObservableProperty] private string _z0Text = "50";
    [ObservableProperty] private string? _z0Error;

    public bool HasZ0Error => Z0Error is not null;

    partial void OnZ0ErrorChanged(string? value) => OnPropertyChanged(nameof(HasZ0Error));
    [ObservableProperty] private Em3dPortKind _kind = Em3dPortKind.Lumped;
    [ObservableProperty] private string _width = "";
    [ObservableProperty] private string _height = "";
    [ObservableProperty] private string _offsetUm = "";

    /// <summary>What a blank De-embed cell means: the distance the layout's own port states, µm.</summary>
    public string OffsetPlaceholder { get; init; } = "0";

    public bool IsWave => Kind == Em3dPortKind.Wave;

    /// <summary>PWL-4 R-pwl4-6 — a wave or wall port: no Return (the box's face is its other end), and a De-embed distance moving its
    /// reference plane in.</summary>
    public bool IsWaveOrWall => Kind is Em3dPortKind.Wave or Em3dPortKind.Wall;

    /// <summary>Which end of its line the layout's label sits at (the box face a wave or wall port stands on), or null.</summary>
    public CircuitRF.Engine.Mom.PlanarPortSide? Side { get; init; }

    /// <summary>The kind before the last change: a face switches together only between Wave and Wall.</summary>
    internal Em3dPortKind PreviousKind { get; private set; } = Em3dPortKind.Lumped;

    /// <summary>brief-dfr28-4 R-dfr28-4-5 — the Return column's rows: Automatic, then the technology's conductor layers.
    /// The view model's one list, shared by every row.</summary>
    public IReadOnlyList<EmReturnPlaneChoice> ReturnChoices { get; init; } = [];

    /// <summary>The port's return: Automatic (the empty name) walks the artwork; a layer states it. A wave port has none —
    /// its two conductors come from the air box's face — so its cell is empty.</summary>
    [ObservableProperty] private EmReturnPlaneChoice? _returnChoice;

    /// <summary>The stated return layer, or null for Automatic.</summary>
    public string? ReturnName => ReturnChoice?.Name is { Length: > 0 } n ? n : null;

    partial void OnReturnChoiceChanged(EmReturnPlaneChoice? value) => KindChanged?.Invoke();

    partial void OnKindChanging(Em3dPortKind value) => PreviousKind = Kind;

    partial void OnKindChanged(Em3dPortKind value)
    {
        OnPropertyChanged(nameof(IsWave));
        OnPropertyChanged(nameof(IsWaveOrWall));
        KindChanged?.Invoke();
    }
}

/// <summary>One mode a run found, as the panel's table shows it.</summary>
public sealed record Em3dModeRow(string Mode, string FrequencyGHz, string Q, string QUnloaded, string Where);

public sealed partial class EmSetupEditorViewModel
{
    /// <summary>brief-dfr28-4 R-dfr28-4-5 — the label of the Return column's first row: the port walks the artwork.</summary>
    public const string AutomaticPortReturn = "Automatic";

    public const string Port3DReturnTip =
        "Which plane the port's sheet returns through. Automatic walks down and up from the port through the layout " +
        "and takes the nearer plane with metal under it, a ground-reference one first. State a layer for a port whose " +
        "return is another — a stripline that references the plane above. A wave port has none: its return is the air " +
        "box's face.";

    /// <summary>The Return column's rows, one list for every row: Automatic, the technology's conductor layers (a
    /// ground reference marked), and any layer a port states that the technology does not have.</summary>
    public ObservableCollection<EmReturnPlaneChoice> Port3DReturnChoices { get; } = [new("", AutomaticPortReturn)];

    /// <summary>The kinds a 3D port can be.</summary>
    public static IReadOnlyList<Em3dPortKind> Port3DKindChoices { get; } = [Em3dPortKind.Lumped, Em3dPortKind.Wave, Em3dPortKind.Wall];

    /// <summary>PWL-4 R-pwl4-6 — what the last kind change did to the rest of its face, under the table (kept when empty).</summary>
    [ObservableProperty] private string _port3DKindNote = "";

    /// <summary>The port-kind table's rows.</summary>
    public ObservableCollection<Em3dPortRow> Port3DRows { get; } = [];

    /// <summary>The layout's port numbers as the 3D generator numbers its labels (<c>EmPortExtraction.NumberPorts</c> over
    /// <c>EmComponentPorts.Collect</c>), read off the artwork at each refresh — independent of whether the planar or
    /// cross-section extraction accepts the board.</summary>
    private HashSet<int> _labelledPortNumbers = [];

    [ObservableProperty] private string _eigenCountText = "";
    [ObservableProperty] private string _eigenTargetText = "";
    [ObservableProperty] private string? _eigenFieldError;

    /// <summary>The modes of the last eigenmode run of this setup, in this session.</summary>
    public ObservableCollection<Em3dModeRow> EigenmodeRows { get; } = [];

    /// <summary>True once a run has filled the mode table.</summary>
    public bool HasEigenmodeRows => EigenmodeRows.Count > 0;

    /// <summary>True when the port-kind table is shown: a 3D setup that is driven or eigenmode.</summary>
    public bool IsPortKindSetup => Is3DSetup && !IsStaticSetup && !IsEmbedded;   // brief-em3d-49: a .c3d port carries its own kind and Z0

    /// <summary>True when the eigenmode boxes are shown.</summary>
    public bool IsEigenmodeSetup => Is3DSetup && Problem3DChoice.Value == Em3dProblemType.Eigenmode;

    /// <summary>The placeholder of the count box: the default.</summary>
    public static string EigenDefaultCount { get; } = EmEigenmode3D.DefaultCount.ToString(CultureInfo.InvariantCulture);

    public const string Port3DKindTip =
        "Lumped: a sheet between the line and its return with the port's Z0 across it. Wave: a region of the air " +
        "box's face, measured in the line's own field — no series parasitic, but the line must run to the layout's " +
        "edge. Both solvers build one, except that openEMS cannot feed a hollow waveguide and Palace cannot give a " +
        "port with several terminals. Wall: the line is fed across a small gap from the air box's face, made a PEC wall, " +
        "and line standards solved first calibrate the gap and the wall out (Palace, EMerge and openEMS). One face carries " +
        "wave ports or wall ports, so a face's rows switch together; lumped ports mix with either.";

    private void RaiseEigenVisibility()
    {
        OnPropertyChanged(nameof(IsPortKindSetup));
        OnPropertyChanged(nameof(IsFacePortSetup));
        OnPropertyChanged(nameof(IsEigenmodeSetup));
        OnPropertyChanged(nameof(IsSarSetup));
        RaisePlaneWaveVisibility();
    }

    private void SyncEigenFields()
    {
        RebuildPort3DRows();
        EigenCountText  = Working.Eigenmode?.Count?.ToString(CultureInfo.InvariantCulture) ?? "";
        EigenTargetText = Working.Eigenmode?.TargetGHz?.ToString("R", CultureInfo.InvariantCulture) ?? "";
        EigenFieldError = null;
        RaiseEigenVisibility();
    }

    /// <summary>One row per port the layout labels, plus one per Ports3D entry naming a port it does
    /// not, in port order. Called whenever either side changes: a snapshot applied, or the layout's
    /// ports re-extracted.</summary>
    private void RebuildPort3DRows()
    {
        foreach (var r in Port3DRows) r.KindChanged = null;
        Port3DRows.Clear();
        // A stated layer the list lacks keeps a row, or the combo would read Automatic and the next commit would clear the
        // setting: "not in this technology" once a technology has been read, the bare name before.
        foreach (var stated in Working.Ports3D.Select(p => p.Return).OfType<string>().Where(r => r.Length > 0).Distinct())
            if (!Port3DReturnChoices.Any(c => c.Name == stated))
                Port3DReturnChoices.Add(new EmReturnPlaneChoice(
                    stated, Port3DReturnChoices.Any(c => c.Name.Length > 0) ? $"{stated}  — not in this technology" : stated));
        var numbers = new SortedSet<int>(PortRows.Select(r => r.PortNumber).Where(n => n > 0));
        numbers.UnionWith(_labelledPortNumbers);
        numbers.UnionWith(Working.Ports3D.Select(p => p.Port));
        foreach (int n in numbers)
        {
            var layout = PortRows.FirstOrDefault(r => r.PortNumber == n);
            var saved  = Working.Ports3D.LastOrDefault(p => p.Port == n) ?? new EmPort3D(n);
            Port3DRows.Add(Row(saved, layout is not null || _labelledPortNumbers.Contains(n), layout?.Problem));
        }
        RebuildFacePortRows();      // PWL-4 R-pwl4-6b — the embedded table follows the same snapshot
    }

    private Em3dPortRow Row(EmPort3D p, bool inLayout, string? problem) => new()
    {
        Port = p.Port.ToString(CultureInfo.InvariantCulture),
        InLayout = inLayout,
        Problem = problem,
        Z0Text = FormatComplexOhms(Working.ResolvePortZ0(p.Port - 1)),
        Kind = p.Kind,
        Width = p.WidthFactor?.ToString("R", CultureInfo.InvariantCulture) ?? "",
        Height = p.HeightFactor?.ToString("R", CultureInfo.InvariantCulture) ?? "",
        OffsetUm = p.OffsetUm?.ToString("R", CultureInfo.InvariantCulture) ?? "",
        OffsetPlaceholder = EmPlaneShifts.LabelUm(_lastPlanarPortRows?.FirstOrDefault(r => r.Number == p.Port)?.Label, _planeShiftUnits.Dbu).ToString("0.###", CultureInfo.InvariantCulture),
        ReturnChoices = Port3DReturnChoices,
        ReturnChoice = Port3DReturnChoices.FirstOrDefault(c => c.Name == (p.Return ?? "")) ?? Port3DReturnChoices[0],
        Side = _lastPlanarPortRows?.FirstOrDefault(r => r.Number == p.Port)?.Port?.Side,
        KindChanged = () => Port3DKindChanged(p.Port),
    };

    /// <summary>PWL-4 R-pwl4-6 — a row made Wave or Wall takes every other wave or wall row at the same end of its line with it (one
    /// box face carries one kind), in one undo entry; the note under the table names each row that switched.</summary>
    private void Port3DKindChanged(int number)
    {
        if (_suppressCommit) return;
        var row = Port3DRows.FirstOrDefault(r => r.Port == number.ToString(CultureInfo.InvariantCulture));
        var switched = new List<string>();
        if (row is { IsWaveOrWall: true, Side: { } side } && row.PreviousKind is Em3dPortKind.Wave or Em3dPortKind.Wall)
        {
            _suppressCommit = true;
            try
            {
                foreach (var other in Port3DRows.Where(r => r != row && r.Side == side && r.IsWaveOrWall && r.Kind != row.Kind))
                {
                    other.Kind = row.Kind;
                    switched.Add(other.Port);
                }
            }
            finally { _suppressCommit = false; }
        }
        RaiseWallSwitch();
        Port3DKindNote = switched.Count == 0 ? ""
            : $"Port{(switched.Count == 1 ? "" : "s")} {string.Join(", ", switched)} switched to {row!.Kind} with port {number}: one face carries one kind.";
        CommitPorts3D();
    }

    /// <summary>brief-dfr28-4 R-dfr28-4-5 — the Return column's rows from <paramref name="tech"/>, in place, then every
    /// row's selection again: a combo whose items were replaced has dropped it.</summary>
    private void BuildPort3DReturnChoices(Technology tech)
    {
        // brief-dfr34-1 — the same rows a 3D view's port Properties offers, the coplanar return last.
        var rows = EmPortReturnChoices.Of(tech).Select(c => new EmReturnPlaneChoice(c.Name, c.Display)).ToList();
        if (rows.Select(r => r.Display).SequenceEqual(Port3DReturnChoices.Select(r => r.Display))) return;
        Port3DReturnChoices.Clear();
        foreach (var r in rows) Port3DReturnChoices.Add(r);
        RebuildPort3DRows();
    }

    /// <summary>Writes the table as it now reads: one undoable edit, or none when nothing changed. A row
    /// whose port is not a whole number, or whose number is not a positive number, is left in the table
    /// with the message, and nothing is written.</summary>
    public void CommitPorts3D()
    {
        if (_suppressCommit) return;
        var list = new List<EmPort3D>();
        foreach (var r in Port3DRows)
        {
            if (r.Port.Trim().Length == 0) continue;
            if (!int.TryParse(r.Port.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) || n < 1)
            {
                EigenFieldError = $"'{r.Port}' is not a port number.";
                return;
            }
            double? width = Num(r.Width), height = Num(r.Height), offset = Num(r.OffsetUm);
            if (width is double.NaN || height is double.NaN || offset is double.NaN)
            {
                EigenFieldError = $"Port {n}'s width, height and De-embed distance must be numbers, or blank for the default.";
                return;
            }
            var entry = new EmPort3D(n, r.Kind, width, height, offset, r.IsWaveOrWall ? null : r.ReturnName);
            if (!entry.IsDefault) list.Add(entry);
        }
        EigenFieldError = null;
        var before = SnapshotJson();
        Working.Ports3D = list;
        if (SnapshotJson() == before) return;
        CommitEdit(before, "Change 3D port kinds");
    }

    /// <summary>Writes the eigenmode count and target; blank is the default.</summary>
    public void CommitEigenmode()
    {
        if (_suppressCommit) return;
        int? count = null;
        if (EigenCountText.Trim().Length > 0)
        {
            if (!int.TryParse(EigenCountText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int c) || c < 1)
            {
                EigenFieldError = "The mode count is a whole number, at least 1.";
                return;
            }
            count = c;
        }
        double? target = Num(EigenTargetText);
        if (target is double.NaN || target <= 0)
        {
            EigenFieldError = "The target is a positive frequency in GHz, or blank for the sweep's start.";
            return;
        }
        EigenFieldError = null;
        var before = SnapshotJson();
        Working.Eigenmode = new EmEigenmode3D(count, target, Working.Eigenmode?.StopGHz) is var said && said == new EmEigenmode3D() ? null : said;
        if (SnapshotJson() == before) return;
        CommitEdit(before, "Change eigenmode settings");
    }

    /// <summary>Writes one row's reference impedance — the same <c>PortZ0s</c> slot the planar list's
    /// row writes, which is what a 3D run reads (<c>EmSetup.ResolvePortZ0</c>).</summary>
    public void CommitPort3DZ0(Em3dPortRow row)
    {
        if (!int.TryParse(row.Port, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n)) return;
        CommitPortZ0Slot(n, row.Z0Text, e => row.Z0Error = e);
    }

    /// <summary>Removes a leftover entry: a row whose port the layout no longer labels.</summary>
    [RelayCommand]
    private void RemovePort3D(Em3dPortRow? row)
    {
        if (row is null || row.InLayout || !Port3DRows.Remove(row)) return;
        row.KindChanged = null;
        CommitPorts3D();
    }

    /// <summary>
    /// brief-em3d-23 R-em3d23-4c — the modes of a finished eigenmode run, for the panel's table: mode, f,
    /// Q, Q with the ports' loading removed, and the region holding most of the mode's electric energy.
    /// </summary>
    public void AdoptEigenmodes(DataSet data)
    {
        EigenmodeRows.Clear();
        OnPropertyChanged(nameof(HasEigenmodeRows));
        if (!data.Cubes.TryGetValue(Em3dEigenResult.FrequencyCube, out var f) ||
            !data.Cubes.TryGetValue(Em3dEigenResult.QCube, out var q)) return;
        data.Cubes.TryGetValue(Em3dEigenResult.UnloadedQCube, out var qu);
        data.Cubes.TryGetValue(Em3dEigenResult.ParticipationCube, out var part);
        var inv = CultureInfo.InvariantCulture;
        string Q(double v) => double.IsPositiveInfinity(v) ? "lossless" : double.IsNaN(v) ? "—" : v.ToString("0.0", inv);
        for (int i = 0; i < f.Axes[0].Length; i++)
        {
            string where = "";
            if (part?.Axes[1].Labels is { } names)
            {
                int n = names.Length, best = 0;
                for (int k = 1; k < n; k++) if (part.RealValues[i * n + k] > part.RealValues[i * n + best]) best = k;
                where = $"{names[best]} ({(100 * part.RealValues[i * n + best]).ToString("0", inv)} %)";
            }
            EigenmodeRows.Add(new Em3dModeRow(((int)f.Axes[0].Values[i]).ToString(inv),
                (f.RealValues[i] / 1e9).ToString("0.000000", inv), Q(q.RealValues[i]),
                qu is null ? "" : Q(qu.RealValues[i]), where));
        }
        OnPropertyChanged(nameof(HasEigenmodeRows));
    }

    /// <summary>Blank is null (the default); a number is itself; anything else NaN.</summary>
    private static double? Num(string text)
        => text.Trim().Length == 0 ? null
         : NumericText.TryParseDouble(text.Trim(), out double v) ? v : double.NaN;
}
