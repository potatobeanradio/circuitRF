using CircuitRF.Core;
using CircuitRF.Core.Devices;
using CircuitRF.Core.Devices.Composed;
using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Expressions;
using CircuitRF.Engine;
using Xunit;

namespace CircuitRF.Engine.Tests;

/// <summary>
/// Review 7: a composed model that evaluates to NaN at a Newton trial point throws <see cref="ComposedEvaluationException"/>.
/// The DC solve treats it as it treats an external device's refusal, backing off along the step, instead of letting it end
/// the run (it ended a whole model validation report).
/// </summary>
public sealed class DcComposedRefusalTests
{
    /// <summary>A diode that refuses above 1.5 V, the way a composed model's NaN does.</summary>
    private sealed class RefusingDiode : ComponentModel
    {
        public const double Is = 1e-12, Vt = 0.05;
        public override int PortCount => 1;
        public override ModelKind Kind => ModelKind.Nonlinear;
        public override NonlinearResult Evaluate(in PortVoltages v)
        {
            double x = v[0];
            if (!(x <= 1.5)) throw new ComposedEvaluationException($"constituent Id evaluated to NaN at v={x}.");
            double e = Math.Exp(x / Vt);
            var dg = new double[1, 1]; dg[0, 0] = Is / Vt * e;
            return new NonlinearResult([Is * (e - 1)], [0.0], dg, new double[1, 1]);
        }
    }

    [Fact]
    public void ATrialPointAComposedModelRefuses_IsBackedOffFrom()
    {
        var nl = new ElaboratedNetlist();
        int nd = nl.Nodes.GetOrAssign("nd");
        int n1 = nl.Nodes.GetOrAssign("n1");
        nl.AddComponent(new ElaboratedComponent("Vdc", "V1", [nd, 0], new Dictionary<string, Value> { ["Vdc"] = new Value(2.0) }, new VdcModel()));
        nl.AddComponent(new ElaboratedComponent("R", "R1", [nd, n1], new Dictionary<string, Value> { ["R"] = new Value(100.0) }, new ResistorModel()));
        nl.AddComponent(new ElaboratedComponent("D", "D1", [n1, 0], new Dictionary<string, Value>(), new RefusingDiode()));

        var dc = NonlinearDcEngine.Run(nl);
        Assert.True(dc.Converged);
        double v = dc.NodeVoltages[n1 - 1];   // index 0 = circuit node 1
        // The solution (about 1.18 V) is inside the range; only the first full step leaves it.
        Assert.InRange(v, 1.0, 1.5);
        Assert.Equal((2 - v) / 100, RefusingDiode.Is * (Math.Exp(v / RefusingDiode.Vt) - 1), 6);
    }
}
