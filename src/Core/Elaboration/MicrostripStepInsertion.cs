using CircuitRF.Core.Devices;
using CircuitRF.Core.Devices.Microstrip;
using CircuitRF.Core.Expressions;

namespace CircuitRF.Core.Elaboration;

/// <summary>
/// The width steps nobody places. Where exactly two microstrip pins meet on a net, on one substrate, with different
/// widths, a <see cref="MicrostripStepModel"/> goes between them: the wide part's pin moves to a node of its own and the step
/// joins the two. Whatever else is on the net (a capacitor, a port, a probe) stays on the narrow side, at the net's own node,
/// so its name still reads there.
/// <para>A step is fully set by the two widths, so it is not a part: it would only ever repeat what the schematic already
/// says. Each microstrip part carries a <c>Step</c> switch, on unless it says <c>Step=no</c>, and a step goes in only where
/// BOTH parts leave it on — a junction has two sides, and either may opt out of it without the other knowing.</para>
/// <para>Three or more microstrip pins on one net are a tee or a cross, which is its own part; nothing goes in there.</para>
/// <para>The open ends nobody places, too. A microstrip part's pin that nothing else is connected to is the strip's open
/// end: a <see cref="MicrostripOpenModel"/> goes on it, the fringing field past the end as a capacitance to ground. The
/// part's own <c>OpenEnd=no</c> leaves it out. A tee's or cross's free pin takes one only where its arm draws line past the
/// junction; with no arm there, the pin is the edge of the line it crosses.</para>
/// </summary>
public static class MicrostripStepInsertion
{
    /// <summary>The part's switch, taken off the instance line by the elaborator before any model sees it.</summary>
    public const string StepParamName = "Step";

    /// <summary>The part's open-end switch, taken off the instance line as <see cref="StepParamName"/> is.</summary>
    public const string OpenEndParamName = "OpenEnd";

    /// <summary>The parts whose free pins are a strip's open end. Not MGAP (its gap is its own model), MRADIAL (its one pin
    /// is the feed) or GSGPAD (a probe pad).</summary>
    private static readonly HashSet<string> OpenEndTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "MLIN", "MBEND", "MCURVE", "MMITER", "MCLIN", "MTEE", "MCROSS", "MTAPER", "MKLOPF", MicrostripMultiLineModel.TypeName,
    };

    /// <summary>Whether a part of this type has the <c>OpenEnd</c> switch.</summary>
    public static bool HasOpenEndSwitch(string componentType) => OpenEndTypes.Contains(componentType);

    /// <summary>Each microstrip part's strip width at each pin, by the parameter that holds it.</summary>
    private static readonly Dictionary<string, string[]> PinWidths = new(StringComparer.OrdinalIgnoreCase)
    {
        ["MLIN"]    = ["W", "W"],
        ["MBEND"]   = ["W", "W"],
        ["MCURVE"]  = ["W", "W"],
        ["MMITER"]  = ["W", "W"],
        ["MGAP"]    = ["W", "W"],
        ["MCLIN"]   = ["W", "W", "W", "W"],
        ["MTEE"]    = ["W1", "W2", "W3"],
        ["MCROSS"]  = ["W1", "W2", "W3", "W4"],
        ["MTAPER"]  = ["W1", "W2"],
        ["MKLOPF"]  = ["W1", "W2"],
        ["MRADIAL"] = ["W"],
        ["GSGPAD"]  = ["", "W"],   // pin 1 is the probe's tip, mid-pad: not a strip's end
    };

    /// <summary>Whether a part of this type has the <c>Step</c> switch: it has a strip width at its pins.</summary>
    public static bool HasStepSwitch(string componentType)
        => PinWidths.ContainsKey(componentType) || componentType.Equals(MicrostripMultiLineModel.TypeName, StringComparison.OrdinalIgnoreCase);

    /// <summary>The part's strip width at each pin, 0 where a pin is no strip's end or the width is not stated.</summary>
    private static double[] WidthsAt(ElaboratedComponent part)
    {
        if (part.ComponentType.Equals(MicrostripMultiLineModel.TypeName, StringComparison.OrdinalIgnoreCase))
        {
            // MCLINN: N strips, each W[k] or W; its pins are the near ends, then the far ends.
            var (w, _) = MicrostripMultiLineModel.StripsOf((int)Math.Round(RealOr(part, "N", 3.0)),
                (name, fallback) => RealOr(part, name, fallback), ComponentModelFactory.DefaultCoupledWidthMeters,
                ComponentModelFactory.DefaultCoupledGapMeters);
            return [.. w, .. w];
        }
        if (!PinWidths.TryGetValue(part.ComponentType, out var names)) return [];
        return [.. names.Select(n => TryReal(part, n, out double v) ? v : 0.0)];
    }

    private readonly record struct Pin(ElaboratedComponent Part, int Index, double W, double H, double T, double Er);

    /// <summary>Inserts every step <paramref name="netlist"/> has, after flattening and before anything reads node indices.</summary>
    internal static void Insert(ElaboratedNetlist netlist)
    {
        // How many pins sit on each node, every part counted: a microstrip pin alone on its node is an open end.
        var pinsOn = new Dictionary<int, int>();
        foreach (var part in netlist.Components)
            foreach (int n in part.Nodes)
                pinsOn[n] = pinsOn.GetValueOrDefault(n) + 1;

        var byNode = new Dictionary<int, List<Pin>>();
        var added = new List<ElaboratedComponent>();
        foreach (var part in netlist.Components)
        {
            double[] widths = WidthsAt(part);
            if (widths.Length == 0) continue;
            // A part that states no substrate is on the factory's, as its own model is.
            double h = RealOr(part, "H", ComponentModelFactory.DefaultSubstrateHMeters);
            double er = RealOr(part, "Er", ComponentModelFactory.DefaultSubstrateEpsR);
            double t = RealOr(part, "T", ComponentModelFactory.DefaultSubstrateTMeters);
            for (int k = 0; k < widths.Length && k < part.Nodes.Length; k++)
            {
                int node = part.Nodes[k];
                double w = widths[k];
                if (node == 0 || w <= 0) continue;
                if (pinsOn.GetValueOrDefault(node) == 1)
                {
                    if (!part.OpenEndOff && OpenEndTypes.Contains(part.ComponentType) && ArmDrawn(part.Model, k))
                    {
                        string path = $"{part.InstancePath}|open{k + 1}";
                        added.Add(new ElaboratedComponent(MicrostripOpenModel.TypeName, path, [node],
                            new Dictionary<string, Value> { ["W"] = new(w), ["H"] = new(h), ["T"] = new(t), ["Er"] = new(er) },
                            new MicrostripOpenModel(w, h, t, er, path)));
                    }
                    continue;
                }
                if (!byNode.TryGetValue(node, out var pins)) byNode[node] = pins = [];
                pins.Add(new Pin(part, k, w, h, t, er));
            }
        }

        foreach (var (node, pins) in byNode)
        {
            if (pins.Count != 2) continue;
            var (a, b) = (pins[0], pins[1]);
            if (ReferenceEquals(a.Part, b.Part) || a.Part.StepOff || b.Part.StepOff) continue;
            if (!Same(a.H, b.H) || !Same(a.Er, b.Er) || !Same(a.T, b.T))
            {
                netlist.AddWarningOnce($"step-substrates:{a.Part.InstancePath}:{b.Part.InstancePath}",
                    StepSwitchDiagnostics.DifferentSubstrates(a.Part.InstancePath, b.Part.InstancePath, Substrate(a), Substrate(b))
                        .Render());
                continue;
            }
            if (!MicrostripStep.IsStep(a.W, b.W)) continue;

            var (narrow, wide) = a.W < b.W ? (a, b) : (b, a);
            string path = StepPath(narrow.Part.InstancePath, wide.Part.InstancePath);
            int wideNode = netlist.Nodes.GetOrAssign($"__step_{wide.Part.InstancePath}_p{wide.Index + 1}");
            wide.Part.Nodes[wide.Index] = wideNode;

            var model = new MicrostripStepModel(narrow.W, wide.W, narrow.H, narrow.T, narrow.Er, path);
            var parameters = new Dictionary<string, Value>
            {
                ["W1"] = new(narrow.W), ["W2"] = new(wide.W), ["H"] = new(narrow.H), ["T"] = new(narrow.T), ["Er"] = new(narrow.Er),
            };
            added.Add(new ElaboratedComponent(MicrostripStepModel.TypeName, path, [node, wideNode], parameters, model));
        }
        foreach (var c in added)
        {
            netlist.AddComponent(c);
            netlist.DrainModelWarnings(c.Model);
        }
    }

    /// <summary>Whether pin <paramref name="k"/> of a tee or cross ends a drawn arm: one with line past the junction. Every
    /// other part's pins are a strip's end.</summary>
    internal static bool ArmDrawn(ComponentModel model, int k) => model switch
    {
        MicrostripTeeModel tee => k < tee.ArmSectionLengths.Count && tee.ArmSectionLengths[k] > 0,
        MicrostripCrossModel cross => k < cross.ArmSectionLengths.Count && cross.ArmSectionLengths[k] > 0,
        _ => true,
    };

    /// <summary>The step's name: the two parts' names under the narrow one's cell, <c>X1.TL1|TL2</c>.</summary>
    private static string StepPath(string narrowPath, string widePath)
    {
        int dot = narrowPath.LastIndexOf('.');
        string prefix = dot >= 0 ? narrowPath[..(dot + 1)] : "";
        string wideName = prefix.Length > 0 && widePath.StartsWith(prefix, StringComparison.Ordinal) ? widePath[prefix.Length..] : widePath;
        return $"{narrowPath}|{wideName.Replace('.', '_')}";
    }

    private static bool TryReal(ElaboratedComponent part, string key, out double value)
    {
        value = 0;
        if (!part.Parameters.TryGetValue(key, out var v) || v.Kind != ValueKind.Real) return false;
        value = v.AsReal();
        return true;
    }

    private static string Substrate(Pin p)
        => $"H {p.H * 1e3:0.###} mm, Er {p.Er:0.###}, T {p.T * 1e6:0.#} um";

    private static double RealOr(ElaboratedComponent part, string key, double fallback)
        => TryReal(part, key, out double v) ? v : fallback;

    private static bool Same(double x, double y) => Math.Abs(x - y) <= 1e-9 * Math.Max(Math.Abs(x), Math.Abs(y));
}
