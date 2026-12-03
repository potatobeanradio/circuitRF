using System;
using System.IO;
using System.Linq;
using CircuitRF.Cli;
using CircuitRF.Core.Netlist.Spice;
using CircuitRF.Design.Cells;
using CircuitRF.Design.Schematic;
using CircuitRF.Ui.Tests.Lvs;
using Xunit;

namespace CircuitRF.Ui.Tests;

/// <summary>Device limits from a model card into a cell's <c>.ccell</c>, and back out of it; the CLI's summary line.</summary>
[Collection(LvsCliConsoleCollection.Name)]
public sealed class DeviceLimitsUiTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "crf-limits-" + Guid.NewGuid().ToString("N")[..8]);

    public DeviceLimitsUiTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { /* best effort */ }
    }

    [Fact]
    public void ACardsRating_BecomesTheBuiltCellsLimits_AndTheCcellsLimitsReachTheCell()
    {
        var t = SpiceModelCardTranslation.Translate(SpiceNetlistReader.Read(".model QX NPN (IS=1e-16 vce_max=1.6)").ModelCards.Single());
        Assert.DoesNotContain("vce_max", t.Binding!.Unmapped, StringComparer.OrdinalIgnoreCase);
        var built = ModelCardCellBuilder.Write(_root, "QX", t);
        var ccell = CellPersistence.LoadFromFile(Path.Combine(built.CellDir, CellFolder.CcellFileName));
        Assert.Equal("Vce_max=1.6 V Vce_min=-1.6 V", ccell.Limits);
        Assert.Contains(built.Report, l => l.Contains("Vce_max=1.6 V", StringComparison.Ordinal));

        var limits = CellCorners.LimitsOf(built.CellDir);
        Assert.Equal(["Vce_max", "Vce_min"], limits.Select(l => l.Name));
        Assert.Equal(("-1.6", "V"), (limits[1].Expression, limits[1].Unit));
    }

    [Fact]
    public void TheHbVerb_PrintsOneLimitsLine_AndItsJsonNote()
    {
        string cnl = Path.Combine(_root, "hb.cnl");
        File.WriteAllText(cnl, """
            define dr (a b)
              R:R1 a m R=100
              Diode:D1 m b Is=1e-14
              limits Vab_max=0.5 V
            end
            P1Tone:P1 n1 0 Num=1 Pavl=10 dBm Z=50 Ohm Freq=1 GHz
            dr:X1 n1 0
            analysis HB1 type=hb Tone=1e9 MaxHarm=3
            """);
        var (out0, err0) = (Console.Out, Console.Error);
        var (stdout, stderr) = (new StringWriter(), new StringWriter());
        int exit;
        try
        {
            Console.SetOut(stdout);
            Console.SetError(stderr);
            JsonRun.Reset();
            exit = CliEntry.Run(["hb", cnl, "--json"]);
        }
        finally { Console.SetOut(out0); Console.SetError(err0); }

        Assert.Equal(0, exit);
        var lines = stderr.ToString().Split('\n').Where(l => l.StartsWith("[circuitRF] limits:", StringComparison.Ordinal)).ToList();
        Assert.Single(lines);
        Assert.Contains("1 of 1 exceeded; worst X1 Vab_max", lines[0]);
        Assert.Contains("\"limits.summary\"", stdout.ToString());
    }
}
