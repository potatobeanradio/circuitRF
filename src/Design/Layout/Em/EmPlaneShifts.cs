// brief-em-port-plane-shift — a setup's port plane shifts, put on the ports a planar run solves.
//
// The setup states them by port NUMBER, in micrometres; the engine takes them on PlanarPort.PlaneShiftM. Everything that judges
// a shift is the engine's (PlanarPlaneShift): this only carries it, so the run, `check`, `explain` and the EM panel ask one thing.

using System.Globalization;
using CircuitRF.Engine.Mom;

namespace CircuitRF.Design.Layout.Em;

/// <summary>One port's reference plane, moved into its line from the drawn metal edge.</summary>
/// <param name="Port">The port's number.</param>
/// <param name="Um">How far, micrometres. Inward only.</param>
public sealed record EmPortPlaneShift(int Port, double Um);

public static class EmPlaneShifts
{
    /// <summary><paramref name="ports"/> with each shift the setup states on its port, and a sentence for each stated on a
    /// port the layout does not have. The same object when the setup states none.</summary>
    public static EmPortExtractionResult Apply(EmSetup setup, EmPortExtractionResult ports, out IReadOnlyList<string> warnings)
    {
        warnings = [];
        if (setup.PortPlaneShifts.Count == 0 || !ports.Ok) return ports;
        var known = ports.Ports.Select(p => p.Number).ToHashSet();
        warnings = [.. setup.PortPlaneShifts.Where(s => s.Um != 0 && !known.Contains(s.Port)).Select(s =>
            $"This EM setup moves port {s.Port}'s reference plane, and the layout has no port {s.Port}. The shift is not used.")];
        return ports with
        {
            Ports = [.. ports.Ports.Select(p => setup.PlaneShiftUm(p.Number) is var um && um != 0 ? p with { PlaneShiftM = um * 1e-6 } : p)],
        };
    }

    /// <summary>D6 — why a cell whose setup moves a plane cannot stand in for its schematic, or null. The line taken off is not in
    /// the result, so the circuit's cell would be a shorter one than the layout.</summary>
    public static string? CellRefusal(string cellName, string setupName, EmSetup setup)
    {
        if (setup.PortPlaneShifts.FirstOrDefault(s => s.Um != 0) is not { } s) return null;
        return $"{cellName}'s EM setup '{setupName}' moves port {s.Port}'s reference plane {Um(s.Um)} µm into its line, so its result " +
               $"leaves out that much of the layout and is not the cell its schematic draws. Clear port {s.Port}'s plane shift in " +
               $"'{setupName}'.";
    }

    internal static string Um(double um) => um.ToString("G6", CultureInfo.InvariantCulture);
}
