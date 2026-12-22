// A fitted diode as an ordinary cell (brief PK-6 R-pk6-4), created through CellCreate as a passive model's is: one Diode
// component carrying the fitted card, the series inductance and the three capacitances round it, and pins a (anode) and c
// (cathode). Each element is joined to its nets by labels on its pins, as a published FET's cell is, so nothing depends on
// routing. An element the fit left at zero is not drawn.
//
// The card is written exactly — every digit, base SI — with Tnom the temperature it was fitted at, so the elaborator reads
// the number that was fitted and the temperature relations start from the data's own temperature. One cell parameter,
// Area, scales the junction (its currents and capacitance up, Rs down) and not the extrinsics, which belong to the pads.

using System.Globalization;
using CircuitRF.Design.Cells;
using CircuitRF.Design.Modeling.Passive;
using CircuitRF.Design.Schematic;
using CircuitRF.Design.Symbol;
using CircuitRF.Design.VendorLibraries.ModelLibrary;

namespace CircuitRF.Design.Modeling.Diode;

/// <summary>An exported diode cell: the paths created and its summary.</summary>
public sealed record DiodeExportResult(CellCreateResult Cell, IReadOnlyList<string> Lines);

public static class DiodeCellExport
{
    /// <summary>The cell's pins: the anode, then the cathode.</summary>
    public static readonly IReadOnlyList<string> Pins = ["a", "c"];

    /// <summary>Elements below this are not drawn: a femtofarad's thousandth, a femtohenry.</summary>
    private const double Negligible = 1e-18;

    public static DiodeExportResult Export(string libraryDir, string cellName, DiodeStepRecord record, string? symbolPath = null)
    {
        if (Directory.Exists(Path.Combine(libraryDir, cellName)))
            throw new ModelingException(cellName, $"a cell of that name already exists in {libraryDir}; choose another name.");
        var v = record.Values;
        double V(string k) => v.TryGetValue(k, out double x) ? x : 0;

        var parts = new List<(EditableComponent, IReadOnlyList<string>)>();
        bool inductor = V("Ls") > Negligible;
        string anode = inductor ? "n1" : "a";

        var diode = new EditableComponent { InstanceName = "D1", Symbol = SymbolKind.Diode, X = 0, Y = 0 };
        foreach (string k in DiodeFit.JunctionNames)
            if (v.TryGetValue(k, out double x)) diode.Parameters.Add(new EditableParameter { Name = k, Expression = R(x), ShowOnSchematic = false });
        diode.Parameters.Add(new EditableParameter { Name = "Tnom", Expression = R(record.TnomC), ShowOnSchematic = false });
        diode.Parameters.Add(new EditableParameter { Name = "Area", Expression = "Area", ShowOnSchematic = true });
        parts.Add((diode, [anode, "c"]));

        if (inductor) parts.Add((Element("L1", SymbolKind.Inductor, "L", NetworkElementKind.Inductance, V("Ls")), ["a", "n1"]));
        if (V("Cpa") > Negligible) parts.Add((Element("C1", SymbolKind.Capacitor, "C", NetworkElementKind.Capacitance, V("Cpa")), ["a", "0"]));
        if (V("Cpc") > Negligible) parts.Add((Element("C2", SymbolKind.Capacitor, "C", NetworkElementKind.Capacitance, V("Cpc")), ["c", "0"]));
        if (V("Cp") > Negligible) parts.Add((Element("C3", SymbolKind.Capacitor, "C", NetworkElementKind.Capacitance, V("Cp")), ["a", "c"]));
        var sch = NetlistSchematic.Block(parts, Pins);

        Symbol.Symbol symbol;
        if (symbolPath is null) symbol = DiodeSymbol(Pins);
        else
        {
            symbol = SymbolPersistence.LoadFromFile(symbolPath);
            if (symbol.PortCount != Pins.Count)
                throw new ModelingException(Path.GetFileName(symbolPath), $"it has {symbol.PortCount} pins and a diode 2.");
        }
        var created = CellCreate.Create(libraryDir, cellName, CellViews.Schematic, sch);
        string symbolFile = CellCreate.WriteSymbolView(created.CellDir, cellName, symbol);
        string ccellPath = Path.Combine(created.CellDir, CellFolder.CcellFileName);
        var ccell = CellPersistence.LoadFromFile(ccellPath);
        ccell.NumPorts = Pins.Count;
        ccell.Parameters.Clear();
        ccell.Parameters.Add(new CcellParameter
        {
            Name = "Area", DefaultExpression = "1", ShowOnSchematic = true,
            Description = "The junction's area as a multiple of the measured diode's; the pads do not scale with it.",
        });
        CellPersistence.SaveToFile(ccellPath, ccell);

        string drawn = string.Join(", ", new[] { inductor ? "Ls" : null, V("Cpa") > Negligible ? "Cpa" : null,
                                                 V("Cpc") > Negligible ? "Cpc" : null, V("Cp") > Negligible ? "Cp" : null }.OfType<string>());
        return new DiodeExportResult(created with { SymbolPath = symbolFile },
            [$"{cellName}: a diode fitted at {DiodeFit.G(record.TnomC)} °C, pins a and c{(drawn.Length > 0 ? $", with {drawn}" : "")}; Area scales the junction."]);
    }

    /// <summary>The diode's own glyph with its pins named after the cell's (anode then cathode), so a published diode reads
    /// as a diode in the palette and on the schematic rather than as a box.</summary>
    internal static Symbol.Symbol DiodeSymbol(IReadOnlyList<string> pins)
    {
        var glyph = BuiltInSymbols.Primitives(SymbolKind.Diode, 2);
        var named = glyph.Pins.Select(p => new SymbolPin(p.LocalX, p.LocalY, p.PortIndex,
                                                         p.PortIndex < pins.Count ? pins[p.PortIndex] : p.Name)).ToList();
        return new Symbol.Symbol(glyph.Primitives, named, 2);
    }

    private static EditableComponent Element(string name, SymbolKind kind, string parameter, NetworkElementKind ek, double value)
    {
        var (unit, scale) = PassiveCellExport.Engineering(ek, value);
        var c = new EditableComponent { InstanceName = name, Symbol = kind };
        c.Parameters.Add(new EditableParameter { Name = parameter, Expression = R(value / scale), Unit = unit, ShowOnSchematic = true });
        return c;
    }

    private static string R(double v) => v.ToString("R", CultureInfo.InvariantCulture);
}
