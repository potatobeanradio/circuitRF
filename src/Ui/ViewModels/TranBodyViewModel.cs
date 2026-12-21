using System;
using System.Linq;
using CircuitRF.Core.Design;
using CommunityToolkit.Mvvm.ComponentModel;

namespace CircuitRF.Ui.ViewModels;

/// <summary>
/// The Transient analysis card body (type=tran, brief-trn-1 R-trn1-12). Every field is the directive's raw text, resolved at run
/// time. Stop, Step, Method, Initial state and Solver are on the card; every other key under More (brief TRN-5 R-trn5-4), the
/// ngspice-only ones enabled only with that solver. brief VCK-3 R-vck3-2 — the Solver row (<see cref="SolverRow"/>) is shown only
/// while some external solver is discovered or the bench names one, and follows discovery live; a bench that already names a solver
/// while none is found keeps saying it, greyed, with the note beneath, and its run is refused rather than run native.
/// </summary>
public sealed partial class TranBodyViewModel : ObservableObject
{
    public static readonly string[] MethodOptions = [TransientAnalysis.MethodTrap, TransientAnalysis.MethodGear2];
    public static readonly string[] MethodHelp =
    [
        "trap — trapezoidal: second order, keeps an undamped ring's amplitude; can ring after a sharp edge",
        "gear2 — second-order backward difference: damps ringing, and slightly damps real oscillations at coarse steps",
    ];

    public static readonly string[] InitialOptions = [TransientAnalysis.InitialOp, TransientAnalysis.InitialZero];
    public static readonly string[] InitialHelp =
    [
        "op — start from the DC operating point, the IC nets held during it",
        "zero — every voltage and current starts at 0 (the IC nets at their values), with no DC solve",
    ];

    public TranBodyViewModel()
    {
        SolverRow.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(SolverRowViewModel.Selected)) return;
            OnPropertyChanged(nameof(IsNgspice));
            OnPropertyChanged(nameof(IsExternal));
            OnPropertyChanged(nameof(IsVacask));
        };
    }

    /// <summary>The Solver row: native, ngspice and VACASK, each offered only while it is discovered (brief VCK-3 R-vck3-2).</summary>
    public SolverRowViewModel SolverRow { get; } = new(Analysis.SolverNgspice, Analysis.SolverVacask);

    [ObservableProperty] private string _stop = "1e-6";
    [ObservableProperty] private string _step = "";
    [ObservableProperty] private string _method = TransientAnalysis.MethodTrap;
    [ObservableProperty] private string _initialState = TransientAnalysis.InitialOp;
    [ObservableProperty] private string _start = "0";
    [ObservableProperty] private string _maxStep = "auto";
    [ObservableProperty] private string _relTol = "1e-3";
    [ObservableProperty] private string _vTol = "1e-6";
    [ObservableProperty] private string _iTol = "1e-12";
    [ObservableProperty] private string _ic = "";
    [ObservableProperty] private bool _saveSteps;
    [ObservableProperty] private string _maxSteps = TransientAnalysis.MaxStepsDefault;
    [ObservableProperty] private bool _moreExpanded;

    // The ngspice-only keys (brief TRN-5 R-trn5-4): under More, enabled only with the ngspice solver, which reads them.
    public static readonly string[] SpiceLinesOptions = [TransientAnalysis.SpiceLinesDefault, "rlgc"];
    public static readonly string[] SpiceLinesHelp =
    [
        "refuse — a transmission line is not written for ngspice; the run names it",
        "rlgc — each line written as ngspice's own lossy line, fitted at Line fit frequency, its error reported",
    ];
    public static readonly string[] SpiceFitOptions = [TransientAnalysis.SpiceFitDefault, "yes"];
    public static readonly string[] SpiceFitHelp =
    [
        "no — a filter, or another frequency-defined element, is not written; the run names it",
        "yes — each written as a subcircuit of circuitRF's own rational fit, labelled in the result",
    ];

    [ObservableProperty] private string _spiceOptions = "";
    [ObservableProperty] private string _spiceLines = TransientAnalysis.SpiceLinesDefault;
    [ObservableProperty] private string _spiceLineFreq = TransientAnalysis.SpiceLineFreqDefault;
    [ObservableProperty] private string _spiceFit = TransientAnalysis.SpiceFitDefault;

    /// <summary>Whether the ngspice-only keys apply: the solver is ngspice.</summary>
    public bool IsNgspice => SolverRow.Selected == Analysis.SolverNgspice;

    // brief VCK-6: transient noise, VACASK's alone — under More, enabled only with that solver.
    [ObservableProperty] private bool _noise;
    [ObservableProperty] private string _noiseFMax = "";
    [ObservableProperty] private string _noiseSeed = TransientAnalysis.NoiseSeedDefault;

    /// <summary>Whether the VACASK-only keys apply: the solver is VACASK.</summary>
    public bool IsVacask => SolverRow.Selected == Analysis.SolverVacask;

    /// <summary>Whether an external solver runs it: the keys both decks read (the fit of a frequency-defined element) apply.</summary>
    public bool IsExternal => SolverRow.Selected != Analysis.SolverNative;

    public string SpiceLinesDescription => SpiceLinesHelp[Math.Max(0, Array.IndexOf(SpiceLinesOptions, SpiceLines))];
    partial void OnSpiceLinesChanged(string value) => OnPropertyChanged(nameof(SpiceLinesDescription));

    public string SpiceFitDescription => SpiceFitHelp[Math.Max(0, Array.IndexOf(SpiceFitOptions, SpiceFit))];
    partial void OnSpiceFitChanged(string value)
    {
        OnPropertyChanged(nameof(SpiceFitDescription));
        SolverRow.SnpAsUnstated = Analysis.SnpAsOf(new TransientAnalysis("") { SpiceFit = value });
    }


    // ── brief MTR-2/MTR-3: what a modulated run keeps ──────────────────────
    public static readonly string[] StoreOptions = [TransientAnalysis.StoreAuto, TransientAnalysis.StoreBaseband, TransientAnalysis.StoreRf];
    public static readonly string[] StoreHelp =
    [
        "auto — baseband when the schematic has a MOD_Source, every output point otherwise",
        "baseband — the envelopes about the MOD_Source's Fc, measured as the envelope analysis measures them (PSD, ACLR, EVM)",
        "rf — every output point of the waveform",
    ];

    [ObservableProperty] private string _store = TransientAnalysis.StoreAuto;
    [ObservableProperty] private string _storeHarm = TransientAnalysis.StoreHarmDefault;
    [ObservableProperty] private string _measureFrom = TransientAnalysis.MeasureFromDefault;

    /// <summary>The highest frequency a MOD_Source on the schematic plays (its Fc), or null when there is none; 0 when one is
    /// there but its Fc is not a plain number.</summary>
    public double? ModSourceHz { get; private set; }

    /// <summary>Reads the schematic's MOD_Sources, for the RF-rate warning.</summary>
    public TranBodyViewModel UseSchematic(CircuitRF.Design.Schematic.SchematicEditModel model)
    {
        var fcs = model.Components.Where(c => c.Symbol == CircuitRF.Design.Schematic.SymbolKind.ModSource)
                                  .Select(c => c.Parameters.FirstOrDefault(p => p.Name == "Fc") is { } fc ? Number(fc.Expression, fc.Unit) ?? 0 : 0)
                                  .ToList();
        ModSourceHz = fcs.Count == 0 ? null : fcs.Max();
        OnPropertyChanged(nameof(StoreWarning));
        return this;
    }

    public string StoreDescription => StoreHelp[Math.Max(0, Array.IndexOf(StoreOptions, Store))];

    /// <summary>The warning under Store: RF storage of a modulated bench keeps every carrier cycle. Empty otherwise; its row is kept
    /// either way, so nothing below moves.</summary>
    public string StoreWarning
    {
        get
        {
            if (Store != TransientAnalysis.StoreRf || ModSourceHz is not { } fc) return "";
            if (fc > 0 && Number(Stop, null) is { } stop && stop > 0)
                return string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "RF rate stores every carrier cycle: about {0} points per net", Points(stop * 20 * fc));
            return "RF rate stores every carrier cycle";
        }
    }

    private static string Points(double n) => n >= 1e9 ? $"{n / 1e9:0.#} billion" : n >= 1e6 ? $"{n / 1e6:0.#} million"
        : n >= 1e3 ? $"{n / 1e3:0.#} thousand" : $"{n:0}";

    private static double? Number(string text, string? unit)
    {
        try
        {
            var v = new CircuitRF.Core.Expressions.Evaluator().Eval(text, new CircuitRF.Core.Expressions.Scope("card"),
                                                                     string.IsNullOrWhiteSpace(unit) ? null : unit);
            return v.Kind == CircuitRF.Core.Expressions.ValueKind.Real ? v.AsReal() : null;
        }
        catch (Exception) { return null; }
    }

    partial void OnStoreChanged(string value)
    {
        OnPropertyChanged(nameof(StoreDescription));
        OnPropertyChanged(nameof(StoreWarning));
    }

    public string MethodDescription => MethodHelp[Math.Max(0, Array.IndexOf(MethodOptions, Method))];
    partial void OnMethodChanged(string value) => OnPropertyChanged(nameof(MethodDescription));

    public string InitialDescription => InitialHelp[Math.Max(0, Array.IndexOf(InitialOptions, InitialState))];
    partial void OnInitialStateChanged(string value) => OnPropertyChanged(nameof(InitialDescription));

    /// <summary>A transient needs a Stop.</summary>
    public bool IsValid => Stop.Trim().Length > 0;
    partial void OnStopChanged(string value)
    {
        OnPropertyChanged(nameof(IsValid));
        OnPropertyChanged(nameof(StoreWarning));
    }

    public static TranBodyViewModel FromAnalysis(TransientAnalysis a) => new TranBodyViewModel
    {
        Stop = a.StopExpr, Step = a.StepExpr,
        Method = Array.IndexOf(MethodOptions, a.Method.Trim().ToLowerInvariant()) >= 0 ? a.Method.Trim().ToLowerInvariant() : a.Method,
        InitialState = Array.IndexOf(InitialOptions, a.InitialState.Trim().ToLowerInvariant()) >= 0 ? a.InitialState.Trim().ToLowerInvariant() : a.InitialState,
        Start = a.StartExpr, MaxStep = a.MaxStepExpr, RelTol = a.RelTolExpr, VTol = a.VTolExpr, ITol = a.ITolExpr, Ic = a.IcExpr,
        SaveSteps = a.SaveStepsOn, MaxSteps = a.MaxStepsExpr,
        SpiceOptions = a.SpiceOptions,
        SpiceLines = Array.IndexOf(SpiceLinesOptions, a.SpiceLines.Trim().ToLowerInvariant()) >= 0 ? a.SpiceLines.Trim().ToLowerInvariant() : a.SpiceLines,
        SpiceLineFreq = a.SpiceLineFreq,
        SpiceFit = Array.IndexOf(SpiceFitOptions, a.SpiceFit.Trim().ToLowerInvariant()) >= 0 ? a.SpiceFit.Trim().ToLowerInvariant() : a.SpiceFit,
        Store = Array.IndexOf(StoreOptions, a.Store.Trim().ToLowerInvariant()) >= 0 ? a.Store.Trim().ToLowerInvariant() : a.Store,
        StoreHarm = a.StoreHarmExpr, MeasureFrom = a.MeasureFromExpr,
        Noise = a.Noise, NoiseFMax = a.NoiseFMaxExpr, NoiseSeed = a.NoiseSeedExpr,
    }.WithSolver(a.Solver);

    private TranBodyViewModel WithSolver(string solver)
    {
        SolverRow.Selected = solver.Trim().Length == 0 ? Analysis.SolverNative : solver.Trim().ToLowerInvariant();
        return this;
    }

    public TransientAnalysis BuildAnalysis(string name, bool enabled) => new(name)
    {
        Enabled = enabled,
        StopExpr = Stop.Trim(), StepExpr = Step.Trim(), Method = Method, InitialState = InitialState,
        Solver = SolverRow.Selected,
        StartExpr = Blank(Start, "0"), MaxStepExpr = Blank(MaxStep, "auto"), RelTolExpr = Blank(RelTol, "1e-3"),
        VTolExpr = Blank(VTol, "1e-6"), ITolExpr = Blank(ITol, "1e-12"), IcExpr = Ic.Trim(),
        SaveSteps = SaveSteps ? "yes" : Analysis.NoiseDefault, MaxStepsExpr = Blank(MaxSteps, TransientAnalysis.MaxStepsDefault),
        // On the native solver the ngspice-only keys go back to their defaults: the native run refuses any of them set, and the
        // card greys their fields, so a value left behind by switching from ngspice could not be cleared.
        SpiceOptions = Ng ? SpiceOptions.Trim() : "",
        SpiceLines = Ng ? Blank(SpiceLines, TransientAnalysis.SpiceLinesDefault) : TransientAnalysis.SpiceLinesDefault,
        SpiceLineFreq = Ng ? Blank(SpiceLineFreq, TransientAnalysis.SpiceLineFreqDefault) : TransientAnalysis.SpiceLineFreqDefault,
        SpiceFit = IsExternal ? Blank(SpiceFit, TransientAnalysis.SpiceFitDefault) : TransientAnalysis.SpiceFitDefault,
        Store = Blank(Store, TransientAnalysis.StoreAuto), StoreHarmExpr = Blank(StoreHarm, TransientAnalysis.StoreHarmDefault),
        MeasureFromExpr = Blank(MeasureFrom, TransientAnalysis.MeasureFromDefault),
        // the noise keys are VACASK's; the other solvers refuse them, so switching away puts them back to their defaults
        NoiseExpr = IsVacask && Noise ? "yes" : Analysis.NoiseDefault,
        NoiseFMaxExpr = IsVacask && Noise ? NoiseFMax.Trim() : "",
        NoiseSeedExpr = IsVacask && Noise ? Blank(NoiseSeed, TransientAnalysis.NoiseSeedDefault) : TransientAnalysis.NoiseSeedDefault,
    };

    private bool Ng => IsNgspice;

    private static string Blank(string v, string def) => v.Trim().Length == 0 ? def : v.Trim();
}
