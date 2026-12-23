// brief-em-port-plane-shift — the ports' De-embed distances, put on the ports a planar run solves.
//
// A port states its distance on its layout label (LabelShape.PortDeembed), and nowhere else, so every setup of the layout uses it. The
// engine takes it on PlanarPort.PlaneShiftM. Everything that judges a distance is the engine's (PlanarPlaneShift): this only
// carries it, so the run, `check`, `explain` and the EM panel ask one thing.

using System.Globalization;
using CircuitRF.Engine.Mom;

namespace CircuitRF.Design.Layout.Em;

public static class EmPlaneShifts
{
    /// <summary>A label's own De-embed distance, micrometres; zero for none.</summary>
    public static double LabelUm(LabelShape? label, double dbuPerMicron) => (label?.PortDeembed ?? 0) / dbuPerMicron;

    /// <summary>
    /// <paramref name="ports"/> with each port's De-embed distance on it. The label serves the layout's other setups and 3D runs
    /// too, so on a port no planar run calibrates its distance is left unused and said, not refused.
    /// </summary>
    /// <param name="switched">The run solves its drawn edge ports Uncalibrated because their feeds could not be calibrated: a
    /// distance the user asked for is then carried all the same, so the kernel refuses it by name.</param>
    public static EmPortExtractionResult Apply(EmPortExtractionResult ports, double dbuPerMicron,
                                               out IReadOnlyList<string> warnings, bool switched = false)
    {
        warnings = [];
        if (!ports.Ok || ports.Rows.All(r => r.Label.PortDeembed is null or 0)) return ports;
        var said = new List<string>();
        var labels = ports.Rows.GroupBy(r => r.Number).ToDictionary(g => g.Key, g => g.First().Label);
        var moved = ports.Ports.Select(p =>
        {
            double um = LabelUm(labels.GetValueOrDefault(p.Number), dbuPerMicron);
            if (um == 0) return p;
            if (p.Kind == PlanarPortKind.Edge && (!p.Uncalibrated || switched)) return p with { PlaneShiftM = um * 1e-6 };
            said.Add($"Port {p.Number}'s De-embed distance is not used: only a calibrated edge port takes one on a planar run.");
            return p;
        }).ToList();
        warnings = said;
        return ports with { Ports = moved };
    }

    /// <summary>What the cross-section kernel says of the labels' distances: it calibrates no port, so it uses none. Null when no
    /// label has one.</summary>
    public static string? UnusedByCrossSection(IEnumerable<LayoutShape> shapes, string kernelName)
    {
        var ports = Stating(shapes).Select(l => l.Text).ToList();
        return ports.Count == 0 ? null
            : $"The De-embed distance of port{(ports.Count == 1 ? "" : "s")} {string.Join(", ", ports)} is not used: the {kernelName} calibrates " +
              "no port. Set Analysis to the full-wave planar kernel to use it.";
    }

    /// <summary>D6 — why a cell with a De-embed distance cannot stand in for its schematic, or null. The line taken off is not in
    /// the result, so the circuit's cell would be a shorter one than the layout.</summary>
    public static string? CellRefusal(string cellName, IEnumerable<LayoutShape> shapes, double dbuPerMicron)
    {
        if (Stating(shapes).FirstOrDefault(l => l.PortKind is null or PlanarPortKind.Edge && !l.PortUncalibrated) is not { } label) return null;
        return $"Port {label.Text} of {cellName}'s layout has a De-embed distance of {Um(LabelUm(label, dbuPerMicron))} µm, so an EM result " +
               "leaves out that much of the layout and is not the cell its schematic draws. Clear it in the port's Properties.";
    }

    private static IEnumerable<LabelShape> Stating(IEnumerable<LayoutShape> shapes) =>
        shapes.OfType<LabelShape>().Where(l => l.IsPort && l.PortDeembed is not (null or 0));

    internal static string Um(double um) => um.ToString("G6", CultureInfo.InvariantCulture);
}
