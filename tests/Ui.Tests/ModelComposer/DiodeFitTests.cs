using System.Globalization;
using System.Numerics;
using System.Text;
using CircuitRF.Core.Design;
using CircuitRF.Core.Elaboration;
using CircuitRF.Design.Modeling;
using CircuitRF.Design.Modeling.Diode;
using CircuitRF.Design.Schematic;
using CircuitRF.Design.VendorLibraries.ModelLibrary;
using CircuitRF.Engine;
using Xunit;

namespace CircuitRF.Ui.Tests.ModelComposer;

/// <summary>
/// Brief PK-6 R-pk6-4 — a Diode document fits the Diode component and the extrinsics round it to a diode's DC I–V and
/// multi-bias S-parameters. The data here is synthetic, from a diode of known card in the multi-bias text format a
/// foundry ships, with an instrument floor on the current; nothing in it describes a real device.
/// </summary>
public sealed class DiodeFitTests : IDisposable
{
    private const double T = 26.85;          // the elaborator's nominal, so a placed cell runs at its own Tnom
    private readonly string _dir = Directory.CreateTempSubdirectory("crf-diode-fit-").FullName;

    private static readonly Dictionary<string, double> Known = new(StringComparer.Ordinal)
    {
        ["Is"] = 2e-13, ["N"] = 1.15, ["Rs"] = 4.0, ["Isr"] = 0, ["Nr"] = 2, ["Bv"] = 9, ["Ibv"] = 1e-6, ["Nbv"] = 8,
        ["Cj0"] = 60e-15, ["Vj"] = 0.75, ["M"] = 0.45, ["Fc"] = 0.5, ["Tt"] = 2e-12,
        ["Ls"] = 25e-12, ["Cpa"] = 12e-15, ["Cpc"] = 15e-15, ["Cp"] = 3e-15,
    };

    private static readonly double[] Freqs = [.. Enumerable.Range(0, 40).Select(k => 1e9 + k * 1e9)];

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private static string F(double v) => v.ToString("R", CultureInfo.InvariantCulture);

    /// <summary>A diode's .cmc with its DC I–V (forward to 1 V, reverse to −12 V, a 0.2 nA floor) and S at 13 biases.</summary>
    private string Fitted()
    {
        var rng = new Random(7);
        var dc = new StringBuilder("!Forward and reverse DC of an invented diode\nVAR VC(real)=0\nBegin dciv\n%VA(real) IA(real)\n");
        for (int k = 0; k <= 100; k++)
        {
            double v = k * 0.01;
            dc.Append($"{F(v)}\t{F(DiodeFit.Current(Known, T, T, v) + 2e-10 * (rng.NextDouble() - 0.5))}\n");
        }
        for (int k = 1; k <= 120; k++)
        {
            double v = -k * 0.1;      // into breakdown, until the analyser's 1 mA compliance holds the current
            dc.Append($"{F(v)}\t{F(Math.Max(DiodeFit.Current(Known, T, T, v), -1e-3) + 2e-10 * (rng.NextDouble() - 0.5))}\n");
        }
        dc.Append("End\n");
        File.WriteAllText(Path.Combine(_dir, "d_dciv.mdf"), dc.ToString());

        var sp = new StringBuilder("!S-parameters of an invented diode, anode on port 1\n");
        foreach (double v in new[] { -6, -4, -3, -2, -1.5, -1, -0.5, 0, 0.2, 0.4, 0.6, 0.7, 0.8 })
        {
            var s = DiodeFit.S(Known, T, T, v, Freqs, 50);
            sp.Append($"VAR VA = {F(v)}\nVAR VC = 0\nBEGIN ACDATA\n# GHZ S RI R 50\n% F n11x n11y n21x n21y n12x n12y n22x n22y\n");
            for (int f = 0; f < Freqs.Length; f++)
            {
                Complex s11 = s[4 * f], s12 = s[4 * f + 1], s21 = s[4 * f + 2], s22 = s[4 * f + 3];
                sp.Append($"{F(Freqs[f] / 1e9)}\t{F(s11.Real)}\t{F(s11.Imaginary)}\t{F(s21.Real)}\t{F(s21.Imaginary)}\t" +
                          $"{F(s12.Real)}\t{F(s12.Imaginary)}\t{F(s22.Real)}\t{F(s22.Imaginary)}\n");
            }
            sp.Append("END\n");
        }
        File.WriteAllText(Path.Combine(_dir, "d_sp.mdf"), sp.ToString());

        string cmc = Path.Combine(_dir, "d.cmc");
        ModelCommands.New(cmc, CmcKind.Diode);
        var at = new DataConditions { AmbientC = T, ReferencePlane = ReferencePlane.Device };
        ModelCommands.Import(cmc, new CmcDataSet { Name = "dc", Kind = DataSetKind.DcIv, Sources = ["d_dciv.mdf"], Conditions = at, Import = new ImportSettings { Format = ImportSettings.Mdif } });
        ModelCommands.Import(cmc, new CmcDataSet { Name = "sp", Kind = DataSetKind.SParams, Sources = ["d_sp.mdf"], Conditions = at, Import = new ImportSettings { Format = ImportSettings.Mdif } });
        ModelCommands.Fit(cmc, "all");
        return cmc;
    }

    /// <summary>The fit recovers the card and the extrinsics it was made from, the reverse points held at compliance left out,
    /// and validates within the tolerances.</summary>
    [Fact]
    public void AKnownDiode_IsRecovered_FromItsDcIvAndSParameters()
    {
        string cmc = Fitted();
        var got = DiodeStep.Record(CmcFile.Read(cmc))!.Values;
        foreach (var (name, tolerance) in new (string, double)[]
                 { ("Is", 0.05), ("N", 0.01), ("Rs", 0.02), ("Nbv", 0.05), ("Cj0", 0.03), ("Vj", 0.1), ("M", 0.1), ("Ls", 0.05), ("Cpa", 0.05), ("Cpc", 0.05) })
            Assert.True(Math.Abs(got[name] / Known[name] - 1) < tolerance, $"{name}: {got[name]:G4}, known {Known[name]:G4}");
        Assert.Equal(0, got["Isr"]);
        // Breakdown is a line in ln|I|, and any Bv on it draws the same curve beyond: the curve is what is recovered.
        double atMinus10 = DiodeFit.Current(got, T, T, -10) / DiodeFit.Current(Known, T, T, -10);
        Assert.True(Math.Abs(atMinus10 - 1) < 0.05, $"breakdown current at -10 V: {atMinus10:G4} of the known");
        var validation = DiodeStep.ValidateFile(cmc);
        Assert.True(validation.Passed, string.Join("\n", validation.Items.SelectMany(i => i.Metrics.Lines)));
    }

    /// <summary>A lone noise point above the floor at a low forward bias, and a 0 V point carrying the analyser's offset, are
    /// neither fitted nor counted: N is the card's and the DC validation is clean.</summary>
    [Fact]
    public void ANoiseSpike_AndAZeroBiasOffset_AreNotTheDiodes()
    {
        var known = new Dictionary<string, double>(Known) { ["Is"] = 1e-15, ["Rs"] = 4.0 };
        var dc = new List<DiodeDcPoint>();
        for (int k = 0; k <= 100; k++)
        {
            double v = k * 0.01;      // a 0.2 nA instrument floor under the junction's own current
            dc.Add(new DiodeDcPoint($"f{k}", v, Math.Max(DiodeFit.Current(known, T, T, v), 0) + (k % 2 == 0 ? 2e-10 : -2e-10)));
        }
        dc[25] = dc[25] with { I = 4e-9 };                           // noise, a little above the floor, at 0.25 V
        for (int k = 0; k <= 40; k++)
            dc.Add(new DiodeDcPoint($"r{k}", -k * 0.1, k == 0 ? 4e-9 : DiodeFit.Current(known, T, T, -k * 0.1)));   // 0 V: offset

        var lines = new List<string>();
        var fitted = DiodeFit.FitDc(dc, T, lines);
        Assert.True(Math.Abs(fitted["N"] / known["N"] - 1) < 0.01, $"N {fitted["N"]:G4}\n{string.Join("\n", lines)}");
        var m = DiodeFit.CompareDc("dc", dc, fitted, T, T);
        Assert.True(m.DcRmsRelative < 0.05, string.Join("\n", m.Lines));
    }

    /// <summary>The exported cell, placed and simulated as Simulate does, is the fitted diode: S at zero bias to 1e-9.</summary>
    [Fact]
    public void TheExportedCell_SimulatesAsTheFittedDiode()
    {
        string cmc = Fitted();
        string lib = Path.Combine(_dir, "lib");
        Directory.CreateDirectory(lib);
        ModelCommands.ExportDiodeCell(cmc, lib, "SD1");
        var record = DiodeStep.Record(CmcFile.Read(cmc))!;

        var model = new SchematicEditModel { SchematicDirectory = lib };
        model.Components.Add(new EditableComponent { InstanceName = "X1", Symbol = SymbolKind.Generic, CellRef = "SD1", X = 0, Y = 0 });
        var pins = CellSymbolResolver.Resolve("SD1", lib).Symbol!.Pins.OrderBy(p => p.PortIndex).ToList();   // the cell's own: a diode
        model.NetLabels.Add(new EditableNetLabel { X = pins[0].LocalX, Y = pins[0].LocalY, Name = "a" });
        model.NetLabels.Add(new EditableNetLabel { X = pins[1].LocalX, Y = pins[1].LocalY, Name = "b" });
        var (l, tb) = SchematicCircuit.FromSchematic(model, "top", lib);
        tb.Instances.Add(new Instance("P1", "Port", ["a", "0"], [new ParameterAssignment("Num", "1"), new ParameterAssignment("Z", "50")]));
        tb.Instances.Add(new Instance("P2", "Port", ["b", "0"], [new ParameterAssignment("Num", "2"), new ParameterAssignment("Z", "50")]));
        using var nl = new Elaborator(l).Elaborate(tb);
        var s = SParameterEngine.Run(nl, Freqs)["S"];
        var fitted = DiodeFit.S(record.Values, T, record.TnomC, 0, Freqs, 50);

        double worst = 0;
        for (int f = 0; f < Freqs.Length; f++)
            for (int e = 0; e < 4; e++)
                worst = Math.Max(worst, ((Complex)s[f, e / 2, e % 2] - fitted[4 * f + e]).Magnitude);
        Assert.True(worst < 1e-9, $"max |ΔS| {worst:E2}");

        // Export to Library publishes that cell, as it is — a passive model's way.
        var source = ModelCellFromModel.Open(cmc, out string? why);
        Assert.True(source is not null, why);
        Assert.Equal(Path.Combine(lib, "SD1"), source!.PassiveCellDir);
    }
}
