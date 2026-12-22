using System.Numerics;
using CircuitRF.Core.Devices.Microstrip;
using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Expressions;

namespace CircuitRF.Core.Devices;

/// <summary>
/// A planned microstrip passive (docs/design/rf-passives.md): MWPD, the equal-split Wilkinson divider
/// (<see cref="WilkinsonPlan"/>), the hybrids MBLC (<see cref="BranchLinePlan"/>) and MRRC (<see cref="RatRacePlan"/>),
/// the Gysel, Bagley and tee dividers (<see cref="GyselPlan"/>, <see cref="BagleyPlan"/>, <see cref="TeeDividerPlan"/>),
/// the coupled-line parts (<see cref="CoupledLineCouplerPlan"/>, <see cref="LangePlan"/>,
/// <see cref="MarchandBalunPlan"/>, <see cref="SchiffmanPlan"/>), the coupled array (<see cref="CoupledArrayPlan"/>), the coupled-resonator filters
/// (<see cref="CoupledResonatorPlan"/>) and the ladder (<see cref="LadderPlan"/>). It has no line physics of its own: each
/// section of the plan is the EXISTING part's model (<see cref="MicrostripTeeModel"/>, <see cref="MicrostripCrossModel"/>,
/// <see cref="MicrostripCurveModel"/>,
/// <see cref="MicrostripLineModel"/>, <see cref="MicrostripCoupledLineModel"/>, <see cref="MicrostripMiterBendModel"/>,
/// <see cref="MicrostripBendModel"/>, <see cref="MicrostripGapModel"/>, <see cref="MicrostripTaperModel"/>,
/// <see cref="MicrostripRadialStubModel"/>, the N-line <see cref="MicrostripMultiLineModel"/>; an open end
/// <see cref="MicrostripOpenEnd"/>'s capacitance on MLIN's or MCLIN's own line; a broadside pair
/// <see cref="MicrostripBroadsideCoupledModel"/>'s or its stripline twin's; a wiggly pair MCLIN's modes with a longer odd
/// path, <see cref="WigglyLineModel"/>), stamped into a
/// <see cref="LocalAdmittanceBlock"/> on the plan's nodes, and the internal nodes are Kron-reduced away so the
/// instance stamps one block on its pins — the way MTEE stamps the arms it draws (<see cref="JunctionArms"/>).
/// The same network built from explicit instances of those parts is therefore the same matrix.
///
/// <para>DC: every section is lossless there and joins the ends of each of its strips (a gap and an open end join
/// nothing), so the pins fall into the plan's copper islands — each island's pins declared as shorts for the DC
/// engines (<see cref="IDcShortedTerminals"/>), and tied as MTEE ties its own by an ω = 0 stamp. A Wilkinson is one island; a coupler's two strips are two.</para>
/// </summary>
public sealed class MicrostripPlanModel : ComponentModel, IReportsWarnings, IDcShortedTerminals
{
    private readonly PassivePlan _plan;
    private readonly (ComponentModel Model, ElaboratedComponent At)[] _sections;
    private readonly MicrostripValidityReporter _reporter;
    private readonly int _blockSize;

    /// <summary>The plan this model stamps, its sites included: what LVS and Place site parts read a placed part's sites from.</summary>
    public PassivePlan Plan => _plan;

    public override int PortCount => _plan.Pins.Count;
    public override ModelKind Kind => ModelKind.Linear;
    public override string[] TerminalNames => [.. _plan.Pins];
    public IReadOnlyList<(int A, int B)> DcShortedTerminals { get; }

    public MicrostripPlanModel(PassivePlan plan, MicrostripSubstrate s, string instancePath)
    {
        _plan = plan;
        var sections = plan.Sections.Select(section => Build(section, s, instancePath)).ToList();
        AddOpenEnds(plan, sections, s, instancePath);
        _blockSize = plan.NodeCount + AddSteps(plan, sections, s, instancePath);
        _sections = [.. sections];
        _reporter = new MicrostripValidityReporter(instancePath);
        foreach (var warning in plan.Warnings) _reporter.ReportOnce(warning.Id, warning.Render());
        DcShortedTerminals = Islands(plan);
    }

    /// <summary>Each pin paired with the first pin on its copper island: a tree, so the DC shorts form no loop.</summary>
    private static (int A, int B)[] Islands(PassivePlan plan)
    {
        var root = Enumerable.Range(0, plan.NodeCount + 1).ToArray();
        int Find(int n) => root[n] == n ? n : root[n] = Find(root[n]);
        foreach (var section in plan.Sections)
        {
            var n = section.Nodes;
            IEnumerable<(int, int)> joins = section switch
            {
                PlanCoupledLine c => Enumerable.Range(0, c.Fingers).Select(k => (n[2 * k], n[2 * k + 1])),
                PlanCoupledStrips m => Enumerable.Range(0, m.W.Count).Select(k => (n[2 * k], n[2 * k + 1])),
                PlanGap or PlanOpen => [],
                PlanBroadsideLine => [(n[0], n[1]), (n[2], n[3])],
                _ => n.Skip(1).Select(x => (n[0], x)),
            };
            foreach (var (a, b) in joins) root[Find(a)] = Find(b);
        }
        int pins = plan.Pins.Count;
        return [.. Enumerable.Range(1, pins - 1)
            .Select(k => (A: Enumerable.Range(0, k + 1).First(j => Find(j + 1) == Find(k + 1)), B: k))
            .Where(p => p.A != p.B)];
    }

    private static (ComponentModel, ElaboratedComponent) Build(PlanSection section, MicrostripSubstrate s, string path)
    {
        ComponentModel model = section switch
        {
            PlanTee t => new MicrostripTeeModel(t.W1, t.W2, t.W3, s.HMeters, s.TMeters, s.EpsR, s.SigmaSPerM, s.TanD,
                path, t.L1, t.L2, t.L3, s.RoughnessMeters),
            PlanCross x => new MicrostripCrossModel(x.W1, x.W2, x.W3, x.W4, s.HMeters, s.TMeters, s.EpsR, s.SigmaSPerM,
                s.TanD, path, [x.L1, x.L2, x.L3, x.L4], s.RoughnessMeters),
            PlanCurve c => new MicrostripCurveModel(c.W, c.AngleDeg, c.Radius, s.HMeters, s.TMeters, s.EpsR,
                s.SigmaSPerM, s.TanD, path, s.RoughnessMeters),
            PlanLine l => new MicrostripLineModel(l.W, l.L, s.HMeters, s.TMeters, s.EpsR, s.SigmaSPerM, s.TanD, path,
                s.RoughnessMeters),
            PlanCoupledLine { Fingers: 2, Wiggly: true } p => new WigglyLineModel(p, s, path),
            PlanCoupledLine { Fingers: 2 } p => new MicrostripCoupledLineModel(p.W, p.S, p.L, s.HMeters, s.TMeters,
                s.EpsR, s.SigmaSPerM, s.TanD, path, s.RoughnessMeters),
            PlanBroadsideLine { Stack: { Stripline: true } b } p => new StriplineBroadsideCoupledModel(p.W, p.O, p.L,
                b.Hs, b.Ha, b.Hb, b.Ta, b.Tb, b.EpsR, b.SigmaSPerM, b.TanD, path, s.RoughnessMeters),
            PlanBroadsideLine { Stack: var b } p => new MicrostripBroadsideCoupledModel(p.W, p.O, p.L, b.Hb, b.Hs,
                b.Ta, b.Tb, b.Hd, b.EpsR, b.SigmaSPerM, b.TanD, path, s.RoughnessMeters),
            PlanCoupledLine p => new InterdigitatedLineModel(p.W, p.S, p.L, p.Fingers, s, path),
            PlanCoupledStrips m => new MicrostripMultiLineModel(m.W, m.S, m.L, s, path),
            PlanBend b => b.M is { } m
                ? new MicrostripMiterBendModel(b.W, b.AngleDeg, m, s.HMeters, s.TMeters, s.EpsR, s.SigmaSPerM, s.TanD,
                    path, s.RoughnessMeters)
                : new MicrostripBendModel(b.W, b.AngleDeg, MicrostripBendMiter.None, s.HMeters, s.TMeters, s.EpsR,
                    s.SigmaSPerM, s.TanD, path),
            PlanGap g => new MicrostripGapModel(g.W, g.S, s.HMeters, s.EpsR, path),
            PlanTaper t => new MicrostripTaperModel(t.W1, t.W2, t.L, s.HMeters, s.TMeters, s.EpsR, s.SigmaSPerM, s.TanD,
                path),
            PlanOpen o => new MicrostripOpenEndModel(o, s, path),
            PlanRadialStub r => new MicrostripRadialStubModel(r.W, r.Ro, r.AngleDeg, r.Sides, s, path),
            _ => throw new NotSupportedException(section.GetType().Name),
        };
        // The nodes are a copy: a step moves a section's pin (AddSteps), and the plan's own sections are what LVS and the
        // layout read.
        return (model, new ElaboratedComponent(model.GetType().Name, path,
            section is PlanCoupledStrips strips ? strips.ModelNodes : [.. section.Nodes], new Dictionary<string, Value>(), model));
    }

    /// <summary>
    /// The width steps inside the plan, by the rule the elaborator applies between parts (<see cref="MicrostripStepInsertion"/>):
    /// where exactly two sections' pins meet on a node with different widths, the wide section's pin moves to a node of its
    /// own after the plan's and a <see cref="MicrostripStepModel"/> joins the two. Returns how many nodes that added.
    /// </summary>
    private static int AddSteps(PassivePlan plan, List<(ComponentModel Model, ElaboratedComponent At)> sections,
        MicrostripSubstrate s, string path)
    {
        var byNode = new Dictionary<int, List<(ElaboratedComponent At, int Pin, double W)>>();
        foreach (var (section, (_, at)) in plan.Sections.Zip(sections))
        {
            double[] widths = PinWidths(section);
            for (int k = 0; k < widths.Length && k < at.Nodes.Length; k++)
            {
                if (at.Nodes[k] == 0 || widths[k] <= 0) continue;
                if (!byNode.TryGetValue(at.Nodes[k], out var pins)) byNode[at.Nodes[k]] = pins = [];
                pins.Add((at, k, widths[k]));
            }
        }
        int added = 0;
        foreach (var (node, pins) in byNode.OrderBy(kv => kv.Key))
        {
            if (pins.Count != 2 || ReferenceEquals(pins[0].At, pins[1].At) || !MicrostripStep.IsStep(pins[0].W, pins[1].W)) continue;
            var (narrow, wide) = pins[0].W < pins[1].W ? (pins[0], pins[1]) : (pins[1], pins[0]);
            int wideNode = plan.NodeCount + ++added;
            wide.At.Nodes[wide.Pin] = wideNode;
            var model = new MicrostripStepModel(narrow.W, wide.W, s.HMeters, s.TMeters, s.EpsR, path);
            sections.Add((model, new ElaboratedComponent(MicrostripStepModel.TypeName, path, [node, wideNode],
                new Dictionary<string, Value>(), model)));
        }
        return added;
    }

    /// <summary>
    /// The open ends inside the plan, by the rule the elaborator applies to parts (<see cref="MicrostripStepInsertion"/>): a
    /// section's pin alone on an internal node (not one of the passive's pins, no other section on it, no
    /// <see cref="PlanOpen"/> already there) is a strip's open end, and a <see cref="MicrostripOpenModel"/> goes on it.
    /// </summary>
    private static void AddOpenEnds(PassivePlan plan, List<(ComponentModel Model, ElaboratedComponent At)> sections,
        MicrostripSubstrate s, string path)
    {
        var pinsOn = new Dictionary<int, int>();
        foreach (var (_, at) in sections)
            foreach (int n in at.Nodes) pinsOn[n] = pinsOn.GetValueOrDefault(n) + 1;
        var opens = new List<(ComponentModel, ElaboratedComponent)>();
        foreach (var (section, (model, at)) in plan.Sections.Zip(sections))
        {
            if (section is PlanOpen or PlanGap or PlanRadialStub) continue;
            double[] widths = PinWidths(section);
            for (int k = 0; k < widths.Length && k < at.Nodes.Length; k++)
            {
                int node = at.Nodes[k];
                if (node <= plan.Pins.Count || widths[k] <= 0 || pinsOn.GetValueOrDefault(node) != 1
                    || !MicrostripStepInsertion.ArmDrawn(model, k)) continue;
                var open = new MicrostripOpenModel(widths[k], s.HMeters, s.TMeters, s.EpsR, path);
                opens.Add((open, new ElaboratedComponent(MicrostripOpenModel.TypeName, path, [node], new Dictionary<string, Value>(), open)));
            }
        }
        sections.AddRange(opens);
    }

    /// <summary>A section's strip width at each of its stamping pins, in its <see cref="ElaboratedComponent.Nodes"/> order; none
    /// for a broadside pair, whose two strips are on different conductors, nor for an open end, which ends a strip rather
    /// than meeting one (a capacitor on the node, as the elaborator counts one).</summary>
    private static double[] PinWidths(PlanSection section) => section switch
    {
        PlanLine l => [l.W, l.W],
        PlanBend b => [b.W, b.W],
        PlanCurve c => [c.W, c.W],
        PlanGap g => [g.W, g.W],
        PlanTaper t => [t.W1, t.W2],
        PlanTee t => [t.W1, t.W2, t.W3],
        PlanCross x => [x.W1, x.W2, x.W3, x.W4],
        PlanRadialStub r => [r.W],
        PlanCoupledLine c => [.. Enumerable.Repeat(c.W, c.Nodes.Length)],
        PlanCoupledStrips m => [.. m.W, .. m.W],
        _ => [],
    };

    public IReadOnlyList<(string Key, string Message)> DrainWarnings()
        => [.. _sections.Select(x => x.Model).OfType<IReportsWarnings>().SelectMany(m => m.DrainWarnings())
                        .DistinctBy(w => w.Key), .. _reporter.Drain()];

    public override void Stamp(IMnaContext mna, ElaboratedComponent c, double omega)
    {
        if (omega <= 0.0)
        {
            var g = new Complex(1.0e9, 0.0);
            foreach (var (a, b) in DcShortedTerminals) mna.AddAdmittance(c.Nodes[a], c.Nodes[b], g);
            return;
        }
        var block = new LocalAdmittanceBlock(_blockSize);
        foreach (var (model, at) in _sections) model.Stamp(block, at, omega);
        block.ReduceOnto(mna, c.Nodes);
    }
}

/// <summary>
/// An interdigitated section of N (even) edge-coupled strips, alternate strips forming two conductors (a
/// <see cref="PlanCoupledLine"/> with more than two fingers). Ou's equations (<see cref="LangePlan"/>) built from the
/// pair of two adjacent strips, which is MCLIN at the same W and S: <see cref="MicrostripCoupledLineModel.ModesAt"/>
/// gives that pair's Ze, Zo and modal εeff, and <see cref="MicrostripCoupledLineModel.Gamma"/> each mode's γ.
///
/// <para>The strips of a conductor are joined only by parts on the passive's pins, so each strip keeps its own ends.
/// With every strip of a conductor at one potential, as Ou assumes, each strip carries its own share of the
/// conductor's modal admittances: an outer strip Ye to ground and Yo with its neighbour (it IS the pair's edge), a strip
/// between two Ye·Ye/(Ye + Ym) to ground plus 2·(Yo − Ye) to its two neighbours, with Ym = (Yo − Ye)/2. Each
/// conductor-A strip and its mirror image in conductor B carry equal shares, so each such pair stamps as a symmetric
/// coupled pair of those modal impedances (<see cref="CLineModel.StampModalPair"/>). Joined at their ends by ideal
/// jumpers the shares add back to Ou's Ze,N and Zo,N exactly; a real jumper carries its strip's share of the current.
/// Loss: each mode's conductor loss is MLIN's Wheeler rule over the conductor's N/2 strips.</para>
/// </summary>
internal sealed class InterdigitatedLineModel : ComponentModel, IReportsWarnings, IDcShortedTerminals
{
    private readonly MicrostripCoupledLineModel _pair;
    private readonly int _fingers;
    private readonly double _l;

    public override int PortCount => 2 * _fingers;
    public override ModelKind Kind => ModelKind.Linear;
    public IReadOnlyList<(int A, int B)> DcShortedTerminals { get; }

    public InterdigitatedLineModel(double w, double s, double l, int fingers, MicrostripSubstrate sub, string path)
    {
        if (fingers < 4 || fingers % 2 != 0)
            throw new ArgumentException($"An interdigitated section has an even number of strips, at least 4; {fingers} given.");
        _pair = new MicrostripCoupledLineModel(w, s, l, sub.HMeters, sub.TMeters, sub.EpsR, sub.SigmaSPerM, sub.TanD, path,
            sub.RoughnessMeters);
        _fingers = fingers;
        _l = l;
        DcShortedTerminals = [.. Enumerable.Range(0, fingers).Select(k => (2 * k, 2 * k + 1))];
    }

    public IReadOnlyList<(string Key, string Message)> DrainWarnings() => _pair.DrainWarnings();

    public override void Stamp(IMnaContext mna, ElaboratedComponent c, double omega)
    {
        double f = omega / (2.0 * Math.PI);
        var m = _pair.ModesAt(f);
        var (zeN, zoN) = LangePlan.Equivalent(m.Ze, m.Zo, _fingers);
        double half = _fingers / 2.0;
        var (ge, go) = _pair.Gamma(f, m with { Ze = zeN * half, Zo = zoN * half });
        double ye = 1.0 / m.Ze, yo = 1.0 / m.Zo, ym = (yo - ye) / 2.0;
        double yIn = ye * ye / (ye + ym);
        var n = c.Nodes;
        // Strip k (0-based, top first) of conductor A (even k) pairs with its mirror N-1-k in conductor B.
        for (int k = 0; k < _fingers; k += 2)
        {
            int b = _fingers - 1 - k;
            bool outer = k == 0;
            double yEven = outer ? ye : yIn, yOdd = outer ? yo : yIn + 2.0 * (yo - ye);
            CLineModel.StampModalPair(mna, n[2 * k], n[2 * k + 1], n[2 * b], n[2 * b + 1],
                1.0 / yEven, ge * _l, 1.0 / yOdd, go * _l);
        }
    }
}

/// <summary>
/// An open end (<see cref="PlanOpen"/>): <see cref="MicrostripOpenEnd"/>'s end capacitance on the line's own Z0 and εeff
/// at each frequency, MLIN's (<see cref="MicrostripLineModel.LineParameters"/>) for one strip's end and the MCLIN pair's
/// modes (<see cref="MicrostripCoupledLineModel.ModesAt"/>) for a pair's two. Each mode of a pair takes the same Δl form
/// at its own static εeff and its own capacitance Ce or Co: driven alike, each end sees Ce to ground; driven opposite,
/// Ce plus twice the mutual. So each end stamps Ce to ground and the two (Co − Ce)/2 between them. An open at DC.
/// </summary>
internal sealed class MicrostripOpenEndModel : ComponentModel, IReportsWarnings
{
    private readonly MicrostripLineModel? _line;
    private readonly MicrostripCoupledLineModel? _pair;
    private readonly double _dlEven, _dlOdd;
    private readonly MicrostripValidityReporter _reporter;

    public override int PortCount => _pair is null ? 1 : 2;
    public override ModelKind Kind => ModelKind.Linear;

    public MicrostripOpenEndModel(PlanOpen o, MicrostripSubstrate s, string path)
    {
        _reporter = new MicrostripValidityReporter(path);
        switch (o.Nodes.Length, o.S)
        {
            case (1, null):
                _line = new MicrostripLineModel(o.W, 0.0, s.HMeters, s.TMeters, s.EpsR, s.SigmaSPerM, s.TanD, path,
                    s.RoughnessMeters);
                _dlEven = MicrostripOpenEnd.Extension(o.W, s.HMeters, s.EpsR, _line.LineParameters(0.0).EeffStatic, _reporter);
                break;
            case (2, { } gap):
                _pair = new MicrostripCoupledLineModel(o.W, gap, 0.0, s.HMeters, s.TMeters, s.EpsR, s.SigmaSPerM, s.TanD,
                    path, s.RoughnessMeters);
                var m = _pair.ModesAt(0.0);
                _dlEven = MicrostripOpenEnd.Extension(o.W, s.HMeters, s.EpsR, m.EeffE, _reporter);
                _dlOdd = MicrostripOpenEnd.Extension(o.W, s.HMeters, s.EpsR, m.EeffO, _reporter);
                break;
            default:
                throw new ArgumentException(
                    $"An open end is one strip's end (one node, no S) or a coupled pair's two ends (two nodes and S); {o.Nodes.Length} nodes given.");
        }
    }

    public IReadOnlyList<(string Key, string Message)> DrainWarnings()
        => [.. _reporter.Drain(), .. _line?.DrainWarnings() ?? _pair!.DrainWarnings()];

    public override void Stamp(IMnaContext mna, ElaboratedComponent c, double omega)
    {
        if (omega <= 0.0) return;
        double f = omega / (2.0 * Math.PI);
        var n = c.Nodes;
        if (_line is not null)
        {
            var p = _line.LineParameters(f);
            mna.AddAdmittance(n[0], 0, new Complex(0.0, omega * MicrostripOpenEnd.Capacitance(_dlEven, p.Eeff, p.Z0)));
            return;
        }
        var m = _pair!.ModesAt(f);
        double ce = MicrostripOpenEnd.Capacitance(_dlEven, m.EeffE, m.Ze);
        double co = MicrostripOpenEnd.Capacitance(_dlOdd, m.EeffO, m.Zo);
        mna.AddAdmittance(n[0], 0, new Complex(0.0, omega * ce));
        mna.AddAdmittance(n[1], 0, new Complex(0.0, omega * ce));
        mna.AddAdmittance(n[0], n[1], new Complex(0.0, omega * (co - ce) / 2.0));
    }
}

/// <summary>
/// An edge-coupled pair with saw-tooth facing edges (A. Podell, "A High Directivity Microstrip Coupler Technique," 1970
/// G-MTT Symposium Digest, pp. 33-36, DOI 10.1109/GMTT.1970.1122761): MCLIN's own modes at the pair's W and S, with the
/// odd mode run over <see cref="PlanCoupledLine.OddLengthFactor"/> times the length, the paper's effective odd-mode
/// length correction for current that follows the teeth. Only approximate: the teeth also change the odd mode's
/// capacitance, which this model does not see, and says so.
/// </summary>
internal sealed class WigglyLineModel : ComponentModel, IReportsWarnings, IDcShortedTerminals
{
    private readonly MicrostripCoupledLineModel _pair;
    private readonly double _l, _k;
    private readonly string _path;
    private bool _warned;

    public override int PortCount => 4;
    public override ModelKind Kind => ModelKind.Linear;
    public IReadOnlyList<(int A, int B)> DcShortedTerminals { get; } = [(0, 1), (2, 3)];

    public WigglyLineModel(PlanCoupledLine p, MicrostripSubstrate s, string path)
    {
        _pair = new MicrostripCoupledLineModel(p.W, p.S, p.L, s.HMeters, s.TMeters, s.EpsR, s.SigmaSPerM, s.TanD, path,
            s.RoughnessMeters);
        _l = p.L;
        _k = p.OddLengthFactor;
        _path = path;
    }

    public IReadOnlyList<(string Key, string Message)> DrainWarnings()
    {
        var w = _pair.DrainWarnings().ToList();
        if (!_warned)
        {
            _warned = true;
            w.Add(("wiggly-coupler:approximate", $"{_path}: the wiggly edges are modelled as a longer odd-mode path only "
                + $"({_k:G4} times the length); the teeth's effect on the odd-mode impedance is not, so the directivity is an "
                + "estimate and EM is the judge."));
        }
        return w;
    }

    public override void Stamp(IMnaContext mna, ElaboratedComponent c, double omega)
    {
        double f = omega / (2.0 * Math.PI);
        var m = _pair.ModesAt(f);
        var (ge, go) = _pair.Gamma(f, m);
        CLineModel.StampModalPair(mna, c.Nodes[0], c.Nodes[1], c.Nodes[2], c.Nodes[3], m.Ze, ge * _l, m.Zo, go * _l * _k);
    }
}
