// Single source of symbol geometry for all built-in symbol kinds.
// 2-terminal symbols (R/L/C/V/Tone/Term/GND) are VERTICAL: pins (0,∓200), leads on x=0.
// Box symbols (FET/ZPort/Sdd/Generic) stay HORIZONTAL: ports left/right.
// Geometry spec: docs/design/standard-library-symbols.md
//
// Framework-free — no Skia / Avalonia references.

using System.Collections.Generic;
using System.Linq;
using CircuitRF.Core.Matching;

using CircuitRF.Design.Symbol;
namespace CircuitRF.Design.Schematic;

// `CircuitRF.Design.Symbol` is BOTH a namespace and, inside it, the type `Symbol`
// (SymbolModel.cs). From a sibling `CircuitRF.Design.*` namespace, C# name lookup finds the
// NAMESPACE first (spec 7.8.1 checks "is I the name of a namespace in N" before any
// using-alias), so bare `Symbol` is CS0118 here and no compilation-unit `using` can fix it.
// A using-alias placed INSIDE the namespace declaration is checked while N is still this
// namespace, and does. See src/Design/RESOLVED.md.
using Symbol = global::CircuitRF.Design.Symbol.Symbol;

/// <summary>
/// Single source of symbol geometry for all built-in symbol kinds.
/// Every consumer (renderer, ComputeGlyphBb, ghost preview) reads Primitives(kind[, portCount]).
/// SDD and ZPort use an N-aware body that grows with port count — pass portCount for correct geometry.
/// </summary>
public static class BuiltInSymbols
{
    // ── Font sizes (compile-time consts — safe to reference from field initializers) ──
    /// <summary>Font size for the +/− polarity marks on 2-terminal sources/terminations.</summary>
    public const double PolarityFontSize = 36.0;
    /// <summary>
    /// Font size for the port-number labels every dynamic symbol carries — SDD/ZPort's "1+"/"2−",
    /// SnP's "1".."N" and "Ref". In symbol-local units, where one schematic grid square is 100 and
    /// an SDD body is 180 tall, so the previous 10 rendered at roughly a twentieth of the body:
    /// legible only when zoomed well in, on the ONE label that says which lead is which. Raised on
    /// owner request. The bodies are 180–200 wide and the labels are inset 15–20 from the edge, so
    /// even a three-character "10+" clears the opposite edge comfortably; the tightest vertical
    /// case is SnP at Tight pitch, whose pins are a full grid square (100) apart.
    /// </summary>
    public const double SddPortLabelFontSize = 18.0;
    /// <summary>
    /// Font size for the port labels inside an SnP box (and the EM Field Data and Deembed blocks built on it): a quarter
    /// larger than <see cref="SddPortLabelFontSize"/>, because a Touchstone block's numbers were the ones still too small to
    /// read zoomed out. The one place to change it. At Tight pitch the pins are 100 apart, so up to ~40 still clears.
    /// </summary>
    public const double SnpPortLabelFontSize = SddPortLabelFontSize * 1.25;
    /// <summary>
    /// Font size for the mixer's RF/LO/IF port names. Larger than
    /// <see cref="SddPortLabelFontSize"/> because these sit OUTSIDE the body, on the leads, where
    /// there is room — and because they carry more weight than a port number does: the mixer's
    /// three leads are not interchangeable, and a reader who connects the wrong one gets a circuit
    /// that solves and is wrong.
    /// </summary>
    public const double MixerPortFontSize = 30.0;
    /// <summary>Font size for the "VAR" body label.</summary>
    public const double VarLabelFontSize = 48.0;

    // ── Static caches — built once at first access ────────────────────────────

    private static readonly Symbol _resistor     = BuildResistor();
    private static readonly Symbol _inductor     = BuildInductor();
    private static readonly Symbol _capacitor    = BuildCapacitor();
    private static readonly Symbol _srlc         = BuildSrlc();
    private static readonly Symbol _prlc         = BuildPrlc();
    private static readonly Symbol _srl          = BuildSrl();
    private static readonly Symbol _src          = BuildSrc();
    private static readonly Symbol _slc          = BuildSlc();
    private static readonly Symbol _prl          = BuildPrl();
    private static readonly Symbol _prc          = BuildPrc();
    private static readonly Symbol _plc          = BuildPlc();
    private static readonly Symbol _vdcSrc       = BuildVdc();
    private static readonly Symbol _toneSrc      = BuildToneSource();
    private static readonly Symbol _iToneSrc     = BuildCurrentToneSource();
    private static readonly Dictionary<SymbolKind, Symbol> _waveSrc = BuildWaveformSources();
    private static readonly Symbol _idcSrc       = BuildIdc();
    private static readonly Symbol _inoiseSrc    = BuildInoise();
    private static readonly Symbol _vnoiseSrc    = BuildVnoise();
    private static readonly Symbol _vswitch      = BuildVSwitch();
    private static readonly Symbol _vccs         = BuildVccs();
    private static readonly Symbol _vcvs         = BuildVcvs();
    private static readonly Symbol _cccs         = BuildCccs();
    private static readonly Symbol _ccvs         = BuildCcvs();
    private static readonly Symbol _opAmp        = BuildOpAmp(supplies: false);
    private static readonly Symbol _opAmp5       = BuildOpAmp(supplies: true);
    private static readonly Symbol _transformer  = BuildTransformer();
    private static readonly Symbol _mixer        = BuildMixer();
    private static readonly Symbol _mixerD       = BuildMixerD();
    private static readonly Symbol _ground       = BuildGround();
    private static readonly Symbol _term         = BuildTerm();
    private static readonly Symbol _pin          = BuildPin();
    private static readonly Symbol _iprobe       = BuildIProbe();
    private static readonly Symbol _vprobe       = BuildVProbe();
    private static readonly Symbol _initc        = BuildInitC();
    private static readonly Symbol _wsprobe      = BuildWSProbe();
    private static readonly Symbol _oscprobe     = BuildOscProbe();
    private static readonly Symbol _var          = BuildVar();
    private static readonly Symbol _meas         = BuildMeas();
    private static readonly Symbol _generic      = BuildGeneric();
    private static readonly Symbol _p1Tone       = BuildP1Tone();
    private static readonly Symbol _modSource    = BuildModSource();
    private static readonly Symbol _nonlinearC   = BuildNonlinearC();
    private static readonly Symbol _mutual        = BuildMutual();
    private static readonly Symbol _tline         = BuildTline();
    private static readonly Symbol _cline         = BuildCLine();
    private static readonly Symbol _mcline        = BuildMCLine();
    private static readonly Symbol _bcline        = BuildBCLine();
    private static readonly Symbol _mbcline       = BuildMBCLine();
    private static readonly Symbol _match         = BuildMatch();
    private static readonly Symbol _tuner         = BuildTuner();
    private static readonly Symbol _sourceTuner   = BuildSourceTuner();
    private static readonly Symbol _loadTuner     = BuildLoadTuner();
    private static readonly Symbol _mlin          = BuildMlin();
    private static readonly Symbol _cpwg          = BuildCpwg();
    private static readonly Symbol _slin          = BuildSlin();
    private static readonly Symbol _cpw           = BuildCpw();
    private static readonly Symbol _coax          = BuildCoax();
    private static readonly Symbol _sclin         = BuildSidePair(SymbolKind.Sclin);
    private static readonly Symbol _gsclin        = BuildSidePair(SymbolKind.Gsclin);
    private static readonly Symbol _gslin         = BuildGslin();
    private static readonly Symbol _cpwgclin      = BuildSidePair(SymbolKind.Cpwgclin);
    private static readonly Symbol _cpwclin       = BuildSidePair(SymbolKind.Cpwclin);
    private static readonly Symbol _mbend         = BuildMBend();
    private static readonly Symbol _mcurve        = BuildMCurve();
    private static readonly Symbol _mmiter        = BuildMMiter();
    private static readonly Symbol _mgap          = BuildMGap();
    private static readonly Symbol _mtee          = BuildMTee();
    private static readonly Symbol _mcross        = BuildMCross();
    private static readonly Symbol _mtaper        = BuildMtaper();
    private static readonly Symbol _mklopf        = BuildMklopf();
    private static readonly Symbol _via           = BuildVia();
    private static readonly Symbol[] _bumps = [BuildBump(1), BuildBump(2), BuildBump(3)];
    private static readonly Symbol _viaGnd        = BuildViaGnd();
    private static readonly Symbol _testPad       = BuildTestPad();
    private static readonly Symbol _gsgPad        = BuildGsgPad();
    private static readonly Symbol _mwpd          = BuildMwpd();
    private static readonly Symbol _mblc          = BuildMblc();
    private static readonly Symbol _mrrc          = BuildMrrc();
    private static readonly Symbol _mrrcCoupled   = BuildMrrcCoupled();
    private static readonly Symbol _mclc          = BuildMclc();
    private static readonly Symbol _midc          = BuildMidc();
    private static readonly Symbol _mcbl          = BuildMcbl();
    private static readonly Symbol _mgpd          = BuildMgpd();
    private static readonly Symbol _mtpd          = BuildMtpd();
    private static readonly Symbol _mcrc          = BuildMcrc();
    private static readonly Symbol _mclcTandem    = BuildMclcTandem();
    private static readonly Symbol _msps          = BuildMsps();
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, Symbol> _midcCache = new();
    private static readonly Symbol _mdly          = BuildMdly();
    private static readonly Symbol _mimCap        = BuildMimCap();
    private static readonly Symbol _spiral        = BuildSpiral();
    private static readonly Symbol _octSpiral     = BuildOctSpiral();
    private static readonly Symbol _tfr           = BuildTfr();
    private static readonly Symbol _airbridge     = BuildAirbridge();
    private static readonly Symbol _termG         = BuildTermG();
    private static readonly Symbol _diode         = BuildDiode();
    private static readonly Symbol _fet           = BuildFet(nChannel: true);
    private static readonly Symbol _pfet          = BuildFet(nChannel: false);
    private static readonly Symbol _composedFet   = BuildComposedFet();
    private static readonly Symbol _jfetN         = BuildJfet(nChannel: true);
    private static readonly Symbol _jfetP         = BuildJfet(nChannel: false);
    private static readonly Symbol _igbtN         = BuildIgbt(nChannel: true);
    private static readonly Symbol _igbtP         = BuildIgbt(nChannel: false);
    private static readonly Symbol _bead          = BuildBead();
    private static readonly Symbol _vdmosN        = BuildVdmos(nChannel: true);
    private static readonly Symbol _vdmosP        = BuildVdmos(nChannel: false);
    private static readonly Symbol _mosN          = BuildMos(nChannel: true);
    private static readonly Symbol _mosP          = BuildMos(nChannel: false);
    private static readonly Symbol _bjtNpn        = BuildBjt(npn: true);
    private static readonly Symbol _bjtPnp        = BuildBjt(npn: false);

    // ── System blocks (brief-sys-1) ───────────────────────────────────────────
    // Six are fixed and cached once here; the other four vary per instance and are cached per
    // variant beside the Match cache below.
    private static readonly Symbol _balun         = BuildBalun();
    private static readonly Symbol _amp           = BuildAmp();
    private static readonly Symbol _coupler       = BuildCoupler(SymbolKind.Coupler);
    private static readonly Symbol _hybrid90      = BuildCoupler(SymbolKind.Hybrid90);
    private static readonly Symbol _hybrid180     = BuildCoupler(SymbolKind.Hybrid180);
    private static readonly Symbol _atten         = BuildAtten();
    private static readonly Symbol _delay        = BuildDelay();
    private static readonly Symbol _propagationChannel = BuildPropagationChannel();
    private static readonly Symbol _phaseShifter = BuildPhaseShifter();
    private static readonly Symbol _duplexer      = BuildDuplexer();

    // Per-N cache for variadic box symbols (SDD and ZPort share body geometry).
    // Concurrent (EMB-5 R-emb5-1): `circuitrf serve` checks and renders on several threads at once, and a plain
    // Dictionary written by two of them can corrupt itself. Two threads building one variant at once is harmless —
    // the glyph is a pure function of its key.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, Symbol> _sddCache   = new();
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, Symbol> _zportCache = new();
    // SnP cache key: (n, refNode, cfg, pitch)
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(int, bool, SnpPinConfig, SnpPitch), Symbol> _snpCache = new();
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, Symbol> _verilogACache = new();
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, Symbol> _combinerCache = new();
    // MWPD per section count above one (one section is _mwpd), keyed by N; Primitives takes its PIN count.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, Symbol> _mwpdCache = new();
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, Symbol> _mclineNCache = new();
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, Symbol> _mbpdCache = new();
    // MLAD per via-pin count, keyed by that count; Primitives takes its PIN count (2 + the shorted stub arms).
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, Symbol> _mladCache = new();
    // MSHAPE per pin count.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, Symbol> _mshapeCache = new();
    // MCLA per pin count (1, 2 and its end pins).
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, Symbol> _mclaCache = new();
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<CircuitRF.Core.Devices.Microstrip.LumpedTopology, Symbol>
        _lumpedCache = new();
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<PhasedArrayGlyph, Symbol> _phasedArrayCache = new();
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<RadialStubGlyph, Symbol> _radialStubCache = new();
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<BondPadGlyph, Symbol> _bondPadCache = new();
    // Tuner-family cache key: (kind, showBias) — per-instance bias-branch variant.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(SymbolKind, bool), Symbol> _tunerCache = new();
    // Match cache key: (form, bandCount) — per-instance glyph variant (match.md §8.4).
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(NetworkForm, int), Symbol> _matchCache = new();
    // The four DYNAMIC system glyphs, cached per variant exactly as Match is: a circulator shows
    // which way it turns, a switch shows the position it is set to, and a filter shows what it
    // passes. Each is small and closed, so the whole variant set is built at most once.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<CirculatorDirection, Symbol> _circulatorCache = new();
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<SwitchState, Symbol>        _switchCache      = new();
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<SwitchThrow, Symbol>        _switchDCache     = new();
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<NetworkForm, Symbol>        _filterCache      = new();

    /// <summary>
    /// Returns the primitive list for a built-in symbol kind.
    /// For SDD/ZPort: uses the default portCount=2. Prefer the portCount overload.
    /// </summary>
    public static Symbol Primitives(SymbolKind kind) => Primitives(kind, SymbolPortDefs.DefaultPortCount(kind));

    /// <summary>
    /// Returns the primitive list for a built-in symbol kind.
    /// For SDD/ZPort: builds an N-aware rounded-rect body sized to the pin span.
    /// portCount is ignored for other kinds.
    /// </summary>
    public static Symbol Primitives(SymbolKind kind, int portCount)
    {
        // A resistive pad: its form's box by its pin count (SymbolPortDefs.Lumped). A lumped MWPD, MBLC, MRRC or MCBL is
        // drawn per instance (EditableComponent.InstanceGlyph), since its count alone does not name it.
        if (SymbolPortDefs.Lumped(kind, portCount) is { } lumped) return PrimitivesForLumped(kind, lumped);
        switch (kind)
        {
            case SymbolKind.ZPort:
            {
                int n = portCount > 0 ? portCount : 2;
                if (!_zportCache.TryGetValue(n, out var sym))
                    _zportCache[n] = sym = BuildSddVariadicSymbol(SymbolKind.ZPort, n);
                return sym;
            }
            case SymbolKind.Sdd:
            {
                int n = portCount > 0 ? portCount : 2;
                if (!_sddCache.TryGetValue(n, out var sym))
                    _sddCache[n] = sym = BuildSddVariadicSymbol(SymbolKind.Sdd, n);
                return sym;
            }
            case SymbolKind.Snp:
            {
                int n = portCount > 0 ? portCount : 2;
                return PrimitivesForSnp(n, refNode: false, cfg: SnpPinConfig.Standard, pitch: SnpPitch.Loose);
            }
            case SymbolKind.EmFieldData:
                return PrimitivesForEmFieldData(portCount > 0 ? portCount : 2, null);
            case SymbolKind.Deembed:
                return PrimitivesForDeembed(portCount > 0 ? portCount : 2, refNode: false, SnpPinConfig.SplitLR, SnpPitch.Loose);
            case SymbolKind.VerilogA:
            {
                int n = portCount > 0 ? portCount : 2;
                if (!_verilogACache.TryGetValue(n, out var sym))
                    _verilogACache[n] = sym = BuildVerilogASymbol(n);
                return sym;
            }
            // SpiceModel answers here with the UNCONFIGURED glyph, the same contract the four
            // dynamic system blocks keep: a caller with no instance to ask — the palette tile, the
            // placement ghost, a documentation figure — still gets a real drawing. A PLACED instance
            // never reaches this: its symbol comes from the file, through
            // SpiceModelSymbolProvider, by way of the ordinary external-symbol-reference path.
            case SymbolKind.SpiceModel:
                return SpiceModelSymbolProvider.UnconfiguredSymbol(SnpPinConfig.Standard, SnpPitch.Loose);
            case SymbolKind.Resistor:   return _resistor;
            case SymbolKind.Inductor:   return _inductor;
            case SymbolKind.Capacitor:  return _capacitor;
            case SymbolKind.Srlc:       return _srlc;
            case SymbolKind.Prlc:       return _prlc;
            case SymbolKind.Srl:        return _srl;
            case SymbolKind.Src:        return _src;
            case SymbolKind.Slc:        return _slc;
            case SymbolKind.Prl:        return _prl;
            case SymbolKind.Prc:        return _prc;
            case SymbolKind.Plc:        return _plc;
            case SymbolKind.NonlinearC: return _nonlinearC;
            case SymbolKind.Mutual:     return _mutual;
            case SymbolKind.Tline:      return _tline;
            case SymbolKind.CLine:      return _cline;
            case SymbolKind.MCLine:     return _mcline;
            case SymbolKind.BCLine:     return _bcline;
            case SymbolKind.MBCLine:    return _mbcline;
            case SymbolKind.MCLineN:
                return _mclineNCache.GetOrAdd(CircuitRF.Core.Devices.MicrostripMultiLineModel.StripsForPinCount(portCount),
                                              BuildMCLineN);
            case SymbolKind.Mcla:
                return _mclaCache.GetOrAdd(portCount >= 2 ? portCount : CircuitRF.Core.Devices.Microstrip.CoupledArrayPlan.DefaultPinCount,
                                           BuildMcla);
            case SymbolKind.Match:      return _match;
            case SymbolKind.Mlin:       return _mlin;
            case SymbolKind.Cpwg:       return _cpwg;
            case SymbolKind.Slin:       return _slin;
            case SymbolKind.Cpw:        return _cpw;
            case SymbolKind.Coax:       return _coax;
            case SymbolKind.Sclin:      return _sclin;
            case SymbolKind.Gslin:      return _gslin;
            case SymbolKind.Gsclin:     return _gsclin;
            case SymbolKind.Cpwgclin:   return _cpwgclin;
            case SymbolKind.Cpwclin:    return _cpwclin;
            case SymbolKind.MBend:      return _mbend;
            case SymbolKind.MCurve:     return _mcurve;
            case SymbolKind.MMiter:     return _mmiter;
            case SymbolKind.MGap:       return _mgap;
            case SymbolKind.MRadial:    return PrimitivesForRadialStub(RadialStubGlyph.Default);
            case SymbolKind.MShape:     return _mshapeCache.GetOrAdd(Math.Max(0, portCount), BuildMShape);
            case SymbolKind.MTee:       return _mtee;
            case SymbolKind.MCross:     return _mcross;
            case SymbolKind.Mtaper:     return _mtaper;
            case SymbolKind.Mklopf:     return _mklopf;
            case SymbolKind.Via:        return _via;
            case SymbolKind.Bump:       return _bumps[0];
            case SymbolKind.Bumps:      return PrimitivesForBumps(BumpsFrame.Default);
            case SymbolKind.ViaGnd:     return _viaGnd;
            case SymbolKind.TestPad:    return _testPad;
            case SymbolKind.GsgPad:     return _gsgPad;
            case SymbolKind.BondPad:    return PrimitivesForBondPad(BondPadGlyph.Default);
            case SymbolKind.Package:    return PrimitivesForPackage(PackageTypes.Default);
            case SymbolKind.Mwpd:
            {
                int n = CircuitRF.Core.Devices.Microstrip.WilkinsonPlan.SectionsForPinCount(portCount);
                return n == 1 ? _mwpd : _mwpdCache.GetOrAdd(n, BuildMwpd);
            }
            case SymbolKind.Mblc:       return _mblc;
            case SymbolKind.Mrrc:       return portCount == 6 ? _mrrcCoupled : _mrrc;
            case SymbolKind.Mclc:       return portCount == 8 ? _mclcTandem : _mclc;
            case SymbolKind.Midc:
            {
                int n = CircuitRF.Core.Devices.Microstrip.LangePlan.FingersForPinCount(portCount);
                return n == 4 ? _midc : _midcCache.GetOrAdd(n, BuildMidc);
            }
            case SymbolKind.Mcbl:       return _mcbl;
            case SymbolKind.Mgpd:       return _mgpd;
            case SymbolKind.Mbpd:
                return _mbpdCache.GetOrAdd(CircuitRF.Core.Devices.Microstrip.BagleyPlan.WaysForPinCount(portCount), BuildMbpd);
            case SymbolKind.Mtpd:       return _mtpd;
            case SymbolKind.Mcrc:       return _mcrc;
            case SymbolKind.Mlad:       return _mladCache.GetOrAdd(Math.Max(0, portCount - 2), BuildMlad);
            case SymbolKind.Msps:       return _msps;
            case SymbolKind.Mdly:       return _mdly;
            case SymbolKind.MimCap:     return _mimCap;
            case SymbolKind.Spiral:     return _spiral;
            case SymbolKind.OctSpiral:  return _octSpiral;
            case SymbolKind.Tfr:        return _tfr;
            case SymbolKind.Airbridge:  return _airbridge;
            case SymbolKind.Vdc:        return _vdcSrc;
            case SymbolKind.ToneSource: return _toneSrc;
            case SymbolKind.CurrentToneSource: return _iToneSrc;
            case SymbolKind.Idc:        return _idcSrc;
            case SymbolKind.Inoise:     return _inoiseSrc;
            case SymbolKind.Vnoise:     return _vnoiseSrc;
            case SymbolKind.VSwitch:    return _vswitch;
            case SymbolKind.VPulse or SymbolKind.VPwl or SymbolKind.VExp or SymbolKind.VSffm or SymbolKind.VExpr
              or SymbolKind.IPulse or SymbolKind.IPwl or SymbolKind.IExp or SymbolKind.ISffm or SymbolKind.IExpr:
                return _waveSrc[kind];
            case SymbolKind.Vccs:       return _vccs;
            case SymbolKind.Vcvs:       return _vcvs;
            case SymbolKind.Cccs:       return _cccs;
            case SymbolKind.Ccvs:       return _ccvs;
            case SymbolKind.OpAmp:      return _opAmp;
            case SymbolKind.OpAmp5:     return _opAmp5;
            case SymbolKind.Transformer: return _transformer;
            case SymbolKind.Mixer:      return _mixer;
            case SymbolKind.MixerD:     return _mixerD;
            case SymbolKind.Balun:      return _balun;
            case SymbolKind.Amp:        return _amp;
            case SymbolKind.Coupler:    return _coupler;
            case SymbolKind.Hybrid90:   return _hybrid90;
            case SymbolKind.Hybrid180:  return _hybrid180;
            case SymbolKind.Atten:      return _atten;
            case SymbolKind.Delay:      return _delay;
            case SymbolKind.PropagationChannel: return _propagationChannel;
            case SymbolKind.PhaseShifter: return _phaseShifter;
            case SymbolKind.Duplexer:   return _duplexer;
            case SymbolKind.Combiner:   return _combinerCache.GetOrAdd(Math.Max(2, portCount), BuildCombiner);
            case SymbolKind.PhasedArray: return PrimitivesForPhasedArray(NoInstanceGlyph(portCount));
            // The four dynamic ones answer here with their DEFAULT variant — the same contract
            // Match keeps, so a caller that has no instance to ask (the palette tile, the ghost
            // preview, the documentation figure) still gets a real drawing.
            case SymbolKind.Circulator: return PrimitivesForCirculator(CirculatorDirection.CW);
            case SymbolKind.Switch:     return PrimitivesForSwitch(SwitchState.On);
            case SymbolKind.SwitchD:    return PrimitivesForSwitchD(SwitchThrow.T1);
            case SymbolKind.Filter:     return PrimitivesForFilter(NetworkForm.Bandpass);
            case SymbolKind.Ground:     return _ground;
            case SymbolKind.Term:       return _term;
            case SymbolKind.Pin:        return _pin;
            case SymbolKind.IProbe:     return _iprobe;
            case SymbolKind.VProbe:     return _vprobe;
            case SymbolKind.InitC:      return _initc;
            case SymbolKind.WSProbe:    return _wsprobe;
            case SymbolKind.OscProbe:   return _oscprobe;
            case SymbolKind.Var:        return _var;
            case SymbolKind.Meas:       return _meas;
            case SymbolKind.P1Tone:     return _p1Tone;
            case SymbolKind.PnTone:     return _p1Tone;   // shares P1Tone's glyph (multi-tone variant)
            case SymbolKind.ModSource:  return _modSource;
            case SymbolKind.Tuner:       return _tuner;
            case SymbolKind.SourceTuner: return _sourceTuner;
            case SymbolKind.LoadTuner:   return _loadTuner;
            case SymbolKind.TermG:       return _termG;
            case SymbolKind.Diode:       return _diode;
            // All five FET laws share ONE glyph: the topology really is identical and only the
            // drain-current equation differs, which the type label below the symbol already names.
            // Drawing five near-identical triangles-and-bars would imply a difference the schematic
            // cannot show. Same reasoning as PnTone reusing P1Tone's glyph.
            case SymbolKind.FetCurtice:
            case SymbolKind.FetCurticeCubic:
            case SymbolKind.FetStatz:
            case SymbolKind.FetMaterka:
            case SymbolKind.FetAngelov:
                                         return _fet;
            // A composed FET: the same glyph, and its thermal pin (brief-modelcomposer-9 R-mc9-2).
            case SymbolKind.ComposedFET: return _composedFet;
            // The p-channel laws share one glyph with each other and none with the n-channel ones:
            // the gate arrow is the only thing on the drawing that says which channel this is.
            case SymbolKind.PFetCurtice:
            case SymbolKind.PFetStatz:
            case SymbolKind.PFetMaterka: return _pfet;
            // The two BJT polarities do NOT share a glyph, unlike the five FET laws above. The
            // emitter arrow is the only thing that distinguishes an n-p-n from a p-n-p on a
            // schematic, and it is the first thing a reader looks for.
            // The two MOS levels share one glyph per CHANNEL, and the two channels do not share
            // with each other. Same split, same reasons, as the families above: the topology is
            // identical across levels and the type label names the law, while the bulk arrow is the
            // only thing on the drawing that says which channel this is.
            // The two JFET channels do not share a glyph either, and for the same reason: the
            // gate arrow is the only thing on the drawing that says which one this is.
            case SymbolKind.JfetN:       return _jfetN;
            case SymbolKind.JfetP:       return _jfetP;
            case SymbolKind.IgbtN:       return _igbtN;
            case SymbolKind.IgbtP:       return _igbtP;
            case SymbolKind.Bead:        return _bead;
            case SymbolKind.VdmosN:      return _vdmosN;
            case SymbolKind.VdmosP:      return _vdmosP;
            case SymbolKind.Mos1N:
            case SymbolKind.Mos3N:       return _mosN;
            case SymbolKind.Mos1P:
            case SymbolKind.Mos3P:       return _mosP;
            case SymbolKind.BjtNpn:      return _bjtNpn;
            case SymbolKind.BjtPnp:      return _bjtPnp;
            default:                    return _generic;
        }
    }

    // ── Line helpers ──────────────────────────────────────────────────────────

    private static LinePrimitive L(double x1, double y1, double x2, double y2,
                                   SymbolColorRole role = SymbolColorRole.SymbolLine)
        => new(role, SymbolStrokeTier.Normal, x1, y1, x2, y2);

    // ── Curve / shape helpers ─────────────────────────────────────────────────

    private static ArcPrimitive A(double cx, double cy, double r,
                                   double startDeg, double sweepDeg)
        => new() { ColorRole  = SymbolColorRole.SymbolLine,
                   StrokeTier = SymbolStrokeTier.Normal,
                   Cx = cx, Cy = cy, R = r,
                   StartDeg = startDeg, SweepDeg = sweepDeg };

    private static CirclePrimitive Circ(double cx, double cy, double r, bool filled = false,
                                        SymbolStrokeTier tier = SymbolStrokeTier.Normal)
        => new() { ColorRole  = SymbolColorRole.SymbolLine,
                   StrokeTier = tier,
                   Cx = cx, Cy = cy, R = r, Filled = filled };

    private static QuadCurvePrimitive QC(double p0x, double p0y,
                                          double ctrlX, double ctrlY,
                                          double p2x, double p2y)
        => new() { ColorRole  = SymbolColorRole.SymbolLine,
                   StrokeTier = SymbolStrokeTier.Normal,
                   P0X = p0x, P0Y = p0y, CtrlX = ctrlX, CtrlY = ctrlY,
                   P2X = p2x, P2Y = p2y };

    private static RoundedRectPrimitive RRect(double cx, double cy,
                                               double w, double h, double radius)
        => new() { ColorRole  = SymbolColorRole.SymbolLine,
                   StrokeTier = SymbolStrokeTier.Normal,
                   Cx = cx, Cy = cy, W = w, H = h, Radius = radius };

    private static PolygonPrimitive Poly(bool filled, params double[] xyPairs)
    {
        var pg = new PolygonPrimitive
        {
            ColorRole  = SymbolColorRole.SymbolLine,
            StrokeTier = SymbolStrokeTier.Normal,
            Filled     = filled,
        };
        for (int i = 0; i + 1 < xyPairs.Length; i += 2)
            pg.Points.Add([xyPairs[i], xyPairs[i + 1]]);
        return pg;
    }

    private static PolylinePrimitive PLine(params double[] xyPairs)
    {
        var pl = new PolylinePrimitive
        {
            ColorRole  = SymbolColorRole.SymbolLine,
            StrokeTier = SymbolStrokeTier.Normal,
        };
        for (int i = 0; i + 1 < xyPairs.Length; i += 2)
            pl.Points.Add([xyPairs[i], xyPairs[i + 1]]);
        return pl;
    }

    private static SinePrimitive Sine(double cx, double cy,
                                       double amp, double cycles, double length,
                                       SineAxis axis)
        => new() { ColorRole  = SymbolColorRole.SymbolLine,
                   StrokeTier = SymbolStrokeTier.Normal,
                   Cx = cx, Cy = cy, Amp = amp, Cycles = cycles,
                   Length = length, Axis = axis };

    /// <summary>
    /// A built-in symbol's text. <b><c>ForceReadable</c> is ON by default here</b> — every built-in
    /// label is a WORD to be read ("1", "2", "Ref", "VAR", "d+"), never a mark whose orientation
    /// carries meaning, so a rotated instance must keep it right side up rather than spinning it
    /// rigidly (owner, 2026-08-26 — an SnP rotated 180 degrees rendered its port numbers upside
    /// down; SDD, ZPort and the generic device box all had it too, since all four share this helper).
    ///
    /// <para>The flip is 180 degrees about the text's OWN box centre, so nothing moves: a label
    /// stays at the body edge it was authored against, which after a 180 degree instance rotation is
    /// the edge its port has moved to. The <c>+</c>/<c>−</c> polarity marks pass through it
    /// unchanged, both being symmetric under that flip.</para>
    ///
    /// <para>Authored <c>.csym</c> text is NOT touched — <c>ForceReadable</c> stays per-primitive and
    /// off by default there, because a symbol's author may have meant the rotation. The symbol editor
    /// shows the literal authored orientation either way.</para>
    /// </summary>
    private static TextPrimitive Txt(string content, double ax, double ay,
                                      double fontSize = 12,
                                      SymbolTextAlign align = SymbolTextAlign.Center,
                                      SymbolTextVAlign vAlign = SymbolTextVAlign.Middle,
                                      SymbolColorRole colorRole = SymbolColorRole.SymbolLine,
                                      bool forceReadable = true,
                                      SymbolFontStyle fontStyle = SymbolFontStyle.Regular)
        => new() { Content = content, AnchorX = ax, AnchorY = ay,
                   FontSize = fontSize, Align = align, VAlign = vAlign, ColorRole = colorRole,
                   ForceReadable = forceReadable, FontStyle = fontStyle };

    // ── Sym helper ────────────────────────────────────────────────────────────

    private static Symbol Sym(IReadOnlyList<SymbolPrimitive> prims, SymbolKind kind, int portCount = 0,
                              (string Name, float LocalX, float LocalY)[]? defs = null)
    {
        var portDefs = defs
            ?? (portCount > 0
                ? SymbolPortDefs.For(kind, portCount)
                : SymbolPortDefs.For(kind));
        var pins = portDefs
            .Select((d, i) => new SymbolPin(d.LocalX, d.LocalY, i, d.Name))
            .ToList();
        // A built-in draws its pin labels as text inside its own artwork, so nothing renders these —
        // but the pins are real pins, they reach the symbol editor, and a side derived once here is
        // one fewer place for the rule to be missing. See SymbolPinSides.
        SymbolPinSides.Assign(pins);
        return new Symbol(prims, pins);
    }

    // ── Resistor — vertical 6-zig polyline (ANSI/US) ─────────────────────────
    // Pins: (0,-200) top / (0,+200) bottom.
    // One polyline = top lead + 6-zig body (y∈[-90,+90], amp ±30) + bottom lead.

    private static Symbol BuildResistor() => Sym([
        PLine( 0,-200,  0,-90,  30,-75, -30,-45,  30,-15,
              -30,  15, 30, 45, -30, 75,   0, 90,   0,200),
    ], SymbolKind.Resistor);

    // ── Inductor — 4 vertical coils bulging +x + polarity dot ────────────────
    // Pins: (0,-200) top / (0,+200) bottom.
    // 4 semicircle arcs centre=(0,cy) r=25, start=-90° sweep=180° (bulge right).

    private static Symbol BuildInductor() => Sym([
        L(  0, -200,   0, -100),            // top lead
        A(  0,  -75,  25, -90, 180),        // coil 1
        A(  0,  -25,  25, -90, 180),        // coil 2
        A(  0,   25,  25, -90, 180),        // coil 3
        A(  0,   75,  25, -90, 180),        // coil 4
        L(  0,  100,   0,  200),            // bottom lead
        Circ(40, -95,   6, filled: true),   // polarity dot (near top terminal)
    ], SymbolKind.Inductor);

    // ── Capacitor — flat plate + curved plate (Core Graphics style) ───────────
    // Pins: (0,-200) top / (0,+200) bottom.
    // Curved plate is a QuadCurve bowing toward the flat plate.
    // Bottom lead origin (0,+12) is the curve apex (computed midpoint of the quadratic).

    private static Symbol BuildCapacitor() => Sym([
        L(   0, -200,   0,  -12),           // top lead
        L( -50,  -12,  50,  -12),           // flat top plate
        QC( -50,   22,   0,    2,  50,  22),// curved bottom plate (bows toward gap)
        L(   0,   12,   0,  200),           // bottom lead (from curve apex)
    ], SymbolKind.Capacitor);

    // ── SRLC — R over L over C, in series, on one branch ──────────────────────
    // Pins: (0,-200) top / (0,+200) bottom — IDENTICAL to R, L and C, so a designer can swap a
    // plain element for this one without moving a wire. That is the whole point of the kind.
    //
    // The three glyphs are the SAME pictures the standalone R, L and C draw, shrunk to share one
    // 400-unit span: the resistor loses two of its six zigs (4 remain, amplitude +/-25 against 30),
    // the inductor loses a coil and 5 units of radius (3 at r=20 against 4 at r=25), and the
    // capacitor keeps its flat-plate-plus-curve exactly, at 60 wide against 100. Nothing is a new
    // picture — a reader who knows the library recognises all three at a glance, stacked in the
    // order the netlist stamps them.
    //
    // The polarity dot is the inductor's own, carried over: this kind's L can be one end of a
    // Mutual, and the dot is what says which end.

    private static Symbol BuildSrlc() => Sym([
        L(   0, -200,   0, -160),                             // top lead
        PLine(0, -160,  25, -150, -25, -130,  25, -110,
                       -25,  -90,   0,  -80),                 // R — 4 zigs, amp +/-25
        L(   0,  -80,   0,  -60),                             // R -> L link
        A(   0,  -40,  20, -90, 180),                         // coil 1
        A(   0,    0,  20, -90, 180),                         // coil 2
        A(   0,   40,  20, -90, 180),                         // coil 3
        Circ(30,  -55,   5, filled: true),                    // polarity dot (L's own convention)
        L(   0,   60,   0,  110),                             // L -> C link
        L( -30,  110,  30,  110),                             // flat top plate
        QC(-30,  133,   0,  119,  30,  133),                  // curved bottom plate (apex y=126)
        L(   0,  126,   0,  200),                             // bottom lead (from curve apex)
    ], SymbolKind.Srlc);

    // ── PRLC — R, L and C side by side, in parallel between two rails ─────────
    // Pins: (0,-200) top / (0,+200) bottom — again identical to R, L and C.
    //
    // Same three borrowed pictures, laid out left-to-right instead of top-to-bottom, hung between a
    // top and a bottom rail at y = -/+150. The resistor keeps its full +/-30 zig amplitude here (it
    // has the room sideways) but only 4 zigs; the branch spacing of 80 and the capacitor's 60-wide
    // plates put the glyph's extent at exactly +/-110, symmetric about the lead.

    private static Symbol BuildPrlc() => Sym([
        L(   0, -200,   0, -150),                             // top lead
        L( -80, -150,  80, -150),                             // top rail
        L( -80,  150,  80,  150),                             // bottom rail
        L(   0,  150,   0,  200),                             // bottom lead

        // R — leftmost branch
        L( -80, -150, -80,  -60),
        PLine(-80, -60, -50, -45, -110, -15, -50,  15,
                       -110,  45, -80,  60),                  // 4 zigs, amp +/-30
        L( -80,   60, -80,  150),

        // L — middle branch, on the lead's own axis
        L(   0, -150,   0,  -60),
        A(   0,  -40,  20, -90, 180),                         // coil 1
        A(   0,    0,  20, -90, 180),                         // coil 2
        A(   0,   40,  20, -90, 180),                         // coil 3
        Circ(30,  -55,   5, filled: true),                    // polarity dot
        L(   0,   60,   0,  150),

        // C — rightmost branch
        L(  80, -150,  80,  -12),
        L(  50,  -12, 110,  -12),                             // flat top plate
        QC( 50,   22,  80,    2, 110,   22),                  // curved bottom plate (apex y=12)
        L(  80,   12,  80,  150),
    ], SymbolKind.Prlc);

    // ══ THE TWO-ELEMENT MEMBERS OF THE SAME FAMILY (owner, 2026-09-20) ═══════════════════════
    //
    // SRL, SRC, SLC and PRL, PRC, PLC. Pins at (0,-200)/(0,+200) like every other member, so any of
    // the nine drops in for any other with no wire moved.
    //
    // THREE SUB-GLYPHS, DRAWN AT ONE SIZE EACH, AND NOWHERE ELSE. With one element fewer than SRLC
    // there is room to draw the borrowed R, L and C larger, so these do NOT reuse SRLC's compressed
    // versions — but they reuse each OTHER's, which is what makes the six read as one family:
    //
    //   series   R : 4 zigs, amp +/-28, body 120 (15 ramp, 30 spacing)
    //   series   L : 3 coils, r = 25,   body 150
    //   series   C : plates 100 wide,   body 34  (flat plate, curve apex 23 below it)
    //   parallel R : PRLC's own,        body 120
    //   parallel L : PRLC's own, r = 20, body 120
    //   parallel C : PRLC's own, plates 60 wide
    //
    // The series pair is CENTRED on the lead with a 40-unit gap between the two bodies, and the
    // leads take whatever is left — which is why a C-carrying one has long leads and an SRL does
    // not. That is the standalone capacitor's own proportion (its body is 34 units of a 400-unit
    // symbol), not an oversight.
    //
    // THE PARALLEL PAIR PUTS THE WIDE ELEMENT ON THE LEFT, and that is arithmetic rather than
    // taste. The R and the C reach +/-30 either side of their branch; the inductor's coils bulge
    // only to +20 with the polarity dot at +35. Branches at x = -/+70 therefore give -100 .. +100
    // when a wide element is on the left and a narrow one on the right, and -70 .. +100 - visibly
    // off-centre against its own wire - the other way round. So PLC draws C then L, which costs
    // nothing: parallel is commutative and the type label says which part it is.

    // ── SRL — R over L, in series ────────────────────────────────────────────
    private static Symbol BuildSrl() => Sym([
        L(   0, -200,   0, -155),                             // top lead
        PLine(0, -155,  28, -140, -28, -110,  28,  -80,
                       -28,  -50,   0,  -35),                 // R  (body -155..-35)
        L(   0,  -35,   0,    5),                             // R -> L gap
        A(   0,   30,  25, -90, 180),                         // coil 1
        A(   0,   80,  25, -90, 180),                         // coil 2
        A(   0,  130,  25, -90, 180),                         // coil 3
        Circ(40,   10,   6, filled: true),                    // polarity dot (L's own convention)
        L(   0,  155,   0,  200),                             // bottom lead
    ], SymbolKind.Srl);

    // ── SRC — R over C, in series ────────────────────────────────────────────
    private static Symbol BuildSrc() => Sym([
        L(   0, -200,   0,  -97),                             // top lead
        PLine(0,  -97,  28,  -82, -28,  -52,  28,  -22,
                       -28,    8,   0,   23),                 // R  (body -97..23)
        L(   0,   23,   0,   63),                             // R -> C gap
        L( -50,   63,  50,   63),                             // flat top plate
        QC(-50,   97,   0,   75,  50,   97),                  // curved bottom plate (apex y=86)
        L(   0,   86,   0,  200),                             // bottom lead (from curve apex)
    ], SymbolKind.Src);

    // ── SLC — L over C, in series ────────────────────────────────────────────
    private static Symbol BuildSlc() => Sym([
        L(   0, -200,   0, -112),                             // top lead
        A(   0,  -87,  25, -90, 180),                         // coil 1
        A(   0,  -37,  25, -90, 180),                         // coil 2
        A(   0,   13,  25, -90, 180),                         // coil 3
        Circ(40, -107,   6, filled: true),                    // polarity dot
        L(   0,   38,   0,   78),                             // L -> C gap
        L( -50,   78,  50,   78),                             // flat top plate
        QC(-50,  112,   0,   90,  50,  112),                  // curved bottom plate (apex y=101)
        L(   0,  101,   0,  200),                             // bottom lead
    ], SymbolKind.Slc);

    // ── PRL — R and L side by side, between two rails ────────────────────────
    private static Symbol BuildPrl() => Sym([
        L(   0, -200,   0, -160),                             // top lead
        L( -70, -160,  70, -160),                             // top rail
        L( -70,  160,  70,  160),                             // bottom rail
        L(   0,  160,   0,  200),                             // bottom lead

        // R — left branch (the wide one; see the family note above)
        L( -70, -160, -70,  -60),
        PLine(-70, -60, -40, -45, -100, -15, -40,  15,
                       -100,  45, -70,  60),                  // 4 zigs, amp +/-30
        L( -70,   60, -70,  160),

        // L — right branch
        L(  70, -160,  70,  -60),
        A(  70,  -40,  20, -90, 180),                         // coil 1
        A(  70,    0,  20, -90, 180),                         // coil 2
        A(  70,   40,  20, -90, 180),                         // coil 3
        Circ(100, -55,   5, filled: true),                    // polarity dot
        L(  70,   60,  70,  160),
    ], SymbolKind.Prl);

    // ── PRC — R and C side by side, between two rails ────────────────────────
    private static Symbol BuildPrc() => Sym([
        L(   0, -200,   0, -160),
        L( -70, -160,  70, -160),
        L( -70,  160,  70,  160),
        L(   0,  160,   0,  200),

        // R — left branch
        L( -70, -160, -70,  -60),
        PLine(-70, -60, -40, -45, -100, -15, -40,  15,
                       -100,  45, -70,  60),
        L( -70,   60, -70,  160),

        // C — right branch
        L(  70, -160,  70,  -12),
        L(  40,  -12, 100,  -12),                             // flat top plate
        QC( 40,   22,  70,    2, 100,   22),                  // curved bottom plate (apex y=12)
        L(  70,   12,  70,  160),
    ], SymbolKind.Prc);

    // ── PLC — C and L side by side, between two rails ────────────────────────
    // C on the LEFT and L on the right, for the centring reason in the family note.
    private static Symbol BuildPlc() => Sym([
        L(   0, -200,   0, -160),
        L( -70, -160,  70, -160),
        L( -70,  160,  70,  160),
        L(   0,  160,   0,  200),

        // C — left branch
        L( -70, -160, -70,  -12),
        L(-100,  -12, -40,  -12),                             // flat top plate
        QC(-100,  22, -70,    2, -40,   22),                  // curved bottom plate (apex y=12)
        L( -70,   12, -70,  160),

        // L — right branch
        L(  70, -160,  70,  -60),
        A(  70,  -40,  20, -90, 180),
        A(  70,    0,  20, -90, 180),
        A(  70,   40,  20, -90, 180),
        Circ(100, -55,   5, filled: true),                    // polarity dot
        L(  70,   60,  70,  160),
    ], SymbolKind.Plc);

    // ── NonlinearC — capacitor glyph + three diagonal "nonlinear" slashes ──────
    // Identical plates/leads to the linear capacitor; three parallel diagonal strokes
    // are the standard nonlinear-element annotation. Pins: (0,-200)/(0,+200).

    // ── Diode — filled triangle + cathode bar, vertical like the lumped elements ──
    // Pins: (0,-200) anode top / (0,+200) cathode bottom. Current flows top→bottom, which is the
    // direction the triangle points, so the glyph reads the same way the model's sign convention does.

    private static Symbol BuildDiode() => Sym([
        L(   0, -200,   0,  -55),                  // anode lead
        Poly(true, -60, -55,  60, -55,   0,  45),  // body triangle, apex at the bar
        L( -60,   45,  60,   45),                  // cathode bar
        L(   0,   45,   0,  200),                  // cathode lead
    ], SymbolKind.Diode);

    // ── FET — a Schottky gate made directly onto an UNBROKEN channel bar ──────
    // Pins: gate (−200,0) LEFT, drain (0,−200) TOP, source (0,+200) BOTTOM.
    //
    // A MESFET's gate is a metal–semiconductor (Schottky) junction ON the channel, and a HEMT's is the
    // same junction on its barrier layer: neither is insulated, so neither stands off the channel the
    // way a MOSFET's gate bar does. It is drawn as the JFET is — which is how GaAs FET data sheets draw
    // it — with the arrow at the end of the gate lead, ON the channel bar, pointing INTO the channel for
    // n-channel and out of it for p-channel; the unbroken bar says depletion. It used to be a MOS-style
    // gate bar standing off the channel WITH the junction arrow on its lead: an insulated gate carrying
    // a junction mark, which is no transistor at all (src/Design/RESOLVED.md).
    //
    // Shared by all five built-in FET laws — see the dispatch above for why.

    private static Symbol BuildFet(bool nChannel) =>
        JunctionGateFet(nChannel, nChannel ? SymbolKind.FetCurtice : SymbolKind.PFetCurtice);

    // ── Composed FET — the FET glyph and a fourth, THERMAL pin ────────────────
    // Pins: gate (-200,0) LEFT, drain (0,-200) TOP, source (0,+200) BOTTOM, as every FET law; and the thermal node t
    // (+200,0) RIGHT. The thermal lead starts at an open circle standing off the body, so it does not read as a fourth
    // electrical terminal, and carries a T so it says what it is. Left unwired it is no connection at all: the device
    // extracts as g d s and keeps its own thermal network, and the pin shows an open box rather than the red unconnected
    // one. Wired, whatever sits there is in parallel with that network.

    private static Symbol BuildComposedFet() => Sym([
        .. JunctionGateFet(nChannel: true, SymbolKind.FetCurtice).Primitives,
        Circ(54, 0, 14),                              // the thermal node
        L(  68,    0,  200,    0),                    // thermal lead
        Txt("T", 140, -40, fontSize: 50),             // what the lead is
    ], SymbolKind.ComposedFET);

    // ── BJT — base bar, collector and emitter arms, arrow on the emitter ──────
    // Pins: base (-200,0) LEFT, collector (0,-200) TOP, emitter (0,+200) BOTTOM. Same envelope and
    // the same lead lengths as the FET glyph, so the two families sit at one scale in the palette.
    //
    // The ARROW IS THE POLARITY and there is no other cue: it sits on the emitter arm and points
    // away from the base for an n-p-n, into it for a p-n-p — conventional current, out of the
    // emitter of an n-p-n. The arm runs from (-80,55) to (0,110); the arrowhead is built along that
    // direction rather than axis-aligned, so it lies ON the lead instead of beside it.

    private static Symbol BuildBjt(bool npn) => Sym([
        L(-200,    0,  -80,    0),                    // base lead
        L( -80, -110,  -80,  110),                    // base bar
        L( -80,  -55,    0, -110),                    // collector arm
        L(   0, -110,    0, -200),                    // collector lead
        L( -80,   55,    0,  110),                    // emitter arm
        L(   0,  110,    0,  200),                    // emitter lead
        npn ? Poly(true, -54,  95, -34,  65, -16,  99)    // n-p-n: tip toward the emitter
            : Poly(true, -46, 100, -26,  70, -64,  66),   // p-n-p: tip toward the base
    ], npn ? SymbolKind.BjtNpn : SymbolKind.BjtPnp);

    // ── JFET — gate arrow straight onto an UNBROKEN channel bar ───────────────
    // Pins: drain (0,−200) TOP, gate (−200,0) LEFT, source (0,+200) BOTTOM. Same envelope and the
    // same lead lengths as the FET, MOS and BJT glyphs, so the four transistor families sit at one
    // scale in the palette.
    //
    // ONE vertical bar, where the MOS glyph has two (a gate bar standing off an insulated channel),
    // because a JFET's gate is a junction made directly onto the channel. The arrowhead sits at the
    // end of the gate lead, ON the channel bar, which is where the junction is. The MESFET glyph is
    // this drawing too: a Schottky gate is also a junction on the channel.
    //
    // The channel bar is UNBROKEN — a depletion device, conducting at zero gate bias, which is the
    // opposite of the MOS glyph's three segments. The arrow IS the channel polarity and there is no
    // other cue: it points INTO the channel for n-channel, out of it for p-channel.

    private static Symbol BuildJfet(bool nChannel) =>
        JunctionGateFet(nChannel, nChannel ? SymbolKind.JfetN : SymbolKind.JfetP);

    private static Symbol JunctionGateFet(bool nChannel, SymbolKind kind) => Sym([
        L(-200,    0,  -30,    0),                    // gate lead, right onto the channel
        L( -30, -110,  -30,  110),                    // channel bar, unbroken
        L( -30,  -85,    0,  -85),                    // drain arm
        L(   0,  -85,    0, -200),                    // drain lead
        L( -30,   85,    0,   85),                    // source arm
        L(   0,   85,    0,  200),                    // source lead
        nChannel ? Poly(true, -90,  -20, -90,  20, -34,   0)    // n-channel: tip on the channel bar
                 : Poly(true, -34,  -20, -34,  20, -90,   0),   // p-channel: tip toward the gate
    ], kind);

    // ── IGBT — an insulated gate on one side, a bipolar's arrow on the other ──
    // Pins: collector (0,−200) TOP, gate (−200,0) LEFT, emitter (0,+200) BOTTOM.
    //
    // The glyph says what the device is, which is the point of it: the input side is the MOS one —
    // a gate bar standing off a broken (enhancement) channel bar — and the output side carries the
    // BIPOLAR's emitter arrow. That arrow is not decoration. An IGBT does NOT conduct in reverse,
    // and a reader who takes it for a power MOSFET will expect a body diode that is not there; the
    // arrow is what stops that reading.

    private static Symbol BuildIgbt(bool nChannel) => Sym([
        L(-200,    0,  -80,    0),                    // gate lead
        L( -80, -110,  -80,  110),                    // gate bar
        L( -30, -110,  -30,  -60),                    // channel: collector segment
        L( -30,  -25,  -30,   25),                    // channel: body segment
        L( -30,   60,  -30,  110),                    // channel: emitter segment
        L( -30,  -85,    0,  -85),                    // collector arm
        L(   0,  -85,    0, -200),                    // collector lead
        L( -30,   85,    0,   85),                    // emitter arm
        L(   0,   85,    0,  200),                    // emitter lead
        // The emitter arrow, built along the arm rather than axis-aligned so it lies ON the lead —
        // the same construction the BJT glyph uses, and pointing the same way for the same reason.
        nChannel ? Poly(true, -18,  75,   2,  75, -10,  99)     // conventional current OUT of the emitter
                 : Poly(true, -30,  73, -10,  73, -22,  97),
    ], nChannel ? SymbolKind.IgbtN : SymbolKind.IgbtP);

    // ── Ferrite bead — a wire passing through a core ──────────────────────────
    // Pins: (0,−200) and (0,+200), the same two every lumped element uses — it falls through
    // SymbolPortDefs' default arm exactly as SRLC and PRLC do, so there is no second copy of the
    // coordinates to drift.
    //
    // The wire runs UNBROKEN from pin to pin, which is the whole of what the glyph has to say: a
    // bead is a conductor threaded through a core, not an element in series with one. At DC it is a
    // piece of wire with the winding resistance of a piece of wire, and drawing it as a body with
    // leads would suggest otherwise. The two hatch strokes are the core.

    private static Symbol BuildBead() => Sym([
        L(   0, -200,   0,  200),           // the wire, straight through
        RRect(0, 0, 90, 150, 30),           // the core around it
        L( -45,  -25,  45,  -55),           // core hatching
        L( -45,   55,  45,   25),
    ], SymbolKind.Bead);

    // ── VDMOS — the MOSFET glyph with its body tied to the source, and the body DIODE drawn ──
    // Pins: drain (0,−200) TOP, gate (−200,0) LEFT, source (0,+200) BOTTOM. No bulk pin.
    //
    // Two things say "power MOSFET" rather than "MOSFET" and both are drawn because both are facts
    // about the circuit:
    //   * the bulk arm turns and joins the SOURCE lead instead of leaving as a fourth pin. That is
    //     the source-to-body short, inside the silicon, and it is why there is no body effect.
    //   * the body DIODE is drawn explicitly, on the right, between the drain and source leads. It
    //     is not decoration: it is the freewheeling path of every half-bridge and it carries the
    //     full load current during dead time. Its arrow is the channel polarity read the usual way
    //     — for n-channel it conducts from source to drain, so it points UP toward the drain.
    //
    // The channel bar is drawn in three segments, the enhancement mark, exactly as the lateral MOS
    // glyph draws it.

    private static Symbol BuildVdmos(bool nChannel) => Sym([
        L(-200,    0,  -80,    0),                    // gate lead
        L( -80, -110,  -80,  110),                    // gate bar
        L( -30, -110,  -30,  -60),                    // channel: drain segment
        L( -30,  -25,  -30,   25),                    // channel: body segment
        L( -30,   60,  -30,  110),                    // channel: source segment
        L( -30,  -85,    0,  -85),                    // drain arm
        L(   0,  -85,    0, -200),                    // drain lead
        L( -30,   85,    0,   85),                    // source arm
        L(   0,   85,    0,  200),                    // source lead
        L( -30,    0,   45,    0),                    // body tie, out and then down to the source
        L(  45,    0,   45,   85),
        L(  45,   85,    0,   85),
        nChannel ? Poly(true,  25,  -20,  25,  20, -25,   0)     // n-channel: tip toward the channel
                 : Poly(true, -25,  -20, -25,  20,  25,   0),    // p-channel: tip toward the body
        // The body diode, tapped off the two leads.
        L(   0, -150,  130, -150),
        L( 130, -150,  130,  -55),
        L( 130,   10,  130,  150),
        L(   0,  150,  130,  150),
        nChannel ? L(100, -55, 160, -55) : L(100,  10, 160,  10),          // cathode bar
        nChannel ? Poly(true, 100,  10, 160,  10, 130, -55)                // conducts source→drain
                 : Poly(true, 100, -55, 160, -55, 130,  10),               // …and the other way
    ], nChannel ? SymbolKind.VdmosN : SymbolKind.VdmosP);

    // ── MOSFET — insulated gate, a BROKEN channel bar, and a bulk arm on the right ──
    // Pins: drain (0,−200) TOP, gate (−200,0) LEFT, source (0,+200) BOTTOM, bulk (+200,0) RIGHT.
    // Same envelope and the same lead lengths as the FET and BJT glyphs, so the three transistor
    // families sit at one scale in the palette.
    //
    // TWO things distinguish this from the MESFET and JFET glyph beside it, and both are load-bearing:
    //   * the channel bar is drawn in THREE SEGMENTS rather than one. That is the standard mark for
    //     an ENHANCEMENT device — no channel until the gate makes one — and it is what says this
    //     part is off at zero gate bias, which the MESFET is not.
    //   * there is a FOURTH lead, out to the right, for the bulk. The arrow on it is the channel
    //     polarity and there is no other cue: it points INTO the channel for n-channel, out of it
    //     for p-channel, which is the junction it stands for read the usual way.
    //
    // The bulk arm meets the channel at its midpoint, between the two outer segments, because that
    // is where the substrate contacts the body — drawing it onto the drain or source end would
    // suggest a connection to one of them, which is the thing the separate pin exists to deny.

    private static Symbol BuildMos(bool nChannel) => Sym([
        L(-200,    0,  -80,    0),                    // gate lead
        L( -80, -110,  -80,  110),                    // gate bar (the insulator gap is the space)
        L( -30, -110,  -30,  -60),                    // channel: drain segment
        L( -30,  -25,  -30,   25),                    // channel: body segment
        L( -30,   60,  -30,  110),                    // channel: source segment
        L( -30,  -85,    0,  -85),                    // drain arm
        L(   0,  -85,    0, -200),                    // drain lead
        L( -30,   85,    0,   85),                    // source arm
        L(   0,   85,    0,  200),                    // source lead
        L( -30,    0,  200,    0),                    // bulk arm and lead, out to the right
        nChannel ? Poly(true,  30,  -20,  30,  20,  -20,   0)    // n-channel: tip toward the channel
                 : Poly(true, -20,  -20, -20,  20,   30,   0),   // p-channel: tip toward the bulk
    ], nChannel ? SymbolKind.Mos1N : SymbolKind.Mos1P);

    private static Symbol BuildNonlinearC() => Sym([
        L(   0, -200,   0,  -12),            // top lead
        L( -50,  -12,  50,  -12),            // flat top plate
        QC( -50,   22,   0,    2,  50,  22), // curved bottom plate
        L(   0,   12,   0,  200),            // bottom lead
        // nonlinear annotation: two end-ticks joined by a diagonal (−y is up)
        L( -50, -32, -50, -62),              // Line 1: left tick, above plate, upward
        L(  50,   28,  50,  58),              // Line 2: right tick, below plate, downward
        L( -50, -32,  50,   28),              // Line 3: diagonal joining the closest ends
    ], SymbolKind.NonlinearC);

    // ── Vdc — battery symbol: two unequal parallel bars + leads + +/− markers ─
    // Pins: (0,-200) + top / (0,+200) − bottom.

    private static Symbol BuildVdc() => Sym([
        L(  0, -200,   0,  -30),            // top lead
        L(-40,  -30,  40,  -30),            // long bar (+ terminal)
        L(-20,  -10,  20,   -10),            // short bar
        L(-40,  10,  40,  10),              // long bar
        L(-20,   30,  20,   30),            // short bar (− terminal)
        L(  0,   30,   0,  200),            // bottom lead
        Txt("+", -25, -100, fontSize: PolarityFontSize, colorRole: SymbolColorRole.SymbolPlus),   // + polarity marker near top lead
        Txt("−", -25, +100, fontSize: PolarityFontSize),                                           // − polarity marker near bottom lead
    ], SymbolKind.Vdc);

    // ── Tone / AC Source — circle + sine mark + leads + +/− markers ──────────
    // Pins: (0,-200) top / (0,+200) bottom.

    private static Symbol BuildToneSource() => Sym([
        L(   0, -200,   0,  -60),           // top lead
        Circ(  0,    0,  60),                // body circle (stroked)
        L(   0,   60,   0,  200),           // bottom lead
        Sine(0,    0,  22,    1,   70, SineAxis.Horizontal),  // AC mark
        Txt("+", -25, -130, fontSize: PolarityFontSize, colorRole: SymbolColorRole.SymbolPlus),   // + polarity marker near top lead
        Txt("−", -25, +130, fontSize: PolarityFontSize),                                           // − polarity marker near bottom lead
    ], SymbolKind.ToneSource);

    // ── ITone / current tone source — the SAME circle-and-sine body as VTone, so the two read as
    // one family, with the polarity marks replaced by an ARROW on the top lead.
    // Pins: (0,-200) top / (0,+200) bottom.
    //
    // The arrow is the whole of the direction cue, and it is the BJT's arrowhead, at the BJT's size
    // and drawn the same way (a filled three-point Poly lying ON the lead rather than beside it).
    // It points at pin 1 because that is where a positive I is DELIVERED — the engine's
    // "a current source injects into its first node" convention, drawn.
    //
    // Deliberately NOT the textbook circle-with-an-arrow-inside: the body is 120 across and already
    // carries the sine that says "tone", and an arrowhead inside it would either collide with the
    // sine or shrink to something unreadable at palette size. On the lead it is legible at every
    // zoom and cannot be mistaken for the AC mark.

    private static Symbol BuildCurrentToneSource() => Sym([
        L(   0, -200,   0,  -60),           // top lead
        Circ(  0,    0,  60),                // body circle (stroked)
        L(   0,   60,   0,  200),           // bottom lead
        Sine(0,    0,  22,    1,   70, SineAxis.Horizontal),  // AC mark — identical to VTone's
        Poly(true, 0, -160, -20, -114, 20, -114),   // current-direction arrowhead, tip toward pin 1
    ], SymbolKind.CurrentToneSource);

    // ── Waveform sources (brief-trn-2 R-trn2-4) — VTone's circle and leads, the body drawing the waveform's SHAPE instead of
    // the sine: a pulse train, a piecewise-linear ramp, a rise and fall of exponentials, a sine whose cycles bunch and spread
    // (SFFM), and f(t) for an expression. A voltage type carries VTone's + and −, a current type ITone's arrowhead on the top
    // lead, so the polarity cue of each family is unchanged. Pins: (0,-200) + / (0,+200) −.

    private static Dictionary<SymbolKind, Symbol> BuildWaveformSources()
    {
        // Each shape is a polyline in the body, x across −40..40, y −22 (up) .. 22.
        static List<SymbolPrimitive> Polyline(IReadOnlyList<(double X, double Y)> pts)
        {
            var list = new List<SymbolPrimitive>();
            for (int i = 1; i < pts.Count; i++) list.Add(L(pts[i - 1].X, pts[i - 1].Y, pts[i].X, pts[i].Y));
            return list;
        }
        static IReadOnlyList<(double, double)> Sampled(Func<double, double> y, int n = 24)
        {
            var pts = new List<(double, double)>();
            for (int i = 0; i <= n; i++) { double u = (double)i / n; pts.Add((-40 + 80 * u, y(u))); }
            return pts;
        }
        var shapes = new Dictionary<string, List<SymbolPrimitive>>
        {
            ["Pulse"] = Polyline([(-40, 16), (-26, 16), (-20, -16), (2, -16), (8, 16), (22, 16), (28, -16), (40, -16)]),
            ["Pwl"] = Polyline([(-40, 16), (-24, -10), (-6, -2), (12, -20), (40, 16)]),
            ["Exp"] = Polyline(Sampled(u => u < 0.5
                ? 16 - 34 * (1 - Math.Exp(-u / 0.1))
                : 16 - 34 * (1 - Math.Exp(-0.5 / 0.1)) + 34 * (1 - Math.Exp(-(u - 0.5) / 0.1)), 32)),
            ["Sffm"] = Polyline(Sampled(u => -18 * Math.Sin(2 * Math.PI * (2.5 * u + 0.35 * Math.Sin(2 * Math.PI * u))), 48)),
            ["Expr"] = [Txt("f(t)", 0, 0, fontSize: 46, fontStyle: SymbolFontStyle.Italic)],
        };
        var map = new Dictionary<SymbolKind, Symbol>();
        foreach (var (kind, shape, current) in new[]
                 {
                     (SymbolKind.VPulse, "Pulse", false), (SymbolKind.VPwl, "Pwl", false), (SymbolKind.VExp, "Exp", false),
                     (SymbolKind.VSffm, "Sffm", false), (SymbolKind.VExpr, "Expr", false),
                     (SymbolKind.IPulse, "Pulse", true), (SymbolKind.IPwl, "Pwl", true), (SymbolKind.IExp, "Exp", true),
                     (SymbolKind.ISffm, "Sffm", true), (SymbolKind.IExpr, "Expr", true),
                 })
        {
            var prims = new List<SymbolPrimitive>
            {
                L(0, -200, 0, -60),                 // top lead
                Circ(0, 0, 60),                     // body circle (stroked)
                L(0, 60, 0, 200),                   // bottom lead
            };
            prims.AddRange(shapes[shape]);
            if (current)
                prims.Add(Poly(true, 0, -160, -20, -114, 20, -114));   // ITone's arrowhead, tip toward pin 1
            else
            {
                prims.Add(Txt("+", -25, -130, fontSize: PolarityFontSize, colorRole: SymbolColorRole.SymbolPlus));
                prims.Add(Txt("−", -25, +130, fontSize: PolarityFontSize));
            }
            map[kind] = Sym(prims, kind);
        }
        return map;
    }

    // ── Idc — the DC current source: the textbook circle with an arrow inside, pointing at pin 1 (+), where a positive Idc is
    // delivered. No sine: it is constant. Pins: (0,-200) + / (0,+200) −.

    private static Symbol BuildIdc() => Sym([
        L(   0, -200,   0,  -60),           // top lead
        Circ(  0,    0,  60),                // body circle (stroked)
        L(   0,   60,   0,  200),           // bottom lead
        L(   0,   38,   0,  -14),           // arrow shaft
        Poly(true, 0, -40, -16, -10, 16, -10),   // arrowhead, tip toward pin 1
    ], SymbolKind.Idc);

    // ── Inoise / Vnoise — the white noise sources: Idc's and Vdc's circle, its arrow or its + and −, with an "n" beside it so
    // a noise source is never read as a bias source. Pins: (0,-200) + / (0,+200) −.

    private static Symbol BuildInoise() => Sym([
        L(   0, -200,   0,  -60),
        Circ(  0,    0,  60),
        L(   0,   60,   0,  200),
        L( -14,   38, -14,  -14),               // arrow shaft, left of centre to leave room for the n
        Poly(true, -14, -40, -30, -10, 2, -10),  // arrowhead, tip toward pin 1
        Txt("n", 20, 0, fontSize: PolarityFontSize),
    ], SymbolKind.Inoise);

    private static Symbol BuildVnoise() => Sym([
        L(   0, -200,   0,  -60),
        Circ(  0,    0,  60),
        L(   0,   60,   0,  200),
        Txt("+", -14, -26, fontSize: PolarityFontSize, colorRole: SymbolColorRole.SymbolPlus),
        Txt("−", -14, +26, fontSize: PolarityFontSize),
        Txt("n", 22, 0, fontSize: PolarityFontSize),
    ], SymbolKind.Vnoise);

    // ── VSwitch (brief-trn-3 R-trn3-4) — the voltage-controlled switch. Pins: [0] p (0,-200), [1] n (0,+200), [2] ctrl+ (-300,-100),
    // [3] ctrl- (-300,+100), VCCS's layout. The switched pair is a blade hinged at the lower contact, drawn open, swinging towards
    // the upper one; the control leads stop at an actuator box with + and −, and a dashed line from the box to the blade's middle
    // says what moves it. As on the VCCS, the control leads do not touch the switched path: they sense a voltage and carry nothing.

    private static Symbol BuildVSwitch() => Sym([
        L(   0, -200,    0,  -70),          // lead to the upper contact (p)
        Circ(  0,  -60,   10, filled: true), // upper contact
        L(   0,  200,    0,   70),          // lead to the lower contact (n)
        Circ(  0,   60,   10, filled: true), // lower contact, the hinge
        L(   0,   60,   48,  -52),          // the blade, open
        L(-300, -100, -200, -100),          // control lead, upper (ctrl+)
        L(-300,  100, -200,  100),          // control lead, lower (ctrl-)
        Poly(false, -200, -40, -140, -40, -140, 40, -200, 40),   // actuator
        L(-200,  -40, -200, -100),          // actuator to ctrl+
        L(-200,   40, -200,  100),          // actuator to ctrl-
        L(-140,    0, -110,    0),          // the link, dashed
        L( -90,    0,  -60,    0),
        L( -40,    0,  -10,    0),
        L(  10,    0,   22,    0),
        Txt("+", -235, -130, fontSize: PolarityFontSize, colorRole: SymbolColorRole.SymbolPlus),
        Txt("−", -235, +130, fontSize: PolarityFontSize),
    ], SymbolKind.VSwitch);

    // ── VCCS — ideal voltage-controlled current source ────────────────────────
    // Pins: [0] out+ (0,-200), [1] out- (0,+200), [2] ctrl+ (-300,-100), [3] ctrl- (-300,+100).
    //
    // The DIAMOND is the universal "dependent source" body — the one mark that separates a
    // controlled source from an independent one at a glance — and the arrow inside it is the BJT's
    // arrowhead again, pointing DOWN at out−: a positive G·Vc flows IN at out+ and OUT at out−, the
    // way a small-signal transconductance is drawn in every device model (and the SPICE G element's
    // own direction). It therefore points the OPPOSITE way to ITone's, which is an independent
    // source and delivers into its first pin — read each glyph's own arrow, do not carry one over.
    //
    // The control leads STOP SHORT of the diamond (they end at x=-170, the diamond's left vertex is
    // at x=-90) and are marked + and −. That gap is the drawing: the control pair senses voltage and
    // carries no current, so a lead touching the body would draw exactly the connection this device
    // does not have.

    private static Symbol BuildVccs() => Sym([
        L(   0, -200,    0,  -90),          // output lead, top (out+)
        L(   0,   90,    0,  200),          // output lead, bottom (out-)
        Poly(false, 0, -90,  90, 0,  0, 90,  -90, 0),   // diamond body (stroked, closed)
        L(   0,  -58,    0,   22),          // arrow shaft, pointing down toward out−
        Poly(true, 0,  62, -18,  20, 18,  20),          // arrowhead, tip toward out−
        L(-300, -100, -170, -100),          // control lead, upper (ctrl+)
        L(-300,  100, -170,  100),          // control lead, lower (ctrl-)
        Txt("+", -150, -100, fontSize: PolarityFontSize, colorRole: SymbolColorRole.SymbolPlus),
        Txt("−", -150, +100, fontSize: PolarityFontSize),
    ], SymbolKind.Vccs);

    // ── VCVS — the same diamond, carrying a voltage instead of a current ──────
    //
    // The body, the leads and the stopped-short control pair are the VCCS's exactly, because the two
    // differ in one thing only and a reader who knows one should recognise the other at a glance.
    // What differs is what sits INSIDE the diamond: a controlled voltage source is drawn with a ±
    // pair down its axis, not an arrow, because there is no current direction to point at — the
    // element states a potential difference and its current is whatever the rest of the circuit
    // draws through it.

    private static Symbol BuildVcvs() => Sym([
        L(   0, -200,    0,  -90),          // output lead, top (out+)
        L(   0,   90,    0,  200),          // output lead, bottom (out-)
        Poly(false, 0, -90,  90, 0,  0, 90,  -90, 0),   // diamond body (stroked, closed)
        Txt("+",   0,  -40, fontSize: PolarityFontSize, colorRole: SymbolColorRole.SymbolPlus),
        Txt("−", 0,  40, fontSize: PolarityFontSize),
        L(-300, -100, -170, -100),          // control lead, upper (ctrl+)
        L(-300,  100, -170,  100),          // control lead, lower (ctrl-)
        Txt("+", -150, -100, fontSize: PolarityFontSize, colorRole: SymbolColorRole.SymbolPlus),
        Txt("−", -150, +100, fontSize: PolarityFontSize),
    ], SymbolKind.Vcvs);

    // ── CCCS and CCVS (brief S2L-3) — the VCCS's and VCVS's diamond, with no control pins ──────────
    //
    // Pins: [0] out+ (0,-200), [1] out- (0,+200). The body, the leads and what sits inside the diamond are the voltage-controlled ones' exactly, so a reader who
    // knows them knows these at a glance; what is missing is the control pair, because the control is not a pair of nets but the current through the IProbe
    // the Probe parameter names. An "I" beside the diamond says the transfer is read off a current.

    private static Symbol BuildCccs() => Sym([
        L(   0, -200,    0,  -90),          // output lead, top (out+)
        L(   0,   90,    0,  200),          // output lead, bottom (out-)
        Poly(false, 0, -90,  90, 0,  0, 90,  -90, 0),   // diamond body (stroked, closed)
        L(   0,  -58,    0,   22),          // arrow shaft, pointing down toward out−
        Poly(true, 0,  62, -18,  20, 18,  20),          // arrowhead, tip toward out−
        Txt("I", -150, 0, fontSize: PolarityFontSize),
    ], SymbolKind.Cccs);

    private static Symbol BuildCcvs() => Sym([
        L(   0, -200,    0,  -90),          // output lead, top (out+)
        L(   0,   90,    0,  200),          // output lead, bottom (out-)
        Poly(false, 0, -90,  90, 0,  0, 90,  -90, 0),   // diamond body (stroked, closed)
        Txt("+",   0,  -40, fontSize: PolarityFontSize, colorRole: SymbolColorRole.SymbolPlus),
        Txt("−", 0,  40, fontSize: PolarityFontSize),
        Txt("I", -150, 0, fontSize: PolarityFontSize),
    ], SymbolKind.Ccvs);

    // ── Op-amp — the triangle, inverting input on top ─────────────────────────
    //
    // The textbook drawing: a triangle pointing at its output, the two inputs on the flat side marked
    // − above + (the inverting input on top, as most feedback figures draw it, so a feedback resistor
    // returns over the top). The five-pin tile adds the supply leads at the slanted sides' midpoints,
    // V+ up and V− down. Pins: in+ (−300, 100), in− (−300, −100), out (300, 0), V+ (0, −200),
    // V− (0, 200).

    private static Symbol BuildOpAmp(bool supplies) => Sym([
        Poly(false, -200, -200,  200, 0,  -200, 200),   // body
        L(-300, -100, -200, -100),          // in− lead
        L(-300,  100, -200,  100),          // in+ lead
        L( 200,    0,  300,    0),          // output lead
        Txt("−", -165, -100, fontSize: PolarityFontSize),
        Txt("+", -165,  100, fontSize: PolarityFontSize, colorRole: SymbolColorRole.SymbolPlus),
        .. (supplies
            ? (SymbolPrimitive[])[L(0, -200, 0, -100), L(0, 100, 0, 200)]   // V+ and V− leads
            : []),
    ], supplies ? SymbolKind.OpAmp5 : SymbolKind.OpAmp);

    // ── Transformer — two windings, a core, the dots on the dotted ends ───────
    //
    // Primary on the left bulging toward the core, secondary on the right bulging back, iron-core
    // bars between them, a dot at each winding's dotted end (p+ and s+, the upper pins). Pins on the
    // corners: p+ (−200, −200), p− (−200, 200), s+ (200, −200), s− (200, 200).

    private static Symbol BuildTransformer() => Sym([
        L(-200, -200, -60, -200),  L(-60, -200, -60, -120),         // p+ lead
        A(-60, -90, 30, -90, 180), A(-60, -30, 30, -90, 180),        // primary winding
        A(-60,  30, 30, -90, 180), A(-60,  90, 30, -90, 180),
        L(-60,  120, -60, 200),    L(-60, 200, -200, 200),           // p− lead
        L( 200, -200,  60, -200),  L( 60, -200,  60, -120),          // s+ lead
        A( 60, -90, 30, 90, 180),  A( 60, -30, 30, 90, 180),         // secondary winding
        A( 60,  30, 30, 90, 180),  A( 60,  90, 30, 90, 180),
        L( 60,  120,  60, 200),    L( 60, 200,  200, 200),           // s− lead
        L(-12, -130, -12, 130),    L( 12, -130,  12, 130),           // core
        Circ(-95, -135, 6, filled: true),                             // primary dot
        Circ( 95, -135, 6, filled: true),                             // secondary dot
    ], SymbolKind.Transformer);

    // ── Mixer — the universal circle-and-✕ ────────────────────────────────────
    // Pins: RF (-300,0) left · LO (0,+300) bottom · IF (+300,0) right.
    //
    // This glyph is not a choice. A circle with a multiplication sign in it has meant "mixer" in
    // every RF block diagram for sixty years, and it says the one thing about the device that a
    // reader needs: what comes out is the PRODUCT of what goes in. Drawing anything else here would
    // be inventing a private notation for the most standardised symbol in the discipline.
    //
    // The three leads are NOT interchangeable — RF·LO lands on IF and no other assignment of the
    // three does — so each carries its name. That is a departure from the rest of this library,
    // where a 2-terminal part's pins are symmetric or a polarity mark suffices; here a reader who
    // guesses wrong gets a circuit that solves and is wrong, which is the failure worth three
    // small words. LO enters from BELOW, as it does in every block diagram, so a downconverter
    // reads left to right with its local oscillator underneath.

    private static Symbol BuildMixer() => Sym([
        Circ(  0,    0,  120),                  // body circle (stroked)
        L(  -85,  -85,   85,   85),             // ✕, first stroke  (r·√2/2 ≈ 85)
        L(  -85,   85,   85,  -85),             // ✕, second stroke
        L( -300,    0, -120,    0),             // RF lead (left)
        L(  120,    0,  300,    0),             // IF lead (right)
        L(    0,  300,    0,  120),             // LO lead (bottom)
        Txt("RF", -215,  -55, fontSize: MixerPortFontSize),
        Txt("IF",  215,  -55, fontSize: MixerPortFontSize),
        Txt("LO",   75,  235, fontSize: MixerPortFontSize),
    ], SymbolKind.Mixer);

    // ── MixerD — the same device with all six nets exposed ────────────────────
    // Pins: rf+ (-300,-100) rf− (-300,+100) · lo+ (-100,+300) lo− (+100,+300) ·
    //       if+ (+300,-100) if− (+300,+100).
    //
    // A BOX rather than the circle, because six leads cannot land on a circle's edge on the
    // connection grid — they would meet it at irrational offsets and the symbol would stop being
    // drawable in the editor's own coordinates. The ✕ is kept and is the whole of the family
    // resemblance: it is the mark that says "multiplier", and it is why this reads as the same
    // device as the tile beside it rather than as a generic three-port block.
    //
    // Port names go INSIDE, beside their own pair, and the polarity marks are the same "+"/"−"
    // pair in the same SymbolPlus role the VCCS uses — a reader who has learned one ± convention
    // in this library has learned them all.

    private static Symbol BuildMixerD() => Sym([
        RRect( 0,    0,  240,  240,   12),      // body box
        L(  -85,  -85,   85,   85),             // ✕, first stroke
        L(  -85,   85,   85,  -85),             // ✕, second stroke
        L( -300, -100, -120, -100),             // rf+ lead
        L( -300,  100, -120,  100),             // rf− lead
        L(  120, -100,  300, -100),             // if+ lead
        L(  120,  100,  300,  100),             // if− lead
        L( -100,  300, -100,  120),             // lo+ lead
        L(  100,  300,  100,  120),             // lo− lead
        Txt("+", -215, -155, fontSize: PolarityFontSize, colorRole: SymbolColorRole.SymbolPlus),
        Txt("−", -215,  155, fontSize: PolarityFontSize),
        Txt("+",  215, -155, fontSize: PolarityFontSize, colorRole: SymbolColorRole.SymbolPlus),
        Txt("−",  215,  155, fontSize: PolarityFontSize),
        Txt("+", -165,  235, fontSize: PolarityFontSize, colorRole: SymbolColorRole.SymbolPlus),
        Txt("−",  165,  235, fontSize: PolarityFontSize),
        Txt("RF", -215,  -20, fontSize: MixerPortFontSize),
        Txt("IF",  215,  -20, fontSize: MixerPortFontSize),
        Txt("LO",    0,  235, fontSize: MixerPortFontSize),
    ], SymbolKind.MixerD);

    // ── P1Tone — RF power source: Term-sized box, top-half zigzag resistor,
    // bottom-half voltage-source circle with 1-cycle sine inside.
    // Pins: (0,-200) top (RF) / (0,+200) bottom (reference).
    // Same frame dimensions as Term so P1Tone reads as the same family.

    private static Symbol BuildP1Tone() => Sym([
        L(    0, -200,    0, -110),          // top lead into box (same as Term)
        RRect(0,    0,  110,  240,   12),    // frame box, SAME size as Term (y∈[-120,+120])
        // Top half: small zigzag resistor (smaller than Term's), spanning y∈[-100,-10]
        PLine(  0, -100,   0, -85,
               18, -73, -18, -55,
               18, -37, -18, -19,
                0,  -7,   0,   0),           // resistor body ends at circle top
        // Bottom half: voltage-source circle centered at (0,+55)
        Circ(  0,   55,  45),
        // Sine inside the circle: 1 cycle, fills the circle width (length = 2·r = 90)
        Sine(  0,   55,  20,    1,   90, SineAxis.Horizontal),
        L(    0,  120,    0,  200),          // bottom lead from box (same as Term)
    ], SymbolKind.P1Tone);

    // ── MOD_Source — modulated source: P1Tone's frame, leads and source resistor (the same family,
    // the same pins), but the circle holds a modulated carrier's SPECTRUM — a noise-topped channel
    // with sloped skirts over a baseline — where P1Tone has a sinusoid, so the two never read alike.
    // Pins: (0,-200) top (RF) / (0,+200) bottom (reference).

    private static Symbol BuildModSource() => Sym([
        L(    0, -200,    0, -110),
        RRect(0,    0,  110,  240,   12),
        PLine(  0, -100,   0, -85,
               18, -73, -18, -55,
               18, -37, -18, -19,
                0,  -7,   0,   0),
        Circ(  0,   55,  45),
        L(  -34,   80,   34,   80),          // frequency baseline
        PLine(-30,  80, -24,  76, -19,  50,   // lower skirt rising into the channel
              -14,  37,  -9,  41,  -4,  35,   // noise-like flat top (OFDM subcarriers)
                1,  40,   6,  36,  11,  41,
               15,  37,  19,  50,  24,  76,   // upper skirt
               30,  80),
        L(    0,  120,    0,  200),
    ], SymbolKind.ModSource);

    // ── Term — resistor-in-box, "+" (signal) and "−" (reference) pins ───────────
    // Pins: (0,-200) top "+" signal, (0,+200) bottom "−" reference.
    // Single-ended: wire "−" to Ground. Differential: wire across two DUT nodes.

    private static Symbol BuildTerm() => Sym([
        L(    0, -200,    0, -110),         // "+" lead into box top
        RRect(0,    0,  110,  240,   12),   // frame box (y∈[-120,+120])
        PLine(  0,-110,   0, -80,           // internal zigzag (termination R)
               25, -65, -25, -35,
               25,  -5, -25,  25,
               25,  55, -25,  80,
                0,  95,   0, 120),
        L(    0, +120,    0, +200),         // "−" lead from box bottom
        Txt("+", -70, -165, fontSize: PolarityFontSize, colorRole: SymbolColorRole.SymbolPlus),   // + polarity marker near top lead
        Txt("−", -70, +165, fontSize: PolarityFontSize),                                           // − polarity marker near bottom lead
    ], SymbolKind.Term);

    // ── TermG — Term with port 2 permanently grounded (brief-housekeeping-tearoff-palette-repo.md
    // §4) ────────────────────────────────────────────────────────────────────────────────────
    // R-hk-7/R-hk-8: reuses Term's OWN primitives verbatim (no redraw, no resize) plus Ground's
    // OWN primitives verbatim, translated to sit exactly at Term's port-2 location (0,+200) — the
    // same point a separately-wired GND would occupy. The combined bounding box is therefore
    // identical to Term + GND placed separately (§8 gate 7): Term's leads/box/text are untouched,
    // and Ground's stem+bars simply continue from y=+200 to y=+270 exactly as they would if Ground
    // itself were placed with its own pin (local origin) at that world point.

    private static Symbol BuildTermG() => Sym(
        [.. _term.Primitives, .. TranslateLines(_ground.Primitives, 0, 200)],
        SymbolKind.TermG);

    /// <summary>Translates a primitive list by (dx,dy) — only <see cref="LinePrimitive"/> is needed
    /// here since <see cref="BuildGround"/> draws Ground entirely out of lines.</summary>
    private static IEnumerable<SymbolPrimitive> TranslateLines(IReadOnlyList<SymbolPrimitive> prims, double dx, double dy)
        => prims.Select(p => p switch
        {
            LinePrimitive l => new LinePrimitive(l.ColorRole, l.StrokeTier, l.X1 + dx, l.Y1 + dy, l.X2 + dx, l.Y2 + dy),
            _ => throw new NotSupportedException(
                $"TranslateLines only supports {nameof(LinePrimitive)} (Ground glyph is line-only); got {p.GetType().Name}."),
        });

    // ── Pin — interface terminal: horizontal hexagon + stem, tip on the right ──
    // Port at (100,0) — on grid (multiple of 100). Total x-span −100..100 = 200.
    // Stem length 50: from hex right vertex (50,0) to port tip (100,0).
    // Hexagon: left vertex (-100,0), right vertex (50,0), height ±50.
    // Flat-top/bottom edges at x=-40 and x=10 (round numbers, aspect ratio free).
    // Num label (shown via parameters) identifies the cell interface port.

    private static Symbol BuildPin() => Sym([
        Poly(false, -55,-50,  10,-50,  50,0,  10,50,  -55,50,  -100,0),  // hexagon body
        L(50, 0,  100, 0),               // stem: hex right vertex (50,0) → port tip (100,0)
    ], SymbolKind.Pin);

    /// <summary>
    /// The size of the letter inside a probe's display — the <c>I</c> in the IProbe's ammeter window
    /// and the <c>V</c> in the VProbe's dial.
    ///
    /// <para>ONE constant, because the two are read side by side on the same schematic and a letter
    /// that is a little bigger on one of them reads as a mistake rather than as a distinction (owner,
    /// 2026-09-06). It is bounded by the SMALLER of the two frames, which is the ammeter window's
    /// ~36-unit clear height, not the VProbe's 52-unit inner ring.</para>
    /// </summary>
    private const double ProbeGlyphTextSize = 26;

    // ── IProbe — current probe / ammeter ─────────────────────────────────────
    // 2-terminal series ammeter. Pins at the BOTTOM (0,100)/(100,100), 100 apart.
    // Stems rise to a horizontal connector at y=0 carrying a right-pointing current
    // arrow (pin1 left → pin2 right). Above the connector: an ammeter window
    // (curved top/bottom via quad curves, top edge wider → angled sides). A rounded
    // rect encloses the window + arrow; the connector leads exit it to the stems.
    private static Symbol BuildIProbe() => Sym([
        L(  0, 100,   0,   0),                 // left stem  (pin1 → connector)
        L(100, 100, 100,   0),                 // right stem (pin2 → connector)
        L(  0,   0, 100,   0),                 // horizontal connector
        Poly(true, 40, -10, 60, 0, 40, 10),    // current arrow (filled), points right
        QC(35, -22, 50, -16, 65, -22),         // window bottom edge (shorter, bows down)
        QC(25, -52, 50, -58, 75, -52),         // window top edge (longer, bows up)
        L(35, -22, 25, -52),                   // window left side (angled out toward top)
        L(65, -22, 75, -52),                   // window right side (angled out toward top)
        // The quantity it reports, in the middle of its own display — the same size as the VProbe's
        // "V", so the pair reads as a pair (owner, 2026-09-06). The window's clear span at its
        // centre is ~36 tall by ~40 wide (the two edges bow apart to y = -19 and y = -55), against
        // a cap height near 19 here, so the letter sits with roughly a third of the window as air
        // above and below it and no shrinking was needed. ProbeGlyphTextSize is what keeps the two
        // symbols in step; changing it changes both.
        Txt("I", 50, -37, fontSize: ProbeGlyphTextSize),
        RRect(50, -24, 80, 84, 10),            // enclosing rounded rect (window + arrow)
    ], SymbolKind.IProbe);

    // -- VProbe -- voltage probe / net-name tap -------------------------------
    // ONE terminal, at the tip of an arrow that points down and to the LEFT, so the glyph reads as
    // "this dial is reading THAT point". Deliberately smaller than the IProbe: a VProbe hangs off a
    // wire the design is already dense around, and it is an annotation rather than a device.
    //
    // Two concentric circles rather than one, with the weights the other way round from a body
    // outline: the OUTER ring is heavy and the inner one hairline, which is how a meter face is
    // drawn and is what keeps it from reading as the mixer's or the SDD's plain circle at a glance.
    //
    // THE DIAL SITS HALF A GRID LEFT OF THE ORIGIN, at (-50, 0), so the "V" lands in the middle of a
    // grid square rather than on the corner where the origin is (owner, 2026-09-06). A probe is
    // dropped onto a wire in the middle of a design that is already dense, and centred on the origin
    // it overlapped whatever was placed on the next node up.
    //
    // The pin, and therefore the arrow's tip, does NOT move with it — the tip is the thing the user
    // aims at a wire. So the shaft and the arrowhead are re-aimed along the line from the new dial
    // centre to that same tip: the shaft starts exactly on the outer ring (centre + 34 along the
    // unit vector to the tip) and the head is the last 24 of it. Keeping the old 135-degree head
    // while the shaft came in at 116.6 would draw a bent arrow.
    private static Symbol BuildVProbe() => Sym([
        Circ(-50, 0, 34, filled: false, tier: SymbolStrokeTier.Thick),  // outer ring (heavy)
        Circ(-50, 0, 26, filled: false, tier: SymbolStrokeTier.Thin),   // inner ring (hairline)
        Txt("V", -50, 0, fontSize: ProbeGlyphTextSize),                 // the quantity it reports
        L(-65, 30, -89, 79),                                            // shaft: ring edge -> head
        Poly(true, -100, 100, -96, 75, -82, 82),                        // arrowhead, tip AT the pin
    ], SymbolKind.VProbe);

    // InitC: the VProbe's dial and arrow, reading V₀. One string, not a V and a small 0, so a rotated part still reads V₀.
    private static Symbol BuildInitC() => Sym([
        Circ(-50, 0, 34, filled: false, tier: SymbolStrokeTier.Thick),
        Circ(-50, 0, 26, filled: false, tier: SymbolStrokeTier.Thin),
        Txt("V₀", -50, 0, fontSize: 32),
        L(-65, 30, -89, 79),
        Poly(true, -100, 100, -96, 75, -82, 82),
    ], SymbolKind.InitC);

    // ── WSProbe — the stability probe (Winslow 2023, Fig. 15) ────────────────
    //
    // A STRAIGHT HORIZONTAL THROUGH: two pins 100 apart at (0,0)/(100,0), on the same line as the
    // body's own text, with a short lead from each pin to the body edge. Deliberately NOT the
    // IProbe's dropped pins, which is what it had until 2026-09-08 — an IProbe hangs BELOW the wire
    // it measures, and copying that geometry made every WSProbe dropped into a horizontal run bend
    // the wire through 90 degrees at each end. It is still placed into a wire the same way, and the
    // wire-cut affordance (SeriesPartInsertion) still has both pins on one straight segment.
    //
    // The leads stop at the body edge (x = 15 and x = 85) rather than crossing it: a line drawn
    // through the middle of the body ran straight through the G and L letters, which are the only
    // marks that tell the two terminals apart.
    //
    // The BODY is a plain square straddling that connector, with the two terminal letters inside it
    // at the ends they name — G at the left pin's end, L at the right's. Those letters are the whole
    // of what a reader uses to tell the two terminals apart, and they are the reason this is not
    // just the IProbe's ammeter window: an IProbe's terminals are interchangeable up to a sign, and
    // a WSProbe's are not. Rotating or mirroring the instance moves the DRAWING; the pin order, and
    // therefore `WSProbe:<label> nG nL`, never moves with it.
    //
    // Above the square, a TWO-HEADED arrow — the document's own mark for the probe (Fig. 15). It
    // says the quantity is BIDIRECTIONAL: ZG looks out of G and ZL out of L, and neither is "the"
    // impedance of the node. Nothing else in the library carries a double arrowhead, so it reads as
    // this part at a glance even when the letters are too small to resolve.
    //
    // The square is 70 x 70 about (50,0) — the IProbe's own body width, so the two probes sit at the
    // same visual weight on one sheet. ProbeGlyphTextSize is what keeps the letters in step with the
    // IProbe's "I" and the VProbe's "V"; changing it changes all three.
    private static Symbol BuildWSProbe() => Sym([
        L(  0,   0,  15,   0),                     // left lead  (G pin → body edge)
        L( 85,   0, 100,   0),                     // right lead (body edge → L pin)
        RRect(50, 0, 70, 70, 6),                   // the body — a square in the wire
        Txt("G", 31, 0, fontSize: ProbeGlyphTextSize),   // the generator-side terminal, at its end
        Txt("L", 69, 0, fontSize: ProbeGlyphTextSize),   // the load-side terminal, at its end
        L(22, -56, 78, -56),                       // two-headed arrow: shaft
        Poly(true, 14, -56, 28, -62, 28, -50),     //                    left head
        Poly(true, 86, -56, 72, -62, 72, -50),     //                    right head
    ], SymbolKind.WSProbe);

    // ── OscProbe — the oscillator analysis's marker (brief NZ-9) ─────────────
    //
    // The WSProbe's straight horizontal through, pins at (0,0)/(100,0), and its 70 x 70 square body, so the two probes sit at
    // the same weight on one sheet and drop into a wire the same way. Inside, one cycle of a sine — the oscillation the
    // analysis solves for — in place of the WSProbe's letters; its two terminals are interchangeable, so nothing marks them.
    private static Symbol BuildOscProbe() => Sym([
        L(  0,   0,  15,   0),                     // left lead
        L( 85,   0, 100,   0),                     // right lead
        RRect(50, 0, 70, 70, 6),                   // the body — a square in the wire
        Sine(50, 0, 16, 1, 46, SineAxis.Horizontal),
    ], SymbolKind.OscProbe);

    // ── Ground — stem + filled downward triangle (Core Graphics style) ────────
    // Pins: (0,0) — the connection point at the top of the symbol.

    private static Symbol BuildGround() => Sym([
        L(  0,   0,   0,  40),             // stem
        L(  -45,   40,   45,  40),         // first line
        L(  -30,   55,   30,  55),         // second line
        L(  -15,   70,   15,  70),         // third
    ], SymbolKind.Ground);


    // ── SDD / ZPort — N-aware rounded-rect body ───────────────────────────────
    // Body edges at ±90; port lead stubs drawn dynamically by the renderer.
    // Port-number/polarity TextPrimitives are part of the per-N symbol.
    // ZPort no longer carries the "Z" mark; identification is via the type label.

    private static Symbol BuildSddVariadicSymbol(SymbolKind kind, int n)
    {
        var ports = SymbolPortDefs.For(kind, n);
        var (w, halfH) = SymbolPortDefs.SddBodyRect(n);

        var prims = new List<SymbolPrimitive>
        {
            RRect(0, 0, w, halfH * 2, 12),
        };

        foreach (var (name, lx, ly) in ports)
        {
            bool isLeft = lx < 0;
            double ax    = isLeft ? -75.0 : 75.0;

            // The LEAD from the body edge out to the pin tip. The body is 180 wide and the pins sit
            // at +/-200, so without this there is a 110-unit gap between the box and the point a wire
            // attaches to — the wire ends in mid-air and the symbol reads as broken. Every other
            // box-with-terminals glyph here already draws it (BuildVerilogASymbol, BuildSnpSymbol);
            // the SDD and ZPort were the two that did not (owner, 2026-08-20, from the symbol-editor
            // figure, where a symbol with nothing else in it makes the gap unmissable).
            prims.Add(L(isLeft ? -w * 0.5 : w * 0.5, ly, lx, ly));

            // "+" terminal labels render in the SymbolPlus color; "−"/others stay regular.
            var role = name.EndsWith("+", StringComparison.Ordinal)
                ? SymbolColorRole.SymbolPlus
                : SymbolColorRole.SymbolLine;
            prims.Add(Txt(name, ax, ly, fontSize: SddPortLabelFontSize,
                align: isLeft ? SymbolTextAlign.Left : SymbolTextAlign.Right,
                vAlign: SymbolTextVAlign.Middle,
                colorRole: role));
        }

        return Sym(prims, kind, n);
    }

    // ── SnP — N-port Touchstone-file-backed network ──────────────────────────

    /// <summary>
    /// Returns (possibly cached) symbol primitives for an SnP component with the given params.
    /// Renderer/glyph-BB/ghost must call this instead of Primitives(Snp, n) when they know
    /// the component's actual RefNode/PinConfig/Pitch values.
    /// </summary>
    /// <param name="portLabels">The names the file's header gives its ports (<c>Port[N] = name</c>, index 0 is port 1),
    /// or null. A named port's lead reads <c>N name</c> and the body widens to hold the names; the pins, their NAMES (the
    /// port numbers a net binds to) and their positions are the numbered symbol's, so nothing that wires or hit-tests a
    /// lead can tell the two apart. Not cached: the names belong to one file, and the caller rebuilds only on a change.</param>
    public static Symbol PrimitivesForSnp(int n, bool refNode, SnpPinConfig cfg, SnpPitch pitch,
                                          IReadOnlyList<string?>? portLabels = null)
    {
        if (portLabels is not null && portLabels.Any(l => !string.IsNullOrWhiteSpace(l)))
            return BuildSnpSymbol(n, refNode, cfg, pitch, portLabels);
        var key = (n, refNode, cfg, pitch);
        if (!_snpCache.TryGetValue(key, out var sym))
            _snpCache[key] = sym = BuildSnpSymbol(n, refNode, cfg, pitch);
        return sym;
    }

    /// <summary>
    /// A plain box with a lead to each terminal. Deliberately generic: circuitRF does not know what
    /// the user's model IS — it could be a transistor, a diode, a whole subcircuit — so drawing a
    /// transistor glyph would assert something untrue on the schematic.
    ///
    /// <para><b>The leads are named by the MODEL where the model has said what they are</b>, and
    /// numbered otherwise. On a five-terminal part — drain, gate, source, bulk, thermal — numbers
    /// are the largest single source of mis-wiring, and the model has already declared each
    /// terminal's own name; drawing <c>1..5</c> over it withholds something circuitRF was told.</para>
    ///
    /// <para><b>This changes what the leads are CALLED, not what the part claims to be.</b> The body
    /// stays the generic box for exactly the reason above — naming a terminal <c>g</c> repeats the
    /// model's own word for it, where drawing a transistor would be circuitRF asserting a device
    /// class nobody stated.</para>
    /// </summary>
    /// <param name="labels">The model's own terminal names, or null/short/blank entries where it
    /// named none — each lead falls back to its number independently, so a model that names three of
    /// five terminals draws three names and two numbers rather than five numbers.</param>
    private static Symbol BuildVerilogASymbol(int n, IReadOnlyList<string>? labels = null)
    {
        var ports = SymbolPortDefs.GenerateGenericDevicePorts(n);

        float top = ports.Min(p => p.LocalY), bottom = ports.Max(p => p.LocalY);
        double cy = (top + bottom) * 0.5;
        double halfH = Math.Max((bottom - top) * 0.5 + 60, 100);
        const double halfW = 110;

        var prims = new List<SymbolPrimitive> { RRect(0, cy, halfW * 2, halfH * 2, 12) };

        for (int i = 0; i < ports.Length; i++)
        {
            var (name, lx, ly) = ports[i];
            bool onLeft = lx < 0;
            prims.Add(L(onLeft ? -halfW : halfW, ly, lx, ly));

            // With a deliberately generic body this text is the ONLY thing telling a user which lead
            // is which — the model's own word for the terminal where it gave one, its number where
            // it did not.
            string text = labels is not null && i < labels.Count
                          && !string.IsNullOrWhiteSpace(labels[i])
                        ? labels[i].Trim()
                        : name;

            prims.Add(Txt(text, onLeft ? -halfW + 15 : halfW - 15, ly,
                fontSize: SddPortLabelFontSize,
                align: onLeft ? SymbolTextAlign.Left : SymbolTextAlign.Right,
                vAlign: SymbolTextVAlign.Middle));
        }

        return Sym(prims, SymbolKind.VerilogA, n);
    }

    /// <summary>
    /// The VerilogA box drawn with a model's own terminal names.
    ///
    /// <para><b>Not cached here, unlike the numbered form.</b> That one is keyed on the terminal
    /// count alone and there are a handful of counts; this varies with the label list too, and the
    /// caller — <c>EditableSchematic.InstanceGlyph</c> — already rebuilds a glyph only when a
    /// parameter changes. GEOMETRY IS IDENTICAL to the numbered form's: same pin coordinates, same
    /// body, so nothing downstream that positions a wire or hit-tests a lead can disagree with it.</para>
    /// </summary>
    public static Symbol PrimitivesForVerilogA(int portCount, IReadOnlyList<string>? labels)
    {
        int n = portCount > 0 ? portCount : 2;

        // Nothing named: hand back the cached numbered symbol rather than building a second identical
        // one, which is the state every component placed before a file was chosen is in.
        if (labels is null || labels.Count == 0 || labels.All(string.IsNullOrWhiteSpace))
            return Primitives(SymbolKind.VerilogA, n);

        return BuildVerilogASymbol(n, labels);
    }

    /// <summary>
    /// The SnP box, drawn around port names the CALLER supplies rather than port numbers —
    /// what a <see cref="SymbolKind.SpiceModel"/> pointed at a <c>.subckt</c> shows
    /// (<see cref="SpiceModelSymbolProvider"/>).
    ///
    /// <para><b>Geometry is SnP's own, not a second copy of it.</b> Pin positions, body height and
    /// body centre all come from the same <see cref="SymbolPortDefs"/> calls
    /// <see cref="BuildSnpSymbol"/> makes, so the Pins/Pitch options mean on a subcircuit exactly
    /// what they mean on a Touchstone file — which is the whole reason those two controls are
    /// offered on both. Only the WIDTH differs: a subcircuit's ports are named (<c>vdd</c>,
    /// <c>bulk</c>) where a Touchstone's are numbered, and SnP's 200-wide body would print two
    /// four-letter names over each other.</para>
    ///
    /// <para>Not cached here: the caller keys its own cache on the file's mtime, which is the thing
    /// that can actually change. Caching by name list underneath that would hold a second copy of
    /// every symbol for no additional hit.</para>
    /// </summary>
    public static Symbol PrimitivesForNamedPortBox(
        IReadOnlyList<string> portNames, SnpPinConfig cfg, SnpPitch pitch)
    {
        ArgumentNullException.ThrowIfNull(portNames);
        int n = Math.Max(portNames.Count, 1);

        var geometry = SymbolPortDefs.GenerateSnpPorts(n, refNode: false, cfg, pitch);
        var ports = new (string Name, float LocalX, float LocalY)[geometry.Length];
        for (int i = 0; i < geometry.Length; i++)
            ports[i] = (i < portNames.Count && !string.IsNullOrWhiteSpace(portNames[i])
                            ? portNames[i]
                            : geometry[i].Name,
                        geometry[i].LocalX, geometry[i].LocalY);

        // Wide enough for the two longest names that can face each other across the body, and never
        // wider than the pins it has to stay inside of (they sit at ±200, and a lead of at least 30
        // has to remain visible or the box reads as touching the wire).
        int longest = ports.Max(q => q.Name.Length);
        double halfW = Math.Clamp(60 + longest * 9.0, 100, 170);

        return BuildPortBox(ports, n, cfg, pitch, halfW * 2);
    }

    private static Symbol BuildSnpSymbol(int n, bool refNode, SnpPinConfig cfg, SnpPitch pitch,
                                         IReadOnlyList<string?>? portLabels = null)
    {
        var ports = SymbolPortDefs.GenerateSnpPorts(n, refNode, cfg, pitch);
        if (portLabels is null)
            return BuildPortBox(ports, n, cfg, pitch, SymbolPortDefs.SnpBodyRect(n, cfg, pitch).W, fontSize: SnpPortLabelFontSize);

        // The text beside each lead: the port's own name in place of its number, kept short (a longer one is cut, ~
        // marking the cut), and the number where the file names none.
        var text = new string[ports.Length];
        for (int i = 0; i < ports.Length; i++)
        {
            string number = ports[i].Name;
            text[i] = int.TryParse(number, out int k) && k >= 1 && k <= portLabels.Count
                      && Minimal(portLabels[k - 1]) is { Length: > 0 } label
                ? label
                : number;
        }
        // NamedPortBox's width rule: room for the longest text, inside the ±200 pins.
        // the per-character width scales with the font, which is larger here than in NamedPortBox
        int longest = text.Max(t => t.Length);
        double perChar = 9.0 * SnpPortLabelFontSize / SddPortLabelFontSize;
        double halfW = Math.Clamp(60 + longest * perChar, SymbolPortDefs.SnpBodyRect(n, cfg, pitch).W * 0.5, 170);
        return BuildPortBox(ports, n, cfg, pitch, halfW * 2, text, SnpPortLabelFontSize);

        static string Minimal(string? name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "";
            string s = name.Trim();
            return s.Length <= SnpPortLabelMaxChars ? s : s[..(SnpPortLabelMaxChars - 1)] + "~";
        }
    }

    /// <summary>
    /// The EM Field Data block: the SnP's box, pins and pin geometry, with the 3D view's field plot glyph (three broad waves) across its
    /// middle, so a glance tells it from a Touchstone file. <paramref name="portNames"/> are its record's, or null before one is chosen.
    /// </summary>
    public static Symbol PrimitivesForEmFieldData(int n, IReadOnlyList<string?>? portNames)
    {
        var box = BuildSnpSymbol(n, false, SnpPinConfig.Standard, SnpPitch.Loose, portNames);
        float cy = SymbolPortDefs.SnpBodyCenterYPublic(n, SnpPinConfig.Standard, SnpPitch.Loose);
        var prims = new List<SymbolPrimitive>(box.Primitives);
        for (int k = -1; k <= 1; k++)
        {
            var wave = Sine(0, cy + 24 * k, 7, 2, 72, SineAxis.Horizontal);
            wave.StrokeTier = SymbolStrokeTier.Thick;
            prims.Add(wave);
        }
        return new Symbol(prims, box.Pins);
    }

    /// <summary>
    /// The Deembed block (brief-de-3): the SnP's box, pins and pin geometry for the same parameters, with S⁻¹ across its body, so a
    /// glance tells a block that removes a network from one that adds it. The superscript is drawn as a second, smaller, raised
    /// text rather than as U+207B, which not every face the renderer may fall back to carries.
    /// </summary>
    public static Symbol PrimitivesForDeembed(int n, bool refNode, SnpPinConfig cfg, SnpPitch pitch,
                                              IReadOnlyList<string?>? portLabels = null)
    {
        if (portLabels is null || portLabels.All(string.IsNullOrWhiteSpace))
        {
            var key = (n, refNode, cfg, pitch);
            if (!_deembedCache.TryGetValue(key, out var cached))
                _deembedCache[key] = cached = BuildDeembedSymbol(n, refNode, cfg, pitch, null);
            return cached;
        }
        return BuildDeembedSymbol(n, refNode, cfg, pitch, portLabels);
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(int, bool, SnpPinConfig, SnpPitch), Symbol> _deembedCache = new();

    private static Symbol BuildDeembedSymbol(int n, bool refNode, SnpPinConfig cfg, SnpPitch pitch, IReadOnlyList<string?>? portLabels)
    {
        var box = BuildSnpSymbol(n, refNode, cfg, pitch, portLabels);
        float cy = SymbolPortDefs.SnpBodyCenterYPublic(n, cfg, pitch);
        var prims = new List<SymbolPrimitive>(box.Primitives)
        {
            Txt("S", -8, cy + 4, fontSize: 56, align: SymbolTextAlign.Right, vAlign: SymbolTextVAlign.Middle),
            Txt("−1", -6, cy - 18, fontSize: 32, align: SymbolTextAlign.Left, vAlign: SymbolTextVAlign.Middle),
        };
        return new Symbol(prims, box.Pins);
    }

    /// <summary>The longest port name an SnP lead shows; a longer one is cut to it, ending in <c>~</c>.</summary>
    internal const int SnpPortLabelMaxChars = 8;

    /// <summary>
    /// The shared body-and-leads drawing for every box-shaped N-port glyph: SnP's numbered ports and
    /// a SpiceModel subcircuit's named ones. <paramref name="ports"/> supplies the pins as placed;
    /// <paramref name="n"/> is the SIGNAL port count (a Ref pin is not one of them) and is what the
    /// height and centre are measured from.
    /// </summary>
    private static Symbol BuildPortBox(
        (string Name, float LocalX, float LocalY)[] ports,
        int n, SnpPinConfig cfg, SnpPitch pitch, double w, IReadOnlyList<string>? labelText = null,
        double fontSize = SddPortLabelFontSize)
    {
        float halfH = SymbolPortDefs.SnpBodyRect(n, cfg, pitch).HalfH;
        float cy = SymbolPortDefs.SnpBodyCenterYPublic(n, cfg, pitch);

        double bodyTop  = cy - halfH, bodyBot = cy + halfH;
        double bodyLeft = -w * 0.5,   bodyRight = +w * 0.5;

        var prims = new List<SymbolPrimitive> { RRect(0, cy, w, halfH * 2, 12) };

        for (int pi = 0; pi < ports.Length; pi++)
        {
            var (pinName, lx, ly) = ports[pi];
            // The pin keeps its own name (what a net binds to); only the text drawn beside it can differ.
            string name = labelText is not null && pi < labelText.Count ? labelText[pi] : pinName;
            // Lead from the nearest body edge to the pin tip.
            if      (lx < 0)       prims.Add(L(bodyLeft,  ly, lx, ly));
            else if (lx > 0)       prims.Add(L(bodyRight, ly, lx, ly));
            else if (ly < bodyTop) prims.Add(L(0, bodyTop, 0, ly));   // top pin (3-port port 3)
            else                   prims.Add(L(0, bodyBot, 0, ly));   // bottom / Ref

            // Label inside the body; Ref gets "Ref" text, signal pins get port number.
            if (lx < 0 || (lx == 0 && n == 1))
                prims.Add(Txt(name, bodyLeft + 20, ClampInsideBody(ly, bodyTop, bodyBot),
                    fontSize, SymbolTextAlign.Left, SymbolTextVAlign.Middle));
            else if (lx > 0)
                prims.Add(Txt(name, bodyRight - 20, ClampInsideBody(ly, bodyTop, bodyBot),
                    fontSize, SymbolTextAlign.Right, SymbolTextVAlign.Middle));
            else if (pinName == "Ref")
                prims.Add(Txt("Ref", 0, bodyBot - 22, fontSize,
                    SymbolTextAlign.Center, SymbolTextVAlign.Middle));
            else   // top-center pin (3-port port 3)
                prims.Add(Txt(name, 0, bodyTop + 22, fontSize,
                    SymbolTextAlign.Center, SymbolTextVAlign.Middle));
        }

        var pins = ports.Select((d, i) => new SymbolPin(d.LocalX, d.LocalY, i, d.Name)).ToList();
        SymbolPinSides.Assign(pins);
        return new Symbol(prims, pins);

        static double ClampInsideBody(double y, double top, double bot)
            => Math.Min(bot - 22, Math.Max(top + 22, y));
    }

    // ── VAR — port-less box with "VAR" label ─────────────────────────────────

    private static Symbol BuildVar() => Sym([
        L(-80, -60,  80, -60),   // top
        L( 80, -60,  80,  60),   // right
        L( 80,  60, -80,  60),   // bottom
        L(-80,  60, -80, -60),   // left
        Txt("VAR", 0, 0, fontSize: VarLabelFontSize, align: SymbolTextAlign.Center, vAlign: SymbolTextVAlign.Middle),
    ], SymbolKind.Var);

    // ── MEAS — port-less box with "=" motif (measurement equations) ──────────

    private static Symbol BuildMeas() => Sym([
        L(-80, -60,  80, -60),   // top
        L( 80, -60,  80,  60),   // right
        L( 80,  60, -80,  60),   // bottom
        L(-80,  60, -80, -60),   // left
        L(-40, -15,  40, -15),   // upper equals bar
        L(-40,  15,  40,  15),   // lower equals bar
    ], SymbolKind.Meas);

    // ── Mutual — 0-port coupling annotation: letter M + two outward-curved arrows ──
    // No electrical pins. Two gentle curves flank the M glyph, each a QuadCurve tracing what used
    // to be a 25°-wide slice of a huge (center=(0,110), R=110) Arc — same endpoints, same ~2.6-unit
    // sagitta, visually identical, but NOT an ArcPrimitive any more: SymbolGeometry.ComputeBb bounds
    // an Arc by its full CONTAINING CIRCLE (conservative, correct for an arc that is a real fraction
    // of its circle), and for a 25° sliver of an R=110 circle that circle's own box (y: 0→220) swamps
    // the glyph's real content (y: −35→45), pulling every ComputeBb-driven centering — the Palette
    // tile, the Symbol Editor canvas, the schematic's own selection box — down so the visible M+arcs
    // rendered pinned to the top (owner report, 2026-08-16). QuadCurve bounds on its own small local
    // control polygon instead, which is what fixes it.
    // Arrowheads computed so each triangle base is exactly orthogonal to its curve's original arc
    // at the outer endpoint (230° and 310°).  CW-tangent at θ = (−sin θ, cos θ).
    //   Left  tip=(−75,30); base corners=(−66,9) and (−54,25).
    //   Right tip=( 75,30); base corners=( 66,9) and ( 54,25).
    // RoundedRect frames the full content (M + curves + arrowheads) with ~15 u margin.

    private static Symbol BuildMutual() => Sym([
        Txt("M", 0, 0, fontSize: 36, align: SymbolTextAlign.Center, vAlign: SymbolTextVAlign.Middle),
        RRect(0, 5, 200, 80, 8),
        QC(-71, 26, -52, 10, -28, 4),   // left curve  (was: A(0, 110, 110, 230, 25))
        QC( 71, 26,  52, 10,  28, 4),   // right curve (was: A(0, 110, 110, 285, 25))
        Poly(true, -75,30, -66,9, -54,25),   // left arrowhead
        Poly(true,  75,30,  66,9,  54,25),   // right arrowhead
    ], SymbolKind.Mutual);

    // ── TLIN — ideal lossless transmission line: horizontal 2-port box with leads ──
    // Pins: (−200,0) left / (+200,0) right (horizontal, ground-referenced).
    // A rounded-rect body (read as a line segment) with two horizontal leads. A thin
    // centre line through the body evokes the conductor; the box distinguishes it from
    // the generic 2-port and the lumped elements.
    private static Symbol BuildTline() => Sym([
        L(-200,   0,  -90,   0),            // left lead
        L(  90,   0,  200,   0),            // right lead
        RRect( 0,  0,  180,  90,  18),      // body (rounded rect, x∈[−90,90], y∈[−45,45])
        L( -60,   0,   60,   0),            // centre conductor line through the body
    ], SymbolKind.Tline);

    // ── CLIN — ideal coupled line pair: two parallel horizontal lines in one rounded body ──
    // Pins: 1 (−200,−100) top-left · 2 (+200,−100) top-right · 3 (−200,+100) bottom-left ·
    // 4 (+200,+100) bottom-right. Line A (pins 1→2) runs on top, line B (pins 3→4) below it,
    // lead to lead through TLIN's own rounded body, so the pair reads as two TLINs side by side.
    // The port numbers sit just outside the body by each lead, as the coupler's do.
    private static Symbol BuildCLine() => Sym([
        RRect( 0,  0,  180, 300,  18),      // body, x∈[−90,90], y∈[−150,150]
        L(-200, -100,  200, -100),          // line A, lead to lead
        L(-200,  100,  200,  100),          // line B, lead to lead
        Txt("1", -145, -135, fontSize: MixerPortFontSize),
        Txt("2",  145, -135, fontSize: MixerPortFontSize),
        Txt("3", -145,  140, fontSize: MixerPortFontSize),
        Txt("4",  145,  140, fontSize: MixerPortFontSize),
    ], SymbolKind.CLine);

    // ── The physical coupled pairs — CLIN's four pins (1/2 line A on top, 3/4 line B below), each lead
    // jogging in to a strip drawn as MLIN's unfilled trace body, so they read as microstrip artwork. ──

    // MCLIN — two strips side by side, a narrow gap between them: the plan view of an edge-coupled pair.
    private static Symbol BuildMCLine() => Sym([
        PLine(-200, -100,  -95, -100,  -95, -40),     // pin 1 lead into strip A's left end
        PLine( 200, -100,   95, -100,   95, -40),     // pin 2
        PLine(-200,  100,  -95,  100,  -95,  40),     // pin 3 into strip B
        PLine( 200,  100,   95,  100,   95,  40),     // pin 4
        RRect(0, -25, 230, 30, 8),                     // strip A
        RRect(0,  25, 230, 30, 8),                     // strip B
        Txt("1", -150, -125, fontSize: MixerPortFontSize),
        Txt("2",  150, -125, fontSize: MixerPortFontSize),
        Txt("3", -150,  130, fontSize: MixerPortFontSize),
        Txt("4",  150,  130, fontSize: MixerPortFontSize),
    ], SymbolKind.MCLine);

    // MCLINN — N strips side by side at MCLIN's pitch, each lead fanning in from its pin to its strip's end: near ends
    // 1..N at the left, far ends N + 1..2N at the right. VARIADIC on N, cached per N.
    private static Symbol BuildMCLineN(int n)
    {
        var prims = new List<SymbolPrimitive>();
        for (int k = 1; k <= n; k++)
        {
            float yp = (2 * k - n - 1) * 100, ys = (2 * k - n - 1) * 25;
            prims.Add(PLine(-200, yp, -160, yp, -115, ys));
            prims.Add(PLine( 200, yp,  160, yp,  115, ys));
            prims.Add(RRect(0, ys, 230, 30, 8));
            prims.Add(Txt($"{k}", -180, yp - 25, fontSize: MixerPortFontSize));
            prims.Add(Txt($"{n + k}", 180, yp - 25, fontSize: MixerPortFontSize));
        }
        return Sym(prims, SymbolKind.MCLineN, 2 * n);
    }

    // Package — the body seen from above, its leads crossing the outline: a wire in from the board, the lead, and its inner end
    // where the bond wire lands. The middle is left open for the die. VARIANT on the package type, cached per type.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Symbol> _packageCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>One package type's symbol (<see cref="PackageFrame"/>).</summary>
    public static Symbol PrimitivesForPackage(PackageType package) => _packageCache.GetOrAdd(package.Name, _ => BuildPackage(package));

    private static Symbol BuildPackage(PackageType package)
    {
        const float body = 200f, leadIn = 60f, leadOut = 140f, halfWidth = 35f;
        var f = PackageFrame.Of(package);
        var prims = new List<SymbolPrimitive> { RRect(0, 0, 2 * (f.HalfX + body), 2 * (f.HalfY + body), 20) };

        // Pin 1's corner.
        prims.Add(Circ(-f.HalfX - body + 45, -f.HalfY - body + 45, 14, filled: true));

        for (int k = 0; k < f.Slots.Count; k++)
        {
            var slot = f.Slots[k];
            bool upright = slot.Side is SmtSide.Top or SmtSide.Bottom, pad = package.PadName is not null && k == f.Slots.Count - 1;
            var (ix, iy) = slot.Point(f, 0);
            var (ax, ay) = slot.Point(f, leadIn);
            var (bx, by) = slot.Point(f, leadOut);
            var (ox, oy) = slot.Point(f, PackageFrame.LeadLength);
            prims.Add(L(ix, iy, ax, ay));
            prims.Add(L(bx, by, ox, oy));
            // The pad is a plate wider than a lead.
            float w = pad ? 80f : halfWidth;
            prims.Add(upright ? Poly(pad, ax - w, ay, ax + w, ay, bx + w, by, bx - w, by)
                              : Poly(pad, ax, ay - w, ax, ay + w, bx, by + w, bx, by - w));
            string label = pad && package.Surface is not null ? "PAD" : slot.Name;
            var (tx, ty) = slot.Point(f, body + 10);
            prims.Add(slot.Side switch
            {
                SmtSide.Left  => Txt(label, tx, ty - 30, MixerPortFontSize, SymbolTextAlign.Right),
                SmtSide.Right => Txt(label, tx, ty - 30, MixerPortFontSize, SymbolTextAlign.Left),
                SmtSide.Top   => Txt(label, tx + 12, ty - 30, MixerPortFontSize, SymbolTextAlign.Left),
                _             => Txt(label, tx + 12, ty + 35, MixerPortFontSize, SymbolTextAlign.Left),
            });
        }
        return Sym(prims, SymbolKind.Package, defs: f.Pins());
    }

    // MCLA — a box round three staggered strips, 1 and 2 leading in from the sides and each end pin (E1, E2, …) from the
    // top or the bottom, where SymbolPortDefs puts them. VARIADIC on the pin count, cached per count.
    private static Symbol BuildMcla(int pins)
    {
        var defs = SymbolPortDefs.For(SymbolKind.Mcla, pins);
        float x = defs[1].LocalX, y = defs.Length > 2 ? -defs[2].LocalY : 400f;
        var prims = new List<SymbolPrimitive>
        {
            RRect(0, 0, 2 * x - 200, 2 * y - 200, 12),
            PLine(-x, 0, -x + 100, 0),
            PLine( x, 0,  x - 100, 0),
            Txt("1", -x + 40, -25, fontSize: MixerPortFontSize),
            Txt("2",  x - 40, -25, fontSize: MixerPortFontSize),
        };
        for (int k = -1; k <= 1; k++) prims.Add(RRect(k * 40, k * 60, 240, 30, 8));
        foreach (var (name, px, py) in defs.Skip(2))
        {
            float inward = py < 0 ? 100 : -100;
            prims.Add(PLine(px, py, px, py + inward));
            prims.Add(Txt(name, px + 30, py + inward / 2, fontSize: 18, align: SymbolTextAlign.Left));
        }
        return Sym(prims, SymbolKind.Mcla, pins);
    }

    // BCLIN — two strips on different layers, offset from each other, with a ground plane drawn above
    // and below them: the broadside stripline pair.
    private static Symbol BuildBCLine() => Sym([
        PLine(-200, -100,  -95, -100,  -95, -32),
        PLine( 200, -100,   95, -100,   95, -32),
        PLine(-200,  100,  -95,  100,  -95,  32),
        PLine( 200,  100,   95,  100,   95,  32),
        RRect(-10, -18, 210, 28, 8),                    // strip A, upper layer
        RRect( 10,  18, 210, 28, 8),                    // strip B, lower layer, offset
        L(-75, -70, 75, -70),                           // upper ground
        L(-75,  70, 75,  70),                           // lower ground
        Txt("1", -150, -125, fontSize: MixerPortFontSize),
        Txt("2",  150, -125, fontSize: MixerPortFontSize),
        Txt("3", -150,  130, fontSize: MixerPortFontSize),
        Txt("4",  150,  130, fontSize: MixerPortFontSize),
    ], SymbolKind.BCLine);

    // MBCLIN — BCLIN's two offset strips over ONE ground: no plane above, the microstrip variant.
    private static Symbol BuildMBCLine() => Sym([
        PLine(-200, -100,  -95, -100,  -95, -32),
        PLine( 200, -100,   95, -100,   95, -32),
        PLine(-200,  100,  -95,  100,  -95,  32),
        PLine( 200,  100,   95,  100,   95,  32),
        RRect(-10, -18, 210, 28, 8),
        RRect( 10,  18, 210, 28, 8),
        L(-75,  70, 75,  70),                           // the one ground
        L(-55,  80, 55,  80),
        Txt("1", -150, -125, fontSize: MixerPortFontSize),
        Txt("2",  150, -125, fontSize: MixerPortFontSize),
        Txt("3", -150,  130, fontSize: MixerPortFontSize),
        Txt("4",  150,  130, fontSize: MixerPortFontSize),
    ], SymbolKind.MBCLine);

    // ── Match — the standard filter glyph: three stacked sine waves in a square body, with a ─────
    // slash struck through every wave the network BLOCKS (match.md §8.4).
    // Pins: (−200,0) left = port 1 = Termination 1 side / (+200,0) right, matching TLIN's own
    // horizontal 2-port convention.
    //
    // **The three waves read as a frequency axis, high at the top.** Which two carry a slash is
    // therefore the whole content of the glyph, and it follows the network's form (owner, 2026-08-28):
    //   Bandpass — top and bottom struck, the middle wave passes.
    //   Lowpass  — the top TWO struck; the lowest frequency passes.
    //   Highpass — the bottom TWO struck; the highest frequency passes.
    // A multiband design (match.md §18) is bandpass in every band, so it is drawn as two or three
    // SMALLER bandpass glyphs instead — side by side for dual-band, and two-below-one for tri-band,
    // which says "several passbands" in the one place a single stack of three waves cannot.
    //
    // The slashes are PLAIN LINES while the waves are SinePrimitives, and the primitive is the
    // only one of the two that knows anything about the glyph — so the strikethrough reads as a
    // strikethrough only if the lines are drawn to cross the waves geometrically, at every rotation
    // and mirrored. They are therefore centred on their own wave and just long enough (±14 in x,
    // against the waves' ±60) to overhang the wave's own local amplitude at both ends — owner,
    // 2026-08-19: "much shorter", then "make them half as long" (±28 x 50 -> ±14 x 26, half the
    // length, same slope and same centre). Every slash runs the same way, DOWNWARD from left to
    // right, so a pair reads as one annotation rather than as a cross.
    //
    // The 4-unit offset off the wave's own centre is load-bearing, not cosmetic: a slash centred
    // exactly on its wave's own centre passes THROUGH the point the wave itself passes through, and
    // two segments meeting at a shared point do not strictly cross — which
    // MatchComponentPlacementTests' strike-through check, quite correctly, reads as "not struck
    // through". Outer waves are nudged toward the middle and the middle wave downward, which is the
    // only choice that has to be made and the one that keeps a lowpass's two slashes parallel.

    /// <summary>Centre-to-centre spacing of the three stacked waves, symbol-local units.</summary>
    private const double MatchWaveGap    = 55;
    private const double MatchWaveAmp    = 16;
    private const double MatchWaveLength = 120;
    private const double MatchSlashHalfX = 14;
    private const double MatchSlashHalfY = 13;
    private const double MatchSlashNudge = 4;

    private static Symbol BuildMatch() => BuildMatchVariant(NetworkForm.Bandpass, 1);

    /// <summary>
    /// Per-instance <c>Match</c> symbol: the wave stack follows <paramref name="form"/>, and a
    /// <paramref name="bandCount"/> above 1 replaces it with that many smaller bandpass stacks
    /// (match.md §8.4, §18). Cached per (form, bandCount), mirroring the Tuner and SnP paths.
    ///
    /// <para>DISPLAY-ONLY, like <c>ShowBias</c>: the engine reads the <c>Design</c> payload and
    /// nothing else, so the glyph is a second RENDERING of the design, never a second input to it.
    /// It is driven by the <c>Form</c> and <c>Bands</c> echo parameters the Designer rewrites on
    /// every commit — the same echoes that used to be drawn as text beside the symbol.</para>
    /// </summary>
    public static Symbol PrimitivesForMatch(NetworkForm form, int bandCount)
    {
        int bands = bandCount < 1 ? 1 : bandCount > 3 ? 3 : bandCount;
        if (bands == 1 && form == NetworkForm.Bandpass) return _match;   // the cached default
        var key = (form, bands);
        if (!_matchCache.TryGetValue(key, out var sym))
            _matchCache[key] = sym = BuildMatchVariant(form, bands);
        return sym;
    }

    private static Symbol BuildMatchVariant(NetworkForm form, int bandCount)
    {
        var prims = new List<SymbolPrimitive>
        {
            L(-200,   0, -110,   0),                 // left lead
            L( 110,   0,  200,   0),                 // right lead
            RRect( 0,  0,  220, 220,  18),           // square body
            // The pins numbered inside the box (GitHub #131): the two sides are designed for their own impedances.
            ArmNumber("1", -92, 0), ArmNumber("2", 92, 0),
        };

        // Scale and placement of each wave stack inside the 220 × 220 body. A stack is
        // ±(gap + amp) tall and ±length/2 wide before scaling, so at these three scales every group
        // clears the body wall and, for the multiband cases, its neighbours.
        switch (bandCount)
        {
            // The side stacks stop short of the pin numbers at ±92.
            case 2:
                MatchWaveStack(prims, NetworkForm.Bandpass, 0.45, -42, 0);
                MatchWaveStack(prims, NetworkForm.Bandpass, 0.45,  42, 0);
                break;
            case 3:
                MatchWaveStack(prims, NetworkForm.Bandpass, 0.45,   0, -45);
                MatchWaveStack(prims, NetworkForm.Bandpass, 0.45, -42,  45);
                MatchWaveStack(prims, NetworkForm.Bandpass, 0.45,  42,  45);
                break;
            default:
                MatchWaveStack(prims, form, 1.0, 0, 0);
                break;
        }

        return Sym(prims, SymbolKind.Match);
    }

    /// <summary>
    /// One stack of three waves centred at (cx, cy) and scaled by <paramref name="s"/>, with the
    /// blocked waves of <paramref name="form"/> struck through.
    /// </summary>
    private static void MatchWaveStack(List<SymbolPrimitive> prims, NetworkForm form,
                                       double s, double cx, double cy)
    {
        // Index 0 = top = the highest frequency the glyph depicts, 2 = bottom = the lowest.
        bool[] struck = form switch
        {
            NetworkForm.Lowpass  => [true,  true,  false],
            NetworkForm.Highpass => [false, true,  true ],
            // The middle wave is the stopband. The two outer waves pass.
            NetworkForm.Bandstop => [false, true,  false],
            _                    => [true,  false, true ],
        };

        for (int i = 0; i < 3; i++)
        {
            double wy = cy + (i - 1) * MatchWaveGap * s;
            prims.Add(Sine(cx, wy, MatchWaveAmp * s, 1, MatchWaveLength * s, SineAxis.Horizontal));
            if (!struck[i]) continue;
            // Toward the middle for the outer waves; downward for the middle one.
            double nudge = (i == 2 ? -MatchSlashNudge : MatchSlashNudge) * s;
            prims.Add(L(cx - MatchSlashHalfX * s, wy + nudge - MatchSlashHalfY * s,
                        cx + MatchSlashHalfX * s, wy + nudge + MatchSlashHalfY * s));
        }
    }

    // ══ System-level blocks (brief-sys-1-symbols-and-palette.md) ══════════════════════════════
    //
    // Ten glyphs for the level ABOVE a transistor, where a signal path is a chain of named boxes.
    // Two conventions are inherited from the mixer and are not redesigned here: a signal block reads
    // LEFT TO RIGHT (inputs left, outputs right, a third port at the bottom), and a block whose
    // leads are NOT interchangeable labels them — a reader who connects the wrong one gets a circuit
    // that solves and is wrong. A block whose leads ARE interchangeable (the SPST switch, the
    // attenuator) is left unlabelled, because a name on a symmetric pin is noise that reads as
    // meaning.

    /// <summary>
    /// A straight arrow from (x1,y1) to (x2,y2): the shaft, shortened by the head's own length, and
    /// a filled triangular head whose TIP lands exactly on (x2,y2).
    ///
    /// <para>The shaft is shortened rather than drawn full length because a stroked line running the
    /// whole way into a filled head thickens its spine at the join — visible at the zoom a schematic
    /// is actually read at, and the sort of thing that reads as a drawing mistake.</para>
    /// </summary>
    private static void ArrowTo(List<SymbolPrimitive> prims,
                                double x1, double y1, double x2, double y2,
                                double headLen = 30, double headHalfW = 14)
    {
        double dx = x2 - x1, dy = y2 - y1;
        double len = Math.Sqrt(dx * dx + dy * dy);
        if (len < 1e-9) return;
        double ux = dx / len, uy = dy / len;      // along the arrow
        double nx = -uy,      ny = ux;            // across it
        double bx = x2 - headLen * ux, by = y2 - headLen * uy;   // the head's base centre
        prims.Add(L(x1, y1, bx, by));
        prims.Add(Poly(true, x2, y2,
                             bx + headHalfW * nx, by + headHalfW * ny,
                             bx - headHalfW * nx, by - headHalfW * ny));
    }

    /// <summary>
    /// A filled arrowhead sitting ON a circular arc at angle <paramref name="endDeg"/>, pointing
    /// along the direction of travel — clockwise when <paramref name="cw"/>, otherwise anticlockwise.
    /// Degrees are Skia's: 0 is +x and a POSITIVE sweep turns clockwise on screen, because +y is down.
    /// </summary>
    private static PolygonPrimitive ArcArrowhead(double cx, double cy, double r, double endDeg, bool cw,
                                                 double headLen = 34, double headHalfW = 15)
    {
        double a  = endDeg * Math.PI / 180.0;
        double px = cx + r * Math.Cos(a), py = cy + r * Math.Sin(a);
        // The tangent at that point, in the direction the arc was drawn.
        double tx = -Math.Sin(a), ty = Math.Cos(a);
        if (!cw) { tx = -tx; ty = -ty; }
        double nx = -ty, ny = tx;
        double bx = px - headLen * tx * 0.5, by = py - headLen * ty * 0.5;
        double sx = px + headLen * tx * 0.5, sy = py + headLen * ty * 0.5;
        return Poly(true, sx, sy, bx + headHalfW * nx, by + headHalfW * ny,
                                  bx - headHalfW * nx, by - headHalfW * ny);
    }

    // ── Balun — a transformer inside a system-block frame ─────────────────────
    // Pins: UNB (-300,0) left · BAL+ (300,-100) · BAL- (300,+100) right.
    //
    // The box keeps it in the same family as its neighbours; the coils say what it is; and the
    // single left lead against a ± pair on the right says which end is unbalanced without spending
    // text on it. The polarity marks are the same "+"/"-" pair in the same SymbolPlus role the VCCS
    // and MixerD use — a reader who has learned one ± convention in this library has learned them all.

    private static Symbol BuildBalun() => Sym([
        RRect( 0,    0,  240,  300,   12),      // body, x in [-120,120]  y in [-150,150]
        A(  -45,  -60,   30,   90,  180),       // primary coil, three arcs bulging -x
        A(  -45,    0,   30,   90,  180),
        A(  -45,   60,   30,   90,  180),
        A(   45,  -60,   30,  -90,  180),       // secondary coil, three arcs bulging +x
        A(   45,    0,   30,  -90,  180),
        A(   45,   60,   30,  -90,  180),
        L(   -8,  -80,   -8,   80),             // transformer core, two lines
        L(    8,  -80,    8,   80),
        L( -300,    0, -120,    0),             // UNB lead
        L(  120, -100,  300, -100),             // BAL+ lead
        L(  120,  100,  300,  100),             // BAL- lead
        Txt("+", 215, -155, fontSize: PolarityFontSize, colorRole: SymbolColorRole.SymbolPlus),
        Txt("−", 215,  155, fontSize: PolarityFontSize),
    ], SymbolKind.Balun);

    // ── Circulator — the universal circle with a rotation arrow ───────────────
    // Pins: 1 (-300,0) · 2 (+300,0) · 3 (0,+300).
    //
    // The arrow is the whole content of the symbol, and it is DYNAMIC: `Direction = CW` circulates
    // 1 -> 2 -> 3 -> 1 and `CCW` reverses it. A circulator drawn without saying which way it turns
    // is a component whose entire behaviour is unstated, so the glyph states it.
    //
    // The arc's ~100 degree GAP sits at the top of the circle in both directions, which is the one
    // place no port lead arrives, so the gap never reads as a break in a connection.

    /// <summary>
    /// Per-instance <c>Circulator</c> symbol: the rotation arrow follows <paramref name="dir"/>.
    /// Cached per direction, mirroring the Match and Tuner paths.
    /// </summary>
    public static Symbol PrimitivesForCirculator(CirculatorDirection dir)
    {
        if (!_circulatorCache.TryGetValue(dir, out var sym))
            _circulatorCache[dir] = sym = BuildCirculator(dir);
        return sym;
    }

    private static Symbol BuildCirculator(CirculatorDirection dir)
    {
        bool cw = dir == CirculatorDirection.CW;
        // CW  sweeps +260 from -60, ending at 200 (upper left).
        // CCW sweeps -260 from 240, ending at -20 (upper right).
        double start = cw ? -60 : 240;
        double sweep = cw ? 260 : -260;
        return Sym([
            Circ(0, 0, 150),                                  // body circle
            A(0, 0, 80, start, sweep),                         // the rotation arrow's arc
            ArcArrowhead(0, 0, 80, start + sweep, cw),         // its head, at the arc's end
            L(-300,   0, -150,   0),
            L( 150,   0,  300,   0),
            L(   0, 150,    0, 300),
            Txt("1", -215, -30, fontSize: MixerPortFontSize),
            Txt("2",  215, -30, fontSize: MixerPortFontSize),
            Txt("3",   60, 235, fontSize: MixerPortFontSize),
        ], SymbolKind.Circulator);
    }

    // ── Switch (SPST) and SwitchD (SPDT) — drawn in the position they are SET to ──
    // SPST pins: (-300,0) · (+300,0), interchangeable and therefore unlabelled.
    // SPDT pins: COM (-300,0) · T1 (+300,-100) · T2 (+300,+100), which are NOT.
    //
    // Both are DYNAMIC on `State`, and that is the whole point: a switch drawn in the position it is
    // actually set to is readable at a glance, and a `State` swept parametrically then reads off the
    // schematic rather than out of the sweep definition.

    /// <summary>Per-instance SPST <c>Switch</c> symbol — the blade closed or lifted.</summary>
    /// <param name="state">
    /// Anything that is not <see cref="SwitchState.On"/> is drawn OPEN, including the undefined
    /// values <c>Enum.TryParse</c> hands back for a <c>State</c> outside 0…1. That is the model's own
    /// rule — a <c>State</c> naming a throw that does not exist closes nothing — and normalizing here
    /// rather than at each call site is also what keeps the cache to two entries when a sweep walks
    /// <c>State</c> over a range.
    /// </param>
    public static Symbol PrimitivesForSwitch(SwitchState state)
    {
        if (state != SwitchState.On) state = SwitchState.Off;
        if (!_switchCache.TryGetValue(state, out var sym))
            _switchCache[state] = sym = BuildSwitch(state);
        return sym;
    }

    private static Symbol BuildSwitch(SwitchState state) => Sym([
        L(-300, 0, -100, 0),                    // leads
        L( 100, 0,  300, 0),
        state == SwitchState.On
            ? L(-100, 0, 100,   0)              // the blade, closed
            : L(-100, 0,  80, -90),             // the blade, lifted
        Circ(-100, 0, 12, filled: true),        // the two contacts, drawn OVER the blade so the
        Circ( 100, 0, 12, filled: true),        // pivot reads as a pivot rather than as a crossing
    ], SymbolKind.Switch);

    /// <summary>
    /// Per-instance SPDT <c>SwitchD</c> symbol — the blade on the throw it is set to, or parked
    /// between them when it is on neither.
    /// </summary>
    /// <param name="thrown">
    /// Anything that is not a real throw — <see cref="SwitchThrow.None"/> for the engine's
    /// <c>State = 0</c>, and the undefined values <c>Enum.TryParse</c> hands back for anything above
    /// 2 — normalizes to <see cref="SwitchThrow.None"/>. That is the model's own rule (a <c>State</c>
    /// naming a throw that does not exist closes nothing), it is what stops the three-way test below
    /// from having an else branch that draws a connection, and it keeps the cache to three entries
    /// when a sweep walks <c>State</c> over a range.
    /// </param>
    public static Symbol PrimitivesForSwitchD(SwitchThrow thrown)
    {
        if (thrown is not (SwitchThrow.T1 or SwitchThrow.T2)) thrown = SwitchThrow.None;
        if (!_switchDCache.TryGetValue(thrown, out var sym))
            _switchDCache[thrown] = sym = BuildSwitchD(thrown);
        return sym;
    }

    // The blade PIVOTS about the common contact and keeps its length: closed, it runs from (-100,0)
    // to a contact at (100,∓100), which is sqrt(200² + 100²) ≈ 223.6 long at ∓26.57°. "Neither" is
    // the same blade at 0°, dead between the two throws — so its tip lands at x ≈ -100 + 223.6, in
    // the gap, level with nothing and touching neither contact. Drawing it SHORTER would read as a
    // blade that had been trimmed rather than one that had been moved.
    private const double SwitchDOpenBladeTipX = 124;   // -100 + round(sqrt(200*200 + 100*100))

    private static Symbol BuildSwitchD(SwitchThrow thrown) => Sym([
        L(-300,    0, -100,    0),              // COM lead
        L( 100, -100,  300, -100),              // T1 lead
        L( 100,  100,  300,  100),              // T2 lead
        thrown switch
        {
            SwitchThrow.T1 => L(-100, 0, 100, -100),                    // blade to throw 1
            SwitchThrow.T2 => L(-100, 0, 100,  100),                    // blade to throw 2
            _              => L(-100, 0, SwitchDOpenBladeTipX, 0),      // on neither
        },
        Circ(-100,    0, 12, filled: true),
        Circ( 100, -100, 12, filled: true),
        Circ( 100,  100, 12, filled: true),
        Txt("1", 165, -155, fontSize: MixerPortFontSize),
        Txt("2", 165,  155, fontSize: MixerPortFontSize),
    ], SymbolKind.SwitchD);

    // ── Amp — the amplifier triangle ──────────────────────────────────────────
    // Pins: IN (-300,0) · OUT (+300,0).
    //
    // Nothing inside it. The gain shows as the parameter label under the symbol, which is where a
    // reader looks for a number — and a triangle with a number written inside it is the one
    // amplifier drawing that stops being readable the moment the number has three digits.

    private static Symbol BuildAmp() => Sym([
        Poly(false, -140, -150, -140, 150, 160, 0),   // the amplifier triangle, stroked
        L(-300, 0, -140, 0),
        L( 160, 0,  300, 0),
    ], SymbolKind.Amp);

    // ── Coupler and the two hybrids — one body, one arrow, one pin layout ─────
    // Pins: 1 IN (-300,-100) · 2 THRU (+300,-100) · 3 CPL (+300,+100) · 4 ISO (-300,+100).
    //
    // THREE tiles over ONE engine component and one drawing: the 90° hybrid is that component at
    // 3.01 dB and quadrature, the 180° hybrid the same at anti-phase, and the only thing that
    // differs on the page is the phase written inside the frame — because the only thing that
    // differs is the phase.
    //
    // The two arms run straight THROUGH the body, leads and all, because that is what a coupler is:
    // two transmission lines that happen to be close to each other. The arrow does the real work —
    // it is what separates the coupled port from the isolated one, and a coupler drawn without it is
    // ambiguous in exactly the way that produces a silently wrong circuit.
    //
    // A hybrid's phase label is placed to the LEFT of centre, NOT at it. The arrow crosses the
    // body's exact centre on its way from the main arm to the coupled one, so a label centred there
    // is struck through by it — precisely what a coordinate list hides and a reader sees
    // immediately. One x for both hybrids, chosen so the WIDER of the two ("180°") still clears the
    // frame: at -85 the 4-character label clears the frame by ~26 and the arrow by ~36, and the
    // 3-character one has more room again.

    /// <summary>Symbol-local x of a hybrid's phase label. See the note above for why it is not 0.</summary>
    private const double HybridPhaseLabelX = -85;

    private static Symbol BuildCoupler(SymbolKind kind)
    {
        var prims = new List<SymbolPrimitive>
        {
            RRect(0, 0, 320, 300, 12),          // body, x in [-160,160]  y in [-150,150]
            L(-300, -100, 300, -100),           // the main arm, lead to lead
            L(-300,  100, 300,  100),           // the coupled arm
        };
        ArrowTo(prims, -40, -100, 40, 100);     // coupling: main arm -> coupled arm
        string phase = kind switch
        {
            SymbolKind.Hybrid90  => "90°",
            SymbolKind.Hybrid180 => "180°",
            _                    => "",         // a plain coupler states its coupling as a parameter
        };
        if (phase.Length > 0) prims.Add(Txt(phase, HybridPhaseLabelX, 0, fontSize: 44));
        prims.Add(Txt("1", -215, -140, fontSize: MixerPortFontSize));
        prims.Add(Txt("2",  215, -140, fontSize: MixerPortFontSize));
        prims.Add(Txt("3",  215,  145, fontSize: MixerPortFontSize));
        prims.Add(Txt("4", -215,  145, fontSize: MixerPortFontSize));
        return Sym(prims, kind);
    }

    // ── Filter — Match's glyph, by construction ───────────────────────────────
    // Pins: (-200,0) · (+200,0) — Match's own pins, at Match's own spacing.
    //
    // THE FILTER GLYPH IS THE MATCH GLYPH: the same picture, not a related one (owner decision,
    // 2026-08-31). Impedance matching is a form of filtering, the two are built out of the same
    // idea, and a library that draws them the same way says so. It is built by reusing Match's own
    // primitive list rather than by copying its geometry — the TermG pattern — so the two are
    // identical BY CONSTRUCTION and cannot drift apart when either is next touched.
    //
    // The duplicate is deliberate. The two are told apart on the schematic by their type label and
    // their instance name (FLT1 against MN1), which is the same way the five FET laws — which also
    // share one glyph — are told apart today.
    //
    // bandCount is always 1: a filter has ONE band. A multi-band MATCH is a different statement
    // about a different component, and drawing a filter as several stacks would claim a passband
    // count it has no parameter for.

    /// <summary>Per-instance <c>Filter</c> symbol — Match's own primitives for the same form.</summary>
    public static Symbol PrimitivesForFilter(NetworkForm form)
    {
        if (!_filterCache.TryGetValue(form, out var sym))
            _filterCache[form] = sym = Sym([.. PrimitivesForMatch(form, 1).Primitives], SymbolKind.Filter);
        return sym;
    }

    // ── Atten — the pinched bowtie ────────────────────────────────────────────
    // Pins: (-300,0) · (+300,0), interchangeable and therefore unlabelled.
    //
    // Two filled triangles meeting at a point read as "signal made smaller", and the shape collides
    // with nothing else in the library. The loss shows as the parameter label.

    private static Symbol BuildAtten() => Sym([
        RRect(0, 0, 240, 160, 12),                    // body, x in [-120,120]  y in [-80,80]
        Poly(true, -80, -60, -80, 60, 0, 0),          // the bowtie, left half
        Poly(true,  80, -60,  80, 60, 0, 0),          // and right half
        L(-300, 0, -120, 0),
        L( 120, 0,  300, 0),
    ], SymbolKind.Atten);

    // ── Delay — a square carrying τ ───────────────────────────────────────────
    // Pins: (-300,0) · (+300,0), interchangeable and therefore unlabelled, as the attenuator's are.
    //
    // A square block with the Greek tau in it — the letter a delay is written with — at the size
    // the hybrids' phase label is NOT: this is the whole glyph, not a qualifier on one, so it fills
    // the body. The delay's value shows as the parameter label.

    private static Symbol BuildDelay() => Sym([
        RRect(0, 0, 200, 200, 12),                    // body, x in [-100,100]  y in [-100,100]
        Txt("τ", 0, 0, fontSize: 120),
        L(-300, 0, -100, 0),
        L( 100, 0,  300, 0),
    ], SymbolKind.Delay);

    // ── Propagation Channel — an antenna, its waves, an antenna (brief-pch-6) ──
    // Pins: tx (-300,0) · rx (+300,0), NOT interchangeable: the channel carries tx to rx and nothing back. A square body, as the
    // delay's, with the leads stopping at its edges; inside, two antennas in the schematic antenna symbol — a short mast under an
    // open triangle standing on its point, never a V, which reads as the letter Y — and three arcs leaving the transmit
    // antenna's triangle towards the receive antenna. Each antenna spans y in [-21, 21], centred in the body, so the drawing
    // reads as a radio path and says which way it runs.

    private static Symbol BuildPropagationChannel() => PrimitivesForPropagationChannel(2);

    /// <summary>
    /// brief-pch-8 R-pch8-1 — the channel drawn with only the pins it has: <paramref name="pins"/> is
    /// <see cref="SymbolPortDefs"/>'s code for it (2 both, 1 the receive pin alone, 3 the transmit pin alone, 0 none: an end that
    /// names an instance has no pin, and its lead is not drawn).
    /// </summary>
    public static Symbol PrimitivesForPropagationChannel(int pins)
    {
        bool tx = pins is 2 or 3, rx = pins is 1 or 2;
        var prims = new List<SymbolPrimitive> { RRect(0, 0, 200, 200, 12) };      // body, x in [-100,100]  y in [-100,100]
        if (tx) prims.Add(L(-300, 0, -100, 0));                                   // the tx lead, to the body's edge
        prims.AddRange([
            L(-55, 21, -55, -1),                          // the transmit antenna: its mast
            Poly(false, -67, -21, -43, -21, -55, -1),     // and its triangle, on its point
            A(-55, -11, 24, -35, 70),                     // the waves, leaving towards the receive antenna
            A(-55, -11, 37, -35, 70),
            A(-55, -11, 50, -35, 70),
            L(55, 21, 55, -1),                            // the receive antenna
            Poly(false, 43, -21, 67, -21, 55, -1),
        ]);
        if (rx) prims.Add(L(100, 0, 300, 0));                                     // the rx lead, from the body's edge
        // the pins are the code's (Sym treats 0 as "the default"), so a channel with no pin is built here
        var defs = SymbolPortDefs.For(SymbolKind.PropagationChannel, pins);
        var pinList = defs.Select((d, i) => new SymbolPin(d.LocalX, d.LocalY, i, d.Name)).ToList();
        SymbolPinSides.Assign(pinList);
        return new Symbol(prims, pinList);
    }

    // ── Phase Shifter — a square carrying φ (brief-paa-4) ─────────────────────
    // Pins: (-300,0) · (+300,0), interchangeable, as the delay's are. The delay's body with an italic φ, the letter a phase is
    // written with, where the delay has τ: the two blocks that move a phase read as a pair. Middle centres the font's LINE box
    // (ascent + descent), and φ hangs below the baseline: in IBM Plex Sans Italic at 120 its ink centre is 25 units below that
    // box's, so the anchor sits 25 above the body's centre to put the ink there.

    private static Symbol BuildPhaseShifter() => Sym([
        RRect(0, 0, 200, 200, 12),                    // body, x in [-100,100]  y in [-100,100]
        Txt("φ", 0, -25, fontSize: 120, fontStyle: SymbolFontStyle.Italic),
        L(-300, 0, -100, 0),
        L( 100, 0,  300, 0),
    ], SymbolKind.PhaseShifter);

    // ── Combiner — N paths fanning into one ───────────────────────────────────
    // Pins: S (+300,0) · paths 1…N at (-300, (2k − N − 1)·100). VARIADIC on N, cached per N.
    //
    // Each path's lead runs into the body and on to one junction, from which the common line leaves
    // for S: the fan IS the statement that N become one (or, read the other way, one becomes N). The
    // port numbers sit on the leads, outside the body, as the mixer's port names do.

    private static Symbol BuildCombiner(int n)
    {
        double half = (n - 1) * 100 + 80;
        var prims = new List<SymbolPrimitive>
        {
            RRect(0, 0, 240, 2 * half, 12),                   // body, x in [-120,120]
            L(60, 0, 300, 0),                                 // the common line, junction to S
            Circ(60, 0, 10, filled: true),                    // the junction
            Txt("S", 230, -24, fontSize: SddPortLabelFontSize),
        };
        for (int k = 1; k <= n; k++)
        {
            double y = (2 * k - n - 1) * 100;
            prims.Add(L(-300, y, -120, y));                   // the lead, pin to body edge
            prims.Add(L(-120, y, 60, 0));                     // and on into the junction
            prims.Add(Txt($"{k}", -230, y - 24, fontSize: SddPortLabelFontSize));
        }
        return Sym(prims, SymbolKind.Combiner, n);
    }

    // ── Phased Antenna Array — the aperture drawn (brief-paa-5, docs/design/phased-array.md §4.6) ──
    // Feed mode: one pin F at (-300,0), its lead to the body at x = -120 as the Combiner's; the body holds the aperture seen from
    // boresight, one square per element up to 8 × 8 (a larger array draws its top-left 8 × 8 with an ellipsis and "Rows × Cols"
    // beneath), and a beam lobe leaves its front face on the right, tilted by θ0 with "θ0 30°  φ0 0°" beside it when the weights are a
    // steer(). Elements mode: pins 1…N down the left at (-300, (k−1)·100) — anchored at pin 1 so adding rows (D6 keeps every existing
    // number) adds pins below and moves none — the body growing as the Combiner's, ±80 beyond the outer pins, the aperture on the right
    // with its four corner elements numbered. An element switched off is drawn hollow. VARIANT on PhasedArrayGlyph, cached per variant.

    private static int _phasedArrayBuilds;

    /// <summary>How many Phased Antenna Array symbols have been built (gate 4: one per variant, however many instances draw it).</summary>
    public static int PhasedArrayBuilds => Volatile.Read(ref _phasedArrayBuilds);

    /// <summary>R-paa5-4 — the symbol of one variant, cached per variant.</summary>
    public static Symbol PrimitivesForPhasedArray(PhasedArrayGlyph glyph)
        => _phasedArrayCache.GetOrAdd(glyph, g => { Interlocked.Increment(ref _phasedArrayBuilds); return BuildPhasedArray(g); });

    /// <summary>The variant a caller with no instance draws for <paramref name="portCount"/> pins: the default (Feed, 4 × 4, boresight) for
    /// one, else Elements mode on the most nearly square lattice of that many elements.</summary>
    private static PhasedArrayGlyph NoInstanceGlyph(int portCount)
    {
        if (portCount <= 1) return PhasedArrayGlyph.Default;
        int rows = (int)Math.Floor(Math.Sqrt(portCount));
        while (portCount % rows != 0) rows--;
        return new PhasedArrayGlyph(false, rows, portCount / rows, false, "", null, null);
    }

    private const double ArrayCell = 40, ArraySquare = 26;

    private static Symbol BuildPhasedArray(PhasedArrayGlyph g)
    {
        var prims = new List<SymbolPrimitive>();
        int rd = Math.Min(g.Rows, PhasedArrayGlyph.ThumbnailSide), cd = Math.Min(g.Cols, PhasedArrayGlyph.ThumbnailSide);
        bool moreCols = g.Cols > cd, moreRows = g.Rows > rd;
        double shift = g.Tri && rd > 1 ? ArrayCell / 2 : 0;
        double gridW = cd * ArrayCell + shift, gridH = rd * ArrayCell;
        double thumbW = gridW + (moreCols ? ArrayCell : 0);
        double thumbH = gridH + (moreRows ? ArrayCell : 0) + (moreCols || moreRows ? 60 : 0);
        const double left = -120;

        if (g.Feed)
        {
            double w = Math.Max(thumbW + 80, 200), h = Math.Max(thumbH + 80, 200);
            prims.Add(RRect(left + w / 2, 0, w, h, 12));
            prims.Add(L(-300, 0, left, 0));
            Thumbnail(prims, g, left + (w - thumbW) / 2, -thumbH / 2, rd, cd, moreRows, moreCols, numbered: false);
            Lobe(prims, g, left + w);
            var feedPin = new List<SymbolPin> { new(-300, 0, 0, "F") };
            SymbolPinSides.Assign(feedPin);
            return new Symbol(prims, feedPin);
        }

        int n = g.Count;
        if (n == 1)
        {
            prims.Add(RRect(0, 0, 240, 240, 12));
            prims.Add(L(-300, 0, left, 0));
            Thumbnail(prims, g, -ArrayCell / 2, -ArrayCell / 2, 1, 1, false, false, numbered: false);
            return Sym(prims, SymbolKind.PhasedArray, 1);
        }
        double top = -80, bottom = (n - 1) * 100 + 80;
        double width = Math.Max(240, thumbW + 140);
        prims.Add(RRect(left + width / 2, (top + bottom) / 2, width, bottom - top, 12));
        for (int k = 1; k <= n; k++)
        {
            double y = (k - 1) * 100;
            prims.Add(L(-300, y, left, y));
            prims.Add(Txt($"{k}", -230, y - 24, fontSize: SddPortLabelFontSize));
        }
        Thumbnail(prims, g, left + width - 60 - thumbW, (top + bottom) / 2 - thumbH / 2, rd, cd, moreRows, moreCols, numbered: true);
        return Sym(prims, SymbolKind.PhasedArray, n);
    }

    /// <summary>The aperture seen from boresight from its top-left corner (<paramref name="x0"/>, <paramref name="y0"/>): a square per drawn
    /// element, hollow when switched off, a triangular lattice's odd rows offset by half a cell; an ellipsis and the size when it is cut
    /// to its top-left corner; and in Elements mode the four corner elements' numbers (1, Cols, N − Cols + 1, N), so D6 is visible.</summary>
    private static void Thumbnail(List<SymbolPrimitive> prims, PhasedArrayGlyph g, double x0, double y0, int rd, int cd,
                                  bool moreRows, bool moreCols, bool numbered)
    {
        var off = g.OffSet;
        double half = ArraySquare / 2;
        (double X, double Y) Centre(int r, int c) => (x0 + c * ArrayCell + (g.Tri && r % 2 == 1 ? ArrayCell / 2 : 0) + ArrayCell / 2, y0 + r * ArrayCell + ArrayCell / 2);
        for (int r = 0; r < rd; r++)
            for (int c = 0; c < cd; c++)
            {
                var (x, y) = Centre(r, c);
                prims.Add(Poly(!off.Contains(r * g.Cols + c + 1), x - half, y - half, x + half, y - half, x + half, y + half, x - half, y + half));
            }
        double gridW = cd * ArrayCell + (g.Tri && rd > 1 ? ArrayCell / 2 : 0), gridH = rd * ArrayCell;
        // The ellipses are drawn, three dots each, rather than written: the symbol font has no vertical ellipsis.
        void Dots(double cx, double cy, bool across)
        {
            for (int i = -1; i <= 1; i++) prims.Add(Circ(cx + (across ? i * 10 : 0), cy + (across ? 0 : i * 10), 3.5, filled: true));
        }
        if (moreCols) Dots(x0 + gridW + ArrayCell / 2, y0 + gridH / 2, across: true);
        if (moreRows) Dots(x0 + gridW / 2, y0 + gridH + ArrayCell / 2, across: false);
        if (moreRows || moreCols)
            prims.Add(Txt($"{g.Rows} × {g.Cols}", x0 + (gridW + (moreCols ? ArrayCell : 0)) / 2,
                          y0 + gridH + (moreRows ? ArrayCell : 0) + 28, fontSize: 38));
        if (!numbered) return;

        // The corners: each number beside its own element, outside the grid (beyond the ellipsis when the array was cut).
        const double gap = 30, size = 28;
        double right = x0 + gridW + (moreCols ? ArrayCell : 0) + 4, bottom = y0 + gridH + (moreRows ? ArrayCell : 0);
        int n = g.Count;
        prims.Add(Txt("1", x0 - 4, y0 - gap / 2 - 4, fontSize: size, align: SymbolTextAlign.Left));
        if (g.Cols > 1) prims.Add(Txt($"{g.Cols}", right, y0 - gap / 2 - 4, fontSize: size, align: SymbolTextAlign.Right));
        if (g.Rows > 1)
        {
            prims.Add(Txt($"{n - g.Cols + 1}", x0 - 4, bottom + gap / 2 + 4, fontSize: size, align: SymbolTextAlign.Left));
            if (g.Cols > 1) prims.Add(Txt($"{n}", right, bottom + gap / 2 + 4, fontSize: size, align: SymbolTextAlign.Right));
        }
    }

    /// <summary>The beam: a lobe leaving the aperture's front face at (<paramref name="x"/>, 0), tilted up by θ0 (clamped to ±80°) with the
    /// steering written beside it; along boresight, with no text, when the weights are not a resolved steer().</summary>
    private static void Lobe(List<SymbolPrimitive> prims, PhasedArrayGlyph g, double x)
    {
        const double length = 200;
        double theta = g.Steered ? Math.Clamp(g.ThetaDeg!.Value, -80, 80) * Math.PI / 180 : 0;
        double ca = Math.Cos(theta), sa = Math.Sin(theta);
        var pts = new List<double>();
        for (int i = 0; i <= 40; i++)
        {
            // A beam pattern in polar form, r = L·cos⁶α: narrow where it leaves the face, round at its tip.
            double a = -Math.PI / 2 + Math.PI * i / 40, r = length * Math.Pow(Math.Cos(a), 6);
            double u = r * Math.Cos(a), v = r * Math.Sin(a);
            pts.Add(x + u * ca + v * sa);
            pts.Add(-u * sa + v * ca);                       // screen y is down: a positive θ0 tilts up
        }
        prims.Add(Poly(false, [.. pts]));
        if (!g.Steered) return;
        double ty = theta >= 0 ? 70 : -70;
        prims.Add(Txt($"θ0 {g.ThetaDeg}°  φ0 {g.PhiDeg}°", x + 20, ty, fontSize: 36, align: SymbolTextAlign.Left));
    }

    // ── Duplexer — a junction that splits into two filters ────────────────────
    // Pins: ANT (-300,0) · TX (+300,-100) · RX (+300,+100).
    //
    // One junction splitting into two filters is what a duplexer IS, and the glyph says so: the two
    // branches carry MATCH's own passband stack, at 0.45 scale, so the block reads as "two filters"
    // in the same visual language the filter tile uses.
    //
    // Two details are owner corrections, 2026-08-31, and both are the kind a rendered figure makes
    // obvious and a coordinate list hides. The ANT lead runs from its PIN all the way to the body
    // edge — a port whose lead stops short of the frame reads as unconnected. And the TX and RX
    // labels sit INSIDE the body, beside their own stack rather than above it, because that is where
    // the room is: at 0.45 scale a stack reaches |y| = 122 including its strike lines, leaving 38
    // units to the frame at |y| = 160, and a 30-point label cannot fit in that with clearance at
    // both ends. Beside, the stack spans x in [28,82], so a label centred at x = 130 clears the
    // waves by 31 and the frame by 24 — and it names the arm it is level with.

    private static Symbol BuildDuplexer()
    {
        var prims = new List<SymbolPrimitive>
        {
            RRect(0, 0, 340, 320, 14),          // body, x in [-170,170]  y in [-160,160]
            L(-300,   0, -170,   0),            // ANT lead, pin to body edge
            L(-170,   0,  -90,   0),            // the common line, into the junction
            L( -90,   0,  -30, -90),            // and its two arms
            L( -90,   0,  -30,  90),
        };
        MatchWaveStack(prims, NetworkForm.Bandpass, 0.45, 55, -90);   // TX passband
        MatchWaveStack(prims, NetworkForm.Bandpass, 0.45, 55,  90);   // RX passband
        prims.Add(L(170, -100, 300, -100));
        prims.Add(L(170,  100, 300,  100));
        prims.Add(Txt("TX", 130, -90, fontSize: MixerPortFontSize));
        prims.Add(Txt("RX", 130,  90, fontSize: MixerPortFontSize));
        return Sym(prims, SymbolKind.Duplexer);
    }

    // ── Microstrip built-ins (brief-L5a-pcell-contract-and-microstrip.md) ──────────
    // Every body element below is an UNFILLED RoundedRectPrimitive (RRect never sets Filled, which
    // defaults false) — the same "give it thickness, no fill" convention BuildTline already uses,
    // applied consistently across all four so they read as one family rather than TLIN-plus-three-
    // odd-ones-out.

    private static Symbol BuildMlin() => Sym([
        L(-200,   0,  -90,   0),
        L(  90,   0,  200,   0),
        RRect(0, 0, 180, 60, 12),   // trace body with thickness, unfilled
    ], SymbolKind.Mlin);

    // CPWG and SLIN (brief-artsch-1) are MLIN's trace with what tells them apart drawn beside it, on the
    // same pins: CPWG the two coplanar grounds running along both edges, SLIN the two planes, drawn as
    // lines longer than the trace so they read as planes rather than as more copper beside it.
    private static Symbol BuildCpwg() => Sym([
        L(-200,   0,  -90,   0),
        L(  90,   0,  200,   0),
        RRect(0,   0, 180, 44, 10),    // the strip
        RRect(0, -50, 180, 20,  4),    // coplanar ground
        RRect(0,  50, 180, 20,  4),    // coplanar ground
    ], SymbolKind.Cpwg);

    private static Symbol BuildSlin() => Sym([
        L(-200,   0,  -90,   0),
        L(  90,   0,  200,   0),
        RRect(0, 0, 180, 44, 10),      // the strip
        L(-120, -52, 120, -52),        // plane above
        L(-120,  52, 120,  52),        // plane below
    ], SymbolKind.Slin);

    // GSLIN — CPWG's strip and grounds between SLIN's planes.
    private static Symbol BuildGslin() => Sym([
        L(-200,   0,  -90,   0),
        L(  90,   0,  200,   0),
        RRect(0, 0, 180, 36, 10),
        RRect(0, -41, 180, 18, 4), RRect(0, 41, 180, 18, 4),
        L(-120, -66, 120, -66), L(-120, 66, 120, 66),
    ], SymbolKind.Gslin);

    // CPW — CPWG's strip and grounds, the grounds open at the outside: no plane closes them.
    private static Symbol BuildCpw() => Sym([
        L(-200,   0,  -90,   0),
        L(  90,   0,  200,   0),
        RRect(0, 0, 180, 44, 10),
        PLine(-90, -64, -90, -40, 90, -40, 90, -64),
        PLine(-90,  64, -90,  40, 90,  40, 90,  64),
    ], SymbolKind.Cpw);

    // COAX — the cable: the shield's round ends, and the inner conductor coming out of the near one.
    private static Symbol BuildCoax() => Sym([
        L(-200,   0, -106,   0),
        L(  90,   0,  200,   0),
        QC(-90, -40, -106, -40, -106, 0), QC(-106, 0, -106, 40, -90, 40),
        QC( 90, -40,   74, -40,   74, 0), QC(  74, 0,   74, 40,  90, 40),
        QC( 90, -40,  106, -40,  106, 0), QC( 106, 0,  106, 40,  90, 40),
        L( -90, -40,  90, -40),
        L( -90,  40,  90,  40),
    ], SymbolKind.Coax);

    // SCLIN, CPWGCLIN, CPWCLIN and GSCLIN — MCLIN's two strips, with SLIN's planes, CPWG's or CPW's coplanar grounds or the first two beside them.
    private static Symbol BuildSidePair(SymbolKind kind) => Sym([
        PLine(-200, -100, -140, -100, -140, -19, -100, -19),
        PLine( 200, -100,  140, -100,  140, -19,  100, -19),
        PLine(-200,  100, -140,  100, -140,  19, -100,  19),
        PLine( 200,  100,  140,  100,  140,  19,  100,  19),
        RRect(0, -19, 200, 26, 8),
        RRect(0,  19, 200, 26, 8),
        .. kind switch
        {
            SymbolKind.Sclin  => new SymbolPrimitive[] { L(-120, -58, 120, -58), L(-120, 58, 120, 58) },
            SymbolKind.Gsclin => [RRect(0, -52, 200, 16, 4), RRect(0, 52, 200, 16, 4), L(-120, -76, 120, -76), L(-120, 76, 120, 76)],
            SymbolKind.Cpwclin => [PLine(-100, -74, -100, -50, 100, -50, 100, -74), PLine(-100, 74, -100, 50, 100, 50, 100, 74)],
            _                 => [RRect(0, -58, 200, 20, 4), RRect(0, 58, 200, 20, 4)],
        },
        Txt("1", -170, -125, fontSize: MixerPortFontSize),
        Txt("2",  170, -125, fontSize: MixerPortFontSize),
        Txt("3", -170,  130, fontSize: MixerPortFontSize),
        Txt("4",  170,  130, fontSize: MixerPortFontSize),
    ], kind);

    // A real right-angle bend — pin 1 left (input arm, R-pc-3's own origin/+X convention), pin 2
    // DOWN so wiring to it is a natural vertical run. The body is ONE unfilled outline polygon (the
    // union of the horizontal and vertical arms, mitered at the corner) rather than two overlapping
    // RoundedRects — two independently-stroked rects sharing a corner region drew crossing/
    // overlapping lines there; a single traced outline reads as one continuous bent trace.
    private static Symbol BuildMBend() => Sym([
        L(-200,   0, -180,   0),
        Poly(false, -180,-25,  25,-25,  25,180,  -25,180,  -25,25,  -180,25),   // L-shaped body outline
        L(   0, 180,    0, 200),
    ], SymbolKind.MBend);

    // MCurve — MBend's pins and arms, but the corner is a smooth quarter-annulus (two concentric
    // curves) instead of an L with a corner: the glyph says "radiused bend" at a glance. Symbolic
    // only; the instance's own Radius and Angle shape the artwork, not this outline.
    private static Symbol BuildMCurve() => Sym([
        L(-200,   0, -180,   0),
        QC(-180,-25,   25,-25,   25,180),     // outer edge
        L(  25, 180,  -25, 180),
        QC( -25,180,  -25, 25, -180, 25),     // inner edge
        L(-180,  25, -180,-25),
        L(   0, 180,    0, 200),
    ], SymbolKind.MCurve);

    // MMiter — MBend's pins and arms with the outer corner cut by a deep 45° chamfer and a thin
    // dashed diagonal marking the cut: the glyph says "mitred bend" where MBend's square L says
    // "corner". Symbolic only; the instance's own M and Angle shape the artwork.
    private static Symbol BuildMMiter() => Sym([
        L(-200,   0, -180,   0),
        Poly(false, -180,-25,  -35,-25,  25,35,  25,180,  -25,180,  -25,25,  -180,25),   // chamfered L outline
        L(   0, 180,    0, 200),
    ], SymbolKind.MMiter);

    // MGap — MLIN's trace body cut in two: two stubs on MLIN's pins with an open break between their
    // facing ends, so the glyph reads as "a line with a gap in it" rather than as a capacitor.
    private static Symbol BuildMGap() => Sym([
        L(-200,   0, -150,   0),
        RRect(-90, 0, 120, 60, 12),   // stub ending at the gap's left edge (x = -30)
        RRect( 90, 0, 120, 60, 12),   // stub starting at the gap's right edge (x = +30)
        L( 150,   0,  200,   0),
    ], SymbolKind.MGap);

    // MRadial — a sector drawn at the instance's own Angle, its far edge a true arc (ArcPrimitive), on MLIN's left pin, which never
    // moves. One sector (Sides = 1): a lead to x = -150, the sector's narrow end there 50 wide, fanning out to the right, its arc
    // centred on the sector's apex (behind the narrow end, where the two edges meet) and 300 beyond the narrow end along the axis. A
    // butterfly (Sides = 2): the layout's two sectors back to back, turned so they fan up and down from a waist at the origin and the
    // lead comes in along their shared narrow end, as a butterfly hangs off a line; 160 each way. Each arc is drawn as two halves, so
    // neither reaches half a circle and SymbolGeometry.ComputeBb bounds it by the arc itself, not its whole circle. VARIANT on
    // RadialStubGlyph, cached per variant.

    /// <summary>The MRADIAL symbol of one variant, cached per variant.</summary>
    public static Symbol PrimitivesForRadialStub(RadialStubGlyph glyph) => _radialStubCache.GetOrAdd(glyph, BuildMRadial);

    private static Symbol BuildMRadial(RadialStubGlyph g)
    {
        const double hw = 25;                                   // half the narrow end
        double half = g.AngleDeg * Math.PI / 360.0;
        double back = g.AngleDeg >= 180 ? 0 : hw / Math.Tan(half);   // the apex, this far behind the narrow end
        var prims = new List<SymbolPrimitive>();

        // One sector about axis angle `axisDeg` (degrees clockwise from +x, y down), its narrow end centred on (nx, ny).
        void Sector(double nx, double ny, double axisDeg, double length, bool narrowEnd)
        {
            double ax = Math.Cos(axisDeg * Math.PI / 180), ay = Math.Sin(axisDeg * Math.PI / 180);
            double cx = nx - ax * back, cy = ny - ay * back, r = back + length;
            double a1 = axisDeg * Math.PI / 180 - half, a2 = axisDeg * Math.PI / 180 + half;
            // the narrow end's two corners, across the axis
            double c1x = nx + ay * hw, c1y = ny - ax * hw, c2x = nx - ay * hw, c2y = ny + ax * hw;
            prims.Add(PLine(c1x, c1y, cx + r * Math.Cos(a1), cy + r * Math.Sin(a1)));
            prims.Add(PLine(c2x, c2y, cx + r * Math.Cos(a2), cy + r * Math.Sin(a2)));
            if (narrowEnd) prims.Add(L(c1x, c1y, c2x, c2y));
            prims.Add(A(cx, cy, r, axisDeg - g.AngleDeg / 2.0, g.AngleDeg / 2.0));
            prims.Add(A(cx, cy, r, axisDeg, g.AngleDeg / 2.0));
        }

        if (g.Butterfly)
        {
            prims.Add(L(-200, 0, -hw, 0));
            Sector(0, 0, -90, 160, narrowEnd: false);           // up
            Sector(0, 0, 90, 160, narrowEnd: false);            // down
        }
        else
        {
            prims.Add(L(-200, 0, -150, 0));
            Sector(-150, 0, 0, 300, narrowEnd: true);
        }
        return Sym(prims, SymbolKind.MRadial);
    }

    /// <summary>
    /// The number of the pin at the end of one arm, drawn inside the body as an SnP box numbers its pins (GitHub #131): a part
    /// whose pins differ (W1/W2/W3, Z1/Z2) must say which is which after it is mirrored or turned. A text's anchor moves with the
    /// arm and its glyphs are never mirrored, so the number stays on its own arm and reads the right way round.
    /// </summary>
    private static TextPrimitive ArmNumber(string pin, double x, double y) => Txt(pin, x, y, SnpPortLabelFontSize);

    // Through line (pins 1/2, left/right) + branch (pin 3, DOWN — +Y is down in this codebase) —
    // R-pc-3's own "pin 1 origin, through +X to pin 2, branch +Y to pin 3" convention. The body is
    // ONE unfilled outline polygon (the union of the through-line and branch arms) — no overlapping
    // RoundedRects, no filled junction dot; the T-shaped outline itself is unambiguous.
    private static Symbol BuildMTee() => Sym([
        L(-200,    0, -180,    0),
        L( 180,    0,  200,    0),
        L(   0,  180,    0,  200),
        Poly(false, -180,-25,  180,-25,  180,25,  25,25,  25,180,  -25,180,  -25,25,  -180,25),   // T-shaped body outline
        ArmNumber("1", -150, 0), ArmNumber("2", 150, 0), ArmNumber("3", 0, 150),
    ], SymbolKind.MTee);

    // Four arms, numbered as MTEE's (1 left, 2 right, 3 down, 4 up), traced as ONE unfilled cross-shaped outline polygon — no
    // overlapping RoundedRects, no filled junction dot; the plus-sign outline is unambiguous.
    private static Symbol BuildMCross() => Sym([
        L( 180,    0,  200,    0),
        L(-200,    0, -180,    0),
        L(   0, -200,    0, -180),
        L(   0,  180,    0,  200),
        Poly(false, -25,-180,  25,-180,  25,-25,  180,-25,  180,25,  25,25,  25,180,  -25,180,  -25,25,  -180,25,  -180,-25,  -25,-25),   // cross-shaped body outline
        ArmNumber("1", -150, 0), ArmNumber("2", 150, 0), ArmNumber("3", 0, 150), ArmNumber("4", 0, -150),
    ], SymbolKind.MCross);

    // MTaper — a trapezoid body (thicker at pin 1/W1, tapering to pin 2/W2), unfilled outline —
    // the glyph's own visual taper is symbolic (not to the instance's actual W1/W2 ratio).
    private static Symbol BuildMtaper() => Sym([
        L(-200,   0,  -90,   0),
        L(  90,   0,  200,   0),
        Poly(false, -90,-40,  90,-20,  90,20,  -90,40),   // trapezoid body outline, wide->narrow
        ArmNumber("1", -65, 0), ArmNumber("2", 65, 0),
    ], SymbolKind.Mtaper);

    // MKlopf — the Klopfenstein taper's own body outline is bowed (S-shaped), not a straight
    // trapezoid, distinguishing it from MTaper's linear glyph — symbolic only, not the instance's
    // actual profile (which the real physics computes per brief-mtaper-mklopf.md §2).
    private static Symbol BuildMklopf() => Sym([
        L(-200,   0,  -90,   0),
        L(  90,   0,  200,   0),
        QC(-90,-40,   0,-25,   90,-20),
        L(90,-20,  90,20),
        QC( 90, 20,   0, 15,  -90, 40),
        L(-90,40,  -90,-40),
        ArmNumber("1", -65, 0), ArmNumber("2", 65, 0),
    ], SymbolKind.Mklopf);

    // ── Vias (brief-via-component.md) — a plated barrel drawn in 3D ──────────────────
    // A cylinder seen from slightly above, so the reader sees a drilled, plated hole rather than a
    // box: the top pad is a flat ellipse with the dark drill opening in it, the barrel's two sides run
    // down from the opening's widest points, a few hairlines on its right-hand side shade the curve,
    // and the bottom pad is the same ellipse with the half behind the barrel left out. Every ellipse
    // is SAMPLED into a polyline rather than drawn as an EllipsePrimitive, because the renderer draws
    // an ellipse axis-aligned whatever the instance's rotation, and a via turned to sit in a
    // horizontal run would then draw its pads the wrong way round.
    //
    // View: ry/rx = 0.325 for every ellipse, one viewpoint for the whole drawing. Barrel radius 40,
    // pad radius 80, pads at y = ±100. Pins on the grid at (0, ±200), as every vertical two-terminal is.

    private const double ViaBarrelR = 40, ViaPadR = 80, ViaPadY = 100, ViaFlatten = 0.325;

    /// <summary>Points of the ellipse (cx, cy, rx, rx·<see cref="ViaFlatten"/>) from angle
    /// <paramref name="fromDeg"/> to <paramref name="toDeg"/>, measured from +x toward +y (DOWN, so 0→180
    /// is the FRONT half). Endpoints included.</summary>
    private static double[] EllipseArc(double cx, double cy, double rx, double fromDeg, double toDeg, int segments)
    {
        var xy = new double[(segments + 1) * 2];
        for (int i = 0; i <= segments; i++)
        {
            double a = (fromDeg + (toDeg - fromDeg) * i / segments) * Math.PI / 180.0;
            xy[2 * i]     = Math.Round(cx + rx * Math.Cos(a), 3);
            xy[2 * i + 1] = Math.Round(cy + rx * ViaFlatten * Math.Sin(a), 3);
        }
        return xy;
    }

    private static PolylinePrimitive Thin(PolylinePrimitive p) { p.StrokeTier = SymbolStrokeTier.Thin; return p; }

    /// <summary>The top pad, its drill opening, and the barrel's sides and shading down to
    /// <paramref name="barrelBottomY"/> — shared by both vias, which differ only in where the barrel
    /// ends.</summary>
    private static List<SymbolPrimitive> ViaTopAndBarrel(double barrelBottomY)
    {
        double top = -ViaPadY;
        var prims = new List<SymbolPrimitive>
        {
            PLine(EllipseArc(0, top, ViaPadR, 0, 360, 48)),                   // top pad, whole
            Poly(true, EllipseArc(0, top, ViaBarrelR, 0, 360, 32)),           // the drill opening, dark
            L(-ViaBarrelR, top, -ViaBarrelR, barrelBottomY),                  // barrel sides
            L( ViaBarrelR, top,  ViaBarrelR, barrelBottomY),
        };
        // Shading: hairlines on the right-hand side of the barrel, closer together toward the edge,
        // each running between the front edges of the opening and of the barrel's lower end.
        foreach (double x in new[] { 18.0, 27.0, 33.0 })
        {
            double dy = ViaBarrelR * ViaFlatten * Math.Sqrt(1 - x * x / (ViaBarrelR * ViaBarrelR));
            prims.Add(Thin(PLine(x, Math.Round(top + dy, 3), x, Math.Round(barrelBottomY + dy, 3))));
        }
        return prims;
    }

    /// <summary>BUMP, seen from the side: the die above, the board below with its hatching, and the bumps that hold it, one, two, or three for
    /// three and more.</summary>
    public static Symbol PrimitivesForBump(int count) => _bumps[Math.Clamp(count, 1, 3) - 1];

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Symbol> _bumpsCache = new(StringComparer.Ordinal);

    /// <summary>BUMPS, BUMP's side view with a bump for each net, its name under the die and how many there are where it is more than one.</summary>
    public static Symbol PrimitivesForBumps(BumpsFrame frame) => _bumpsCache.GetOrAdd(frame.Key, _ => BuildBumps(frame));

    private static Symbol BuildBumps(BumpsFrame f)
    {
        const double r = 45, thick = 50, middle = r + thick / 2, outer = r + thick;
        double half = f.HalfWidth;
        List<SymbolPrimitive> prims = [RRect(0, -middle, 2 * half, thick, 0), RRect(0, middle, 2 * half, thick, 0), Txt("die", 0, -middle, 34)];
        for (double x = -half; x + thick / 2 <= half; x += thick / 2) prims.Add(Thin(PLine(x, outer, x + thick / 2, r)));
        foreach (var (net, count, x) in f.Nets)
        {
            prims.Add(Circ(x, 0, r, filled: true));
            prims.Add(L(x, -BumpsFrame.PinY, x, -outer));
            prims.Add(L(x, outer, x, BumpsFrame.PinY));
            prims.Add(Txt(net, x + 12, -outer - 40, MixerPortFontSize, SymbolTextAlign.Left));
            prims.Add(Txt(net, x + 12, outer + 40, MixerPortFontSize, SymbolTextAlign.Left));
            if (count > 1) prims.Add(Txt($"\u00d7{count}", x + r + 8, 0, MixerPortFontSize, SymbolTextAlign.Left));
        }
        return Sym(prims, SymbolKind.Bumps, defs: f.Pins);
    }

    private static Symbol BuildBump(int drawn)
    {
        const double r = 45, thick = 50, pitch = 110, middle = r + thick / 2, outer = r + thick;
        double half = 75 + (drawn - 1) * pitch / 2;
        List<SymbolPrimitive> prims = [RRect(0, -middle, 2 * half, thick, 0), RRect(0, middle, 2 * half, thick, 0), Txt("die", 0, -middle, 34)];
        for (int i = 0; i < drawn; i++) prims.Add(Circ((i - (drawn - 1) / 2.0) * pitch, 0, r, filled: true));
        for (double x = -half; x + thick / 2 <= half; x += thick / 2) prims.Add(Thin(PLine(x, outer, x + thick / 2, r)));
        prims.Add(L(0, -200, 0, -outer));
        prims.Add(L(0, outer, 0, 200));
        return Sym(prims, SymbolKind.Bump);
    }

    private static Symbol BuildVia()
    {
        double bottom = ViaPadY;
        // The back half of the bottom pad (180°..360°) passes behind the barrel where |x| < barrel
        // radius: between 180° + h and 360° − h, h = acos(barrel/pad) = 60°.
        double h = Math.Acos(ViaBarrelR / ViaPadR) * 180.0 / Math.PI;
        var prims = ViaTopAndBarrel(bottom);
        prims.Add(PLine(EllipseArc(0, bottom, ViaBarrelR, 0, 180, 16)));         // barrel's lower rim, front half
        prims.Add(PLine(EllipseArc(0, bottom, ViaPadR, 0, 180, 24)));            // bottom pad, front half
        prims.Add(PLine(EllipseArc(0, bottom, ViaPadR, 180, 180 + h, 8)));       // its back, left of the barrel
        prims.Add(PLine(EllipseArc(0, bottom, ViaPadR, 360 - h, 360, 8)));       // and right of it
        prims.Add(L(0, -200, 0, -ViaPadY - ViaBarrelR * ViaFlatten));           // lead A drops into the opening
        prims.Add(L(0, bottom + ViaPadR * ViaFlatten, 0, 200));                  // lead B leaves the bottom pad
        return Sym(prims, SymbolKind.Via);
    }

    // VIAGND: the same barrel landing on a ground plane — a square plane seen at 45°, which the same
    // viewpoint draws as a flat diamond — with the ground mark under its front corner. The plane's
    // back edges are left out where the barrel stands in front of them.
    private static Symbol BuildViaGnd()
    {
        const double planeY = 90, halfW = 150;
        double halfD = halfW * ViaFlatten;                       // 48.75: the diamond's depth
        var prims = ViaTopAndBarrel(planeY);
        prims.Add(PLine(EllipseArc(0, planeY, ViaBarrelR, 0, 180, 16)));   // where the barrel meets the plane
        // Plane: front edges whole; back edges broken where the barrel hides them (|x| < barrel radius).
        double backAt(double x) => planeY - halfD * (1 - Math.Abs(x) / halfW);
        prims.Add(PLine(-halfW, planeY, 0, planeY + halfD, halfW, planeY));
        prims.Add(PLine(-halfW, planeY, -ViaBarrelR, Math.Round(backAt(ViaBarrelR), 3)));
        prims.Add(PLine( ViaBarrelR, Math.Round(backAt(ViaBarrelR), 3), halfW, planeY));
        // The ground mark, under the plane's front corner.
        double g = planeY + halfD;                                // 138.75
        prims.Add(L(0, g, 0, 165));
        prims.Add(L(-60, 165, 60, 165));
        prims.Add(L(-38, 182, 38, 182));
        prims.Add(L(-16, 199, 16, 199));
        prims.Add(L(0, -200, 0, -ViaPadY - ViaBarrelR * ViaFlatten));      // lead A drops into the opening
        return Sym(prims, SymbolKind.ViaGnd);
    }

    // TESTPAD (brief-dfr26-7): the via's barrel landing on a wide round pad — the test point a probe
    // touches — drawn from the same viewpoint as the vias. Pin 1 the feed at the top, as a via's A; pin 2
    // leaves the pad's front edge downward. The pad's back half is left out behind the barrel.
    // GSGPAD — the three pads as the probe sees them, the signal pad between two ground pads each with its via.
    // The signal pad and the line leaving it are ONE rectangle, as wide as the ground pads, because they are one piece
    // of metal. Pin 1 is the signal pad's end, where the tip lands.
    private static Symbol BuildGsgPad() => Sym([
        L(-200,    0, -150,    0),
        RRect( -55,    0, 190,  50,  6),   // signal pad + line
        RRect(-110, -100,  80,  50,  6),   // ground pad
        RRect(-110,  100,  80,  50,  6),   // ground pad
        Circ(-110, -100, 12),              // its via
        Circ(-110,  100, 12),
        L(  40,    0,  100,    0),
    ], SymbolKind.GsgPad);

    // BONDPAD — the pad seen from above: the metal's outline at the pad's own W to L ratio, the passivation over its rim hatched, and
    // the opening the wire bonds through left bare. The pin is the centre, where the wire lands. VARIANT on BondPadGlyph, cached per
    // variant.

    /// <summary>The BONDPAD symbol of one variant, cached per variant.</summary>
    public static Symbol PrimitivesForBondPad(BondPadGlyph glyph) => _bondPadCache.GetOrAdd(glyph, BuildBondPad);

    private static Symbol BuildBondPad(BondPadGlyph g)
    {
        const double step = 20;
        double ox = g.HalfX, oy = g.HalfY;
        // 25 wide on a square pad; on a pad drawn narrower, less, so the opening keeps at least half of it
        double rim = Math.Min(25, Math.Min(ox, oy) / 2);
        double ix = ox - rim, iy = oy - rim;
        var prims = new List<SymbolPrimitive>
        {
            RRect(0, 0, 2 * ox, 2 * oy, 4),
            RRect(0, 0, 2 * ix, 2 * iy, 2),
        };
        // The rim's hatch: lines at 45° (x − y = c), the part inside the outline and outside the opening, spaced from the centre line.
        for (double c = -step * Math.Ceiling((ox + oy) / step) + step; c < ox + oy; c += step)
        {
            double t0 = Math.Max(-oy, -ox - c), t1 = Math.Min(oy, ox - c);
            double i0 = Math.Max(-iy, -ix - c), i1 = Math.Min(iy, ix - c);
            void Seg(double a, double b)
            {
                if (b - a < 4) return;
                prims.Add(new LinePrimitive(SymbolColorRole.SymbolLine, SymbolStrokeTier.Thin, a + c, a, b + c, b));
            }
            if (i1 <= i0) Seg(t0, t1);
            else { Seg(t0, i0); Seg(i1, t1); }
        }
        return Sym(prims, SymbolKind.BondPad);
    }

    // MWPD — the divider as it is drawn on the board: the input meets the ring, which splits into two quarter-wave arms
    // that come back to the right; each arm's end is a junction (dot) with its output going on to the corner and its
    // resistor end (R2/R3) straight out, so the 2·Z0 resistor sits on the right edge, between the outputs.
    private static Symbol BuildMwpd() => Sym([
        L(-400,    0, -260,    0),
        Circ(-260, 0, 10, filled: true),
        QC(-260,   0, -260, -200,  -40, -200),   // upper arm
        L( -40, -200,  300, -200),
        QC(-260,   0, -260,  200,  -40,  200),   // lower arm
        L( -40,  200,  300,  200),
        Circ(300, -200, 10, filled: true),
        Circ(300,  200, 10, filled: true),
        L( 300, -200,  400, -200),               // R2
        L( 300,  200,  400,  200),               // R3
        L( 300, -200,  300, -400),               // output 2
        L( 300, -400,  400, -400),
        L( 300,  200,  300,  400),               // output 3
        L( 300,  400,  400,  400),
        Txt("λ/4", 80, -240, fontSize: 11, vAlign: SymbolTextVAlign.Bottom),
        Txt("λ/4", 80,  240, fontSize: 11, vAlign: SymbolTextVAlign.Top),
    ], SymbolKind.Mwpd);

    // MWPD with N sections: the ring as above, then the two arms running on to the right as a pair, a junction (dot) every
    // 300 where resistor k's pins R2_k/R3_k sit on the arms 400 apart, and the outputs' junctions, R2/R3 and outputs at
    // the right as the one-section divider has them. One λ/4 over each section.
    private static Symbol BuildMwpd(int n)
    {
        float xd = 300 + 300 * (n - 1);
        var prims = new List<SymbolPrimitive>
        {
            L(-400,    0, -260,    0),
            Circ(-260, 0, 10, filled: true),
            QC(-260,   0, -260, -200,  -40, -200),
            L( -40, -200,   xd, -200),
            QC(-260,   0, -260,  200,  -40,  200),
            L( -40,  200,   xd,  200),
            Txt("λ/4", 80, -240, fontSize: 11, vAlign: SymbolTextVAlign.Bottom),
            Txt("λ/4", 80,  240, fontSize: 11, vAlign: SymbolTextVAlign.Top),
        };
        for (int k = n; k >= 1; k--)
        {
            float x = 300 + 300 * (n - k);
            prims.Add(Circ(x, -200, 10, filled: true));
            prims.Add(Circ(x,  200, 10, filled: true));
            if (k == 1) break;
            prims.Add(Txt("λ/4", x + 150, -240, fontSize: 11, vAlign: SymbolTextVAlign.Bottom));
            prims.Add(Txt("λ/4", x + 150,  240, fontSize: 11, vAlign: SymbolTextVAlign.Top));
        }
        prims.AddRange([
            L(xd, -200, xd + 100, -200),               // R2
            L(xd,  200, xd + 100,  200),               // R3
            L(xd, -200, xd, -400),                     // output 2
            L(xd, -400, xd + 100, -400),
            L(xd,  200, xd,  400),                     // output 3
            L(xd,  400, xd + 100,  400),
        ]);
        return Sym(prims, SymbolKind.Mwpd, 3 + 2 * n);
    }

    // A lumped realisation or a resistive pad — a box: a lead from each pin in to it, each named, and the layout's word in
    // the middle. The series sites' pin pairs are along the top, so each gap between a pair's two leads is where the part
    // goes; the pins to ground are along the bottom, the ports at the sides (SymbolPortDefs.LumpedPins).
    /// <summary>A lumped layout's box for <paramref name="kind"/>, cached per layout; its pins are the layout's own
    /// (<see cref="SymbolPortDefs.LumpedPins"/>), never a pin count's.</summary>
    public static Symbol PrimitivesForLumped(SymbolKind kind, CircuitRF.Core.Devices.Microstrip.LumpedTopology t)
        => _lumpedCache.GetOrAdd(t, x => BuildLumped(kind, x));

    private static Symbol BuildLumped(SymbolKind kind, CircuitRF.Core.Devices.Microstrip.LumpedTopology t)
    {
        var (bx, by, _, _, _, _) = SymbolPortDefs.LumpedBox(t);
        var prims = new List<SymbolPrimitive> { RRect(0, 0, 2 * bx, 2 * by, 8), Txt(t.Label, 0, 0, fontSize: 40) };
        foreach (var (name, x, y) in SymbolPortDefs.LumpedPins(t))
        {
            // In from the pin to the box's edge, and the name inside the box beside the lead.
            var (ex, ey) = y < -by ? (x, -by) : y > by ? (x, by) : (x < 0 ? -bx : bx, y);
            prims.Add(L(x, y, ex, ey));
            prims.Add(y < -by ? Txt(name, ex, ey + 15, fontSize: MixerPortFontSize, vAlign: SymbolTextVAlign.Top)
                    : y > by ? Txt(name, ex, ey - 15, fontSize: MixerPortFontSize, vAlign: SymbolTextVAlign.Bottom)
                    : Txt(name, ex + (x < 0 ? 15 : -15), ey, fontSize: MixerPortFontSize,
                          align: x < 0 ? SymbolTextAlign.Left : SymbolTextAlign.Right));
        }
        return Sym(prims, kind, defs: SymbolPortDefs.LumpedPins(t));
    }

    // MBLC — the branch-line coupler as it is drawn on the board: two through lines joined by two shunt arms, a junction
    // (dot) at each corner and the four feeds leaving in line with the through lines; numbered as the hybrids are.
    private static Symbol BuildMblc() => Sym([
        L(-400, -200,  400, -200),               // feed 1, the 1-2 through line, feed 2
        L(-400,  200,  400,  200),               // feed 4, the 4-3 through line, feed 3
        L(-200, -200, -200,  200),               // shunt arms
        L( 200, -200,  200,  200),
        Circ(-200, -200, 10, filled: true),
        Circ( 200, -200, 10, filled: true),
        Circ(-200,  200, 10, filled: true),
        Circ( 200,  200, 10, filled: true),
        Txt("λ/4", 0, -230, fontSize: MixerPortFontSize, vAlign: SymbolTextVAlign.Bottom),
        Txt("90°", 0, 0, fontSize: 44),
        Txt("1", -300, -230, fontSize: MixerPortFontSize, vAlign: SymbolTextVAlign.Bottom),
        Txt("2",  300, -230, fontSize: MixerPortFontSize, vAlign: SymbolTextVAlign.Bottom),
        Txt("3",  300,  230, fontSize: MixerPortFontSize, vAlign: SymbolTextVAlign.Top),
        Txt("4", -300,  230, fontSize: MixerPortFontSize, vAlign: SymbolTextVAlign.Top),
    ], SymbolKind.Mblc);

    // MRRC — the rat-race ring: Σ (1) at the top and Δ (4) at the bottom, the outputs 2 and 3 either side, and each
    // quarter of the ring marked with the spacing it has on the board (three λ/4 and the 3λ/4 that closes it).
    private static Symbol BuildMrrc() => Sym([
        Circ(0, 0, 200),
        L(   0, -400,    0, -200),
        L(-400,    0, -200,    0),
        L( 200,    0,  400,    0),
        L(   0,  200,    0,  400),
        Circ(   0, -200, 10, filled: true),
        Circ(-200,    0, 10, filled: true),
        Circ( 200,    0, 10, filled: true),
        Circ(   0,  200, 10, filled: true),
        Txt("180°", 0, 0, fontSize: 52),
        Txt("1 Σ", 30, -320, fontSize: 40, align: SymbolTextAlign.Left),
        Txt("4 Δ", 30,  320, fontSize: 40, align: SymbolTextAlign.Left),
        Txt("2", -330, -40, fontSize: 40, vAlign: SymbolTextVAlign.Bottom),
        Txt("3",  330, -40, fontSize: 40, vAlign: SymbolTextVAlign.Bottom),
        Txt("λ/4",  -200, -200, fontSize: 40, align: SymbolTextAlign.Right, vAlign: SymbolTextVAlign.Bottom),
        Txt("λ/4",   200, -200, fontSize: 40, align: SymbolTextAlign.Left, vAlign: SymbolTextVAlign.Bottom),
        Txt("λ/4",   200,  200, fontSize: 40, align: SymbolTextAlign.Left, vAlign: SymbolTextVAlign.Top),
        Txt("3λ/4", -200,  200, fontSize: 40, align: SymbolTextAlign.Right, vAlign: SymbolTextVAlign.Top),
    ], SymbolKind.Mrrc);

    // MDLY — MLIN's pins with a meander between them, three turns, and the electrical length it holds: the glyph says
    // "a line folded to a length" whatever the instance's Style.
    private static Symbol BuildMdly() => Sym([
        PLine(-200, 0, -120, 0, -120, -80, -40, -80, -40, 80, 40, 80, 40, -80, 120, -80, 120, 0, 200, 0),
        Txt("θ", 0, -110, fontSize: 40, vAlign: SymbolTextVAlign.Bottom),
    ], SymbolKind.Mdly);

    // MRRC with Form = CoupledLine — the square ring as it is drawn: three λ/4 sides, and along the bottom the coupled
    // section in place of the 3λ/4 arm, strip A from tee 4 to its grounded far end G2 inside, strip B from its grounded
    // near end G4 below to tee 2.
    private static Symbol BuildMrrcCoupled() => Sym([
        L(-200, -200, 200, -200),                    // 1 → 3 and 3 → 4 along the top
        L( 200, -200, 200,  250),                    // 2 → 1 up the right side
        L(-200, -200, -200, 200),                    // 3 → 4 down the left side
        L(-200,  200, 100,  200),                    // strip A
        L(-100,  250, 200,  250),                    // strip B
        L( 100,  200, 100,  100),                    // G2
        L(-100,  250, -100, 400),                    // G4
        L( 200,  250, 200,  400),                    // 2
        L(-400,  200, -200, 200),                    // 4
        L( 200,    0, 400,    0),                    // 1
        L(   0, -200,   0, -400),                    // 3
        Circ(-200, 200, 10, filled: true), Circ(200, 250, 10, filled: true),
        Circ( 200,   0, 10, filled: true), Circ(  0, -200, 10, filled: true),
        Txt("180°", 0, -20, fontSize: 52),
        Txt("1", 330, -40, fontSize: 40, vAlign: SymbolTextVAlign.Bottom),
        Txt("2", 240, 340, fontSize: 40, align: SymbolTextAlign.Left),
        Txt("3", 40, -320, fontSize: 40, align: SymbolTextAlign.Left),
        Txt("4", -330, 160, fontSize: 40, vAlign: SymbolTextVAlign.Bottom),
        Txt("G2", 130, 120, fontSize: 22, align: SymbolTextAlign.Left),
        Txt("G4", -70, 360, fontSize: 22, align: SymbolTextAlign.Left),
    ], SymbolKind.Mrrc, 6);

    // MCLC — MCLIN's plan view of the pair, with the quarter wave it is cut to and the coupling arrow from the input's
    // strip to the coupled port's, which runs back towards the input end (a backward-wave coupler).
    private static Symbol BuildMclc() => Sym([
        PLine(-200, -100,  -95, -100,  -95, -40),
        PLine( 200, -100,   95, -100,   95, -40),
        PLine(-200,  100,  -95,  100,  -95,  40),
        PLine( 200,  100,   95,  100,   95,  40),
        RRect(0, -25, 230, 30, 8),
        RRect(0,  25, 230, 30, 8),
        Txt("λ/4", 0, -50, fontSize: 11, vAlign: SymbolTextVAlign.Bottom),
        Txt("1", -150, -125, fontSize: MixerPortFontSize),
        Txt("2",  150, -125, fontSize: MixerPortFontSize),
        Txt("3", -150,  130, fontSize: MixerPortFontSize),
        Txt("4",  150,  130, fontSize: MixerPortFontSize),
    ], SymbolKind.Mclc);

    // MIDC — four fingers as they lie on the board, each pin on its own finger's row: the ports on the outer two, the
    // jumper landings J1-J4 on the inner two. The outer leads turn in nearer the body than the inner ones, so no lead
    // crosses another. The jumpers are not drawn: they are parts of their own on k-Jk.
    private static Symbol BuildMidc()
    {
        var p = new List<SymbolPrimitive>();
        double[] rows = [-300, -100, 100, 300];
        double[] fy = [-90, -30, 30, 90];
        for (int k = 0; k < 4; k++)
        {
            double jog = k is 0 or 3 ? 230 : 300;
            p.Add(PLine(-400, rows[k], -jog, rows[k], -jog, fy[k], -200, fy[k]));
            p.Add(PLine( 400, rows[k],  jog, rows[k],  jog, fy[k],  200, fy[k]));
            p.Add(RRect(0, fy[k], 400, 24, 6));
        }
        p.Add(Txt("1",  -330, -320, fontSize: 22, vAlign: SymbolTextVAlign.Bottom));
        p.Add(Txt("J3", -330, -120, fontSize: 22, vAlign: SymbolTextVAlign.Bottom));
        p.Add(Txt("J1", -330,   80, fontSize: 22, vAlign: SymbolTextVAlign.Bottom));
        p.Add(Txt("3",  -330,  280, fontSize: 22, vAlign: SymbolTextVAlign.Bottom));
        p.Add(Txt("2",   330, -320, fontSize: 22, vAlign: SymbolTextVAlign.Bottom));
        p.Add(Txt("J4",  330, -120, fontSize: 22, vAlign: SymbolTextVAlign.Bottom));
        p.Add(Txt("J2",  330,   80, fontSize: 22, vAlign: SymbolTextVAlign.Bottom));
        p.Add(Txt("4",   330,  280, fontSize: 22, vAlign: SymbolTextVAlign.Bottom));
        return Sym([.. p], SymbolKind.Midc);
    }

    // MIDC with six or eight fingers: as the four-finger glyph, a finger and its row per 200, ports on the outer two and
    // each landing on its own finger's row (SymbolPortDefs). The jumpers are not drawn.
    private static Symbol BuildMidc(int n)
    {
        var p = new List<SymbolPrimitive>();
        var defs = SymbolPortDefs.For(SymbolKind.Midc, 2 * n);
        for (int f = 0; f < n; f++)
        {
            double row = -100 * (n - 1) + 200 * f, fy = -30 * (n - 1) + 60 * f;
            double jog = f == 0 || f == n - 1 ? 230 : 300;
            p.Add(PLine(-400, row, -jog, row, -jog, fy, -200, fy));
            p.Add(PLine( 400, row,  jog, row,  jog, fy,  200, fy));
            p.Add(RRect(0, fy, 400, 24, 6));
        }
        foreach (var (name, x, y) in defs)
            p.Add(Txt(name, x < 0 ? -330 : 330, y - 20, fontSize: 22, vAlign: SymbolTextVAlign.Bottom));
        return Sym([.. p], SymbolKind.Midc, 2 * n);
    }

    // MCLC with Tandem — coupler I above coupler II, each a pair; I's far end runs around the right to II's and I's near
    // end around the left to II's, each line broken where a port's lead crosses it: J1/J2 and J3/J4 are the breaks' ends.
    private static Symbol BuildMclcTandem() => Sym([
        RRect(0, -225, 300, 30, 8), RRect(0, -175, 300, 30, 8),       // coupler I
        RRect(0,  175, 300, 30, 8), RRect(0,  225, 300, 30, 8),       // coupler II
        PLine(-400, -300, -200, -300, -200, -225, -150, -225),       // 1 into I
        PLine( 150, -225,  200, -225, 200, -300),                    // I's far end up to J1
        PLine( 200,  100,  200,  175,  150,  175),                   // J2 down to II's far end
        PLine( 150, -175,  400, -175, 400, -100),                    // 4 out of I, under the right crossover
        PLine(-150,  225, -200,  225, -200, 300),                    // II's near end down to J3
        PLine(-200, -100, -200, -175, -150, -175),                   // J4 to I's near end
        PLine(-150,  175, -400,  175, -400, 100),                    // 2 out of II, under the left crossover
        PLine( 150,  225,  200,  225,  200, 300, 400, 300),          // 3 out of II
        Txt("1",  -330, -330, fontSize: MixerPortFontSize),
        Txt("2",  -440,  100, fontSize: MixerPortFontSize),
        Txt("3",   330,  330, fontSize: MixerPortFontSize),
        Txt("4",   440, -100, fontSize: MixerPortFontSize),
        Txt("J1",  240, -300, fontSize: 22), Txt("J2",  240,  100, fontSize: 22),
        Txt("J3", -240,  300, fontSize: 22), Txt("J4", -240, -100, fontSize: 22),
        Txt("tandem", 0, 0, fontSize: 30),
    ], SymbolKind.Mclc, 8);

    // MSPS — the C-section (a pair with its far ends joined) above the reference line, and the phase difference between.
    private static Symbol BuildMsps() => Sym([
        PLine(-400, -300, -150, -300, -150, -225),
        PLine(-400, -100, -150, -100, -150, -175),
        RRect(50, -225, 400, 30, 8),
        RRect(50, -175, 400, 30, 8),
        PLine(250, -225, 290, -225, 290, -175, 250, -175),           // the strap across the far ends
        L(-400, 200, 400, 200),                                      // the reference line
        Txt("Δφ", 0, 30, fontSize: 44),
        Txt("1", -330, -330, fontSize: MixerPortFontSize),
        Txt("2", -330, -130, fontSize: MixerPortFontSize),
        Txt("3", -330,  170, fontSize: MixerPortFontSize),
        Txt("4",  330,  170, fontSize: MixerPortFontSize),
    ], SymbolKind.Msps);

    // MCBL — the two quarter-wave sections in a row: the input strip runs through both to an open end, and each coupled
    // strip is grounded at its outer end (G2, G3) and leaves as a balanced output at the middle.
    private static Symbol BuildMcbl() => Sym([
        PLine(-600, -100, -455, -100, -455, -40),       // 1 into the input strip
        PLine(-600,  100, -455,  100, -455,  40),       // G2
        PLine( 600,  100,  455,  100,  455,  40),       // G3
        PLine(-100,  200, -100,   40),                  // 2
        PLine( 100,  200,  100,   40),                  // 3
        RRect(-250, -25, 400, 30, 8),
        RRect( 250, -25, 400, 30, 8),
        RRect(-250,  25, 400, 30, 8),
        RRect( 250,  25, 400, 30, 8),
        Txt("λ/4", -250, -50, fontSize: 11, vAlign: SymbolTextVAlign.Bottom),
        Txt("λ/4",  250, -50, fontSize: 11, vAlign: SymbolTextVAlign.Bottom),
        Txt("1",  -560, -125, fontSize: MixerPortFontSize),
        Txt("G2", -560,  135, fontSize: 22),
        Txt("G3",  560,  135, fontSize: 22),
        Txt("2",  -140,  190, fontSize: MixerPortFontSize),
        Txt("3",   140,  190, fontSize: MixerPortFontSize),
    ], SymbolKind.Mcbl);

    // MGPD — the Gysel ring: the input (1) at the left, the outputs 2 and 3 at the top and bottom, and the isolation nodes R2
    // and R3 at the right, each where its own resistor to ground goes; each stretch of the ring marked with the spacing it
    // has on the board (four λ/4 and the λ/2 between R2 and R3).
    private static Symbol BuildMgpd() => Sym([
        Circ(0, 0, 200),
        L(-400,    0, -200,    0),
        L(   0, -400,    0, -200),
        L(   0,  400,    0,  200),
        PLine(400, -300, 100, -300, 100, -173),
        PLine(400,  300, 100,  300, 100,  173),
        Circ(-200,    0, 10, filled: true),
        Circ(   0, -200, 10, filled: true),
        Circ(   0,  200, 10, filled: true),
        Circ( 100, -173, 10, filled: true),
        Circ( 100,  173, 10, filled: true),
        Txt("1", -330, -40, fontSize: 40, vAlign: SymbolTextVAlign.Bottom),
        Txt("2", 30, -330, fontSize: 40, align: SymbolTextAlign.Left),
        Txt("3", 30,  330, fontSize: 40, align: SymbolTextAlign.Left),
        Txt("R2", 330, -330, fontSize: 32, vAlign: SymbolTextVAlign.Bottom),
        Txt("R3", 330,  330, fontSize: 32, vAlign: SymbolTextVAlign.Top),
        Txt("λ/4", -150, -150, fontSize: 32, align: SymbolTextAlign.Right, vAlign: SymbolTextVAlign.Bottom),
        Txt("λ/4", -150,  150, fontSize: 32, align: SymbolTextAlign.Right, vAlign: SymbolTextVAlign.Top),
        Txt("λ/2",  230,    0, fontSize: 32, align: SymbolTextAlign.Left),
    ], SymbolKind.Mgpd);

    // MBPD — the Bagley polygon: the input (1) on the side that closes the polygon, a junction from which the two λ/4 input
    // arms reach the first and last outputs; the outputs' corners down the right joined by the λ/2 sides, each corner's
    // lead leaving to its pin, numbered in turn round the polygon. VARIADIC on N, cached per N.
    private static Symbol BuildMbpd(int n)
    {
        double top = (1 - n) * 100.0, bottom = (n - 1) * 100.0;
        var prims = new List<SymbolPrimitive>
        {
            L(-400, 0, -200, 0),
            Circ(-200, 0, 10, filled: true),
            L(-200, 0, 200, top),
            L(-200, 0, 200, bottom),
            L(200, top, 200, bottom),
            Txt("λ/4", -20, top / 2 - 30, fontSize: 32, align: SymbolTextAlign.Right, vAlign: SymbolTextVAlign.Bottom),
            Txt("λ/2", 230, n == 3 ? -100 : 0, fontSize: 32, align: SymbolTextAlign.Left),
            Txt("1", -330, -40, fontSize: 40, vAlign: SymbolTextVAlign.Bottom),
        };
        for (int k = 1; k <= n; k++)
        {
            double y = (2 * k - n - 1) * 100.0;
            prims.Add(Circ(200, y, 10, filled: true));
            prims.Add(L(200, y, 400, y));
            prims.Add(Txt($"{k + 1}", 330, y - 24, fontSize: SddPortLabelFontSize));
        }
        return Sym(prims, SymbolKind.Mbpd, n + 1);
    }

    // MTPD — the tee divider: the input meets the junction (dot), and each through arm, a λ/4 transformer, runs on to its
    // output at the right's top or bottom.
    private static Symbol BuildMtpd() => Sym([
        L(-400, 0, -100, 0),
        Circ(-100, 0, 10, filled: true),
        PLine(-100, 0, -100, -200, 400, -200),
        PLine(-100, 0, -100,  200, 400,  200),
        RRect(150, -200, 200, 40, 8),
        RRect(150,  200, 200, 40, 8),
        Txt("λ/4", 150, -240, fontSize: 32, vAlign: SymbolTextVAlign.Bottom),
        Txt("λ/4", 150,  240, fontSize: 32, vAlign: SymbolTextVAlign.Top),
        Txt("1", -330, -40, fontSize: 40, vAlign: SymbolTextVAlign.Bottom),
        Txt("2",  330, -240, fontSize: 40, vAlign: SymbolTextVAlign.Bottom),
        Txt("3",  330,  240, fontSize: 40, vAlign: SymbolTextVAlign.Top),
    ], SymbolKind.Mtpd);

    // MCRC — the edge-coupled filter as it lies on the board: the input feed, three half-wave resonators each coupled to
    // the next over half its length, and the output feed, stepping down from 1 to 2. Every shape and form is this part.
    private static Symbol BuildMcrc() => Sym([
        PLine(-400, -100, -300, -100),
        PLine( 300,  100,  400,  100),
        RRect(-225, -100, 150, 24, 6),
        RRect(-150,  -50, 300, 24, 6),
        RRect(   0,    0, 300, 24, 6),
        RRect( 150,   50, 300, 24, 6),
        RRect( 225,  100, 150, 24, 6),
        Txt("λ/2", 0, -30, fontSize: 11, vAlign: SymbolTextVAlign.Bottom),
        Txt("1", -350, -125, fontSize: MixerPortFontSize),
        Txt("2",  350,  130, fontSize: MixerPortFontSize),
    ], SymbolKind.Mcrc);

    // MSHAPE — drawn metal: an irregular outline, hatched across, and a lead from each pin down the left
    // (SymbolPortDefs.For). VARIADIC on the pin count, cached per count; the body grows with the pins.
    private static Symbol BuildMShape(int pins)
    {
        double h = 100 * Math.Max(1, pins);
        var prims = new List<SymbolPrimitive>
        {
            Poly(false, -100, -h, 60, -h, 150, -h + 90, 150, h, -100, h, -100, -h),
            L(-100, h - 60, -40, h), L(-100, 0, 0, h),
        };
        for (int k = 1; k <= pins; k++)
        {
            double y = (2 * k - pins - 1) * 100.0;
            prims.Add(L(-200, y, -100, y));
            if (pins > 1) prims.Add(Txt($"{k}", -150, y - 10, fontSize: 22, vAlign: SymbolTextVAlign.Bottom));
        }
        return Sym(prims, SymbolKind.MShape, defs: SymbolPortDefs.For(SymbolKind.MShape, pins));
    }

    // MLAD — a ladder as a filter on the board: a narrow, a wide and a narrow line in a row with an open stub up from the
    // wide one, and a line down to each via pin G1… along the bottom (SymbolPortDefs.For), the ends moving out past them.
    private static Symbol BuildMlad(int grounds)
    {
        double end = Math.Max(400, 100 * (grounds + 2));
        var prims = new List<SymbolPrimitive>
        {
            L(-end, 0, -240, 0),
            RRect(-160, 0, 160, 24, 4),
            RRect(   0, 0, 160, 90, 6),
            RRect( 160, 0, 160, 24, 4),
            L( 240, 0,  end, 0),
            RRect(0, -125, 24, 160, 4),
            Txt("1", -end + 60, -30, fontSize: MixerPortFontSize, vAlign: SymbolTextVAlign.Bottom),
            Txt("2",  end - 60, -30, fontSize: MixerPortFontSize, vAlign: SymbolTextVAlign.Bottom),
        };
        for (int k = 1; k <= grounds; k++)
        {
            double x = 100 * (2 * k - grounds - 1);
            prims.Add(L(x, 45, x, 300));
            prims.Add(Txt($"G{k}", x + 20, 250, fontSize: 22, align: SymbolTextAlign.Left));
        }
        return Sym(prims, SymbolKind.Mlad, 2 + grounds);
    }

    private static Symbol BuildTestPad()
    {
        const double padY = 100, padR = 150;
        double h = Math.Acos(ViaBarrelR / padR) * 180.0 / Math.PI;
        var prims = ViaTopAndBarrel(padY);
        prims.Add(PLine(EllipseArc(0, padY, ViaBarrelR, 0, 180, 16)));         // where the barrel meets the pad
        prims.Add(PLine(EllipseArc(0, padY, padR, 0, 180, 32)));               // the pad, front half
        prims.Add(PLine(EllipseArc(0, padY, padR, 180, 180 + h, 12)));         // its back, left of the barrel
        prims.Add(PLine(EllipseArc(0, padY, padR, 360 - h, 360, 12)));         // and right of it
        prims.Add(L(0, -200, 0, -ViaPadY - ViaBarrelR * ViaFlatten));          // lead 1 drops into the opening
        prims.Add(L(0, padY + padR * ViaFlatten, 0, 200));                     // lead 2 leaves the pad
        return Sym(prims, SymbolKind.TestPad);
    }

    // ── MMIC passives (brief-agent-authoring-overview.md AA-1) ────────────────────────────
    // Horizontal, pins at (±200, 0) like MLIN, because each sits in a die's lines. Each is drawn as
    // what it is on the die rather than as the ideal element: the reader has to tell a MIM capacitor
    // from a discrete C on the same schematic.

    // MIMCAP: two straight plates (a discrete C's second plate is curved) with the dielectric
    // film between them drawn as a thin box — the thing that makes it a MIM part. The bottom plate,
    // pin 2, is drawn solid (GitHub #131): it is the one with capacitance to the substrate, so the two
    // pins are not interchangeable.
    private static Symbol BuildMimCap() => Sym([
        L(-200,   0, -20,   0),
        L(  32,   0, 200,   0),
        L( -20, -60, -20,  60),            // top plate
        Poly(true, 20, -60, 32, -60, 32, 60, 20, 60),   // bottom plate
        RRect(0, 0, 24, 96, 0),            // the film between them
    ], SymbolKind.MimCap);

    // SPIRAL: a square spiral seen from above, the outer end leaving left and the inner end brought out
    // right over the turns on a bridge (the short raised segment).
    private static Symbol BuildSpiral() => Sym([
        L(-200,   0, -90,   0),
        PLine(-90, 0,  -90, -70,  70, -70,  70, 70,  -60, 70,  -60, -40,  40, -40,  40, 40,  -30, 40,
              -30, -10,  10, -10,  10, 10),   // the coil, outer end to inner end
        PLine(10, 10, 10, 0, 100, 0),          // the escape from the inner end
        L( 100,   0, 200,   0),
    ], SymbolKind.Spiral);

    // OSPIRAL: the same coil with its corners cut — two octagonal laps, the outer end leaving left and
    // the inner end brought out right over the turns on a bridge, as SPIRAL's is.
    private static Symbol BuildOctSpiral() => Sym([
        L(-200,   0, -85,   0),
        PLine(-85, 0,  -85, -30,  -37, -78,  27, -78,  70, -34,  70, 24,  31, 62,  -21, 62,  -55, 28,
              -55, -17,  -25, -47,  14, -47,  40, -22,  40, 11,  19, 32,  -8, 32,  -25, 16,  -25, 0),
        L( -25,   0, 200,   0),               // the escape from the inner end, over the turns
    ], SymbolKind.OctSpiral);

    // TFR: a resistor zig-zag inside the outline of the film it is cut from.
    private static Symbol BuildTfr() => Sym([
        L(-200,   0, -90,   0),
        L(  90,   0, 200,   0),
        RRect(0, 0, 180, 60, 0),           // the film
        PLine(-90, 0, -70, -20, -40, 20, -10, -20, 20, 20, 50, -20, 70, 0, 90, 0),
    ], SymbolKind.Tfr);

    // AIRBRIDGE: the bridge arching between its two landings over the line it crosses, which runs
    // straight through underneath from terminal 4 (top) to terminal 3 (bottom).
    private static Symbol BuildAirbridge() => Sym([
        L(-200,   0, -120,   0),
        L( 120,   0,  200,   0),
        QC(-120, 0, 0, -120, 120, 0),      // the span
        L(-120,   0, -120, 20),            // the two posts
        L( 120,   0,  120, 20),
        L(   0, -200,  0, -75),            // the line it crosses, broken where the span passes over it
        L(   0, -45,   0, 200),
    ], SymbolKind.Airbridge);

    // ── Tuner — compact almost-square termination, single left pin ────────────
    // 220 × 200 box (edges ±110 / ±100) — nearly square. Advanced users want a small footprint,
    // not a detailed pictorial; keep the interior mark minimal. The tuning dial is centered in the
    // box. Pin "1" (DUT-facing) at (−300,0); the reference net is implicit ground (hard-coded "0"
    // at extraction — deferred to expose).
    private static Symbol BuildTuner() => Sym([
        L(-300,   0, -110,   0),          // left lead to box edge (DUT-facing pin)
        RRect(0,  0,  220,  200,  20),    // almost-square body, 220 × 200
        Circ(0,   0,   40),               // tuning dial (a Smith-ish circle), centered
        L(0, 0, 28, -28),                 // short "slug" needle
    ], SymbolKind.Tuner);

    // ── Source Tuner — wider box + P1Tone-style source-drive circle; single RIGHT pin ──
    // 400 × 200. The drive circle + 1-cycle sine (borrowed from P1Tone) marks that a source
    // tuner OWNS its internal RF drive (loadpull.md §1.1). The drive source sits on the PIN side
    // (right, nearest the DUT); the tunable-Γ dial is on the far (left) side. Pin "1" at (+300,0).
    private static Symbol BuildSourceTuner() => Sym([
        L( 200,   0,  300,   0),           // right lead → DUT-facing pin
        RRect(0,  0,  400,  200,  20),     // wider body
        Circ( 90,  0,  48),                // source-drive circle (P1Tone motif) — pin side (right)
        Sine( 90,  0,  20,   1,   90, SineAxis.Horizontal),
        Circ(-90,  0,  40),                // tunable-Γ mark — far side (left)
        L(-90, 0, -62, -28),               // slug needle
    ], SymbolKind.SourceTuner);

    // ── Load Tuner — wider box, passive (no drive circle); single LEFT pin ────
    // 400 × 200. Passive termination → NO drive circle. The termination zigzag (passive load) sits
    // on the PIN side (left, nearest the DUT); the tunable-Γ dial is on the far (right) side.
    // Pin "1" (DUT-facing) at (−300,0).
    private static Symbol BuildLoadTuner() => Sym([
        L(-300,   0, -200,   0),           // left lead → DUT-facing pin
        RRect(0,  0,  400,  200,  20),     // wider body
        PLine(-90,-44, -90,-28, -70,-14, -110,12, -70,36, -90,50, -90,55),  // termination zigzag — pin side (left)
        Circ( 90,  0,  40),                // tunable-Γ mark — far side (right)
        L(90, 0, 118, -28),                // slug needle
    ], SymbolKind.LoadTuner);

    /// <summary>
    /// Per-instance Tuner-family symbol. <paramref name="showBias"/> appends the embedded bias-tee +
    /// DC-supply annotation (loadpull.md §1.1) beneath the box. DISPLAY-ONLY — never changes the
    /// extracted netlist; the bias-tee hardware is identical across the three kinds, so the same add-on
    /// is appended to whichever base glyph (general / Source / Load) the kind selects. Cached per
    /// (kind, showBias), mirroring the SnP per-instance symbol path.
    /// </summary>
    public static Symbol PrimitivesForTuner(SymbolKind kind, bool showBias)
    {
        var key = (kind, showBias);
        if (!_tunerCache.TryGetValue(key, out var sym))
            _tunerCache[key] = sym = BuildTunerVariant(kind, showBias);
        return sym;
    }

    private static Symbol BuildTunerVariant(SymbolKind kind, bool showBias)
    {
        var baseSym = kind switch
        {
            SymbolKind.SourceTuner => _sourceTuner,
            SymbolKind.LoadTuner   => _loadTuner,
            _                      => _tuner,
        };
        if (!showBias) return baseSym;
        var prims = new List<SymbolPrimitive>(baseSym.Primitives);
        prims.AddRange(BiasTeeAddOn());
        return new Symbol(prims, baseSym.Pins);
    }

    // ── Shared bias-tee add-on — RF choke (2 coils) + Vdc two-bar supply ───────
    // Drawn beneath the box (bottom edge at y=+100), dropping straight down from box-bottom center.
    // Annotates that the tuner carries its own bias supply; identical for all three tuner kinds.
    private static IReadOnlyList<SymbolPrimitive> BiasTeeAddOn() =>
    [
        L(0, 100,  0, 124),                 // tee stub from box bottom
        A(0, 136, 12, -90, 180),            // choke coil 1
        A(0, 160, 12, -90, 180),            // choke coil 2
        L(0, 172,  0, 196),                 // lead to DC supply
        L(-22, 196, 22, 196),               // long bar (+)
        L(-12, 212, 12, 212),               // short bar (−)
        L(0, 212,  0, 236),                 // bottom tail
    ];

    // ── Generic — 2-port box with leads (horizontal fallback) ─────────────────

    private static Symbol BuildGeneric() => Sym([
        L(-200,  0, -80,  0),   // left lead
        L(  80,  0, 200,  0),   // right lead
        L( -80,-50,  80,-50),   // top
        L(  80,-50,  80, 50),   // right
        L(  80, 50, -80, 50),   // bottom
        L( -80, 50, -80,-50),   // left
    ], SymbolKind.Generic);
}
