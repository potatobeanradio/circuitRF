using System;
using System.Collections.Generic;
using System.Linq;
using CircuitRF.Core.Design;
using CommunityToolkit.Mvvm.ComponentModel;

namespace CircuitRF.Ui.ViewModels;

/// <summary>
/// The DPD analysis card body (type=dpd, docs/design/dpd.md §7). Every field is the directive key's raw text, read and
/// resolved at run time; a value equal to the key's default is not written back (<see cref="DpdAnalysis.NonDefault"/>). The signal
/// path, drive and conditioning are on the Setup tab; the model, its own fields and the learning on Model; multi-band DPD and how the
/// PA envelope runs on Bands; the TX / ORx impairments and the IQ-aware options on Impairments; the solver, stop rules, rates and
/// the model sweep on Advanced. <see cref="Summary"/> sums the card up above them.
/// Layout and type sizes follow the Envelope card.
/// </summary>
public sealed partial class DpdBodyViewModel : ObservableObject
{
    public static readonly string[] ModelOptions    = ["Memoryless", "MP", "GMP", "Volterra", "MVolterra", "DDR", "MDDR", "DVR", "RVTDNN", "ARVTDNN", "R2TDNN"];
    public static readonly string[] ModelHelp =
    [
        "Memoryless — a polynomial in |x|: AM-AM / AM-PM correction only",
        "MP — memory polynomial (Kim and Konstantinou 2001): K orders x M taps",
        "GMP — generalized memory polynomial (Morgan et al. 2006): MP plus lagging and leading cross terms",
        "Volterra — baseband Volterra series (Eun and Powers 1997): every odd-order product up to K over M lags; grows fast",
        "MVolterra — modified Volterra: the same products plus the even orders, each an odd product times one |x|",
        "DDR — dynamic deviation reduction Volterra (Zhu, Pedro and Brazil 2006): Volterra terms with at most R delayed factors",
        "MDDR — modified DDR: the same terms plus the even orders, each an odd product times one |x|",
        "DVR — decomposed vector rotation (Zhu 2015): |x| split into K zones at thresholds, rotated by the input phase, M taps",
        "RVTDNN — real-valued time-delay neural network: I/Q of M taps into tanh layers",
        "ARVTDNN — augmented RVTDNN (Wang et al. 2019): adds |x|, |x|², |x|³ of every tap",
        "R2TDNN — residual network (Wu et al. 2020): ARVTDNN inputs plus an identity shortcut, learns only the nonlinear part",
    ];
    public static readonly string[] LearningOptions = ["ILA", "DLA", "ILC"];
    public static readonly string[] LearningHelp =
    [
        "ILA — indirect learning: fit the post-inverse on the PA output, copy it in front; the best iteration is kept",
        "DLA — direct learning: damped Gauss-Newton on the true output error (Zhou and DeBrunner 2007); the best iteration is kept",
        "ILC — iterative learning control: the best input sample by sample (the bound), then the model fitted to it when Fit model is on",
    ];
    public static readonly string[] DriveOptions    = ["compression", "pin", "pout"];
    public static readonly string[] DriveByOptions  = ["cw", "signal"];
    public static readonly string[] PlantOptions    = ["auto", "single", "lattice"];
    private static readonly string[] RfPointsPicks = ["auto (64)", "32", "16"];
    /// <summary>The picks, plus the analysis's own value when it is another one (128, or a swept variable).</summary>
    public IReadOnlyList<string> RfPointsOptions { get; private init; } = RfPointsPicks;
    public static readonly string[] DriveHelp =
    [
        "compression — the output power at Comp dB gain compression (from a probe run), backed off by the signal PAPR",
        "pin — the original signal at the stated available input power",
        "pout — the drive estimated in one step from the probe run's AM-AM to land near the target output power",
    ];
    public static readonly string[] SolverOptions   = ["ls", "ridge", "rls", "lms"];
    public static readonly string[] PruneOptions    = ["none", "omp", "lasso"];
    public static readonly string[] NodeACompOptions = ["fir", "mp"];
    public static readonly string[] SweepOptions    = ["none", "models"];
    public static readonly string[] GainOptions     = ["target_pout", "small_signal", "peak"];
    public static readonly string[] CompRefOptions  = ["small_signal", "peak"];
    public static readonly string[] PaprRefOptions  = ["original", "cfr"];

    [ObservableProperty] private string _envelope = "";
    [ObservableProperty] private string _source = "";
    [ObservableProperty] private string _output = "";
    [ObservableProperty] private string _model = "MP";
    [ObservableProperty] private string _k = "9";
    [ObservableProperty] private string _m = "4";
    [ObservableProperty] private string _kb = "3";
    [ObservableProperty] private string _lb = "2";
    [ObservableProperty] private string _mb = "2";
    [ObservableProperty] private string _kc = "3";
    [ObservableProperty] private string _lc = "2";
    [ObservableProperty] private string _mc = "2";
    [ObservableProperty] private string _learning = "ILA";
    [ObservableProperty] private string _iterations = "6";
    [ObservableProperty] private string _step = "1";
    [ObservableProperty] private string _stopNmse = "0.05";
    [ObservableProperty] private string _rollback = "0.5";
    [ObservableProperty] private string _train = "0.5";
    [ObservableProperty] private string _solver = "ls";
    [ObservableProperty] private string _lambda = "auto";
    [ObservableProperty] private string _gain = "target_pout";
    [ObservableProperty] private string _drive = "compression";
    [ObservableProperty] private string _comp = "4";
    [ObservableProperty] private string _compRef = "small_signal";
    [ObservableProperty] private string _paprRef = "original";
    [ObservableProperty] private string _probe = "auto";
    [ObservableProperty] private string _driveBy = "cw";
    [ObservableProperty] private string _knownGain = "";
    [ObservableProperty] private string _poutTol = "0.1";
    [ObservableProperty] private string _pin = "";
    [ObservableProperty] private string _pout = "";
    [ObservableProperty] private string _cfr = "8";
    [ObservableProperty] private string _rate = "auto";
    [ObservableProperty] private string _correctionBW = "full";
    [ObservableProperty] private string _rolloff = "0.5";
    [ObservableProperty] private string _r = "1";
    [ObservableProperty] private string _nnHidden = "24,24";
    [ObservableProperty] private string _nnEpochs = "100";
    [ObservableProperty] private string _nnRate = "2e-3";
    [ObservableProperty] private string _nodeA = "";
    [ObservableProperty] private string _nodeAComp = "fir";
    [ObservableProperty] private string _nodeATaps = "32";
    [ObservableProperty] private string _nodeAProbe = "-20";
    [ObservableProperty] private string _forgetting = "1";
    [ObservableProperty] private string _lmsStep = "0.5";
    [ObservableProperty] private string _epochs = "5";
    [ObservableProperty] private string _prune = "none";
    [ObservableProperty] private string _pruneTerms = "16";
    [ObservableProperty] private string _sweep = "none";
    [ObservableProperty] private string _sweepModels = "MP,GMP,DDR";
    [ObservableProperty] private string _sweepK = "3,5,7,9";
    [ObservableProperty] private string _sweepM = "1,2,3,4";
    [ObservableProperty] private string _verify = "0";
    [ObservableProperty] private bool _ilcFit = true;
    [ObservableProperty] private bool _multiBand;
    [ObservableProperty] private bool _subBand;
    [ObservableProperty] private string _subBandK = "2";
    [ObservableProperty] private string _bandMix = "auto";
    [ObservableProperty] private string _bandRate = "auto";
    [ObservableProperty] private string _plant = "auto";
    [ObservableProperty] private string _bands = "auto";
    [ObservableProperty] private string _bandWindow = "7";
    [ObservableProperty] private string _bandTaper = "0.3";
    [ObservableProperty] private string _mixOrder = "env";
    [ObservableProperty] private string _rfPoints = RfPointsPicks[0];
    [ObservableProperty] private string _conjK = "0";
    [ObservableProperty] private string _conjM = "0";
    [ObservableProperty] private string _iqTaps = "3";
    [ObservableProperty] private string _txDacBits = "off";
    [ObservableProperty] private string _txDacFs = "12";
    [ObservableProperty] private string _txDacFilterBW = "off";
    [ObservableProperty] private string _txDacFilterOrder = "5";
    [ObservableProperty] private string _txIqGain = "0";
    [ObservableProperty] private string _txIqPhase = "0";
    [ObservableProperty] private string _txIqSkew = "0";
    [ObservableProperty] private string _txLoLeak = "off";
    [ObservableProperty] private string _txPhaseNoise = "off";
    [ObservableProperty] private string _txCfo = "0";
    [ObservableProperty] private string _txBbBW = "off";
    [ObservableProperty] private string _txBbOrder = "5";
    [ObservableProperty] private string _orxBW = "off";
    [ObservableProperty] private string _orxOrder = "5";
    [ObservableProperty] private string _orxAdcBits = "off";
    [ObservableProperty] private string _orxAdcFs = "12";
    [ObservableProperty] private string _orxIqGain = "0";
    [ObservableProperty] private string _orxIqPhase = "0";
    [ObservableProperty] private string _orxDc = "off";
    [ObservableProperty] private string _orxPhaseNoise = "off";
    [ObservableProperty] private string _orxSnr = "off";
    [ObservableProperty] private string _orxGainError = "0";
    [ObservableProperty] private string _impSeed = "1";
    [ObservableProperty] private bool _iqCorrector = false;
    [ObservableProperty] private bool _txZoh = false;
    [ObservableProperty] private bool _loShared = true;
    [ObservableProperty] private bool _oddOnly = false;
    [ObservableProperty] private bool _refBandLimit = true;
    [ObservableProperty] private int _selectedTab;
    [ObservableProperty] private bool _showTx = true;
    [ObservableProperty] private bool _showOrx;
    [ObservableProperty] private bool _showIq;

    /// <summary>The bench's envelope analyses, named in the Envelope hint.</summary>
    public IReadOnlyList<string> EnvelopeNames { get; private set; } = [];

    public bool HasEnvelope => EnvelopeNames.Count > 0;

    public string EnvelopeHint => EnvelopeNames.Count == 0
        ? "The bench needs an envelope analysis: it is the measurement (its Stop, Accuracy and Warmup are used)."
        : $"Envelope analyses on the bench: {string.Join(", ", EnvelopeNames)} (blank = the only one).";

    public DpdBodyViewModel UseSchematic(CircuitRF.Design.Schematic.SchematicEditModel model)
    {
        EnvelopeNames = model.Analyses.OfType<EnvelopeAnalysis>().Select(e => e.Name).ToList();
        OnPropertyChanged(nameof(EnvelopeHint)); OnPropertyChanged(nameof(HasEnvelope));
        return this;
    }

    public string ModelDescription    => Help(ModelOptions, ModelHelp, Model);
    public string LearningDescription => Help(LearningOptions, LearningHelp, Learning);
    public string DriveDescription    => Help(DriveOptions, DriveHelp, Drive);
    public bool IsGmp         => Model.Equals("GMP", StringComparison.OrdinalIgnoreCase);
    public bool IsCompression => Drive.Equals("compression", StringComparison.OrdinalIgnoreCase);
    public bool IsPin         => Drive.Equals("pin", StringComparison.OrdinalIgnoreCase);
    public bool IsPout        => Drive.Equals("pout", StringComparison.OrdinalIgnoreCase);
    public bool IsRidge       => Solver.Equals("ridge", StringComparison.OrdinalIgnoreCase);
    public bool IsRls         => Solver.Equals("rls", StringComparison.OrdinalIgnoreCase);
    public bool IsLms         => Solver.Equals("lms", StringComparison.OrdinalIgnoreCase);
    public bool IsNn          => Model.Trim().ToUpperInvariant() is "RVTDNN" or "ARVTDNN" or "R2TDNN";
    public bool IsDdr         => Model.Trim().ToUpperInvariant() is "DDR" or "MDDR";
    public bool IsPolynomialFamily => Model.Trim().ToUpperInvariant() is "MEMORYLESS" or "MP" or "GMP";
    public bool IsIlc         => Learning.Equals("ILC", StringComparison.OrdinalIgnoreCase);
    public bool IsPruned      => !Prune.Equals("none", StringComparison.OrdinalIgnoreCase);
    public bool IsCase2       => NodeA.Trim().Length > 0;
    public bool IsSweep       => Sweep.Equals("models", StringComparison.OrdinalIgnoreCase);
    public bool IsBandLimited => !CorrectionBW.Trim().Equals("full", StringComparison.OrdinalIgnoreCase) && CorrectionBW.Trim().Length > 0;

    // Multi-band DPD has its own model and learns by ILA (DpdRunner), so a model's own fields show only without it.
    public bool ShowGmp       => IsGmp && !MultiBand;
    public bool ShowNn        => IsNn && !MultiBand;
    public bool UsesK         => !ShowNn;
    public bool ShowDdr       => IsDdr && !MultiBand;
    public bool ShowOddOnly   => IsPolynomialFamily && !MultiBand;
    public bool ShowPruneTerms => IsPruned && !MultiBand;
    public bool ShowIlcFit    => IsIlc && !MultiBand;
    private bool IsPlant(string v) => Plant.Trim().Equals(v, StringComparison.OrdinalIgnoreCase);
    /// <summary>The run can take the lattice: asked for, or auto with multi-band and no sub-band correction.</summary>
    public bool UsesLattice   => IsPlant("lattice") || (IsPlant("auto") && MultiBand && !SubBand);
    public bool UsesBands     => MultiBand || IsPlant("lattice");
    public bool UsesAutoBands => UsesBands && Bands.Trim().ToLowerInvariant() is "" or "auto";
    public bool UsesSubBand   => MultiBand && SubBand;

    /// <summary>The card in one line, above the tabs.</summary>
    public string Summary
    {
        get
        {
            // a setting written as a variable (swept) reads "K = order", a number "K9"
            static string Key(string k, string v) => v.Trim().Length > 0 && !char.IsDigit(v.Trim()[0]) ? $"{k} = {v.Trim()}" : k + v;
            string model = MultiBand ? $"Multi-band {Key("K", K)} {Key("M", M)}" : IsNn ? $"{Model} {Key("M", M)}" : $"{Model} {Key("K", K)} {Key("M", M)}";
            string drive = IsPin ? $"Pin {(Pin.Trim().Length > 0 ? Pin + " dBm" : "= Pavg")}" : IsPout ? $"{Key("Pout ", Pout.Trim().Length > 0 ? Pout.Trim() + " dBm" : "missing").Replace("  ", " ")}" : $"P{Comp}dB back-off";
            var parts = new List<string>
            {
                model, $"{(MultiBand ? "ILA" : Learning)} x{Iterations}", drive,
                Cfr.Trim().Equals("off", StringComparison.OrdinalIgnoreCase) ? "no CFR" : $"CFR {Cfr} dB", $"PA envelope {Plant}",
            };
            if (RfPoints != RfPointsPicks[0] && !IsPlant("lattice")) parts.Add($"{RfPoints} RF points");
            if (HasImpairments) parts.Add("impairments on");
            return string.Join(" \u00b7 ", parts);
        }
    }

    private bool HasImpairments =>
        TxZoh || new[] { TxDacBits, TxDacFilterBW, TxBbBW, TxLoLeak, TxPhaseNoise, OrxBW, OrxAdcBits, OrxDc, OrxPhaseNoise, OrxSnr }
            .Any(v => v.Trim().Length > 0 && !v.Trim().Equals("off", StringComparison.OrdinalIgnoreCase))
        || new[] { TxIqGain, TxIqPhase, TxIqSkew, TxCfo, OrxIqGain, OrxIqPhase, OrxGainError }.Any(v => v.Trim().Length > 0 && v.Trim() != "0");

    private static readonly string[] Derived =
        [nameof(Summary), nameof(UsesK), nameof(ShowGmp), nameof(ShowNn), nameof(ShowDdr), nameof(ShowOddOnly), nameof(ShowIlcFit), nameof(ShowPruneTerms),
         nameof(UsesLattice), nameof(UsesBands), nameof(UsesAutoBands), nameof(UsesSubBand)];

    /// <summary>Any field can change the summary and what applies, so each change refreshes them.</summary>
    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is null || Derived.Contains(e.PropertyName)) return;
        foreach (var n in Derived) base.OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(n));
    }

    partial void OnModelChanged(string value)
    {
        OnPropertyChanged(nameof(ModelDescription)); OnPropertyChanged(nameof(IsGmp)); OnPropertyChanged(nameof(IsDdr));
        OnPropertyChanged(nameof(IsPolynomialFamily)); OnPropertyChanged(nameof(IsNn));
    }
    partial void OnLearningChanged(string value) { OnPropertyChanged(nameof(LearningDescription)); OnPropertyChanged(nameof(IsIlc)); }
    partial void OnPruneChanged(string value)    => OnPropertyChanged(nameof(IsPruned));
    partial void OnSweepChanged(string value)    => OnPropertyChanged(nameof(IsSweep));
    partial void OnNodeAChanged(string value)    => OnPropertyChanged(nameof(IsCase2));
    partial void OnDriveChanged(string value)
    {
        OnPropertyChanged(nameof(DriveDescription)); OnPropertyChanged(nameof(IsCompression));
        OnPropertyChanged(nameof(IsPin)); OnPropertyChanged(nameof(IsPout)); OnPropertyChanged(nameof(IsValid));
    }
    partial void OnPoutChanged(string value)         => OnPropertyChanged(nameof(IsValid));
    partial void OnSolverChanged(string value)
    {
        OnPropertyChanged(nameof(IsRidge)); OnPropertyChanged(nameof(IsRls)); OnPropertyChanged(nameof(IsLms));
    }
    partial void OnCorrectionBWChanged(string value) => OnPropertyChanged(nameof(IsBandLimited));

    /// <summary>A target-Pout drive needs its Pout; everything else has a default.</summary>
    public bool IsValid => !IsPout || Pout.Trim().Length > 0;

    private static string Help(string[] options, string[] help, string value)
    {
        int i = Array.FindIndex(options, o => o.Equals(value?.Trim(), StringComparison.OrdinalIgnoreCase));
        return i < 0 ? "" : help[i];
    }

    private static bool Yes(string v) => v.Trim().ToLowerInvariant() is "yes" or "true" or "on" or "1";

    private static string RfPick(string v) => v.Trim().ToLowerInvariant() is "" or "auto" ? RfPointsPicks[0] : v.Trim();

    private static string Canon(string[] options, string v) =>
        options.FirstOrDefault(o => o.Equals(v.Trim(), StringComparison.OrdinalIgnoreCase)) ?? v;

    public static DpdBodyViewModel FromAnalysis(DpdAnalysis a, CircuitRF.Design.Schematic.SchematicEditModel model)
    {
        var vm = new DpdBodyViewModel
        {
            Envelope = a.Get("Envelope"),
            Source = a.Get("Source"),
            Output = a.Get("Output"),
            Model = a.Get("Model"),
            K = a.Get("K"),
            M = a.Get("M"),
            Kb = a.Get("Kb"),
            Lb = a.Get("Lb"),
            Mb = a.Get("Mb"),
            Kc = a.Get("Kc"),
            Lc = a.Get("Lc"),
            Mc = a.Get("Mc"),
            Learning = a.Get("Learning"),
            Iterations = a.Get("Iterations"),
            Step = a.Get("Step"),
            StopNmse = a.Get("StopNmse"),
            Rollback = a.Get("Rollback"),
            Train = a.Get("Train"),
            Solver = a.Get("Solver"),
            Lambda = a.Get("Lambda"),
            Gain = a.Get("Gain"),
            Drive = a.Get("Drive"),
            Comp = a.Get("Comp"),
            CompRef = a.Get("CompRef"),
            PaprRef = a.Get("PaprRef"),
            Probe = a.Get("Probe"),
            DriveBy = a.Get("DriveBy"),
            KnownGain = a.Get("KnownGain"),
            PoutTol = a.Get("PoutTol"),
            Pin = a.Get("Pin"),
            Pout = a.Get("Pout"),
            Cfr = a.Get("Cfr"),
            Rate = a.Get("Rate"),
            CorrectionBW = a.Get("CorrectionBW"),
            Rolloff = a.Get("Rolloff"),
            R = a.Get("R"),
            NnHidden = a.Get("NnHidden"),
            NnEpochs = a.Get("NnEpochs"),
            NnRate = a.Get("NnRate"),
            NodeA = a.Get("NodeA"),
            NodeAComp = a.Get("NodeAComp"),
            NodeATaps = a.Get("NodeATaps"),
            NodeAProbe = a.Get("NodeAProbe"),
            Forgetting = a.Get("Forgetting"),
            LmsStep = a.Get("LmsStep"),
            Epochs = a.Get("Epochs"),
            Prune = a.Get("Prune"),
            PruneTerms = a.Get("PruneTerms"),
            Sweep = a.Get("Sweep"),
            SweepModels = a.Get("SweepModels"),
            SweepK = a.Get("SweepK"),
            SweepM = a.Get("SweepM"),
            Verify = a.Get("Verify"),
            IlcFit = Yes(a.Get("IlcFit")),
            MultiBand = Yes(a.Get("MultiBand")),
            SubBand = Yes(a.Get("SubBand")),
            SubBandK = a.Get("SubBandK"),
            BandMix = a.Get("BandMix"),
            BandRate = a.Get("BandRate"),
            Plant = a.Get("Plant"),
            Bands = a.Get("Bands"),
            BandWindow = a.Get("BandWindow"),
            BandTaper = a.Get("BandTaper"),
            MixOrder = a.Get("MixOrder"),
            RfPoints = RfPick(a.Get("RfPoints")),
            RfPointsOptions = RfPointsPicks.Contains(RfPick(a.Get("RfPoints"))) ? RfPointsPicks : [.. RfPointsPicks, RfPick(a.Get("RfPoints"))],
            ConjK = a.Get("ConjK"),
            ConjM = a.Get("ConjM"),
            IqTaps = a.Get("IqTaps"),
            TxDacBits = a.Get("TxDacBits"),
            TxDacFs = a.Get("TxDacFs"),
            TxDacFilterBW = a.Get("TxDacFilterBW"),
            TxDacFilterOrder = a.Get("TxDacFilterOrder"),
            TxIqGain = a.Get("TxIqGain"),
            TxIqPhase = a.Get("TxIqPhase"),
            TxIqSkew = a.Get("TxIqSkew"),
            TxLoLeak = a.Get("TxLoLeak"),
            TxPhaseNoise = a.Get("TxPhaseNoise"),
            TxCfo = a.Get("TxCfo"),
            TxBbBW = a.Get("TxBbBW"),
            TxBbOrder = a.Get("TxBbOrder"),
            OrxBW = a.Get("OrxBW"),
            OrxOrder = a.Get("OrxOrder"),
            OrxAdcBits = a.Get("OrxAdcBits"),
            OrxAdcFs = a.Get("OrxAdcFs"),
            OrxIqGain = a.Get("OrxIqGain"),
            OrxIqPhase = a.Get("OrxIqPhase"),
            OrxDc = a.Get("OrxDc"),
            OrxPhaseNoise = a.Get("OrxPhaseNoise"),
            OrxSnr = a.Get("OrxSnr"),
            OrxGainError = a.Get("OrxGainError"),
            ImpSeed = a.Get("ImpSeed"),
            IqCorrector = Yes(a.Get("IqCorrector")),
            TxZoh = Yes(a.Get("TxZoh")),
            LoShared = Yes(a.Get("LoShared")),
            OddOnly = Yes(a.Get("OddOnly")),
            RefBandLimit = Yes(a.Get("RefBandLimit")),
        };
        vm.Model = Canon(ModelOptions, vm.Model); vm.Learning = Canon(LearningOptions, vm.Learning); vm.Drive = Canon(DriveOptions, vm.Drive); vm.DriveBy = Canon(DriveByOptions, vm.DriveBy); vm.Plant = Canon(PlantOptions, vm.Plant);
        vm.Solver = Canon(SolverOptions, vm.Solver); vm.Gain = Canon(GainOptions, vm.Gain);
        vm.CompRef = Canon(CompRefOptions, vm.CompRef); vm.PaprRef = Canon(PaprRefOptions, vm.PaprRef);
        vm.NodeAComp = Canon(NodeACompOptions, vm.NodeAComp); vm.Prune = Canon(PruneOptions, vm.Prune); vm.Sweep = Canon(SweepOptions, vm.Sweep);
        return vm.UseSchematic(model);
    }

    public DpdAnalysis BuildAnalysis(string name, bool enabled)
    {
        var all = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Envelope"] = Envelope,
            ["Source"] = Source,
            ["Output"] = Output,
            ["Model"] = Model,
            ["K"] = K,
            ["M"] = M,
            ["Kb"] = Kb,
            ["Lb"] = Lb,
            ["Mb"] = Mb,
            ["Kc"] = Kc,
            ["Lc"] = Lc,
            ["Mc"] = Mc,
            ["Learning"] = Learning,
            ["Iterations"] = Iterations,
            ["Step"] = Step,
            ["StopNmse"] = StopNmse,
            ["Rollback"] = Rollback,
            ["Train"] = Train,
            ["Solver"] = Solver,
            ["Lambda"] = Lambda,
            ["Gain"] = Gain,
            ["Drive"] = Drive,
            ["Comp"] = Comp,
            ["CompRef"] = CompRef,
            ["PaprRef"] = PaprRef,
            ["Probe"] = Probe,
            ["DriveBy"] = DriveBy,
            ["KnownGain"] = KnownGain,
            ["PoutTol"] = PoutTol,
            ["Pin"] = Pin,
            ["Pout"] = Pout,
            ["Cfr"] = Cfr,
            ["Rate"] = Rate,
            ["CorrectionBW"] = CorrectionBW,
            ["Rolloff"] = Rolloff,
            ["R"] = R,
            ["NnHidden"] = NnHidden,
            ["NnEpochs"] = NnEpochs,
            ["NnRate"] = NnRate,
            ["NodeA"] = NodeA,
            ["NodeAComp"] = NodeAComp,
            ["NodeATaps"] = NodeATaps,
            ["NodeAProbe"] = NodeAProbe,
            ["Forgetting"] = Forgetting,
            ["LmsStep"] = LmsStep,
            ["Epochs"] = Epochs,
            ["Prune"] = Prune,
            ["PruneTerms"] = PruneTerms,
            ["Sweep"] = Sweep,
            ["SweepModels"] = SweepModels,
            ["SweepK"] = SweepK,
            ["SweepM"] = SweepM,
            ["Verify"] = Verify,
            ["IlcFit"] = IlcFit ? "yes" : "no",
            ["MultiBand"] = MultiBand ? "yes" : "no",
            ["SubBand"] = SubBand ? "yes" : "no",
            ["SubBandK"] = SubBandK,
            ["BandMix"] = BandMix,
            ["BandRate"] = BandRate,
            ["Plant"] = Plant,
            ["Bands"] = Bands,
            ["BandWindow"] = BandWindow,
            ["BandTaper"] = BandTaper,
            ["MixOrder"] = MixOrder,
            ["RfPoints"] = RfPoints == RfPointsPicks[0] ? "auto" : RfPoints,
            ["ConjK"] = ConjK,
            ["ConjM"] = ConjM,
            ["IqTaps"] = IqTaps,
            ["TxDacBits"] = TxDacBits,
            ["TxDacFs"] = TxDacFs,
            ["TxDacFilterBW"] = TxDacFilterBW,
            ["TxDacFilterOrder"] = TxDacFilterOrder,
            ["TxIqGain"] = TxIqGain,
            ["TxIqPhase"] = TxIqPhase,
            ["TxIqSkew"] = TxIqSkew,
            ["TxLoLeak"] = TxLoLeak,
            ["TxPhaseNoise"] = TxPhaseNoise,
            ["TxCfo"] = TxCfo,
            ["TxBbBW"] = TxBbBW,
            ["TxBbOrder"] = TxBbOrder,
            ["OrxBW"] = OrxBW,
            ["OrxOrder"] = OrxOrder,
            ["OrxAdcBits"] = OrxAdcBits,
            ["OrxAdcFs"] = OrxAdcFs,
            ["OrxIqGain"] = OrxIqGain,
            ["OrxIqPhase"] = OrxIqPhase,
            ["OrxDc"] = OrxDc,
            ["OrxPhaseNoise"] = OrxPhaseNoise,
            ["OrxSnr"] = OrxSnr,
            ["OrxGainError"] = OrxGainError,
            ["ImpSeed"] = ImpSeed,
            ["IqCorrector"] = IqCorrector ? "yes" : "no",
            ["TxZoh"] = TxZoh ? "yes" : "no",
            ["LoShared"] = LoShared ? "yes" : "no",
            ["OddOnly"] = OddOnly ? "yes" : "no",
            ["RefBandLimit"] = RefBandLimit ? "yes" : "no",
        };
        // only what differs from a key's default is kept, so a card left alone writes a bare directive
        var d = new DpdAnalysis(name) { Enabled = enabled };
        return d.With(all.Select(kv => new KeyValuePair<string, string>(kv.Key,
            string.Equals(kv.Value.Trim(), DpdAnalysis.Keys.First(k => k.Name == kv.Key).Default, StringComparison.OrdinalIgnoreCase) ? "" : kv.Value)));
    }
}
