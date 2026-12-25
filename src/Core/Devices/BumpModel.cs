using System.Numerics;
using CircuitRF.Core.Elaboration;
using CircuitRF.Diagnostics;

namespace CircuitRF.Core.Devices;

/// <summary>One bump, resolved (SI): a solid round rod <paramref name="Height"/> long, the last <paramref name="CapHeight"/> of it of another metal.</summary>
/// <param name="Count">How many carry the current side by side.</param>
/// <param name="MaxCurrent">Amps in one bump above which a DC run warns; null when its type states none.</param>
/// <param name="Added">Henries one bump adds to lines that end under its middle. May be negative.</param>
public sealed record BumpGeometry(double Diameter, double Height, double Sigma, double CapHeight, double CapSigma, double Count, double? MaxCurrent, double Added = 0)
{
    /// <summary>All of them together.</summary>
    public double Inductance => Added / Count;

    public double Resistance(double freqHz)
    {
        double cap = Math.Clamp(CapHeight, 0, Height);
        return (Rod(Height - cap, Sigma) + Rod(cap, CapSigma)) / Count;
        double Rod(double h, double sigma) => h <= 0 ? 0 : ViaFormulas.AcResistance(freqHz, h, Diameter / 2, 0, sigma, solid: true);
    }
}

/// <summary>
/// <c>BUMP</c> — a solder bump, copper pillar or ball between a part mounted face down and what it stands on (docs/design/flip-chip.md §6.2):
/// its series R(f) + jωL. L is what is typed and 0 otherwise: a line that ends under the bump's middle already holds about as much inductance as
/// the bump, and what is left over depends on the pitch, the line and the ground bumps, which a part with two pins cannot know (§6.1).
/// </summary>
public sealed class BumpModel(BumpGeometry geometry) : ComponentModel
{
    public const string TypeName = "BUMP";

    /// <summary>A size, or N, of zero or less.</summary>
    public static Diagnostic NotPositive(string instance, string row)
        => Diagnostic.Create("bump.not-positive", DiagnosticSeverity.Error, "{instance}: {row} must be more than 0.", ("instance", instance), ("row", row));

    public override int PortCount => 2;
    public override ModelKind Kind => ModelKind.Linear;

    public BumpGeometry Geometry { get; } = geometry;

    public override void Stamp(IMnaContext mna, ElaboratedComponent c, double omega)
    {
        Complex y = 1 / ViaModel.SeriesFloor(new Complex(Geometry.Resistance(omega / (2 * Math.PI)), omega * Geometry.Inductance));
        int a = c.Nodes[0], b = c.Nodes[1];
        mna.AddBlockAdmittance(a, a, y);
        mna.AddBlockAdmittance(a, b, -y);
        mna.AddBlockAdmittance(b, a, -y);
        mna.AddBlockAdmittance(b, b, y);
    }

    /// <summary>One line for each <c>BUMP</c> carrying more than its type's current at a DC solution; <paramref name="nodeVoltages"/>[i] is node i + 1.</summary>
    public static void WarnOverCurrent(ElaboratedNetlist nl, IReadOnlyList<double> nodeVoltages)
    {
        foreach (var c in nl.Components)
        {
            if (c.Model is BumpsModel { Bump.MaxCurrent: { } limit } all)
                for (int k = 0; k < all.NetCount; k++)
                    if (Math.Abs(V(c.Nodes[2 * k]) - V(c.Nodes[2 * k + 1])) / all.Resistance(k, 0) / all.Count(k) is var one && one > limit)
                        nl.AddWarningOnce($"bump.current:{c.InstancePath}.{k}", $"{c.InstancePath}: {one:G3} A in each bump of {all.Map.Nets[k]}, more than its type's {limit:G3} A.");
            if (c.Model is not BumpModel { Geometry: { MaxCurrent: { } most } g }) continue;
            double each = Math.Abs(V(c.Nodes[0]) - V(c.Nodes[1])) / Math.Max(g.Resistance(0), 1e-9) / g.Count;
            if (each > most)
                nl.AddWarningOnce("bump.current:" + c.InstancePath, $"{c.InstancePath}: {each:G3} A in each bump, more than its type's {most:G3} A.");
        }
        double V(int node) => node > 0 && node <= nodeVoltages.Count ? nodeVoltages[node - 1] : 0;
    }
}
