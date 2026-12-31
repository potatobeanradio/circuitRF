// ================================================================
//  Trace.cs  —  Trace model  (pure data + logic, no drawing)
//
//  Ported from splotRF/src/Models/Trace.cs — namespace renamed to
//  CircuitRF.Ui.DataDisplay.  Trace.Data stays as SNP (DataSet/
//  DataCube retarget is Phase 7.2).
// ================================================================

using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text;
using NumFlat;
using RfCore;
using CircuitRF.Core.Expressions;

namespace CircuitRF.Render.DataDisplay
{
    // ============================================================
    //  DependentVarFormat
    // ============================================================

    public enum DependentVarFormat
    {
        Complex, Db, Mag, Phase, Real, Imaginary
    }

    public static class DependentVarFormatExtensions
    {
        public static string Description(this DependentVarFormat f) => f switch
        {
            DependentVarFormat.Complex   => "complex",
            DependentVarFormat.Db        => "dB",
            DependentVarFormat.Mag       => "mag",
            DependentVarFormat.Phase     => "phase",
            DependentVarFormat.Real      => "real",
            DependentVarFormat.Imaginary => "imaginary",
            _                            => f.ToString()
        };
    }

    // ============================================================
    //  DerivedParameters
    // ============================================================

    /// <summary>
    /// Network metrics derived from an S-matrix. Appended-to only — the numeric values are
    /// persisted in `.cdd` (TraceConfig.Derived), so existing members must keep their ordinals.
    /// </summary>
    public enum DerivedParameters
    {
        None, SourceStabilityCircle, LoadStabilityCircle, MaxGain, Mu, MuPrime,
        // brief-stability-passivity-touchstone.md — K/|Δ| complete the standard stability set;
        // Passivity is the one metric here that is NOT 2-port-limited (R-stb-6).
        K, DeltaMag, Passivity,
        // 2026-08-19 — group delay, −dφ/dω on the unwrapped S21 phase. APPENDED, like everything
        // else here: the ordinal is persisted in `.cdd`.
        GroupDelay,
        // 2026-09-06 — the two-terminal passive readouts (PassiveMetrics). APPENDED, same rule.
        // These are the numbers a capacitor, inductor or bead is actually specified in, and they
        // are what a vendor's Touchstone file has to be read AS before it can be compared with the
        // model shipped beside it.
        MagZ, Esr, Reactance, Ceff, Leff, QFactor,
    }

    public static class DerivedParametersExtensions
    {
        public static string Description(this DerivedParameters d) => d switch
        {
            DerivedParameters.SourceStabilityCircle => "Source Stability Circles",
            DerivedParameters.LoadStabilityCircle   => "Load Stability Circles",
            DerivedParameters.MuPrime               => "Source Stability, µ'",
            DerivedParameters.Mu                    => "Load Stability, µ",
            DerivedParameters.MaxGain               => "Max Gain",
            DerivedParameters.K                     => "Rollett K",
            DerivedParameters.DeltaMag              => "|Δ|",
            DerivedParameters.Passivity             => "Passivity, σmax",
            DerivedParameters.GroupDelay            => "Group Delay (ns)",
            DerivedParameters.MagZ                  => "|Z| (Ω)",
            DerivedParameters.Esr                   => "ESR (Ω)",
            DerivedParameters.Reactance             => "Reactance X (Ω)",
            DerivedParameters.Ceff                  => "C effective (F)",
            DerivedParameters.Leff                  => "L effective (H)",
            DerivedParameters.QFactor               => "Q",
            _                                       => ""
        };

        /// <summary>
        /// True for metrics that are scalars versus frequency → rectangular plots. Stability
        /// circles are loci in the Γ plane → Smith/Polar. The two do not mix in one plot, which is
        /// what R-stb-5's offer-what-fits gating is built on.
        /// </summary>
        public static bool IsScalarVsFrequency(this DerivedParameters d) =>
            d is DerivedParameters.Mu or DerivedParameters.MuPrime or DerivedParameters.K
              or DerivedParameters.DeltaMag or DerivedParameters.MaxGain
              or DerivedParameters.Passivity or DerivedParameters.GroupDelay
              || d.IsPassiveMetric();

        /// <summary>
        /// True for the two-terminal passive readouts — |Z|, ESR, X, C_eff, L_eff and Q.
        ///
        /// <para><b>They are a separate family from the stability metrics, structurally.</b> Every
        /// member of <c>NetworkMetric</c> is a function of one S-matrix alone. These are functions
        /// of an IMPEDANCE, and which impedance depends on the fixture the part was measured in —
        /// a choice carried on the trace as <see cref="Trace.PassiveExtraction"/> and not derivable
        /// from the file. Group delay set the precedent for a derived quantity that routes past
        /// <c>ToNetworkMetric</c> to its own entry point; this is the second.</para>
        /// </summary>
        /// <summary>
        /// True for a readout that is UNBOUNDED at the self-resonance by construction.
        ///
        /// <para>C_eff = −1/(ωX) and L_eff = X/ω both divide by a reactance that passes through
        /// zero, so both run to infinity as the sweep approaches resonance. That is a property of
        /// the DEFINITION rather than a feature of the part — a 100 nF capacitor's C_eff reads
        /// 100 nF across its whole useful band and 9 µF in the last few points before resonance —
        /// and it is expected: an engineer reading a C_eff curve knows the part stops being a
        /// capacitor at its own resonance and reads the excursion as the resonance. Nothing here
        /// hides it — the autoscale frames the real extremes, so the curve goes where the data
        /// goes. Nothing else on this list has that shape: |Z| and ESR are bounded, and Q goes to
        /// zero at resonance rather than to infinity.</para>
        /// </summary>
        public static bool DivergesAtResonance(this DerivedParameters d) =>
            d is DerivedParameters.Ceff or DerivedParameters.Leff;

        public static bool IsPassiveMetric(this DerivedParameters d) =>
            d is DerivedParameters.MagZ or DerivedParameters.Esr or DerivedParameters.Reactance
              or DerivedParameters.Ceff or DerivedParameters.Leff or DerivedParameters.QFactor;

        /// <summary>Maps to the RfCore passive-metric enum; throws for anything else.</summary>
        public static RfCore.Data.PassiveMetric ToPassiveMetric(this DerivedParameters d) => d switch
        {
            DerivedParameters.MagZ      => RfCore.Data.PassiveMetric.MagZ,
            DerivedParameters.Esr       => RfCore.Data.PassiveMetric.Esr,
            DerivedParameters.Reactance => RfCore.Data.PassiveMetric.Reactance,
            DerivedParameters.Ceff      => RfCore.Data.PassiveMetric.Ceff,
            DerivedParameters.Leff      => RfCore.Data.PassiveMetric.Leff,
            DerivedParameters.QFactor   => RfCore.Data.PassiveMetric.Q,
            _ => throw new ArgumentOutOfRangeException(nameof(d), $"{d} is not a passive metric."),
        };

        /// <summary>True for the Γ-plane loci (Smith/Polar only).</summary>
        public static bool IsCircleLocus(this DerivedParameters d) =>
            d is DerivedParameters.SourceStabilityCircle or DerivedParameters.LoadStabilityCircle;

        /// <summary>
        /// True when the metric is a 2-port formula and therefore needs an ordered port pair.
        /// Passivity is defined for any N and defaults to the whole network (R-stb-6).
        /// </summary>
        /// <remarks>
        /// The passive readouts are excluded because the answer is not a property of the METRIC: a
        /// shunt- or series-through extraction reads S21 and needs an ordered pair, a 1-port
        /// extraction reads S11 and does not. The card asks
        /// <c>PassiveMetrics.NeedsPortPair(extraction)</c> instead.
        /// </remarks>
        public static bool NeedsPortPair(this DerivedParameters d) =>
            d != DerivedParameters.None && d != DerivedParameters.Passivity && !d.IsPassiveMetric();

        /// <summary>
        /// True when the metric is a derivative along the SWEEP rather than a function of one matrix
        /// — so it needs the frequency axis and cannot go through <c>NetworkMetrics.TwoPortMetric</c>.
        /// Group delay is the only one today; <see cref="ToNetworkMetric"/> refuses it for the same
        /// reason <c>NetworkMetric</c> has no member for it.
        /// </summary>
        public static bool IsSweepDerivative(this DerivedParameters d) =>
            d is DerivedParameters.GroupDelay;

        /// <summary>Maps to the RfCore metric enum; throws for non-scalar/None members.</summary>
        public static RfCore.Data.NetworkMetric ToNetworkMetric(this DerivedParameters d) => d switch
        {
            DerivedParameters.Mu        => RfCore.Data.NetworkMetric.Mu,
            DerivedParameters.MuPrime   => RfCore.Data.NetworkMetric.MuPrime,
            DerivedParameters.K         => RfCore.Data.NetworkMetric.K,
            DerivedParameters.DeltaMag  => RfCore.Data.NetworkMetric.DeltaMag,
            DerivedParameters.MaxGain   => RfCore.Data.NetworkMetric.MaxGain,
            DerivedParameters.Passivity => RfCore.Data.NetworkMetric.Passivity,
            _ => throw new ArgumentOutOfRangeException(nameof(d), $"{d} has no NetworkMetric."),
        };
    }

    // ============================================================
    //  CubeTransform / AxisRole / AxisSlice  (Phase 7.2c-a)
    // ============================================================

    /// <summary>Element-wise transform applied to a cube-bound trace value.</summary>
    /// <summary>What a cube trace's values become before they are drawn. <see cref="PhaseUnwrapped"/> needs the
    /// whole curve, so <c>TraceResolve</c> applies it to the values before they reach the trace (GitHub discussion 27);
    /// it is last because <c>.cdd</c> files spell members by name and the menu order is <see cref="Trace.TransformMenuOrder"/>.</summary>
    public enum CubeTransform { None, dB20, dB10, dB, Mag, Phase, Real, Imag, Conj, PhaseUnwrapped }

    /// <summary>How a DataCube axis is consumed when building a 1-D trace.</summary>
    public enum AxisRole { PinToIndex, KeepAsX, FamilyIterate }

    /// <summary>Per-axis slice directive for a cube-bound trace (one entry per cube axis, in axis order).
    /// For a kept sub-range (KeepAsX + RangeEndExclusive >= 0) the axis is sliced to [RangeStart, RangeEndExclusive)
    /// (end-exclusive). RangeEndExclusive &lt; 0 means the whole axis (":"/All).</summary>
    /// <remarks><b>A pinned axis may be LINKED</b> (brief-ddl-1 R-ddl1-4): <see cref="Link"/> is a link source's id (a
    /// marker's <c>Id</c>) and the link resolution chooses <see cref="Index"/> from where that source sits.
    /// <see cref="Index"/> keeps meaning "the index drawn", and is the frozen fallback when the source is gone.
    /// <see cref="LinkName"/> is the source's name as last seen — the spelling <c>@m1</c> is written back with, never
    /// what resolution matches on. A typed <c>@m1</c> that has not been bound to an id yet carries the name alone.</remarks>
    public readonly record struct AxisSlice(
        string AxisName, AxisRole Role, int Index,
        int RangeStart = 0, int RangeEndExclusive = -1,   // RangeEndExclusive < 0 ⇒ whole axis
        string Label = "",                                  // net-name label for quoted shorthand; "" ⇒ emit index
        string? Link = null,                                // link source id (DDL-1); null ⇒ an ordinary pin
        string? LinkName = null)                            // the source's name, for display only
    {
        public bool IsNarrowedRange => Role == AxisRole.KeepAsX && RangeEndExclusive >= 0;

        /// <summary>A pin whose index a link source chooses — bound to an id, or typed as <c>@name</c> and not yet bound.</summary>
        public bool IsLinked => Role == AxisRole.PinToIndex && (Link is not null || LinkName is not null);
    }

    // ============================================================
    //  Trace
    // ============================================================

    public partial class Trace
    {
        // ---- Identity ---------------------------------------------------

        public Guid Id { get; set; } = Guid.NewGuid();

        // ---- Data source ------------------------------------------------

        private SNP _data = new SNP(new double[] { 1e9 }, 2);
        public SNP Data
        {
            get => _data;
            set => _data = value;
        }

        // ---- Matrix selectors -------------------------------------------

        private int _row;
        public int Row
        {
            get => _row;
            set { if (value >= 0 && value < Data.Ports) _row = value; }
        }

        private int _col;
        public int Col
        {
            get => _col;
            set { if (value >= 0 && value < Data.Ports) _col = value; }
        }

        // ---- Reference impedance ----------------------------------------

        private Complex _z0 = new Complex(50, 0);
        public Complex Z0
        {
            get => _z0;
            set => _z0 = value;
        }

        /// <summary>
        /// True when the user has explicitly checked "Override" on the trace card's Z0 control.
        /// This is the single gate on ALL reference-impedance renormalization of displayed data:
        /// <list type="bullet">
        /// <item>OFF — the trace renders the source's OWN data with no renormalization whatsoever,
        /// even when the source's ports carry different (or complex) references. <see cref="Z0"/>
        /// is then merely a mirror of the source's port-1 reference, shown read-only.</item>
        /// <item>ON — every port is renormalized to the uniform user <see cref="Z0"/>, starting from
        /// the source's true per-port references (<see cref="SourceZ0PerPort"/>), so a non-uniform
        /// source is accounted for correctly.</item>
        /// </list>
        /// Introduced by brief-dd-z0-nonuniform-override: without it, a trace on a non-uniform
        /// source silently renormalized every port to the port-1 reference even with Override off,
        /// turning a genuine −20 dB match into a −5 dB one. Derived quantities (µ, µ', |Δ|, MaxGain)
        /// are NOT affected — those are only defined at a uniform real reference, so their internal
        /// renormalization is mathematics, not a display choice, and stays unconditional.
        /// </summary>
        public bool Z0OverrideEnabled { get; set; }

        /// <summary>
        /// The TRUE per-port references of the source. <see cref="SourceZ0PerPort"/> is stamped from
        /// the source's own Z0 cube (Phase 7.2f); <c>Data.Z0</c> is a single value because SNP is
        /// uniform-only by design, and <c>DataSetBuilder.ToSnp</c> flattens a non-uniform cube to
        /// port 1 — so for a simulated S cube the stamped array is the only faithful record.
        /// One copy, used by every derived/metric path (they must all agree on the references, or
        /// the plotted curve and its readouts disagree).
        /// </summary>
        internal Complex[] SourceZ0PerPortResolved(int nPorts) =>
            SourceZ0PerPort is { } perPort && perPort.Length >= nPorts
                ? perPort.Take(nPorts).ToArray()
                : RFNetwork.Z0Array(Data.Z0, nPorts);

        /// <summary>
        /// The reference impedance a DERIVED Γ-plane locus (a load/source stability circle) lives in.
        /// <c>BuildDerivedPath</c> hands the circle routines the 2-port from
        /// <c>NetworkMetrics.TwoPortUniformReal</c>, which renormalizes BOTH ports to
        /// <c>Re(z0[InputPort−1])</c> — so the plotted Γ is in that uniform REAL reference and
        /// nothing else. Mirrors that target exactly; changing one without the other silently
        /// desynchronizes the drawn circle from every readout taken on it.
        /// <para>Deliberately ignores <see cref="Z0OverrideEnabled"/>/<see cref="Z0"/>: the Z0 box is
        /// not even shown for a derived trace, and <c>BuildDerivedPath</c> does not consult it, so
        /// honouring it here would report an impedance the drawn circle does not have.</para>
        /// </summary>
        private Complex DerivedGammaReferenceZ0
        {
            get
            {
                int nPorts = Data.Ports;
                int inIdx  = Math.Clamp(InputPort - 1, 0, Math.Max(0, nPorts - 1));
                var refs   = SourceZ0PerPortResolved(nPorts);
                // A port-less SNP makes the clamp above resolve to index 0 of an EMPTY array — the
                // clamp cannot express "there is no port to report". 50 Ω is what every other
                // reference-impedance fallback in this file uses for an unlabelled source.
                return inIdx < refs.Length ? new Complex(refs[inIdx].Real, 0.0) : new Complex(50, 0);
            }
        }

        /// <summary>The per-port reference impedances the DISPLAYED data is referenced to — the
        /// single authority behind the rule above. Override off ⇒ the source's own references;
        /// override on ⇒ the user's uniform <see cref="Z0"/> on every port.</summary>
        internal Complex[] DisplayZ0PerPort(int nPorts)
        {
            if (Z0OverrideEnabled) return RFNetwork.Z0Array(_z0, nPorts);
            if (SourceZ0PerPort is { } src && src.Length >= nPorts)
                return src.Length == nPorts ? src : src.Take(nPorts).ToArray();
            return RFNetwork.Z0Array(Data.Z0, nPorts);
        }

        // ---- Matrix type ------------------------------------------------

        private MatrixType _matrixType = MatrixType.S;
        public MatrixType MatrixType
        {
            get => _matrixType;
            set => _matrixType = value;
        }

        // ---- Y-axis format ----------------------------------------------

        private DependentVarFormat _yAxis = DependentVarFormat.Complex;
        public DependentVarFormat YAxis
        {
            get => _yAxis;
            set => _yAxis = value;
        }

        // ---- Derived parameter ------------------------------------------

        private DerivedParameters _derived = DerivedParameters.None;
        public DerivedParameters Derived
        {
            get => _derived;
            set
            {
                _derived = value;
                if (!IsDerived)
                {
                    // Circle geometry belongs to the derived mode and nothing else clears it — only
                    // BuildDerivedPath/BuildMatrixPath do, and BuildCubePath never runs them. Left
                    // behind, it keeps rendering (TraceRenderer.BuildPath branches on
                    // IsStabilityCircle) after the trace has become something else.
                    StabilityCircleCentres.Clear();
                    StabilityCircleRadii.Clear();
                    StabilityCircleStableInside.Clear();
                    return;
                }

                _row        = 0;
                _col        = 0;
                _matrixType = MatrixType.S;
                _yAxis      = IsStabilityCircle
                    ? DependentVarFormat.Complex
                    : value == DerivedParameters.MaxGain
                        ? DependentVarFormat.Db
                        : DependentVarFormat.Mag;

                // The passive readouts are the only quantities here that are not of order one — an
                // effective capacitance is 1e-12 to 1e-3 farads — and the display's default "F3"
                // renders every one of them as "0.000". Engineering notation is set WITH the metric,
                // beside the Y-axis format that is chosen the same way and for the same reason: the
                // sensible default depends on the quantity, and a user who wants Fixed can still
                // pick it. Nothing else changes format, so no existing plot moves.
                if (value.IsPassiveMetric()) FormatString = PrecisionFormat.S;
                if (StabilityCircleCentres.Count == 0 && Markers.Count > 0) BuildDerivedPath(PlotType.Smith, FreqUnit.GHz);
                foreach (var m in Markers)
                {
                    // Keep the marker's FREQUENCY and move it the shortest way onto that
                    // frequency's circle. Two things were wrong here before:
                    //   • `f == m.Freq - 1e-6` is an exact float comparison against a SHIFTED
                    //     value, so it never matched and every marker fell through to the LAST
                    //     frequency — the readout then described a frequency the marker was not at.
                    //   • The position was zeroed first, so "nearest point on the circle" was always
                    //     measured from the origin and the marker teleported to an arbitrary point
                    //     instead of staying beside where the user had put it.
                    int fi = NearestFrequencyIndex(m.Freq);
                    if (fi < 0) continue;
                    m.Freq = Data.Frequencies[fi];
                    SnapMarkerToStabilityCircle(m, fi);
                }
            }
        }

        public bool IsDerived => Derived != DerivedParameters.None;

        /// <summary>True for a derived metric that is a real scalar versus frequency (µ, µ′, K,
        /// |Δ|, MaxGain, passivity, group delay) — i.e. every derived trace except a Γ-plane locus.</summary>
        public bool IsDerivedScalar => IsDerived && Derived.IsScalarVsFrequency();

        /// <summary>
        /// True when <see cref="YAxis"/> names the COMPLEX value itself rather than a real scalar.
        /// </summary>
        /// <remarks>
        /// <c>YAxis == Complex</c> alone is not that question. A scalar derived metric stores its
        /// display choice in <see cref="YAxis"/> too (Max Gain uses <c>Db</c> for 10·log10 and
        /// <c>Complex</c>/<c>Mag</c> for the linear ratio — see <see cref="MaxGainIsLog"/>), and its
        /// value is a real number in every one of those states. Readout, hit-test and impedance
        /// paths that branch on "is this a complex trace" must ask THIS, or a linear Max Gain trace
        /// gets formatted as "g + j0" and offered an impedance it has no reflection coefficient for.
        /// A stability circle IS a Γ-plane locus and is deliberately still complex here.
        /// </remarks>
        public bool YAxisIsComplexValue => YAxis == DependentVarFormat.Complex && !IsDerivedScalar;

        // ---- Display transform for a derived scalar ---------------------
        //
        //  Until 2026-08-30 the transform combo was, for a derived trace, "a unit annotation
        //  wearing a transform's clothes" (DataDisplay/RESOLVED.md) — it changed the label and
        //  nothing else, and for MaxGain it labelled a 10·log10 quantity "dB20". MaxGain now
        //  genuinely has two forms, so the combo selects between them:
        //
        //    dB10  → 10·10log10(MAG)   (the default, and what every pre-existing .cdd restores)
        //    Mag   → the linear power ratio
        //    None  → the linear power ratio, unlabelled
        //
        //  The choice is stored in YAxis rather than in Transform because Transform is not
        //  round-tripped for a network/derived trace (DataDisplayViewModel restores YAxis and
        //  Derived only), so an old file would silently reload as linear.

        /// <summary>
        /// True when a Max Gain trace plots 10·log10(MAG/MSG) rather than the linear power ratio.
        /// Meaningless — and always false — for any other derived metric.
        /// </summary>
        public bool MaxGainIsLog =>
            Derived == DerivedParameters.MaxGain && YAxis == DependentVarFormat.Db;

        /// <summary>
        /// The transform this trace's Y value actually is, in the display language the axis label,
        /// the marker readouts and the trace card's transform combo all share. Cube traces already
        /// carry it directly; a network trace's <see cref="YAxis"/> maps onto it; and Max Gain is
        /// the one quantity whose dB is 10·log10, so it reads dB10 and never dB20.
        /// </summary>
        public CubeTransform DisplayTransform
        {
            get
            {
                if (IsCubeBound) return Transform;
                if (Derived == DerivedParameters.MaxGain)
                    return YAxis switch
                    {
                        DependentVarFormat.Db  => CubeTransform.dB10,
                        DependentVarFormat.Mag => CubeTransform.Mag,
                        _                      => CubeTransform.None,
                    };
                return YAxis switch
                {
                    DependentVarFormat.Db        => CubeTransform.dB20,
                    DependentVarFormat.Mag       => CubeTransform.Mag,
                    DependentVarFormat.Phase     => CubeTransform.Phase,
                    DependentVarFormat.Real      => CubeTransform.Real,
                    DependentVarFormat.Imaginary => CubeTransform.Imag,
                    _                            => CubeTransform.None,
                };
            }
        }

        /// <summary>
        /// The transforms a trace of this kind may be given — everything else is keyed out and
        /// disabled in the trace card's combo. Only Max Gain narrows the list today: it is a real,
        /// positive power gain, so Real/Imag/Phase/Conj say nothing about it and dB20/dB would be a
        /// lie about the arithmetic. <c>null</c> means "no per-trace restriction".
        /// </summary>
        public static readonly CubeTransform[] MaxGainTransforms =
            { CubeTransform.None, CubeTransform.dB10, CubeTransform.Mag };

        /// <summary>
        /// Applies a <see cref="DisplayTransform"/> selection back onto the trace's own state.
        /// Returns false when the transform is not one this trace accepts, in which case nothing
        /// is written.
        /// </summary>
        public bool SetDisplayTransform(CubeTransform t)
        {
            if (Derived == DerivedParameters.MaxGain)
            {
                if (Array.IndexOf(MaxGainTransforms, t) < 0) return false;
                YAxis = t switch
                {
                    CubeTransform.dB10 => DependentVarFormat.Db,
                    CubeTransform.Mag  => DependentVarFormat.Mag,
                    _                  => DependentVarFormat.Complex,
                };
                Transform = t;
                return true;
            }

            Transform = t;
            YAxis = t switch
            {
                CubeTransform.dB20  => DependentVarFormat.Db,
                CubeTransform.Mag   => DependentVarFormat.Mag,
                CubeTransform.Phase => DependentVarFormat.Phase,
                CubeTransform.Real  => DependentVarFormat.Real,
                CubeTransform.Imag  => DependentVarFormat.Imaginary,
                _                   => DependentVarFormat.Complex,
            };
            return true;
        }

        // ---- Ordered port selection for network metrics (R-stb-3/3a) ----
        //
        //  1-based, and ORDERED — port roles are not symmetric. μ is the LOAD stability factor and
        //  μ′ the SOURCE stability factor, so swapping input and output swaps which is which;
        //  (1,2) and (2,1) are different selections, never an unordered pair. Two independent
        //  selectors rather than an enumerated pair list, because the pair count grows as N(N−1)/2
        //  (28 for an 8-port, 190 for a 20-port) and would not scale.

        /// <summary>1-based input port for 2-port network metrics. Default 1.</summary>
        public int InputPort { get; set; } = 1;

        /// <summary>1-based output port for 2-port network metrics. Default 2.</summary>
        public int OutputPort { get; set; } = 2;

        /// <summary>
        /// For Passivity only: measure the WHOLE network rather than the extracted (input, output)
        /// pair. Default true — whole-network passivity is the meaningful default (R-stb-6), and a
        /// sub-matrix can test passive while the full network is not.
        /// </summary>
        public bool PassivityWholeNetwork { get; set; } = true;

        /// <summary>
        /// For the passive readouts only: the fixture the two-terminal DUT was measured in, which
        /// is what decides how its impedance comes out of the S-parameters.
        ///
        /// <para><b>The default is shunt-through, and that is a deliberate bet on the case this
        /// feature exists for.</b> A vendor's 2-port decoupling-capacitor or inductor file is
        /// measured shunt-through — it is the only fixture with usable dynamic range on a part that
        /// is milliohms at resonance — so reading one as a 1-port reflection gives a curve that is
        /// wrong everywhere and looks fine. A 1-port file has no S21 to read and forces
        /// <see cref="EffectivePassiveExtraction"/> back to <c>OnePort</c> regardless of what is
        /// stored here, so the default costs nothing there.</para>
        /// </summary>
        public RfCore.Data.PassiveExtraction PassiveExtraction { get; set; }
            = RfCore.Data.PassiveExtraction.ShuntThrough;

        /// <summary>
        /// The extraction actually used: <see cref="PassiveExtraction"/>, except that a source with
        /// fewer than two ports can only be read as a 1-port. Silently correcting it here rather
        /// than at load time keeps a stored preference intact when the same plot is later pointed at
        /// a 2-port file.
        /// </summary>
        public RfCore.Data.PassiveExtraction EffectivePassiveExtraction =>
            Data.Ports < 2 ? RfCore.Data.PassiveExtraction.OnePort : PassiveExtraction;

        public bool IsStabilityCircle =>
            Derived == DerivedParameters.LoadStabilityCircle ||
            Derived == DerivedParameters.SourceStabilityCircle;

        // ---- The axes it is drawn against --------------------------------

        /// <summary>The Y axis, and whether X is the top one: what every world↔canvas map of this trace takes.</summary>
        public AxisSlot Slot { get; set; }

        public YAxisId YAxisId  { get => Slot.Y;    set => Slot = Slot with { Y = value }; }
        public bool    OnX2   { get => Slot.X2; set => Slot = Slot with { X2 = value }; }

        /// <summary>On Y2, the right axis. Setting it moves the trace between Y and Y2. A map takes <see cref="Slot"/>,
        /// which also says Y3, Y4 and X2.</summary>
        public bool UseSecondaryAxis
        {
            get => Slot.Y == YAxisId.Y2;
            set => YAxisId = value ? YAxisId.Y2 : YAxisId.Y;
        }

        // ---- Display / serialisation properties -------------------------

        public MatrixFormat    MatrixFormat          { get; set; } = MatrixFormat.MA;
        public TraceProperties Properties            { get; set; } = new TraceProperties();
        public double          ColumnWidth           { get; set; } = 115;
        /// <summary>Per-X-group logical column width (0 = fall back to plot.ColumnWidth).</summary>
        public double          XColumnWidth          { get; set; } = 0;
        /// <summary>Per-family-curve column widths (key = FamilyCurveIndex). Empty = fall back to ColumnWidth.</summary>
        public Dictionary<int, double> FamilyColumnWidths { get; } = new();
        public PrecisionFormat FormatString          { get; set; } = PrecisionFormat.F;
        public int             MaximumFractionDigits { get; set; } = 3;

        /// <summary>Logical reference persisted in .cdd. "run.npy" (or null) = selected datasource sentinel;
        /// "&lt;name&gt;.npy" (flat results/, R-res-1) = a specific sim run or user-named baseline;
        /// rooted path = explicit Touchstone file.</summary>
        public string? SourceRef  { get; set; }

        /// <summary>Resolved absolute path for the source file (runtime only, not persisted directly).</summary>
        public string? SourcePath { get; set; }

        // ---- Contour trace (Phase 7.4d) ---------------------------------

        /// <summary>
        /// When non-null, this trace renders loadpull contours (iso-lines + fill).
        /// Overrides all SNP / cube-bound behaviour in the renderers.
        /// </summary>
        public ContourData? ContourData { get; set; }

        public bool IsContourTrace => ContourData != null;

        /// <summary>When non-null, this trace is a summary-table column (Phase 7.5). Mutually exclusive
        /// with ContourData; only meaningful on a Table plot.</summary>
        public SummaryColumnData? SummaryColumn { get; set; }

        public bool IsSummaryColumn => SummaryColumn != null;

        // ---- Annotation traces ------------------------------------------
        //
        //  A plot can carry traces that are not data: a target ceiling, a vertical line marking a
        //  frequency something else happens at. They are traces because the Data Display has no
        //  bespoke chart to draw them any other way (railrf.md §11.1), and they carry two points
        //  rather than the sweep's grid.
        //
        //  Two reports, one cause (owner, 2026-09-19). A MULTI-marker reads every other trace at the
        //  marker's own X SAMPLE, finds no sample at that index and prints "NaN" — eleven such rows
        //  beside two real ones on railRF's |Z| plot. And the Add Marker submenu lists one row per
        //  trace, so the same eleven were offered as places to put a marker, burying the two that
        //  answer anything.

        /// <summary>
        /// True where this trace is ANNOTATION rather than data — a target ceiling, a marker line.
        /// </summary>
        /// <remarks>
        /// <b>It is DRAWN exactly like any other trace</b>, which is the whole reason it is a trace.
        /// What it is excluded from is everything a MARKER does: it is not offered one of its own
        /// (the Add Marker submenu, and a double-click near it), and it is not a row in another
        /// trace's multi-marker readout.
        ///
        /// <para><b>Set by whoever builds the trace, because only it knows.</b> The alternative for
        /// the readout — dropping any row that reads NaN — would also hide a genuine NaN in a real
        /// curve, which is a reading a user needs. This says the row is not a reading at all.</para>
        /// </remarks>
        public bool IsAnnotation { get; set; }

        /// <summary>
        /// True where this trace must not put its name on an AXIS — no per-trace Y-axis label strip
        /// beside a Smith or Polar plot, and no <c>freq (a to b)</c> row under it.
        /// </summary>
        /// <remarks>
        /// <b>For a plot whose trace list is its HOST's rather than the user's</b> (owner report,
        /// 2026-09-19). The Smith Chart tool draws one trace per cascade element plus the load
        /// points, the generator points, the swept band and the constant-Q arcs — a dozen curves the
        /// user never asked for by name — and each of them took a label column down the side and a
        /// frequency row along the bottom. The rule the report states is that the only labels on
        /// this chart's axes should be the ones the user put there, so the tool sets this on
        /// everything it derives and leaves it clear on the reference data the user chose.
        ///
        /// <para><b>A per-TRACE flag rather than a per-plot one</b>, because that is the shape of the
        /// rule: the two kinds of curve sit on the same plot, and a switch on the plot could only
        /// silence both.</para>
        ///
        /// <para>Read in three places, which must agree: <c>PlotLabelStrips.For</c> (the strip set),
        /// <c>AxesRenderer.DrawComplexXLabels</c> (the rows) and
        /// <c>PlotCanvasGeometry.BottomLabelExtraLogical</c> (the canvas height those rows need).
        /// A canvas made tall for rows nobody draws is a band of empty space under every chart.</para>
        /// </remarks>
        public bool ExcludeFromAxisLabels { get; set; }

        /// <summary>
        /// What the legend calls this trace, in place of the name its axis gives it; null is that name. For a host that
        /// lists one entry for a group of look-alike curves (the Model Composer's one-colour families) and leaves the
        /// rest of the group out with <see cref="ExcludeFromAxisLabels"/>.
        /// </summary>
        public string? LegendLabel { get; set; }

        /// <summary>The legend has no entry for this trace: a caption says what its line type means.</summary>
        public bool NoLegend { get; set; }

        /// <summary>
        /// True where the plot's OWNER computed this trace's values and handed them to
        /// <c>SetCubeData</c> — there is no data source behind it to resolve against.
        /// </summary>
        /// <remarks>
        /// <b>A trace with no <see cref="SourceRef"/> otherwise means "follow the selected source"</b>,
        /// which is right for a Data Display card and wrong for a curve the host derived. The Smith
        /// Chart tool's trajectories, load points and band carry no source, so choosing a file in the
        /// chart's own source combo re-pointed every one of them at it: each looked its own name up
        /// in that file, came back empty or meaningless, and the library's stale-trace sweep removed
        /// most of them (field report, 2026-10-18). Such a trace keeps its source unset, is never
        /// stale, and re-derives its path from the values it holds — what
        /// <see cref="IsAnnotation"/> traces already do, without also leaving the marker machinery.
        /// </remarks>
        public bool IsOwnerData { get; set; }

        /// <summary>
        /// True where this trace's extent must not set the plot's window.
        /// </summary>
        /// <remarks>
        /// <b>A line drawn TO the window cannot also decide it.</b> railRF marks each aggressor
        /// frequency with a two-point vertical trace spanning the current Y window; with that trace
        /// in the autoscale, the window it was drawn from becomes the window it produces, and the
        /// curves are squashed to nothing. That used to be held by ORDER — the lines were added
        /// after the autoscale and the file said so in capitals — which works exactly until
        /// something else autoscales, and the Plot Inspector does on every edit.
        ///
        /// <para>Separate from <see cref="IsAnnotation"/> on purpose: a target ceiling is
        /// annotation and SHOULD frame the plot, because a ceiling off the top of the window is a
        /// verdict the reader cannot see.</para>
        /// </remarks>
        public bool ExcludeFromAutoscale { get; set; }

        // ---- Cube-native binding (Phase 7.2c-a) -------------------------
        //
        //  Null CubeName ⇒ this trace uses the legacy SNP/matrix path.
        //  The owner (PlotInspectorViewModel) resolves SourcePath+CubeName+Slice
        //  to numeric arrays and injects them via SetCubeData; Trace never
        //  holds a DataSet reference.

        private string? _cubeName;
        public string? CubeName
        {
            get => _cubeName;
            set { _cubeName = value; if (value is not null) DropDerivedForCubeBinding(); }
        }

        /// <summary>brief-sdl-6 R-sdl6-3 — the analysis this trace reads ran by EM of the schematic's layout (its group
        /// carries the <c>__EmModel</c> record). Set on every resolve; the label says "(EM)".</summary>
        public bool ByEm { get; set; }

        public AxisSlice[]?  Slice          { get; set; }
        public CubeTransform Transform      { get; set; } = CubeTransform.None;
        public string?       InvalidSpecText { get; set; }

        /// <summary>
        /// What this trace's QUANTITY is called, where its owner knows better than the cube does.
        /// Null — the ordinary case — leaves <see cref="TraceLabeler.QuantityFor"/> to build the
        /// name out of the cube, its pinned axes and its transform, exactly as before.
        /// </summary>
        /// <remarks>
        /// <b>railRF (R-rail21-1d).</b> Its plot's Z cube is named "Z", so the axis and every marker
        /// read <c>Z(1,1) Mag</c> — the shorthand for a matrix element, which says nothing about
        /// WHICH impedance it is. That window computes two of them at one frequency from one port
        /// name, four orders of magnitude apart, and a reader took the pair as evidence the tool
        /// was broken. The owner is the only thing that knows the difference.
        ///
        /// <para>The transform suffix still follows it, so <c>… dB20</c> stays on every label in
        /// the plot's one language, and the SOURCE prefix still applies — a name here replaces the
        /// quantity component of a label and nothing else.</para>
        /// </remarks>
        public string? QuantityName { get; set; }

        /// <summary>
        /// The name a designer typed for this trace (DFR27-3). When set it is the WHOLE name wherever the
        /// trace is named — legend, Y-axis title, marker box, table header, exported column — with no
        /// source prefix and no quantity after it. Null or empty means the generated name, exactly as before.
        /// Persisted in the <c>.cdd</c> only when set.
        /// </summary>
        public string? Label { get; set; }

        /// <summary>Whether <see cref="Label"/> replaces the generated name.</summary>
        public bool HasLabel => !string.IsNullOrEmpty(Label);

        /// <summary>
        /// A cloud of points rather than a curve: samples not ordered along X — a bias plane's (Vds, Vgs) — so a marker
        /// is the NEAREST POINT in two dimensions, in canvas pixels wherever a pointer is involved, rather than the sample
        /// of nearest X. On such a trace the X-only rule a curve uses lands on the first point of the nearest column,
        /// whatever its Y, and a drag runs down the columns in data order. Set by the trace's owner, never inferred, and
        /// not persisted: nothing in a <c>.cdd</c> is a cloud.
        /// </summary>
        public bool IsPointCloud { get; set; }

        /// <summary>A point cloud's per-sample labels, its marker box's first line under the name; null for none.</summary>
        public IReadOnlyList<string>? PointLabels { get; set; }

        /// <summary>The name a marker's value row reads under where the quantity is not it — a point cloud's Y; null for
        /// the quantity.</summary>
        public string? MarkerValueName { get; set; }

        /// <summary>Whether a single-curve cube marker is resolved in two dimensions — on a Smith or polar locus, or a point
        /// cloud — with its <c>PositionStatic</c> the point itself rather than (X, curve index).</summary>
        /// <remarks>A VERSUS trace resolves in two dimensions too (brief-ddl-4 R-ddl4-2): its X is another cube's values,
        /// which repeat — <c>Id[point]</c> against <c>vds[point]</c> has every bias point at one Vds on one X — so a marker
        /// keyed by X alone can never sit on any but the first of them. <see cref="AdoptLegacyVersusMarkers"/> carries a
        /// marker saved as X alone onto the sample it read then.</remarks>
        public bool MarkersResolve2D => (IsComplexPlanePlot || IsPointCloud || IsVersus) && !IsFamily;

        /// <summary>
        /// Markers on a versus trace saved before versus markers were resolved in two dimensions hold (X, 0): each is put
        /// on the point the X-only rule gave, so it reads what it read when it was saved. Called once, after a load.
        /// </summary>
        public void AdoptLegacyVersusMarkers()
        {
            if (!IsVersus || IsFamily || !IsCubeBound || Points.Count == 0) return;
            foreach (var m in Markers)
            {
                if (m.FreePosition || m.PositionStatic.Y != 0f) continue;
                int idx = 0; float best = float.PositiveInfinity;
                for (int i = 0; i < Points.Count; i++)
                {
                    float d = Math.Abs(Points[i].X - m.PositionStatic.X);
                    if (d < best) { best = d; idx = i; }
                }
                m.PositionStatic = Points[idx];
            }
        }

        /// <summary>Full element-wise expression string (e.g. <c>mag(V[:, 0, 0]) + mag(V[:, 0, 1])</c>).
        /// When non-null, the owner resolves via <c>TraceExpression</c> instead of the single-slice path.
        /// Supersedes CubeName/Slice/Transform for value production.</summary>
        private string? _expression;
        public string? Expression
        {
            get => _expression;
            set
            {
                if (value != _expression) ClearEyeOverlay();
                _expression = value;
                if (value is not null) DropDerivedForCubeBinding();
            }
        }

        /// <summary>
        /// A cube binding and a derived network metric are mutually exclusive, and <b>cube wins</b> —
        /// <see cref="BuildPath"/> tests <see cref="IsCubeBound"/> before <see cref="IsDerived"/>, so
        /// a trace holding both BUILDS a cube path while <see cref="IsStabilityCircle"/> stays true,
        /// and the renderer (which keys off that flag) draws the stale circles instead of the curve.
        /// That is exactly the "picked Stability Circles, then picked S(1,1) again, and S(1,1) never
        /// appeared" bug, with the In/Out port selectors left on the card for the same reason
        /// (<c>TraceRowViewModel.ShowPortSelectors</c> reads <see cref="Derived"/>).
        /// <para>Enforced HERE, on the two setters that make a trace cube-bound, rather than at each
        /// call site — the picker, a typed spec, and a <c>.cdd</c> load all pass through them, and a
        /// <c>.cdd</c> saved before this fix carries the broken combination on disk.</para>
        /// </summary>
        private void DropDerivedForCubeBinding()
        {
            if (_derived == DerivedParameters.None) return;
            Derived = DerivedParameters.None;   // via the setter, so the circle geometry is dropped too
        }

        /// <summary>
        /// "Plot versus" — the X side of a <c>Y vs X</c> trace: an ordinary trace spec whose values
        /// become this trace's X coordinates instead of the Y cube's swept axis (PA work plots gain
        /// against Pout, not against the swept Pin). Null ⇒ X comes from the cube axis, as always.
        /// <para>Held as its OWN field rather than folded into <see cref="Expression"/> on purpose:
        /// the Y side keeps its <see cref="CubeName"/>/<see cref="Slice"/> identity, so the card's
        /// axis-role editor, the family path, and the pinned-axis labels all keep working exactly as
        /// they do for a non-versus trace. Versus is an X-source attribute, not a new kind of
        /// expression.</para>
        /// </summary>
        public string? XSpec { get; set; }

        /// <summary>
        /// The frequency an expression whose result keeps a <c>freq</c> axis is drawn at (brief NZ-2): an index into that
        /// axis, the trace card's Freq picker. −1 (the default) leaves an ordinary expression as it always was, and draws a
        /// circle function's <c>[freq, point]</c> at the first frequency.
        /// </summary>
        public int ExpressionFreqIndex { get; set; } = -1;

        /// <summary>The link source <see cref="ExpressionFreqIndex"/> follows — a marker's id — or null (brief-ddl-4
        /// R-ddl4-4). The index stays the one drawn, and is the frozen fallback.</summary>
        public string? ExpressionFreqLink { get; set; }

        /// <summary>The followed source's name as last seen.</summary>
        public string? ExpressionFreqLinkName { get; set; }

        /// <summary>True when the expression's frequency follows a link source.</summary>
        public bool IsExpressionFreqLinked => ExpressionFreqLink is not null || ExpressionFreqLinkName is not null;

        /// <summary>The frequency axis the last resolve pinned and the index it used, or null — what the card's picker
        /// lists. Resolved from the data, never saved.</summary>
        public TraceExpression.FreqPin? ExpressionFreqPin { get; set; }

        /// <summary>A stability circle's stable side at the pinned frequency, from <c>stab_circle</c>'s <c>side</c>
        /// companion: 1 inside, −1 outside, 0 when the trace is not one. A Smith chart shades the other side.</summary>
        public int StableSide { get; set; }

        /// <summary>On a Smith chart, shade a stability circle's unstable side (<see cref="IsStabilityCircle"/>), or a noise
        /// circle's inside. Off by default; the <c>stab_circle</c> expression's own shading (<see cref="StableSide"/>) is not
        /// switched by it.</summary>
        public bool ShadeRegion { get; set; }

        /// <summary>Data source the <see cref="XSpec"/> resolves against. Null ⇒ the same source as
        /// the Y side (<see cref="SourcePath"/>) — the ordinary case. Set only for a cross-source X
        /// (measured Pout against simulated Gain, say), where the point-count gate is what keeps the
        /// pairing honest.</summary>
        public string? XSourcePath { get; set; }

        /// <summary>True when this trace names its own X data (<see cref="XSpec"/>).</summary>
        public bool IsVersus => !string.IsNullOrWhiteSpace(XSpec);

        /// <summary>Display-only alias of the X side's source, stamped by the owner when the X data
        /// comes from a DIFFERENT file than the Y data. It is rendered as an <c>alias::</c> prefix in
        /// the shorthand (and accepted back on typed input) so a cross-source trace reads as one.
        /// Never used for resolution — <see cref="XSourcePath"/> is, because an alias is renamable
        /// and a path is not.</summary>
        public string? XSourceAlias { get; set; }

        /// <summary>The X spec as it is SHOWN: alias-qualified when the X source differs.</summary>
        private string XSpecDisplay => string.IsNullOrEmpty(XSourceAlias)
            ? XSpec ?? ""
            : $"{XSourceAlias}::{XSpec}";

        /// <summary>
        /// Re-attaches the X source's alias to an already-authored spec string. The alias is stamped
        /// by the OWNER when the trace resolves, which is necessarily after the picker wrote the
        /// expression text — without this, a cross-source trace would author "Gain vs Pout" and then
        /// never show which file that Pout came from.
        /// </summary>
        private string WithXSourceAlias(string spec)
        {
            if (!IsVersus || string.IsNullOrEmpty(XSourceAlias)) return spec;
            if (!VersusSpec.TrySplit(spec, out var ySide, out var xSide, out _)) return spec;
            return xSide.Contains("::", StringComparison.Ordinal)
                ? spec
                : VersusSpec.Join(ySide, XSpecDisplay);
        }

        /// <summary>Set by the owner when TraceExpression evaluation fails; cleared on success.</summary>
        public string?       ExpressionError { get; set; }

        /// <summary>True when the last BuildPath produced a Rect plot but the cube value is complex with no
        /// scalar transform (None/Conj) — Rect can only plot scalars. Drives a soft "&lt;invalid&gt;" Y-axis label.</summary>
        public bool RectValueInvalid { get; private set; }

        public bool          IsCubeBound => CubeName is not null || Expression is not null;

        // ── WSProbe (WSP-4) ──────────────────────────────────────────────────
        //
        //  A WSProbe trace IS a cube-bound trace: its CubeName is the run's own `…wsp` matrix, so
        //  every "is that cube still in this source" check downstream is the ordinary one, and its
        //  Slice is authored against the METRIC cube's axes (the wsp cube's leading axes, which is
        //  exactly what WspSource.LeadingAxes hands back). What this field changes is only where
        //  the values come from — TraceResolve substitutes WspSource's cube for the raw matrix at
        //  the same one interception point a renormalized S/Z/Y cube is substituted at.
        //
        //  Null for every other trace, so a `.cdd` written before WSP-4 loads with no probe metric
        //  and behaves exactly as it did.

        /// <summary>The WSProbe metric this trace draws, or null when it is not a probe trace
        /// (R-wsp4-11). See <see cref="WspTraceSpec"/>.</summary>
        public WspTraceSpec? Wsp { get; set; }

        /// <summary>
        /// True when this trace draws a WSProbe metric.
        ///
        /// <para><b>Cube-bound is part of the question.</b> A trace that becomes network-bound has
        /// its <see cref="CubeName"/> cleared but keeps whatever <see cref="Wsp"/> it had — which is
        /// harmless for value production (the resolve returns early on a non-cube trace) and is NOT
        /// harmless for the RENDERER, which would go on drawing a margin's reference lines under a
        /// curve that is no longer a margin. The same shape as the cube-versus-derived rule this
        /// file already carries, and the same fix: ask the whole question in one place.</para>
        /// </summary>
        public bool IsWspTrace => IsCubeBound && Wsp is { } w && w.IsActive;

        /// <summary>
        /// The run's own <c>MarginThreshold</c>, in dB — stamped from the source's
        /// <c>__WspMarginThreshold</c> cube when the trace resolves, so the rect plot draws the line
        /// the RUN judged against rather than the published default (R-wsp4-7). NaN when the run set
        /// <c>MarginThreshold=none</c>, or when the source predates the cube; the −12 dB floor is
        /// drawn either way, because it is arithmetic rather than a setting.
        /// </summary>
        public double WspMarginThresholdDb { get; set; } = double.NaN;

        /// <summary>
        /// True when this trace is a margin on a rectangular plot — the one state the two horizontal
        /// reference lines belong on. A margin drawn linear gets them at the same MARGINS, converted
        /// through the trace's own transform, rather than at the dB numbers (overview D-16).
        ///
        /// <para><c>SMenv</c> is included and is not in the Margin group: it IS the margin, minimised
        /// over frequency and drawn against phase ([E] Fig. 6-9), so the threshold it is judged
        /// against and the −12 dB floor mean exactly what they mean on a margin-versus-frequency
        /// plot. Leaving them off would be the one case where a reader has to remember the number.</para>
        /// </summary>
        public bool ShowsWspMarginReferenceLines
            => IsWspTrace
            && (WspMetrics.Info(Wsp!.Metric)?.Group == WspMetricGroup.Margin
                || Wsp!.Metric == WspMetric.SMenv)
            && _lastPlotType == PlotType.Rect;

        /// <summary>
        /// A margin level — stated at the paper's own <c>20·log10</c> (overview D-16) — converted to
        /// the units this trace is ACTUALLY drawn in, so the line lands on the same RATIO whatever
        /// the axis is showing.
        ///
        /// <para>The <c>dB10</c>/<c>dB</c> case is the one that matters: those render
        /// <c>10·log10</c> of the same number, which is HALF the dB, so a −12 dB floor sits at −6 on
        /// that axis. Passing the level through unconverted would put both reference lines below
        /// every curve — visibly wrong on a linear axis, and quietly wrong on a 10·log10 one, which
        /// is where a reader would take a margin off the drawing and believe it.</para>
        /// </summary>
        public double WspMarginLevelInDisplayUnits(double db) => Transform switch
        {
            CubeTransform.dB20                     => db,
            CubeTransform.dB10 or CubeTransform.dB => db / 2.0,
            _                                      => Math.Pow(10.0, db / 20.0),
        };

        // ── Performance guardrail (Phase 7.3) ────────────────────────────────────
        // Max curves a single family trace renders. Single source of truth — clamp +
        // one Message past it. Raise/lower here for perf testing.
        public const int MaxFamilyCurves = 101;

        /// <summary>
        /// The cap for a family over a Monte Carlo result's <c>trial</c> axis (brief-yield-9). A trial family exists to
        /// show EVERY trial coloured by pass/fail — at 101 a failing trial 300 would never be drawn and the picture
        /// would claim otherwise — so it takes the trials a run normally keeps; past this the envelope (with Curves
        /// off) is the view, and the legend's counts always cover the whole axis.
        /// </summary>
        public const int MaxTrialFamilyCurves = 2000;

        /// <summary>Axis name emitted by HbEngine for the single-tone spectral axis.
        /// Matched case-sensitively against CubeXAxisName to drive stem rendering.</summary>
        public const string HarmonicAxisName = "harmonic";

        /// <summary>Axis name emitted by HbEngine for the two-tone spectral axis. Its VALUES are the
        /// signed mixing-product frequencies (k₁f₁+k₂f₂, can be negative), so a stem plot over it is a
        /// spectrum directly — no order→frequency reconstruction needed.</summary>
        public const string MixIndexAxisName = "mixIndex";

        /// <summary>True when this trace's X-axis is harmonic index (HB spectrum) — drives stem rendering.
        /// Single-curve only: a harmonic-X <em>family</em> keeps its geometry in FamilyCurves (not Points),
        /// so it is handled by the generic cube-X marker path instead (which is family-aware).</summary>
        public bool IsHarmonicStem => IsCubeBound
            && !IsFamily
            && string.Equals(_cubeXAxisName, HarmonicAxisName, StringComparison.Ordinal);

        /// <summary>True when this trace's X-axis is the two-tone mixIndex spectral axis. Drives stem
        /// rendering (a connected line would zig-zag, since mix products are stored in lattice order,
        /// not frequency order). Markers use the generic cube-X path (the axis values are the physical
        /// frequencies), so — unlike <see cref="IsHarmonicStem"/> — this is NOT excluded from
        /// <see cref="IsCubeXMarker"/>.</summary>
        public bool IsMixIndexStem => IsCubeBound
            && !IsFamily
            && string.Equals(_cubeXAxisName, MixIndexAxisName, StringComparison.Ordinal);

        /// <summary>One curve of a family trace: its iterated-axis value (for the legend) + its points.</summary>
        public sealed class FamilyCurve
        {
            public double     AxisValue  { get; init; }
            public string?    AxisLabel  { get; init; }
            public List<Vector2> Points  { get; } = new();
            // Raw values (not transformed) — used by TableRenderer for cell formatting.
            public Complex[]? RawComplex { get; init; }
            public double[]?  RawReal    { get; init; }

            /// <summary>Per-curve X values — set only for a "plot versus" family, where each curve's
            /// X data genuinely differs (Pout at 2.0 GHz is not Pout at 2.4 GHz). Null ⇒ the curve
            /// shares the trace-level X array, which is every ordinary family.</summary>
            public double[]?  RawX       { get; init; }
        }

        /// <summary>N curves when IsFamily; empty otherwise. Derived (never serialized) — rebuilt on load.</summary>
        public List<FamilyCurve> FamilyCurves { get; } = new();

        /// <summary>Name of the iterated (family) axis — the legend title.</summary>
        public string? FamilyAxisName { get; set; }

        /// <summary>Unit of the iterated (family) axis (e.g. "Hz" when the family axis is a frequency,
        /// such as the HB "harmonic" axis whose coordinate values are physical frequencies). Null when
        /// the axis is unitless. Used to unit-scale the family-curve value in a marker InfoBox.</summary>
        public string? FamilyAxisUnit { get; set; }

        /// <summary>A swept slice or the separate windows of a display-only eye expression.</summary>
        public bool IsFamily => (IsEyeOverlay && FamilyCurves.Count > 0)
            || (Slice is not null && Array.Exists(Slice, s => s.Role == AxisRole.FamilyIterate));

        // ---- Per-port source reference impedance (Phase 7.2f) -----------
        //
        //  Set by the owner when it binds/refreshes a scattering trace.
        //  When SourceZ0IsUnusual, the matrix path uses SourceZ0PerPort
        //  directly and the user Z0 box is disabled (no renorm offered).

        /// <summary>Per-port source reference impedance (index k = port k+1), from the source
        /// 'Z0' cube.  Null ⇒ uniform source (use Data.Z0).  When non-null AND
        /// SourceZ0IsUnusual, compute uses these values directly (no renorm).</summary>
        public Complex[]? SourceZ0PerPort { get; set; }

        /// <summary>The port NUMBER each <see cref="SourceZ0PerPort"/> entry belongs to, from the same
        /// Z0 cube's <c>port</c> axis — 1, 2, 9, 10 on a bench whose Terms have gaps (DFR27-2). Null ⇒
        /// entry k is port k+1, which is every Touchstone file and every contiguous bench.</summary>
        public int[]? SourcePortNumbers { get; set; }

        /// <summary>True when the source reference is non-uniform-across-ports OR complex
        /// (set by the owner from DataSetBuilder.ClassifyZ0).  Drives compute path + textbox
        /// gating.</summary>
        public bool SourceZ0IsUnusual { get; set; }

        // Cache filled by SetCubeData; cleared on each call.
        private double[]?  _cubeXValues;
        private Complex[]? _cubeComplexValues;
        private double[]?  _cubeRealValues;
        private string     _cubeXAxisName = "";
        private string?    _cubeXUnit;
        // Per-X axis labels (e.g. two-tone "(k1,k2)" mix-product tags) — used by the marker readout.
        private string[]?  _cubeXLabels;

        // When a spectral axis ("harmonic"/"mixIndex") is PINNED (not the X axis) — e.g. the user plots
        // one harmonic/product vs a Pin sweep — this carries the pinned line's tag + frequency so the
        // marker box still reports which spectral line is shown. Null name = no pinned spectral axis.
        private string? _pinnedSpectralName;
        private string? _pinnedSpectralLabel;
        private double  _pinnedSpectralFreqHz = double.NaN;

        /// <summary>Owner-supplied: identifies a pinned spectral line ("harmonic"/"mixIndex"), its tag
        /// (order or "(k1,k2)"), and its frequency (Hz; NaN to omit the freq row), for the marker box.</summary>
        public void SetPinnedSpectral(string? axisName, string? label, double freqHz)
        {
            _pinnedSpectralName   = axisName;
            _pinnedSpectralLabel  = label;
            _pinnedSpectralFreqHz = freqHz;
        }

        // How each PINNED axis should READ in a label — the WHOLE token, not just the value:
        // "VDS=3.5 V" for a swept axis (its own value and unit, never the bare index), or "IDS" for
        // a labelled axis (the label names the quantity, so the axis name in front of it says
        // nothing). Owner-supplied for the same reason as the spectral pair above: the axis values
        // live on the cube and a Trace deliberately never holds one. Absent for an axis the owner
        // could not resolve, which falls back to the raw index.
        private IReadOnlyDictionary<string, string>? _pinnedAxisDisplay;

        /// <summary>
        /// Owner-supplied label token per pinned axis name, e.g. <c>{"VDS": "VDS=3.5 V", "branch": "IDS"}</c>.
        /// Derived state: reset by <see cref="SetCubeData"/>/<see cref="SetFamilyData"/> exactly like
        /// <see cref="SetPinnedSpectral"/>, and re-applied by the owner immediately afterwards.
        /// </summary>
        public void SetPinnedAxisDisplay(IReadOnlyDictionary<string, string>? map)
            => _pinnedAxisDisplay = map;

        /// <summary>The resolved display text for a pinned axis, or null when unresolved.</summary>
        public string? PinnedAxisDisplay(string axisName)
            => _pinnedAxisDisplay is { } m && m.TryGetValue(axisName, out var v) ? v : null;

        private IReadOnlyDictionary<string, string>? _pinnedAxisSpecToken;

        /// <summary>
        /// <b>What a pinned axis has to be SPELLED as in a spec, when that is not its index</b> —
        /// resolved by the owner, from the cube, exactly as <see cref="SetPinnedAxisDisplay"/> is and
        /// with the same clear-first contract.
        ///
        /// <para><b>Today it holds one axis: <c>port</c>.</b> <c>SliceTokenParser</c> reads an
        /// integer there by matching the axis's own VALUES — a port NUMBER, never an index — while
        /// <see cref="BuildPickerExpression"/> wrote the index, so the picker authored text its own
        /// parser refused. On a one-port antenna that is every single trace: the card showed
        /// <c>dB10(farfield.U[42, :, ~, 0])</c> and typing it back gave "Port 0 is not a port of axis
        /// 'port'". Reported 2026-09-11 as a 3D plot that could not be made to match the one beside
        /// it.</para>
        ///
        /// <para><b>It is resolved rather than computed as <c>index + 1</c></b>, which is what the
        /// <c>i</c>/<c>j</c> axes beside it do. Those are 1-based BY CONSTRUCTION and the parser
        /// does the same arithmetic in reverse; a <c>port</c> axis carries whatever port numbers the
        /// run actually drove, and a de-embedded subset publishing port 2 alone would make the
        /// arithmetic silently wrong. The fallback when nothing was resolved IS <c>index + 1</c>,
        /// because that is right for every axis this repository writes.</para>
        /// </summary>
        public void SetPinnedAxisSpecTokens(IReadOnlyDictionary<string, string>? map)
            => _pinnedAxisSpecToken = map;

        /// <inheritdoc cref="SetPinnedAxisSpecTokens"/>
        public string? PinnedAxisSpecToken(string axisName)
            => _pinnedAxisSpecToken is { } m && m.TryGetValue(axisName, out var v) ? v : null;

        // Per-X fundamental (Hz) injected by the owner before SetCubeData/SetFamilyData.
        // Non-null only for single-tone HB spectrum traces; null for all other trace types.
        private double[]? _f0ByX;
        public void SetSpectrumFundamentals(double[]? f0ByX) => _f0ByX = f0ByX;

        /// <summary>
        /// The X is a <c>harmonic</c> axis drawn as frequency: its fundamental is known (an HB result's tone), so each order
        /// is placed at its frequency. Without one — a loadpull's <c>V[…, harmonic]</c> carries no tone cube — the X is the
        /// harmonic NUMBER, and must not be labelled as a frequency.
        /// </summary>
        public bool HarmonicXIsFrequency
            => string.Equals(_cubeXAxisName, HarmonicAxisName, StringComparison.Ordinal) && _f0ByX is not null;

        /// <summary>
        /// How many samples of this single-curve cube trace are readable — the SHORTER of the X array
        /// and the value array, never the X array alone.
        ///
        /// <para>The two are separate arrays. Every read below bounds-checked the index against
        /// <c>_cubeXValues.Length</c> and then indexed <c>_cubeComplexValues</c>/<c>_cubeRealValues</c>
        /// with it, so a pair that ever disagreed would produce a bare
        /// <c>IndexOutOfRangeException</c> from a line whose guard looks correct. Nothing in the
        /// repository builds such a pair today (probed across the whole UI suite), which is precisely
        /// why the guard must not depend on that staying true: a torn pair should draw the samples it
        /// has, not end the session.</para>
        /// </summary>
        private int CubeSampleCount =>
            _cubeXValues is null ? 0
                : Math.Min(_cubeXValues.Length,
                           _cubeComplexValues?.Length ?? _cubeRealValues?.Length ?? 0);

        private bool _cubeIsScalar;
        private PlotType _lastPlotType = PlotType.Rect;
        public  bool CubeIsScalar => _cubeIsScalar;

        // True when the values were produced by a multi-cube TraceExpression (e.g. "10*log10(Pout_W*1000)"):
        // the expression text already encodes any transform, so a REAL result is the final value and the
        // transform combo must NOT be re-applied during rendering (else a chosen dB/Mag double-transforms it).
        // A COMPLEX expression result still needs the combo to reduce to a scalar on Rect, so it is unaffected.
        private bool _transformBaked;
        public  bool TransformBaked => _transformBaked;

        /// <summary>True when the transform combo has no effect on this trace: a REAL multi-cube expression
        /// result, whose transform is already encoded in the expression text. (A complex expression result
        /// still needs the combo for scalar reduction, so it is NOT inert.) The combo is disabled + forced
        /// to None in that case so the rendered value always equals the expression.</summary>
        public bool TransformIsInert => IsEyeOverlay || (_transformBaked && _cubeComplexValues is null && _cubeRealValues is not null);

        /// <summary>True when a scalar (rank-0) cube is bound while the plot type is not Table. Scalars render
        /// only on a Table; elsewhere the trace draws nothing and its label shows a soft "&lt;invalid&gt;".</summary>
        public bool ScalarOnNonTableInvalid { get; private set; }

        // ---- Cube data read accessors (for TableRenderer — no recompute) -----

        public IReadOnlyList<double>?  CubeXValues   => _cubeXValues;
        public IReadOnlyList<Complex>? CubeComplex   => _cubeComplexValues;
        public IReadOnlyList<double>?  CubeReal      => _cubeRealValues;
        public string                  CubeXAxisName => _cubeXAxisName;
        public string?                 CubeXUnit     => _cubeXUnit;
        /// <summary>The X axis' per-sample labels, parallel to <see cref="CubeXValues"/> (a node name, a wire array's
        /// <c>W1:G1</c>, a two-tone product's "(k1,k2)"), or null when the axis has none.</summary>
        public IReadOnlyList<string>?  CubeXLabels   => _cubeXLabels;

        // ---- The dB radial mode (ANT-7 §2) ------------------------------

        /// <summary>
        /// The cube's own VALUE unit, when the source carried one — "dBi", "W/sr", "dB". Stamped by
        /// <see cref="TraceResolve"/> beside the X-axis unit; null when the cube said nothing, which
        /// is most of them (only axes carry units in the data model generally, and a cube-level Unit
        /// is a later addition the antenna cubes do use).
        /// </summary>
        public string? CubeValueUnit { get; set; }

        /// <summary>
        /// The plot's resolved radial scale, pushed down by <see cref="Plot.RefreshPolarPattern"/>.
        /// Null means the ordinary Linear polar plot, which is every plot that is not a pattern.
        /// <b>Set by the plot and by nothing else</b> — the reference is a property of all the traces
        /// together, and a trace that resolved its own would make two cuts incomparable.
        /// </summary>
        public PolarPatternScale? PatternScale { get; set; }

        /// <summary>
        /// <b>This branch of a cut is drawn on the NEGATIVE side of broadside.</b> A cut is a PLANE,
        /// and a plane crosses the disc: it runs from &#8722;&#952;_max through broadside to
        /// +&#952;_max, and the negative half is the &#966; + 180&#176; branch.
        /// <see cref="PlanarBeamwidth"/>-in-the-engine has said exactly that since ANT-5 — it samples
        /// BOTH azimuths to find two half-power points — and the plot did not, so a polar cut drew a
        /// QUARTER of the disc and a beamwidth read off it was half the one the metric published.
        ///
        /// <para><b>Two traces, not one trace with a signed axis, and that is forced.</b> The two
        /// halves are different SLICES of the cube — &#966; and &#966; + 180&#176; — so there is no
        /// one slice a single trace could carry. Synthesising a signed-&#952; axis would mean a
        /// derived cube and a second resolve path, which is the thing ANT-7 §3 exists to prevent. So
        /// the back branch is an ordinary cube trace, resolved by the ordinary mechanism, that draws
        /// at &#8722;angle; its label keeps its own <c>phi=180 deg</c>, which is what says where the
        /// negative half came from.</para>
        ///
        /// <para><b>It is the ANGLE that is mirrored, never the value</b> — the radius is the
        /// trace&#8217;s own dB against the PLOT&#8217;s shared reference, exactly as the front
        /// branch&#8217;s is, so the two halves stay comparable and an asymmetric pattern reads as
        /// asymmetric. False by default, so every <c>.cdd</c> written before this drew the same
        /// picture it always drew.</para>
        /// </summary>
        public bool MirrorPatternAngle { get; set; }

        /// <summary>
        /// <b>ONE trace that draws the WHOLE plane</b> — owner request, 2026-09-11: "why do we
        /// force the user to have two traces?"
        ///
        /// <para>With this set, a pattern cut fetches the &#966;&#160;+&#160;180&#176; slice
        /// ALONGSIDE its own pinned &#966; and draws the two as one continuous curve running
        /// &#8722;&#952;_max through broadside to +&#952;_max. An E-plane and an H-plane cut is then
        /// two traces on the plot rather than four, and the pair can never be half-configured — one
        /// colour, one label, one marker set, one entry in the label strip.</para>
        ///
        /// <para><b>It does not replace <see cref="MirrorPatternAngle"/>, and both ship.</b> The
        /// two-trace form is still the one to reach for when the halves want to be told apart — a
        /// different colour or line type per half, or a back half hidden — and it is what every
        /// `.cdd` written before this carries. This is the simple form of the same picture, and the
        /// default for neither: a trace gains it when asked.</para>
        ///
        /// <para><b>The companion is a second GATHER, not a synthesised axis.</b> The two halves are
        /// genuinely different slices of the cube and there is no one slice a single trace could
        /// carry — which is what ANT-7 §3 says, and it is still true. What changed is only that one
        /// trace may now hold two gathers of the same cube, which costs a second rank-1 read and no
        /// new resolve path.</para>
        /// </summary>
        public bool PatternWholePlane { get; set; }

        // ---- A dBm level's reference, re-read without a re-run ------------------

        /// <summary>
        /// <b>Read this trace's dBm level against a DIFFERENT reference power</b> — null to read it
        /// against the one the run itself published (owner, 2026-09-11).
        ///
        /// <para><b>Why it is here and not only on the run.</b> TRP and peak EIRP are referenced to
        /// a conducted input power, and that reference is a POST-PROCESSING choice: nothing in the
        /// solve depends on it, and the correction from one reference to another is a subtraction
        /// and an addition, both exact. An EM sweep is minutes to hours, so making a user re-run one
        /// to ask "and what would that be at 20 dBm?" is charging the price of a simulation for a
        /// dB offset. The run still records its own reference — that is what makes this exact
        /// rather than a guess — and this reads it against another.</para>
        ///
        /// <para><b>It applies only to a cube that says it is a referenced level</b>
        /// (<see cref="RfCore.Data.LevelReference"/>: unit dBm, with the reference published beside
        /// it), and is inert on every other trace. <see cref="BakedReferenceInputPowerDbm"/> is the
        /// run's own, resolved from the cube; the displayed value is shifted by the difference.</para>
        /// </summary>
        public double? ReferenceInputPowerDbmOverride { get; set; }

        /// <summary>The reference the RUN published for this cube, or NaN when the trace is not
        /// bound to a referenced level. Resolved from the DataSet — a <c>Trace</c> holds none — so it
        /// follows the same clear-first contract the pinned-axis tokens do.</summary>
        public double BakedReferenceInputPowerDbm { get; private set; } = double.NaN;

        /// <summary>True when this trace is on a referenced level at all, which is what gates the
        /// card's control: an override offered on a trace that cannot use one is a control that
        /// silently does nothing.</summary>
        public bool IsReferencedLevel => double.IsFinite(BakedReferenceInputPowerDbm);

        /// <summary>The reference this trace is actually DRAWN at — the override when one is set,
        /// the run's own otherwise. NaN on any other trace.</summary>
        public double EffectiveReferenceInputPowerDbm =>
            !IsReferencedLevel ? double.NaN
            : ReferenceInputPowerDbmOverride ?? BakedReferenceInputPowerDbm;

        /// <summary>
        /// The dB the displayed value is shifted by — zero unless this is a referenced level with an
        /// override that differs from the run's own. <b>Exact</b>: a level is linear in its
        /// reference, so re-referencing is arithmetic on the decibel value and not a re-derivation.
        /// </summary>
        internal double ReferenceLevelOffsetDb =>
            IsReferencedLevel && ReferenceInputPowerDbmOverride is { } o
                ? o - BakedReferenceInputPowerDbm : 0.0;

        /// <summary>Hands the trace the reference its cube was published at. Null clears, which
        /// every path that binds data does on its own behalf so a stale reference from a previous
        /// cube cannot outlive the gather that produced it.</summary>
        public void SetBakedReferenceInputPowerDbm(double? dbm)
            => BakedReferenceInputPowerDbm = dbm ?? double.NaN;

        /// <summary>The &#966; of the back branch, in degrees, or NaN when this trace has none.
        /// Set by the resolve; read by the label so the trace says it carries both halves.</summary>
        public double PatternBackPhiDeg { get; private set; } = double.NaN;

        private Complex[]? _backComplexValues;
        private double[]?  _backRealValues;

        /// <summary>True when a whole-plane gather actually found its companion slice.</summary>
        public bool HasPatternBackBranch => _backComplexValues is not null || _backRealValues is not null;

        /// <summary>
        /// Hands the trace the &#966;&#160;+&#160;180&#176; half of its own cut. <b>The values are
        /// the companion slice's own</b>, on the SAME X axis — a cut is one &#952; sweep at two
        /// azimuths, so the two halves share the angle axis exactly and no resampling is involved.
        /// Null clears, which every other <c>SetCubeData</c> path does on its own behalf so a stale
        /// back branch cannot outlive the gather that produced it.
        /// </summary>
        public void SetPatternBackBranch(Complex[]? cz, double[]? rv, double phiDeg)
        {
            _backComplexValues = cz;
            _backRealValues    = rv;
            PatternBackPhiDeg  = cz is null && rv is null ? double.NaN : phiDeg;
        }

        /// <summary>
        /// <b>ANT-10 — this trace's pattern over two angle axes</b>, filled by
        /// <see cref="SurfaceResolve"/> when the parent plot is a <see cref="PlotType.Surface3D"/>
        /// and null on every other plot kind. Values are in the trace's own displayed dB quantity,
        /// through the same <see cref="RectY"/> a cut reads, so the surface and the cut beside it
        /// can never be two different quantities.
        /// </summary>
        public PatternSurfaceGrid? SurfaceGrid { get; set; }

        /// <summary>True when the last build was on a pattern plot and this trace's X axis is not an
        /// ANGLE — a frequency sweep on a compass. Surfaces as "&lt;invalid&gt;" on the label rather
        /// than as a plausible shape, exactly as <see cref="RectValueInvalid"/> does.</summary>
        public bool PatternAxisInvalid { get; private set; }

        /// <summary>
        /// True when the last build was on a pattern plot and this trace's values are provably NOT
        /// decibels — see <see cref="PatternValuesCanBeDb"/>. Surfaces as "&lt;invalid&gt;" beside
        /// the other two rather than being drawn.
        /// </summary>
        public bool PatternValueInvalid { get; private set; }

        /// <summary>
        /// <b>Whether this trace's values can be read as DECIBELS, which is what a pattern plot's
        /// radius is.</b>
        ///
        /// <para><b>Reported, 2026-09-11: <c>Etheta</c> on a 3D surface drew a uniform pink
        /// hemisphere.</b> It is a COMPLEX cube, and with no transform <see cref="RectY"/> returns
        /// the linear magnitude — volts, peaking around 0.01 on a real patch. The surface reads its
        /// values as dB against a peak reference and a −25 dB floor, so a span of 0…0.01 "dB" put
        /// every direction on the outer radius in the top colour. <b>That is a perfect hemisphere:
        /// the most plausible wrong answer the scene can produce</b>, and nothing on it said
        /// otherwise.</para>
        ///
        /// <para><b>The test is EXACT rather than a guess about magnitudes.</b> Three cases:
        /// a dB transform (or one baked into an expression) gives dB and passes; <c>Mag</c>,
        /// <c>Real</c>, <c>Imag</c>, <c>Phase</c> — and <c>None</c> on a COMPLEX cube, which
        /// <see cref="RectY"/> resolves to the magnitude — provably do not and are refused; and
        /// <c>None</c> on a REAL cube is left alone, because that is how an already-dB cube
        /// (<c>GainDbi</c>, <c>CoPolLudwig3Db</c>) is legitimately plotted and the plot cannot tell
        /// it from a linear one. <b>So a linear REAL cube (<c>U</c> with no transform) is still
        /// drawable and still wrong</b> — named here rather than guessed at, because the fix for it
        /// is a unit on the cube, which ANT-7 §8 already records as missing.</para>
        /// </summary>
        internal bool PatternValuesCanBeDb =>
            _transformBaked
            || Transform is CubeTransform.dB or CubeTransform.dB10 or CubeTransform.dB20
            || (Transform == CubeTransform.None && _cubeComplexValues is null
                                                && SurfaceComplexSource != true);

        /// <summary>
        /// Whether the cube a SURFACE resolved from was complex — the surface flattens its values to
        /// <c>double</c> before <see cref="PatternValuesCanBeDb"/> can see them, so it records the
        /// kind here. Null on any trace that has not resolved a surface.
        /// </summary>
        internal bool? SurfaceComplexSource { get; set; }

        /// <summary>The sentence a refused pattern value carries, in R-mom-17's shape: what is wrong,
        /// and the flag that answers it.</summary>
        internal const string PatternValueRefusal =
            "A pattern plot reads its radius in DECIBELS, and this trace's values are not decibels: "
          + "a complex cube with no dB transform is drawn as its linear magnitude, which fills the "
          + "whole scale and draws a uniform hemisphere. Set the transform to dB20 for a FIELD "
          + "quantity (Etheta, Ephi) or dB10 for a POWER one (U).";

        /// <summary>The unit the radial numbers should carry, derived from the cube's own value unit
        /// and the transform applied to it. Null when nothing better than "dB" can be said.</summary>
        public string? PatternDbUnit
        {
            get
            {
                string? u = CubeValueUnit;
                if (string.IsNullOrWhiteSpace(u)) return null;
                // Already decibels (ANT-5's dBi metrics, ANT-6's dB co/cross) — the transform is None
                // and the unit passes straight through.
                if (u.StartsWith("dB", StringComparison.OrdinalIgnoreCase)) return u;
                // A linear quantity read in dB — the unit names what the ratio is OF, which is the
                // half a bare "dB" loses (ANT-4's U is W/sr, and dB(W/sr) is not dBi).
                return Transform is CubeTransform.dB or CubeTransform.dB10 or CubeTransform.dB20
                    ? $"dB({u})" : null;
            }
        }

        /// <summary>The largest dB value this trace holds, or −∞ when it holds none. Read by the plot
        /// to place a normalised outer ring across every trace at once.</summary>
        public double PatternPeakDb()
        {
            double peak = double.NegativeInfinity;
            foreach (double v in PatternDbValues())
                if (v > peak) peak = v;
            return peak;
        }

        /// <summary>How many samples sit strictly above <paramref name="referenceDb"/> — what an
        /// absolute reference below the data has to report rather than silently flatten.</summary>
        public int PatternCountAbove(double referenceDb)
        {
            int n = 0;
            foreach (double v in PatternDbValues())
                if (v > referenceDb) n++;
            return n;
        }

        /// <summary>Every finite dB sample on this trace — the single curve, or every curve of a
        /// family. The values are the SAME ones the path is built from (<see cref="RectY"/>), so the
        /// reference can never be taken of a different number than the one drawn.</summary>
        private IEnumerable<double> PatternDbValues()
        {
            // ANT-10: a surface's samples ARE its grid, and they are already through RectY. Read
            // first, because the same trace can carry a stale rank-1 gather from the plot kind it
            // was on before — and a normalised reference taken from the cut rather than the surface
            // would put the peak of the surface somewhere other than the outer ring.
            if (SurfaceGrid is { } g)
            {
                foreach (double v in g.Db)
                    if (double.IsFinite(v)) yield return v;
                yield break;
            }

            if (FamilyCurves.Count > 0)
            {
                foreach (var fc in FamilyCurves)
                {
                    int n = fc.RawComplex?.Length ?? fc.RawReal?.Length ?? 0;
                    for (int i = 0; i < n; i++)
                    {
                        double? y = RectY(fc.RawComplex is { } cz ? cz[i] : (Complex?)null,
                                          fc.RawComplex is null && fc.RawReal is { } rv ? rv[i] : (double?)null);
                        if (y is double v && double.IsFinite(v)) yield return v;
                    }
                }
                yield break;
            }

            int m = CubeSampleCount;
            for (int i = 0; i < m; i++)
            {
                double? y = RectY(_cubeComplexValues is { } c ? c[i] : (Complex?)null,
                                  _cubeComplexValues is null && _cubeRealValues is { } r ? r[i] : (double?)null);
                if (y is double v && double.IsFinite(v)) yield return v;
            }

            // The back branch is part of THIS trace's data, so the plot's shared reference has to
            // see it: a whole-plane cut whose peak is behind broadside would otherwise be normalised
            // against its front half alone and drawn clipping through the outer ring.
            int bm = _backComplexValues?.Length ?? _backRealValues?.Length ?? 0;
            for (int i = 0; i < bm; i++)
            {
                double? y = RectY(_backComplexValues is { } bc ? bc[i] : (Complex?)null,
                                  _backComplexValues is null && _backRealValues is { } br ? br[i] : (double?)null);
                if (y is double v && double.IsFinite(v)) yield return v;
            }
        }

        /// <summary>
        /// One pattern sample as a world point on the unit disc, or null when it cannot be drawn.
        /// The RADIUS is clamped to the floor rather than dropped — see
        /// <see cref="PolarPatternScale.Radius"/> — so only a non-finite VALUE skips a point.
        /// </summary>
        private Vector2? PatternPoint(double angleUnits, double degPerUnit,
                                      Complex? cz, double? rv, PolarPatternScale scale)
        {
            double? y = RectY(cz, rv);
            if (y is not double db) return null;
            double r = scale.Radius(db);
            if (!double.IsFinite(r)) return null;
            double deg = angleUnits * degPerUnit;
            var (x, yy) = PolarPatternAngle.Point(MirrorPatternAngle ? -deg : deg, r);
            return new Vector2((float)x, (float)yy);
        }

        // ---- Markers ----------------------------------------------------

        public List<Marker> Markers { get; } = new();

        // ---- Pre-built geometry (world coordinates) ---------------------

        public List<Vector2> Points                     { get; private set; } = new();

        /// <summary>
        /// <b>Which cube SAMPLE drew each entry of <see cref="Points"/></b>, for a cube-bound trace —
        /// one entry per point, filled by <see cref="BuildCubePath"/>. A front-branch sample is its
        /// own index; a <b>back-branch</b> (φ + 180°) sample is stored as its bitwise complement, so
        /// it is negative and the two halves of a whole-plane cut can never be confused.
        ///
        /// <para>It exists because a point's position in this list is <b>not</b> its position in the
        /// cube: a whole-plane pattern draws the back branch first and then the front, so the second
        /// half of the list indexes past the end of the cube's own arrays — every marker on it read
        /// <c>NaN</c> and the angle it reported was pinned to the last sample. A non-finite value is
        /// also skipped when the path is built, which shifts every later point by one. Empty for a
        /// trace whose Points did not come from a cube; <see cref="CubeMarkerSample"/> falls back to
        /// the raw index then.</para>
        /// </summary>
        private readonly List<int> _pointSample = new();

        /// <summary>
        /// <b>Which cube samples the run actually SOLVED</b> — one entry per sample of the bound
        /// cube's swept axis, or null when the source says nothing about the question, which is the
        /// ordinary case and means every sample is one. Set by <see cref="SetCubeData"/> from
        /// <see cref="RfCore.Data.SampleProvenance"/>; read only by <see cref="PointIsSolved"/>.
        /// </summary>
        private bool[]? _sampleSolved;

        /// <summary>
        /// <b>True when <see cref="Points"/>[<paramref name="p"/>] stands on a sample the run
        /// produced</b>, false when it was modelled from the ones that were.
        ///
        /// <para>This is what a point MARKER is drawn on, and nothing else: a marker is the one
        /// piece of plot furniture that asserts "a sample is here", so drawing it on an interpolated
        /// point claims a solve that never happened. The LINE still runs through every published
        /// point — that is the curve the run stands behind, modelled parts included — and the
        /// distinction stays visible instead of being hidden by dropping them (owner, 2026-09-11).</para>
        ///
        /// <para>True for every point of every trace whose source carries no mask, so a Touchstone
        /// file and a circuit analysis are unchanged.</para>
        /// </summary>
        public bool PointIsSolved(int p)
        {
            // The cube path's mask first, then the NETWORK's own — a trace bound to an SNP (which is
            // what "add a trace" seeds from any source carrying an S cube, and therefore what the
            // owner's s-parameter plot actually was) never goes near SetCubeData.
            var solved = _sampleSolved ?? Data.SolvedMask;
            if (solved is null) return true;
            if (IsFamily || _pointSample.Count != Points.Count) return true;
            if (p < 0 || p >= _pointSample.Count) return true;
            int s = _pointSample[p];
            if (s < 0) s = ~s;                       // the back branch of a whole-plane cut
            return s < 0 || s >= solved.Length || solved[s];
        }

        public List<Vector2> StabilityCircleCentres     { get; private set; } = new();
        public List<double>  StabilityCircleRadii       { get; private set; } = new();
        public List<bool>    StabilityCircleStableInside { get; private set; } = new();

        // ---- Frequency range --------------------------------------------

        /// <summary>
        /// Whether this trace's X runs over frequency, so a Smith or polar plot's bottom row — <c>freq (a to b GHz)</c> —
        /// says something true about it: a network trace, or a cube trace over a frequency (or harmonic) axis. A cube
        /// traced over anything else — a loadpull's <c>gridPoint</c>, a bias index — has no frequency span, and reading its
        /// axis values as hertz printed <c>freq (0 to 7.2E-08 GHz)</c> under a region-of-convergence chart.
        /// <para>Read where <see cref="ExcludeFromAxisLabels"/> is: <c>AxesRenderer.DrawComplexXLabels</c> and
        /// <c>PlotCanvasGeometry.BottomLabelExtraLogical</c>, which must agree.</para>
        /// </summary>
        public bool HasFrequencyX => !IsCubeBound
            || (XSpec is null && (CubeXUnit is "Hz" or "kHz" or "MHz" or "GHz"
                                  || string.Equals(CubeXAxisName, HarmonicAxisName, StringComparison.Ordinal)));

        public double MinFreq => IsCubeBound
            ? (_cubeXValues?.Length > 0 ? _cubeXValues[0]  : double.NaN)
            : (Data.Frequencies.Length > 0 ? Data.Frequencies.Min() : double.NaN);
        public double MaxFreq => IsCubeBound
            ? (_cubeXValues?.Length > 0 ? _cubeXValues[^1] : double.NaN)
            : (Data.Frequencies.Length > 0 ? Data.Frequencies.Max() : double.NaN);

        // ---- Description string -----------------------------------------

        /// <summary>Full description including the source-file prefix.</summary>
        public string Description => DescriptionFor(includePrefix: true);

        /// <summary>Short description with no source-file prefix.</summary>
        public string ShortDescription => DescriptionFor(includePrefix: false);

        /// <summary>
        /// The trace's quantity as a READOUT writes it — marker info box, marker editor, the
        /// info box's own trace menu — in the same display language the plot's Y-axis label uses:
        /// <c>S(1,1) dB20</c>, never <c>dB(S(1,1))</c>. Optionally prefixed with the source-file
        /// stem, exactly as <see cref="Description"/> does.
        /// </summary>
        /// <remarks>
        /// <b>Owner, 2026-08-21:</b> <i>"the MarkerInfoBox and popup window are not respecting the
        /// y-label used for s-parameters … I don't want these two text renderings to drift,
        /// 'S(1,1) dB20' is the correct."</i>
        ///
        /// <para>The axis label moved onto <see cref="TraceLabeler"/>'s language on 2026-08-20; the
        /// marker readouts still read <see cref="ShortDescription"/>, so one plot showed a trace
        /// labelled two ways. Both halves now come through
        /// <see cref="TraceLabeler.QuantityFor"/> — the same single transform-suffix table — which
        /// is the only arrangement in which they cannot drift apart again.</para>
        ///
        /// <para><see cref="Description"/>/<see cref="ShortDescription"/> are deliberately left
        /// alone: they are the trace's own description, and <c>BuildPickerYExpression</c> reads
        /// <see cref="ShortDescription"/> as an EXPRESSION fallback, where a trailing " dB20"
        /// suffix would not parse.</para>
        /// </remarks>
        public string ReadoutDescription(bool showFilePrefix)
        {
            if (HasLabel) return Label!;
            string prefix = showFilePrefix && SourcePath != null
                ? System.IO.Path.GetFileNameWithoutExtension(SourcePath) + ".."
                : "";
            return prefix + TraceLabeler.QuantityFor(this);
        }

        /// <summary>
        /// The file this trace's data came from: <see cref="SourcePath"/> when set, otherwise the
        /// bound network's own <c>FilePath</c>.
        ///
        /// <para>One definition, because the two used to disagree: a trace with a null SourcePath
        /// but a perfectly well-known <c>Data.FilePath</c> contributed NO source component to
        /// <see cref="TraceLabeler.ComputeMinimalLabels"/>, so it alone lost its alias prefix while
        /// every sibling on the plot kept theirs — the label convention silently not applying to
        /// one trace.</para>
        /// </summary>
        public string? EffectiveSourcePath => SourcePath ?? Data?.FilePath;

        /// <summary>
        /// DataCube-shorthand label for use as a Table column header, e.g. <c>V[0, 1, :]</c>.
        /// Pinned axes show their integer index; the kept (X) axis shows ':'.
        /// Transform prefix is prepended when non-None (e.g. <c>dB20 V[0, 1, :]</c>).
        /// Falls back to <see cref="ShortDescription"/> for non-cube traces.
        /// Note: uses index-form for pinned tokens (the documented fallback).
        /// </summary>
        public string CubeShorthand
        {
            get
            {
                string baseLabel;
                if (InvalidSpecText is not null)        baseLabel = $"{InvalidSpecText} <invalid>";
                else if (Expression is not null)        baseLabel = WithXSourceAlias(Expression);
                else if (!IsCubeBound || Slice is null) baseLabel = ShortDescription;
                else                                    baseLabel = BuildPickerExpression();
                if (ScalarOnNonTableInvalid && !baseLabel.Contains("<invalid")) baseLabel += " <invalid>";
                return baseLabel;
            }
        }

        /// <summary>
        /// Y-axis label for this trace on a Rect plot: always the caller-supplied minimal label
        /// (<see cref="TraceLabeler.ComputeMinimalLabels"/>, which already handles quantity
        /// formatting for BOTH network and cube-bound traces via its own CubeShorthand-equivalent
        /// logic, and — the point of this parameter — the source alias), with soft suffixes:
        ///   • " &lt;invalid: complex on scalar plot type&gt;" when a cube-bound value can't render
        ///     on Rect (complex value, scalar plot type),
        ///   • " dimension mismatch" when this trace's cube X-axis differs from the plot's X-axis.
        /// A prior version of this method recomputed its OWN label for cube-bound traces
        /// (CubeShorthand + a raw file-STEM prefix, never the user's alias) instead of using the
        /// supplied one — that divergence is exactly why switching a trace's data source used to
        /// leave the Rect Y-axis label showing the wrong (un-aliased, or stale) text even after the
        /// underlying label-strip mechanism was fixed to recompute correctly.
        /// </summary>
        public string RectYLabel(string networkFallback, bool dimensionMismatch)
        {
            if (IsContourTrace) return "";
            string baseLabel = networkFallback;
            if (IsCubeBound && RectValueInvalid && !baseLabel.Contains("<invalid"))
                baseLabel += " <invalid: complex on scalar plot type>";
            if (IsCubeBound && PatternAxisInvalid && !baseLabel.Contains("<invalid"))
                baseLabel += " <invalid: a dB polar plot sweeps an ANGLE>";
            if (IsCubeBound && PatternValueInvalid && !baseLabel.Contains("<invalid"))
                baseLabel += " <invalid: a pattern radius is dB — set dB20 (field) or dB10 (power)>";
            if (dimensionMismatch) baseLabel += " dimension mismatch";
            baseLabel += TrialLegendSuffix;   // brief-yield-9: "— 471 pass · 29 fail", "— R² = 0.93"
            if (IsZ0ReReferenced) baseLabel += " @ Z0=" + ComplexStringHelper.Format(_z0) + "Ω";
            // NOT the reference-level suffix: this method appends to the caller's MINIMAL label,
            // which TraceLabeler has already put it on. Added here too it would read twice.
            return baseLabel;
        }

        /// <summary>
        /// True when this trace's displayed reference <see cref="Z0"/> has been changed away from
        /// the SOURCE's own reference — brief-dd-z0-renormalization.md §4. Compared against the
        /// source, never a literal 50 Ω, so a native-75 Ω source displayed at 75 Ω shows no token.
        /// A genuinely non-uniform/complex ("unusual") source has no single native value to compare
        /// against — displaying it at ANY uniform reference is already a re-reference, so the token
        /// always shows in that case. Restricted to the same trace kinds that actually expose the Z0
        /// field to the user (network: non-derived MatrixType.S; cube: a network-param S/Z/Y element)
        /// — everywhere else <see cref="Z0"/> is an inert default the user never touched.
        /// <para>Gated on <see cref="Z0OverrideEnabled"/>: with Override off nothing is
        /// renormalized at all, so the data IS at the source's own reference and the token would be
        /// a lie — including for an "unusual" (non-uniform) source, which is now rendered raw.</para>
        /// </summary>
        /// <summary>
        /// <b>What reference a dBm level is drawn at, ALWAYS stated</b> — not only when it is
        /// overridden. The number on the plot is a level, and a level without its reference is not
        /// reproducible: the run's own is in the file, but a PICTURE of the trace carries no file,
        /// and a reader has no way to tell an overridden trace from an un-overridden one. This is
        /// the same rule the pattern plot follows when it refuses to draw an unlabelled normalised
        /// pattern. Null on every trace that is not a referenced level.
        /// </summary>
        internal string? ReferenceLevelSuffix
        {
            get
            {
                if (!IsReferencedLevel) return null;
                double r = EffectiveReferenceInputPowerDbm;
                return " @ " + r.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)
                     + " dBm in";
            }
        }

        private bool IsZ0ReReferenced
        {
            get
            {
                if (!Z0OverrideEnabled) return false;
                if (!IsCubeBound)
                {
                    if (Derived != DerivedParameters.None || MatrixType != MatrixType.S) return false;
                    return SourceZ0IsUnusual || _z0 != Data.Z0;
                }
                if (SourceZ0PerPort is not { Length: > 0 } perPort) return false;
                return SourceZ0IsUnusual || _z0 != perPort[0];
            }
        }

        /// <summary>Computes the function-call shorthand from CubeName/Slice/Transform only,
        /// ignoring Expression.  Used by the owner to sync Expression after picker edits.</summary>
        internal string BuildPickerExpression()
        {
            string body = BuildPickerYExpression();
            return IsVersus ? VersusSpec.Join(body, XSpecDisplay) : body;
        }

        /// <summary>The Y side alone — the shorthand as it was before "plot versus" existed.
        /// <see cref="BuildPickerExpression"/> appends the <c>vs X</c> half on top of this.</summary>
        private string BuildPickerYExpression()
        {
            if (PickerBody() is not { } body)
            {
                // The fallback description can itself be a "Y vs X" string (it reads Expression),
                // so take only its Y half — otherwise re-appending the X side would compound into
                // "Gain vs Pout vs Gain" on the next edit.
                string d = ShortDescription;
                return VersusSpec.TrySplit(d, out var yHalf, out _, out _) ? yHalf : d;
            }
            return Transform == CubeTransform.None
                ? body
                : $"{TransformFunctionName(Transform)}({body})";
        }

        /// <summary>
        /// What a picker trace reads, WITHOUT its transform — <c>SP1.S[:, 2, 1]</c>, or a WSProbe
        /// metric's measure-line call — or null for a trace the picker did not author.
        /// <paramref name="forExpression"/> writes a narrowed X as a whole axis (<c>:</c>): the
        /// card's <c>a..b</c> is its own spelling, not the expression language's, and a goal states
        /// its range separately ("Add as goal…", brief-tuneopt-9 R-to9-4).
        /// </summary>
        internal string? PickerBody(bool forExpression = false)
        {
            // WSP-4: a WSProbe trace names itself the way a measure line would (overview D-5), not
            // by the slice through the raw wsp matrix its values are computed FROM. `mag(SP1.wsp[:,
            // 0, 0])` is a true description of the read and a false description of the quantity.
            if (IsWspTrace) return WspMetrics.AccessorText(Wsp!, CubeName);

            if (CubeName is null || Slice is null) return null;
            if (Slice.Length == 0) return CubeName;   // scalar (rank-0) cube — no axes to slice
            // A single whole-axis X (e.g. "PDC[:]") reads better bare.
            if (Slice.Length == 1 && Slice[0].Role == AxisRole.KeepAsX && (forExpression || !Slice[0].IsNarrowedRange))
                return CubeName;
            var parts = Slice.Select(s =>
                // A narrowed X must re-emit as "a..b", the same end-exclusive spelling
                // SliceTokenParser reads back. Emitting a bare ":" here was the other half of the
                // dropped-range bug: the shortcut above already excludes IsNarrowedRange, but this
                // mapping widened the range anyway, so anything that regenerates the spec text —
                // an S/Z/Y toggle, a signal reselection — silently threw the narrowing away
                // mid-session, with no edit by the user.
                s.IsNarrowedRange && !forExpression ? $"{s.RangeStart}..{s.RangeEndExclusive}"
                : s.Role == AxisRole.KeepAsX       ? ":"
                : s.Role == AxisRole.FamilyIterate ? "~"
                // 1-based port number (S[:, 2, 1] = S21); the WSProbe matrix's row/col read the
                // same way, because its axis values are 1-based too (SliceTokenParser).
                // A linked pin writes back as the name it follows (R-ddl1-5); an expression elsewhere (a goal)
                // cannot follow a marker, so it takes the index the link resolved to.
                : s.IsLinked && !forExpression && s.LinkName is { Length: > 0 } ln ? "@" + ln
                : (s.AxisName is "i" or "j" or "row" or "col") ? (s.Index + 1).ToString()
                : !string.IsNullOrEmpty(s.Label)   ? $"\"{s.Label}\""
                // A `port` axis is read by VALUE, so it is written by value — see
                // PinnedAxisSpecToken for what went wrong when this emitted the index.
                : PinnedAxisSpecToken(s.AxisName) is { Length: > 0 } spec ? spec
                : s.AxisName == "port"             ? (s.Index + 1).ToString()
                :                                    s.Index.ToString());
            return $"{CubeName}[{string.Join(", ", parts)}]";
        }

        /// <summary>Maps a CubeTransform to the exact expression-engine function name.
        /// Case matters: the evaluator's function switch is case-sensitive and expects
        /// "dB"/"dB20"/"dB10" (capital B) — lower-casing the enum name (e.g. "db20")
        /// produces an UnknownFunction error. mag/phase/real/imag/conj are already lowercase.</summary>
        internal static string TransformFunctionName(CubeTransform t) => t switch
        {
            CubeTransform.dB20  => "dB20",
            CubeTransform.dB10  => "dB10",
            CubeTransform.dB    => "dB",
            CubeTransform.Mag   => "mag",
            CubeTransform.Phase => "phase",
            CubeTransform.Real  => "real",
            CubeTransform.Imag  => "imag",
            CubeTransform.Conj  => "conj",
            CubeTransform.PhaseUnwrapped => "unwrap",
            _                   => t.ToString().ToLowerInvariant(),
        };

        private string DescriptionFor(bool includePrefix)
        {
            string prefix = includePrefix && SourcePath != null
                ? System.IO.Path.GetFileNameWithoutExtension(SourcePath) + ".."
                : "";

            // Contour: a loadpull contour trace has no S-parameter element, so it must not fall
            // through to the S(row+1,col+1) branch (which would mislabel it e.g. "dB(S(1,1))").
            // Use the contour's own human-readable title (e.g. "P-3dB Pout (dBm)").
            if (IsContourTrace && ContourData is { } cd)
                return $"{prefix}{cd.TitleString()}";

            // Cube-bound: minimal label.
            if (IsCubeBound)
            {
                var lbl = $"{prefix}{Expression ?? CubeName ?? ""}";
                if (ByEm) lbl += " (EM)";
                if (ScalarOnNonTableInvalid) lbl += " <invalid>";
                return lbl;
            }

            if (IsDerived)
                return MaxGainIsLog
                    ? $"{prefix}dB10({Derived.Description()})"
                    : $"{prefix}{Derived.Description()}";

            string el = $"({Row + 1},{Col + 1})";
            return YAxis switch
            {
                DependentVarFormat.Db        => $"{prefix}dB({MatrixType}{el})",
                DependentVarFormat.Mag       => $"{prefix}mag({MatrixType}{el})",
                DependentVarFormat.Phase     => $"{prefix}phase({MatrixType}{el})",
                DependentVarFormat.Complex   => $"{prefix}{MatrixType}{el}",
                DependentVarFormat.Real      => $"{prefix}real({MatrixType}{el})",
                DependentVarFormat.Imaginary => $"{prefix}imag({MatrixType}{el})",
                _                            => $"{prefix}{MatrixType}{el}"
            };
        }

        // ---- Constructors -----------------------------------------------

        public Trace(
            SNP                data,
            MatrixType         matrixType,
            int                row,
            int                col,
            DependentVarFormat yAxis,
            bool               secondaryAxis = false,
            TraceProperties?   properties    = null)
        {
            _data             = data;
            _matrixType       = matrixType;
            _yAxis            = yAxis;
            _row              = row;
            _col              = col;
            Slot              = secondaryAxis;
            Properties        = properties ?? new TraceProperties();
            _z0               = new Complex(data.Z0.Real, data.Z0.Imaginary);
        }

        public Trace(Trace src, int incrementColorBy = 0, bool includeMarkers = true)
        {
            _data             = src.Data;
            _matrixType       = src.MatrixType;
            _yAxis            = src.YAxis;
            _row              = src.Row;
            _col              = src.Col;
            Slot              = src.Slot;
            _derived          = src.Derived;
            Properties        = new TraceProperties(src.Properties, incrementColorBy);
            _z0               = src.Z0;
            Z0OverrideEnabled = src.Z0OverrideEnabled;
            SourceRef         = src.SourceRef;
            SourcePath        = src.SourcePath;
            ColumnWidth       = src.ColumnWidth;
            XColumnWidth      = src.XColumnWidth;
            foreach (var kvp in src.FamilyColumnWidths)
                FamilyColumnWidths[kvp.Key] = kvp.Value;
            // Cube-bound identity fields (Phase 7.2c-a).
            Wsp             = src.Wsp?.Clone();
            CubeName        = src.CubeName;
            Slice           = src.Slice;   // AxisSlice[] is immutable; sharing is safe.
            Transform       = src.Transform;
            Expression      = src.Expression;
            XSpec           = src.XSpec;
            ExpressionFreqIndex = src.ExpressionFreqIndex;
            ExpressionFreqLink     = src.ExpressionFreqLink;
            ExpressionFreqLinkName = src.ExpressionFreqLinkName;
            ShownBy         = src.ShownBy;
            ShownByInverted = src.ShownByInverted;
            ShownByName     = src.ShownByName;
            ExpressionFreqPin   = src.ExpressionFreqPin;
            StableSide          = src.StableSide;
            ShadeRegion         = src.ShadeRegion;
            XSourcePath     = src.XSourcePath;
            XSourceAlias    = src.XSourceAlias;
            ExpressionError = src.ExpressionError;
            IsPointCloud    = src.IsPointCloud;
            PointLabels     = src.PointLabels;
            MarkerValueName = src.MarkerValueName;
            Label           = src.Label;
            _eye               = src._eye;
            _cubeXValues       = src._cubeXValues;
            _cubeComplexValues = src._cubeComplexValues;
            _cubeRealValues    = src._cubeRealValues;
            _cubeXAxisName     = src._cubeXAxisName;
            _cubeXUnit         = src._cubeXUnit;
            _cubeXLabels       = src._cubeXLabels;
            CubeValueUnit      = src.CubeValueUnit;
            PatternScale       = src.PatternScale;
            SurfaceGrid        = src.SurfaceGrid;
            // The two pattern-cut authoring flags. MirrorPatternAngle was not copied before, so a
            // copied or pasted back-branch trace silently became a second FRONT branch drawn over
            // the first — invisible on a symmetric pattern, which is every pattern anybody tests a
            // copy/paste on. The back-branch VALUES are not copied: they belong to a gather, and
            // the copy re-resolves like every other cube field above.
            MirrorPatternAngle = src.MirrorPatternAngle;
            NoLegend           = src.NoLegend;
            PatternWholePlane  = src.PatternWholePlane;
            ReferenceInputPowerDbmOverride = src.ReferenceInputPowerDbmOverride;
            BakedReferenceInputPowerDbm    = src.BakedReferenceInputPowerDbm;
            // The statistics view (brief-yield-8): what it was rewritten from and the fit toggle. The fit's
            // numbers, the bar width and the spec lines are a resolve's, and the copy re-resolves.
            StatisticsOrigin = src.StatisticsOrigin;
            ShowNormalFit    = src.ShowNormalFit;
            // The trial views (brief-yield-9): what is authored. What they resolve to is the copy's own
            // resolve's, and a selection is the window's to set.
            ColorBy          = src.ColorBy;
            ShowNominal      = src.ShowNominal;
            Envelope         = src.Envelope;
            ShowCurves       = src.ShowCurves;
            ShowFitLine      = src.ShowFitLine;
            _pinnedSpectralName   = src._pinnedSpectralName;
            _pinnedSpectralLabel  = src._pinnedSpectralLabel;
            _pinnedSpectralFreqHz = src._pinnedSpectralFreqHz;
            _pinnedAxisDisplay    = src._pinnedAxisDisplay;
            _pinnedAxisSpecToken  = src._pinnedAxisSpecToken;
            _cubeIsScalar      = src._cubeIsScalar;
            _transformBaked    = src._transformBaked;
            _lastPlotType      = src._lastPlotType;
            _f0ByX             = src._f0ByX;
            // Per-port Z0 (Phase 7.2f).
            SourceZ0PerPort   = src.SourceZ0PerPort;
            SourcePortNumbers = src.SourcePortNumbers;
            SourceZ0IsUnusual = src.SourceZ0IsUnusual;
            // Family axis name (Phase 7.3b).
            FamilyAxisName = src.FamilyAxisName;
            FamilyAxisUnit = src.FamilyAxisUnit;
            // Contour traces: deep-copy authoring fields so paste gets an independent
            // ContourData that re-fits independently.  Grid/Levels/caches are left null
            // and repopulated when the pasted trace's VM calls RebuildContour.
            ContourData = src.ContourData?.Clone();
            SummaryColumn = src.SummaryColumn?.Clone();
            if (includeMarkers)
                foreach (var m in src.Markers)
                    Markers.Add(new Marker(m));
        }

        // ---- Path building ----------------------------------------------

        public void BuildPath(PlotType plotType, FreqUnit freqUnit)
        {
            // ANT-10: the grid belongs to the 3D plot and to nothing else. Dropped on the way to any
            // other kind, so a trace switched away and back cannot draw a surface resolved against a
            // slice the author has since changed — the same clear-first contract the cube gather has.
            if (plotType != PlotType.Surface3D) SurfaceGrid = null;

            if (_eye is { } eye)
            {
                BuildEyePath(eye, plotType, freqUnit);
                return;
            }
            if      (IsFamily)    BuildFamilyPath(plotType, freqUnit);
            else if (IsCubeBound) BuildCubePath(plotType, freqUnit);
            else if (IsDerived)   BuildDerivedPath(plotType, freqUnit);
            else                  BuildMatrixPath(plotType, freqUnit);
        }

        // ---- Plot-type remap (Phase brief-dd-plot-type-integrity §1) ----

        /// <summary>
        /// Single source of truth for what a plot-type change does to a CUBE-BOUND trace's
        /// Transform/Expression. Called by <see cref="Plot.SetPlotType"/> for every trace, right
        /// before <see cref="BuildPath"/>. A valid trace must stay valid across every plot-type
        /// change — this transforms only as much as the new plot type requires, and never blanks or
        /// deletes a trace that can still be made to render.
        ///
        /// <para>No-op for: a non-cube trace (network/derived plot-type behaviour is unchanged and
        /// stays in <see cref="Plot.SetPlotType"/> — it predates cube binding and has its own
        /// well-established rules); a contour trace (already plot-type aware via
        /// <c>TraceRowViewModel.RebuildContour</c>); Table on EITHER side (a Table renders complex
        /// and scalar cells alike — no transform change, either direction); a REAL multi-cube
        /// expression result (<see cref="TransformIsInert"/> — the transform lives in the baked
        /// expression text, never in <see cref="Transform"/>); real (non-complex) underlying data
        /// (nothing to remap to — kept as-is so the reverse switch restores a perfectly good
        /// trace); and a Rect→Rect-equivalent transition (Smith↔Polar, both complex-plane).</para>
        ///
        /// <para>Only rewrites <see cref="Expression"/> for a genuine picker-authored trace
        /// (<see cref="CubeName"/> != null) — a user-typed multi-cube expression is never rewritten,
        /// only its <see cref="Transform"/> (see CLAUDE.md §"Transform combo must not corrupt a
        /// network trace").</para>
        /// </summary>
        internal void RemapForPlotType(PlotType oldType, PlotType newType)
        {
            if (oldType == newType) return;
            if (!IsCubeBound || IsContourTrace) return;
            if (oldType == PlotType.Table || newType == PlotType.Table) return;
            if (TransformIsInert) return;

            bool wasComplexPlane = oldType.IsComplex();
            bool isComplexPlane  = newType.IsComplex();
            if (wasComplexPlane == isComplexPlane) return;   // both Rect-side — nothing to remap

            if (!CubeDataIsComplex) return;   // real cube-bound data: keep as-is either direction

            if (isComplexPlane)
            {
                // → Smith/Polar: undo any scalar reduction so the complex value passes through.
                if (Transform is CubeTransform.None or CubeTransform.Conj) return;
                Transform = CubeTransform.None;
            }
            else
            {
                // → Rect: apply the same "first-add nicety" default a fresh complex trace gets
                // (TraceRowViewModel.DefaultTransformFor's single source of truth).
                if (Transform is not (CubeTransform.None or CubeTransform.Conj)) return;
                Transform = DefaultRectTransform(true, HasPortAxes, CubeName);
            }

            if (CubeName is not null) Expression = BuildPickerExpression();
        }

        /// <summary>True when the currently-bound cube data is complex — family-aware (a family
        /// trace's underlying arrays live in <see cref="FamilyCurve.RawComplex"/>/RawReal, not the
        /// single-slice <c>_cubeComplexValues</c> cache). Also drives <c>TraceRowViewModel</c>'s
        /// per-plot-type transform-list filtering (§4).</summary>
        internal bool CubeDataIsComplex => _unwrappedFromComplex || (IsFamily
            ? FamilyCurves.Count > 0 && FamilyCurves[0].RawComplex is not null
            : _cubeComplexValues is not null);

        /// <summary>The values were complex and <c>TraceResolve</c> turned them into an unwrapped phase, so the trace
        /// holds a real series of what was a complex quantity — the transform list and the plot-type remap still need
        /// to know it was complex. Set by every <see cref="SetCubeData"/>/<see cref="SetFamilyData"/>, so it
        /// describes the data it came with.</summary>
        private bool _unwrappedFromComplex;

        /// <summary>The transform combo's order: the unwrapped phase beside the phase, not after Conj.</summary>
        public static readonly CubeTransform[] TransformMenuOrder =
        {
            CubeTransform.None, CubeTransform.dB20, CubeTransform.dB10, CubeTransform.dB, CubeTransform.Mag,
            CubeTransform.Phase, CubeTransform.PhaseUnwrapped, CubeTransform.Real, CubeTransform.Imag, CubeTransform.Conj,
        };

        /// <summary>True when this trace's cube axes look like an S/Y/Z port matrix (both "i" and
        /// "j" axes present in <see cref="Slice"/>) — mirrors <c>TraceRowViewModel.IsParameterCube</c>'s
        /// <c>cube.Axes</c> check, from the Trace's own cached Slice (no DataCube at this layer).</summary>
        private bool HasPortAxes => Slice is not null
            && Array.Exists(Slice, s => s.AxisName == "i")
            && Array.Exists(Slice, s => s.AxisName == "j");

        /// <summary>True when this trace is a cube-bound network-parameter REFLECTION element
        /// (bare cube name "S", pinned i == pinned j) — the only cube case where a per-sample
        /// impedance readout is meaningful (brief-dd-z0-renormalization.md §5). Off-diagonal or
        /// non-S cube-bound traces have no impedance meaning.</summary>
        private bool IsCubeReflectionElement
        {
            get
            {
                if (!HasPortAxes || Slice is null || CubeName is null) return false;
                if (BareCubeName(CubeName) != "S") return false;
                AxisSlice? iSlice = null, jSlice = null;
                foreach (var s in Slice)
                {
                    if (s.AxisName == "i") iSlice = s;
                    else if (s.AxisName == "j") jSlice = s;
                }
                return iSlice is { Role: AxisRole.PinToIndex } i
                    && jSlice is { Role: AxisRole.PinToIndex } j
                    && i.Index == j.Index;
            }
        }

        /// <summary>What a far-field cube has to be transformed by to read as a pattern: the rule the trace card and the
        /// <c>plot</c> verb share. Already decibels takes none, a field is 20·log₁₀, a power is 10·log₁₀, any other stated unit
        /// takes none, and only a cube stating no unit is decided by its kind (TraceRowViewModel.DefaultPatternTransform says why).</summary>
        public static CubeTransform DefaultPatternTransform(string? cubeUnit, bool isComplex, string? cubeName)
        {
            string unit = cubeUnit ?? "";
            string bare = cubeName is null ? "" : cubeName[(cubeName.LastIndexOf('.') + 1)..];

            // Already decibels — by unit, or by this repository's own cube-naming convention, which is
            // what carries the answer for a file written before the units were published.
            if (unit is "dB" or "dBi" or "dBm" or "dBc" or "dBsm"
                || bare.EndsWith("Db",  StringComparison.Ordinal)
                || bare.EndsWith("Dbi", StringComparison.Ordinal)
                || bare.EndsWith("Dbm", StringComparison.Ordinal))
                return CubeTransform.None;

            if (unit is "V" or "A")    return CubeTransform.dB20;   // a field
            if (unit is "W" or "W/sr") return CubeTransform.dB10;   // a power

            // A stated unit that is neither a field nor a power is not a decibel quantity. The
            // kind guess below exists for a cube with NO unit and must not reach one that has said
            // what it is.
            if (unit.Length != 0)      return CubeTransform.None;

            return isComplex ? CubeTransform.dB20 : CubeTransform.dB10;
        }

        /// <summary>
        /// The "first-add nicety" default Rect transform for a COMPLEX cube: dB20 for an S-parameter
        /// cube, Mag otherwise. Single source of truth — <c>TraceRowViewModel.DefaultTransformFor</c>
        /// (which seeds a freshly-added trace from an actual <c>RfCore.Data.DataCube</c>) calls this
        /// same table via cube-derived (isComplex, hasPortAxes) inputs; <see cref="RemapForPlotType"/>
        /// calls it from the Trace's own cached state.
        /// </summary>
        internal static CubeTransform DefaultRectTransform(bool isComplex, bool hasPortAxes, string? cubeName)
        {
            if (!isComplex)   return CubeTransform.None;
            if (!hasPortAxes) return CubeTransform.Mag;
            string bare = BareCubeName(cubeName);
            return cubeName is null || bare == "S" ? CubeTransform.dB20 : CubeTransform.Mag;
        }

        private static string BareCubeName(string? cubeName)
        {
            if (cubeName is null) return "";
            int dot = cubeName.LastIndexOf('.');
            return dot < 0 ? cubeName : cubeName[(dot + 1)..];
        }

        // ---- Cube-bound path (Phase 7.2c-a) ----------------------------

        /// <summary>
        /// Injects the 1-D slice arrays produced by the owner (PlotInspectorViewModel)
        /// and immediately rebuilds Points.  Trace never holds a DataSet reference.
        /// </summary>
        /// <param name="backComplex">The &#966;&#160;+&#160;180&#176; half of a whole-plane cut, or
        /// null. <b>Taken here rather than through a separate setter</b> because this method BUILDS
        /// the path: a back branch handed over afterwards would not be in the geometry until the
        /// next rebuild, and one handed over before would be cleared by this call. Null on every
        /// other call site, which is what clears a stale branch from a previous gather.</param>
        /// <param name="backReal">The real form of the same, for a real cube.</param>
        /// <param name="backPhiDeg">That half's own &#966;, for the label.</param>
        /// <param name="sampleSolved">Which samples the run SOLVED, one entry per X sample, or null
        /// when the source says nothing about it (every other call site, and every source but an
        /// adaptively sampled EM sweep). See <see cref="PointIsSolved"/>.</param>
        public void SetCubeData(double[] xValues, Complex[]? complexValues, double[]? realValues,
                                string xAxisName, string? xUnit,
                                PlotType plotType, FreqUnit freqUnit, string[]? xLabels = null,
                                bool transformBaked = false,
                                Complex[]? backComplex = null, double[]? backReal = null,
                                double backPhiDeg = double.NaN,
                                bool[]? sampleSolved = null, bool unwrappedFromComplex = false)
        {
            _cubeIsScalar      = false;
            _transformBaked    = transformBaked;
            _unwrappedFromComplex = unwrappedFromComplex;
            // Set before the path is built and cleared by every call that does not carry one, for
            // the same reason the back branch is: it describes THIS data, and a mask left over from
            // the cube a trace used to be bound to would hide markers at samples that were solved.
            _sampleSolved      = sampleSolved is { Length: > 0 } ? sampleSolved : null;
            SetPatternBackBranch(backComplex, backReal, backPhiDeg);
            SetPinnedSpectral(null, null, double.NaN);   // derived state — reset on data-set (the VM
                                                         // re-applies it for a single-curve pinned trace)
            SetPinnedAxisSpecTokens(null);
            SetPinnedAxisDisplay(null);                  // same contract: resolved from the cube, so it
                                                         // cannot outlive the data it was resolved from
            // Two-tone spectrum is single-sided: each mixing product is shown at its ABSOLUTE
            // frequency |k1·f1+k2·f2| (negative-frequency reps fold onto the positive side, matching
            // single-tone). The "(k1,k2)" label still identifies the product. Magnitudes are unchanged
            // (conjugate reps), and the retained upper-half-plane reps don't collide after folding.
            _cubeXValues = string.Equals(xAxisName, MixIndexAxisName, StringComparison.Ordinal)
                ? Array.ConvertAll(xValues, Math.Abs)
                : xValues;
            var anchors = LocusMarkerSamples();
            _cubeComplexValues = complexValues;
            _cubeRealValues    = realValues;
            _cubeXAxisName     = xAxisName;
            _cubeXUnit         = xUnit;
            _cubeXLabels       = xLabels;
            BuildCubePath(plotType, freqUnit);
            ReanchorLocusMarkers(anchors);
        }

        /// <summary>
        /// The x sample (a frequency, for an S-parameter) each marker on a Smith or Polar LOCUS stands on, read
        /// before new data replaces the old. Such a marker is resolved in two dimensions — to the point nearest
        /// its stored (Re, Im) — so when the curve moved under it (every frame of a tuning drag) it hopped to
        /// whichever sample now lay nearest the OLD point: a jitter of a few pixels along the curve, and a
        /// readout at a different frequency (owner report, 2026-10-25). A Rect marker stores its x and never
        /// had this. Empty for a point cloud (no x order), a family, or a trace with no sample map.
        /// </summary>
        private List<(Marker M, double X, bool Back)> LocusMarkerSamples()
        {
            var anchors = new List<(Marker, double, bool)>();
            // A versus trace has no x order either: its X is another cube's values (brief-ddl-4).
            if (!MarkersResolve2D || IsPointCloud || IsVersus || Markers.Count == 0) return anchors;
            if (_cubeXValues is not { Length: > 0 } xs || _pointSample.Count != Points.Count) return anchors;
            foreach (var m in Markers)
            {
                if (m.FreePosition) continue;
                var (sample, back) = CubeMarkerSample(m);
                if (sample >= 0 && sample < xs.Length) anchors.Add((m, xs[sample], back));
            }
            return anchors;
        }

        /// <summary>Puts each marker <see cref="LocusMarkerSamples"/> read back on the point of the SAME x sample
        /// in the new data, so it rides the curve rather than re-snapping by distance.</summary>
        private void ReanchorLocusMarkers(List<(Marker M, double X, bool Back)> anchors)
        {
            if (anchors.Count == 0 || !MarkersResolve2D || IsPointCloud || IsVersus) return;
            if (_cubeXValues is not { Length: > 0 } xs || _pointSample.Count != Points.Count) return;
            foreach (var (m, x, back) in anchors)
            {
                int best = -1; double bestD = double.PositiveInfinity;
                for (int p = 0; p < _pointSample.Count; p++)
                {
                    int s = _pointSample[p];
                    if ((s < 0) != back) continue;
                    double d = Math.Abs(xs[s < 0 ? ~s : s] - x);
                    if (d < bestD) { bestD = d; best = p; }
                }
                // A sample that came back non-finite (a singular step) leaves the marker where it was, rather
                // than moving it onto a neighbour it would then stay on.
                if (best >= 0 && float.IsFinite(Points[best].X) && float.IsFinite(Points[best].Y))
                    m.PositionStatic = Points[best];
            }
        }

        /// <summary>Binds a scalar (rank-0) cube value. Renders as one Table cell; on any non-Table plot type
        /// the trace produces no geometry and flags ScalarOnNonTableInvalid for a soft label.</summary>
        public void SetScalarCubeData(Complex? complexValue, double? realValue,
                                      PlotType plotType, FreqUnit freqUnit)
        {
            _cubeIsScalar      = true;
            _transformBaked    = false;
            _sampleSolved      = null;
            SetPatternBackBranch(null, null, double.NaN);
            SetPinnedSpectral(null, null, double.NaN);                           // reset derived state
            _cubeXValues       = new[] { 0.0 };                                  // synthetic 1-row anchor
            _cubeComplexValues = complexValue is Complex c ? new[] { c } : null;
            _cubeRealValues    = realValue   is double  r ? new[] { r } : null;
            _cubeXAxisName     = "";
            _cubeXUnit         = null;
            BuildCubePath(plotType, freqUnit);
        }

        private static bool IsFreqUnit(string? unit) => unit is "Hz" or "kHz" or "MHz" or "GHz";

        /// <summary>
        /// True when this trace's X coordinate is a FREQUENCY and therefore moves when the plot's
        /// <see cref="Plot.FreqUnits"/> changes.
        ///
        /// <para>Written as the disjunction of the two tests <see cref="BuildCubePath"/> and
        /// <see cref="BuildFamilyPath"/> actually apply, and for that reason: a predicate that
        /// disagreed with the path builder would rescale a window whose points had not moved, or
        /// leave one behind whose points had.</para>
        /// </summary>
        public bool XIsFrequency
        {
            get
            {
                if (IsContourTrace || IsSummaryColumn) return false;

                // BuildPath's own dispatch, in its own order — anything else and this predicate
                // could say a window should move while the path builder leaves the points where
                // they were. The matrix and derived paths are versus frequency by construction and
                // scale unconditionally; the cube and family paths scale only when the X axis IS a
                // frequency.
                if (!IsFamily && !IsCubeBound) return true;

                return IsFreqUnit(_cubeXUnit)
                    || (string.Equals(_cubeXAxisName, HarmonicAxisName, StringComparison.Ordinal)
                        && _f0ByX is not null);
            }
        }

        // Rect scalar Y from one sample (null → skip point).
        internal double? RectY(Complex? cz, double? rv)
        {
            if (cz is Complex z)
            {
                double y = Transform switch
                {
                    CubeTransform.dB20  => DbFloor.Db20(z.Magnitude),
                    CubeTransform.dB10 or CubeTransform.dB => DbFloor.Db10(z.Magnitude),
                    CubeTransform.Mag   => z.Magnitude,
                    CubeTransform.Phase => z.Phase * 180.0 / Math.PI,
                    CubeTransform.Real  => z.Real,
                    CubeTransform.Imag  => z.Imaginary,
                    _                   => z.Magnitude,
                };
                return double.IsFinite(y) ? y : (double?)null;
            }
            double v = rv!.Value;
            // Expression-baked real value: the transform is already in the expression text — render as-is.
            double yr = _transformBaked ? v : Transform switch
            {
                CubeTransform.dB20 => DbFloor.Db20(Math.Abs(v)),
                CubeTransform.dB10 or CubeTransform.dB => DbFloor.Db10(Math.Abs(v)),
                CubeTransform.Mag  => Math.Abs(v),
                _                  => v,
            };
            // Re-referencing a dBm LEVEL, and it is applied HERE because this is the one funnel
            // every displayed value goes through — the curve, the table cell, the marker readout and
            // the pattern radius all read it, so a re-referenced trace cannot be one number on the
            // plot and another in its own info box. Zero on every trace that is not a referenced
            // level, which is every trace that existed before this.
            yr += ReferenceLevelOffsetDb;
            return double.IsFinite(yr) ? yr : (double?)null;
        }

        /// <summary>Injects N pre-sliced family curves (each a rank-1 X/value pair) and builds their Points.
        /// xValues are shared across curves (same X axis). Each curve carries its own complex/real values.
        /// <para><paramref name="perCurveX"/> is the "plot versus" case and the ONE exception to the
        /// shared-X rule: when supplied, curve k plots against its own X array (Gain-vs-Pout, one curve
        /// per RFfreq, where each curve's Pout differs). <paramref name="xValues"/> then serves as the
        /// trace-level anchor (first curve) for anything that reads a single X array.</para></summary>
        public void SetFamilyData(double[] xValues, string xAxisName, string? xUnit, string familyAxisName,
            IReadOnlyList<(double axisValue, string? axisLabel, Complex[]? cz, double[]? rv)> curves,
            PlotType plotType, FreqUnit freqUnit, string? familyAxisUnit = null,
            IReadOnlyList<double[]>? perCurveX = null, bool unwrappedFromComplex = false)
        {
            _cubeIsScalar = false;
            _transformBaked = IsEyeOverlay; // the typed expression already yields the displayed real values
            if (IsEyeOverlay) _cubeXLabels = null;
            _unwrappedFromComplex = unwrappedFromComplex;
            SetPatternBackBranch(null, null, double.NaN);
            SetPinnedSpectral(null, null, double.NaN);   // a family trace shows the per-curve tag, not a
                                                         // pinned line — clear any stale pinned context
            SetPinnedAxisSpecTokens(null);
            SetPinnedAxisDisplay(null);                  // resolved from the cube — cannot outlive it
            _cubeXValues = xValues; _cubeXAxisName = xAxisName; _cubeXUnit = xUnit;
            _cubeComplexValues = null; _cubeRealValues = null;
            FamilyAxisName = familyAxisName;
            FamilyAxisUnit = familyAxisUnit;
            FamilyCurves.Clear();
            FamilyColumnWidths.Clear();
            Points.Clear();

            for (int k = 0; k < curves.Count; k++)
            {
                var (axisValue, axisLabel, cz, rv) = curves[k];
                FamilyCurves.Add(new FamilyCurve { AxisValue = axisValue, AxisLabel = axisLabel,
                                                     RawComplex = cz, RawReal = rv,
                                                     RawX = perCurveX is not null && k < perCurveX.Count
                                                            ? perCurveX[k] : null });
            }

            BuildFamilyPath(plotType, freqUnit);
        }

        /// <summary>
        /// Rebuilds every <see cref="FamilyCurve"/>'s <c>Points</c> for the given plot type from the
        /// already-cached <c>RawComplex</c>/<c>RawReal</c> arrays — no re-slice from the DataSet needed.
        /// Split out of <see cref="SetFamilyData"/> so a plain plot-type or freq-unit change (which only
        /// calls <see cref="BuildPath"/>, never re-touches the DataSet) can re-render a family trace
        /// too — previously <see cref="BuildPath"/> only dispatched to <see cref="BuildCubePath"/>, which
        /// no-ops for a family trace (its single-slice cube arrays are null by design), so a family
        /// trace's geometry silently went stale on a plot-type switch.
        /// </summary>
        private void BuildFamilyPath(PlotType plotType, FreqUnit freqUnit)
        {
            _lastPlotType = plotType;
            RectValueInvalid = false;
            PatternAxisInvalid = false;
            PatternValueInvalid = false;
            if (_cubeXValues is null) return;

            // A family of cuts — "pin freq, keep θ, iterate φ" — is the full-pattern trace of ANT-7
            // §3, and it draws through the same mapping one cut does.
            if (PatternScale is { } famScale && plotType == PlotType.Polar)
            {
                if (!PolarPatternAngle.TryDegreesPerUnit(_cubeXAxisName, _cubeXUnit, out double famDpu)
                    || !PatternValuesCanBeDb)
                {
                    if (!PatternValuesCanBeDb) PatternValueInvalid = true; else PatternAxisInvalid = true;
                    foreach (var fc0 in FamilyCurves) fc0.Points.Clear();
                    return;
                }

                foreach (var fc in FamilyCurves)
                {
                    fc.Points.Clear();
                    bool cplx = fc.RawComplex is not null;
                    double[] fxs = fc.RawX ?? _cubeXValues;
                    int fn = Math.Min(fxs.Length, cplx ? fc.RawComplex!.Length : fc.RawReal!.Length);
                    for (int i = 0; i < fn; i++)
                    {
                        var p = PatternPoint(fxs[i], famDpu,
                                             cplx ? fc.RawComplex![i] : (Complex?)null,
                                             cplx ? (double?)null : fc.RawReal![i], famScale);
                        if (p is { } pt) fc.Points.Add(pt);
                    }
                }
                return;
            }

            bool isRect = plotType.IsRect();
            bool isHarmonicFamilyX = string.Equals(_cubeXAxisName, HarmonicAxisName, StringComparison.Ordinal) && _f0ByX is not null;
            double xScale = IsFreqUnit(_cubeXUnit) ? freqUnit.Scale() : 1.0;

            foreach (var fc in FamilyCurves)
            {
                fc.Points.Clear();
                bool isComplex = fc.RawComplex is not null;
                if (isRect && isComplex && (Transform == CubeTransform.None || Transform == CubeTransform.Conj))
                { RectValueInvalid = true; continue; }

                // "Plot versus" families carry their own X per curve; every other family shares one.
                double[] xs = fc.RawX ?? _cubeXValues;
                int valueCount = isComplex ? fc.RawComplex!.Length : fc.RawReal!.Length;
                int n = Math.Min(xs.Length, valueCount);

                for (int i = 0; i < n; i++)
                {
                    if (isRect)
                    {
                        double? y = RectY(isComplex ? fc.RawComplex![i] : (Complex?)null, isComplex ? (double?)null : fc.RawReal![i]);
                        if (y is double yy)
                        {
                            double xCoord = isHarmonicFamilyX
                                ? xs[i] * _f0ByX![Math.Min(i, _f0ByX.Length - 1)] * freqUnit.Scale()
                                : xs[i] * xScale;
                            fc.Points.Add(new Vector2((float)xCoord, (float)yy));
                        }
                    }
                    else if (isComplex)
                    {
                        var z = Transform == CubeTransform.Conj ? Complex.Conjugate(fc.RawComplex![i]) : fc.RawComplex![i];
                        fc.Points.Add(new Vector2((float)z.Real, (float)z.Imaginary));
                    }
                }
            }
        }

        private void BuildCubePath(PlotType plotType, FreqUnit freqUnit)
        {
            _lastPlotType = plotType;
            Points.Clear();
            _pointSample.Clear();
            RectValueInvalid = false;
            PatternAxisInvalid = false;
            PatternValueInvalid = false;
            ScalarOnNonTableInvalid = false;
            if (_cubeIsScalar)
            {
                // Scalars render only on a Table (which reads CubeXValues/FormatCubeCell, not Points).
                // Rect/Smith/Polar have nothing meaningful to draw → no points + soft <invalid> label.
                ScalarOnNonTableInvalid = plotType != PlotType.Table;
                return;   // Points already cleared above.
            }
            if (_cubeXValues is null) return;
            if (_cubeComplexValues is null && _cubeRealValues is null) return;

            int  n         = CubeSampleCount;
            bool isComplex = _cubeComplexValues is not null;

            if (!plotType.IsRect())
            {
                // ── Polar, dB radial (ANT-7 §2) ──────────────────────────────────────────────
                //
                //  The ANGLE is the trace's own X axis and the RADIUS is its value in dB, so this is
                //  the one place on a complex plot where a REAL cube draws — and it must, because
                //  every pattern quantity worth plotting (U, gain in dBi, the Ludwig-3 pair) is real.
                if (PatternScale is { } scale && plotType == PlotType.Polar)
                {
                    if (!PolarPatternAngle.TryDegreesPerUnit(_cubeXAxisName, _cubeXUnit, out double dpu))
                    { PatternAxisInvalid = true; return; }
                    // The RADIUS is dB. A complex cube with no dB transform is its linear magnitude,
                    // which on a peak-referenced scale pins every angle to the outer ring — a circle,
                    // which is exactly what a very good antenna looks like.
                    if (!PatternValuesCanBeDb) { PatternValueInvalid = true; return; }

                    // ── THE WHOLE PLANE, AS ONE CURVE ────────────────────────────────────────
                    //
                    //  The back branch is walked OUTWARDS-IN (θ_max down to broadside) at negative
                    //  angles, then the front branch broadside-out, so the single point list runs
                    //  −θ_max → 0 → +θ_max in drawing order. Any other order joins the two halves
                    //  across the disc with a chord that is not in the data.
                    //
                    //  The broadside sample appears in BOTH halves and is drawn twice, at the same
                    //  place: θ = 0 is one direction whichever azimuth names it, and the two gathers
                    //  agree there to the last bit. Dropping one would be a special case that earns
                    //  nothing.
                    if (HasPatternBackBranch)
                    {
                        bool backComplex = _backComplexValues is not null;
                        int  bn = Math.Min(n, backComplex ? _backComplexValues!.Length
                                                          : _backRealValues!.Length);
                        for (int i = bn - 1; i >= 0; i--)
                        {
                            var bp = PatternPoint(-_cubeXValues[i], dpu,
                                                  backComplex ? _backComplexValues![i] : (Complex?)null,
                                                  backComplex ? (double?)null : _backRealValues![i],
                                                  scale);
                            if (bp is { } bpt) { Points.Add(bpt); _pointSample.Add(~i); }
                        }
                    }

                    for (int i = 0; i < n; i++)
                    {
                        var p = PatternPoint(_cubeXValues[i], dpu,
                                             isComplex ? _cubeComplexValues![i] : (Complex?)null,
                                             isComplex ? (double?)null : _cubeRealValues![i], scale);
                        if (p is { } pt) { Points.Add(pt); _pointSample.Add(i); }
                    }
                    return;
                }

                // Smith / Polar: require a Complex cube; Real yields no points.
                if (!isComplex) return;
                for (int i = 0; i < n; i++)
                {
                    var z = Transform == CubeTransform.Conj
                        ? Complex.Conjugate(_cubeComplexValues![i])
                        : _cubeComplexValues![i];
                    Points.Add(new Vector2((float)z.Real, (float)z.Imaginary));
                    _pointSample.Add(i);
                }
                return;
            }

            // Rectangular — Rect needs a scalar. A complex cube with a non-scalar transform is invalid.
            if (isComplex && (Transform == CubeTransform.None || Transform == CubeTransform.Conj))
            {
                RectValueInvalid = true;
                return;
            }

            bool isHarmonicX = _cubeXAxisName == HarmonicAxisName && _f0ByX is not null;
            double xScale = IsFreqUnit(_cubeXUnit) ? freqUnit.Scale() : 1.0;
            for (int i = 0; i < n; i++)
            {
                double x = isHarmonicX
                    ? _cubeXValues[i] * _f0ByX![Math.Min(i, _f0ByX.Length - 1)] * freqUnit.Scale()
                    : _cubeXValues[i] * xScale;
                double y;

                if (isComplex)
                {
                    var z = _cubeComplexValues![i];
                    y = Transform switch
                    {
                        CubeTransform.dB20  => DbFloor.Db20(z.Magnitude),
                        CubeTransform.dB10  => DbFloor.Db10(z.Magnitude),
                        CubeTransform.dB    => DbFloor.Db10(z.Magnitude),
                        CubeTransform.Mag   => z.Magnitude,
                        CubeTransform.Phase => z.Phase * 180.0 / Math.PI,
                        CubeTransform.Real  => z.Real,
                        CubeTransform.Imag  => z.Imaginary,
                        _                   => z.Magnitude,
                    };
                }
                else
                {
                    double v = _cubeRealValues![i];
                    // Expression-baked real value: transform is already in the expression — render as-is.
                    y = _transformBaked ? v : Transform switch
                    {
                        CubeTransform.dB20 => DbFloor.Db20(Math.Abs(v)),
                        CubeTransform.dB10 => DbFloor.Db10(Math.Abs(v)),
                        CubeTransform.dB   => DbFloor.Db10(Math.Abs(v)),
                        CubeTransform.Mag  => Math.Abs(v),
                        _                  => v,
                    };
                }

                if (!double.IsFinite(y)) continue;
                Points.Add(new Vector2((float)x, (float)y));
                _pointSample.Add(i);
            }
        }

        private void BuildMatrixPath(PlotType plotType, FreqUnit freqUnit)
        {
            Points.Clear();
            // The network path keeps the map too, so PointIsSolved can read the SNP's own mask. Its
            // "sample" is the frequency index, which is the same thing one axis further out.
            _pointSample.Clear();
            StabilityCircleCentres.Clear();
            StabilityCircleRadii.Clear();

            if (Row >= Data.Ports || Col >= Data.Ports) return;

            // Per-port (unusual) path: with Override ON, renormalize S from the per-port
            // SourceZ0PerPort to the trace's own (uniform) Z0 before extracting the element —
            // brief-dd-z0-renormalization.md §2. With Override OFF, S is displayed exactly as the
            // source holds it, each port at its own reference (brief-dd-z0-nonuniform-override).
            // Z/Y stay computed straight from the raw per-port source (reference-independent —
            // the same invariant §1 makes for the cube path, not a coincidence).
            if (SourceZ0IsUnusual && SourceZ0PerPort is { } sourceZ0)
            {
                var targetZ0Array = Z0OverrideEnabled ? RFNetwork.Z0Array(_z0, Data.Ports) : null;
                for (int fi = 0; fi < Data.FrequencyCount; fi++)
                {
                    Complex raw;
                    switch (MatrixType)
                    {
                        case MatrixType.S:
                            raw = targetZ0Array is null
                                ? Data.Matrices[fi][Row, Col]
                                : RFNetwork.SToS(Data.Matrices[fi], sourceZ0, targetZ0Array)[Row, Col];
                            break;
                        case MatrixType.Z:
                            raw = RFNetwork.SToZ(Data.Matrices[fi], sourceZ0)[Row, Col];
                            break;
                        default: // Y
                            raw = RFNetwork.SToY(Data.Matrices[fi], sourceZ0)[Row, Col];
                            break;
                    }

                    float x, y;
                    if (plotType.IsRect())
                    {
                        x = (float)(Data.Frequencies[fi] * freqUnit.Scale());
                        y = (float)(YAxis switch
                        {
                            DependentVarFormat.Mag       => raw.Magnitude,
                            DependentVarFormat.Phase     => raw.Phase * 180.0 / Math.PI,
                            DependentVarFormat.Real      => raw.Real,
                            DependentVarFormat.Imaginary => raw.Imaginary,
                            DependentVarFormat.Db        => DbFloor.Db20(raw.Magnitude),
                            _                            => raw.Magnitude
                        });
                    }
                    else
                    {
                        x = (float)raw.Real;
                        y = (float)raw.Imaginary;
                    }
                    if (!float.IsFinite(y)) continue;
                    Points.Add(new Vector2(x, y));
                    _pointSample.Add(fi);
                }
                return;
            }

            // Uniform/legacy path (unchanged).
            var z0Array = RFNetwork.Z0Array(_z0, Data.Ports);

            for (int fi = 0; fi < Data.FrequencyCount; fi++)
            {
                Complex raw;

                switch (MatrixType)
                {
                    case MatrixType.S:
                    {
                        var mat = Data.Matrices[fi];
                        if (Z0OverrideEnabled && _z0 != Data.Z0)
                            mat = RFNetwork.SToS(mat, Data.Z0, z0Array);
                        raw = mat[Row, Col];
                        break;
                    }
                    case MatrixType.Z:
                        raw = RFNetwork.SToZ(Data.Matrices[fi], Data.Z0)[Row, Col];
                        break;
                    default: // Y
                        raw = RFNetwork.SToY(Data.Matrices[fi], Data.Z0)[Row, Col];
                        break;
                }

                float x, y;

                if (plotType.IsRect())
                {
                    x = (float)(Data.Frequencies[fi] * freqUnit.Scale());
                    y = (float)(YAxis switch
                    {
                        DependentVarFormat.Mag       => raw.Magnitude,
                        DependentVarFormat.Phase     => raw.Phase * 180.0 / Math.PI,
                        DependentVarFormat.Real      => raw.Real,
                        DependentVarFormat.Imaginary => raw.Imaginary,
                        DependentVarFormat.Db        => DbFloor.Db20(raw.Magnitude),
                        _                            => raw.Magnitude
                    });
                }
                else // Smith / Polar
                {
                    x = (float)raw.Real;
                    y = (float)raw.Imaginary;
                }

                if (!float.IsFinite(y)) continue;
                Points.Add(new Vector2(x, y));
                _pointSample.Add(fi);
            }
        }

        private void BuildDerivedPath(PlotType plotType, FreqUnit freqUnit)
        {
            Points.Clear();
            _pointSample.Clear();
            StabilityCircleCentres.Clear();
            StabilityCircleRadii.Clear();
            StabilityCircleStableInside.Clear();

            int nPorts = Data.Ports;
            // Passivity is defined for any N ≥ 1; every other metric here is a 2-port formula
            // (R-stb-6). No per-N branching beyond that one distinction — a 3-, 5- or 12-port
            // travels exactly the same path as a 2-port (R-stb-3b).
            int minPorts = Derived.NeedsPortPair() ? 2 : 1;
            if (nPorts < minPorts) return;

            Complex[] z0PerPort = SourceZ0PerPortResolved(nPorts);

            if (plotType.IsRect())
            {
                // R-stb-1/R-stb-2: renormalize per-port → uniform real, then call the SAME
                // per-matrix stability functions the SNP path uses. NetworkMetrics performs no
                // mathematics of its own — it is purely the extract-and-renormalize adapter.
                double[] yData;
                try
                {
                    // Passivity has its own two scopes and is NOT a 2-port metric, so it must not
                    // be routed through TwoPortMetric (which correctly refuses it).
                    yData = DerivedScalarArray(z0PerPort);
                }
                catch (ArgumentException) { return; }   // invalid port pair → empty, never a crash

                double[] xData = Data.Frequencies.Select(f => f * freqUnit.Scale()).ToArray();
                for (int i = 0; i < xData.Length && i < yData.Length; i++)
                    if (double.IsFinite(yData[i]))
                    {
                        Points.Add(new Vector2((float)xData[i], (float)yData[i]));
                        _pointSample.Add(i);
                    }
            }
            else
            {
                // Γ-plane loci. The circle routines take an SNP, so hand them the extracted,
                // already-uniform-real 2-port rather than the raw N-port.
                if (nPorts < 2) return;
                SNP snp;
                try
                {
                    var pair = RfCore.Data.NetworkMetrics.TwoPortUniformReal(
                        Data.Matrices, z0PerPort, InputPort, OutputPort);
                    snp = new SNP(Data.Frequencies, pair, MatrixType.S, Data.Format,
                                  new Complex(z0PerPort[InputPort - 1].Real, 0));
                }
                catch (ArgumentException) { return; }

                if (Derived == DerivedParameters.LoadStabilityCircle)
                {
                    var (CL, rL) = RFNetwork.StabilityCirclesLoad(snp);
                    bool[] inside = RFNetwork.StableRegionInsideLoad(snp);
                    for (int i = 0; i < CL.Length; i++)
                    {
                        StabilityCircleCentres.Add(new Vector2((float)CL[i].Real, (float)CL[i].Imaginary));
                        StabilityCircleRadii.Add(rL[i]);
                        StabilityCircleStableInside.Add(inside[i]);
                    }
                }
                else if (Derived == DerivedParameters.SourceStabilityCircle)
                {
                    var (CS, rS) = RFNetwork.StabilityCirclesSource(snp);
                    bool[] inside = RFNetwork.StableRegionInsideSource(snp);
                    for (int i = 0; i < CS.Length; i++)
                    {
                        StabilityCircleCentres.Add(new Vector2((float)CS[i].Real, (float)CS[i].Imaginary));
                        StabilityCircleRadii.Add(rS[i]);
                        StabilityCircleStableInside.Add(inside[i]);
                    }
                }
            }
        }

        // ---- Bounding rect in world coords (used by autoscale) ----------

        public PlotRect PathBoundingRect()
        {
            // Contour traces have no Points — return the grid extent so AutoscaleCore frames it.
            if (IsContourTrace)
            {
                var grid = ContourData?.Grid;
                if (grid == null || grid.XSpace.Length == 0 || grid.YSpace.Length == 0)
                    return default;
                double minX = grid.XSpace[0],                     maxX = grid.XSpace[grid.XSpace.Length - 1];
                double minY = grid.YSpace[0],                     maxY = grid.YSpace[grid.YSpace.Length - 1];
                return new PlotRect(minX, minY, maxX - minX, maxY - minY);
            }

            if (IsFamily)
            {
                bool any = false; float minX = 0, minY = 0, maxX = 0, maxY = 0;
                foreach (var c in FamilyCurves)
                    foreach (var p in c.Points)
                    {
                        if (!float.IsFinite(p.X) || !float.IsFinite(p.Y)) continue;
                        if (!any) { minX = maxX = p.X; minY = maxY = p.Y; any = true; }
                        else { minX = Math.Min(minX, p.X); maxX = Math.Max(maxX, p.X); minY = Math.Min(minY, p.Y); maxY = Math.Max(maxY, p.Y); }
                    }
                return any ? new PlotRect(minX, minY, maxX - minX, maxY - minY) : default;
            }
            // A non-finite sample (a singular tuning step, a dB of zero) is a gap in the curve, not an extent:
            // counted, it made an autoscaled window infinite, and the .cdd dirty-check then threw on
            // serializing it — a crash mid-tuning (owner report, 2026-10-25).
            var finite = Points.Where(p => float.IsFinite(p.X) && float.IsFinite(p.Y)).ToList();
            if (finite.Count == 0) return default;
            float aX = finite.Min(p => p.X), bX = finite.Max(p => p.X);
            float aY = finite.Min(p => p.Y), bY = finite.Max(p => p.Y);
            return new PlotRect(aX, aY, bX - aX, bY - aY);
        }

        /// <summary>True when the trace has at least one point with a finite X and Y — what makes a
        /// zero-size <see cref="PathBoundingRect"/> a single point rather than an empty trace.</summary>
        public bool HasFinitePoint()
        {
            if (IsContourTrace) return false;
            if (IsFamily)
                return FamilyCurves.Any(c => c.Points.Any(p => float.IsFinite(p.X) && float.IsFinite(p.Y)));
            return Points.Any(p => float.IsFinite(p.X) && float.IsFinite(p.Y));
        }

        // ---- Positive-X extent, for a logarithmic X axis ------------------

        /// <summary>
        /// The smallest STRICTLY POSITIVE world X this trace draws at, the largest, and how many of
        /// its points a base-10 log axis cannot place at all (X ≤ 0 or non-finite).
        ///
        /// <para><b><see cref="PathBoundingRect"/> cannot be used for a log autoscale and the reason
        /// is not an edge case.</b> A DC point is a legal circuitRF frequency and
        /// <c>PlanarSolve</c>'s LF1 splices 0 Hz back on FIRST, because that is where a Touchstone
        /// wants it — so the bounding box of a perfectly ordinary extraction starts at exactly zero,
        /// and framing the axis on it asks for log10(0).</para>
        ///
        /// <para>Hidden is a COUNT rather than a flag because the number is reported to the reader
        /// (<see cref="Plot.LogXHiddenPointNote"/>); a point that vanishes without a sentence is the
        /// defect the whole log-axis feature exists to stop.</para>
        /// </summary>
        public (double MinPositive, double Max, int Hidden) PositiveXExtent()
        {
            double lo = double.PositiveInfinity, hi = double.NegativeInfinity;
            int hidden = 0;

            void Take(double x)
            {
                if (x > 0 && double.IsFinite(x)) { if (x < lo) lo = x; if (x > hi) hi = x; }
                else hidden++;
            }

            if (IsContourTrace)
            {
                var grid = ContourData?.Grid;
                if (grid != null) foreach (double x in grid.XSpace) Take(x);
            }
            else if (IsFamily)
            {
                foreach (var c in FamilyCurves) foreach (var pt in c.Points) Take(pt.X);
            }
            else
            {
                foreach (var pt in Points) Take(pt.X);
            }

            return (lo, hi, hidden);
        }

        // ---- Data retrieval ---------------------------------------------

        // Memoizes the full-sweep derived-metric array so a per-cell Table read (DataPointScalar
        // called once per row by TableRenderer.FormatTraceCell) does not recompute the whole sweep
        // per cell. Same authority as BuildDerivedPath — NetworkMetrics — just indexed at fi instead
        // of iterated into Points.
        private double[]? _derivedMetricCache;
        private DerivedParameters _derivedMetricCacheDerived;
        private int _derivedMetricCacheInPort;
        private int _derivedMetricCacheOutPort;
        private bool _derivedMetricCachePassivityScope;
        private bool _derivedMetricCacheMaxGainLog;
        private RfCore.Data.PassiveExtraction _derivedMetricCacheExtraction;
        private Mat<Complex>[]? _derivedMetricCacheMats;

        /// <summary>
        /// The derived scalar versus frequency, whatever kind of derived it is — the ONE place the
        /// three routes (whole-network passivity, the per-matrix 2-port metrics, and the sweep
        /// derivative that is group delay) are chosen between, so the plotted path and the
        /// Table/marker path cannot pick differently.
        /// </summary>
        /// <remarks>
        /// Group delay is returned in NANOSECONDS while <c>NetworkMetrics.GroupDelay</c> returns
        /// seconds. The conversion belongs here rather than in RfCore: SI seconds is the right thing
        /// for a library to hand back, and a rectangular axis running from 0 to 3e-9 is not something
        /// to make a user read. The unit is stated in the trace's own label ("Group Delay (ns)"), so
        /// nothing has to infer it.
        /// </remarks>
        private double[] DerivedScalarArray(Complex[] z0PerPort)
        {
            if (Derived == DerivedParameters.Passivity)
                return PassivityWholeNetwork
                    ? RfCore.Data.NetworkMetrics.PassivityFull(Data.Matrices, z0PerPort)
                    : RfCore.Data.NetworkMetrics.PassivityPair(
                          Data.Matrices, z0PerPort, InputPort, OutputPort);

            if (Derived == DerivedParameters.GroupDelay)
            {
                var tau = RfCore.Data.NetworkMetrics.GroupDelay(
                    Data.Matrices, z0PerPort, Data.Frequencies, InputPort, OutputPort);
                for (int i = 0; i < tau.Length; i++) tau[i] *= 1e9;
                return tau;
            }

            // The passive readouts are left in base SI — ohms, farads, henries — where group delay
            // above is scaled to nanoseconds. The difference is not an inconsistency: every delay
            // anyone reads is in nanoseconds, whereas the capacitors in one plot can run from
            // picofarads to millifarads, so there is no scale to pick that would not be wrong for
            // half the traces. The unit is in the trace's own label.
            if (Derived.IsPassiveMetric())
                return RfCore.Data.PassiveMetrics.Evaluate(
                    Data.Matrices, z0PerPort, Data.Frequencies,
                    EffectivePassiveExtraction, Derived.ToPassiveMetric(), InputPort, OutputPort);

            // Max Gain is the one metric with two display forms. Both come from RFNetwork, chosen
            // here rather than by the UI taking 10^(dB/10) of the other, so there is still exactly
            // one implementation of MAG/MSG (R-stb-1).
            var metric = Derived == DerivedParameters.MaxGain && !MaxGainIsLog
                ? RfCore.Data.NetworkMetric.MaxGainLinear
                : Derived.ToNetworkMetric();

            return RfCore.Data.NetworkMetrics.TwoPortMetric(
                Data.Matrices, z0PerPort, metric, InputPort, OutputPort);
        }

        private double[] GetDerivedMetricArray()
        {
            if (_derivedMetricCache != null
                && _derivedMetricCacheDerived == Derived
                && _derivedMetricCacheInPort == InputPort
                && _derivedMetricCacheOutPort == OutputPort
                && _derivedMetricCachePassivityScope == PassivityWholeNetwork
                && _derivedMetricCacheMaxGainLog == MaxGainIsLog
                && _derivedMetricCacheExtraction == EffectivePassiveExtraction
                && ReferenceEquals(_derivedMetricCacheMats, Data.Matrices))
            {
                return _derivedMetricCache;
            }

            int nPorts = Data.Ports;
            Complex[] z0PerPort = SourceZ0PerPortResolved(nPorts);

            double[] values = DerivedScalarArray(z0PerPort);

            _derivedMetricCache = values;
            _derivedMetricCacheDerived = Derived;
            _derivedMetricCacheInPort = InputPort;
            _derivedMetricCacheOutPort = OutputPort;
            _derivedMetricCachePassivityScope = PassivityWholeNetwork;
            _derivedMetricCacheMaxGainLog = MaxGainIsLog;
            _derivedMetricCacheExtraction = EffectivePassiveExtraction;
            _derivedMetricCacheMats = Data.Matrices;
            return values;
        }

        public Complex DataPoint(double freq, Complex? z0Override = null)
        {
            if (IsCubeBound) return new Complex(double.NaN, double.NaN);
            int fi = Array.FindIndex(Data.Frequencies, f => f == freq);
            if (fi < 0) return new Complex(double.NaN, double.NaN);

            if (IsDerived)
            {
                double[] metricValues;
                try
                {
                    metricValues = GetDerivedMetricArray();
                }
                catch (ArgumentException)
                {
                    return new Complex(double.NaN, double.NaN);   // bad port pair → NaN, never a crash
                }
                double v = fi < metricValues.Length ? metricValues[fi] : double.NaN;
                return new Complex(v, 0);
            }

            // Per-port (unusual) path: renormalize S to the trace's (or override's) Z0 before
            // extracting — §2, and only when Override is on. Z/Y are reference-independent, unchanged.
            if (SourceZ0IsUnusual && SourceZ0PerPort is { } sourceZ0)
            {
                var mat = Data.Matrices[fi];
                if (MatrixType == MatrixType.Z)
                    mat = RFNetwork.SToZ(mat, sourceZ0);
                else if (MatrixType == MatrixType.Y)
                    mat = RFNetwork.SToY(mat, sourceZ0);
                else if (Z0OverrideEnabled || z0Override is not null)
                    mat = RFNetwork.SToS(mat, sourceZ0, RFNetwork.Z0Array(z0Override ?? _z0, Data.Ports));
                return mat[Row, Col];
            }

            // Uniform/legacy path (unchanged).
            var z0  = z0Override ?? _z0;
            var matU = Data.Matrices[fi];

            if (MatrixType == MatrixType.S && (Z0OverrideEnabled || z0Override is not null) && z0 != Data.Z0)
                matU = RFNetwork.SToS(matU, Data.Z0, z0);
            else if (MatrixType == MatrixType.Z)
                matU = RFNetwork.SToZ(Data.Matrices[fi], Data.Z0);
            else if (MatrixType == MatrixType.Y)
                matU = RFNetwork.SToY(Data.Matrices[fi], Data.Z0);

            return matU[Row, Col];
        }

        public double DataPointScalar(double freq, Complex? z0Override = null)
        {
            var d = DataPoint(freq, z0Override);
            // A derived metric's DataPoint is already the final displayed number (matching
            // BuildDerivedPath, which plots the NetworkMetrics value with no further transform) —
            // e.g. MaxGain is already dB from RFNetwork.MaxGain. Re-running it through the YAxis
            // switch below would double-apply Db for MaxGain (whose YAxis defaults to Db).
            if (IsDerived) return d.Real;
            return YAxis switch
            {
                DependentVarFormat.Db        => DbFloor.Db20(d.Magnitude),
                DependentVarFormat.Imaginary => d.Imaginary,
                DependentVarFormat.Mag       => d.Magnitude,
                DependentVarFormat.Phase     => d.Phase * 180.0 / Math.PI,
                DependentVarFormat.Real      => d.Real,
                _                           => double.NaN
            };
        }

        // ---- Nearest-point search ----------------------------------------

        /// <param name="logX">
        /// True when the plot's X axis maps logarithmically. It changes the X-ONLY metric below from
        /// <c>|Δx|</c> to <c>|Δlog₁₀x|</c>, which is what "nearest" means on screen — and it is not a
        /// refinement: on a decade axis the world-space test picks the wrong sample over most of the
        /// span. Clicking at 400 MHz between marks at 100 MHz and 1 GHz is 0.60 decades from the
        /// first and 0.40 from the second, so the pointer is plainly nearer 1 GHz, while the
        /// differences are 300 and 600 MHz and choose 100 MHz. The 2-D complex-plane metric is
        /// untouched: Smith and Polar never carry a log axis.
        /// </param>
        /// <param name="tf">The plot's transforms, so a point cloud's nearest point is the one nearest ON SCREEN: its X
        /// and Y are different quantities, and a distance in their own units is not one anybody sees. Without it the
        /// distance is taken in world units.</param>
        public (int FreqIndex, double Distance, Vector2 NearestPoint)?
            FindNearestTraceData(Vector2 queryPt, bool logX = false, TransformSet? tf = null)
        {
            // The X metric, once, so the three loops below cannot disagree about it. A point a log
            // axis cannot place is not a candidate — it is not on the picture to be clicked near.
            double qlx = logX ? Math.Log10(Math.Abs(queryPt.X)) : 0;
            double XDist(float x)
            {
                if (!logX) return Math.Abs(queryPt.X - x);
                if (!(x > 0) || !double.IsFinite(qlx)) return double.PositiveInfinity;
                return Math.Abs(qlx - Math.Log10(x));
            }

            // Family cube trace: geometry is in FamilyCurves[].Points, not Points.
            // Search across all curves; FreqIndex returns the X-array index of the hit.
            if (IsFamily)
            {
                double bestF = double.PositiveInfinity;
                int    bestI = -1;
                Vector2 bestP = default;
                bool complexPlane = YAxis == DependentVarFormat.Complex;
                for (int c = 0; c < FamilyCurves.Count; c++)
                {
                    var cps = FamilyCurves[c].Points;
                    for (int i = 0; i < cps.Count; i++)
                    {
                        double d = complexPlane ? Dist(queryPt, cps[i]) : XDist(cps[i].X);
                        if (d < bestF) { bestF = d; bestI = i; bestP = cps[i]; }
                    }
                }
                return bestI < 0 ? null : (bestI, bestF, bestP);
            }

            if (IsStabilityCircle)
            {
                double  best    = double.PositiveInfinity;
                int     bestIdx = -1;
                Vector2 bestPt  = default;

                for (int i = 0; i < StabilityCircleCentres.Count; i++)
                {
                    float rPx = Math.Abs((float)StabilityCircleRadii[i]);
                    float dx  = queryPt.X - StabilityCircleCentres[i].X;
                    float dy  = queryPt.Y - StabilityCircleCentres[i].Y;
                    float dc  = MathF.Sqrt(dx * dx + dy * dy);
                    if (dc < 1e-6f) continue;

                    var   nearPt = new Vector2(StabilityCircleCentres[i].X + dx / dc * rPx,
                                               StabilityCircleCentres[i].Y + dy / dc * rPx);
                    double dist = Dist(queryPt, nearPt);
                    if (dist < best)
                    {
                        best    = dist;
                        bestIdx = i;
                        bestPt  = nearPt;
                    }
                }
                return bestIdx < 0 ? null : (bestIdx, best, bestPt);
            }
            else
            {
                if (Points.Count == 0) return null;
                double best    = double.PositiveInfinity;
                int    bestIdx = -1;

                if (IsPointCloud && !IsFamily)
                {
                    bestIdx = NearestPoint2D(Points, queryPt, tf, out best);
                }
                else if (YAxisIsComplexValue)
                {
                    for (int i = 0; i < Points.Count; i++)
                    {
                        double d = Dist(queryPt, Points[i]);
                        if (d < best) { best = d; bestIdx = i; }
                    }
                }
                else
                {
                    for (int i = 0; i < Points.Count; i++)
                    {
                        double d = XDist(Points[i].X);
                        if (d < best) { best = d; bestIdx = i; }
                    }
                }
                if (bestIdx < 0) return null;     // every point unplottable on this axis
                return (bestIdx, best, Points[bestIdx]);
            }
        }

        // ---- Stability-circle: nearest perimeter point ------------------

        public Vector2? FindNearestPointOnStabilityCircle(Vector2 queryWorld, int freqIndex)
        {
            if (!IsStabilityCircle || freqIndex < 0 || freqIndex >= StabilityCircleCentres.Count)
                return null;
            var   C  = StabilityCircleCentres[freqIndex];
            float r  = MathF.Abs((float)StabilityCircleRadii[freqIndex]);
            float dx = queryWorld.X - C.X;
            float dy = queryWorld.Y - C.Y;
            float dc = MathF.Sqrt(dx * dx + dy * dy);
            // Query exactly at the centre — every perimeter point is equidistant, so "nearest" is
            // undefined. Pick the +real one rather than returning null and leaving the marker
            // wherever it happened to be (which, at the centre, is off the locus entirely).
            if (dc < 1e-9f) return new Vector2(C.X + r, C.Y);
            return new Vector2(C.X + dx / dc * r, C.Y + dy / dc * r);
        }

        /// <summary>Index of the frequency sample NEAREST <paramref name="freq"/>; −1 when the trace
        /// has no frequencies. Never an exact-equality match — a frequency that arrives from another
        /// trace mode (or from a cube axis) is not guaranteed to be bit-identical to a sample.</summary>
        private int NearestFrequencyIndex(double freq)
        {
            var f = Data.Frequencies;
            if (f is not { Length: > 0 }) return -1;
            int best = -1;
            double bestD = double.PositiveInfinity;
            for (int i = 0; i < f.Length; i++)
            {
                if (!double.IsFinite(f[i])) continue;
                double d = Math.Abs(f[i] - freq);
                if (d < bestD) { bestD = d; best = i; }
            }
            return best;
        }

        /// <summary>
        /// Writes every marker's frequency into <see cref="Marker.Freq"/>, resolved from whatever
        /// representation the trace currently uses — so the value survives a change of trace mode.
        /// <para>A CUBE-bound marker carries its frequency <b>implicitly, in its position</b>:
        /// <c>PlotControl.SnapMarkerToTrace</c> deliberately does not assign <c>Freq</c> for a cube
        /// trace (<c>CubeMarkerIndex</c> re-derives the sample from the position on every read), and
        /// markers are constructed with <c>freq: 0.0</c>. So a marker that has only ever lived on a
        /// cube trace has <c>Freq == 0</c> — invisible there, but it becomes the displayed frequency
        /// the moment the trace turns into a network/derived one, which is the "marker jumps to
        /// 0 Hz and reads NaN" report.</para>
        /// <para>Call this BEFORE clearing the cube binding — it reads the cube X values, which
        /// <see cref="SetCubeData"/> will replace.</para>
        /// </summary>
        public void CaptureMarkerFrequencies()
        {
            if (!IsCubeBound || Markers.Count == 0) return;
            if (_cubeXValues is not { Length: > 0 } xs) return;
            // Only a frequency X axis can answer this; a Pin/harmonic sweep has no frequency to
            // carry over, and inventing one from a sweep index would be worse than leaving it.
            if (!string.Equals(_cubeXAxisName, "freq", StringComparison.OrdinalIgnoreCase)) return;

            foreach (var m in Markers)
            {
                int idx = CubeMarkerSample(m).Sample;
                if (idx >= 0 && idx < xs.Length) m.Freq = xs[idx];
            }
        }

        // ---- Safe bulk data assignment ----------------------------------

        public void SetData(SNP data, int row, int col, DerivedParameters derived,
                            PlotType plotType, FreqUnit freqUnit)
        {
            if (row >= data.Ports || col >= data.Ports) return;
            _row     = 0; _col = 0;
            _data    = data;
            _row     = row; _col = col;
            _derived = data.Ports != 2 ? DerivedParameters.None : derived;
            BuildPath(plotType, freqUnit);
        }

        // ---- Copy data as text ------------------------------------------

        public string CopyDataString(FreqUnit freqUnit, double[]? freq = null, string fmt = "G12")
        {
            var allFreq = freq ?? Data.Frequencies;
            var sb = new StringBuilder();
            sb.AppendLine($"freq ({freqUnit})\t{Description}");
            foreach (var f in allFreq)
            {
                sb.Append((f * freqUnit.Scale()).ToString(fmt));
                sb.Append('\t');
                sb.AppendLine(DataPoint(f).ToString());
            }
            return sb.ToString();
        }

        // ---- Marker-data methods ----------------------------------------

        public Vector2 GetMarkerDataLocation(Marker m)
        {
            // A FREELY-PLACED MARKER IS WHERE IT WAS PUT. It is stored on this trace but is not a
            // reading of it (Marker.FreePosition), so every resolution below — nearest frequency,
            // stem, cube index, stability perimeter — would be answering a question nobody asked.
            if (m.FreePosition)    return m.PositionStatic;
            if (IsContourTrace)    return m.PositionStatic;   // contour markers positioned by world Γ/Z
            if (IsHarmonicStem)    return StemPointFor(m);
            if (IsCubeXMarker)     return CubeMarkerPointFor(m);
            if (IsCubeBound)       return Vector2.Zero;
            if (IsStabilityCircle) return m.PositionStatic;
            // NEAREST, not "the first sample at or above freq − 1e-6".
            //
            // That tolerance was ABSOLUTE — a relative 5e-13 at 2 MHz and roughly two ULPs at 2 GHz
            // — so a frequency that had been round-tripped through a file, typed, or unit-converted
            // missed its own point and SILENTLY snapped to the next one. Measured: a marker asked
            // for 2138469.2 Hz against a stored 2138469.1999823763 Hz — the same number to ten
            // significant figures, and the number the run's own `.s2p` wrote — landed on 4.573 MHz,
            // on top of another marker, with nothing reported anywhere. In-app placement was safe
            // only because AddMarkerAtFreqIndex copies Data.Frequencies[fi] verbatim; a marker
            // editor and a re-imported Touchstone are exactly the two paths that do not.
            //
            // NearestFrequencyIndex already existed for this and needs no tolerance at all.
            int fi = NearestFrequencyIndex(m.Freq);
            if (fi < 0) fi = Data.Frequencies.Length - 1;
            if (fi >= 0 && fi < Points.Count) return Points[fi];
            return Vector2.Zero;
        }

        // ---- Generic cube-bound marker (non-harmonic X axis: Pin sweep etc.) ----
        //
        //  Covers a cube-bound Rect trace whose X axis is a swept variable (NOT the
        //  harmonic stem axis) — both single-curve (Polyline) and family (Spectrum).
        //  The marker stores the snapped display-X in PositionStatic.X and, for a
        //  family, the bound curve index in PositionStatic.Y (rounded). Lookups compare
        //  against Points.X / FamilyCurves[c].Points.X (display units), matching the stem
        //  convention so there is no Hz-vs-display unit mismatch.

        /// <summary>True for a cube-bound trace whose X axis is a generic swept variable
        /// (not the harmonic stem axis, not a contour). Single-curve or family.</summary>
        public bool IsCubeXMarker => IsCubeBound && !IsContourTrace && !IsHarmonicStem;

        /// <summary>True when the last <see cref="BuildPath"/> was on a Smith or Polar (complex 2-D) plot.
        /// Drives 2-D Euclidean snapping and resolution for single-curve cube markers.</summary>
        public bool IsComplexPlanePlot => _lastPlotType is PlotType.Smith or PlotType.Polar;

        /// <summary>The Points list backing a generic cube marker — the bound family curve
        /// when IsFamily, else the trace's own Points. Empty list when unavailable.</summary>
        private IReadOnlyList<Vector2> CubeMarkerPoints(Marker m)
        {
            if (IsFamily)
            {
                int c = CubeMarkerCurveIndex(m);
                if (c >= 0 && c < FamilyCurves.Count) return FamilyCurves[c].Points;
                return Array.Empty<Vector2>();
            }
            return Points;
        }

        /// <summary>Bound family-curve index stored in PositionStatic.Y (clamped to range).
        /// Returns 0 for a non-family trace.</summary>
        public int CubeMarkerCurveIndex(Marker m)
        {
            if (!IsFamily || FamilyCurves.Count == 0) return 0;
            int c = (int)MathF.Round(m.PositionStatic.Y);
            return Math.Clamp(c, 0, FamilyCurves.Count - 1);
        }

        /// <summary>Index into the bound curve's Points nearest to the stored marker position.
        /// On Rect (and families), matches by X-only. On Smith/Polar single-curve, matches by
        /// 2-D Euclidean distance to the stored (Re, Im) world point in PositionStatic.</summary>
        private int CubeMarkerIndex(Marker m)
        {
            var pts = CubeMarkerPoints(m);
            int idx = 0; float bestD = float.PositiveInfinity;
            if (MarkersResolve2D)
            {
                var target = new Vector2(m.PositionStatic.X, m.PositionStatic.Y);
                for (int i = 0; i < pts.Count; i++)
                {
                    float d = (float)Dist(target, pts[i]);
                    if (d < bestD) { bestD = d; idx = i; }
                }
            }
            else
            {
                for (int i = 0; i < pts.Count; i++)
                {
                    float d = Math.Abs(pts[i].X - m.PositionStatic.X);
                    if (d < bestD) { bestD = d; idx = i; }
                }
            }
            return idx;
        }

        /// <summary>
        /// The cube SAMPLE a marker sits on, and which half of a whole-plane cut it is on — the
        /// number every readout needs, as opposed to <see cref="CubeMarkerIndex"/>'s position in
        /// <see cref="Points"/>, which is not the same thing (see <see cref="_pointSample"/>).
        /// Falls back to the raw point index when no map was built, which is every non-cube path
        /// and every trace whose geometry predates one.
        /// </summary>
        /// <summary>The sample (a frequency index on a network trace) that <see cref="Points"/>[<paramref name="point"/>]
        /// was drawn from: points skip samples that cannot be drawn, so the two indices part company after the first
        /// one skipped. The point index itself when no map was built.</summary>
        public int SampleOfPoint(int point)
        {
            if (IsFamily || _pointSample.Count != Points.Count || point < 0 || point >= _pointSample.Count) return point;
            int s = _pointSample[point];
            return s < 0 ? ~s : s;
        }

        private (int Sample, bool Back) CubeMarkerSample(Marker m)
        {
            int p = CubeMarkerIndex(m);
            if (IsFamily || _pointSample.Count != Points.Count || p < 0 || p >= _pointSample.Count)
                return (p, false);
            int s = _pointSample[p];
            return s < 0 ? (~s, true) : (s, false);
        }

        private Vector2 CubeMarkerPointFor(Marker m)
        {
            var pts = CubeMarkerPoints(m);
            if (pts.Count == 0) return Vector2.Zero;
            return pts[CubeMarkerIndex(m)];
        }

        /// <summary>
        /// The cube X sample a marker on this single-curve cube trace sits on, or null for any other trace — what a
        /// plugin's bound marker reports when it is dropped (brief-plg-3): the sample's own raw X, never one rebuilt
        /// from a scaled position, so a frequency comes back exactly as the axis holds it.
        /// </summary>
        public int? CubeMarkerSampleIndex(Marker m)
            => IsCubeBound && !IsFamily && _cubeXValues is { Length: > 0 } && Points.Count > 0 ? CubeMarkerSample(m).Sample : null;

        /// <summary>
        /// The sample a marker SITS ON — its X sample and, on a family, its curve — or null when it is not a reading of
        /// this trace at all (a free marker, a contour marker), or the trace has nothing drawn (brief-ddl-1 R-ddl1-3).
        /// </summary>
        /// <remarks>
        /// <b>The sample, never a value compared with <c>==</c></b>: a network trace's marker carries its frequency in
        /// <see cref="Marker.Freq"/> and is matched with <see cref="NearestFrequencyIndex"/>; a cube marker carries it
        /// in its POSITION, so the sample is <see cref="CubeMarkerSample"/>'s, which every readout already uses; a
        /// Table marker's X is its row's, in <see cref="Marker.Freq"/>; a family's curve is the index in
        /// <c>PositionStatic.Y</c>. X is an index into <see cref="CubeXValues"/> (or the network's frequencies) —
        /// a position in the drawn axis, which a narrowed X range offsets from the cube's own.
        /// </remarks>
        public (int X, int Curve)? MarkerSampleOf(Marker m)
        {
            if (m.FreePosition || IsContourTrace) return null;
            if (!IsCubeBound)
            {
                if (Data?.Frequencies is not { Length: > 0 }) return null;
                int fi = NearestFrequencyIndex(m.Freq);
                return fi < 0 ? null : (fi, -1);
            }
            if (_cubeXValues is not { Length: > 0 }) return null;
            if (_lastPlotType == PlotType.Table) return (NearestCubeXIndex(m.Freq), IsFamily ? CubeMarkerCurveIndex(m) : -1);
            if (IsFamily)
            {
                if (FamilyCurves.Count == 0) return null;
                return (CubeMarkerIndex(m), CubeMarkerCurveIndex(m));
            }
            if (Points.Count == 0) return null;
            return (CubeMarkerSample(m).Sample, -1);
        }

        /// <summary>
        /// Puts a marker on sample <paramref name="sample"/> of this trace's X axis — on its current curve when the
        /// trace is a family. The inverse of <see cref="MarkerSampleOf"/>, which reads the same sample back. False
        /// when the sample is not on the trace. What <c>render --marker m1=#17</c> moves a marker with (R-ddl1-10).
        /// </summary>
        public bool PlaceMarkerAtSample(Marker m, int sample)
        {
            if (m.FreePosition || IsContourTrace || sample < 0) return false;
            if (!IsCubeBound)
            {
                if (Data?.Frequencies is not { } f || sample >= f.Length) return false;
                m.Freq = f[sample];
                if (IsStabilityCircle) SnapMarkerToStabilityCircle(m, sample);
                return true;
            }
            if (_cubeXValues is not { } xs || sample >= xs.Length) return false;
            if (_lastPlotType == PlotType.Table) { m.Freq = xs[sample]; return true; }
            if (IsFamily)
            {
                int c = CubeMarkerCurveIndex(m);
                if (c >= FamilyCurves.Count || sample >= FamilyCurves[c].Points.Count) return false;
                m.PositionStatic = new Vector2(FamilyCurves[c].Points[sample].X, c);
                return true;
            }
            if (CubeSamplePosition(sample) is not { } at) return false;
            m.PositionStatic = at;
            return true;
        }

        /// <summary>The sample of this trace's X axis nearest to <paramref name="x"/>, in the axis's own unit (Hz for a
        /// frequency), or −1 when the trace draws nothing. What <c>render --marker m1=2.4GHz</c> asks.</summary>
        public int NearestSampleTo(double x)
        {
            if (!IsCubeBound) return Data?.Frequencies is { Length: > 0 } ? NearestFrequencyIndex(x) : -1;
            if (_cubeXValues is not { Length: > 0 } xs) return -1;
            int idx = 0; double best = double.PositiveInfinity;
            for (int i = 0; i < xs.Length; i++)
            {
                double d = Math.Abs(xs[i] - x);
                if (d < best) { best = d; idx = i; }
            }
            return idx;
        }

        // ---- Links (brief-ddl-1) --------------------------------------------

        /// <summary>
        /// What the link resolution has to say about this trace's linked pins — where a source is gone, a value off
        /// the end of an axis, a source that gives nothing this axis can use, a cycle. Null when there is nothing to
        /// say. Set by <c>LinkResolve</c> and by nothing else; never saved.
        /// </summary>
        public string? LinkNote { get; set; }

        /// <summary>True when at least one linked pin is drawn at its stored index because its source is gone or is
        /// part of a cycle (R-ddl1-7, R-ddl1-8). Set with <see cref="LinkNote"/>.</summary>
        public bool LinkFrozen { get; set; }

        /// <summary>The links of this trace that are frozen, by the key a slice entry names them with (its <c>Link</c> id,
        /// or its name when unbound) — what the label strikes through (brief-ddl-2 R-ddl2-5). Set by <c>LinkResolve</c>.</summary>
        public HashSet<string> FrozenLinks { get; } = new(StringComparer.Ordinal);

        /// <summary>
        /// The curve drawn is a MODEL, synthesised from a loadpull surface at a load between the measured ones
        /// (brief-ddl-3 R-ddl3-4), not a measurement. It draws dashed and its label says "interpolated".
        /// Set by the link resolution; never saved.
        /// </summary>
        public bool IsSynthesized { get; set; }

        /// <summary>What the label says about a synthesised curve: "interpolated, Γ 0.42∠151°". Null otherwise.</summary>
        public string? SynthesisLabel { get; set; }

        /// <summary>
        /// The cube axis a synthesised drive-up stands in for — the trace's own drive axis (<c>pinStep</c>) — when its X
        /// is the loadpull's sweep key, so a plot holding it beside a measured read of the same loadpull compares like
        /// with like rather than flagging "dimension mismatch". Null otherwise; reset with <see cref="IsSynthesized"/>.
        /// </summary>
        public string? SynthesisXAxisOf { get; set; }

        /// <summary>The X axis a plot compares across its traces: the axis a synthesised curve stands for, else the
        /// cube's own.</summary>
        public string? ComparableXAxisName => SynthesisXAxisOf ?? CubeXAxisName;

        /// <summary>
        /// Run after every resolution of this trace, so a curve the link resolution replaced — a synthesised drive-up —
        /// survives any other re-resolve (a card edit, a re-run) exactly as the link made it. Installed and cleared by
        /// <c>LinkResolve</c>; null on every trace that does not follow a position.
        /// </summary>
        public Action<Trace, PlotType, FreqUnit>? AfterResolve { get; set; }

        /// <summary>Whether this trace draws a loadpull's own loads — its <c>GammaLoad</c> cube — whose markers can be
        /// snapped to a measured load or placed anywhere (brief-ddl-3 R-ddl3-1).</summary>
        public bool IsLoadpullLoadTrace
            => IsCubeBound && CubeName is { } cn && (cn == "GammaLoad" || cn.EndsWith(".GammaLoad", StringComparison.Ordinal));

        /// <summary>The drawn sample nearest <paramref name="world"/>, or null when nothing is drawn — where a
        /// Shift-drag puts a free marker on a loadpull's grid.</summary>
        public Vector2? NearestDrawnPoint(Vector2 world)
        {
            if (Points.Count == 0) return null;
            int best = 0; float bestD = float.PositiveInfinity;
            for (int i = 0; i < Points.Count; i++)
            {
                float d = Vector2.DistanceSquared(Points[i], world);
                if (d < bestD) { bestD = d; best = i; }
            }
            return Points[best];
        }

        /// <summary>The line type a curve is DRAWN with: a synthesised curve draws dashed whatever its solid line
        /// type says, so a model never reads as a measurement (R-ddl3-4).</summary>
        public LineType DrawnLineType
            => IsSynthesized && Properties.LineType == LineType.Solid ? LineType.Dashed : Properties.LineType;

        /// <summary>
        /// A linked spec that was REFUSED when it was committed — an unknown or ambiguous name, a cycle. While set,
        /// the trace resolves to this error rather than to a picture; the next commit clears it. Never saved.
        /// </summary>
        public string? LinkError { get; set; }

        /// <summary>
        /// How an <c>@name</c> operand of this trace's multi-cube EXPRESSION is resolved to an index on a given axis —
        /// installed by <c>LinkResolve</c> and read only through <c>LinkScope</c> while this trace is resolved.
        /// Null outside a display, where an expression operand has nothing to follow.
        /// </summary>
        public Func<string, RfCore.Data.Axis, LinkMatchResult>? ExpressionLinks { get; set; }

        /// <summary>
        /// How an <c>@name</c> SCALAR operand of this trace's expression — one outside any slice, as in
        /// <c>Pout - @slider1</c> — is read (brief-ddl-6 R-ddl6-4): the source's value in base SI. Installed by
        /// <c>LinkResolve</c> beside <see cref="ExpressionLinks"/>; null outside a display.
        /// </summary>
        public Func<string, LinkOperandValue>? ExpressionValues { get; set; }

        /// <summary>
        /// The source whose value shows or hides this trace (brief-ddl-6 R-ddl6-5): a control's id (or, in a hand-written
        /// file, its name). Shown while that value is non-zero — or while it is zero, <see cref="ShownByInverted"/>. Null
        /// is always shown.
        /// </summary>
        public string? ShownBy { get; set; }

        /// <summary>Shown while the <see cref="ShownBy"/> value is zero.</summary>
        public bool ShownByInverted { get; set; }

        /// <summary>The <see cref="ShownBy"/> source's name as last resolved, for the card and the legend.</summary>
        public string? ShownByName { get; set; }

        /// <summary>
        /// Hidden by its <see cref="ShownBy"/> source as last resolved. A hidden trace still resolves, so showing it again
        /// is instant; it is not drawn, and the legend lists it as hidden. Never saved.
        /// </summary>
        public bool HiddenByControl { get; set; }

        /// <summary>A temporary trace-isolation overlay, not saved and independent of control links.</summary>
        public bool HiddenByMarkerTable { get; set; }

        public bool IsHidden => HiddenByControl || HiddenByMarkerTable;

        /// <summary>Where a marker sits to read cube sample <paramref name="sample"/> of this single-curve cube trace —
        /// its world point, on a Rect or a Smith plot alike — or null when the sample is not drawn.</summary>
        public Vector2? CubeSamplePosition(int sample)
        {
            if (!IsCubeBound || IsFamily || sample < 0) return null;
            if (_pointSample.Count == Points.Count)
            {
                for (int p = 0; p < _pointSample.Count; p++) if (_pointSample[p] == sample) return Points[p];
                return null;
            }
            return sample < Points.Count ? Points[sample] : null;
        }

        /// <summary>Index of the cube X sample nearest to <paramref name="x"/> (a raw cube X value).
        /// Used for Table markers, whose position is the row's X value (Marker.Freq), not a pixel/Points
        /// coordinate. Returns 0 when there are no X values.</summary>
        private int NearestCubeXIndex(double x)
        {
            if (_cubeXValues is null || _cubeXValues.Length == 0) return 0;
            int idx = 0; double best = double.PositiveInfinity;
            for (int i = 0; i < _cubeXValues.Length; i++)
            {
                double d = Math.Abs(_cubeXValues[i] - x);
                if (d < best) { best = d; idx = i; }
            }
            return idx;
        }

        /// <summary>Snaps a world point to the nearest sample of a generic cube trace and returns
        /// the values to store on the marker: snapped display position, the X to keep in
        /// PositionStatic.X, and the bound family-curve index (0 when not a family).
        /// For a family, the nearest sample is searched across ALL curves so the marker binds to
        /// whichever curve the cursor is closest to. Returns null when no geometry is available.</summary>
        public (Vector2 Pos, float CubeX, int CurveIndex)? SnapToCubeMarker(Vector2 worldPt, TransformSet? tf = null)
        {
            if (!IsCubeXMarker) return null;

            if (IsFamily)
            {
                int    bestC = -1, bestI = -1;
                double bestD = double.PositiveInfinity;
                for (int c = 0; c < FamilyCurves.Count; c++)
                {
                    var cps = FamilyCurves[c].Points;
                    for (int i = 0; i < cps.Count; i++)
                    {
                        double d = Dist(worldPt, cps[i]);
                        if (d < bestD) { bestD = d; bestC = c; bestI = i; }
                    }
                }
                if (bestC < 0) return null;
                var p = FamilyCurves[bestC].Points[bestI];
                return (p, p.X, bestC);
            }

            if (Points.Count == 0) return null;
            int best = 0; float bd = float.PositiveInfinity;
            if (IsPointCloud)
            {
                best = Math.Max(0, NearestPoint2D(Points, worldPt, tf, out _));
            }
            else if (IsComplexPlanePlot)
            {
                for (int i = 0; i < Points.Count; i++)
                {
                    float d = (float)Dist(worldPt, Points[i]);
                    if (d < bd) { bd = d; best = i; }
                }
            }
            else
            {
                for (int i = 0; i < Points.Count; i++)
                {
                    float d = Math.Abs(Points[i].X - worldPt.X);
                    if (d < bd) { bd = d; best = i; }
                }
            }
            return (Points[best], Points[best].X, 0);
        }

        /// <summary>InfoBox lines for a generic cube-bound marker (X = swept variable).
        /// Row 1: marker name. For a family, the iterated-axis identity rows: when that axis is
        /// frequency-like (e.g. the HB "harmonic" axis, whose values are physical frequencies) it is
        /// shown as a unit-scaled "freq=…" row plus an integer "harmonic=…" row (consistent with the
        /// harmonic-stem InfoBox); otherwise a single "&lt;axis&gt;=&lt;value&gt;" row. Then the X-axis
        /// row (swept variable name + value + unit), then the cube value.</summary>
        private List<(string, bool)> BuildCubeMarkerBoxLines(Marker m, FreqUnit freqUnit, bool showFilePrefix,
            IReadOnlyList<Trace>? plotTraces = null, List<int>? coordinateIndices = null)
        {
            var lines = new List<(string, bool)> { (m.MarkerString, true) };

            var pts = CubeMarkerPoints(m);
            string desc = MarkerValueName ?? ReadoutDescription(showFilePrefix);
            if (IsPointCloud && PointLabels is { } labels && CubeMarkerIndex(m) is var at && at >= 0 && at < labels.Count)
                lines.Add((labels[at], false));

            // NaN only when there is genuinely no data. A Table real-valued cube builds NO Points
            // (BuildCubePath skips the Rect/Smith geometry), yet still has _cubeXValues — so an empty
            // Points list alone must NOT force NaN, or every Table marker reads NaN.
            if (_cubeXValues is null || _cubeXValues.Length == 0)
            {
                lines.Add(($"{desc}=NaN", false));
                return lines;
            }

            // On a Table the marker stores its X in Marker.Freq (PlotControl sets it from the row's
            // XValues), not PositionStatic.X — and Points may be empty — so resolve the index against
            // _cubeXValues directly. Rect/Smith/Polar resolve the SAMPLE (and, on a whole-plane
            // pattern cut, which half of it) from the marker's position — see CubeMarkerSample.
            var (pointSample, onBackBranch) = _lastPlotType == PlotType.Table
                ? (NearestCubeXIndex(m.Freq), false)
                : CubeMarkerSample(m);
            int xIdx = pointSample;
            int curve = CubeMarkerCurveIndex(m);

            // Family: identify the bound curve via its iterated-axis value.
            if (IsFamily && curve >= 0 && curve < FamilyCurves.Count)
            {
                var fc = FamilyCurves[curve];

                bool familyIsHarmonic = string.Equals(FamilyAxisName, HarmonicAxisName, StringComparison.Ordinal);
                bool familyIsMixIndex = string.Equals(FamilyAxisName, MixIndexAxisName, StringComparison.Ordinal);
                if (familyIsHarmonic)
                {
                    // HB "harmonic" family axis: integer orders, with frequency reconstructed from _f0ByX.
                    int order = (int)Math.Round(fc.AxisValue);
                    lines.Add(($"harmonic={order}", false));
                    if (_f0ByX is not null)
                    {
                        double freqHz = HbSpectrum.HarmonicFreqHz(order, _f0ByX[Math.Min(xIdx, _f0ByX.Length - 1)]);
                        lines.Add(($"freq={freqHz * freqUnit.Scale():G6} {freqUnit.Description()}", false));
                    }
                }
                else if (familyIsMixIndex)
                {
                    // Two-tone "mixIndex" family axis: the (k1,k2) tag identifies the product (the axis
                    // value IS a frequency, but the user reads it by tag) — then the folded |frequency|.
                    // This is the bug fix: previously the freq-unit path below showed "mixIndex=<f> GHz".
                    string tag = !string.IsNullOrEmpty(fc.AxisLabel) ? fc.AxisLabel : $"{fc.AxisValue:G6}";
                    lines.Add(($"mixIndex={tag}", false));
                    lines.Add(($"freq={Math.Abs(fc.AxisValue) * freqUnit.Scale():G6} {freqUnit.Description()}", false));
                }
                else
                {
                    // Any other family axis — including a sweep over a frequency variable (e.g. RFfreq).
                    // Show the swept variable's NAME; scale by the plot's freq unit when the axis
                    // carries a frequency unit, else append the axis's own unit.
                    string axisName = string.IsNullOrEmpty(FamilyAxisName) ? "curve" : FamilyAxisName;
                    if (IsFreqUnit(FamilyAxisUnit))
                    {
                        double scaled = fc.AxisValue * freqUnit.Scale();
                        lines.Add(($"{axisName}={scaled:G6} {freqUnit.Description()}", false));
                    }
                    else
                    {
                        string axisVal = !string.IsNullOrEmpty(fc.AxisLabel)
                            ? fc.AxisLabel
                            : m.FormatString.Format(fc.AxisValue, m.MaximumFractionDigits);
                        string unit = string.IsNullOrEmpty(FamilyAxisUnit) ? "" : $" {FamilyAxisUnit}";
                        lines.Add(($"{axisName}={axisVal}{unit}", false));
                    }
                }
            }

            // X-axis row: the swept variable name + value + unit (never "freq" unless the
            // axis really is a frequency).
            // A "plot versus" family reads its X from the MARKED CURVE — each curve carries its own
            // X there, so the trace-level array (curve 0's) would report the wrong value on any
            // other curve.
            double[] xSource = IsFamily && curve >= 0 && curve < FamilyCurves.Count
                               && FamilyCurves[curve].RawX is { Length: > 0 } curveX
                ? curveX
                : _cubeXValues;
            int rawIdx = xIdx < xSource.Length ? xIdx : xSource.Length - 1;
            if (rawIdx < 0) rawIdx = 0;
            double xRaw = xSource[rawIdx];
            bool xIsHarmonicAxis = string.Equals(_cubeXAxisName, HarmonicAxisName, StringComparison.Ordinal);
            if (xIsHarmonicAxis)
            {
                // HB "harmonic" X axis: integer orders, with frequency reconstructed from _f0ByX.
                int order = (int)Math.Round(xRaw);
                if (_f0ByX is not null)
                {
                    double freqHz = HbSpectrum.HarmonicFreqHz(order, _f0ByX[Math.Min(rawIdx, _f0ByX.Length - 1)]);
                    lines.Add(($"freq={freqHz * freqUnit.Scale():G6} {freqUnit.Description()}", false));
                }
                lines.Add(($"harmonic={order}", false));
            }
            else if (string.Equals(_cubeXAxisName, MixIndexAxisName, StringComparison.Ordinal))
            {
                // Two-tone mixIndex: row 1 = the (k1,k2) mix-product tag, row 2 = its frequency
                // (already folded to the absolute, single-sided value in _cubeXValues).
                string tag = _cubeXLabels is not null && rawIdx < _cubeXLabels.Length
                    ? _cubeXLabels[rawIdx] : "(?,?)";
                lines.Add(($"mixIndex={tag}", false));
                lines.Add(($"freq={xRaw * freqUnit.Scale():G6} {freqUnit.Description()}", false));
            }
            else if (IsFreqUnit(_cubeXUnit))
            {
                // Frequency-valued X axis (e.g. an ordinary frequency sweep): show variable name + scaled freq.
                double scaledX = xRaw * freqUnit.Scale();
                string xLabel = string.IsNullOrEmpty(_cubeXAxisName) ? "freq" : _cubeXAxisName;
                lines.Add(($"{xLabel}={scaledX:G6} {freqUnit.Description()}", false));
            }
            else
            {
                string xName = string.IsNullOrEmpty(_cubeXAxisName) ? "x" : _cubeXAxisName;
                string xUnit = string.IsNullOrEmpty(_cubeXUnit) ? "" : $" {_cubeXUnit}";
                // A whole-plane cut runs -θmax → 0 → +θmax with the negative half drawn from the
                // φ + 180° branch, so a marker on that half is at MINUS the sample's angle. Reading
                // it out unsigned put both halves at the same bearing, which on a symmetric pattern
                // is invisible and on an asymmetric one is simply the wrong direction.
                // xRaw != 0 keeps broadside spelled "0" rather than "-0": the two halves meet
                // there and negating the sample would make which one the marker landed on visible.
                double xShown = onBackBranch && xRaw != 0 ? -xRaw : xRaw;
                // Designer feedback round 34 — a labelled axis (a C matrix's terminals) reads by its label: the
                // marker said "Terminal j=3" where the axis itself said "C209 to C210".
                if (_cubeXLabels is not null && rawIdx < _cubeXLabels.Length && !string.IsNullOrWhiteSpace(_cubeXLabels[rawIdx]))
                    lines.Add(($"{xName}={_cubeXLabels[rawIdx]}", false));
                else
                    lines.Add(($"{xName}={xShown:G6}{xUnit}", false));
            }

            // Pinned spectral line: when the harmonic/mixIndex axis is PINNED (X is the sweep), still
            // surface which line this trace shows + its frequency — the same two rows the spectral-X
            // marker box gives, so a pinned-line plot reads the same as a spectral-axis-X plot.
            if (_pinnedSpectralName is not null)
            {
                lines.Add(($"{_pinnedSpectralName}={_pinnedSpectralLabel}", false));
                if (!double.IsNaN(_pinnedSpectralFreqHz))
                    lines.Add(($"freq={_pinnedSpectralFreqHz * freqUnit.Scale():G6} {freqUnit.Description()}", false));
            }

            if (coordinateIndices is not null)
                for (int index = 1; index < lines.Count; index++) coordinateIndices.Add(index);

            // Value row — from the branch the marker is actually on.
            string val = IsFamily
                ? FormatFamilyCellForMarker(curve, xIdx, m)
                : FormatCubeCellForMarker(xIdx, m, onBackBranch);
            if (string.IsNullOrEmpty(val)) val = "NaN";
            lines.Add((DbFloor.Label(desc, WithValueUnit(val)), false));

            if (MarkerShowsImpedance(m))
                foreach (var row in MarkerReflectionRows(m)) lines.Add((row, false));

            // Multi-marker rows: the same X sample read on every other trace in the plot.
            // Cube traces are keyed by X-index, not frequency, so this uses the cube path.
            // When the other trace's X axis is incompatible (different length), the value is NaN.
            if (m.IsMulti && plotTraces != null)
                foreach (var other in plotTraces)
                    if (!Equals(other) && !other.IsAnnotation)
                        lines.Add((GetMultiMarkerLine(m, other), false));
            AddReferenceDeltaLines(lines, m, freqUnit);

            return lines;
        }

        /// <summary>Transformed scalar value of THIS cube trace at X-index <paramref name="i"/> (single-curve
        /// path). Returns NaN when out of range, when the cube is complex with a non-scalar transform,
        /// or when this is a family trace (use the family overload). Mirrors FormatCubeCell's numeric path.</summary>
        private double CubeScalarAt(int i, bool back = false)
        {
            if (_cubeXValues is null || i < 0 || i >= CubeSampleCount) return double.NaN;
            var (branchComplex, branchReal) = BranchValues(back);
            if (branchComplex is not null)
            {
                if (i >= branchComplex.Length) return double.NaN;
                var z = branchComplex[i];
                return Transform switch
                {
                    CubeTransform.dB20  => DbFloor.Db20(z.Magnitude),
                    CubeTransform.dB10 or CubeTransform.dB
                                        => DbFloor.Db10(z.Magnitude),
                    CubeTransform.Mag   => z.Magnitude,
                    CubeTransform.Phase => z.Phase * 180.0 / Math.PI,
                    CubeTransform.Real  => z.Real,
                    CubeTransform.Imag  => z.Imaginary,
                    _                   => double.NaN,   // None/Conj: complex, not a scalar
                };
            }
            if (branchReal is not null)
            {
                if (i >= branchReal.Length) return double.NaN;
                double v = branchReal[i];
                return Transform switch
                {
                    CubeTransform.dB20 => DbFloor.Db20(Math.Abs(v)),
                    CubeTransform.dB10 or CubeTransform.dB
                                       => DbFloor.Db10(Math.Abs(v)),
                    CubeTransform.Mag  => Math.Abs(v),
                    _                  => v,
                };
            }
            return double.NaN;
        }

        /// <summary>One multi-marker row for a cube-X owner marker: reads <paramref name="other"/> at the
        /// same X-index. Only single-curve cube traces with a matching X-axis length are read; anything else
        /// (network trace, family, mismatched X axis) yields NaN, which the user has accepted for
        /// incompatible axes. Honors delta mode when both values are finite scalars.</summary>
        private string GetCubeMultiMarkerLine(Marker m, Trace other)
        {
            // The SAMPLE, not the point index — and which half of a whole-plane cut it is on, so the
            // other trace is read on the same side of broadside this marker sits on.
            var (xIdx, back) = CubeMarkerSample(m);
            bool compatible =
                other.IsCubeXMarker && !other.IsFamily &&
                other._cubeXValues is not null && _cubeXValues is not null &&
                other._cubeXValues.Length == _cubeXValues.Length;

            if (m.IsDelta)
            {
                double own   = CubeScalarAt(xIdx, back);
                double oth   = compatible ? other.CubeScalarAt(xIdx, back) : double.NaN;
                double delta = oth - own;
                string valStr = double.IsFinite(delta) ? m.FormatString.Format(delta, m.MaximumFractionDigits) : "NaN";
                return "  " + DbFloor.Label($"Δ{other.ReadoutDescription(false)}", valStr);
            }

            string val = compatible
                ? other.FormatCubeCell(xIdx, m.FormatString, m.MaximumFractionDigits, back)
                : "NaN";
            if (string.IsNullOrEmpty(val)) val = "NaN";
            return DbFloor.Label(other.ReadoutDescription(false), other.WithValueUnit(val));
        }

        private Vector2 StemPointFor(Marker m)
        {
            if (Points.Count == 0) return Vector2.Zero;
            float targetX = m.PositionStatic.X;
            int best = 0; float bestD = float.PositiveInfinity;
            for (int i = 0; i < Points.Count; i++)
            {
                float d = Math.Abs(Points[i].X - targetX);
                if (d < bestD) { bestD = d; best = i; }
            }
            return Points[best];
        }

        /// <summary>For a harmonic-stem trace, snaps a world point to the nearest stem and
        /// returns (snapped Points position, harmonic X-value to store in Marker.PositionStatic.X).
        /// Returns null when not a stem trace or no points.</summary>
        public (Vector2 Pos, float HarmonicX)? SnapToStem(Vector2 worldPt)
        {
            if (!IsHarmonicStem || Points.Count == 0) return null;
            int best = 0; float bestD = float.PositiveInfinity;
            for (int i = 0; i < Points.Count; i++)
            {
                float d = Math.Abs(Points[i].X - worldPt.X);
                if (d < bestD) { bestD = d; best = i; }
            }
            return (Points[best], Points[best].X);
        }

        // Finds the index in Points whose X (display freq units) is nearest to PositionStatic.X.
        // CubeXValues stores raw Hz values; Points.X stores Hz * freqUnit.Scale(). Using Points
        // avoids the unit mismatch that occurs when comparing Hz directly to PositionStatic.X.
        private int FindStemIndex(Marker m)
        {
            int idx = 0; float bestD = float.PositiveInfinity;
            for (int i = 0; i < Points.Count; i++)
            {
                float d = Math.Abs(Points[i].X - m.PositionStatic.X);
                if (d < bestD) { bestD = d; idx = i; }
            }
            return idx;
        }

        /// <summary>Integer harmonic order for the InfoBox of a stem marker. Single-tone only.</summary>
        public string GetStemOrderString(Marker m)
        {
            // TODO multitone (mixIndex): format (k1,k2) pair
            return $"harmonic={FindStemIndex(m)}";
        }

        /// <summary>Physical frequency row for the InfoBox of a stem marker (reconstructed from _f0ByX).</summary>
        public string? GetStemFreqString(Marker m)
        {
            if (Points.Count == 0 || _f0ByX is null) return null;
            int stemIdx = FindStemIndex(m);
            double freqHz = HbSpectrum.HarmonicFreqHz(stemIdx, _f0ByX[Math.Min(stemIdx, _f0ByX.Length - 1)]);
            return $"freq={freqHz * m.FreqUnits.Scale():G6} {m.FreqUnits.Description()}";
        }

        /// <summary>Marker value string for a harmonic-stem marker.</summary>
        public string GetStemValString(Marker m, bool showFilePrefix)
        {
            string desc = ReadoutDescription(showFilePrefix);
            if (CubeXValues is null || CubeXValues.Count == 0 || Points.Count == 0) return $"{desc}=NaN";
            int    idx = FindStemIndex(m);
            string val = FormatCubeCell(idx, m.FormatString, m.MaximumFractionDigits);
            return DbFloor.Label(desc, WithValueUnit(val));
        }

        /// <summary>
        /// "metric=value unit" for THIS contour trace, evaluated at a marker's coordinate.
        /// One formatter for the marker's own row, for the sibling-contour rows the info box adds
        /// beside it, and for the editor popup — a second copy is a second chance for the box and
        /// the popup to disagree about the same point.
        /// </summary>
        internal string ContourMetricLine(Marker m, Complex coord)
        {
            if (ContourData is not { } cd) return "";
            double val    = cd.EvaluateMetric?.Invoke(coord, m.ContourSnapped) ?? double.NaN;
            string metric = string.IsNullOrEmpty(cd.MetricName) ? "value" : cd.MetricName;
            string valStr = double.IsFinite(val) ? m.FormatString.Format(val, m.MaximumFractionDigits) : "NaN";
            string unit   = string.IsNullOrEmpty(cd.MetricUnitString) ? "" : $" {cd.MetricUnitString}";
            return DbFloor.Label(metric, valStr) + unit;
        }

        /// <summary>
        /// The physical termination (Ω) a contour marker's coordinate stands for.
        /// <para>On the Γ plane the coordinate is a reflection coefficient against THIS trace's own
        /// <see cref="Z0"/> — the reference <c>RebuildContour</c> fits the surface in — so
        /// Z = Z0·(1+Γ)/(1−Γ), the loadpull surface's own convention. That is deliberately NOT the
        /// power-wave form <c>FormatImpedance</c> uses for S-parameter readouts: reporting a
        /// termination the fitted surface does not agree with would be worse than reporting none.</para>
        /// <para>On a Rect (Z-plane) contour the coordinate already IS the impedance.</para>
        /// <param name="gammaPlane">Overrides which plane the coordinate is in. Callers that know the
        /// PLOT type should pass it: <c>ContourData.GammaPlane</c> is set by the fit and falls back to
        /// false when a fit fails, which on a Smith plot would read a Γ out as if it were ohms.</param>
        /// </summary>
        public Complex ContourImpedance(Complex coord, bool? gammaPlane = null)
        {
            if (ContourData is not { } cd) return coord;
            if (!(gammaPlane ?? cd.GammaPlane)) return coord;
            var z0 = Z0 == Complex.Zero ? new Complex(50, 0) : Z0;
            return RfHelpers.G2Z(coord) * z0;
        }

        /// <summary>The marker value line for the compact editor readout, by kind.</summary>
        public string GetEditorDataLine(Marker m, bool showFilePrefix)
        {
            if (IsContourTrace)
                return ContourMetricLine(m, new Complex(m.PositionStatic.X, m.PositionStatic.Y));
            if (IsHarmonicStem) return GetStemValString(m, showFilePrefix);
            if (IsCubeXMarker)
            {
                string desc = ReadoutDescription(showFilePrefix);
                var pts = CubeMarkerPoints(m);
                if (pts.Count == 0 || _cubeXValues is null || _cubeXValues.Length == 0)
                    return $"{desc}=NaN";
                var (xIdx, back) = CubeMarkerSample(m);
                string val = IsFamily
                    ? FormatFamilyCellForMarker(CubeMarkerCurveIndex(m), xIdx, m)
                    : FormatCubeCellForMarker(xIdx, m, back);
                if (string.IsNullOrEmpty(val)) val = "NaN";
                return DbFloor.Label(desc, WithValueUnit(val));
            }
            return GetMarkerValString(m, showFilePrefix);
        }

        /// <summary>Resolves a world Γ/Z point to the position a contour marker should take,
        /// honoring the marker's mode: Mode 1 (free) returns the point unchanged; Mode 2 (snapped)
        /// returns the nearest measured grid-node coordinate. No-op fallback when no fit yet.</summary>
        public Vector2 ResolveContourMarkerPosition(Marker m, Vector2 worldPt)
        {
            if (!IsContourTrace) return worldPt;
            if (m.ContourSnapped && ContourData?.NearestNode is { } snap)
            {
                var c = snap(new Complex(worldPt.X, worldPt.Y));
                return new Vector2((float)c.Real, (float)c.Imaginary);
            }
            return worldPt;
        }

        public Complex GetMarkerDataPoint(Marker m)
        {
            if (m.FreePosition)    return new Complex(m.PositionStatic.X, m.PositionStatic.Y);
            if (IsCubeBound)       return new Complex(double.NaN, double.NaN);
            if (IsStabilityCircle) return new Complex(m.PositionStatic.X, m.PositionStatic.Y);

            int fi = Array.FindIndex(Data.Frequencies, f => f == m.Freq);
            if (fi < 0) return new Complex(double.NaN, double.NaN);

            if (IsDerived)
            {
                // Same authority and z0PerPort resolution as DataPoint's derived branch —
                // extraction via NetworkMetrics, never the raw N-port matrix.
                double[] metricValues;
                try
                {
                    metricValues = GetDerivedMetricArray();
                }
                catch (ArgumentException)
                {
                    return new Complex(double.NaN, double.NaN);   // bad port pair → NaN, never a crash
                }
                double v = fi < metricValues.Length ? metricValues[fi] : double.NaN;
                return new Complex(v, 0);
            }

            var mat = Data.Matrices[fi];

            // Per-port (unusual) path: renormalize S to the trace's Z0 before extracting — §2, and
            // only when Override is on.
            if (SourceZ0IsUnusual && SourceZ0PerPort is { } sourceZ0)
            {
                if (MatrixType == MatrixType.Z)
                    mat = RFNetwork.SToZ(mat, sourceZ0);
                else if (MatrixType == MatrixType.Y)
                    mat = RFNetwork.SToY(mat, sourceZ0);
                else if (Z0OverrideEnabled)
                    mat = RFNetwork.SToS(mat, sourceZ0, RFNetwork.Z0Array(Z0, Data.Ports));

                return mat[Row, Col];
            }

            // Uniform/legacy path (unchanged apart from the Override gate: with Override off the
            // target reference IS the source's, so a type conversion still happens but no renorm).
            var targetZ0 = Z0OverrideEnabled ? Z0 : Data.Z0;
            if (Data.Type != MatrixType || targetZ0 != Data.Z0)
                mat = RFNetwork.Convert(mat, Data.Type, Data.Z0, MatrixType, targetZ0);

            return mat[Row, Col];
        }

        public string FormatScalarValue(double val, Marker m)
        {
            if (!double.IsFinite(val)) return "NaN";
            string txt = m.FormatString.Format(val, m.MaximumFractionDigits);
            return YAxis switch
            {
                DependentVarFormat.Db    => $"{txt} dB",
                DependentVarFormat.Phase => $"{txt}°",
                _                        => txt,
            };
        }

        /// <summary>
        /// The value arrays one half of a cut is read from: the back branch's when
        /// <paramref name="back"/> and this trace actually has one, the trace's own otherwise. A
        /// <c>back</c> on a trace with no back branch is the front, not an error — that is what the
        /// caller's fallback index means.
        /// </summary>
        private (Complex[]? Complex, double[]? Real) BranchValues(bool back)
            => back && HasPatternBackBranch
                ? (_backComplexValues, _backRealValues)
                : (_cubeComplexValues, _cubeRealValues);

        /// <summary>
        /// Formats the cube value at X index <paramref name="i"/> for the Table renderer
        /// (post-Transform, same transform logic as <see cref="BuildPath"/>).
        /// Returns "NaN" when out of range or cube data is absent.
        /// Complex with Transform=None uses mag∠deg (MA) format.
        /// </summary>
        /// <param name="back">
        /// Read the <b>back branch</b> (the φ + 180° half of a whole-plane pattern cut) instead of
        /// the trace's own values. The two halves share the angle axis exactly, so the index is the
        /// same one; only the array it reads changes. Ignored when this trace has no back branch.
        /// </param>
        public string FormatCubeCell(int i, PrecisionFormat fmt, int fracDigits, bool back = false)
        {
            if (InvalidSpecText is not null) return "";
            if (!IsCubeBound || _cubeXValues is null || i < 0 || i >= CubeSampleCount)
                return "NaN";
            var (branchComplex, branchReal) = BranchValues(back);
            string f = fmt == PrecisionFormat.S ? "G6" : $"{fmt}{fracDigits}";
            string Num(double v) => fmt.Format(v, fracDigits);

            if (branchComplex is not null)
            {
                if (i >= branchComplex.Length) return "NaN";
                var z = branchComplex[i];
                return Transform switch
                {
                    // No scalar transform → complex value shown in the user's Number Format (MA/RI/DB).
                    CubeTransform.None  => FormatCubeComplex(z, f),
                    CubeTransform.Conj  => FormatCubeComplex(Complex.Conjugate(z), f),
                    CubeTransform.dB20  => DbFloor.Format(DbFloor.Db20(z.Magnitude), f),
                    CubeTransform.dB10 or CubeTransform.dB
                                        => DbFloor.Format(DbFloor.Db10(z.Magnitude), f),
                    CubeTransform.Mag   => Num(z.Magnitude),
                    CubeTransform.Phase => Num(z.Phase * 180.0 / Math.PI),
                    CubeTransform.Real  => Num(z.Real),
                    CubeTransform.Imag  => Num(z.Imaginary),
                    _                   => Num(z.Magnitude),
                };
            }

            if (branchReal is not null)
            {
                if (i >= branchReal.Length) return "NaN";
                double v = branchReal[i];
                // Expression-baked real value: transform is already in the expression — show as-is.
                double y = _transformBaked ? v : Transform switch
                {
                    CubeTransform.dB20 => DbFloor.Db20(Math.Abs(v)),
                    CubeTransform.dB10 or CubeTransform.dB
                                       => DbFloor.Db10(Math.Abs(v)),
                    CubeTransform.Mag  => Math.Abs(v),
                    _                  => v,
                };
                return Num(y);
            }

            return "NaN";
        }

        /// <summary>
        /// Formats family curve <paramref name="curveIndex"/> at X-array position <paramref name="xIndex"/>
        /// for the Table renderer.  Returns "" for out-of-range or absent data (never throws).
        /// </summary>
        public string FormatFamilyCell(int curveIndex, int xIndex, PrecisionFormat fmt, int fracDigits)
        {
            if (curveIndex < 0 || curveIndex >= FamilyCurves.Count) return "";
            var fc = FamilyCurves[curveIndex];
            if (_cubeXValues is null || xIndex < 0 || xIndex >= _cubeXValues.Length) return "";
            // As FormatCubeCell: "S3" is no .NET specifier, so Engineering would have thrown here.
            string f = fmt == PrecisionFormat.S ? "G6" : $"{fmt}{fracDigits}";
            string Num(double v) => fmt.Format(v, fracDigits);

            if (fc.RawComplex is { } cz)
            {
                if (xIndex >= cz.Length) return "";
                var z = cz[xIndex];
                return Transform switch
                {
                    // No scalar transform → complex value shown in the user's Number Format (MA/RI/DB).
                    CubeTransform.None  => FormatCubeComplex(z, f),
                    CubeTransform.Conj  => FormatCubeComplex(Complex.Conjugate(z), f),
                    CubeTransform.dB20  => DbFloor.Format(DbFloor.Db20(z.Magnitude), f),
                    CubeTransform.dB10 or CubeTransform.dB
                                        => DbFloor.Format(DbFloor.Db10(z.Magnitude), f),
                    CubeTransform.Mag   => Num(z.Magnitude),
                    CubeTransform.Phase => Num(z.Phase * 180.0 / Math.PI),
                    CubeTransform.Real  => Num(z.Real),
                    CubeTransform.Imag  => Num(z.Imaginary),
                    _                   => Num(z.Magnitude),
                };
            }

            if (fc.RawReal is { } rv)
            {
                if (xIndex >= rv.Length) return "";
                double v = rv[xIndex];
                double y = Transform switch
                {
                    CubeTransform.dB20 => DbFloor.Db20(Math.Abs(v)),
                    CubeTransform.dB10 or CubeTransform.dB
                                       => DbFloor.Db10(Math.Abs(v)),
                    CubeTransform.Mag  => Math.Abs(v),
                    _                  => v,
                };
                return Num(y);
            }

            return "";
        }

        private static string FormatCubeMA(Complex c, string fmt)
            => $"{c.Magnitude.ToString(fmt)}∠{(c.Phase * 180.0 / Math.PI):F1}°";

        private static string FormatCubeRI(Complex c, string fmt)
            => $"{c.Real.ToString(fmt)}{(c.Imaginary >= 0 ? "+" : "-")}j{Math.Abs(c.Imaginary).ToString(fmt)}";

        private static string FormatCubeDB(Complex c, string fmt)
            => $"{DbFloor.Format(DbFloor.Db20(c.Magnitude), fmt)}∠{(c.Phase * 180.0 / Math.PI):F1}°";

        /// <summary>Formats a complex cube value in the trace's Number Format (<see cref="MatrixFormat"/>):
        /// MA (Mag∠Angle), RI (Real±jImag), or DB (dB∠Angle). Used for Table cells with no scalar transform.</summary>
        private string FormatCubeComplex(Complex c, string fmt) => MatrixFormat switch
        {
            MatrixFormat.RI => FormatCubeRI(c, fmt),
            MatrixFormat.DB => FormatCubeDB(c, fmt),
            _               => FormatCubeMA(c, fmt),
        };

        /// <summary>
        /// Marker-aware cube cell formatter: identical to <see cref="FormatCubeCell"/> except that a
        /// COMPLEX value with no scalar transform (None/Conj) is formatted through the marker's own
        /// <see cref="Marker.FormatComplex"/> so the marker's MatrixFormat (MA/RI/DB) is honored on
        /// Smith/Polar plots. (FormatCubeCell hardcodes MA for the Table renderer, which has no marker.)
        /// </summary>
        /// <param name="back">The φ + 180° half of a whole-plane cut — see
        /// <see cref="FormatCubeCell(int, PrecisionFormat, int, bool)"/>.</param>
        public string FormatCubeCellForMarker(int i, Marker m, bool back = false)
        {
            if (InvalidSpecText is not null) return "";
            if (!IsCubeBound || _cubeXValues is null || i < 0 || i >= CubeSampleCount)
                return "NaN";

            var (branchComplex, _) = BranchValues(back);
            if (branchComplex is not null && i < branchComplex.Length &&
                (Transform == CubeTransform.None || Transform == CubeTransform.Conj))
            {
                var z = Transform == CubeTransform.Conj
                    ? Complex.Conjugate(branchComplex[i])
                    : branchComplex[i];
                return m.FormatComplex(z);
            }

            // Scalar transforms (and real cubes) format identically to the table path.
            return FormatCubeCell(i, m.FormatString, m.MaximumFractionDigits, back);
        }

        /// <summary>Marker-aware family cell formatter — see <see cref="FormatCubeCellForMarker"/>.</summary>
        public string FormatFamilyCellForMarker(int curveIndex, int xIndex, Marker m)
        {
            if (curveIndex < 0 || curveIndex >= FamilyCurves.Count) return "";
            var fc = FamilyCurves[curveIndex];
            if (_cubeXValues is null || xIndex < 0 || xIndex >= _cubeXValues.Length) return "";

            if (fc.RawComplex is { } cz && xIndex < cz.Length &&
                (Transform == CubeTransform.None || Transform == CubeTransform.Conj))
            {
                var z = Transform == CubeTransform.Conj ? Complex.Conjugate(cz[xIndex]) : cz[xIndex];
                return m.FormatComplex(z);
            }

            return FormatFamilyCell(curveIndex, xIndex, m.FormatString, m.MaximumFractionDigits);
        }

        public string GetMarkerValString(Marker m, bool showFilePrefix = true)
        {
            string suffix = IsStabilityCircle ? " Γ" : "";
            string desc   = ReadoutDescription(showFilePrefix);

            if (YAxisIsComplexValue)
                return DbFloor.Label($"{desc}{suffix}", WithValueUnit(m.FormatComplex(GetMarkerDataPoint(m))));

            double scalar = DataPointScalar(m.Freq);
            return DbFloor.Label(desc, WithValueUnit(FormatScalarValue(scalar, m)));
        }

        public string GetMultiMarkerLine(Marker m, Trace other)
        {
            if (m.Function == MarkerFunction.Vertical)
            {
                double x = GetMarkerDataLocation(m).X;
                double value = other.InterpolateDisplayedValue(x);
                string text = double.IsFinite(value) ? other.FormatScalarValue(value, m) : "NaN";
                return DbFloor.Label(other.ReadoutDescription(false), other.WithValueUnit(text));
            }
            // Cube-X owner (HB measurement vs a swept axis): keyed by X-index, not frequency.
            if (IsCubeXMarker)
                return GetCubeMultiMarkerLine(m, other);

            if (m.IsDelta)
            {
                double ownVal   = DataPointScalar(m.Freq);
                double otherVal = other.DataPointScalar(m.Freq);
                double delta    = otherVal - ownVal;
                string valStr   = double.IsFinite(delta)
                    ? other.FormatScalarValue(delta, m)
                    : "NaN";
                return "  " + DbFloor.Label($"Δ{other.ReadoutDescription(false)}", valStr);
            }

            if (other.YAxisIsComplexValue)
            {
                var    dp     = other.GetMarkerDataPoint(m);
                string valStr = double.IsNaN(dp.Real) ? "NaN" : m.FormatComplex(dp);
                return DbFloor.Label(other.ReadoutDescription(false), other.WithValueUnit(valStr));
            }

            double scalar = other.DataPointScalar(m.Freq);
            return DbFloor.Label(other.ReadoutDescription(false), other.WithValueUnit(other.FormatScalarValue(scalar, m)));
        }

        public string MuString(Marker m)
        {
            if (IsCubeBound) return "";
            int fi = Array.FindIndex(Data.Frequencies, f => f == m.Freq);
            if (fi < 0) return "Stability=NaN";

            RfCore.Data.NetworkMetric? metric = Derived switch
            {
                DerivedParameters.LoadStabilityCircle or DerivedParameters.Mu      => RfCore.Data.NetworkMetric.Mu,
                DerivedParameters.SourceStabilityCircle or DerivedParameters.MuPrime => RfCore.Data.NetworkMetric.MuPrime,
                _ => null,
            };
            if (metric is null) return "";
            string label = metric == RfCore.Data.NetworkMetric.Mu
                ? "Load Stability, µ=" : "Source Stability, µ'=";

            // Extract the ordered 2-port via NetworkMetrics — same authority and z0PerPort
            // resolution as the plotted path — rather than calling RFNetwork on the raw N-port SNP.
            int nPorts = Data.Ports;
            Complex[] z0PerPort = SourceZ0PerPortResolved(nPorts);
            try
            {
                double v = RfCore.Data.NetworkMetrics.TwoPortMetric(
                    Data.Matrices, z0PerPort, metric.Value, InputPort, OutputPort)[fi];
                return label + m.FormatString.Format(v, m.MaximumFractionDigits);
            }
            catch (ArgumentException)
            {
                return label + "NaN";   // bad port pair → NaN, never a crash
            }
        }

        public bool MarkerShowsImpedance(Marker m) =>
            !m.IsMulti && (IsCubeBound
                ? IsCubeReflectionElement
                : Row == Col && YAxisIsComplexValue);

        /// <summary>The input impedance a reflection Γ stands for at a port of reference <paramref name="z0"/>, the
        /// power-wave inverse (Z0* + Z0·Γ)/(1 − Γ): what the port actually looks into. One formula for the network, cube
        /// and derived paths (brief-dd-z0-renormalization.md §5: "do not add a second impedance formatter").</summary>
        private static Complex PortImpedance(Complex s, Complex z0) => z0 * (z0.Conjugate() / z0 + s) / (Complex.One - s);

        /// <summary>
        /// The marker's impedance row for reflection <paramref name="gamma"/>, read against the marker's
        /// <see cref="Marker.ImpedanceReference"/> (issue #100), and the value it prints. <paramref name="portZ"/> is the
        /// Port reading, already computed by the caller's own formula; <paramref name="portZ0"/> and
        /// <paramref name="portNumber"/> (0 when the Γ is not a port's) name that reference in the row.
        ///
        /// <para><b>The reference is always printed</b>, because the same Γ reads 72.7−j23.2 Ω against a 57+j19 Ω
        /// port, 1.276−j0.073 on the chart and 63.8−j3.66 Ω against 50 Ω, and a bare number does not say which. The
        /// one exception is <paramref name="coordinateIsImpedance"/>: on a rectangular impedance contour the marker's
        /// position is the impedance itself, so the default reference adds nothing.</para>
        ///
        /// <para><b>Spelled with <see cref="Marker.FormatImpedanceComplex"/>, not <see cref="Marker.FormatComplex"/></b>
        /// — an impedance carries its OWN format, because it is not the quantity the trace plots. It used to borrow the
        /// marker's Γ/S format, which on an ordinary Rect plot of S(1,1) is dB, so the termination read
        /// "33.7 dB ∠-14° Ω" — a decibel impedance, which is not a quantity.</para>
        /// </summary>
        private (string Row, Complex Value) ImpedanceRow(string lead, Marker m, Complex gamma, Complex portZ,
                                                         Complex portZ0, int portNumber, bool coordinateIsImpedance = false)
        {
            if (double.IsNaN(gamma.Real) || double.IsNaN(gamma.Imaginary)) return ($"{lead}=NaN", gamma);
            var chart = (Complex.One + gamma) / (Complex.One - gamma);
            var (value, unit, reference) = m.ImpedanceReference switch
            {
                MarkerImpedanceReference.Chart => (chart, "", "chart"),
                MarkerImpedanceReference.Value => (m.ImpedanceReferenceValue * chart, " Ω", Ohms(m.ImpedanceReferenceValue)),
                // A port this trace does not have (the marker was moved onto another trace) reads at its own port.
                _ when m.ImpedanceReferencePort is > 0 and var p && MarkerReferencePorts(m).Contains(p)
                       && MarkerReferenceZ0(PortIndexOf(p)) is var zn
                    => (PortImpedance(gamma, zn), " Ω", $"port {p}: {Ohms(zn)}"),
                _ => (portZ, " Ω", portNumber > 0 ? $"port {portNumber}: {Ohms(portZ0)}" : Ohms(portZ0)),
            };
            if (m.ReadAdmittance)
            {
                value = Complex.One / value;
                unit  = unit.Length == 0 ? "" : " S";
                lead  = lead == "Z" ? "Y" : "admittance";
            }
            // On a rectangular impedance plot the coordinate IS the impedance, so its own reference says nothing; any
            // other reference the marker was asked to read against is still named.
            bool omitReference = coordinateIsImpedance && m.ImpedanceReference == MarkerImpedanceReference.Port
                                 && m.ImpedanceReferencePort is not > 0;
            return (DbFloor.Label(lead, m.FormatImpedanceComplex(value)) + unit + (omitReference ? "" : $" ({reference})"), value);

            static string Ohms(Complex z) => ComplexStringHelper.Format(z, "G4") + " Ω";
        }

        /// <summary>
        /// The impedance row and the reflection rows the marker asks for (<see cref="Marker.Readouts"/>): VSWR, return
        /// loss and mismatch loss of <paramref name="gamma"/> — the Γ the trace plots, in its own reference — and the Q
        /// of the row's own value, |X|/R, which does depend on the chosen reference.
        /// </summary>
        private List<string> ReflectionRows(string lead, Marker m, Complex gamma, Complex portZ, Complex portZ0, int portNumber,
                                            bool coordinateIsImpedance = false)
        {
            var (row, value) = ImpedanceRow(lead, m, gamma, portZ, portZ0, portNumber, coordinateIsImpedance);
            var rows = new List<string> { row };
            if (m.Readouts == MarkerReadouts.None) return rows;
            double g = gamma.Magnitude;
            string Num(double v) => m.FormatString.Format(v, m.MaximumFractionDigits);
            if (m.Readouts.HasFlag(MarkerReadouts.Vswr))
                rows.Add("VSWR=" + Num(g < 1 ? (1 + g) / (1 - g) : double.PositiveInfinity));
            if (m.Readouts.HasFlag(MarkerReadouts.ReturnLoss))
                rows.Add($"RL={Num(-DbFloor.Db20(g))} dB");
            if (m.Readouts.HasFlag(MarkerReadouts.MismatchLoss))
                rows.Add($"ML={Num(-DbFloor.Db10(1 - g * g))} dB");
            if (m.Readouts.HasFlag(MarkerReadouts.Q))
                rows.Add("Q=" + Num(Math.Abs(value.Imaginary) / value.Real));
            return rows;
        }

        /// <summary>The position in <see cref="SourceZ0PerPort"/> of port NUMBER <paramref name="port"/>.</summary>
        private int PortIndexOf(int port) => SourcePortNumbers is { } nums ? Array.IndexOf(nums, port) : port - 1;

        /// <summary>The OTHER ports a marker's impedance row can be read against, by number: those of a network or
        /// cube-bound reflection trace, less the marker's own. Empty for a derived locus, a contour and a free marker,
        /// which are not at a port.</summary>
        public IReadOnlyList<int> MarkerReferencePorts(Marker m)
        {
            if (m.FreePosition || IsDerived || IsContourTrace || !MarkerShowsImpedance(m)) return [];
            var ports = SourcePortNumbers ?? Enumerable.Range(1, SourceZ0PerPort?.Length ?? Data.Ports).ToArray();
            return ports.Where(p => p != ReflectionPortNumber).ToArray();
        }

        /// <summary>The number of the port a reflection marker on this trace reads at; 0 for a derived locus.</summary>
        private int ReflectionPortNumber => IsDerived ? 0
            : IsCubeBound ? (IsCubeReflectionElement ? Slice!.First(s => s.AxisName == "i").Index + 1 : 0)   // pinned "i" = port NUMBER − 1
            : SourcePortNumbers is { } nums && Row < nums.Length ? nums[Row] : Row + 1;

        /// <summary>The 0-based position in <see cref="SourceZ0PerPort"/> of the port a cube-bound
        /// reflection element (S(i,i)) reads; -1 when the trace is not one. The pinned "i" slice holds
        /// the port NUMBER − 1 (DFR27-2), which is the position only when the ports are 1…N — so it is
        /// looked up in <see cref="SourcePortNumbers"/> when the source said which ports it has.</summary>
        private int CubeReflectionPortIndex
        {
            get
            {
                if (!IsCubeReflectionElement || Slice is null) return -1;
                foreach (var s in Slice)
                    if (s.AxisName == "i")
                        return SourcePortNumbers is { } nums ? Array.IndexOf(nums, s.Index + 1) : s.Index;
                return -1;
            }
        }

        /// <summary>The reference impedance a marker readout must report against — the port's OWN
        /// reference with Override off (the data was never renormalized, so reporting it against a
        /// uniform Z0 would state the wrong impedance), the user's uniform Z0 with Override on.
        /// Either way this is "the impedance looking into the port with every other port terminated
        /// in the reference the displayed S is normalized to".</summary>
        private Complex MarkerReferenceZ0(int portIndex)
        {
            // A derived Γ-plane locus is not an S-element at a port — it lives in the uniform real
            // reference TwoPortUniformReal put it in, whatever the Z0 box or the per-port array say.
            if (IsDerived) return DerivedGammaReferenceZ0;
            if (Z0OverrideEnabled) return _z0;
            if (SourceZ0PerPort is { } src && portIndex >= 0 && portIndex < src.Length)
                return src[portIndex];
            return IsCubeBound ? _z0 : Data.Z0;
        }

        /// <summary>The reference impedance every marker readout on this trace is against — the
        /// port's own reference with Override off, the user's uniform <see cref="Z0"/> with it on.
        /// This is what the info box's "Z0=" line reports and what the VSWR locus is drawn in, so
        /// an S(2,2) trace on a 12 Ω port reads 12 Ω rather than the port-1 value <see cref="Z0"/>
        /// happens to mirror.</summary>
        public Complex MarkerZ0 => MarkerReferenceZ0(IsCubeBound ? CubeReflectionPortIndex : Row);

        public string GetMarkerImpedanceString(Marker m) => MarkerReflection(m) is { } r
            ? ImpedanceRow("impedance", m, r.Gamma, PortImpedance(r.Gamma, r.Z0), r.Z0, r.Port).Row
            : "";

        /// <summary>The impedance row and the reflection rows of a marker on this trace; empty when it reads none.</summary>
        private List<string> MarkerReflectionRows(Marker m) => MarkerReflection(m) is { } r
            ? ReflectionRows("impedance", m, r.Gamma, PortImpedance(r.Gamma, r.Z0), r.Z0, r.Port)
            : [];

        /// <summary>
        /// The Γ a reflection marker reads, the reference it is plotted in, and that port's number (0 when the Γ is not a
        /// port's). Null when the trace has nothing to read; a NaN Γ when the marker has no sample.
        /// </summary>
        private (Complex Gamma, Complex Z0, int Port)? MarkerReflection(Marker m)
        {
            var noSample = (new Complex(double.NaN, double.NaN), Complex.Zero, 0);
            if (IsCubeBound)
            {
                if (!IsCubeReflectionElement || _cubeComplexValues is null) return null;
                int xIdx = _lastPlotType == PlotType.Table
                    ? NearestCubeXIndex(m.Freq) : CubeMarkerSample(m).Sample;
                if (xIdx < 0 || xIdx >= _cubeComplexValues.Length) return noSample;
                // §1 already renormalized _cubeComplexValues upstream when Override is ON
                // (PlotInspectorViewModel.ResolveNetworkParamCube); with Override off they are the
                // source's own values, so the readout must use that port's own reference.
                return (_cubeComplexValues[xIdx], MarkerReferenceZ0(CubeReflectionPortIndex), ReflectionPortNumber);
            }

            int fi = Array.FindIndex(Data.Frequencies, f => f == m.Freq);
            if (fi < 0) return noSample;

            // Derived (stability-circle) traces FIRST — the marker sits on a Γ-plane locus, so its
            // impedance comes from the marker POSITION at the locus's own uniform-real reference,
            // never from an S-matrix element. Both branches below read S[Row, Col] (= S11, since
            // Derived forces Row = Col = 0), which for a circle marker is an unrelated number that
            // does not even move when the marker does. The per-port branch in particular used to
            // swallow every derived trace on a non-uniform source.
            if (IsDerived)
                return (new Complex(m.PositionStatic.X, m.PositionStatic.Y), DerivedGammaReferenceZ0, 0);

            // Per-port (unusual) path: with Override ON, renormalize to the trace's Z0 before
            // reading out — §2. With Override off nothing is renormalized and the readout is against
            // the port's own reference (sourceZ0[Row]).
            if (SourceZ0IsUnusual && SourceZ0PerPort is { } sourceZ0 && Row < sourceZ0.Length)
            {
                if (!Z0OverrideEnabled)
                    return (Data.Matrices[fi][Row, Col], sourceZ0[Row], ReflectionPortNumber);
                Complex s = RFNetwork.SToS(Data.Matrices[fi], sourceZ0, RFNetwork.Z0Array(Z0, Data.Ports))[Row, Col];
                return (s, Z0, ReflectionPortNumber);
            }

            // Uniform/legacy path (unchanged apart from the Override gate). The derived case is
            // handled above, so the element read is unconditional here.
            var refZ0 = MarkerReferenceZ0(Row);
            Mat<Complex> temp = RFNetwork.Convert(Data.Matrices[fi], Data.Type, Data.Z0, MatrixType, refZ0);
            return (temp[Row, Col], refZ0, ReflectionPortNumber);
        }

        /// <param name="plotTraces">Every trace in the plot the info box belongs to, in the order they
        /// were placed — including the marker's own. Multi-markers read the others; a CONTOUR marker
        /// reads all of them, because comparing power against efficiency at one termination is the
        /// whole point of the readout. Null when the caller has no plot context (tests, design time),
        /// in which case only this trace is reported.</param>
        public double InterpolateDisplayedValue(double x)
        {
            if (!XIsFrequency || IsFamily || IsHarmonicStem || _lastPlotType != PlotType.Rect || !double.IsFinite(x))
                return double.NaN;
            for (int point = 0; point < Points.Count; point++)
            {
                var current = Points[point];
                if (!float.IsFinite(current.X) || !float.IsFinite(current.Y)) continue;
                if (current.X == (float)x) return current.Y;
                if (point == 0) continue;
                var previous = Points[point - 1];
                if (!float.IsFinite(previous.X) || !float.IsFinite(previous.Y) || previous.X == current.X) continue;
                if (_pointSample.Count == Points.Count && Math.Abs(_pointSample[point] - _pointSample[point - 1]) != 1)
                    continue;
                if (x < Math.Min(previous.X, current.X) || x > Math.Max(previous.X, current.X)) continue;
                return previous.Y + (current.Y - previous.Y) * (x - previous.X) / (current.X - previous.X);
            }
            return double.NaN;
        }

        public List<(string Text, bool Bold)> BuildMarkerBoxLines(Marker m, FreqUnit freqUnit,
            bool showFilePrefix = true, IReadOnlyList<Trace>? plotTraces = null, List<int>? coordinateIndices = null)
        {
            var lines = MarkerBoxLines(m, freqUnit, showFilePrefix, plotTraces, coordinateIndices);
            // A marker at another's frequency says whose, as a linked trace's label does: "freq=2.4 GHz @ m1".
            if (m.FollowedName is { Length: > 0 } leader
                && lines.FindIndex(l => l.Text.StartsWith("freq=", StringComparison.Ordinal)) is >= 0 and var row)
                lines[row] = ($"{lines[row].Text} @ {leader}", lines[row].Bold);
            return lines;
        }

        private List<(string Text, bool Bold)> MarkerBoxLines(Marker m, FreqUnit freqUnit,
            bool showFilePrefix, IReadOnlyList<Trace>? plotTraces, List<int>? coordinateIndices)
        {
            if (m.Unavailable) return [(m.MarkerString, true), ("No visible samples", false)];
            // A FREELY-PLACED MARKER READS ITS OWN POSITION, in the two spellings that position has
            // on a Γ plane: the reflection coefficient and the impedance it stands for. There is no
            // frequency row, because the marker is not at a frequency — it is a TARGET the user put
            // on the chart, and printing the frequency of whichever trace happens to hold it would
            // be a number about something else.
            if (m.FreePosition)
            {
                var g = new Complex(m.PositionStatic.X, m.PositionStatic.Y);
                var z0 = Z0 == Complex.Zero ? new Complex(50, 0) : Z0;
                coordinateIndices?.AddRange([1, 2]);
                var free = new List<(string, bool)> { (m.MarkerString, true), (DbFloor.Label("Γ", m.FormatComplex(g)), false) };
                foreach (var row in ReflectionRows("Z", m, g, RfHelpers.G2Z(g) * z0, z0, 0)) free.Add((row, false));
                return free;
            }

            if (IsContourTrace && ContourData is { } cd)
            {
                var lines = new List<(string, bool)> { (m.MarkerString, true) };

                var coord = new Complex(m.PositionStatic.X, m.PositionStatic.Y);

                // One row per contour trace in the plot, in placement order: a loadpull marker is
                // placed to ask "what do I get at THIS termination", and the answer is every plotted
                // metric at once, not just the trace that happens to own the marker. Every contour in
                // one plot is fitted in that plot's own plane (Γ on Smith/Polar, Z on Rect), so the
                // marker's single coordinate evaluates all of their surfaces.
                var contours = plotTraces is null
                    ? new List<Trace>()
                    : plotTraces.Where(t => t.IsContourTrace).ToList();
                if (!contours.Contains(this)) contours.Insert(0, this);
                foreach (var ct in contours)
                    lines.Add((ct.ContourMetricLine(m, coord), false));

                // Impedance is always reported — the termination in ohms is what leaves the plot and
                // goes into a matching network. Γ follows it only on a Γ plane (Smith/Polar), where it
                // is a second reading of the same point; on a Rect contour the coordinate IS the
                // impedance and a Γ row would just repeat the row above.
                // The Γ the other references and the VSWR rows read: on a Rect contour, the coordinate's against the
                // Z0 ContourImpedance uses on the Γ plane.
                var cz0 = Z0 == Complex.Zero ? new Complex(50, 0) : Z0;
                var gamma = cd.GammaPlane ? coord : RfHelpers.Z2G(coord / cz0);
                var rows = ReflectionRows("Z", m, gamma, ContourImpedance(coord), cz0, 0, coordinateIsImpedance: !cd.GammaPlane);
                coordinateIndices?.Add(lines.Count);
                lines.Add((rows[0], false));
                if (cd.GammaPlane)
                {
                    coordinateIndices?.Add(lines.Count);
                    lines.Add((DbFloor.Label("Γ", m.FormatComplex(coord)), false));
                }
                for (int r = 1; r < rows.Count; r++) lines.Add((rows[r], false));
                return lines;
            }

            if (IsHarmonicStem)
            {
                var lines = new List<(string, bool)> { (m.MarkerString, true) };
                var fline = GetStemFreqString(m);
                if (!string.IsNullOrEmpty(fline)) lines.Add((fline, false));
                lines.Add((GetStemOrderString(m), false));
                if (coordinateIndices is not null)
                    for (int index = 1; index < lines.Count; index++) coordinateIndices.Add(index);
                lines.Add((GetStemValString(m, showFilePrefix), false));
                if (m.Function == MarkerFunction.Vertical && plotTraces != null)
                    foreach (var other in plotTraces)
                        if (!Equals(other) && !other.IsAnnotation)
                            lines.Add((GetMultiMarkerLine(m, other), false));
                return lines;
            }

            if (IsCubeXMarker)
                return BuildCubeMarkerBoxLines(m, freqUnit, showFilePrefix, plotTraces, coordinateIndices);

            var standardLines = new List<(string, bool)>
            {
                (m.MarkerString,                        true),
                (m.FreqString,                          false),
                (GetMarkerValString(m, showFilePrefix), false)
            };
            coordinateIndices?.Add(1);
            if (MarkerShowsImpedance(m))
                foreach (var row in MarkerReflectionRows(m)) standardLines.Add((row, false));
            if (IsStabilityCircle)
                standardLines.Add((MuString(m), false));

            if (m.IsMulti && plotTraces != null)
                foreach (var other in plotTraces)
                    if (!Equals(other) && !other.IsAnnotation)
                        standardLines.Add((GetMultiMarkerLine(m, other), false));
            AddReferenceDeltaLines(standardLines, m, freqUnit);

            return standardLines;
        }

        public bool TrySetVisibleExtremum(Marker marker, PlotRect window, bool maximum)
        {
            if (!XIsFrequency || IsContourTrace || _lastPlotType != PlotType.Rect)
                return false;
            var points = CubeMarkerPoints(marker);
            if (points.Count == 0) return false;
            double left = Math.Min(window.Left, window.Right);
            double right = Math.Max(window.Left, window.Right);
            int best = -1;
            for (int point = 0; point < points.Count; point++)
            {
                var candidate = points[point];
                if (!float.IsFinite(candidate.X) || !float.IsFinite(candidate.Y) || candidate.X < left || candidate.X > right)
                    continue;
                if (best < 0 || (maximum ? candidate.Y > points[best].Y : candidate.Y < points[best].Y))
                    best = point;
            }
            if (best < 0) return false;
            int sample = !IsFamily && _pointSample.Count == points.Count ? _pointSample[best] : best;
            if (sample < 0) sample = ~sample;
            if (IsCubeBound)
            {
                marker.PositionStatic = MarkersResolve2D ? points[best]
                                      : new Vector2(points[best].X, IsFamily ? marker.PositionStatic.Y : 0f);
                return true;
            }
            if (Data?.Frequencies is not { } frequencies || sample >= frequencies.Length) return false;
            marker.Freq = frequencies[sample];
            return true;
        }

        public bool TryGetMarkerFrequency(Marker m, out double frequency)
        {
            frequency = double.NaN;
            if (!XIsFrequency || m.FreePosition || IsFamily) return false;
            if (!IsCubeBound)
            {
                if (Data?.Frequencies is not { Length: > 0 }) return false;
                int index = NearestFrequencyIndex(m.Freq);
                if (index < 0) return false;
                frequency = Data.Frequencies[index];
                return true;
            }
            if (_cubeXValues is not { Length: > 0 } frequencies || Points.Count == 0) return false;
            int sample = CubeMarkerSample(m).Sample;
            if (sample < 0 || sample >= frequencies.Length) return false;
            frequency = frequencies[sample];
            if (_cubeXAxisName == HarmonicAxisName && _f0ByX is { Length: > 0 })
                frequency *= _f0ByX[Math.Min(sample, _f0ByX.Length - 1)];
            return double.IsFinite(frequency);
        }

        public bool TrySetMarkerFrequency(Marker m, double newFreq, out double snappedFrequency)
        {
            snappedFrequency = double.NaN;
            if (!double.IsFinite(newFreq) || !XIsFrequency || m.FreePosition || IsFamily) return false;

            if (!IsCubeBound)
            {
                if (Data?.Frequencies is not { Length: > 0 }) return false;
                int index = NearestFrequencyIndex(newFreq);
                if (index < 0 || !double.IsFinite(Data.Frequencies[index])) return false;
                snappedFrequency = Data.Frequencies[index];
                m.Freq = snappedFrequency;
                SnapMarkerToStabilityCircle(m, index);
                return true;
            }

            if (_cubeXValues is not { Length: > 0 } frequencies || Points.Count == 0) return false;
            int bestPoint = -1;
            double bestDistance = double.PositiveInfinity;
            for (int point = 0; point < Points.Count; point++)
            {
                int sample = _pointSample.Count == Points.Count ? _pointSample[point] : point;
                if (sample < 0) sample = ~sample;
                if (sample >= frequencies.Length) continue;
                double frequency = frequencies[sample];
                if (_cubeXAxisName == HarmonicAxisName && _f0ByX is { Length: > 0 })
                    frequency *= _f0ByX[Math.Min(sample, _f0ByX.Length - 1)];
                if (!double.IsFinite(frequency)) continue;
                double distance = Math.Abs(frequency - newFreq);
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    bestPoint = point;
                    snappedFrequency = frequency;
                }
            }
            if (bestPoint < 0) return false;
            var target = Points[bestPoint];
            m.PositionStatic = MarkersResolve2D ? target : new Vector2(target.X, 0f);
            return true;
        }

        public void SetMarkerFreq(Marker m, double newFreq)
        {
            if (!IsCubeBound && !IsFamily)
                TrySetMarkerFrequency(m, newFreq, out _);
        }

        public void IncrementMarkerFreq(Marker m)
        {
            if (IsCubeBound || IsFamily) return;
            int fi = Array.FindIndex(Data.Frequencies, f => f > m.Freq);
            if (fi < 0) fi = Data.Frequencies.Length - 1;
            m.Freq = Data.Frequencies[fi];
            m.PositionStatic = new Vector2(0, 0);
            SnapMarkerToStabilityCircle(m, fi);
        }

        public void DecrementMarkerFreq(Marker m)
        {
            if (IsCubeBound || IsFamily) return;
            int fi = Array.FindLastIndex(Data.Frequencies, f => f < m.Freq);
            if (fi < 0) fi = 0;
            m.Freq = Data.Frequencies[fi];
            m.PositionStatic = new Vector2(0, 0);
            SnapMarkerToStabilityCircle(m, fi);
        }

        /// <summary>
        /// Moves a Rect-plot marker to the next x-axis sample: <paramref name="direction"/> &gt; 0 steps to
        /// the next HIGHER x (Up/Right arrow), &lt; 0 to the next lower (Down/Left). Stepping is done in
        /// ascending display-x order, so spectral axes (harmonic, mixIndex) step in <em>frequency</em> — the
        /// products are stored in lattice order, not sorted. Network/SNP traces step along the frequency axis.
        /// On Smith / Polar the marker walks the locus in the order of the cube's own x samples — frequency
        /// for an S-parameter — and a network trace steps its frequency as it does on Rect (R-dfr26-6-4).
        /// Returns true if the marker actually moved (false at an axis end, for a contour, or for a family
        /// on a complex plane, whose markers are not resolved in two dimensions).
        /// </summary>
        public bool StepMarkerAlongX(Marker m, int direction)
        {
            // A freely-placed marker is where it was put, not a reading of this trace (Marker.FreePosition).
            if (direction == 0 || IsContourTrace || m.FreePosition) return false;
            if (IsComplexPlanePlot && IsCubeBound && !MarkersResolve2D) return false;

            // ── Cube-bound traces: normal sweep X, mixIndex spectra, harmonic stems, and families ──
            if (IsCubeBound)
            {
                if (!IsCubeXMarker && !IsHarmonicStem) return false;   // scalar/contour cube — no x to step
                var pts = CubeMarkerPoints(m);                          // the marker's bound curve's samples
                if (pts.Count < 2) return false;

                // A point cloud has no X order to step in; it steps through its samples in the order they were given.
                if (MarkersResolve2D && IsPointCloud)
                {
                    int next = CubeMarkerIndex(m) + direction;
                    if (next < 0 || next >= pts.Count) return false;
                    m.PositionStatic = pts[next];
                    return true;
                }

                // A Smith or Polar locus: Points are (Re, Im), so rank them by the x sample each one
                // stands on. A whole-plane pattern's back branch carries the negated angle, which is
                // the order it is drawn in.
                if (MarkersResolve2D)
                {
                    var key = new double[pts.Count];
                    bool mapped = _pointSample.Count == pts.Count && _cubeXValues is not null;
                    for (int i = 0; i < key.Length; i++)
                    {
                        if (!mapped) { key[i] = i; continue; }
                        int s = _pointSample[i];
                        double x = _cubeXValues![s < 0 ? ~s : s];
                        key[i] = s < 0 ? -x : x;
                    }
                    var byKey = new int[pts.Count];
                    for (int i = 0; i < byKey.Length; i++) byKey[i] = i;
                    Array.Sort(byKey, (a, b) => key[a] != key[b] ? key[a].CompareTo(key[b]) : a.CompareTo(b));

                    int cur = CubeMarkerIndex(m);
                    int at  = Array.IndexOf(byKey, cur) + direction;
                    if (at < 0 || at >= byKey.Length) return false;   // at an end — no wrap
                    m.PositionStatic = pts[byKey[at]];
                    return true;
                }

                // Rank the samples by ascending display-x. Points[i].X is the marker-space x for both
                // cube-X and stem traces (SnapToStem/SnapToCubeMarker both store Points[i].X), so a
                // mixIndex spectrum — whose values are folded freqs in lattice order — steps by frequency.
                var order = new int[pts.Count];
                for (int i = 0; i < order.Length; i++) order[i] = i;
                Array.Sort(order, (a, b) => pts[a].X.CompareTo(pts[b].X));

                // Current rank = the sample nearest the marker's stored x.
                int curRank = 0; float best = float.PositiveInfinity;
                for (int r = 0; r < order.Length; r++)
                {
                    float d = Math.Abs(pts[order[r]].X - m.PositionStatic.X);
                    if (d < best) { best = d; curRank = r; }
                }

                int nextRank = curRank + direction;
                if (nextRank < 0 || nextRank >= order.Length) return false;   // at an end — no wrap

                // target is an exact sample on the bound curve, so store its X directly (matches the
                // index lookups in CubeMarkerIndex / FindStemIndex) and keep the family curve index.
                var target = pts[order[nextRank]];
                m.PositionStatic = MarkersResolve2D ? target : new Vector2(target.X, IsFamily ? m.PositionStatic.Y : 0f);
                return true;
            }

            // ── Network/SNP traces: step along the (ascending) frequency axis ──
            if (Data is null || Data.Frequencies.Length < 2) return false;
            double before = m.Freq;
            if (direction > 0) IncrementMarkerFreq(m); else DecrementMarkerFreq(m);
            return m.Freq != before;
        }

        public void SnapMarkerToStabilityCircle(Marker m, int freqIndex)
        {
            if (!IsStabilityCircle) return;
            var nearest = FindNearestPointOnStabilityCircle(m.PositionStatic, freqIndex);
            if (nearest.HasValue) m.PositionStatic = nearest.Value;
        }

        // ---- Equality ---------------------------------------------------

        public override bool Equals(object? obj) => obj is Trace t && t.Id == Id;
        public override int  GetHashCode()        => Id.GetHashCode();

        public bool SameElement(Trace other) =>
            Row == other.Row && Col == other.Col && Derived == other.Derived;

        // ---- Private helpers --------------------------------------------

        private static double Dist(Vector2 a, Vector2 b)
        {
            float dx = a.X - b.X, dy = a.Y - b.Y;
            return Math.Sqrt(dx * dx + dy * dy);
        }

        /// <summary>The index of the point nearest <paramref name="query"/> — in canvas pixels when <paramref name="tf"/> is
        /// given, else in world units — and that distance; −1 when no point is finite.</summary>
        private int NearestPoint2D(IReadOnlyList<Vector2> pts, Vector2 query, TransformSet? tf, out double distance)
        {
            int best = -1;
            distance = double.PositiveInfinity;
            var q = tf is { } t ? t.ToCanvas(query.X, query.Y, Slot) : default;
            for (int i = 0; i < pts.Count; i++)
            {
                if (!float.IsFinite(pts[i].X) || !float.IsFinite(pts[i].Y)) continue;
                double d;
                if (tf is { } t2)
                {
                    var c = t2.ToCanvas(pts[i].X, pts[i].Y, Slot);
                    d = Math.Sqrt((c.X - q.X) * (c.X - q.X) + (c.Y - q.Y) * (c.Y - q.Y));
                }
                else d = Dist(query, pts[i]);
                if (d < distance) { distance = d; best = i; }
            }
            return best;
        }
    }
}
