using System.Numerics;
using CircuitRF.Core.Devices.Microstrip;
using CircuitRF.Core.Elaboration;

namespace CircuitRF.Core.Devices;

/// <summary>
/// MCROSS — microstrip cross-junction, 4-port (arms at ±X/±Y from centre; arm1 = −X/left, arm2 = +X/right,
/// arm3 = down, arm4 = up — MTEE's numbering, its through arms first and then its branch side, with the fourth arm
/// opposite the branch. Until 2026-12-18 the arms ran counter-clockwise from the right: GitHub #131).
///
/// <b>Gap closed (2026-07-29): the C/L1/L2/L3 closed forms were located and confirmed.</b> Source:
/// Gupta, Garg &amp; Chadha, <i>Computer-Aided Design of Microwave Circuits</i>, Artech House, 1981,
/// §6.2.7 "Cross-Junction", eqs (6.44)-(6.45) (<c>docs/sonnet-briefs/extract.pdf</c>, image-only
/// scan, transcribed directly from the page images at up to 1200 DPI per R1/R19 — the circuit
/// topology in particular (below) was re-verified against three independent high-resolution crops
/// of Fig. 6.3(e) before being trusted, specifically because it turned out to be asymmetric in a
/// way that is easy to misread). The earlier "ideal junction" stamp (Garg-Bahl's own cross-junction
/// paper being unobtainable at the time) is retired.
///
/// <b>Topology (Fig. 6.3(e) — CONFIRMED ASYMMETRIC, not a misreading):</b> a single internal star
/// node (the junction centre) plus ONE extra internal node on the arm4 (up) side only:
/// <list type="bullet">
/// <item>arm1 (through) — shunt <c>C</c> at the port, series <c>L1</c> to the centre.</item>
/// <item>arm2 (through) — shunt <c>C</c> at the port, series <c>L1</c> (the SAME value) to the
/// centre.</item>
/// <item>arm3 (stub, down) — shunt <c>C</c> at the port, series <c>L2</c> DIRECTLY to the centre.</item>
/// <item>arm4 (stub, up) — shunt <c>C</c> at the port, series <c>L2</c> (the SAME value as arm3's) to
/// an extra internal node, then series <c>L3</c> from there to the centre.</item>
/// </list>
/// The source draws <c>L3</c> once, on one stub only — confirmed by two independent
/// high-resolution crops of the figure (one stub's path shows exactly one coil between the centre and
/// the port; the other's shows two, with the shunt <c>C</c> at the port in both cases). This asymmetry
/// is the source's own equivalent-circuit choice (a reference-plane/fitting convenience), not
/// something this implementation introduces or could "correct" toward apparent symmetry without
/// fabricating data — that it is the UP arm is this component's own arbitrary-but-fixed mapping of that
/// choice onto ±Y, kept through the renumbering so a drawn cross simulates as it did, and recorded here so
/// it is never silently re-derived differently later.
///
/// <b>Y-matrix derivation (own algebra, not transcribed — only C/L1/L2/L3 are from the source):</b>
/// with a1=1/(jωL1), a2=1/(jωL2), a3=1/(jωL3), yc=jωC, sum23=a2+a3,
/// E = 2·a1·sum23 + a2·(a2+2·a3), k1=a1·sum23/E, k2=a2·a3/E, k4=a2·sum23/E, the reduced 4×4 port
/// admittance block (eliminating both internal nodes via KCL) is:
/// (through arms t, t'; the L3 stub s; the direct stub d)
/// Ytt=Yt't'=yc+a1·(1−k1); Ytt'=−a1·k1; Yts=Yt's=−a1·a2·a3/E;
/// Ytd=Yt'd=−a1·a2·sum23/E; Yss=yc+a2·a3·(1−k2)/sum23; Ydd=yc+a2·(1−k4);
/// Ysd=−a2²·a3/E. Confirmed reciprocal (every off-diagonal pair equal) before use.
///
/// <b>R11/R22 (microstrip-models.md): the source's own model is parameterised by exactly TWO
/// widths</b> — a uniform through-line width and a uniform stub width (its own "W1"/"W2",
/// confirming R22's symmetry-restriction finding directly from the primary source, not by
/// inference). This component accepts four independent widths; opposing arms are averaged
/// (R11's "preferable" option — usable, never silently mean-substituted) and the divergence is
/// reported once, exactly as before this gap was closed.
///
/// <b>R24 (microstrip-models.md): calibrated at εr = 9.9</b>, same caveat as <c>MicrostripTeeModel</c>
/// — no εr-scaling law is given by the source for this section either.
///
/// <b>Quasi-static, no dispersion</b> — same as <c>MicrostripTeeModel</c>: C/L1/L2/L3 carry no
/// frequency term in the source; static Hammerstad-Jensen Z0/eeff feed the through/stub Lw values
/// only where <see cref="HammerstadJensen"/> itself is invoked for the validity-range machinery
/// (R7/R-pc-12 — the same static physics <see cref="MicrostripLineModel"/> uses).
///
/// <b>Arms (brief DFR26-5 R-dfr26-5-3): the cross simulates the arms it draws</b>, as
/// <see cref="MicrostripTeeModel"/> does. <c>L1</c>-<c>L4</c> run from the centre to each pin
/// (<c>MCrossPCell</c>); arms 1/2 carry MLIN sections of <c>L − max(W3, W4)/2</c> and arms 3/4 of
/// <c>L − max(W1, W2)/2</c>, with the junction between them (<see cref="JunctionArms"/>). When BOTH
/// arms of one pair have no metal past the other pair, the drawn shape is a straight line with the
/// short pair's pins on it: the cross is then the other pair's two full lines meeting at those pins,
/// with no junction (arms 3/4 are tested first). One short arm alone is a tee-shaped cross and still
/// carries the junction. A cross declaring no length is the junction alone, as it always simulated,
/// reported once.
/// </summary>
public sealed class MicrostripCrossModel : ComponentModel, IReportsWarnings, ILumpedNetwork
{
    public override int PortCount => 4;
    public override ModelKind Kind => ModelKind.Linear;
    public override string[] TerminalNames => ["arm1", "arm2", "arm3", "arm4"];

    private readonly double _w1, _w2, _w3, _w4, _h, _t, _epsR;
    private readonly string _instancePath;
    private readonly MicrostripValidityReporter _reporter;
    private bool _warnedAsymmetry;
    private bool _warnedEpsR;

    // The arm sections, pin k → junction port k (null = no line), or — in a straight-line limit — the
    // long pair's full lines. All null and not straight when no length is declared: the junction alone.
    private readonly MicrostripLineModel?[] _arms = new MicrostripLineModel?[4];
    private readonly string? _unmodelledArms;

    /// <summary>Which pair forms a straight line with no junction: 0 = none, 1 = arms 1/2 (arms 3/4
    /// have no metal past them), 2 = arms 3/4.</summary>
    public int StraightLinePair { get; }

    /// <summary>The length of line each arm carries (m) — 0 for an arm with none.</summary>
    public IReadOnlyList<double> ArmSectionLengths { get; }

    /// <summary>R-mk-7/8 (brief-mklopf-performance-and-messages.md): routes this instance's
    /// validity-range warnings into ElaboratedNetlist.Warnings via the engine's post-Stamp drain —
    /// see IReportsWarnings' own doc comment. This model's own separate direct console notices
    /// below are pre-existing, out of this brief's stated scope, and are untouched.</summary>
    public IReadOnlyList<(string Key, string Message)> DrainWarnings()
        => [.. _reporter.Drain(), .. JunctionArms.DrainSections(_arms)];

    /// <param name="armLengthsMeters">L1-L4, each arm's length from the centre to its pin as drawn; an
    /// entry is null where the instance declares none, and a null or all-null list is the junction
    /// alone (a file written before the lengths existed).</param>
    public MicrostripCrossModel(double w1Meters, double w2Meters, double w3Meters, double w4Meters,
        double hMeters, double tMeters, double epsR, double sigmaSPerM, double tanD, string instancePath,
        IReadOnlyList<double?>? armLengthsMeters = null, double roughnessMeters = 0.0)
    {
        _w1 = w1Meters;
        _w2 = w2Meters;
        _w3 = w3Meters;
        _w4 = w4Meters;
        _h = hMeters;
        _t = tMeters;
        _epsR = epsR;
        _instancePath = instancePath;
        _reporter = new MicrostripValidityReporter(instancePath);

        var declared = armLengthsMeters ?? [null, null, null, null];
        double[] widths = [w1Meters, w2Meters, w3Meters, w4Meters];
        var lengths = new double[4];
        if (declared.All(l => l is null))
        {
            _unmodelledArms = "declares no arm lengths (L1-L4), so its arms are not simulated — only the "
                + "junction is. Set L1-L4 to simulate the arms the layout draws.";
        }
        else
        {
            double halfX = Math.Max(w3Meters, w4Meters) / 2.0;   // the ±Y arms cross arms 1/2 here
            double halfY = Math.Max(w1Meters, w2Meters) / 2.0;   // and the ±X arms cross arms 3/4
            double PastPlane(int k) => (declared[k] ?? 0.0) - (k < 2 ? halfX : halfY);
            bool NoMetalPast(int k) => declared[k] is not null && PastPlane(k) <= JunctionArms.ZeroLengthMeters;

            StraightLinePair = NoMetalPast(2) && NoMetalPast(3) ? 1
                : NoMetalPast(0) && NoMetalPast(1) ? 2
                : 0;
            for (int k = 0; k < 4; k++)
            {
                bool longPair = StraightLinePair != 0 && k / 2 == StraightLinePair - 1;
                bool shortPair = StraightLinePair != 0 && !longPair;
                lengths[k] = shortPair ? 0.0
                    : longPair ? Math.Max(0.0, declared[k] ?? 0.0)
                    : Math.Max(0.0, PastPlane(k));
                _arms[k] = JunctionArms.Section(lengths[k], widths[k], hMeters, tMeters, epsR, sigmaSPerM, tanD,
                    roughnessMeters, instancePath);
                if (_arms[k] is null) lengths[k] = 0.0;
            }

            var missing = Enumerable.Range(0, 4).Where(k => declared[k] is null).Select(k => $"L{k + 1}").ToArray();
            if (missing.Length > 0)
                _unmodelledArms = $"declares no {string.Join(", ", missing)}, so "
                    + (missing.Length == 1 ? "that arm is" : "those arms are") + " not simulated.";
        }
        ArmSectionLengths = lengths;
    }

    /// <summary>True when the R11 opposing-pair-mean approximation is in effect for this
    /// instance's parameters (W1≠W2 or W3≠W4) — exposed for direct testing of the report gate
    /// independent of the runtime stderr warning.</summary>
    public bool UsesOpposingMeanApproximation(out double throughDivergenceFraction, out double stubDivergenceFraction)
    {
        double throughMean = (_w1 + _w2) / 2.0;
        double stubMean = (_w3 + _w4) / 2.0;
        throughDivergenceFraction = throughMean > 0 ? Math.Abs(_w1 - _w2) / throughMean : 0.0;
        stubDivergenceFraction = stubMean > 0 ? Math.Abs(_w3 - _w4) / stubMean : 0.0;
        return _w1 != _w2 || _w3 != _w4;
    }

    public override void Stamp(IMnaContext mna, ElaboratedComponent c, double omega)
    {
        int n1 = c.Nodes[0], n2 = c.Nodes[1], n3 = c.Nodes[2], n4 = c.Nodes[3];

        if (omega <= 0.0)
        {
            // DC: ideal inductors short, the shunt capacitors open, the arm lines are lossless at
            // DC — all four ports collapse to one node, the true DC limit of this same network.
            var gDc = new Complex(1.0e9, 0.0);
            mna.AddAdmittance(n1, n2, gDc);
            mna.AddAdmittance(n1, n3, gDc);
            mna.AddAdmittance(n1, n4, gDc);
            return;
        }

        if (_unmodelledArms is not null)
            _reporter.ReportOnce("MCross:Arms", $"MCROSS {_unmodelledArms}");

        if (StraightLinePair != 0)
        {
            // A straight line with the short pair's pins on it: the long pair's lines meet at the
            // first short pin, and the second is tied to it.
            double freqHz = omega / (2.0 * Math.PI);
            int[] n = [n1, n2, n3, n4];
            int a = 2 * (StraightLinePair - 1), mid = a == 0 ? 2 : 0;
            JunctionArms.StampLine(mna, n[a], n[mid], _arms[a], freqHz);
            JunctionArms.StampLine(mna, n[mid], n[a + 1], _arms[a + 1], freqHz);
            JunctionArms.StampTie(mna, n[mid], n[mid + 1]);
            return;
        }

        if (_arms.All(x => x is null))
        {
            StampJunction(mna, n1, n4, n2, n3, omega);
            return;
        }

        JunctionArms.Stamp(mna, [n1, n2, n3, n4], _arms, omega,
            (block, ports) => StampJunction(block, ports[0], ports[3], ports[1], ports[2], omega));
    }

    /// <summary>brief TRN-6 R-trn6-10 — the cross network alone, when the instance has no arm lines: C from each pin to ground,
    /// L1 from pins 1 and 2 to the centre, L2 from pin 3 to the centre and from pin 4 to an inner node, L3 from there to the
    /// centre (Fig. 6.3(e)). Null with any arm.</summary>
    public LumpedNetwork? Lumped
    {
        get
        {
            if (StraightLinePair != 0 || _arms.Any(a => a is not null)) return null;
            var (cCap, l1, l2, l3) = JunctionValues();
            const int centre = 4, inner = 5;
            return new LumpedNetwork(4, 2,
            [
                new LumpedElement('C', 0, LumpedNetwork.Ground, cCap),
                new LumpedElement('C', 1, LumpedNetwork.Ground, cCap),
                new LumpedElement('C', 2, LumpedNetwork.Ground, cCap),
                new LumpedElement('C', 3, LumpedNetwork.Ground, cCap),
                new LumpedElement('L', 0, centre, l1),
                new LumpedElement('L', 1, centre, l1),
                new LumpedElement('L', 2, centre, l2),
                new LumpedElement('L', 3, inner, l2),
                new LumpedElement('L', inner, centre, l3),
            ]);
        }
    }

    /// <summary>The Gupta-Garg-Chadha cross network on its four reference-plane nodes, in the source's order: the two
    /// through arms are <paramref name="n1"/> and <paramref name="n3"/>, <paramref name="n2"/> is the stub carrying L3 (arm 4,
    /// up) and <paramref name="n4"/> the direct stub (arm 3, down).</summary>
    private void StampJunction(IMnaContext mna, int n1, int n2, int n3, int n4, double omega)
    {
        var (cCap, l1, l2, l3) = JunctionValues();

        var a1 = 1.0 / (Complex.ImaginaryOne * omega * l1);
        var a2 = 1.0 / (Complex.ImaginaryOne * omega * l2);
        var a3 = 1.0 / (Complex.ImaginaryOne * omega * l3);
        var yc = new Complex(0.0, omega * cCap);
        var sum23 = a2 + a3;
        var e = 2.0 * a1 * sum23 + a2 * (a2 + 2.0 * a3);
        var k1 = a1 * sum23 / e;
        var k2 = a2 * a3 / e;
        var k4 = a2 * sum23 / e;

        var yThroughThrough = yc + a1 * (1.0 - k1);      // Y11 = Y33
        var yThroughAcross = -a1 * k1;                    // Y13 = Y31
        var yThroughStub2 = -(a1 * a2 * a3) / e;           // Y12=Y21=Y23=Y32 (n2, the L3-bearing stub)
        var yThroughStub4 = -(a1 * a2 * sum23) / e;        // Y14=Y41=Y34=Y43 (n4, the direct stub)
        var y22 = yc + a2 * a3 * (1.0 - k2) / sum23;       // Y22
        var y44 = yc + a2 * (1.0 - k4);                    // Y44
        var y24 = -(a2 * a2 * a3) / e;                     // Y24 = Y42

        // Diagonal.
        mna.AddBlockAdmittance(n1, n1, yThroughThrough);
        mna.AddBlockAdmittance(n3, n3, yThroughThrough);
        mna.AddBlockAdmittance(n2, n2, y22);
        mna.AddBlockAdmittance(n4, n4, y44);

        // Off-diagonal, both directions (reciprocal).
        mna.AddBlockAdmittance(n1, n3, yThroughAcross);
        mna.AddBlockAdmittance(n3, n1, yThroughAcross);

        mna.AddBlockAdmittance(n1, n2, yThroughStub2);
        mna.AddBlockAdmittance(n2, n1, yThroughStub2);
        mna.AddBlockAdmittance(n3, n2, yThroughStub2);
        mna.AddBlockAdmittance(n2, n3, yThroughStub2);

        mna.AddBlockAdmittance(n1, n4, yThroughStub4);
        mna.AddBlockAdmittance(n4, n1, yThroughStub4);
        mna.AddBlockAdmittance(n3, n4, yThroughStub4);
        mna.AddBlockAdmittance(n4, n3, yThroughStub4);

        mna.AddBlockAdmittance(n2, n4, y24);
        mna.AddBlockAdmittance(n4, n2, y24);
    }

    /// <summary>C, L1, L2 and L3 (F, H, H, H): eqs 6.44-6.45, of the widths and h alone.</summary>
    private (double C, double L1, double L2, double L3) JunctionValues()
    {
        if (!_warnedEpsR && (_epsR < 9.0 || _epsR > 10.8))
        {
            _reporter.ReportOnce($"MCROSS:EpsR:{_instancePath}",
                $"C/L1/L2/L3 (Gupta-Garg-Chadha eq 6.44-6.45) are " +
                $"calibrated at a single point, epsR=9.9, with no epsR-scaling law given by the " +
                $"source; this instance's epsR={_epsR:G4} is an extrapolation beyond that.");
            _warnedEpsR = true;
        }

        if (!_warnedAsymmetry && UsesOpposingMeanApproximation(out double d13, out double d24))
        {
            _reporter.ReportOnce($"MCROSS:Asymmetry:{_instancePath}",
                $"opposing arms are not equal-width " +
                $"(W1={_w1:G3}m/W2={_w2:G3}m diverge {d13:P1}; W3={_w3:G3}m/W4={_w4:G3}m diverge {d24:P1}) " +
                "— the source's own cross-junction model (microstrip-models.md R11/R22) requires opposing " +
                "arms equal; this uses the arithmetic-mean-of-each-pair approximation, valid only while " +
                "opposing widths are similar.");
            _warnedAsymmetry = true;
        }

        double wThrough = (_w1 + _w2) / 2.0;
        double wStub = (_w3 + _w4) / 2.0;
        double u1 = wThrough / _h; // source's own "W1/h" (through)
        double u2 = wStub / _h;    // source's own "W2/h" (stub)

        _reporter.CheckRange("MCross", "ThroughW/h(C)", u1, 0.3, 3.0);
        _reporter.CheckRange("MCross", "StubW/h(C)", u2, 0.1, 3.0);
        _reporter.CheckRange("MCross", "ThroughW/h(L)", u1, 0.5, 2.0);
        _reporter.CheckRange("MCross", "StubW/h(L)", u2, 0.5, 2.0);

        // eq (6.44): C/W1 (pF/m).
        double bracket = (37.61 * u2 - 13.42 * Math.Sqrt(u2) + 159.38) * Math.Log(u1)
            + Math.Pow(u2, 3) + 74.0 * u2 + 130.0;
        double cOverW1 = 0.25 * bracket * Math.Pow(u1, -1.0 / 3.0) - 60.0 + 0.5 / u2 - 0.375 * u1 * (1.0 - u2);
        double cCap = cOverW1 * wThrough * 1e-12;

        // eq (6.45a): L1/h (nH/m).
        double l1OverH = ((165.6 * u2 + 31.2 * Math.Sqrt(u2) - 11.8 * u2 * u2) * u1 - 32.0 * u2 + 3.0)
            * Math.Pow(u1, -1.5);
        double l1 = l1OverH * _h * 1e-9;

        // L2/h: "obtained by replacing W1 by W2 and vice versa in (6.45a)".
        double l2OverH = ((165.6 * u1 + 31.2 * Math.Sqrt(u1) - 11.8 * u1 * u1) * u2 - 32.0 * u1 + 3.0)
            * Math.Pow(u2, -1.5);
        double l2 = l2OverH * _h * 1e-9;

        // eq (6.45b): "-L3/h (nH/m) = ...", i.e. L3/h is the negative of the RHS.
        double l3OverHNegated = 337.5 + (1.0 + 7.0 / u1) / u2 - 5.0 * u2 * Math.Cos(Math.PI / 2.0 * (1.5 - u1));
        double l3 = -l3OverHNegated * _h * 1e-9;
        return (cCap, l1, l2, l3);
    }
}
