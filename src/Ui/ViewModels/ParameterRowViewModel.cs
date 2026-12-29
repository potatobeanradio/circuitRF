using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CircuitRF.Core.Expressions;
using CircuitRF.Ui.Commands.Schematic;
using CircuitRF.Ui.Layout;
using CircuitRF.Ui.Schematic;

namespace CircuitRF.Ui.ViewModels;

/// <summary>
/// VM for one row in the ParameterEditorView — wraps a single EditableParameter.
/// Expression/Unit/ShowOnSchematic are staged; the row commits through the command stack.
/// Also computes the inline value preview with an honest "=" / "≈" prefix (expressions.md §9.1).
/// When NameEditable is true (extensible component types), StagedName can be committed
/// via CommitName().
/// </summary>
public sealed partial class ParameterRowViewModel : ObservableObject
{
    private readonly EditableParameter  _param;

    /// <summary>
    /// The exact <see cref="EditableParameter"/> this row reads and writes.
    ///
    /// <para>Exposed so the owning editor can tell a row that is still bound to the live model from
    /// one holding an object that has been replaced under it —
    /// <c>SetParametersCommand</c> clones every parameter, so after one runs, a row whose NAME is
    /// unchanged is nonetheless reading a value nothing else can see. See
    /// <c>ParameterEditorViewModel.OnModelChanged</c> for what that looked like.</para>
    /// </summary>
    internal EditableParameter BoundParameter => _param;
    private readonly SchematicViewModel _schematicVm;
    private readonly SymbolKind         _ownerSymbol;
    private readonly EditableComponent? _ownerComp;
    private bool _isRefreshing;

    // Mirrors ComponentModelFactory's private RxCurrentEq/RxCurrentEq1/RxChargeEq1/RxWeightFn.
    // Duplicated here (with this comment) because those fields are private to Core.
    private static readonly Regex RxSddH  = new(@"^H\[(\d+)\]$",      RegexOptions.Compiled);
    private static readonly Regex RxSddI1 = new(@"^I\[(\d+)\]$",      RegexOptions.Compiled);
    private static readonly Regex RxSddI2 = new(@"^I\[(\d+),(\d+)\]$", RegexOptions.Compiled);
    private static readonly Regex RxSddQ  = new(@"^Q\[(\d+)\]$",      RegexOptions.Compiled);
    private static readonly Regex RxSddV  = new(@"^V\[(\d+)\]$",      RegexOptions.Compiled);
    private static readonly Regex RxSddC  = new(@"^C\[(\d+)\]$",      RegexOptions.Compiled);
    private static readonly Regex RxSddCp = new(@"^Cport\[(\d+)\]$",  RegexOptions.Compiled);
    /// <summary>A plain identifier — a named constant the equations reference. Leading underscore is
    /// excluded because <c>_v1</c>/<c>_c1</c> are the injected port-voltage and control-current
    /// names, and a constant shadowing one would change what every equation using it means.</summary>
    private static readonly Regex RxSddConst = new(@"^[A-Za-z][A-Za-z0-9_]*$", RegexOptions.Compiled);

    public string Name         => _param.Name;
    public bool   NameEditable { get; }
    public bool   NameReadOnly => !NameEditable;
    public string NameWatermark { get; }
    public string[] UnitOptions { get; private set; }

    /// <summary>Non-null when this parameter is really a closed set of named modes (e.g. MBend's
    /// "Miter") — the view shows a ComboBox of these labels instead of the plain Expression text
    /// box. See <see cref="ComponentTypeRegistry.EnumParamOptions"/>.</summary>
    public IReadOnlyList<string>? EnumOptions { get; }
    public bool IsEnumParam => EnumOptions is not null;

    /// <summary>
    /// Subtle, read-only readout of the numeric value the selected combo option actually commits
    /// (owner's own request, 2026-07-29): the on-schematic label and the inline text-edit box both
    /// only ever see/accept this raw number (there is no combo on the canvas), so this readout is
    /// what tells the user the combo's items are really just named 0/1/2 flags — and implicitly
    /// explains why the schematic shows "Miter = 2" rather than "Miter = Optimal". Empty string for
    /// every non-enum parameter (the view hides the readout in that case).
    /// </summary>
    public string EnumIndexReadout => IsEnumParam ? SelectedEnumIndex.ToString(CultureInfo.InvariantCulture) : "";

    /// <summary>brief-technology-editor-units-and-layers.md R-tec-6/10: non-null when this parameter is
    /// SignalLayer or GroundReference on a microstrip component. This is the interim mechanism R-tec-10
    /// calls for — no dynamic, technology-sourced choice-parameter mechanism existed before this work;
    /// <see cref="EnumOptions"/> above is the closest precedent, but it is a STATIC, compile-time-fixed
    /// list (MBend's Miter), not one resolved from the schematic's own workspace technology at edit
    /// time. Null for every other parameter.</summary>
    public ComponentTypeRegistry.LayerChoiceKind? LayerChoiceKind { get; }
    public bool IsLayerChoiceParam => LayerChoiceKind is not null;

    /// <summary>Gates the plain Expression text box (column 1) — hidden for a layer-choice parameter,
    /// which shows ONLY the picker <see cref="ComboBox"/> below (owner's explicit follow-up: the
    /// earlier text-field-PLUS-picker design read as "strange" and had a real bug — see
    /// <see cref="LayerChoiceOptions"/>'s own doc comment). A user who needs a value the picker
    /// doesn't offer (a custom or since-renamed layer name) sets it via the schematic canvas's own
    /// inline label text-edit instead — the same escape hatch every other parameter already has.</summary>
    public bool ShowExpressionTextBox => !IsEnumParam && !IsLayerChoiceParam && !IsChoiceParam && !IsLayerChecklistParam;

    /// <summary>
    /// True when the value is stated by something the user has already chosen, so the box shows it
    /// but does not take an edit.
    ///
    /// <para>Set for a VerilogA component's <c>Pins</c> once its model file and model are settled:
    /// the number of terminals is the model's own, not an opinion, and typing a different one draws a
    /// symbol with leads the device does not have. It is shown rather than hidden because "how many
    /// terminals does this model have" is exactly what a reader of the dialog wants to know.</para>
    ///
    /// <para>Also set, from the registry rather than by a caller, for a parameter whose value is
    /// fixed by the TILE the user placed — the switches' <c>Throws</c>. See
    /// <see cref="ComponentTypeRegistry.IsStructuralParameter"/>.</para>
    ///
    /// <para><b>Read-only rather than disabled for the VerilogA case</b>: that one is read-only only
    /// once a model has been settled, and a greyed box reads as "this does not apply" for a value
    /// that very much does — and that very much was editable a moment ago. A parameter fixed for the
    /// life of the component is the other case and IS greyed; see
    /// <see cref="ExpressionEnabled"/>.</para>
    /// </summary>
    public bool ExpressionReadOnly => _structurallyFixed || _readOnlyRequested;

    /// <summary>
    /// False for a parameter fixed by the TILE, which greys the value box and its unit combo out
    /// (owner, 2026-09-13: <i>if the parameter is truly read only it should be disabled</i>) — and,
    /// since brief-wbond-wire-temperature R-wbt-5b, for a row another setting of the SAME component
    /// has switched off for now (<see cref="SetDisabledByMode"/>): a wBond's <c>Temp</c> while its
    /// temperature is solved, or its <c>TempStart</c>/<c>TempEnd</c> while it is fixed. Greyed is not
    /// only "fixed for the life of the component" any more; the value is kept and committed either way.
    ///
    /// <para><b>The distinction from <see cref="ExpressionReadOnly"/> is permanence.</b> This one is
    /// never editable, for any component of that type, in any state — so greyed is the honest
    /// rendering and an ungreyed box that silently swallows typing is not. The VerilogA case is
    /// conditional (editable until a model is settled) and stays merely read-only, because greying a
    /// value the user could edit a moment ago says the wrong thing about why.</para>
    ///
    /// <para>The unit combo goes with it, and that is not cosmetic: <see cref="CommitUnit"/> writes
    /// through the same <c>EditParameterCommand</c>, so a live unit picker beside a frozen value is
    /// still a way to edit a parameter that does not change.</para>
    /// </summary>
    public bool ExpressionEnabled => !_structurallyFixed && !_disabledByMode;

    /// <summary>The registry's answer, re-read on every refresh. Kept apart from
    /// <see cref="SetExpressionReadOnly"/>'s so neither can clear the other — a refresh would
    /// otherwise hand a VerilogA <c>Pins</c> row back its editability.</summary>
    private bool _structurallyFixed;
    private bool _readOnlyRequested;

    /// <summary>
    /// The third reason a row is greyed, and kept apart from the other two for the same reason they are
    /// kept apart from each other: a refresh re-reads <see cref="_structurallyFixed"/> from the registry and
    /// must not clear this, and this must not clear it. Set by the editor from another parameter of the
    /// same component (R-wbt-5b).
    /// </summary>
    private bool _disabledByMode;
    private string? _disabledReason;

    /// <summary>Greys the row for now, keeping its value; <paramref name="reason"/> is what its tooltips say instead
    /// (a test pad's rows its <c>Feed</c> does not use, brief-dfr27-1 R-dfr27-1-3).</summary>
    internal void SetDisabledByMode(bool disabled, string? reason = null)
    {
        string? r = disabled ? reason : null;
        if (_disabledByMode == disabled && _disabledReason == r) return;
        _disabledByMode = disabled;
        _disabledReason = r;
        OnPropertyChanged(nameof(ExpressionEnabled));
        OnPropertyChanged(nameof(DisabledReason));
        OnPropertyChanged(nameof(NameTooltip));
        OnPropertyChanged(nameof(LayerChoiceTooltip));
        OnPropertyChanged(nameof(LayerChecklistTooltip));
    }

    /// <summary>Why the row is greyed, when it says; null otherwise, which shows no tooltip.</summary>
    public string? DisabledReason => _disabledReason;

    /// <summary>
    /// Whether this row leads with a checkbox — a wBond's <c>Temp</c>, whose checkbox is its <c>FixedTemp</c>
    /// (R-wbt-5a): checking Temp fixes the temperature, which is what the label suggests.
    /// </summary>
    public bool HasLeadingCheck { get; internal set; }

    private bool _leadingCheck;

    /// <summary>The leading checkbox's state. A change is handed to <see cref="LeadingCheckChanged"/>, which
    /// commits it; the row itself writes nothing.</summary>
    public bool LeadingCheck
    {
        get => _leadingCheck;
        set
        {
            if (_leadingCheck == value) return;
            _leadingCheck = value;
            OnPropertyChanged();
            if (!_isRefreshing) LeadingCheckChanged?.Invoke(value);
        }
    }

    /// <summary>Commits the leading checkbox — set by the editor that owns what it means.</summary>
    internal Action<bool>? LeadingCheckChanged { get; set; }

    /// <summary>Sets the leading checkbox from the model without committing anything.</summary>
    internal void ShowLeadingCheck(bool value)
    {
        HasLeadingCheck = true;
        _leadingCheck = value;
        OnPropertyChanged(nameof(HasLeadingCheck));
        OnPropertyChanged(nameof(LeadingCheck));
    }

    internal void SetExpressionReadOnly(bool readOnly)
    {
        if (_readOnlyRequested == readOnly) return;
        bool before = ExpressionReadOnly;
        _readOnlyRequested = readOnly;
        if (ExpressionReadOnly != before) OnPropertyChanged(nameof(ExpressionReadOnly));
    }

    /// <summary>Gates the ordinary Unit combo (column 2) — hidden for a layer-choice parameter (its
    /// <see cref="UnitDimension"/> is always None, a single "None" entry would be clutter, exactly
    /// the same reasoning MBend's Miter enum combo already applies) in favor of the layer picker.
    ///
    /// <para><b>Also hidden for a file-valued parameter, and that one is load-bearing: the Browse…
    /// button lives in the SAME grid column.</b> Both visible means the combo is drawn on top of the
    /// button and the file cannot be picked at all — reported from the running app, because two
    /// controls sharing a cell look fine in the markup. A path has no unit either, so there was
    /// never anything for the combo to offer here.</para>
    ///
    /// <para>Anything else added to column 2 must be excluded here too.</para>
    /// </summary>
    public bool ShowUnitCombo => !IsEnumParam && !IsLayerChoiceParam && !IsChoiceParam && !IsFilePathParam
                                 && !IsLayerChecklistParam && FixedUnit.Length == 0;

    /// <summary>The unit this parameter is always stated in (<c>°C</c> for a temperature), shown as
    /// text in the unit column instead of a combo whose only entry would be "None". Empty for every
    /// other parameter. See <see cref="ComponentTypeRegistry.FixedUnitLabel"/>.</summary>
    public string FixedUnit { get; private set; } = "";

    /// <summary>Greyed text in an EMPTY expression box saying what blank means for this parameter — a wBond's
    /// blank <c>Temp</c> is the design's own temperature. Empty for most rows.</summary>
    public string ExpressionPlaceholder { get; set; } = "";

    /// <summary>The unit of the cell's own value where this row is a variable of a placed cell, as its unit list spells it ("None" for
    /// no unit); null for every other row.</summary>
    private string? _cellUnit;

    /// <summary>Makes this row a placed cell's variable (issue 156): blank is the cell's own value, and a value typed here starts in the
    /// cell's unit, so 3 over a cell's 1 kΩ is 3 kΩ.</summary>
    internal void SetCellVariable(CellVariable v)
    {
        string unit = v.Unit;
        if (UnitNormalizer.ToEngineUnit(unit).Length == 0)   // a VAR row usually states its unit in the value: "1 kOhm", "2GHz"
            unit = Units.LiftInlineUnit(v.Expression).Unit
                   ?? (RxGluedUnit.Match(v.Expression) is { Success: true } g && Units.IsRecognizedUnit(UnitNormalizer.ToEngineUnit(g.Groups[1].Value)) ? g.Groups[1].Value : "");
        _cellUnit = ComponentTypeRegistry.UnitOptionsHolding(unit).Unit;
        ExpressionPlaceholder = $"cell: {v.Expression} {v.Unit}".TrimEnd();
        ShowCellVariableUnit();
    }
    private static readonly Regex RxGluedUnit = new(@"^\s*[-+]?[0-9.]+(?:[eE][-+]?[0-9]+)?([A-Za-zµμΩ]+)\s*$", RegexOptions.Compiled);

    /// <summary>The unit a cell variable's row shows: the instance's own, else the cell's while the value is blank.</summary>
    private string CellVariableUnit => _param.Unit.Length > 0 ? ComponentTypeRegistry.UnitOptionsHolding(_param.Unit).Unit
        : _param.Expression.Length == 0 ? _cellUnit! : "None";

    private void ShowCellVariableUnit()
    {
        string shown = CellVariableUnit;
        // the list holds the instance's own unit, or the cell's when the instance states none
        var options = ComponentTypeRegistry.UnitOptionsHolding(shown == "None" ? _cellUnit : shown).Options;
        if (!options.SequenceEqual(UnitOptions)) { UnitOptions = options; OnPropertyChanged(nameof(UnitOptions)); }
        StagedUnit = shown;
        OnPropertyChanged(nameof(StagedUnit));
    }

    private void CommitCellVariable(string expr)
    {
        var (value, unit) = Units.LiftInlineUnit(expr);   // "3 kOhm" typed in the value box
        unit = value.Length == 0 ? "" : unit is not null ? ComponentTypeRegistry.UnitOptionsHolding(unit).Unit : CellVariableUnit;
        _schematicVm.Execute(new EditParameterCommand(_schematicVm.EditModel, _param, value, unit == "None" ? "" : unit));
    }

    /// <summary>True when <see cref="FixedUnit"/> is shown.</summary>
    public bool HasFixedUnit => FixedUnit.Length > 0;

    private const string DefaultLayerChoiceLabel = "(Default)";

    /// <summary>The technology-resolved conductor names ONLY — never includes a "ghost" entry for the
    /// currently-staged value. Used solely to decide <see cref="LayerChoiceMissingWarning"/>; the
    /// user-facing option list is <see cref="LayerChoiceOptions"/>, which layers a ghost entry on top
    /// of this when needed.</summary>
    private IReadOnlyList<string> _knownLayerChoiceOptions = [];

    /// <summary>A Film row's text by its film's drawing-layer name: null on every other layer choice, whose row IS its value.</summary>
    private Dictionary<string, string>? _filmRowOfName;

    /// <summary>The picker's own option list — "(Default)" first (R-tec-8's empty-means-follow-the-
    /// technology, mirroring L0c's TechRef=null convention), then every conductor layer name for
    /// SignalLayer, or per the owner's explicit instruction ONLY conductors with
    /// <see cref="StackupLayer.IsGroundReference"/> set for GroundReference. Resolved from the
    /// schematic's own ancestor workspace technology
    /// (<see cref="MicrostripSubstrateInjection.ResolveWorkspaceTechnology"/>) on construction AND on
    /// every <see cref="RefreshFromModel"/>, so a stackup edit made while the editor is open is
    /// picked up. <b>Also always includes the CURRENTLY staged value, even when it isn't a real
    /// conductor</b> — a value that arrived some other way (an inline canvas text edit, an older
    /// schematic, a since-renamed/removed layer) must still be the combo's visibly SELECTED item;
    /// without this, Avalonia's ComboBox renders a blank/unselected box whenever `SelectedItem`
    /// doesn't literally match an `ItemsSource` entry — this was the actual bug behind the owner's
    /// "it's a little buggy right now" report, not merely the two-control layout being confusing.</summary>
    public IReadOnlyList<string> LayerChoiceOptions { get; private set; } = [];

    /// <summary>Recomputes both <see cref="_knownLayerChoiceOptions"/> and the ghost-inclusive
    /// <see cref="LayerChoiceOptions"/> from the CURRENT <see cref="StagedExpression"/>.
    /// <b>Only replaces the bound <see cref="LayerChoiceOptions"/> list instance (and raises its
    /// PropertyChanged) when the resulting CONTENT actually differs from what's already there</b> —
    /// this is the fix for the owner's "sometimes doesn't register my new choice, I have to set it
    /// multiple times" report. <c>RefreshFromModel</c> runs on EVERY row after ANY parameter edit on
    /// the component (not just this one), so without this guard, selecting a value in THIS combo
    /// would itself trigger — via <c>Execute → EditModel.Changed → OnModelChanged →
    /// RefreshFromModel</c> — a synchronous, reentrant call back into this SAME method, unconditionally
    /// swapping <see cref="LayerChoiceOptions"/> to a freshly-allocated (content-identical) list
    /// while Avalonia's ComboBox was still in the middle of processing the very selection that
    /// caused it. Swapping `ItemsSource` mid-selection is what made the combo intermittently fail to
    /// keep the new selection visible until a later, unrelated redraw caught it up. Content is
    /// genuinely unchanged the overwhelming majority of the time this runs (most edits are to some
    /// OTHER parameter, or to this one but resolving to the same technology), so this guard also
    /// means the common case does no allocation-driven UI churn at all.</summary>
    private void RecomputeLayerChoiceOptions()
    {
        var known = new List<string> { DefaultLayerChoiceLabel };
        var tech = LayerChoiceKind is not null
            ? SchematicTechnology.Of(_schematicVm.EditModel)
            : null;
        _filmRowOfName = null;
        if (tech is not null && LayerChoiceKind == ComponentTypeRegistry.LayerChoiceKind.Film)
        {
            // Each row says what the film gives; the value stored is its drawing layer's name.
            _filmRowOfName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (level, film) in ResistiveFilms.All(tech))
                if (tech.Layers.FirstOrDefault(d => d.Key == film.Layer)?.Name is { } name)
                {
                    string row = $"{name} · {film.SheetResistanceOhmPerSq:G4} Ω/sq · {level.Name} ({(ResistiveFilms.IsFilmLevel(level) ? "via" : "overlap")})";
                    _filmRowOfName[name] = row;
                    known.Add(row);
                }
        }
        else if (LayerChoiceKind is ComponentTypeRegistry.LayerChoiceKind.Bump)
            known.AddRange(BumpInjection.TypesFor(_schematicVm.EditModel, tech));
        else if (LayerChoiceKind is ComponentTypeRegistry.LayerChoiceKind.Metal)
            known.AddRange(BumpInjection.MetalsFor(tech));
        else if (tech is not null)
        {
            IEnumerable<StackupLayer> conductors = tech.Stackup.Layers.Where(l => l.Kind == StackupKind.Conductor);
            if (LayerChoiceKind == ComponentTypeRegistry.LayerChoiceKind.Ground)
                conductors = conductors.Where(l => l.IsGroundReference);
            known.AddRange(conductors.Select(l => l.Name));
        }
        _knownLayerChoiceOptions = known;

        var display = new List<string>(known);
        string current = StagedExpression.Trim();
        if (current.Length > 0 && _filmRowOfName?.ContainsKey(current) != true && !display.Contains(current))
            display.Add(current);

        if (!display.SequenceEqual(LayerChoiceOptions))
        {
            LayerChoiceOptions = display;
            OnPropertyChanged(nameof(LayerChoiceOptions));
        }
    }

    /// <summary>Picker binding: maps the staged expression (empty ⇒ "(Default)") to/from a list entry.
    /// Selecting an entry stages AND commits immediately (mirrors the enum combo's own commit-on-select
    /// convention, <see cref="OnSelectedEnumIndexChanged"/>) — this is now the ONLY way to edit a
    /// layer-choice parameter from this dialog.</summary>
    public string SelectedLayerChoice
    {
        get => string.IsNullOrWhiteSpace(StagedExpression) ? DefaultLayerChoiceLabel
             : _filmRowOfName?.GetValueOrDefault(StagedExpression.Trim()) ?? StagedExpression;
        set
        {
            if (_isRefreshing) return;
            string newExpr = value == DefaultLayerChoiceLabel ? ""
                           : _filmRowOfName?.FirstOrDefault(kv => kv.Value == value).Key ?? value;
            if (newExpr == StagedExpression) return;
            StagedExpression = newExpr;
            CommitExpression();
        }
    }

    /// <summary>Informational only (R-tec-9) — the actual FALLBACK behavior already happens correctly
    /// at the <c>SubstrateResolver</c> layer regardless of whether this is ever shown; this just tells
    /// the user their currently-selected value doesn't (or no longer, after a rename/technology swap)
    /// match a conductor in the resolved technology, so the component will silently use the default
    /// instead. Checked against <see cref="_knownLayerChoiceOptions"/> — NOT <see cref="LayerChoiceOptions"/>,
    /// which always contains the current value by construction and would never warn. Empty when the
    /// field is blank, on "(Default)", or matches a genuinely known conductor.</summary>
    public string LayerChoiceMissingWarning
    {
        get
        {
            if (!IsLayerChoiceParam) return "";
            string expr = StagedExpression.Trim();
            if (expr.Length == 0) return "";
            if (_knownLayerChoiceOptions.Contains(expr)) return "";
            if (_filmRowOfName is { } films)
                return films.ContainsKey(expr) ? ""
                     : MmicPassiveInjection.FilmRefusal(SchematicTechnology.Of(_schematicVm.EditModel), expr) ?? "";
            return $"\"{expr}\" is not a conductor in the resolved technology — falling back to the default.";
        }
    }
    public bool HasLayerChoiceMissingWarning => LayerChoiceMissingWarning.Length > 0;

    /// <summary>The layer picker's tooltip: why the row is greyed, else the missing-name warning, else nothing.</summary>
    public string? LayerChoiceTooltip => DisabledReason ?? (HasLayerChoiceMissingWarning ? LayerChoiceMissingWarning : null);

    // ── cell-declared choice parameters ───────────────────────────────────────

    /// <summary>
    /// The closed set of values this parameter accepts, declared by the cell it belongs to, or empty
    /// for an ordinary free-text parameter. Read once, from the cell's own <c>.ccell</c>, because a
    /// cell's published interface does not change while a schematic is open — unlike a technology,
    /// which is why <see cref="LayerChoiceOptions"/> re-resolves on every refresh and this does not.
    ///
    /// <para>Always includes the currently staged value even when the cell no longer offers it, for
    /// the same reason the layer picker does: a ComboBox whose <c>SelectedItem</c> is absent from its
    /// <c>ItemsSource</c> renders blank, which reads as "the value was lost".</para>
    /// </summary>
    public IReadOnlyList<string> ChoiceOptions { get; private set; } = [];

    /// <summary>Values the cell declares but circuitRF cannot build. Offered by the picker anyway —
    /// picking one produces a named refusal at Run, which is more useful than the value quietly not
    /// being there.</summary>
    private IReadOnlyList<string> _unsupportedChoices = [];

    public bool IsChoiceParam => ChoiceOptions.Count > 0;

    /// <summary>The entry that stands for the empty value, or null (<see cref="SetRuntimeChoices"/>).</summary>
    private string? _blankChoiceLabel;

    /// <summary>
    /// True when this row's choices came from the REGISTRY — a built-in component's enum-named
    /// parameter (<c>Response</c>, <c>Form</c>, <c>Direction</c>, <c>OffState</c>, <c>IP3Ref</c>) —
    /// rather than from a cell's declaration or a model file.
    ///
    /// <para>It exists for exactly one reason: the editor floats a choice row to the TOP of the
    /// dialog, which is right for a kit part (which FILE, then which FORMULATION, then the values)
    /// and wrong here, where the registry already states the order the parameters read in and
    /// <c>IP3Ref</c> floating above <c>Gain</c> is just a shuffled dialog.</para>
    /// </summary>
    public bool IsRegistryChoiceParam { get; private set; }

    /// <summary>
    /// Offers a closed set of choices worked out at RUNTIME rather than declared by a cell — today,
    /// the device types a compiled model file turned out to declare.
    ///
    /// <para>Deliberately the same <see cref="ChoiceOptions"/> mechanism a kit part's declared
    /// choices use, so the row renders and commits identically whichever way the set was arrived at.
    /// The currently staged value is always included, for the reason that field already documents:
    /// a ComboBox whose selection is absent from its items renders blank, which reads as the value
    /// having been lost.</para>
    /// </summary>
    /// <para><paramref name="blankLabel"/>, when given, is offered FIRST and stands for the empty value — a row whose
    /// blank means something (a composed FET's Symbol: the model's own) would otherwise show an empty entry. Picking
    /// it writes the empty string.</para>
    internal void SetRuntimeChoices(IReadOnlyList<string> choices, string? blankLabel = null)
    {
        IsRegistryChoiceParam = false;
        _blankChoiceLabel = choices.Count == 0 ? null : blankLabel;
        if (choices.Count == 0)
        {
            if (ChoiceOptions.Count == 0) return;
            ChoiceOptions = [];
            RaiseChoiceState();
            return;
        }

        var display = new List<string>();
        if (_blankChoiceLabel is { } label) display.Add(label);
        display.AddRange(choices.Where(c => c.Length > 0));
        string current = StagedExpression.Trim();
        if (current.Length > 0 && !display.Contains(current, StringComparer.Ordinal))
            display.Add(current);

        if (ChoiceOptions.SequenceEqual(display, StringComparer.Ordinal)) return;
        ChoiceOptions = display;
        RaiseChoiceState();
    }

    private void RaiseChoiceState()
    {
        OnPropertyChanged(nameof(ChoiceOptions));
        OnPropertyChanged(nameof(IsChoiceParam));
        OnPropertyChanged(nameof(ShowExpressionTextBox));
        OnPropertyChanged(nameof(ShowUnitCombo));
        OnPropertyChanged(nameof(SelectedChoice));
    }

    /// <summary>
    /// True when the cell declares this parameter as naming a FILE — a model library, a data table.
    /// The row then offers a Browse… picker beside the text box: a path is exactly the kind of value
    /// nobody should be asked to type, and a mistyped one fails much later with a worse message.
    /// </summary>
    public bool IsFilePathParam { get; private set; }

    /// <summary>The kit's own one-line description of this parameter, or empty. Shown as the field's
    /// tooltip: it is the sentence the kit's documentation uses, so a user can search for it.</summary>
    public string Description { get; private set; } = "";

    /// <summary>What the name field explains on hover: a problem with the name when there is one,
    /// otherwise the kit's own description of the parameter.</summary>
    public string NameTooltip => NameError.Length > 0 ? NameError
                               : _disabledReason is { } why ? $"{why}\n\n{Description}" : Description;

    /// <summary>Set by the editor when it builds rows; opens the host's own file picker. Null in
    /// contexts with no UI, where the row is simply a text box.
    ///
    /// <para>The setter raises <see cref="ShowBrowseButton"/> because the view supplies this picker
    /// only once its DataContext is set — after rows are built. A plain auto-property leaves the
    /// button's binding evaluated at null forever, which is exactly how it shipped invisible.</para>
    /// </summary>
    public Func<Task<string?>>? PickFileAsync
    {
        get;
        set
        {
            if (ReferenceEquals(field, value)) return;
            field = value;
            OnPropertyChanged(nameof(ShowBrowseButton));
        }
    }

    public bool ShowBrowseButton => IsFilePathParam && PickFileAsync is not null;

    /// <summary>Picks a file and commits it. A cancelled pick changes nothing.</summary>
    public async Task BrowseForFileAsync()
    {
        if (PickFileAsync is null) return;
        string? picked = await PickFileAsync();
        if (string.IsNullOrWhiteSpace(picked) || picked == StagedExpression) return;
        StagedExpression = picked;
        CommitExpression();
    }

    /// <summary>Picker binding. Selecting an entry stages AND commits immediately, matching the enum
    /// and layer-choice combos — a picker with a separate confirm step is a trap nobody expects.</summary>
    public string SelectedChoice
    {
        get
        {
            string current = StagedExpression.Trim();
            return current.Length > 0 ? current : ChoiceOptions.Count > 0 ? ChoiceOptions[0] : "";
        }
        set
        {
            if (_isRefreshing) return;
            if (_blankChoiceLabel is not null && value == _blankChoiceLabel) value = "";
            if (value == StagedExpression) return;
            StagedExpression = value;
            CommitExpression();
        }
    }

    /// <summary>Non-empty when the selected value is one circuitRF has no implementation for. Shown
    /// beside the picker so the refusal is visible at the moment of choosing, not only at Run.</summary>
    public string ChoiceUnsupportedWarning =>
        IsChoiceParam && _unsupportedChoices.Contains(StagedExpression.Trim(), StringComparer.Ordinal)
            ? $"\"{StagedExpression.Trim()}\" is not implemented in circuitRF — this component will not simulate."
            : "";

    public bool HasChoiceUnsupportedWarning => ChoiceUnsupportedWarning.Length > 0;

    /// <summary>
    /// Loads this parameter's declared choices from the owning cell, if it is a cell reference that
    /// declares any. Silent on every failure: a missing or unreadable <c>.ccell</c> leaves an
    /// ordinary text-box parameter, which is exactly what a cell without choices should look like.
    /// </summary>
    private void LoadCellDeclaredChoices()
    {
        if (_ownerComp?.CellRef is not { Length: > 0 } cellRef) return;

        // One accessor for both reference forms — a kit part resolves from memory and needs no
        // schematic directory, a cell folder resolves from disk and does.
        string dir = _schematicVm.EditModel.SchematicDirectory ?? "";
        if (dir.Length == 0 && !PdkKitRegistry.IsKitRef(cellRef)) return;

        try
        {
            if (CellSymbolResolver.ResolveCcell(cellRef, dir) is not { } cell) return;

            var declared = cell.Parameters
                               .FirstOrDefault(p => p.Name.Equals(_param.Name, StringComparison.Ordinal));
            if (declared is null) return;

            IsFilePathParam = declared.IsFilePath == true;
            Description     = declared.Description ?? "";

            if (declared.Choices is not { Count: > 0 } choices) return;

            var display = new List<string>(choices);
            string current = _param.Expression.Trim();
            if (current.Length > 0 && !display.Contains(current, StringComparer.Ordinal))
                display.Add(current);

            ChoiceOptions       = display;
            _unsupportedChoices = declared.UnsupportedChoices ?? [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            // Leave it an ordinary parameter.
        }
    }

    [ObservableProperty] private string _stagedName       = "";
    [ObservableProperty] private string _stagedExpression = "";
    [ObservableProperty] private string _stagedUnit       = "";
    [ObservableProperty] private bool   _showOnSchematic;
    [ObservableProperty] private string _nameError = "";
    [ObservableProperty] private int    _selectedEnumIndex;
    /// <summary>brief-pch-6 R-pch6-11 — the heading shown above this row when it starts a group (ComponentTypeRegistry.ParameterGroup);
    /// empty for every other row.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasGroupHeading))] private string _groupHeading = "";
    public bool HasGroupHeading => GroupHeading.Length > 0;

    partial void OnSelectedEnumIndexChanged(int oldValue, int newValue)
    {
        // The readout must update regardless of _isRefreshing (it should track the model even
        // during a Refresh/undo, not only on a live user-driven selection).
        OnPropertyChanged(nameof(EnumIndexReadout));

        // Combo selections commit immediately (mirroring SnP's PinConfig/Pitch combos), not staged
        // via LostFocus like the text fields.
        if (_isRefreshing || EnumOptions is null) return;
        string newExpr = newValue.ToString(CultureInfo.InvariantCulture);
        if (newExpr == _param.Expression) return;
        _schematicVm.Execute(new EditParameterCommand(_schematicVm.EditModel, _param, newExpr, _param.Unit));
    }

    public bool HasNameError => NameError.Length > 0;
    partial void OnNameErrorChanged(string? oldValue, string newValue)
        => OnPropertyChanged(nameof(HasNameError));

    // ── Value preview ("= <evaluated>" / "≈ <rounded>") ───────────────────────
    // Subtle grey, non-interactive (the view makes it selectable-but-read-only). Empty string ⇒
    // the view hides it. Recomputed when the staged expression changes and on RefreshFromModel.

    [ObservableProperty] private string _valuePreview = "";

    /// <summary>"overrides corner min" on a placed library part's row whose value beats the part's chosen corner
    /// (brief vendorlib-13 R-vl13-2d); empty otherwise.</summary>
    [ObservableProperty] private string _cornerNote = "";
    public bool HasCornerNote => CornerNote.Length > 0;
    partial void OnCornerNoteChanged(string value) => OnPropertyChanged(nameof(HasCornerNote));

    public bool HasValuePreview => ValuePreview.Length > 0;
    partial void OnValuePreviewChanged(string? oldValue, string newValue)
        => OnPropertyChanged(nameof(HasValuePreview));

    partial void OnShowOnSchematicChanged(bool oldValue, bool newValue)
    {
        if (_isRefreshing) return;
        _schematicVm.Execute(new SetParameterVisibilityCommand(_schematicVm.EditModel, _param, newValue));
    }

    partial void OnStagedExpressionChanged(string? oldValue, string newValue)
    {
        // Live preview as the user types the expression (cheap; no model mutation).
        // Not gated by _isRefreshing — the preview should also update on refresh/undo.
        RecomputePreview();

        // Keep the picker's own SelectedItem/warning in sync — StagedExpression only ever changes
        // for a layer-choice row via SelectedLayerChoice's own setter (the picker is now the sole
        // editing path) or RefreshFromModel (which recomputes LayerChoiceOptions itself, separately).
        if (IsLayerChoiceParam)
        {
            OnPropertyChanged(nameof(SelectedLayerChoice));
            OnPropertyChanged(nameof(LayerChoiceMissingWarning));
            OnPropertyChanged(nameof(HasLayerChoiceMissingWarning));
            OnPropertyChanged(nameof(LayerChoiceTooltip));
        }
    }

    public ParameterRowViewModel(
        EditableParameter  param,
        SchematicViewModel schematicVm,
        SymbolKind         ownerSymbol,
        EditableComponent? ownerComp = null)
    {
        _param       = param;
        _schematicVm = schematicVm;
        _ownerSymbol = ownerSymbol;
        _ownerComp   = ownerComp;
        UnitOptions  = ComponentTypeRegistry.UnitOptions(param.Dimension);
        NameEditable = ComponentTypeRegistry.UserParamTemplate(ownerSymbol) is not null;
        NameWatermark = (ownerSymbol is SymbolKind.Sdd) ? "I[p,w] · Q[p] · H[w]" : "";
        EnumOptions  = ComponentTypeRegistry.EnumParamOptions(ownerSymbol, param.Name);
        LayerChoiceKind = ComponentTypeRegistry.LayerChoiceKindFor(ownerSymbol, param.Name);

        _isRefreshing = true;
        _stagedName       = param.Name;
        _stagedExpression = param.Expression;
        _stagedUnit       = param.Unit;
        _showOnSchematic  = param.ShowOnSchematic;
        _selectedEnumIndex = ParseEnumIndex(param.Expression);
        if (IsLayerChoiceParam) RecomputeLayerChoiceOptions();
        InitLayerChecklist();
        // A built-in primitive has no cell to declare a file-valued parameter on, so the registry
        // states it. Set BEFORE the cell pass, which owns the answer for a kit part and leaves this
        // alone when there is no cell.
        IsFilePathParam = ComponentTypeRegistry.IsFilePathParameter(ownerSymbol, param.Name);
        // Fixed by the tile, so the box shows it and takes no edit. Read here rather than pushed in
        // by the editor because it is a fact about the type, not about what the user has chosen.
        _structurallyFixed = ComponentTypeRegistry.IsStructuralParameter(ownerSymbol, param.Name);
        Description     = ComponentTypeRegistry.ParameterDescription(ownerSymbol, param.Name);
        if (ownerSymbol == SymbolKind.ModSource && param.Name.Equals("Pavg", StringComparison.OrdinalIgnoreCase)
            && ownerComp is not null && ParameterEditorViewModel.IsPulsedSource(ownerComp))
            Description = "Pulse-top power (dBm): the source plays a pulsed-CW carrier, whose record is normalised to the "
                        + "flat top, so this is the power on the top. The record average is lower by the power duty.";
        FixedUnit       = ComponentTypeRegistry.FixedUnitLabel(ownerSymbol, param.Name);
        CanRemove       = ownerComp is not null
                       && ComponentTypeRegistry.IsRemovableParameter(ownerSymbol, param.Name);
        // What removal MEANS differs by type, and the difference matters: a VerilogA parameter falls
        // back to the model's own default, while an SDD equation slot simply stops contributing.
        RemoveTooltip   = ownerSymbol switch
        {
            SymbolKind.VerilogA => "Remove this parameter — the model's own default applies again",
            SymbolKind.Sdd      => "Remove this equation — the slot goes back to contributing nothing",
            _                   => "Remove this parameter",
        };
        LoadCellDeclaredChoices();
        // A built-in component's enum-NAMED parameters, as a picker. After the cell pass, and only
        // where it found nothing: a kit part's own declaration is the authority on its own values,
        // and a built-in primitive has no cell for it to have come from.
        // A composed FET's switch bound to an expression (GateLag=gl) stays a text box: a picker could not show it.
        bool switchExpression = ownerSymbol == SymbolKind.ComposedFET
                             && CircuitRF.Core.Devices.Composed.ComposedSwitches.IsSwitch(param.Name)
                             && _stagedExpression.Trim().Length > 0
                             && CircuitRF.Core.Devices.Composed.ComposedSwitches.Spelling(_stagedExpression) is null;
        if (ChoiceOptions.Count == 0 && !switchExpression &&
            ComponentTypeRegistry.NamedParamOptions(ownerSymbol, param.Name) is { } named)
        {
            var display = new List<string>(named);
            string current = _stagedExpression.Trim();
            // A spelling the picker does not offer is still listed rather than dropped: a ComboBox
            // whose SelectedItem is absent from its ItemsSource renders BLANK, which reads as the
            // value having been lost. The same rule the layer and cell-declared pickers keep.
            if (current.Length > 0 && !display.Contains(current, StringComparer.Ordinal))
                display.Add(current);
            ChoiceOptions = display;
            IsRegistryChoiceParam = true;
        }
        _isRefreshing = false;

        OnPropertyChanged(nameof(ExpressionReadOnly));
        OnPropertyChanged(nameof(ExpressionEnabled));
        RecomputePreview();
        RefreshTuning();
    }

    // ── Tuning (brief-tuneopt-4 R-to4-3.2) ───────────────────────────────────

    /// <summary>The tunable keys this row is in the focused design: one for a plain number, the four
    /// parts of a complex value (overview D18), none when the catalog does not offer it — an
    /// expression, a string, a row of a schematic nobody is tuning.</summary>
    public IReadOnlyList<string> TuneKeys { get; private set; } = [];

    /// <summary>The single key of a plain number, or null.</summary>
    public string? TuneKey => TuneKeys.Count == 1 ? TuneKeys[0] : null;

    /// <summary>The row carries a tune toggle. Absent, never greyed, on a row that is not offered — nor on an SnP block's
    /// S-parameter offset, which is toleranced and ranked, never tuned (brief-sens-2).</summary>
    public bool CanTune => TuneKey is not null && !IsSnpEntryRow;

    private bool IsSnpEntryRow => _ownerComp?.Symbol is SymbolKind.Snp or SymbolKind.EmFieldData && RfCore.SnpPerturbation.TryParseName(_param.Name, out _, out _, out _);

    /// <summary>The row is a complex value: its tune button offers a menu of the four parts instead.</summary>
    public bool CanTuneParts => TuneKeys.Count > 1;

    /// <summary>Whether one part of this complex value is tuned.</summary>
    public bool IsPartTuned(string key) => _schematicVm.Tuning?.IsTuned(key) == true;

    /// <summary>The parts menu's item: tunes or stops tuning one part — one undo step, as the toggle.</summary>
    public void ToggleTunePart(string key)
    {
        if (!TuneKeys.Contains(key) || _schematicVm.Tuning is not { } tuning) return;
        tuning.SetTuned(key, !tuning.IsTuned(key));
    }

    /// <summary>The toggle: sets or clears the entry's tune flag — one undo step in the tuned schematic,
    /// the same effect as the Tuning panel's Add… and the canvas's right-click ▸ Tune.</summary>
    public bool IsTuned
    {
        get => TuneKey is { } key && _schematicVm.Tuning?.IsTuned(key) == true;
        set
        {
            if (_isRefreshing || TuneKey is not { } key || value == IsTuned) return;
            _schematicVm.Tuning?.SetTuned(key, value);
            OnPropertyChanged();
        }
    }

    // ── Tolerance (brief-yield-10 R-ya10-3) ──────────────────────────────────

    /// <summary>The row carries a tolerance toggle: a plain number the catalog offers, in a session with a Yield panel.</summary>
    public bool CanTolerance => TuneKey is not null && _schematicVm.Tolerance is not null;

    /// <summary>The toggle: adds a tolerance (the default spread, tune and opt off) or switches it off — one undo
    /// step, the same effect as the Yield panel's ＋ and the canvas's right-click ▸ Tolerance.</summary>
    public bool IsToleranced
    {
        get => TuneKey is { } key && _schematicVm.Tolerance?.IsToleranced(key) == true;
        set
        {
            if (_isRefreshing || TuneKey is not { } key || value == IsToleranced) return;
            _schematicVm.Tolerance?.SetToleranced(key, value);
            OnPropertyChanged();
        }
    }

    /// <summary>Re-asks the tuning surface what this row is — on build and on every model change.</summary>
    internal void RefreshTuning()
    {
        TuneKeys = _ownerComp is null || _schematicVm.Tuning is not { } tuning
            ? [] : tuning.KeysFor(_schematicVm.EditModel, _ownerComp, _param);
        OnPropertyChanged(nameof(TuneKeys));
        OnPropertyChanged(nameof(TuneKey));
        OnPropertyChanged(nameof(CanTune));
        OnPropertyChanged(nameof(CanTuneParts));
        OnPropertyChanged(nameof(IsTuned));
        OnPropertyChanged(nameof(CanTolerance));
        OnPropertyChanged(nameof(IsToleranced));
    }

    /// <summary>Parses an expression as an enum-option index; falls back to 0 (the first option)
    /// when the expression isn't a plain non-negative integer in range — never throws.</summary>
    private int ParseEnumIndex(string expression)
    {
        if (EnumOptions is null) return 0;
        if (int.TryParse(expression.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int idx)
            && idx >= 0 && idx < EnumOptions.Count)
            return idx;
        return 0;
    }

    /// <summary>Commit the staged name to the model (no-op if unchanged or invalid).</summary>
    public void CommitName()
    {
        if (_isRefreshing || !NameEditable) return;
        string name = StagedName.Trim();

        if (name.Length == 0)
        {
            NameError = "Name cannot be empty";
            return;
        }
        if (name == _param.Name) { NameError = ""; return; }

        // Duplicate check against sibling params
        if (_ownerComp is not null &&
            _ownerComp.Parameters.Any(p => !ReferenceEquals(p, _param) && p.Name == name))
        {
            NameError = $"\"{name}\" already exists";
            return;
        }

        // SDD-specific grammar validation — only for SDD owners.
        if (_ownerSymbol is SymbolKind.Sdd)
        {
            if (!TryValidateSddName(name, out string sddError, _ownerComp?.PortCount ?? 0))
            {
                NameError = sddError;
                return;
            }
        }

        NameError = "";
        _schematicVm.Execute(new SetParameterNameCommand(_schematicVm.EditModel, _param, name));
    }

    /// <summary>
    /// Validates an SDD parameter name against the grammar <c>ComponentModelFactory.CreateSddModel</c>
    /// actually reads. Returns true (error = "") when the name is valid; false with a user-facing
    /// message when it is not.
    ///
    /// <para><b>The grammar here had drifted behind the factory's</b> (owner report, 2026-09-02).
    /// It accepted only <c>I[p]</c>, <c>I[p,w]</c>, <c>Q[p]</c> and <c>H[w]</c>, so three slots the
    /// engine has supported for some time — the branch equation <c>V[p]</c>, the control-current
    /// reference <c>C[n]</c>/<c>Cport[n]</c> — and a plainly-named constant were all refused by a
    /// dialog that could not run them. The <c>Add Equation…</c> picker creates exactly these, so
    /// what it creates and what this accepts are now one set.</para>
    ///
    /// <para><paramref name="portCount"/> bounds a port index; pass 0 to leave it unbounded (for a
    /// caller with no component in hand). A port beyond the count is refused HERE because the
    /// alternative is a run that stops with "references port 3 but only 2 port(s) of nets were
    /// given" — the same fact, learned much later.</para>
    /// </summary>
    internal static bool TryValidateSddName(string name, out string error, int portCount = 0)
    {
        const string Grammar =
            "Not a valid SDD equation name (use I[p], I[p,w], Q[p], V[p], H[w], C[n] — "
            + "or a plain name for a constant)";

        bool PortOk(int p, out string err)
        {
            if (p < 1)                              { err = Grammar; return false; }
            if (portCount > 0 && p > portCount)
            {
                err = $"This SDD has {portCount} port(s) — there is no port {p}";
                return false;
            }
            err = "";
            return true;
        }

        // H[w] — checked first because it has distinct error messages.
        var mH = RxSddH.Match(name);
        if (mH.Success)
        {
            int w = int.Parse(mH.Groups[1].Value, CultureInfo.InvariantCulture);
            if (w < 2)
            {
                error = "H[0] and H[1] are built-in (1 and jω) — not user-definable";
                return false;
            }
            error = "";
            return true;
        }
        // H[…] with non-integer or empty index.
        if (name.StartsWith("H[", StringComparison.Ordinal))
        {
            error = "H[w] requires an integer weight ≥ 2";
            return false;
        }

        // I[p,w] — two-index form.
        var mI2 = RxSddI2.Match(name);
        if (mI2.Success)
            return PortOk(int.Parse(mI2.Groups[1].Value, CultureInfo.InvariantCulture), out error);

        // I[p] / Q[p] / V[p] — single-index current, charge, branch equation.
        foreach (var rx in new[] { RxSddI1, RxSddQ, RxSddV })
        {
            var m = rx.Match(name);
            if (m.Success)
                return PortOk(int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), out error);
        }

        // C[n] / Cport[n] — a control-current reference indexes OTHER instances, not this device's
        // ports, so the port count says nothing about it.
        foreach (var rx in new[] { RxSddC, RxSddCp })
        {
            var m = rx.Match(name);
            if (!m.Success) continue;
            if (int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) >= 1) { error = ""; return true; }
            error = Grammar;
            return false;
        }

        // A plain identifier is a named constant: the elaborator resolves it to a number and binds
        // it in the scope the equations evaluate in. Anything bracketed that reached here is not a
        // slot the factory reads — In[…]/Nc[…] noise entries and F[…] implicit equations included.
        if (!name.Contains('[') && !name.Contains(']') && RxSddConst.IsMatch(name))
        {
            error = "";
            return true;
        }

        error = Grammar;
        return false;
    }

    /// <summary>Commit the staged expression to the model (no-op if unchanged). An empty expression
    /// is a no-op for every ordinary parameter (clearing a field reverts to the prior value on the
    /// next refresh) — EXCEPT a layer-choice parameter (R-tec-8), or a row whose type defaults it to
    /// empty (<see cref="ComponentTypeRegistry.HasEmptyDefault"/>), where empty is itself a meaningful,
    /// committable value ("follow the technology" / "(Default)").</summary>
    public void CommitExpression()
    {
        // The box is read-only, so this should not be reachable — but a commit is also raised on
        // LostFocus, and "the control cannot be typed into" is a weaker statement than "this value
        // does not change". Belt and braces on the one path that writes.
        if (ExpressionReadOnly) return;

        string expr = StagedExpression.Trim();
        if (expr == _param.Expression) return;
        if (_cellUnit is not null) { CommitCellVariable(expr); return; }
        if (expr.Length == 0 && !IsLayerChoiceParam && _blankChoiceLabel is null
            && !ComponentTypeRegistry.HasEmptyDefault(_ownerSymbol, _param.Name)) return;
        if (TryRetuneLineFrequency(expr, _param.Unit)) return;
        if (IsCoaxMaterial)
        {
            _schematicVm.Execute(new SwapLineTypeCommand(_schematicVm.EditModel, [(_ownerComp!, CoaxMaterials.Choose(_ownerComp!, _param.Name, expr))],
                $"Set {_ownerComp!.InstanceName}'s {_param.Name}"));
            return;
        }
        _schematicVm.Execute(new EditParameterCommand(_schematicVm.EditModel, _param, expr, _param.Unit));
    }

    /// <summary>A COAX's material row, which stands for others.</summary>
    private bool IsCoaxMaterial => _ownerSymbol == SymbolKind.Coax && _ownerComp is not null && CoaxMaterials.IsMaterialRow(_param.Name);

    /// <summary>The materials the row can name, and the values of the one it does.</summary>
    internal void OfferCoaxMaterials()
    {
        if (!IsCoaxMaterial) return;
        var (materials, refusal) = CoaxMaterials.From(SchematicTechnology.Of(_schematicVm.EditModel),
            WBondPlacement.ResolveMaterialLibrary(_ownerComp!, _schematicVm.EditModel.SchematicDirectory));
        var usable = CoaxMaterials.Usable(_param.Name, materials);
        SetRuntimeChoices([.. usable.Select(m => m.Name)], "Typed");
        string named = _param.Expression.Trim().Trim('"');
        ValuePreview = named.Length == 0 ? "" : refusal is null && usable.FirstOrDefault(m => m.Name.Equals(named, StringComparison.OrdinalIgnoreCase)) is { } m
            ? _param.Name == CoaxMaterials.Dielectric ? string.Create(CultureInfo.InvariantCulture, $"εr {m.Epsr:G4}") : string.Create(CultureInfo.InvariantCulture, $"{m.Sigma20 / 1e6:G3} MS/m")
            : "not found";
    }

    /// <summary>
    /// A new F on an MLIN, CPWG or SLIN stated as E at F moves E with it, so the line keeps its length — one undo
    /// step for both (<see cref="LineEntryConversion.WithFrequency"/>). False, and nothing done, for anything else.
    /// </summary>
    private bool TryRetuneLineFrequency(string fExpression, string fUnit)
    {
        if (_param.Name != "F" || _ownerComp is null) return false;
        var retuned = LineEntryConversion.WithFrequency(
            _ownerComp, SchematicTechnology.Of(_schematicVm.EditModel), fExpression, fUnit);
        if (retuned is null) return false;
        _schematicVm.Execute(new SetParametersCommand(_schematicVm.EditModel, _ownerComp, retuned));
        return true;
    }

    /// <summary>
    /// True when this row can be removed on its own — see
    /// <see cref="ComponentTypeRegistry.IsRemovableParameter"/> for why this is a per-row "×" and
    /// not the "−" button, which removes the last indexed GROUP and cannot reach the first of a
    /// hundred independent names.
    /// </summary>
    public bool CanRemove { get; }

    /// <summary>Tooltip for the per-row "✕" — see the constructor for why it is per-type.</summary>
    public string RemoveTooltip { get; } = "";

    /// <summary>
    /// Removes this one parameter from the component, as a single undo entry.
    ///
    /// <para>Removal is by REFERENCE, not by name: the row already holds the exact
    /// <see cref="EditableParameter"/> it is bound to, so a component that somehow carries two rows
    /// of the same name loses the one the user clicked rather than whichever matched first.</para>
    /// </summary>
    public void RemoveSelf()
    {
        if (!CanRemove || _ownerComp is null) return;

        var updated = _ownerComp.Parameters
                                .Where(p => !ReferenceEquals(p, _param))
                                .Select(p => p.Clone())
                                .ToList();
        if (updated.Count == _ownerComp.Parameters.Count) return;   // not ours — change nothing

        _schematicVm.Execute(new SetParametersCommand(_schematicVm.EditModel, _ownerComp, updated));
    }

    /// <summary>Commit a unit selection to the model (no-op if unchanged).</summary>
    public void CommitUnit(string unit)
    {
        // The combo is greyed for a fixed parameter; this is the write it guards. See
        // ExpressionEnabled for why a live unit picker beside a frozen value is still an edit.
        if (!ExpressionEnabled) return;

        if (unit == _param.Unit) return;
        if (_cellUnit is not null)
        {
            if (unit == CellVariableUnit) return;   // the list opening on what is stored, not a choice
            if (unit == "None" && _param.Expression.Length > 0) unit = "";
        }
        if (TryRetuneLineFrequency(_param.Expression, unit)) return;
        _schematicVm.Execute(new EditParameterCommand(_schematicVm.EditModel, _param, _param.Expression, unit));
    }

    /// <summary>Refresh staged values from the model (called after external edits or undo).</summary>
    public void RefreshFromModel()
    {
        RefreshTuning();
        _isRefreshing = true;
        StagedName       = _param.Name;
        StagedExpression = _param.Expression;   // fires OnStagedExpressionChanged → RecomputePreview
        if (_cellUnit is null) StagedUnit = _param.Unit; else ShowCellVariableUnit();
        ShowOnSchematic  = _param.ShowOnSchematic;
        NameError        = "";
        SelectedEnumIndex = ParseEnumIndex(_param.Expression);
        if (IsLayerChoiceParam)
        {
            // Re-resolve on every refresh (not just at construction) so a stackup edit made while
            // the editor is open — a conductor newly marked IsGroundReference, a renamed layer — is
            // picked up in the picker's own option list (gate 9's "a later stackup edit is picked
            // up again"), not only in what SubstrateResolver itself later resolves at run time.
            // RecomputeLayerChoiceOptions() raises LayerChoiceOptions' own PropertyChanged itself,
            // and ONLY when the content genuinely changed — see its doc comment for why an
            // unconditional raise here would reintroduce the "selection doesn't stick" bug.
            RecomputeLayerChoiceOptions();
            OnPropertyChanged(nameof(SelectedLayerChoice));
            OnPropertyChanged(nameof(LayerChoiceMissingWarning));
            OnPropertyChanged(nameof(HasLayerChoiceMissingWarning));
            OnPropertyChanged(nameof(LayerChoiceTooltip));
        }
        if (IsLayerChecklistParam) RecomputeLayerChecklist();
        if (IsChoiceParam)
        {
            // The option list itself is NOT re-read here: it comes from the cell's published
            // interface, which cannot change while this schematic is open. Only the selection and
            // its warning follow the model.
            OnPropertyChanged(nameof(SelectedChoice));
            OnPropertyChanged(nameof(ChoiceUnsupportedWarning));
            OnPropertyChanged(nameof(HasChoiceUnsupportedWarning));
        }
        _isRefreshing = false;
        RecomputePreview();   // also recompute in case the expression text was unchanged but a
                              // referenced value elsewhere in the schematic changed
    }

    // ── Preview computation ────────────────────────────────────────────────────

    /// <summary>
    /// Recomputes the value preview from the current staged expression, evaluated against the
    /// schematic's current state, with the honest "=" / "≈" prefix of expressions.md §9.1. Shows a
    /// preview ONLY when:
    ///   • the owner is not an SDD device (its equations aren't scalar-evaluable here);
    ///   • the expression is more than a bare number/blank (no "= 2.5" noise on a literal);
    ///   • evaluation succeeds and yields a single Real (or Complex) value.
    /// Any parse/resolve/cycle/type error, or a non-scalar result (e.g. a Cube/sweep), yields an
    /// empty preview (no error surfaced). All failure is swallowed — a preview never throws.
    /// </summary>
    private void RecomputePreview()
    {
        if (IsCoaxMaterial) { OfferCoaxMaterials(); return; }
        ValuePreview = ComputePreview(StagedExpression);
    }

    private string ComputePreview(string expression)
    {
        // Gate 1: SDD → never evaluate (device-equation params, not scalar).
        if (_ownerSymbol is SymbolKind.Sdd) return "";

        // Gate 2: blank or bare-number → no preview (a literal needs no "≈").
        string expr = expression.Trim();
        if (expr.Length == 0) return "";
        if (IsBareNumber(expr)) return "";

        try
        {
            var scope = DesignScope.Build(_schematicVm.EditModel, selfName: _param.Name);
            // No unit passed: preview shows the RAW evaluated value (display-unit scaling deferred;
            // and the engine's Units table is ASCII-keyed, mismatching the glyph ComboBox strings).
            var value = new Evaluator().Eval(expr, scope);

            // Gate 3: only scalar Real / Complex preview (Cube/Bool/String/All ⇒ no preview).
            // Honest "=" / "≈" prefix per expressions.md §9.1 — shared with the analysis-dialog hint:
            // "=" when the shown digits reconstruct the value, "≈" only when genuinely rounded.
            return AnalysisPreviewHelper.FormatValueHonest(value);
        }
        catch
        {
            // Unresolved name, parse error, cycle, type error, domain error, division by zero, …
            // → simply no preview. The preview is advisory and must never raise to the user.
            return "";
        }
    }

    /// <summary>True if the trimmed text is just a numeric literal (so a preview would be noise).</summary>
    private static bool IsBareNumber(string s)
        => NumericText.TryParseDouble(s, out _);
}
