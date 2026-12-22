// The cell an extrinsic network lives in, and the size parameters it declares (docs/design/model-composer.md §4.3).
//
// A network is sized the way any circuitRF cell is: N, W, N0 and W0 declared in its .ccell, and its values written as
// expressions of them. DECLARING THEM IN THE .ccell IS THE SWITCH. A variable called N drawn in the schematic is an
// ordinary network value whatever the .ccell says, so no network drawn before this changes meaning; a loose .csch
// belongs to no cell and has only the named rules.

using System.Globalization;
using CircuitRF.Core.Devices.Composed;
using CircuitRF.Design.Cells;
using CircuitRF.Design.Schematic;

namespace CircuitRF.Design.Modeling;

public static class NetworkCell
{
    /// <summary>The cell folder <paramref name="cschPath"/> is a schematic of, or null for a loose file.</summary>
    public static string? FolderOf(string cschPath)
    {
        string full = Path.GetFullPath(cschPath);
        if (Path.GetDirectoryName(full) is not { } schematics || Path.GetDirectoryName(schematics) is not { } cell) return null;
        return Path.GetFileName(schematics) == CellFolder.SchematicSubFolder && File.Exists(Path.Combine(cell, CellFolder.CcellFileName)) ? cell : null;
    }

    /// <summary>The size parameters the schematic's <c>.ccell</c> declares, in its order.</summary>
    public static IReadOnlyList<CcellParameter> Declared(string cschPath) =>
        CellFolder.ReadCcell(FolderOf(cschPath)) is { } c
            ? [.. c.Parameters.Where(p => NetworkSize.IsName(p.Name) && p.DefaultExpression.Length > 0)] : [];

    /// <summary>The names the schematic's own VARs define: what is drawn wins over the interface.</summary>
    internal static HashSet<string> Drawn(SchematicEditModel model) =>
        model.Components.Where(c => c.Symbol == SymbolKind.Var).SelectMany(c => c.Parameters).Select(p => p.Name)
             .ToHashSet(StringComparer.Ordinal);

    /// <summary>Size parameter <paramref name="name"/> with the base size as its default: what the cell is when it is
    /// simulated on its own, or placed with nothing stated.</summary>
    public static CcellParameter Parameter(string name, DeviceSize b) => name is NetworkSize.N or NetworkSize.N0
        ? new CcellParameter { Name = name, DefaultExpression = b.Fingers.ToString(CultureInfo.InvariantCulture), Description = Says(name) }
        : new CcellParameter
        {
            Name = name, DefaultExpression = (b.UnitWidth * 1e6).ToString("G12", CultureInfo.InvariantCulture), Unit = "um",
            Dimension = UnitDimension.Length, Description = Says(name),
        };

    private static string Says(string name) => name switch
    {
        NetworkSize.N  => "Fingers of the placed device",
        NetworkSize.W  => "Unit gate width of the placed device",
        NetworkSize.N0 => "Fingers of the device the model was built from",
        _              => "Unit gate width of the device the model was built from",
    };

    /// <summary>Declares <paramref name="names"/> in the cell's <c>.ccell</c> with the base size as their defaults; a name
    /// already declared has its default set to it. Returns whether the file changed.</summary>
    public static bool Declare(string cellDir, IEnumerable<string> names, DeviceSize b)
    {
        string path = Path.Combine(cellDir, CellFolder.CcellFileName);
        var cell = CellPersistence.LoadFromFile(path);
        string before = CellPersistence.Serialize(cell);
        foreach (string name in names)
        {
            var p = Parameter(name, b);
            if (cell.Parameters.FirstOrDefault(x => x.Name == name) is { } old)
                (old.DefaultExpression, old.Unit, old.Dimension) = (p.DefaultExpression, p.Unit, p.Dimension);
            else cell.Parameters.Add(p);
        }
        if (CellPersistence.Serialize(cell) == before) return false;
        CellPersistence.SaveToFile(path, cell);
        return true;
    }

    /// <summary>Makes <paramref name="model"/> a network cell in <paramref name="folder"/>, called <paramref name="name"/> or
    /// <c>&lt;name&gt;-2</c> …, with a box symbol of its six pins and all four size parameters declared. Returns its
    /// schematic's path.</summary>
    public static string Create(string folder, string name, SchematicEditModel model, DeviceSize b)
    {
        Directory.CreateDirectory(folder);
        string cell = name;
        for (int k = 2; Directory.Exists(Path.Combine(folder, cell)); k++) cell = $"{name}-{k}";
        var created = CellCreate.Create(folder, cell, CellViews.Schematic, model);
        CellCreate.WriteSymbolView(created.CellDir, cell, AutoSymbolGenerator.Generate(cell, 6));
        string ccell = Path.Combine(created.CellDir, CellFolder.CcellFileName);
        var file = CellPersistence.LoadFromFile(ccell);
        file.NumPorts = 6;
        CellPersistence.SaveToFile(ccell, file);
        // What the schematic draws itself is not declared over it.
        Declare(created.CellDir, NetworkSize.Names.Except(Drawn(model)), b);
        return created.SchematicPath!;
    }

    /// <summary>Where the cell's own defaults are not <paramref name="network"/>'s base size, as a sentence; null when they
    /// agree. The model is unaffected: the base size comes from the document.</summary>
    public static string? Mismatch(SixPinNetwork network)
    {
        if (network.Base is not { } b) return null;
        var parts = new List<string>();
        foreach (string name in network.SizeParameters)
        {
            double want = name is NetworkSize.N or NetworkSize.N0 ? b.Fingers : b.UnitWidth, has = network.CellDefaults[name];
            if (Math.Abs(has - want) <= 1e-9 * Math.Abs(want)) continue;
            parts.Add($"{name} = {Text(name, has)}");
        }
        return parts.Count == 0 ? null
            : $"The network cell's defaults are {string.Join(", ", parts)}; the document's base periphery is {b}. The model uses the document's.";

        static string Text(string name, double v) => name is NetworkSize.N or NetworkSize.N0
            ? v.ToString("G6", CultureInfo.InvariantCulture) : (v * 1e6).ToString("G6", CultureInfo.InvariantCulture) + " µm";
    }
}
