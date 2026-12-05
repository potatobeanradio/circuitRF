// A process kit's PCell generators draw its parts — a device's Layout, the technology's PartLayouts — and the parts are the
// kit's components, listed under the kit's own library. The generators themselves get no palette tiles: as tiles of their
// own they formed a second entry for the kit, with no symbol, no parameters and no model. A generator from any other
// folder keeps its tile. Invented kit and folders; nothing is started.

using CircuitRF.Ui.ViewModels;

namespace CircuitRF.Ui.Tests.ProcessKits;

public sealed class ProcessKitGeneratorPaletteTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("crf-kitpal-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* a temp folder */ }
    }

    [Fact]
    public void AProcessKitsGenerator_IsKeptOffThePalette_AnotherFoldersIsNot()
    {
        string kit = Path.Combine(_dir, "Inventa");
        Directory.CreateDirectory(Path.Combine(kit, "models"));
        Directory.CreateDirectory(Path.Combine(kit, "fits"));
        File.WriteAllText(Path.Combine(kit, "Inventa.ctech"), "{}");
        string plain = Directory.CreateDirectory(Path.Combine(_dir, "cells")).FullName;

        var hidden = WorkspaceViewModel.ProcessKitGenerators(["INVENTA_CELL", "PLAIN_CELL"],
            new Dictionary<string, string> { ["INVENTA_CELL"] = kit, ["PLAIN_CELL"] = plain });
        Assert.Equal(["INVENTA_CELL"], hidden);
    }
}
