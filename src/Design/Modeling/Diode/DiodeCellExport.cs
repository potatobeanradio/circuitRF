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

        var sch = new SchematicEditModel();
        bool inductor = V("Ls") > Negligible;
        string anode = inductor ? "n1" : "a";

        var diode = new EditableComponent { InstanceName = "D1", Symbol = SymbolKind.Diode, X = 0, Y = 0 };
        foreach (string k in DiodeFit.JunctionNames)
            if (v.TryGetValue(k, out double x)) diode.Parameters.Add(new EditableParameter { Name = k, Expression = R(x), ShowOnSchematic = false });
        diode.Parameters.Add(new EditableParameter { Name = "Tnom", Expression = R(record.TnomC), ShowOnSchematic = false });
        diode.Parameters.Add(new EditableParameter { Name = "Area", Expression = "Area", ShowOnSchematic = true });
        Place(sch, diode, [anode, "c"]);

        double x0 = 800;
        if (inductor) Place(sch, Element("L1", SymbolKind.Inductor, "L", NetworkElementKind.Inductance, V("Ls"), x0 += 600), ["a", "n1"]);
        if (V("Cpa") > Negligible) Shunt(sch, Element("C1", SymbolKind.Capacitor, "C", NetworkElementKind.Capacitance, V("Cpa"), x0 += 600), "a");
        if (V("Cpc") > Negligible) Shunt(sch, Element("C2", SymbolKind.Capacitor, "C", NetworkElementKind.Capacitance, V("Cpc"), x0 += 600), "c");
        if (V("Cp") > Negligible) Place(sch, Element("C3", SymbolKind.Capacitor, "C", NetworkElementKind.Capacitance, V("Cp"), x0 += 600), ["a", "c"]);
        ModelLibraryExport.AddPins(sch, Pins);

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

        string parts = string.Join(", ", new[] { inductor ? "Ls" : null, V("Cpa") > Negligible ? "Cpa" : null,
                                                 V("Cpc") > Negligible ? "Cpc" : null, V("Cp") > Negligible ? "Cp" : null }.OfType<string>());
        return new DiodeExportResult(created with { SymbolPath = symbolFile },
            [$"{cellName}: a diode fitted at {DiodeFit.G(record.TnomC)} °C, pins a and c{(parts.Length > 0 ? $", with {parts}" : "")}; Area scales the junction."]);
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

    private static EditableComponent Element(string name, SymbolKind kind, string parameter, NetworkElementKind ek, double value, double x)
    {
        var (unit, scale) = PassiveCellExport.Engineering(ek, value);
        var c = new EditableComponent { InstanceName = name, Symbol = kind, X = x, Y = 0 };
        c.Parameters.Add(new EditableParameter { Name = parameter, Expression = R(value / scale), Unit = unit, ShowOnSchematic = true });
        return c;
    }

    /// <summary>Adds <paramref name="c"/> with a net label on each pin.</summary>
    private static void Place(SchematicEditModel sch, EditableComponent c, IReadOnlyList<string> nets)
    {
        sch.Components.Add(c);
        for (int k = 0; k < nets.Count; k++)
        {
            var (x, y) = c.GetPortWorldCoord(k);
            sch.NetLabels.Add(new EditableNetLabel { X = x, Y = y, Name = nets[k] });
        }
    }

    /// <summary>Adds a two-pin <paramref name="c"/> from <paramref name="net"/> to a ground symbol on its second pin.</summary>
    private static void Shunt(SchematicEditModel sch, EditableComponent c, string net)
    {
        Place(sch, c, [net]);
        var (x, y) = c.GetPortWorldCoord(1);
        var ground = new EditableComponent { InstanceName = $"GND_{c.InstanceName}", Symbol = SymbolKind.Ground, X = 0, Y = 0 };
        var (gx, gy) = ground.GetPortWorldCoord(0);
        ground.X = x - gx;
        ground.Y = y - gy;
        sch.Components.Add(ground);
    }

    private static string R(double v) => v.ToString("R", CultureInfo.InvariantCulture);
}
