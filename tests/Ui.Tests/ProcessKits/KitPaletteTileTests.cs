// A process kit's devices in the Library palette: each is a tile drawing its symbol — the glyph its part.cpart names, else
// its own .csym — while any other vendor library keeps its text rows. In-memory entries, one test per claim.

using CircuitRF.Design.Symbol;
using CircuitRF.Design.VendorLibraries;
using CircuitRF.Ui.ViewModels.Dock;

namespace CircuitRF.Ui.Tests.ProcessKits;

public sealed class KitPaletteTileTests
{
    private static VendorLibraryEntry Model(string part, string glyph)
        => new(part, "Devices/" + part, ["Devices"], part, 0, 0, ["a", "c"], VendorLibraryHeader.Empty)
           { Model = new VendorModelInfo(part, "Passive", glyph, []) };

    /// <summary>In a kit, a part naming a glyph draws that glyph, and one naming none draws its own cell folder's symbol.</summary>
    [Fact]
    public void AKitPart_IsATile_DrawingItsGlyphOrItsOwnSymbol()
    {
        string kit = Path.Combine(Path.GetTempPath(), "kit");
        var diode = new VendorPartRowVm("Kit", Model("D1", "D"), _ => { }, kit);
        var own = new VendorPartRowVm("Kit", Model("Q1", ""), _ => { }, kit);
        Assert.Equal((true, SymbolKind.Diode, (string?)null), (diode.IsTile, diode.GlyphKind, diode.SymbolCellDir));
        Assert.Equal((true, Path.Combine(kit, "Devices", "Q1")), (own.IsTile, own.SymbolCellDir));
    }

    /// <summary>Outside a kit the same part is a text row.</summary>
    [Fact]
    public void AnOrdinaryLibraryPart_StaysARow()
        => Assert.False(new VendorPartRowVm("Lib", Model("D1", "D"), _ => { }).IsTile);
}
