using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using CircuitRF.Ui.ViewModels;
using CircuitRF.WBond;
using CommunityToolkit.Mvvm.ComponentModel;

namespace CircuitRF.Ui.WBond;

/// <summary>
/// The Properties Inspector's wire context (wbond.md §6.9): everything about ONE selected wire —
/// its group, diameter, material, and an editable list of its own coordinates.
///
/// <para><b>Shown only for a single wire</b>, whole or partially selected. Two wires have no shared
/// coordinate list to edit, and blanking every differing field would leave a panel that shows almost
/// nothing — the toolbar and the profile menu are where multi-wire edits live.</para>
///
/// <para><b>It works from EITHER view.</b> The layout canvas and the profile canvas both write the
/// same <c>WBondViewModel.Selection</c>, so this panel follows a wire picked in either without
/// knowing which one did the picking.</para>
///
/// <para><b>Coordinates update live during a drag, and that needs no drag-override machinery here.</b>
/// Unlike the layout editor — where a drag previews through <c>Overlay.DragOverrides</c> and the model
/// is untouched until release — a wBond drag mutates the wire's points in place and raises
/// <c>ReadoutChanged</c> every frame. Refreshing on that event is the whole of it.</para>
///
/// <para>The row machinery deliberately mirrors <c>LayoutShapePropertiesViewModel</c>'s vertex list:
/// a <see cref="LazyIndexedList{T}"/> so a long wire materialises only the rows on screen, and rows
/// refreshed IN PLACE (never a rebuilt collection) while the point count is unchanged, so a drag
/// cannot thrash scroll position or steal focus from a field being typed into.</para>
///
/// <para><b>The picker lists are CACHED, and notified only when their contents change.</b> This is a
/// crash fix, not an optimisation. <c>ItemsSource</c> is bound to <see cref="AvailableGroups"/>, and a
/// ComboBox whose item list is replaced re-resolves — and re-raises — its selection. So a property
/// notification that hands out a freshly allocated list every time closes a cycle through the view:
/// <c>Refresh</c> → <c>AvailableGroups</c> changed → <c>ItemsSource</c> replaced → <c>SelectionChanged</c>
/// → <c>CommitGroup</c> → <c>Refresh</c>. Since <see cref="Refresh"/> runs on every selection change,
/// merely CLICKING A WIRE entered that cycle and overflowed the stack. Two things close it: the lists
/// below are stable references, and <see cref="CommitGroup"/> does nothing at all — not even a refresh —
/// when the wire is already in the named group.</para>
/// </summary>
public sealed partial class WBondWirePropertiesViewModel : ObservableObject
{
    private WBondViewModel? _vm;
    private int _wireIndex = -1;
    private int _pointCount = -1;
    private string? _focusedField;
    private LazyIndexedList<WireVertexRowViewModel>? _rowsBacking;

    /// <summary>
    /// What the Properties Inspector says with nothing selected (owner, 2026-08-16) — the panel's
    /// resting state, phrased as the thing to do rather than as the thing that is absent.
    /// </summary>
    public const string NothingSelectedMessage = "Select objects to inspect.";

    [ObservableProperty] private bool _isEmptyState = true;
    [ObservableProperty] private string _emptyMessage = NothingSelectedMessage;

    [ObservableProperty] private string _groupName = "";
    [ObservableProperty] private string _wireSummary = "";

    [ObservableProperty] private string _loopHeightText = "";
    [ObservableProperty] private string? _loopHeightError;
    public bool HasLoopHeightError => LoopHeightError is not null;

    [ObservableProperty] private string _spanText = "";
    [ObservableProperty] private string? _spanError;
    public bool HasSpanError => SpanError is not null;

    [ObservableProperty] private string _diameterText = "";
    [ObservableProperty] private string? _diameterError;
    public bool HasDiameterError => DiameterError is not null;

    [ObservableProperty] private string _material = "";

    // ── The 3D model's fields (brief-em3d-4 R-em3d4-1d). Kernel W reads none of them. ──────────────

    private static readonly string[] CrossSectionNames = Enum.GetNames<WireCrossSection>();
    private static readonly string[] BondStyleNames = Enum.GetNames<BondStyle>();

    /// <summary>The cross-section choices. A stable reference, for the reason the class remarks give.</summary>
    public IReadOnlyList<string> CrossSections => CrossSectionNames;

    /// <summary>The bond-style choices, shared by both ends.</summary>
    public IReadOnlyList<string> BondStyles => BondStyleNames;

    [ObservableProperty] private string _crossSection = nameof(WireCrossSection.Hexagon);

    /// <summary>What the two ends of the selected wires' array stand on (<see cref="WireArray.StartLanding"/>).</summary>
    public WBondLandingRow Landing => _landing ??= new WBondLandingRow((end, landing, nm) =>
    {
        if (_vm is null || _landingArray < 0) return;
        _vm.SetGroupLanding(_landingArray, end, landing, nm);
        Refresh();
    }, () =>
    {
        if (_vm is null || _landingArray < 0) return "";
        string note = _vm.SetGroupLandingFromLayout(_landingArray);
        Refresh();
        return note;
    });

    private WBondLandingRow? _landing;
    private int _landingArray = -1;

    /// <summary>Whether every selected wire is of one array, whose landings can then be set.</summary>
    [ObservableProperty] private bool _hasLanding;

    /// <summary>Whether this wire's group follows the bond pads its feet are on (<see cref="WireArray.FollowPads"/>).</summary>
    [ObservableProperty] private bool _followPads = true;
    [ObservableProperty] private string _startBond = nameof(BondStyle.Wedge);
    [ObservableProperty] private string _endBond = nameof(BondStyle.Wedge);

    /// <summary>This wire's own foot length; blank means it defers to its array, then the assembly
    /// process's default.</summary>
    [ObservableProperty] private string _footLengthText = "";
    [ObservableProperty] private string? _footLengthError;
    public bool HasFootLengthError => FootLengthError is not null;

    private string[] _materialsCache = [];
    private string[] _groupsCache = [];

    /// <summary>The materials a wire may be set to — a closed set, so a typo is not possible.</summary>
    public IReadOnlyList<string> Materials => _materialsCache;

    /// <summary>
    /// Chosen when the user wants a group that does not exist yet. The VIEW recognises it and prompts
    /// for a name — a combo cannot offer a value nobody has typed, and making the user create the
    /// group elsewhere first would be a detour.
    /// </summary>
    public const string NewGroupSentinel = "New Group Name…";

    /// <summary>Every existing group, plus the "new group" entry, for the group picker.</summary>
    public IReadOnlyList<string> AvailableGroups => _groupsCache;

    /// <summary>
    /// Re-reads a picker's item list, and raises its change notification ONLY if the contents differ.
    /// Handing the same reference back is what stops a bound ComboBox rebuilding — and re-raising its
    /// selection — on every refresh; see the class remarks for the crash that caused.
    /// </summary>
    private void SyncList(ref string[] cache, string propertyName, IEnumerable<string> live)
    {
        string[] next = _vm is null ? [] : [.. live];
        if (cache.AsSpan().SequenceEqual(next)) return;

        cache = next;
        OnPropertyChanged(propertyName);
    }

    private void SyncMaterialsList() =>
        SyncList(ref _materialsCache, nameof(Materials),
                 _vm?.Design.MaterialChoices() ?? []);

    private void SyncGroupsList() =>
        SyncList(ref _groupsCache, nameof(AvailableGroups),
                 (_vm?.Design.Arrays.Select(a => a.Name) ?? []).Append(NewGroupSentinel));

    /// <summary>One row per point. Never replaced while the point count is unchanged.</summary>
    public LazyIndexedList<WireVertexRowViewModel>? VertexRows { get; private set; }

    /// <summary>The unit every length in this panel is shown and parsed in.</summary>
    public WBondUnit Unit => _vm?.DisplayUnit ?? WBondUnit.Mil;

    internal WBondViewModel? Editor => _vm;

    // ---------------------------------------------------------------- context

    /// <summary>Binds to a document's editor, or clears the panel when passed null.</summary>
    public void SetContext(WBondViewModel? vm)
    {
        if (ReferenceEquals(_vm, vm)) { Refresh(); return; }

        if (_vm is not null)
        {
            _vm.PropertyChanged -= OnVmPropertyChanged;
            _vm.ReadoutChanged -= Refresh;
        }

        _vm = vm;

        if (_vm is not null)
        {
            _vm.PropertyChanged += OnVmPropertyChanged;

            // The live-during-drag channel: a wBond drag mutates points and raises this every frame.
            _vm.ReadoutChanged += Refresh;
        }

        SyncMaterialsList();
        Refresh();
    }

    private void OnVmPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(WBondViewModel.Selection) or nameof(WBondViewModel.DisplayUnit))
            Refresh();
    }

    /// <summary>
    /// How many wires the selection touches — what the multi-wire message counts, and what decides
    /// whether the regroup button is offered at all.
    /// </summary>
    [ObservableProperty] private int _selectedWireCount;

    /// <summary>
    /// How many DIFFERENT groups those wires come from (owner, 2026-08-17). It is the number that
    /// says whether a regroup would merge anything: "12 wires selected from 1 group" is a rename,
    /// "12 wires selected from 3 groups" is a merge, and the two are worth telling apart before the
    /// dialog opens.
    /// </summary>
    [ObservableProperty] private int _selectedGroupCount;

    /// <summary>Whether the selected wires are locked in place; null when some are and some are not.</summary>
    [ObservableProperty] private bool? _wiresLocked;

    public bool HasSelectedWires => SelectedWireCount > 0;

    /// <summary>
    /// Whether the regroup button is shown — <b>only for a selection of TWO OR MORE</b> (owner,
    /// 2026-08-17).
    ///
    /// <para>For a single wire the Group combo directly above it already moves that wire, so the
    /// button was a second control for the same edit, one of them opening a modal to do it. It stays
    /// in the MULTI-wire state, where the rest of the panel is empty and the combo does not apply:
    /// regrouping is normally done to a marquee-full of wires at once.</para>
    /// </summary>
    public bool CanGroupWires => SelectedWireCount > 1;

    partial void OnSelectedWireCountChanged(int value)
    {
        OnPropertyChanged(nameof(CanGroupWires));
        OnPropertyChanged(nameof(HasSelectedWires));
    }

    /// <summary>Re-reads everything from the model. Cheap, and safe to call per drag frame.</summary>
    public void Refresh()
    {
        // Groups can be created by an edit here, so the picker's own list is re-read each refresh —
        // it depends on the design, not on the selection, so it is read before the empty-state exits.
        SyncGroupsList();

        if (_vm is null) { HasLanding = false; SelectedWireCount = 0; SelectedGroupCount = 0; SetEmpty("No wBond document."); return; }

        var touched = _vm.Selection.TouchedWires();
        SelectedWireCount = touched.Count;
        SelectedGroupCount = touched.Select(i => GroupOf(i) ?? "").Distinct(StringComparer.Ordinal).Count();
        var allWires = _vm.Design.AllWires().ToList();
        var locks = touched.Where(i => i >= 0 && i < allWires.Count).Select(i => allWires[i].Locked).Distinct().ToList();
        WiresLocked = locks.Count == 1 ? locks[0] : (bool?)null;

        var arrays = touched.Where(i => i >= 0 && i < allWires.Count).Select(i => _vm.Design.Arrays.FindIndex(a => a.Wires.Contains(allWires[i]))).Distinct().ToList();
        _landingArray = arrays.Count == 1 ? arrays[0] : -1;
        HasLanding = _landingArray >= 0;
        Landing.CanReadLayout = _vm.ReadLandings is not null && _vm.Design.GroundPlane.Enabled;
        if (HasLanding) Landing.Pull(_vm.Design, _vm.Design.Arrays[_landingArray], _vm.Design.GroundPlane.Enabled, Unit);

        // Nothing selected is the RESTING state of this panel, not a near-miss, so it says what to do
        // rather than what is missing (owner, 2026-08-16). "Select a single wire" is kept for the one
        // case that IS a near-miss — a wire the panel cannot describe — where the word "single" is
        // the whole of the information.
        if (touched.Count == 0) { SetEmpty(NothingSelectedMessage); return; }

        // A multi-wire selection states BOTH counts (owner, 2026-08-17): the wires are what the next
        // command acts on, and the group count is what says whether it would merge anything. It no
        // longer says "select a single wire" — the button underneath is the thing to do here.
        if (touched.Count > 1) { SetEmpty(MultiSelectionMessage(touched.Count, SelectedGroupCount)); return; }

        int index = touched.First();
        var wire = _vm.Design.AllWires().ElementAtOrDefault(index);
        if (wire is null || wire.Points.Count < 2) { SetEmpty("Select a single wire."); return; }

        IsEmptyState = false;
        _wireIndex = index;

        GroupName = GroupOf(index) ?? "";
        Material = wire.Material;
        CrossSection = (wire.CrossSection ?? WireCrossSection.Hexagon).ToString();
        StartBond = (wire.StartBond ?? BondStyle.Wedge).ToString();
        EndBond = (wire.EndBond ?? BondStyle.Wedge).ToString();
        FollowPads = _vm.Design.Arrays.FirstOrDefault(a => a.Wires.Contains(wire))?.FollowPads ?? true;
        if (_focusedField != "FootLength")
            FootLengthText = wire.FootLengthNm is { } foot ? Format(foot) : "";

        WireSummary = (wire.StartPad?.Pad ?? _vm.LandingAt?.Invoke(wire.Points[0]), wire.EndPad?.Pad ?? _vm.LandingAt?.Invoke(wire.Points[^1]))
                          is var (from, to) && (from ?? to) is not null
            ? $"{wire.Points.Count} points, {from ?? "—"} to {to ?? "—"}"
            : $"{wire.Points.Count} points";

        if (_focusedField != "LoopHeight") LoopHeightText = Format(wire.LoopHeightNm);
        if (_focusedField != "Span")
            SpanText = Format((long)Math.Round(wire.SpanMetres() * WBondUnits.NmPerMetre));
        if (_focusedField != "Diameter") DiameterText = Format(wire.DiameterNm);

        RebuildOrRefreshRows(wire);
    }

    /// <summary>
    /// What a multi-wire selection says: how many wires, and how many groups they come from.
    /// Public so the wording is stated once and asserted once.
    /// </summary>
    public static string MultiSelectionMessage(int wires, int groups) =>
        $"{wires} wires selected from {groups} {(groups == 1 ? "group" : "groups")}";

    private void SetEmpty(string message)
    {
        IsEmptyState = true;
        EmptyMessage = message;

        // Cleared, not left standing. A stale name is how the group combo came back BLANK on a later
        // click (owner, 2026-08-17): selecting a wire in the same group as the last one re-set
        // GroupName to the value it already held, which raises no notification — so the view was
        // never told to put the combo back after an item-list rebuild had dropped its selection.
        GroupName = "";

        _wireIndex = -1;
        _pointCount = -1;
        VertexRows = null;
        _rowsBacking = null;
        OnPropertyChanged(nameof(VertexRows));
    }

    /// <summary>The array a flat wire index belongs to.</summary>
    private string? GroupOf(int flatIndex)
    {
        int flat = 0;
        foreach (var array in _vm!.Design.Arrays)
        {
            foreach (var _ in array.Wires)
            {
                if (flat == flatIndex) return array.Name;
                flat++;
            }
        }
        return null;
    }

    // ---------------------------------------------------------------- rows

    /// <summary>
    /// Rebuilds the row collection only when the POINT COUNT changes; otherwise refreshes the rows
    /// already on screen in place.
    ///
    /// <para>Replacing the collection on every drag frame would reset scroll position and destroy the
    /// text box the user is typing into — the same reason the layout editor's vertex list is built
    /// this way.</para>
    /// </summary>
    private void RebuildOrRefreshRows(Wire wire)
    {
        if (wire.Points.Count != _pointCount || _rowsBacking is null)
        {
            _pointCount = wire.Points.Count;
            _rowsBacking = new LazyIndexedList<WireVertexRowViewModel>(
                _pointCount, i => new WireVertexRowViewModel(this, i));
            VertexRows = _rowsBacking;
            OnPropertyChanged(nameof(VertexRows));
            return;
        }

        foreach (int i in _rowsBacking.MaterializedIndices.ToList())
            _rowsBacking[i].RefreshFromWire();
    }

    /// <summary>Fills one row from the live wire, skipping whichever field has focus.</summary>
    internal void PopulateRow(WireVertexRowViewModel row)
    {
        if (CurrentWire() is not { } wire) return;
        if (row.PointIndex < 0 || row.PointIndex >= wire.Points.Count) return;

        var p = wire.Points[row.PointIndex];

        if (_focusedField != row.FieldKeyX) row.XText = Format(p.X);
        if (_focusedField != row.FieldKeyY) row.YText = Format(p.Y);
        if (_focusedField != row.FieldKeyZ) row.ZText = Format(p.Z);

        // The feet are what a wire lands on; naming them stops a user moving one by accident while
        // meaning to reshape the loop.
        row.RoleText = row.PointIndex == 0 ? "in"
                     : row.PointIndex == wire.Points.Count - 1 ? "out"
                     : "";
    }

    /// <summary>Commits one coordinate of one point.</summary>
    internal void CommitVertex(WireVertexRowViewModel row, char axis, string text)
    {
        if (_vm is null || CurrentWire() is not { } wire) return;
        if (row.PointIndex < 0 || row.PointIndex >= wire.Points.Count) return;

        if (!WBondUnits.TryParseLength(text, Unit, out long value))
        {
            row.Error = "Invalid value";
            return;
        }

        row.Error = null;

        var p = wire.Points[row.PointIndex];
        var updated = axis switch
        {
            'x' => new Point3(value, p.Y, p.Z),
            'y' => new Point3(p.X, value, p.Z),
            _ => new Point3(p.X, p.Y, value),
        };

        if (updated == p) return;   // no-change short-circuit: no undo entry for a re-typed value

        _vm.SetWirePoint(_wireIndex, row.PointIndex, updated);
        Refresh();
    }

    internal void RevertVertex(WireVertexRowViewModel row)
    {
        row.Error = null;
        PopulateRow(row);
    }

    // ---------------------------------------------------------------- fields

    public void SetFocusedField(string? key) => _focusedField = key;

    public void CommitDiameter(string text)
    {
        if (_vm is null || _wireIndex < 0) return;

        if (!WBondUnits.TryParseLength(text, Unit, out long nm) || nm <= 0)
        {
            DiameterError = "Not a positive length.";
            OnPropertyChanged(nameof(HasDiameterError));
            return;
        }

        DiameterError = null;
        OnPropertyChanged(nameof(HasDiameterError));

        _vm.SetWireDiameter(_wireIndex, nm);
        Refresh();
    }

    /// <summary>
    /// Sets this wire's loop height. <b>Detaches it from a shared profile</b> — see
    /// <c>WBondViewModel.SetWireLoopHeight</c> for why that is the honest outcome rather than
    /// silently editing the shape every other wire in the group follows.
    /// </summary>
    public void CommitLoopHeight(string text)
    {
        if (_vm is null || _wireIndex < 0) return;

        if (!WBondUnits.TryParseLength(text, Unit, out long nm) || nm <= 0)
        {
            LoopHeightError = "Not a positive length.";
            return;
        }

        // A loop height below the wire's own foot drop is unachievable by any shape — say so rather
        // than accepting the number and quietly producing a different one.
        if (CurrentWire() is { } wire && nm < wire.FootDropNm)
        {
            LoopHeightError =
                $"Below this wire's own foot drop ({Format(wire.FootDropNm)} {WBondUnits.Suffix(Unit)}); " +
                "a straight wire already measures that much.";
            return;
        }

        LoopHeightError = null;
        _vm.SetWireLoopHeight(_wireIndex, nm);
        Refresh();
    }

    /// <summary>Sets this wire's foot-to-foot span; the output foot moves, the input foot stays put.</summary>
    public void CommitSpan(string text)
    {
        if (_vm is null || _wireIndex < 0) return;

        if (!WBondUnits.TryParseLength(text, Unit, out long nm) || nm <= 0)
        {
            SpanError = "Not a positive length.";
            return;
        }

        SpanError = null;
        _vm.SetWireSpan(_wireIndex, nm);
        Refresh();
    }

    /// <summary>
    /// Moves this wire into <paramref name="groupName"/>, creating that group when the name is new.
    ///
    /// <para><b>A commit to the group the wire is already in does nothing — not even a refresh.</b>
    /// The combo re-raises <c>SelectionChanged</c> whenever its item list is rebuilt, so a refresh here
    /// would feed straight back into this method; the earlier "calling it again is harmless" comment
    /// was wrong, and that feedback path is what overflowed the stack on a plain wire click. Mirrors
    /// <see cref="CommitMaterial"/>'s guard.</para>
    /// </summary>
    public void CommitGroup(string? groupName)
    {
        if (_vm is null || _wireIndex < 0) return;
        if (string.IsNullOrWhiteSpace(groupName)) return;
        if (groupName == NewGroupSentinel) return;   // the view resolves this to a real name first

        if (string.Equals(GroupOf(_wireIndex), groupName.Trim(), StringComparison.OrdinalIgnoreCase))
            return;

        // MoveWireToGroup re-points the selection to the wire's new flat index, and that raises
        // Selection -> Refresh; refreshing again keeps the panel correct if the move was refused.
        _vm.MoveWireToGroup(_wireIndex, groupName);
        Refresh();
    }

    public void CommitMaterial(string? name)
    {
        if (_vm is null || _wireIndex < 0 || string.IsNullOrWhiteSpace(name)) return;
        if (CurrentWire()?.Material == name) return;

        _vm.SetWireMaterial(_wireIndex, name);
        Refresh();
    }

    public void CommitFollowPads(bool follow)
    {
        if (_vm is null || _wireIndex < 0) return;
        _vm.SetGroupFollowPads(_wireIndex, follow);
        Refresh();
    }

    /// <summary>Locks or unlocks every selected wire, as one undo step.</summary>
    public void CommitLocked(bool locked)
    {
        if (_vm is null) return;
        if (_vm.SetWiresLocked(_vm.Selection.TouchedWires(), locked) > 0) Refresh();
    }

    public void CommitCrossSection(string? name)
    {
        if (_vm is null || _wireIndex < 0 || !Enum.TryParse<WireCrossSection>(name, out var section)) return;
        // The default is stored as null, so a file that never chose one keeps omitting it.
        _vm.SetWireCrossSection(_wireIndex, section == WireCrossSection.Hexagon ? null : section);
        Refresh();
    }

    public void CommitBond(bool start, string? name)
    {
        if (_vm is null || _wireIndex < 0 || !Enum.TryParse<BondStyle>(name, out var style)) return;
        _vm.SetWireBond(_wireIndex, start, style == BondStyle.Wedge ? null : style);
        Refresh();
    }

    /// <summary>Sets this wire's own foot length. Blank clears it, so the array's or the process's applies.</summary>
    public void CommitFootLength(string text)
    {
        if (_vm is null || _wireIndex < 0) return;

        long? nm = null;
        if (!string.IsNullOrWhiteSpace(text))
        {
            if (!WBondUnits.TryParseLength(text, Unit, out long parsed) || parsed <= 0)
            {
                FootLengthError = "Not a positive length (blank uses the array's or the process's).";
                return;
            }
            nm = parsed;
        }

        FootLengthError = null;
        _vm.SetWireFootLength(_wireIndex, nm);
        Refresh();
    }

    private Wire? CurrentWire() =>
        _vm is null || _wireIndex < 0 ? null : _vm.Design.AllWires().ElementAtOrDefault(_wireIndex);

    internal string Format(long nm) =>
        WBondUnits.FromNm(nm, Unit).ToString("0.####", CultureInfo.InvariantCulture);

    partial void OnDiameterErrorChanged(string? value) => OnPropertyChanged(nameof(HasDiameterError));
    partial void OnLoopHeightErrorChanged(string? value) => OnPropertyChanged(nameof(HasLoopHeightError));
    partial void OnSpanErrorChanged(string? value) => OnPropertyChanged(nameof(HasSpanError));
    partial void OnFootLengthErrorChanged(string? value) => OnPropertyChanged(nameof(HasFootLengthError));
}

/// <summary>One point of the selected wire: X, Y and Z, each independently editable.</summary>
public sealed partial class WireVertexRowViewModel : ObservableObject
{
    private readonly WBondWirePropertiesViewModel _owner;

    public int PointIndex { get; }

    public string FieldKeyX { get; }
    public string FieldKeyY { get; }
    public string FieldKeyZ { get; }

    [ObservableProperty] private string _xText = "";
    [ObservableProperty] private string _yText = "";
    [ObservableProperty] private string _zText = "";
    [ObservableProperty] private string _roleText = "";
    [ObservableProperty] private string? _error;

    public bool HasError => Error is not null;

    internal WireVertexRowViewModel(WBondWirePropertiesViewModel owner, int pointIndex)
    {
        _owner = owner;
        PointIndex = pointIndex;

        FieldKeyX = $"WireX:{pointIndex}";
        FieldKeyY = $"WireY:{pointIndex}";
        FieldKeyZ = $"WireZ:{pointIndex}";

        RefreshFromWire();
    }

    internal void RefreshFromWire() => _owner.PopulateRow(this);

    public void Commit(char axis, string text) => _owner.CommitVertex(this, axis, text);

    public void Revert() => _owner.RevertVertex(this);

    partial void OnErrorChanged(string? value) => OnPropertyChanged(nameof(HasError));
}
