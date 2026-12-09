// A model PART validated in place of a composed model: a model folder of a model library (part.cpart beside its .cnl),
// placed by validation's own benches. Whatever the part's netlist holds — a device a worker evaluates, a compiled model,
// a Verilog-A file, plain elements — is measured against the data by the same benches and statistics as a .cmodel.

using CircuitRF.Core.Netlist;
using CircuitRF.Design.VendorLibraries.ModelLibrary;

namespace CircuitRF.Design.Modeling;

/// <summary>
/// A model folder ready to be placed by a validation bench: its cells as a run places them (<see cref="Define"/>), the
/// cell to place, the order its three pins take gate, drain and source in, and whether it declares the periphery
/// parameters <c>N</c> (fingers) and <c>W</c> (unit width, metres) a family's sizes are placed by.
/// </summary>
public sealed record ValidationPart(string Dir, string Cell, string Define, IReadOnlyList<int> PinOrder, bool HasN, bool HasW)
{
    /// <summary>The part in <paramref name="dir"/>; throws <see cref="ModelingException"/> saying why it cannot be validated.</summary>
    public static ValidationPart Open(string dir)
    {
        dir = Path.GetFullPath(dir);
        const string source = "model validate";
        if (!ModelFolder.Is(dir))
            throw new ModelingException(source, $"'{dir}' is not a model folder: a model part is validated from the folder holding its {ModelFolder.PartFileName}.");
        var (manifest, why) = ModelPartManifest.Read(Path.Combine(dir, ModelFolder.PartFileName));
        if (manifest is null) throw new ModelingException(source, $"the model folder's {ModelFolder.PartFileName} cannot be read: {why}");
        var lib = ModelNetlist.ReadForRun(dir, out string? problem)
                  ?? throw new ModelingException(source, $"the model '{manifest.Part}' cannot run: its netlist {problem}.");
        string cellName = manifest.Cell.Length > 0 ? manifest.Cell : manifest.Part;
        var top = lib.Find(cellName) ?? throw new ModelingException(source, $"the model's netlist defines no cell '{cellName}'.");
        if (top.Ports.Count != 3)
            throw new ModelingException(source, $"the model '{manifest.Part}' has {top.Ports.Count} pin(s) ({string.Join(" ", top.Ports)}); a FET is validated on three, gate, drain and source.");
        // Pins by name, so a part declared (d g s) is not driven gate-for-drain in silence.
        var order = new[] { "g", "d", "s" }.Select(role => top.Ports.FindIndex(p => Role(p) == role)).ToArray();
        if (order.Any(i => i < 0) || order.Distinct().Count() != 3)
            throw new ModelingException(source, $"the model '{manifest.Part}' has pins {string.Join(" ", top.Ports)}; validation needs them named for gate, drain and source (g, d, s).");
        bool Has(string name) => top.Parameters.Any(p => p.Name.Equals(name, StringComparison.Ordinal));
        string define = CnlWriter.Write(new Core.Design.TestBench("part"), lib, null);
        return new ValidationPart(dir, top.Name, define, order, Has("N"), Has("W"));
    }

    private static string Role(string pin) => pin.ToLowerInvariant() switch
    {
        "g" or "gate" => "g",
        "d" or "drain" => "d",
        "s" or "source" => "s",
        _ => "",
    };
}
